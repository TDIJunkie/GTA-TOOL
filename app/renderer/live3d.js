// Live-Editor – Rechenteil (Grafikkarte)
//
// Zwei Wege, ein Bild auf ein Modell zu bringen:
//  „In die Textur“ – das Bild wird wie mit einem Beamer auf die Oberfläche geworfen und in die echte Textur gerechnet
//                    (jedes Dreieck wird dafür an seiner UV-Stelle in die Textur gezeichnet).
//  „Aufkleber“     – das Bild bleibt ein eigenes, hauchdünnes Teil auf der Oberfläche (baut das Backend ein).
//
// Alle Lagen (Mitte, Richtung …) stehen im Raum des Hauptmodells, Achsen wie in three.js (x rechts, y oben, z = −GTA-y).
import * as THREE from './vendor/three/three.module.js';

const PREVIEW_MAX = 2048;
const V3 = (a) => new THREE.Vector3(a[0], a[1], a[2]);
const arr = (v) => [v.x, v.y, v.z];
export const BLEND = { normal: 0, multiply: 1, screen: 2, overlay: 3, color: 4 };

// ------------------------------------------------------------------ Shader

const COLOR_FN = `
uniform vec4 uAdj;    // Helligkeit, Kontrast, Sättigung, Farbton (rad)
uniform vec4 uMono;   // Farbe + an/aus
vec3 liveAdjust(vec3 c) {
  if (uAdj.w != 0.0) {
    vec3 k = vec3(0.57735027);
    float ca = cos(uAdj.w);
    c = c * ca + cross(k, c) * sin(uAdj.w) + k * dot(k, c) * (1.0 - ca);
  }
  c = mix(vec3(dot(c, vec3(0.299, 0.587, 0.114))), c, uAdj.z);
  c = (c - 0.5) * uAdj.y + 0.5 + uAdj.x;
  return clamp(mix(c, uMono.rgb, uMono.a), 0.0, 1.0);
}
vec4 liveImage(sampler2D img, vec2 uv) {
  vec4 c = texture(img, uv);           // Farbe ist mit Alpha vormultipliziert (sonst dunkle Ränder)
  if (c.a > 0.0) c.rgb /= c.a;
  c.rgb = liveAdjust(min(c.rgb, 1.0));
  return c;
}`;

const PROJECT_FN = `
uniform vec3 uC, uR, uU, uN, uHalf;
uniform float uMinDot, uSoft, uFlip;
vec4 liveProject(sampler2D img, vec3 p, vec3 n) {
  vec3 d = p - uC;
  vec3 q = vec3(dot(d, uR), dot(d, uU), dot(d, uN));
  vec2 e = q.xy / (2.0 * uHalf.xy);
  vec2 edge = clamp((0.5 - abs(e)) / max(fwidth(e), vec2(1e-6)) + 0.5, 0.0, 1.0);
  float f = dot(normalize(n), uN);
  float facing = uSoft > 0.0 ? smoothstep(uMinDot, uMinDot + uSoft, f) : step(uMinDot, f);
  vec2 uv = vec2(uFlip > 0.5 ? 0.5 - e.x : 0.5 + e.x, 0.5 - e.y);
  vec4 c = liveImage(img, uv);
  c.a *= facing * edge.x * edge.y * step(abs(q.z), uHalf.z);
  return c;
}`;

const HEAD = 'precision highp float;\nprecision highp int;\nprecision highp sampler2D;\n';
const QUAD_VERT = `${HEAD}in vec3 position; out vec2 vUv; void main() { vUv = position.xy * 0.5 + 0.5; gl_Position = vec4(position.xy, 0.0, 1.0); }`;
const uvVert = (attr) => `${HEAD}
in vec3 position; in vec3 normal; in vec2 ${attr};
uniform mat4 uToMain; uniform mat3 uNrm; uniform vec2 uTile;
out vec3 vP; out vec3 vN;
void main() {
  vP = (uToMain * vec4(position, 1.0)).xyz;
  vN = uNrm * normal;
  gl_Position = vec4((${attr} - uTile) * 2.0 - 1.0, 0.0, 1.0);
}`;

const raw = (vertexShader, fragmentShader, uniforms, extra = {}) => new THREE.RawShaderMaterial({
  glslVersion: THREE.GLSL3, vertexShader, fragmentShader, uniforms,
  depthTest: false, depthWrite: false, blending: THREE.NoBlending, side: THREE.DoubleSide, toneMapped: false, ...extra,
});
const projUniforms = () => ({
  uImg: { value: null }, uAdj: { value: new THREE.Vector4(0, 1, 1, 0) }, uMono: { value: new THREE.Vector4() },
  uC: { value: new THREE.Vector3() }, uR: { value: new THREE.Vector3() }, uU: { value: new THREE.Vector3() }, uN: { value: new THREE.Vector3() },
  uHalf: { value: new THREE.Vector3() }, uMinDot: { value: 0.1 }, uSoft: { value: 0.12 }, uFlip: { value: 0 },
});

// ------------------------------------------------------------------ Lage eines Bildes

/** Aktuelle Richtungen (rechts, oben, heraus) samt Drehung. */
export function axes(l) {
  const n = V3(l.n).normalize();
  const u = V3(l.up).addScaledVector(n, -V3(l.up).dot(n)).normalize().applyAxisAngle(n, l.rot || 0);
  return { n, u, r: new THREE.Vector3().crossVectors(u, n) };
}
export const depthOf = (l) => Math.max(0.015, (l.wrap ?? 0.35) * Math.max(l.w, l.h));

/** Ein Bild kann zusätzlich gespiegelt auf der anderen Seite sitzen (Schrift bleibt lesbar). */
function projectors(l) {
  const { n, u, r } = axes(l);
  const c = V3(l.c);
  const list = [{ c, n, u, r }];
  if (l.mirror) {
    const f = (v) => new THREE.Vector3(-v.x, v.y, v.z);
    const n2 = f(n), u2 = f(u);
    // Formen (Flammen, Pfeile …) werden echt gespiegelt, damit sie auf beiden Seiten nach vorne zeigen
    list.push({ c: f(c), n: n2, u: u2, r: new THREE.Vector3().crossVectors(u2, n2), flip: !!l.shape });
  }
  return list;
}

// ------------------------------------------------------------------ Engine

export class LiveEngine {
  /**
   * core: Viewer3D.core(), loadPixels({file,name,palFile,palName}) → { found, name, width, height, pixels, tint }
   * image(layer) → { id, canvas } (bereits ohne Hintergrund usw.)
   */
  constructor(core, { loadPixels, image, onTarget }) {
    Object.assign(this, { core, loadPixels, image, onTarget });
    this.prims = []; this.targets = new Map(); this.doc = { layers: [], res: {} };
    this.work = new Map(); this.imgTex = new Map(); this.stickers = new THREE.Group();
    this.dirtyStickers = true;
    this.cam = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 1);
    this.quad = new THREE.Mesh(new THREE.PlaneGeometry(2, 2)); this.quad.frustumCulled = false;
    this.tri = new THREE.Mesh(new THREE.BufferGeometry()); this.tri.frustumCulled = false;
    this.ray = new THREE.Raycaster();
    this.mats = {
      copy: raw(QUAD_VERT, `${HEAD}uniform sampler2D uBase; uniform vec2 uSize; uniform float uZeroA; in vec2 vUv; out vec4 o;
        void main() { vec4 c = ivec2(uSize) == textureSize(uBase, 0) ? texelFetch(uBase, ivec2(gl_FragCoord.xy), 0) : texture(uBase, vUv); o = uZeroA > 0.5 ? vec4(c.rgb, 0.0) : c; }`,
      { uBase: { value: null }, uSize: { value: new THREE.Vector2() }, uZeroA: { value: 0 } }),
      blend: raw(QUAD_VERT, `${HEAD}uniform sampler2D uPrev, uLayer, uCover; uniform int uMode, uBlend; uniform float uOpacity; uniform float uBleed; out vec4 o;
        float lum(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }
        vec3 clipColor(vec3 c) { float l = lum(c), n = min(c.r, min(c.g, c.b)), x = max(c.r, max(c.g, c.b));
          if (n < 0.0) c = l + (c - l) * l / (l - n); if (x > 1.0) c = l + (c - l) * (1.0 - l) / (x - l); return c; }
        vec3 bl(vec3 b, vec3 s) {
          if (uBlend == 1) return b * s;
          if (uBlend == 2) return b + s - b * s;
          if (uBlend == 3) return mix(2.0 * b * s, 1.0 - 2.0 * (1.0 - b) * (1.0 - s), step(0.5, b));
          if (uBlend == 4) return clipColor(s + (lum(b) - lum(s)));
          return s; }
        void main() {
          ivec2 p = ivec2(gl_FragCoord.xy), sz = textureSize(uLayer, 0);
          vec4 b = texelFetch(uPrev, p, 0), s = texelFetch(uLayer, p, 0);
          // Rand der UV-Inseln: Nachbarpixel übernehmen, damit an Nähten keine Lücken blitzen
          if (uBleed > 0.5 && texelFetch(uCover, p, 0).r < 0.001) {
            float best = 99.0; s = vec4(0.0);
            for (int y = -3; y <= 3; y++) for (int x = -3; x <= 3; x++) {
              ivec2 q = (p + ivec2(x, y) + sz) % sz; float d = float(x * x + y * y);
              if (d >= best || texelFetch(uCover, q, 0).r < 0.001) continue;
              best = d; s = texelFetch(uLayer, q, 0);
            }
          }
          s.a *= uOpacity;
          if (s.a <= 0.0) { o = b; return; }
          if (uMode == 1) {
            vec3 cs = mix(s.rgb, bl(b.rgb, s.rgb), b.a);
            float a = s.a + b.a * (1.0 - s.a);
            o = vec4((cs * s.a + b.rgb * b.a * (1.0 - s.a)) / a, a);
          } else o = vec4(mix(b.rgb, bl(b.rgb, s.rgb), s.a), uMode == 2 ? (s.a > 0.01 ? 1.0 : b.a) : b.a);
        }`,
      { uPrev: { value: null }, uLayer: { value: null }, uCover: { value: null }, uMode: { value: 0 }, uBlend: { value: 0 }, uOpacity: { value: 1 }, uBleed: { value: 1 } }),
      fill: raw(QUAD_VERT, `${HEAD}${COLOR_FN}
        uniform sampler2D uImg; uniform vec2 uOff; uniform float uRep, uRot, uFlip, uAsp; in vec2 vUv; out vec4 o;
        void main() { vec2 q = vUv - 0.5; q.x *= uAsp; float c = cos(uRot), s = sin(uRot); q = vec2(q.x * c + q.y * s, -q.x * s + q.y * c); if (uFlip > 0.5) q.x = -q.x;
          o = liveImage(uImg, q * uRep + 0.5 + uOff); }`,
      { uImg: { value: null }, uAdj: { value: new THREE.Vector4(0, 1, 1, 0) }, uMono: { value: new THREE.Vector4() }, uOff: { value: new THREE.Vector2() }, uRep: { value: 1 }, uRot: { value: 0 }, uFlip: { value: 0 }, uAsp: { value: 1 } }),
      show: raw(QUAD_VERT, `${HEAD}uniform sampler2D uPrev; uniform int uMode; out vec4 o;
        void main() { vec4 c = texelFetch(uPrev, ivec2(gl_FragCoord.xy), 0);
          vec3 l = mix(c.rgb / 12.92, pow((c.rgb + 0.055) / 1.055, vec3(2.4)), step(0.04045, c.rgb));   // die Zieltextur wandelt selbst nach sRGB
          o = vec4(l, uMode == 2 ? 1.0 : c.a); }`,
      { uPrev: { value: null }, uMode: { value: 0 } }),
      final: raw(QUAD_VERT, `${HEAD}uniform sampler2D uPrev, uBase; uniform vec2 uSize; in vec2 vUv; out vec4 o;
        void main() { vec4 c = texelFetch(uPrev, ivec2(gl_FragCoord.xy), 0);
          vec4 b = ivec2(uSize) == textureSize(uBase, 0) ? texelFetch(uBase, ivec2(gl_FragCoord.xy), 0) : texture(uBase, vUv);
          o = c.a > 0.5 ? vec4(c.rgb, 1.0) : b; }`,
      { uPrev: { value: null }, uBase: { value: null }, uSize: { value: new THREE.Vector2() } }),
      sticker: raw(QUAD_VERT, `${HEAD}${COLOR_FN}
        uniform sampler2D uImg; uniform float uFlip, uOpacity; in vec2 vUv; out vec4 o;
        void main() { o = liveImage(uImg, vec2(uFlip > 0.5 ? 1.0 - vUv.x : vUv.x, vUv.y)); o.a *= uOpacity; }`,
      { uImg: { value: null }, uAdj: { value: new THREE.Vector4(0, 1, 1, 0) }, uMono: { value: new THREE.Vector4() }, uFlip: { value: 0 }, uOpacity: { value: 1 } }),
      project: {}, cover: {},
    };
    for (const attr of ['uv', 'uv1']) {
      const base = () => ({ uToMain: { value: new THREE.Matrix4() }, uNrm: { value: new THREE.Matrix3() }, uTile: { value: new THREE.Vector2() } });
      this.mats.project[attr] = raw(uvVert(attr), `${HEAD}${COLOR_FN}${PROJECT_FN}
        uniform sampler2D uImg; in vec3 vP; in vec3 vN; out vec4 o;
        void main() { vec4 c = liveProject(uImg, vP, vN); if (c.a <= 0.0) discard; o = c; }`, { ...base(), ...projUniforms() });
      this.mats.cover[attr] = raw(uvVert(attr), `${HEAD}in vec3 vP; in vec3 vN; out vec4 o; void main() { o = vec4(1.0); }`, base());
    }
  }

  // ---------------------------------------------------------------- Modell

  /** Nach dem Laden: alle Flächen erfassen. main: { sources }, extras: [{ sources, editable }] */
  collect({ sources = [], extras = [] }) {
    const { main, extras: group, scene } = this.core;
    this.reset();
    main.updateMatrixWorld(true);
    if (group) group.updateMatrixWorld(true);
    this.root = main;
    this.mainInv = main.matrixWorld.clone().invert();
    const add = (root, src, editable, isMain) => root.traverse((m) => {
      const gta = m.isMesh && m.material && m.material.userData && m.material.userData.gta;
      if (!gta || !m.geometry.attributes.position) return;
      if (!m.geometry.attributes.normal) m.geometry.computeVertexNormals();
      const file = gta.src >= 0 ? src[gta.src] || null : null;
      const toMain = this.mainInv.clone().multiply(m.matrixWorld);
      m.geometry.computeBoundingSphere();
      const p = {
        mesh: m, geo: m.geometry, gta, file, editable, isMain, child: !!m.userData.child, toMain,
        nrm: new THREE.Matrix3().getNormalMatrix(toMain), sphere: m.geometry.boundingSphere.clone().applyMatrix4(toMain),
        attr: gta.uv === 1 && m.geometry.attributes.uv1 ? 'uv1' : 'uv',
        key: file && gta.tex ? `${file}|${gta.tex}`.toLowerCase() : null,
      };
      p.palFile = gta.palSrc >= 0 ? src[gta.palSrc] || null : null;
      p.livery = gta.kind === 'paint' && !!gta.tex;
      if (!p.geo.attributes[p.attr]) p.key = null;
      this.prims.push(p);
    });
    add(main, sources, true, true);
    if (group) group.children.forEach((root, i) => { const x = extras[i] || {}; add(root, x.sources || [], !!x.editable, false); });
    this.byMesh = new Map(this.prims.map((p) => [p.mesh, p]));
    const box = new THREE.Box3();
    for (const p of this.prims) if (p.editable) box.expandByObject(p.mesh);
    this.box = box;
    this.size = box.isEmpty() ? 1 : box.getSize(new THREE.Vector3()).length();
    scene.add(this.stickers);
  }

  /** Ganzes Interior als Untergrund (nur für Kollision, Texturen bleiben unberührt). box: Bereich der Räume (three-Achsen) */
  collectScene(root, box) {
    this.reset();
    root.updateMatrixWorld(true);
    this.root = root; this.mainInv = root.matrixWorld.clone().invert();
    for (const obj of root.children) obj.traverse((m) => {
      if (!m.isMesh || !m.geometry.attributes.position || obj.userData.entityId === undefined) return;
      const mat = Array.isArray(m.material) ? m.material[0] : m.material, gta = (mat && mat.userData && mat.userData.gta) || {};
      if (!m.geometry.boundingSphere) m.geometry.computeBoundingSphere();
      const toMain = this.mainInv.clone().multiply(m.matrixWorld);
      this.prims.push({
        mesh: m, geo: m.geometry, gta, file: null, editable: true, isMain: true, child: false, toMain, obj, key: null, attr: 'uv',
        nrm: new THREE.Matrix3().getNormalMatrix(toMain), sphere: m.geometry.boundingSphere.clone().applyMatrix4(toMain),
      });
    });
    this.byMesh = new Map(this.prims.map((p) => [p.mesh, p]));
    this.box = box; this.size = box.isEmpty() ? 10 : box.getSize(new THREE.Vector3()).length();
  }

  /** Welche ganzen UV-Kacheln benutzt diese Fläche? Viele = gekachelte Textur (Wand, Boden). */
  tilesOf(p) {
    if (p.tiles) return p.tiles;
    const uv = p.geo.attributes[p.attr], idx = p.geo.index, set = new Map();
    const n = idx ? idx.count : uv.count, at = (i) => (idx ? idx.getX(i) : i), e = 0.002;
    for (let i = 0; i + 2 < n && set.size <= 64; i += 3) {
      const a = at(i), b = at(i + 1), c = at(i + 2);
      const u = [uv.getX(a), uv.getX(b), uv.getX(c)], v = [uv.getY(a), uv.getY(b), uv.getY(c)];
      const u0 = Math.floor(Math.min(...u) + e), u1 = Math.ceil(Math.max(...u) - e), v0 = Math.floor(Math.min(...v) + e), v1 = Math.ceil(Math.max(...v) - e);
      if (u1 - u0 > 8 || v1 - v0 > 8) { p.tiled = true; continue; }
      for (let x = u0; x < Math.max(u1, u0 + 1); x++) for (let y = v0; y < Math.max(v1, v0 + 1); y++) set.set(`${x},${y}`, [x, y]);
    }
    p.tiles = [...set.values()];
    // mehr als ein Bild breit = das Muster wiederholt sich
    const xs = p.tiles.map((t) => t[0]), ys = p.tiles.map((t) => t[1]);
    if (p.tiles.length > 12 || Math.max(...xs) - Math.min(...xs) > 2 || Math.max(...ys) - Math.min(...ys) > 2) p.tiled = true;
    return p.tiles;
  }

  canPaint(p) {
    if (!p || !p.editable) return { ok: false, why: 'Dieses Teil kann hier nicht bearbeitet werden.' };
    if (!p.gta.tex) return { ok: false, why: p.gta.kind === 'paint' ? 'Das ist normaler Autolack ohne eigene Textur.' : 'Diese Fläche hat keine eigene Textur im Paket (sie kommt aus dem Spiel).' };
    if (!p.key) return { ok: false, why: 'Die Textur dieser Fläche gehört nicht zu deinen Dateien.' };
    this.tilesOf(p);
    return { ok: true, tiled: !!p.tiled };
  }

  target(p) {
    if (!p || !p.key) return null;
    let t = this.targets.get(p.key);
    if (t) return t;
    const { file, gta } = p;
    t = { key: p.key, file, name: gta.tex, w: gta.w, h: gta.h, mode: p.livery ? 1 : 0, livery: p.livery, prims: this.prims.filter((x) => x.key === p.key && x.editable), covers: new Map(), state: 'idle', maps: new Map() };
    if (p.palFile) t.pal = { palFile: p.palFile, palName: gta.pal };
    this.targets.set(p.key, t);
    return t;
  }

  async load(t) {
    if (t.state !== 'idle') return t.promise;
    t.state = 'loading';
    t.promise = (async () => {
      const px = await this.loadPixels({ file: t.file, name: t.name, ...(t.pal || {}) });
      if (this.targets.get(t.key) !== t) return;   // inzwischen geschlossen
      if (!px || !px.found) { t.state = 'failed'; if (this.onTarget) this.onTarget(t); return; }
      t.px = this.pixelTextures(px);
      if (px.tint) t.mode = 2;
      t.w = px.width; t.h = px.height; t.format = px.format;
      t.state = 'ready'; t.dirty = true;
      if (this.onTarget) this.onTarget(t);
    })();
    return t.promise;
  }

  pixelTextures(px) {
    const make = (data) => {
      const x = new THREE.DataTexture(new Uint8Array(data.buffer, data.byteOffset, data.byteLength), px.width, px.height, THREE.RGBAFormat, THREE.UnsignedByteType);
      x.colorSpace = THREE.NoColorSpace; x.minFilter = x.magFilter = THREE.LinearFilter; x.wrapS = x.wrapT = THREE.RepeatWrapping; x.generateMipmaps = false; x.needsUpdate = true;
      return x;
    };
    return { base: make(px.pixels), tint: px.tint ? make(px.tint) : null, width: px.width, height: px.height, name: px.name };
  }
  static dropPixels(p) { if (p) { p.base.dispose(); if (p.tint) p.tint.dispose(); } }

  // ---------------------------------------------------------------- Zeichnen

  imageTexture(l, repeat) {
    const im = this.image(l);
    if (!im) return null;
    const key = `${im.id}|${repeat ? 'r' : 'c'}`;
    let t = this.imgTex.get(key);
    if (!t) {
      t = new THREE.CanvasTexture(im.canvas);
      t.flipY = false; t.premultiplyAlpha = true; t.colorSpace = THREE.NoColorSpace;
      t.wrapS = t.wrapT = repeat ? THREE.RepeatWrapping : THREE.ClampToEdgeWrapping;
      t.minFilter = THREE.LinearMipmapLinearFilter; t.magFilter = THREE.LinearFilter; t.anisotropy = 8;
      this.imgTex.set(key, t);
      // alte Fassungen (z. B. beim Tippen eines Textes) nicht ewig im Grafikspeicher halten
      const drop = (k) => { this.imgTex.get(k).dispose(); this.imgTex.delete(k); };
      if (this.imgTex.size > 40) drop(this.imgTex.keys().next().value);
      const drawn = [...this.imgTex.keys()].filter((k) => k[0] === 's');   // Formen entstehen beim Einstellen laufend neu
      if (drawn.length > 14) drop(drawn[0]);
    } else { this.imgTex.delete(key); this.imgTex.set(key, t); }
    return t;
  }

  colorUniforms(u, l) {
    const a = l.adj || {};
    u.uAdj.value.set(a.b || 0, 1 + (a.c || 0), 1 + (a.s || 0), ((a.h || 0) * Math.PI) / 180);
    if (l.mono) { const c = new THREE.Color(); c.setStyle(l.mono, THREE.LinearSRGBColorSpace); u.uMono.value.set(c.r, c.g, c.b, 1); } else u.uMono.value.set(0, 0, 0, 0);
  }
  projUniforms(u, l, p, tex, soft) {
    u.uImg.value = tex; this.colorUniforms(u, l);
    u.uC.value.copy(p.c); u.uR.value.copy(p.r); u.uU.value.copy(p.u); u.uN.value.copy(p.n);
    u.uHalf.value.set(l.w / 2, l.h / 2, depthOf(l)); u.uMinDot.value = soft ? 0.08 : 0.15; u.uSoft.value = soft ? 0.12 : 0; u.uFlip.value = !l.flip !== !p.flip ? 1 : 0;
  }

  rt(w, h, opt = {}) {
    return new THREE.WebGLRenderTarget(w, h, { depthBuffer: false, stencilBuffer: false, minFilter: THREE.NearestFilter, magFilter: THREE.NearestFilter, generateMipmaps: false, colorSpace: THREE.NoColorSpace, ...opt });
  }
  pool(w, h) {
    const k = `${w}x${h}`;
    if (!this.work.has(k)) this.work.set(k, { a: this.rt(w, h), b: this.rt(w, h), l: this.rt(w, h) });
    return this.work.get(k);
  }
  freePool(w, h) { const k = `${w}x${h}`, p = this.work.get(k); if (p) { p.a.dispose(); p.b.dispose(); p.l.dispose(); this.work.delete(k); } }

  /** Zeichnet ungestört vom übrigen Zustand des Renderers. */
  gpu(fn) {
    const r = this.core.renderer, old = { t: r.getRenderTarget(), a: r.autoClear, c: r.getClearColor(new THREE.Color()), ca: r.getClearAlpha(), s: r.shadowMap.autoUpdate };
    r.autoClear = false; r.setClearColor(0x000000, 0); r.shadowMap.autoUpdate = false;
    try { return fn(r); } finally { r.setRenderTarget(old.t); r.autoClear = old.a; r.setClearColor(old.c, old.ca); r.shadowMap.autoUpdate = old.s; }
  }
  drawQuad(r, target, mat) { this.quad.material = mat; mat.uniformsNeedUpdate = true; r.setRenderTarget(target); r.render(this.quad, this.cam); }
  drawPrims(r, target, prims, mats) {
    r.setRenderTarget(target);
    for (const p of prims) {
      const mat = mats[p.attr];
      this.tri.geometry = p.geo; this.tri.material = mat;
      mat.uniforms.uToMain.value.copy(p.toMain); mat.uniforms.uNrm.value.copy(p.nrm);
      for (const [x, y] of this.tilesOf(p)) { mat.uniforms.uTile.value.set(x, y); mat.uniformsNeedUpdate = true; r.render(this.tri, this.cam); }
    }
  }
  cover(r, t, w, h) {
    const k = `${w}x${h}`;
    if (!t.covers.has(k)) {
      const c = this.rt(w, h);
      r.setRenderTarget(c); r.clear();
      this.drawPrims(r, c, t.prims, this.mats.cover);
      t.covers.set(k, c);
    }
    return t.covers.get(k);
  }

  layersOf(t) {
    return this.doc.layers.filter((l) => l.visible !== false && l.kind === 'paint'
      && (l.target === t.key || (l.type !== 'fill' && l.spread && !t.livery && !t.prims.every((p) => p.gta.decal))));
  }
  static touches(p, l, pr) { return p.sphere.center.distanceTo(pr.c) <= p.sphere.radius + Math.hypot(l.w / 2, l.h / 2, depthOf(l)); }

  /** Alle Ebenen über die Grundtextur rechnen. Ergebnis liegt im zurückgegebenen Puffer. */
  compose(r, t, px, w, h) {
    const p = this.pool(w, h), m = this.mats;
    let a = p.a, b = p.b;
    const tint = t.mode === 2 && px.tint;
    m.copy.uniforms.uBase.value = tint ? px.tint : px.base; m.copy.uniforms.uSize.value.set(w, h); m.copy.uniforms.uZeroA.value = tint ? 1 : 0;
    this.drawQuad(r, a, m.copy);
    for (const l of this.layersOf(t)) {
      const fill = l.type === 'fill';
      const tex = this.imageTexture(l, fill);
      if (!tex) continue;
      r.setRenderTarget(p.l); r.clear();
      if (fill) {
        const u = m.fill.uniforms;
        u.uImg.value = tex; this.colorUniforms(u, l);
        u.uOff.value.set((l.off || [0, 0])[0], (l.off || [0, 0])[1]); u.uRep.value = l.rep || 1; u.uRot.value = l.rot || 0; u.uFlip.value = l.flip ? 1 : 0; u.uAsp.value = l.shape ? w / h : 1;
        this.drawQuad(r, p.l, m.fill);
      } else {
        let any = false;
        for (const pr of projectors(l)) {
          const prims = t.prims.filter((x) => LiveEngine.touches(x, l, pr));
          if (!prims.length) continue;
          any = true;
          for (const k of ['uv', 'uv1']) this.projUniforms(m.project[k].uniforms, l, pr, tex, true);
          this.drawPrims(r, p.l, prims, m.project);
        }
        if (!any) continue;
      }
      const u = m.blend.uniforms;
      u.uPrev.value = a.texture; u.uLayer.value = p.l.texture; u.uCover.value = fill ? p.l.texture : this.cover(r, t, w, h).texture;
      u.uMode.value = tint ? 2 : t.mode === 1 ? 1 : 0; u.uBlend.value = BLEND[l.blend] || 0; u.uOpacity.value = l.opacity ?? 1; u.uBleed.value = fill ? 0 : 1;
      this.drawQuad(r, b, m.blend);
      [a, b] = [b, a];
    }
    return a;
  }

  previewSize(t) {
    const [w, h] = this.doc.res[t.key] || [t.w, t.h];
    const f = Math.min(1, PREVIEW_MAX / Math.max(w, h));
    return [Math.max(4, Math.round(w * f)), Math.max(4, Math.round(h * f))];
  }

  refresh(t) {
    const [w, h] = this.previewSize(t);
    if (!t.disp || t.disp.width !== w || t.disp.height !== h) {
      const old = t.disp;
      t.disp = this.rt(w, h, { minFilter: THREE.LinearMipmapLinearFilter, magFilter: THREE.LinearFilter, generateMipmaps: true, colorSpace: THREE.SRGBColorSpace });
      const x = t.disp.texture;
      x.wrapS = x.wrapT = THREE.RepeatWrapping; x.anisotropy = 8;
      for (const p of t.prims) {
        const mat = p.livery ? p.mesh.material.userData.liveryMaterial : p.mesh.material;
        if (!mat) continue;
        if (!t.maps.has(mat)) { t.maps.set(mat, mat.map); x.channel = mat.map ? mat.map.channel : p.attr === 'uv1' ? 1 : 0; } else x.channel = old ? old.texture.channel : 0;
        mat.map = x; mat.needsUpdate = true;
      }
      if (old) old.dispose();
    }
    this.gpu((r) => {
      const res = this.compose(r, t, t.px, w, h);
      this.mats.show.uniforms.uPrev.value = res.texture; this.mats.show.uniforms.uMode.value = t.mode === 2 && t.px.tint ? 2 : 0;
      this.drawQuad(r, t.disp, this.mats.show);
      r.setRenderTarget(null);   // hier entstehen die verkleinerten Stufen
    });
  }

  // ---------------------------------------------------------------- Aufkleber-Vorschau

  /** Flächen, auf denen dieser Aufkleber sitzen darf (lack = nur Autolack, also keine Scheiben, Lampen, Sitze …). */
  stickerPrims(l) { return this.prims.filter((p) => p.isMain && !p.child && !p.gta.decal && (!l || !l.lack || p.gta.kind === 'paint')); }

  stickerMaterial() {
    const uniforms = { ...projUniforms(), uMainInv: { value: this.mainInv } };
    const m = new THREE.MeshStandardMaterial({ transparent: true, depthWrite: false, roughness: 0.45, metalness: 0, polygonOffset: true, polygonOffsetFactor: -2, polygonOffsetUnits: -2 });
    m.userData.u = uniforms;
    m.customProgramCacheKey = () => 'live-aufkleber';
    m.onBeforeCompile = (s) => {
      Object.assign(s.uniforms, uniforms);
      s.vertexShader = s.vertexShader.replace('#include <common>', '#include <common>\nuniform mat4 uMainInv; varying vec3 vLiveP; varying vec3 vLiveN;')
        .replace('#include <begin_vertex>', '#include <begin_vertex>\nvLiveP = (uMainInv * modelMatrix * vec4(position, 1.0)).xyz; vLiveN = mat3(uMainInv) * mat3(modelMatrix) * normal;');
      s.fragmentShader = s.fragmentShader.replace('#include <common>', `#include <common>\nvarying vec3 vLiveP; varying vec3 vLiveN; uniform sampler2D uImg;\n${COLOR_FN}${PROJECT_FN}`)
        .replace('#include <map_fragment>', `vec4 liveC = liveProject(uImg, vLiveP, vLiveN); if (liveC.a < 0.004) discard;
          diffuseColor = vec4(mix(liveC.rgb / 12.92, pow((liveC.rgb + 0.055) / 1.055, vec3(2.4)), step(0.04045, liveC.rgb)), liveC.a * opacity);`);
    };
    return m;
  }

  syncStickers() {
    const want = [];
    this.doc.layers.forEach((l, i) => {
      if (l.visible === false || l.kind !== 'sticker') return;
      const tex = this.imageTexture(l, false);
      if (tex) projectors(l).forEach((pr, k) => want.push({ id: `${l.id}/${k}`, l, pr, tex, order: 2 + i }));
    });
    const have = new Map(this.stickers.children.map((g) => [g.name, g]));
    for (const w of want) {
      let g = have.get(w.id);
      if (!g) { g = new THREE.Group(); g.name = w.id; g.userData.mat = this.stickerMaterial(); this.stickers.add(g); }
      have.delete(w.id);
      const mat = g.userData.mat;
      this.projUniforms(mat.userData.u, w.l, w.pr, w.tex, false);
      mat.opacity = w.l.opacity ?? 1;
      const prims = this.stickerPrims(w.l).filter((p) => LiveEngine.touches(p, w.l, w.pr));
      const sig = prims.map((p) => p.mesh.id).join();
      if (g.userData.sig !== sig) {
        g.clear(); g.userData.sig = sig;
        for (const p of prims) {
          const m = new THREE.Mesh(p.geo, mat);
          m.matrixAutoUpdate = false; m.matrix.copy(p.mesh.matrixWorld);
          g.add(m);
        }
      }
      for (const m of g.children) m.renderOrder = w.order;
    }
    for (const g of have.values()) { g.userData.mat.dispose(); this.stickers.remove(g); }
  }

  // ---------------------------------------------------------------- Takt

  /** Dokument geändert (layer = nur diese Ebene wurde bewegt – alle Texturen, die sie berührt oder berührt hat, neu). */
  touch() {
    this.dirtyStickers = true;
    for (const l of this.doc.layers) {
      if (l.kind !== 'paint' || l.visible === false) continue;
      if (l.type === 'fill' || !l.spread) { const p = this.prims.find((x) => x.key === l.target && x.editable); const t = p && this.target(p); if (t) this.load(t); continue; }
      for (const pr of projectors(l)) for (const p of this.prims) {
        if (p.editable && p.key && !p.livery && LiveEngine.touches(p, l, pr) && (!p.gta.decal || p.key === l.target)) this.load(this.target(p));
      }
    }
    for (const t of this.targets.values()) t.dirty = true;
    this.core.invalidate();
  }

  before() {
    if (this.dirtyStickers) { this.dirtyStickers = false; this.syncStickers(); this.core.invalidate(); }
    for (const t of this.targets.values()) {
      if (!t.dirty || t.state !== 'ready') continue;
      t.dirty = false;
      const sig = JSON.stringify([this.layersOf(t), this.doc.res[t.key]]);
      if (sig === t.sig) continue;   // diese Textur ist gar nicht betroffen
      t.sig = sig;
      this.refresh(t); this.core.invalidate();
    }
  }
  /** Bild einer Ebene wurde neu berechnet (gleiche Einstellungen, anderer Inhalt). */
  imageChanged() { for (const t of this.targets.values()) t.sig = null; this.touch(); }

  // ---------------------------------------------------------------- Zeigen & Messen

  /** Kamera von vorne auf den bearbeitbaren Teil (z. B. nur die Jacke, nicht den ganzen Körper). */
  lookAtModel(dir = [0.75, 0.38, 0.85]) {
    const { camera, controls } = this.core;
    if (!this.box || this.box.isEmpty()) return;
    const c = this.box.getCenter(new THREE.Vector3()), r = Math.max(0.05, this.size / 2);
    const dist = (r / Math.sin((camera.fov * Math.PI) / 360)) * 0.95;
    camera.position.copy(c).add(V3(dir).normalize().multiplyScalar(dist));
    camera.near = Math.max(0.004, dist / 200); camera.far = dist * 40; camera.updateProjectionMatrix();
    controls.target.copy(c); controls.minDistance = r * 0.25; controls.maxDistance = dist * 6; controls.update();
    this.core.invalidate();
  }

  alphaAt(p, uv) {
    const mat = p.livery ? null : p.mesh.material;
    if (!mat || p.gta.kind !== 'alpha' || !uv) return 1;
    if (!p.alpha) {
      p.alpha = { n: 0 };
      const t = p.key && this.targets.get(p.key), map = (t && t.maps.get(mat)) || mat.map, im = map && map.image;
      if (im && im.width) {
        const c = document.createElement('canvas'); c.width = c.height = 256;
        const g = c.getContext('2d', { willReadFrequently: true });
        try { g.drawImage(im, 0, 0, 256, 256); p.alpha = { n: 256, d: g.getImageData(0, 0, 256, 256).data }; } catch { /* dann eben ohne */ }
      }
    }
    if (!p.alpha.n) return 1;
    const f = (x) => Math.min(255, Math.floor((x - Math.floor(x)) * 256));
    return p.alpha.d[(f(uv.y) * 256 + f(uv.x)) * 4 + 3] / 255;
  }

  ndc(x, y) {
    const r = this.core.renderer.domElement.getBoundingClientRect();
    return new THREE.Vector2(((x - r.left) / r.width) * 2 - 1, -((y - r.top) / r.height) * 2 + 1);
  }

  /** Bearbeitbare Fläche unter dem Zeiger (Bildschirm-Koordinaten). */
  pick(x, y) {
    this.ray.setFromCamera(this.ndc(x, y), this.core.camera);
    const hits = this.ray.intersectObjects(this.prims.filter((p) => p.editable && p.mesh.visible && (!p.obj || p.obj.visible)).map((p) => p.mesh), false);
    let decal = null, found = null;
    for (const h of hits) {
      const p = this.byMesh.get(h.object), uv = p.attr === 'uv1' ? h.uv1 : h.uv;
      if (decal && h.distance - decal.h.distance > 0.03) break;
      if (this.alphaAt(p, uv) < 0.1) continue;
      if (p.gta.decal) { decal = decal || { h, p, uv }; continue; }
      found = { h, p, uv }; break;
    }
    found = found || decal;
    if (!found) return null;
    const { h, p, uv } = found;
    const n = (h.normal || h.face.normal).clone().applyMatrix3(p.nrm).normalize();
    const dir = this.ray.ray.direction.clone().transformDirection(this.mainInv);
    if (n.dot(dir) > 0) n.negate();
    return { prim: p, point: h.point.clone().applyMatrix4(this.mainInv), normal: n, uv: uv ? uv.clone() : null, face: h.face, distance: h.distance };
  }

  /** „Oben“ für ein Bild auf einer Fläche: senkrecht an Wänden, auf liegenden Flächen wie die Kamera schaut. */
  upFor(n, prev) {
    let up = new THREE.Vector3(0, 1, 0);
    if (Math.abs(n.y) > 0.85) up = prev ? V3(prev) : new THREE.Vector3(0, 1, 0).applyQuaternion(this.core.camera.quaternion);
    up.addScaledVector(n, -up.dot(n));
    if (up.lengthSq() < 1e-4) { up.set(0, 1, 0).applyQuaternion(this.core.camera.quaternion); up.addScaledVector(n, -up.dot(n)); }
    if (up.lengthSq() < 1e-4) up.set(1, 0, 0).addScaledVector(n, -n.x);
    return arr(up.normalize());
  }
  place(l, hit) { l.c = arr(hit.point); l.n = arr(hit.normal); l.up = l.along ? this.upAlong(hit.normal, l.up) : this.upFor(hit.normal, l.up); }

  /** Wie upFor, aber für Streifen: auf liegenden Flächen (Dach, Haube) immer der Länge nach statt schräg zur Kamera. */
  upAlong(n, prev) {
    if (Math.abs(n.y) <= 0.7) return this.upFor(n, null);
    if (prev && Math.abs(V3(prev).normalize().dot(n)) < 0.6) return this.upFor(n, prev);
    const s = this.box.getSize(new THREE.Vector3()), r = s.x > s.z ? new THREE.Vector3(1, 0, 0) : new THREE.Vector3(0, 0, 1);
    if (r.dot(new THREE.Vector3(1, 0, 0).applyQuaternion(this.core.camera.quaternion)) < 0) r.negate();
    r.addScaledVector(n, -r.dot(n)).normalize();
    return arr(new THREE.Vector3().crossVectors(n, r));
  }

  /**
   * Streifen der Länge nach über das ganze Modell ziehen. Mitte und Tiefe werden so gewählt, dass genau die äußere
   * Oberfläche getroffen wird (Haube, Dach und Heck liegen verschieden hoch, die andere Seite und Innenteile zählen nicht).
   */
  fullLength(l) {
    const { n, u, r } = axes(l), c = V3(l.c), half = l.h / 2, bins = 256, R = this.size * 1.2;
    const prims = l.kind === 'sticker' ? this.stickerPrims(l) : this.prims.filter((p) => p.editable && p.key && (p.key === l.target || (l.spread && !p.livery && !p.gta.decal)));
    const size = this.box.getSize(new THREE.Vector3()), reach = 0.45 * (Math.abs(size.x * n.x) + Math.abs(size.y * n.y) + Math.abs(size.z * n.z)), cell = this.size / 160;
    const top = new Float32Array(bins).fill(-Infinity), v = new THREE.Vector3(), q = new THREE.Vector3();
    let lo = Infinity, hi = -Infinity;
    for (const p of prims) {
      const pos = p.geo.attributes.position, nor = p.geo.attributes.normal, idx = p.geo.index, count = pos.count, L = new Float32Array(count * 4);
      for (let i = 0; i < count; i++) {
        v.fromBufferAttribute(pos, i).applyMatrix4(p.toMain).sub(c);
        L[i * 4] = v.dot(r); L[i * 4 + 1] = v.dot(u); L[i * 4 + 2] = v.dot(n);
        L[i * 4 + 3] = q.fromBufferAttribute(nor, i).applyMatrix3(p.nrm).normalize().dot(n);
      }
      const total = idx ? idx.count : count;
      for (let t = 0; t + 2 < total; t += 3) {
        const a = (idx ? idx.getX(t) : t) * 4, b = (idx ? idx.getX(t + 1) : t + 1) * 4, d = (idx ? idx.getX(t + 2) : t + 2) * 4;
        if (L[a + 3] + L[b + 3] + L[d + 3] < 0.45) continue;
        if (Math.min(L[a + 1], L[b + 1], L[d + 1]) > half || Math.max(L[a + 1], L[b + 1], L[d + 1]) < -half) continue;
        const span = Math.max(Math.abs(L[a] - L[b]), Math.abs(L[b] - L[d]), Math.abs(L[a] - L[d]), Math.abs(L[a + 1] - L[b + 1]), Math.abs(L[b + 1] - L[d + 1]), Math.abs(L[a + 1] - L[d + 1]));
        const k = Math.min(60, Math.max(1, Math.ceil(span / Math.min(cell, half / 2))));
        for (let i = 0; i <= k; i++) for (let j = 0; j <= k - i; j++) {
          const wa = i / k, wb = j / k, wd = 1 - wa - wb, y = L[a + 1] * wa + L[b + 1] * wb + L[d + 1] * wd;
          if (y > half || y < -half) continue;
          const z = L[a + 2] * wa + L[b + 2] * wb + L[d + 2] * wd;
          if (Math.abs(z) > reach) continue;
          const x = L[a] * wa + L[b] * wb + L[d] * wd, e = Math.min(bins - 1, Math.max(0, Math.floor(((x + R) / (2 * R)) * bins)));
          if (x < lo) lo = x; if (x > hi) hi = x;
          if (z > top[e]) top[e] = z;
        }
      }
    }
    if (!(hi > lo)) return false;
    const zs = [...top].filter((z) => z > -Infinity), z0 = Math.min(...zs), z1 = Math.max(...zs);
    l.c = arr(c.addScaledVector(r, (lo + hi) / 2).addScaledVector(n, (z0 + z1) / 2));
    l.w = hi - lo;
    l.wrap = ((z1 - z0) / 2 + this.size * 0.006) / Math.max(l.w, l.h);
    return true;
  }

  /** Sichtbare Höhe (Meter) in dieser Entfernung. */
  viewHeight(distance) { return 2 * distance * Math.tan((this.core.camera.fov * Math.PI) / 360); }

  /** Wird diese Stelle der Textur noch woanders auf dem Modell benutzt (gespiegelt/gekachelt)? */
  repeats(hit) {
    const p0 = hit.prim;
    if (!hit.uv || !p0.key) return false;
    const fr = (x) => x - Math.floor(x), U = fr(hit.uv.x), V = fr(hit.uv.y), v = new THREE.Vector3(), q = new THREE.Vector3();
    for (const p of this.prims) {
      if (p.key !== p0.key || !p.editable) continue;
      const uv = p.geo.attributes[p.attr], pos = p.geo.attributes.position, idx = p.geo.index, n = idx ? idx.count : uv.count;
      for (let i = 0; i + 2 < n; i += 3) {
        const a = idx ? idx.getX(i) : i, b = idx ? idx.getX(i + 1) : i + 1, c = idx ? idx.getX(i + 2) : i + 2;
        let ax = uv.getX(a), ay = uv.getY(a), bx = uv.getX(b), by = uv.getY(b), cx = uv.getX(c), cy = uv.getY(c);
        const ox = Math.floor(Math.min(ax, bx, cx) + 1e-4), oy = Math.floor(Math.min(ay, by, cy) + 1e-4);
        ax -= ox; bx -= ox; cx -= ox; ay -= oy; by -= oy; cy -= oy;
        const d = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
        if (Math.abs(d) < 1e-12) continue;
        for (let k = 0; k < 4; k++) {
          const u = U + (k & 1), w = V + (k >> 1);
          const wa = ((by - cy) * (u - cx) + (cx - bx) * (w - cy)) / d, wb = ((cy - ay) * (u - cx) + (ax - cx) * (w - cy)) / d, wc = 1 - wa - wb;
          if (wa < -1e-4 || wb < -1e-4 || wc < -1e-4) continue;
          q.set(0, 0, 0).addScaledVector(v.fromBufferAttribute(pos, a), wa).addScaledVector(v.fromBufferAttribute(pos, b), wb).addScaledVector(v.fromBufferAttribute(pos, c), wc).applyMatrix4(p.toMain);
          if (q.distanceTo(hit.point) > 0.03) return true;
        }
      }
    }
    return false;
  }

  /** Texturpixel je Meter an der getroffenen Stelle. */
  density(hit) {
    const p = hit.prim, t = this.target(p);
    if (!t || !hit.face) return 0;
    const uv = p.geo.attributes[p.attr], pos = p.geo.attributes.position, { a, b, c } = hit.face;
    const v = (i) => new THREE.Vector3().fromBufferAttribute(pos, i).applyMatrix4(p.toMain);
    const A = v(a), area = v(b).sub(A).cross(v(c).sub(A)).length();
    const ua = Math.abs((uv.getX(b) - uv.getX(a)) * (uv.getY(c) - uv.getY(a)) - (uv.getX(c) - uv.getX(a)) * (uv.getY(b) - uv.getY(a)));
    return area > 0 ? Math.sqrt((ua * t.w * t.h) / area) : 0;
  }

  /** Bildschirmpunkt eines Punktes im Modellraum (relativ zur 3D-Fläche). */
  screen(v) {
    const r = this.core.renderer.domElement.getBoundingClientRect();
    const p = v.clone().applyMatrix4(this.root.matrixWorld).project(this.core.camera);
    return { x: ((p.x + 1) / 2) * r.width, y: ((1 - p.y) / 2) * r.height, behind: p.z > 1 };
  }
  /** Rahmen einer Ebene auf dem Bildschirm. */
  frame(l) {
    if (!this.core.main || !this.root || !l || l.type === 'fill' || !l.c) return null;
    const { n, u, r } = axes(l), c = V3(l.c);
    const at = (x, y) => this.screen(c.clone().addScaledVector(r, x * l.w / 2).addScaledVector(u, y * l.h / 2));
    const cam = this.core.camera.position.clone().applyMatrix4(this.mainInv);
    return { center: at(0, 0), corners: [at(-1, 1), at(1, 1), at(1, -1), at(-1, -1)], sides: [at(0, 1), at(1, 0), at(0, -1), at(-1, 0)], facing: n.dot(cam.sub(c)) > 0 };
  }
  /** Liegt der Punkt innerhalb des Bildes? */
  inside(l, point, normal) {
    if (l.type === 'fill') return false;
    return projectors(l).some((p) => {
      const d = point.clone().sub(p.c);
      return Math.abs(d.dot(p.r)) <= l.w / 2 && Math.abs(d.dot(p.u)) <= l.h / 2 && Math.abs(d.dot(p.n)) <= depthOf(l) && normal.dot(p.n) > 0;
    });
  }

  // ---------------------------------------------------------------- Ergebnis

  read(r, rt) {
    const px = new Uint8Array(rt.width * rt.height * 4);
    r.readRenderTargetPixels(rt, 0, 0, rt.width, rt.height, px);
    return px;
  }

  /** Alles fertig rechnen. partners(target) → weitere Dateien, die dieselbe Änderung bekommen ([{ file, name }]). */
  async bake({ partners = () => [], onStep = () => {} } = {}) {
    const textures = [], failed = [];
    for (const t of this.targets.values()) {
      if (!this.layersOf(t).length) continue;
      await this.load(t);
      if (t.state !== 'ready') { failed.push(t.name); continue; }
      const res = this.doc.res[t.key];
      for (const f of [{ file: t.file, name: t.name, own: true }, ...partners(t)]) {
        onStep(f.name || t.name);
        let px = t.px;
        if (!f.own) {
          const got = await this.loadPixels({ file: f.file, name: f.name || '', ...(t.pal || {}) });
          if (!got || !got.found) continue;
          px = this.pixelTextures(got);
        }
        const k = res ? res[0] / t.w : 1, max = Math.min(8192, this.core.renderer.capabilities.maxTextureSize);
        const w = Math.min(max, Math.round(px.width * k)), h = Math.min(max, Math.round(px.height * k));
        const pixels = this.gpu((r) => {
          let out = this.compose(r, t, px, w, h);
          if (t.mode === 2 && px.tint) {
            const p = this.pool(w, h), dst = out === p.a ? p.b : p.a, u = this.mats.final.uniforms;
            u.uPrev.value = out.texture; u.uBase.value = px.base; u.uSize.value.set(w, h);
            this.drawQuad(r, dst, this.mats.final); out = dst;
          }
          return this.read(r, out);
        });
        const [pw, ph] = this.previewSize(t);
        if (w !== pw || h !== ph) { this.freePool(w, h); const c = t.covers.get(`${w}x${h}`); if (c) { c.dispose(); t.covers.delete(`${w}x${h}`); } }
        textures.push({ file: f.file, name: px.name || f.name || t.name, width: w, height: h, bleed: t.mode === 1, pixels });
        if (!f.own) LiveEngine.dropPixels(px);
      }
    }
    const stickers = [];
    const gta = (v) => [v.x, -v.z, v.y];
    const pow2 = (x, max) => Math.min(max, Math.max(64, 2 ** Math.ceil(Math.log2(x) - 0.2)));
    for (const l of this.doc.layers) {
      if (l.kind !== 'sticker' || l.visible === false) continue;
      const im = this.image(l), tex = this.imageTexture(l, false);
      if (!im || !tex) continue;
      onStep('Aufkleber');
      const max = l.shape ? 2048 : 1024, w = pow2(im.canvas.width, max), h = pow2(im.canvas.height, max), rt = this.rt(w, h), u = this.mats.sticker.uniforms;
      u.uImg.value = tex; this.colorUniforms(u, l); u.uFlip.value = l.flip ? 1 : 0; u.uOpacity.value = l.opacity ?? 1;
      const pixels = this.gpu((r) => { this.drawQuad(r, rt, this.mats.sticker); return this.read(r, rt); });
      rt.dispose();
      const first = stickers.length;
      projectors(l).forEach((p, k) => stickers.push({ sameAs: k ? first : -1, width: w, height: h, paintOnly: !!l.lack, center: gta(p.c), right: gta(p.flip ? p.r.clone().negate() : p.r), up: gta(p.u), normal: gta(p.n), w: l.w, h: l.h, depth: depthOf(l), minDot: 0.15, pixels: k ? new Uint8Array(0) : pixels }));
    }
    return { textures, stickers, failed };
  }

  // ---------------------------------------------------------------- Aufräumen

  reset() {
    for (const t of this.targets.values()) {
      for (const [mat, map] of t.maps) { mat.map = map; mat.needsUpdate = true; }
      if (t.disp) t.disp.dispose();
      for (const c of t.covers.values()) c.dispose();
      LiveEngine.dropPixels(t.px);
    }
    this.targets.clear(); this.prims = []; this.byMesh = new Map(); this.root = null;
    for (const g of [...this.stickers.children]) { g.userData.mat.dispose(); this.stickers.remove(g); }
    if (this.stickers.parent) this.stickers.parent.remove(this.stickers);
    this.dirtyStickers = true;
  }
  dispose() {
    this.reset();
    for (const p of this.work.values()) { p.a.dispose(); p.b.dispose(); p.l.dispose(); }
    this.work.clear();
    for (const t of this.imgTex.values()) t.dispose();
    this.imgTex.clear();
    const all = [];
    const walk = (o) => { for (const v of Object.values(o)) if (v.isMaterial) all.push(v); else walk(v); };
    walk(this.mats);
    for (const m of all) m.dispose();
    this.quad.geometry.dispose();
  }
}
