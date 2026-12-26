'use strict';
// Gemeinsames von Tattoo Studio und Hair Studio: Körper aus GTA mit freier Haut, Bilder live auf der Haut (zweiter UV-Kanal bzw. Gesicht),
// Treffer mit der Maus, Haare in GTA-Haarfarben. Umrechnung wie im Spiel, siehe Skin.cs.

const SkinView = (() => {
  const ZONES = [
    { id: 'ZONE_TORSO', name: 'Oberkörper' }, { id: 'ZONE_HEAD', name: 'Kopf & Hals' }, { id: 'ZONE_LEFT_ARM', name: 'Linker Arm' },
    { id: 'ZONE_RIGHT_ARM', name: 'Rechter Arm' }, { id: 'ZONE_LEFT_LEG', name: 'Linkes Bein' }, { id: 'ZONE_RIGHT_LEG', name: 'Rechtes Bein' },
  ];
  const PEDS = { m: 'mp_m_freemode_01', f: 'mp_f_freemode_01' };
  /** Die 64 Haarfarben von GTA Online (Nummer = Haarfarbe im Spiel), näherungsweise */
  const HAIR = '1c1f21 272a2c 312e2c 35261c 4b321f 5c3b24 6d4c35 6b503b 765c45 7f684e 99815d a79369 af9c70 bba063 d6b97b dac38e 9f7f59 845039 682b1f 61120c 640f0a 7c140f a02e19 b64b28 a2502f aa4e2b 626262 808080 aaaaaa c5c5c5 463955 5a3f6b 763c76 ed74e3 eb4b93 f299bc 04959e 025f86 023974 3fa16a 217c61 185c55 b6c034 70a90b 439d13 dcb857 e5b103 e69102 f28831 fb8057 e28b58 d1593c ce3120 ad0903 880302 1f1814 291f19 2e221b 37291e 2e2218 231b15 020202 706c66 9d7a50'.split(' ').map((c) => `#${c}`);
  const SIZE = 1024;

  const bodies = {};            // m/f → geladene Rohdaten
  let api = null;

  async function viewer() {
    if (!window.Viewer3D) await new Promise((r) => window.addEventListener('viewer3d-ready', r, { once: true }));
    return window.Viewer3D;
  }
  const bitmap = (bytes, type = 'image/png') => createImageBitmap(new Blob([bytes], { type }), { premultiplyAlpha: 'default', colorSpaceConversion: 'none' });

  /** Rohdaten → { pos, nor, uv, uv1, idx } je Teil (three-Achsen) */
  function readParts(bin, parts) {
    const buf = bin.buffer.slice(bin.byteOffset, bin.byteOffset + bin.byteLength);
    return parts.map((p) => {
      let at = p.at; const f = (n) => { const a = new Float32Array(buf, at, n); at += n * 4; return a.slice(); };
      const pos = f(p.verts * 3), nor = f(p.verts * 3), uv = f(p.verts * 2), uv1 = p.uv1 ? f(p.verts * 2) : null, col = p.col ? f(p.verts * 4) : null;
      return { ...p, pos, nor, uv, uv1, col, idx: new Uint32Array(buf, at, p.idx).slice() };
    });
  }

  async function body(sex) {
    if (!bodies[sex]) {
      const r = await UI.call('skin:body', { ped: PEDS[sex] }, { busyText: 'Körper wird aus GTA geladen (einmalig) …' });
      if (!r) return null;
      const comps = [];
      for (const c of r.comps) comps.push({ comp: c.comp, parts: readParts(r.bin, c.parts), image: c.image ? await bitmap(c.image) : null });
      bodies[sex] = { comps, scale: measure(comps) };
    }
    return bodies[sex];
  }

  /** Wie groß ist die Haut an einer Stelle? Meter je UV-Einheit in Breite und Höhe, geglättet auf einem 24er-Raster je Bereich */
  function measure(comps) {
    const N = 24, out = ZONES.map(() => Array.from({ length: N * N }, () => []));
    for (const c of comps) for (const p of c.parts) {
      if (!p.uv1 || c.comp === 'jbib') continue;
      for (let t = 0; t < p.idx.length; t += 3) {
        const a = p.idx[t], b = p.idx[t + 1], d = p.idx[t + 2], z = zoneOf(p.uv1[a * 2 + 1]); if (z < 0) continue;
        const u1 = p.uv1[b * 2] - p.uv1[a * 2], v1 = p.uv1[a * 2 + 1] - p.uv1[b * 2 + 1], u2 = p.uv1[d * 2] - p.uv1[a * 2], v2 = p.uv1[a * 2 + 1] - p.uv1[d * 2 + 1], det = u1 * v2 - u2 * v1;
        const area = Math.abs(det) / 2; if (area < 1e-8) continue;
        const e = (k) => [p.pos[b * 3 + k] - p.pos[a * 3 + k], p.pos[d * 3 + k] - p.pos[a * 3 + k]];
        let lu = 0, lv = 0; for (let k = 0; k < 3; k++) { const [q, w] = e(k); lu += ((q * v2 - w * v1) / det) ** 2; lv += ((w * u1 - q * u2) / det) ** 2; }
        const x = (((p.uv1[a * 2] + p.uv1[b * 2] + p.uv1[d * 2]) / 3) % 1 + 1) % 1, y = -(p.uv1[a * 2 + 1] + p.uv1[b * 2 + 1] + p.uv1[d * 2 + 1]) / 3 - 2 * z;
        out[z][Math.min(N - 1, Math.max(0, Math.floor(y * N))) * N + Math.min(N - 1, Math.floor(x * N))].push([Math.sqrt(lu), Math.sqrt(lv), area]);
      }
    }
    // Gewichteter Median, damit einzelne stark verzerrte Dreiecke in Falten nicht stören
    const mid = (l, j) => { l.sort((a, b) => a[j] - b[j]); let h = l.reduce((a, b) => a + b[3], 0) / 2; for (const e of l) if ((h -= e[3]) <= 0) return Math.min(4, Math.max(0.1, e[j])); return 0.6; };
    return (z, x, y) => {
      const cx = ((x % 1 + 1) % 1) * N - 0.5, cy = Math.min(1, Math.max(0, y)) * N - 0.5;
      for (let r = 2; r <= 12; r += 2) {
        const l = []; for (let j = -r; j <= r; j++) for (let i = -r; i <= r; i++) { const jj = Math.round(cy) + j; if (jj < 0 || jj >= N) continue; const w = Math.exp(-(i * i + j * j) / 3); for (const e of out[z][jj * N + ((Math.round(cx) + i) % N + N) % N]) l.push([e[0], e[1], 0, e[2] * w]); }
        if (l.length) return [mid(l, 0), mid(l, 1)];
      }
      return [0.6, 0.6];
    };
  }
  const zoneOf = (v) => { const t = Math.floor(-v + 1e-6); return t >= 0 && t < 12 && t % 2 === 0 ? t / 2 : -1; };

  // ================================================================ Haut und Haare als Material

  function layer(T, flip) {
    const c = document.createElement('canvas'); c.width = c.height = SIZE;
    const t = new T.CanvasTexture(c); t.colorSpace = T.SRGBColorSpace; t.flipY = flip; t.generateMipmaps = false; t.minFilter = T.LinearFilter; t.wrapS = T.RepeatWrapping;
    return { c, g: c.getContext('2d', { willReadFrequently: false }), t };
  }
  function geometry(T, p) {
    const g = new T.BufferGeometry();
    g.setAttribute('position', new T.BufferAttribute(p.pos, 3)); g.setAttribute('normal', new T.BufferAttribute(p.nor, 3)); g.setAttribute('uv', new T.BufferAttribute(p.uv, 2));
    const u1 = p.uv1 || new Float32Array(p.verts * 2).fill(1); g.setAttribute('uv1', new T.BufferAttribute(u1, 2)); g.setAttribute('skUv', new T.BufferAttribute(u1, 2));
    // Eckfarbe der Haare: Grün 0,5 = normal, darunter dunkler (Ansatz)
    const dark = new Float32Array(p.verts).fill(1); if (p.col) for (let i = 0; i < p.verts; i++) dark[i] = Math.min(1, p.col[i * 4 + 1] * 2) * p.col[i * 4]; g.setAttribute('dunkel', new T.BufferAttribute(dark, 1));
    g.setIndex(new T.BufferAttribute(p.idx.slice(), 1)); return g;
  }
  function skinMaterial(T, image, isHead) {
    const map = new T.CanvasTexture(image); map.colorSpace = T.SRGBColorSpace; map.flipY = false; map.anisotropy = 8;
    const m = new T.MeshStandardMaterial({ map, roughness: 0.72, metalness: 0 });
    m.customProgramCacheKey = () => `haut${isHead}`;
    m.onBeforeCompile = (s) => {
      api.zones.forEach((z, i) => { s.uniforms[`zt${i}`] = { value: z.t }; }); s.uniforms.gesicht = { value: api.face.t }; s.uniforms.ton = api.tone;
      s.vertexShader = s.vertexShader.replace('#include <common>', '#include <common>\nattribute vec2 skUv; varying vec2 vSk;').replace('#include <uv_vertex>', '#include <uv_vertex>\nvSk = skUv;');
      s.fragmentShader = s.fragmentShader.replace('#include <common>', `#include <common>\nvarying vec2 vSk; uniform vec3 ton; vec3 tinte(vec3 a, vec4 d) { vec3 g = pow(max(a, vec3(0.0)), vec3(0.4545)), t = pow(max(d.rgb, vec3(0.0)), vec3(0.4545)); return pow(mix(g, t, d.a), vec3(2.2)); } uniform sampler2D gesicht; ${ZONES.map((_, i) => `uniform sampler2D zt${i};`).join(' ')}`)
        .replace('#include <map_fragment>', `#include <map_fragment>
          float kachel = floor(-vSk.y + 0.00001);
          bool haut = kachel >= 0.0 && kachel < 12.0 && mod(kachel, 2.0) < 0.5;
          if (haut) {
            diffuseColor.rgb *= ton;
            ${isHead ? 'vec4 g0 = texture2D(gesicht, vMapUv); diffuseColor.rgb = tinte(diffuseColor.rgb, g0);' : ''}
            vec2 q = vec2(vSk.x, -vSk.y - kachel); vec4 d;
            ${ZONES.map((_, i) => `${i ? 'else ' : ''}if (kachel < ${i * 2 + 1}.0) d = texture2D(zt${i}, q);`).join('\n            ')}
            diffuseColor.rgb = tinte(diffuseColor.rgb, d);
          }`);
    };
    return m;
  }

  /** Haar-Texturen von GTA sind Masken: Grün = Helligkeit, Rot = Strähnen. Echte Farbbilder werden unverändert gezeigt. */
  function isMask(img) {
    const c = document.createElement('canvas'); c.width = c.height = 64; const g = c.getContext('2d', { willReadFrequently: true }); g.drawImage(img, 0, 0, 64, 64);
    const d = g.getImageData(0, 0, 64, 64).data; let r = 0, gr = 0, b = 0; for (let i = 0; i < d.length; i += 4) { const a = d[i + 3] / 255; r += d[i] * a; gr += d[i + 1] * a; b += d[i + 2] * a; }
    return gr > b * 1.8 && gr + r > b * 3;
  }
  function hairMaterial(T, image, mask) {
    const map = new T.CanvasTexture(image); map.colorSpace = mask ? T.NoColorSpace : T.SRGBColorSpace; map.flipY = false; map.anisotropy = 8; map.wrapS = map.wrapT = T.RepeatWrapping;
    const m = new T.MeshStandardMaterial({ map, roughness: 0.55, metalness: 0, side: T.DoubleSide, transparent: true, alphaTest: 0.22 });
    m.customProgramCacheKey = () => `haar${mask}`;
    if (mask) m.onBeforeCompile = (s) => {
      s.uniforms.h1 = api.hair1; s.uniforms.h2 = api.hair2;
      s.vertexShader = s.vertexShader.replace('#include <common>', '#include <common>\nattribute float dunkel; varying float vDunkel;').replace('#include <uv_vertex>', '#include <uv_vertex>\nvDunkel = dunkel;');
      s.fragmentShader = s.fragmentShader.replace('#include <common>', '#include <common>\nuniform vec3 h1; uniform vec3 h2; varying float vDunkel;')
        .replace('#include <map_fragment>', 'vec4 hm = texture2D(map, vMapUv); diffuseColor.a *= hm.a; diffuseColor.rgb = mix(h1, h2, clamp(hm.r * 1.1, 0.0, 1.0)) * (0.35 + 1.5 * max(hm.g, hm.r * 0.8)) * mix(0.35, 1.0, vDunkel);');
    };
    return m;
  }

  /**
   * Viele GTA-Frisuren haben als letztes Teil eine grobe Hilfsfläche, die als Hülle um die Haare liegt und in der Vorschau wie harte Platten aussähe.
   * Erkennung: letztes Teil, wenige Punkte und entweder neben der Textur oder deutlich weiter vom Kopf weg als die übrigen Haare.
   */
  function helperOf(parts, head) {
    const p = parts[parts.length - 1]; if (parts.length < 2 || p.verts > 500) return null;
    let out = 0; for (let i = 0; i < p.uv.length; i += 2) if (p.uv[i] >= 1) out++; if (out > p.verts * 0.8) return p;   // Bildbereich neben der Textur
    const away = (q) => { let s = 0, n = 0; const step = Math.max(1, Math.floor(q.verts / 120)); for (let k = 0; k < q.verts; k += step) { let m = 9; for (let j = 0; j < head.verts; j += 2) { const d = (head.pos[j * 3] - q.pos[k * 3]) ** 2 + (head.pos[j * 3 + 1] - q.pos[k * 3 + 1]) ** 2 + (head.pos[j * 3 + 2] - q.pos[k * 3 + 2]) ** 2; if (d < m) m = d; } s += Math.sqrt(m); n++; } return s / n; };
    let s = 0, n = 0; for (const q of parts.slice(0, -1)) { s += away(q) * q.verts; n += q.verts; } return away(p) > (s / n) * 1.12 ? p : null;
  }

  // ================================================================ Ansicht

  /** Ansicht im Kasten el zeigen. sex: m oder f, hair: { parts, image } oder null */
  async function show(el, sex, { hair = null, extra = null, keep = true } = {}) {
    const V = await viewer(), b = await body(sex); if (!b || !el.isConnected) return null;
    V.mount(el); const { THREE: T } = V.core();
    if (!api) api = { zones: ZONES.map(() => layer(T, true)), face: layer(T, false), tone: { value: new T.Color(1, 1, 1) }, hair1: { value: new T.Color(HAIR[3]) }, hair2: { value: new T.Color(HAIR[5]) } };
    const root = new T.Group(), skin = [], hairs = [];
    for (const c of b.comps) for (const p of c.parts) {
      const m = new T.Mesh(geometry(T, p), skinMaterial(T, c.image, c.comp === 'head')); m.userData.comp = c.comp; root.add(m); if (p.uv1) skin.push(m);
    }
    for (const x of [hair, extra]) if (x) for (const p of x.parts) {
      const m = new T.Mesh(geometry(T, p), hairMaterial(T, x.image, x.mask)); m.userData = { hair: x, part: p }; root.add(m); hairs.push(m);
      if (x.helper === undefined) x.helper = helperOf(x.parts, b.comps[0].parts[0]);
      m.userData.helper = p === x.helper; m.visible = !m.userData.helper || !!x.showHelper;
    }
    V.setGround('all'); V.loadObject(root, { keepCamera: keep && api.sex != null });
    api.sex = sex; api.root = root; api.skin = skin; api.hairs = hairs; api.scale = b.scale; api.el = el;
    return api;
  }
  const refresh = () => { if (window.Viewer3D) window.Viewer3D.core().invalidate(); };

  /** Bild auf einen Bereich zeichnen, genau wie das Spiel: Mitte x/y (y nach oben), w/h = halbe Größe, r gegen den Uhrzeigersinn */
  function stamp(g, img, s, alpha = 1) {
    const n = g.canvas.width; g.globalAlpha = alpha; const x0 = ((s.x % 1) + 1) % 1;
    for (const o of [-1, 0, 1]) {
      if (x0 + o + Math.abs(s.w) + Math.abs(s.h) < 0 || x0 + o - Math.abs(s.w) - Math.abs(s.h) > 1) continue;
      g.save(); g.translate((x0 + o) * n, (1 - s.y) * n); g.rotate((-s.r * Math.PI) / 180); g.scale(Math.sign(s.w) || 1, Math.sign(s.h) || 1);
      g.drawImage(img, -Math.abs(s.w) * n, -Math.abs(s.h) * n, Math.abs(s.w) * 2 * n, Math.abs(s.h) * 2 * n); g.restore();
    }
    g.globalAlpha = 1;
  }
  function paintZone(z, draw) { if (!api) return; const l = api.zones[z]; l.g.setTransform(1, 0, 0, 1, 0, 0); l.g.clearRect(0, 0, SIZE, SIZE); draw(l.g); l.t.needsUpdate = true; refresh(); }
  function paintFace(draw) { if (!api) return; const l = api.face; l.g.setTransform(1, 0, 0, 1, 0, 0); l.g.clearRect(0, 0, SIZE, SIZE); draw(l.g); l.t.needsUpdate = true; refresh(); }
  function clear() { if (!api) return; for (let z = 0; z < 6; z++) paintZone(z, () => {}); paintFace(() => {}); }

  function ray(e) {
    const { THREE: T, camera, renderer } = window.Viewer3D.core(), r = renderer.domElement.getBoundingClientRect(), k = new T.Raycaster();
    k.setFromCamera(new T.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, 1 - ((e.clientY - r.top) / r.height) * 2), camera); return k;
  }
  /** Stelle auf der Haut unter der Maus: { zone, x, y, uv, comp, point } oder null */
  function pick(e) {
    if (!api || !api.root) return null;
    for (const i of ray(e).intersectObjects(api.skin, false)) {
      const z = i.uv1 ? zoneOf(i.uv1.y) : -1; if (z < 0) return null;
      return { zone: z, x: ((i.uv1.x % 1) + 1) % 1, y: -i.uv1.y - 2 * z, uv: i.uv, comp: i.object.userData.comp, point: i.point };
    }
    return null;
  }
  const pickHair = (e) => (api && api.hairs ? ray(e).intersectObjects(api.hairs.filter((m) => m.visible), false)[0] || null : null);

  /** Kamera: Ansichten rund um den Körper. GTA-Figur schaut nach vorn (+z). */
  const VIEWS = { ganz: [0.9, 0.2, 2.9, 0.05], vorne: [1.25, 0, 1.25, 0], ruecken: [1.25, 180, 1.25, 0], links: [1.15, 80, 1.3, 0], rechts: [1.15, -80, 1.3, 0], beine: [0.45, 15, 1.5, 0], beinehinten: [0.45, 165, 1.5, 0], gesicht: [1.65, 0, 0.74, 0], profil: [1.65, 55, 0.74, 0], nacken: [1.62, 180, 0.8, 0], oben: [1.7, 160, 0.7, 0.55] };
  function look(name) {
    const v = VIEWS[name]; if (!v || !window.Viewer3D || !api) return; const { camera, controls, THREE: T } = window.Viewer3D.core();
    const box = new T.Box3(); for (const m of api.skin) box.expandByObject(m); const top = box.max.y, low = box.min.y, y = low + (v[0] / 1.82) * (top - low), a = (v[1] * Math.PI) / 180;
    controls.target.set(0, y, 0); camera.position.set(Math.sin(a) * v[2], y + v[2] * v[3], Math.cos(a) * v[2]); controls.minDistance = 0.15; controls.update(); refresh();
  }
  const setHair = (a, b) => { if (!api) return; api.hair1.value.set(HAIR[a]); api.hair2.value.set(HAIR[b]); refresh(); };
  const setTone = (t) => { if (!api) return; const k = 1 - t * 0.72; api.tone.value.setRGB(k, k * (1 - t * 0.1), k * (1 - t * 0.2)); refresh(); };

  /** Gesichtsbild (Kopf-Textur) auf das Kopf-Bild für Haaransätze und Addon-Bärte umrechnen */
  async function faceToHead(img, sex, n = 1024) {
    const b = await body(sex), src = document.createElement('canvas'); src.width = src.height = n; const sg = src.getContext('2d', { willReadFrequently: true }); sg.drawImage(img, 0, 0, n, n);
    const s = sg.getImageData(0, 0, n, n).data, c = document.createElement('canvas'); c.width = c.height = n; const g = c.getContext('2d'), o = g.createImageData(n, n), d = o.data;
    for (const p of b.comps.find((x) => x.comp === 'head').parts) for (let t = 0; t < p.idx.length; t += 3) {
      const q = [0, 1, 2].map((k) => p.idx[t + k]); if (zoneOf(p.uv1[q[0] * 2 + 1]) !== 1) continue;
      const P = q.map((i) => [headX(p.uv1[i * 2] - 1) * n, (1 - (-p.uv1[i * 2 + 1] - 2)) * n]), U = q.map((i) => [p.uv[i * 2] * n, p.uv[i * 2 + 1] * n]);
      if (P.some(([x, y]) => x < -n * 0.2 || x > n * 1.2 || y < 0 || y > n)) continue;
      const det = (P[1][1] - P[2][1]) * (P[0][0] - P[2][0]) + (P[2][0] - P[1][0]) * (P[0][1] - P[2][1]); if (Math.abs(det) < 1e-6) continue;
      const x0 = Math.max(0, Math.floor(Math.min(...P.map((v) => v[0])) - 1)), x1 = Math.min(n - 1, Math.ceil(Math.max(...P.map((v) => v[0])) + 1)), y0 = Math.max(0, Math.floor(Math.min(...P.map((v) => v[1])) - 1)), y1 = Math.min(n - 1, Math.ceil(Math.max(...P.map((v) => v[1])) + 1));
      for (let y = y0; y <= y1; y++) for (let x = x0; x <= x1; x++) {
        const a = ((P[1][1] - P[2][1]) * (x + 0.5 - P[2][0]) + (P[2][0] - P[1][0]) * (y + 0.5 - P[2][1])) / det, e = ((P[2][1] - P[0][1]) * (x + 0.5 - P[2][0]) + (P[0][0] - P[2][0]) * (y + 0.5 - P[2][1])) / det, f = 1 - a - e;
        if (a < -0.02 || e < -0.02 || f < -0.02) continue;
        const u = Math.min(n - 1, Math.max(0, Math.round(a * U[0][0] + e * U[1][0] + f * U[2][0] - 0.5))), v = Math.min(n - 1, Math.max(0, Math.round(a * U[0][1] + e * U[1][1] + f * U[2][1] - 0.5))), i = (v * n + u) * 4, j = (y * n + x) * 4;
        d[j] = s[i]; d[j + 1] = s[i + 1]; d[j + 2] = s[i + 2]; d[j + 3] = s[i + 3];
      }
    }
    g.putImageData(o, 0, 0); return c;
  }
  // Haaransatz-Bilder von GTA liegen mit Mitte 0,5/0,5 und halber Größe 0,6 × 0,5 auf dem Kopf
  const SCALP = { x: 0.5, y: 0.5, w: 0.6, h: 0.5, r: 0 };
  const headX = (u) => (u - SCALP.x) / (SCALP.w * 2) + 0.5;

  // ================================================================ Original-Bilder aus GTA

  let cat = null; const imgs = new Map();
  async function catalog() { if (!cat) cat = await UI.call('skin:catalog', null, { busyText: 'GTA-Tattoos und -Bärte werden gelesen (einmalig) …' }); return cat; }
  /** Bilder zu Textur-Namen laden: Map Name → ImageBitmap */
  async function gtaImages(names) {
    const need = [...new Set(names.map((n) => n.toLowerCase()))].filter((n) => !imgs.has(n));
    if (need.length) {
      const r = await UI.call('skin:images', { names: need }, { quiet: true, busyText: need.length > 8 ? 'Bilder werden aus GTA geladen …' : undefined });
      if (r) for (const [n, b] of Object.entries(r)) imgs.set(n, await bitmap(b));
    }
    return imgs;
  }

  return { ZONES, HAIR, SCALP, SIZE, show, body, readParts, bitmap, isMask, stamp, paintZone, paintFace, clear, pick, pickHair, look, setHair, setTone, refresh, faceToHead, catalog, gtaImages, zoneOf, get api() { return api; } };
})();
