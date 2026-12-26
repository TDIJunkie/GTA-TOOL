'use strict';
// Insel Studio: Insel aus Reglern erzeugen, mit Pinseln formen, bepflanzen, auf der GTA-Karte platzieren und exportieren.
// Gerechnet wird in islandgen.js, die GTA-Dateien schreibt das Backend (Islands.cs).

const IslandStudio = (() => {
  const { h, call, toast, modal, base } = UI;
  const G = IslandGen, TEX = 1024;
  const $ = (id) => document.getElementById(id);
  const clone = (o) => JSON.parse(JSON.stringify(o));
  const SLUG = (s) => s.toLowerCase().replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss').replace(/[^a-z0-9]+/g, '_').replace(/^[_0-9]+|_+$/g, '').slice(0, 20);
  const num = (v, n = 0) => Number(v).toLocaleString('de-DE', { maximumFractionDigits: n, minimumFractionDigits: n });
  const pct = (v) => `${Math.round(v * 100)} %`;

  const S = { items: null, sel: null, dirty: false, tab: 'form', showPlants: true, tool: null, brush: { size: 25, power: 0.5, layer: 2, kind: 'trees', model: '' }, catalog: null, mapLoaded: false };
  const cur = () => (S.items && S.items.find((x) => x.name === S.sel)) || null;
  // Ein Eintrag: { name, r: Regler, edits, past, next, built, isle, plants, saved }

  // ================================================================ Start

  function init() {
    document.querySelectorAll('[data-iopen]').forEach((b) => b.addEventListener('click', () => pickAndOpen(b.dataset.iopen)));
    $('is-new').addEventListener('click', newDialog);
    $('is-random').addEventListener('click', () => randomIsland());
    $('is-add').addEventListener('click', newDialog);
    $('is-close').addEventListener('click', closeAll);
    $('is-export').addEventListener('click', exportDialog);
    const view = $('view-island'), dz = $('idropzone');
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); });
    view.addEventListener('dragleave', (e) => { if (!view.contains(e.relatedTarget)) dz.classList.remove('over'); });
    view.addEventListener('drop', (e) => {
      e.preventDefault(); dz.classList.remove('over');
      const paths = [...e.dataTransfer.files].map((f) => window.api.pathForFile(f)).filter(Boolean);
      if (paths.length) open(paths);
    });
    document.addEventListener('keydown', (e) => {
      if (App.view !== 'island' || !cur() || document.querySelector('.modal-back')) return;
      if (e.target.closest && e.target.closest('input[type=text], input[type=number], textarea')) return;
      const k = e.key.toLowerCase();
      if ((e.ctrlKey || e.metaKey) && k === 'z' && !e.shiftKey) { e.preventDefault(); undo(-1); } else if ((e.ctrlKey || e.metaKey) && (k === 'y' || (k === 'z' && e.shiftKey))) { e.preventDefault(); undo(1); }
      else if (k === 'escape' && S.tool) setTool(null);
    });
  }

  async function show() {
    await call('studio:set', { studio: 'island' }, { quiet: true });
    renderAll();
  }
  async function pickAndOpen(kind) { const p = await call('dialog:open', { kind }); if (p && p.length) await open(p); }

  async function open(paths) {
    if (S.dirty && !await UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true })) return;
    await flush();
    const m = await call('island:open', { paths }, { busyText: 'Insel wird geöffnet …' });
    if (!m) return;
    for (const w of m.warnings.slice(0, 4)) toast(w, 'warn', 10000);
    dropView();
    S.items = []; S.sel = null; S.dirty = false; S.tool = null;
    for (const x of m.islands) {
      const { edits, spawn, label, ...r } = x.recipe; void spawn;
      let e = null; try { e = await unpack(edits); } catch { toast(`Die Pinselstriche von „${label || x.name}“ sind beschädigt und fehlen.`, 'warn', 9000); }
      S.items.push({ name: x.name, r: { ...clone(G.DEFAULT), ...r, label: label || x.name }, edits: e, past: [], next: [], built: x.built });
    }
    if (S.items.length) { S.sel = S.items[0].name; toast(S.items.length === 1 ? 'Insel geladen.' : `${S.items.length} Inseln geladen.`); } else S.items = null;
    renderAll();
  }

  async function closeAll() {
    if (S.dirty && !await UI.confirm('Schließen?', 'Nicht exportierte Änderungen gehen verloren. Wirklich schließen?', 'Schließen', { danger: true })) return;
    clearTimeout(saveTimer); await chain;
    await call('session:close');
    dropView(); Object.assign(S, { items: null, sel: null, dirty: false, tool: null });
    renderAll();
  }

  // ================================================================ Anlegen

  /** Freier Platz im Meer: der Reihe nach große Wasserflächen rund um die Karte (GTA-Koordinaten) */
  const PLACES = [[-2700, -2100], [-2900, 5700], [2900, -2100], [3700, 6300], [-3300, 2800], [3700, 200], [600, 7450], [-2750, -3000], [-3400, -300], [3800, 2300]];
  function freePlace(size) {
    const near = (x, y) => (S.items || []).some((o) => Math.hypot(o.r.x - x, o.r.y - y) < (o.r.size + size) * 0.75 + 60);
    return PLACES.find(([x, y]) => !near(x, y)) || PLACES[0];
  }
  async function create(r, label) {
    if (!await ensureCatalog()) return;
    const labels = new Set((S.items || []).map((x) => x.r.label)), first = label; for (let k = 2; labels.has(label); k++) label = `${first} ${k}`;
    let n = SLUG(label) || 'insel', name = n.length < 2 ? `insel_${n}` : n; for (let k = 2; (S.items || []).some((x) => x.name === name); k++) name = `${n}_${k}`;
    const [x, y] = freePlace(r.size);
    const it = { name, r: { ...clone(G.DEFAULT), ...clone(r), x, y, label }, edits: null, past: [], next: [], built: false };
    if (!S.items) S.items = [];
    S.items.push(it); S.sel = name; S.dirty = true; S.tool = null; if (S.tab === 'karte') S.tab = 'form';
    view.reset = true;
    schedule(it); renderAll();
    return it;
  }
  const seed = () => 1 + Math.floor(Math.random() * 99999);
  function randomIsland() {
    const pick = (a) => a[Math.floor(Math.random() * a.length)];
    const p = pick(G.PRESETS.filter((x) => !(x[3].sites || []).length)), r = { ...p[3], seed: seed() };
    r.coast = 0.3 + Math.random() * 0.6; r.size = pick([300, 400, 500, 600]);
    if (!r.shape && Math.random() < 0.5) r.shape = pick(['rund', 'lang', 'doppel', 'sichel']);
    return create(r, p[1]);
  }

  function newDialog() {
    let sel = 0;
    const nameIn = h('input', { type: 'text', value: G.PRESETS[0][1], maxlength: 40 });
    let touched = false; nameIn.addEventListener('input', () => { touched = true; });
    const sizeSel = h('select', [[null, 'Wie in der Vorlage'], [200, 'Klein – 200 m'], [400, 'Mittel – 400 m'], [700, 'Groß – 700 m'], [1000, 'Sehr groß – 1000 m']].map(([v, t]) => h('option', { value: v || '' }, t)));
    const grid = h('div.isle-presets'), sds = G.PRESETS.map((_, i) => 3 + i);
    const cards = G.PRESETS.map((p, i) => h('button.isle-preset', { onclick: () => { sel = i; if (!touched) nameIn.value = p[1]; draw(); }, ondblclick: () => go() }, preview({ ...clone(G.DEFAULT), ...clone(p[3]), seed: sds[i] }), h('b', p[1]), h('span', p[2])));
    grid.append(...cards);
    const draw = () => cards.forEach((c, i) => c.classList.toggle('active', i === sel)); draw();
    const go = () => { close(); create({ ...G.PRESETS[sel][3], seed: sds[sel], ...(sizeSel.value ? { size: Number(sizeSel.value) } : {}) }, nameIn.value.trim() || G.PRESETS[sel][1]); };
    const m = modal({
      title: 'Neue Insel', wide: true,
      body: h('div', h('p.muted', 'Such dir eine Vorlage aus. Danach kannst du alles ändern: Form, Berge, Strand, Pflanzen und den Platz auf der Karte.'), grid,
        h('div.pos-grid', { style: { marginTop: '14px' } }, h('div.field', h('label', 'Name der Insel'), nameIn), h('div.field', h('label', 'Größe'), sizeSel))),
      buttons: [{ label: 'Abbrechen' }, { label: '🎲 Überrasch mich', onClick: () => { randomIsland(); } }, { label: '🏝 Insel erzeugen', primary: true, onClick: () => { go(); return false; } }],
    });
    const close = () => (m && m.close ? m.close() : document.querySelector('.modal-back')?.remove());
  }
  /** Kleines Bild von oben */
  function preview(r) {
    const c = h('canvas', { width: 150, height: 150 });
    setTimeout(() => { const o = G.make(r, null); c.getContext('2d').putImageData(new ImageData(G.topView(o, 150), 150, 150), 0, 0); }, 0);
    return c;
  }

  /** Katalog der GTA-Objekte (Größe der Pflanzen) */
  async function ensureCatalog() {
    if (S.catalog) return true;
    const st = await call('props:status', null, { quiet: true });
    if (st && st.built) { S.catalog = true; return true; }
    const ok = await UI.confirm('GTA-Objekte einlesen', 'Für Palmen, Büsche und Felsen liest das Tool einmalig die Objekte aus deinem GTA ein (etwa eine Minute). Danach geht es sofort.', 'Einlesen');
    if (!ok) return false;
    S.catalog = !!await call('props:build', null, { busyText: 'GTA-Objekte werden eingelesen …' });
    return S.catalog;
  }

  // ================================================================ Merken, rückgängig

  async function squeeze(bytes, how) {
    const s = new Blob([bytes]).stream().pipeThrough(how === 'in' ? new CompressionStream('deflate') : new DecompressionStream('deflate'));
    return new Uint8Array(await new Response(s).arrayBuffer());
  }
  async function pack(e) {
    if (!e || !(e.h.some((v) => v) || e.p.some((v) => v) || e.c.some((v) => v))) return null;
    const n = e.h.length, all = new Uint8Array(n * 4), dv = new Int16Array(all.buffer, 0, n);
    for (let k = 0; k < n; k++) dv[k] = Math.max(-32768, Math.min(32767, Math.round(e.h[k])));
    all.set(e.p, n * 2); all.set(e.c, n * 3);
    const z = await squeeze(all, 'in'); let s = ''; for (let i = 0; i < z.length; i += 8192) s += String.fromCharCode(...z.subarray(i, i + 8192));
    return { n: e.n, half: e.half, d: btoa(s) };
  }
  async function unpack(o) {
    if (!o || !o.d) return null;
    const all = await squeeze(Uint8Array.from(atob(o.d), (c) => c.charCodeAt(0)), 'out'), n = (o.n + 1) ** 2;
    if (all.length !== n * 4) throw new Error('Länge');
    return { n: o.n, half: o.half, h: Float32Array.from(new Int16Array(all.buffer, 0, n)), p: all.slice(n * 2, n * 3), c: all.slice(n * 3) };
  }

  let saveTimer = null, chain = Promise.resolve(); const waiting = new Set();
  function schedule(it) { waiting.add(it); clearTimeout(saveTimer); saveTimer = setTimeout(() => { flush(); }, 900); }
  function flush() {
    clearTimeout(saveTimer);
    const l = [...waiting]; waiting.clear();
    if (l.length) chain = chain.then(async () => { for (const it of l) if (S.items && S.items.includes(it)) await save(it); });
    return chain;
  }
  /** Ankunftspunkt in Weltkoordinaten */
  function worldSpawn(it) {
    const [x, y, z] = G.spawn(it.isle || G.make(it.r, it.edits), it.plants || []), a = (it.r.heading * Math.PI) / 180;
    return [it.r.x + x * Math.cos(a) - y * Math.sin(a), it.r.y + x * Math.sin(a) + y * Math.cos(a), z].map((v) => Math.round(v * 100) / 100);
  }
  async function save(it) { return call('island:save', { name: it.name, recipe: { ...it.r, edits: await pack(it.edits), spawn: worldSpawn(it) } }, { quiet: true }); }

  const snap = (it) => ({ r: JSON.stringify(it.r), e: it.edits ? { ...it.edits, h: it.edits.h.slice(), p: it.edits.p.slice(), c: it.edits.c.slice() } : null });
  function remember(it) { it.past.push(snap(it)); if (it.past.length > 30) it.past.shift(); it.next = []; }
  function undo(dir) {
    const it = cur(); if (!it) return;
    const from = dir < 0 ? it.past : it.next, to = dir < 0 ? it.next : it.past; if (!from.length || stroke) return;
    to.push(snap(it)); const s = from.pop(); it.r = JSON.parse(s.r); it.edits = s.e;
    touched(it); refresh(true); renderSide();
  }
  function touched(it) { it.built = false; S.dirty = true; schedule(it); updateStatus(); }

  /** Regler geändert. key: gleiche Regler hintereinander sind ein Schritt */
  let lastKey = '', lastAt = 0;
  function change(key, fn, { side = false } = {}) {
    const it = cur(); if (!it) return;
    const now = Date.now(); if (key !== lastKey || now - lastAt > 1500) remember(it);
    lastKey = key; lastAt = now;
    fn(it.r); touched(it); refreshSoon(); if (side) renderSide(); else drawUndo();
  }

  // ================================================================ Bodentexturen

  const texCache = new Map();
  /** Bild + Normalmap einer Bodenart. id = Name im Tool oder bild_….jpg aus der Sitzung */
  function layerTex(id) {
    if (!texCache.has(id)) texCache.set(id, (async () => {
      const own = id.startsWith('bild_'), data = await call('island:texture', own ? { file: id } : { id });
      if (!data) throw new Error('Textur fehlt');
      const bmp = await createImageBitmap(new Blob([data], { type: 'image/jpeg' }));
      const c = document.createElement('canvas'); c.width = c.height = TEX; c.getContext('2d', { willReadFrequently: true }).drawImage(bmp, 0, 0, TEX, TEX);
      return { image: data, canvas: c, normal: normalOf(c) };
    })().catch((e) => { texCache.delete(id); throw e; }));
    return texCache.get(id);
  }
  /** Normalmap aus der Helligkeit, am Rand passend zum Kacheln (Grün zeigt im Bild nach unten wie bei GTA) */
  function normalOf(src) {
    const W = TEX / 2, c = document.createElement('canvas'); c.width = c.height = W;
    const x = c.getContext('2d', { willReadFrequently: true }); x.drawImage(src, 0, 0, W, W);
    const im = x.getImageData(0, 0, W, W), p = im.data, l = new Float32Array(W * W), a = new Float32Array(W * W);
    for (let k = 0; k < l.length; k++) l[k] = (p[k * 4] * 0.3 + p[k * 4 + 1] * 0.59 + p[k * 4 + 2] * 0.11) / 255;
    const at = (b, i, j) => b[((j + W) % W) * W + ((i + W) % W)];
    for (let j = 0; j < W; j++) for (let i = 0; i < W; i++) a[j * W + i] = (at(l, i, j) * 4 + at(l, i - 1, j) + at(l, i + 1, j) + at(l, i, j - 1) + at(l, i, j + 1)) / 8;
    for (let j = 0; j < W; j++) for (let i = 0; i < W; i++) {
      const nx = -(at(a, i + 1, j) - at(a, i - 1, j)) * 3.2, ny = -(at(a, i, j + 1) - at(a, i, j - 1)) * 3.2, q = 1 / Math.hypot(nx, ny, 1), k = (j * W + i) * 4;
      p[k] = (nx * q * 0.5 + 0.5) * 255; p[k + 1] = (ny * q * 0.5 + 0.5) * 255; p[k + 2] = (q * 0.5 + 0.5) * 255; p[k + 3] = 255;
    }
    x.putImageData(im, 0, 0);
    return c;
  }
  const blob = (c, type, q) => new Promise((ok) => c.toBlob(async (b) => ok(new Uint8Array(await b.arrayBuffer())), type, q));

  async function ownTexture(slot) {
    const p = await call('dialog:open', { kind: 'image' }); if (!p || !p[0]) return;
    const data = await call('island:readImage', { file: p[0] }); if (!data) return;
    let bmp; try { bmp = await createImageBitmap(new Blob([data])); } catch { toast('Dieses Bild kann nicht gelesen werden. Bitte PNG oder JPG nehmen.', 'warn'); return; }
    const c = document.createElement('canvas'); c.width = c.height = TEX; const s = Math.min(bmp.width, bmp.height);
    c.getContext('2d').drawImage(bmp, (bmp.width - s) / 2, (bmp.height - s) / 2, s, s, 0, 0, TEX, TEX);
    const k = await call('island:keepImage', { data: await blob(c, 'image/jpeg', 0.92) }); if (!k) return;
    change(`layer${slot}`, (r) => { r.layers = G.layersOf(r).slice(); r.layers[slot] = k.file; }, { side: true });
    toast('Eigenes Bild übernommen. Am schönsten wirkt ein nahtloses Muster, sonst sieht man Kanten.', 'ok', 7000);
  }

  // ================================================================ 3D-Ansicht

  const view = { root: null, terrain: null, water: null, plants: null, ring: null, uni: null, reset: true, key: '', busy: 0 };
  let V = null;
  const viewer3d = async () => { if (!window.Viewer3D) await new Promise((r) => window.addEventListener('viewer3d-ready', r, { once: true })); V = window.Viewer3D; return V; };
  function dropView() { for (const k of ['terrain', 'plants']) if (view[k]) { view[k].removeFromParent(); view[k].traverse((c) => c.geometry && c.geometry.dispose()); view[k] = null; } view.key = ''; if (V && V.isleActive()) V.isleHide(); view.reset = true; }

  function setup() {
    if (view.root) return;
    const { THREE } = V.core();
    view.root = new THREE.Group();
    const w = new THREE.Mesh(new THREE.PlaneGeometry(1, 1), new THREE.MeshStandardMaterial({ color: '#1c7690', transparent: true, opacity: 0.62, roughness: 0.12, metalness: 0.1, depthWrite: false }));
    w.rotation.x = -Math.PI / 2; w.renderOrder = 5; view.water = w; view.root.add(w);
    const floor = new THREE.Mesh(new THREE.PlaneGeometry(20000, 20000), new THREE.MeshStandardMaterial({ color: new THREE.Color(0.012, 0.10, 0.15), roughness: 1 })); floor.rotation.x = -Math.PI / 2; floor.position.y = -125; view.root.add(floor);
    const pts = new THREE.BufferGeometry(); pts.setAttribute('position', new THREE.BufferAttribute(new Float32Array(97 * 3), 3));
    view.ring = new THREE.Line(pts, new THREE.LineBasicMaterial({ color: '#ffffff', depthTest: false, transparent: true, opacity: 0.95 }));
    view.ring.renderOrder = 20; view.ring.frustumCulled = false; view.ring.visible = false; view.root.add(view.ring);
    const blank = () => { const t = new THREE.DataTexture(new Uint8Array([128, 128, 255, 255]), 1, 1); t.needsUpdate = true; return t; };
    view.uni = { tA: { value: [blank(), blank(), blank(), blank()] }, tN: { value: [blank(), blank(), blank(), blank()] }, uTile: { value: 5 } };
    const mat = new THREE.MeshStandardMaterial({ roughness: 0.95, metalness: 0 });
    mat.onBeforeCompile = (s) => {
      Object.assign(s.uniforms, view.uni);
      s.vertexShader = s.vertexShader.replace('#include <common>', '#include <common>\nattribute vec2 aMix; varying vec2 vMix; varying vec2 vIsl; varying float vDeep; uniform float uTile;')
        .replace('#include <begin_vertex>', '#include <begin_vertex>\nvMix = aMix; vIsl = position.xz / uTile; vDeep = position.y;');
      s.fragmentShader = s.fragmentShader.replace('#include <common>', '#include <common>\nvarying vec2 vMix; varying vec2 vIsl; varying float vDeep; uniform sampler2D tA[4]; uniform sampler2D tN[4];\nvec4 isl(vec4 a, vec4 b, vec4 c, vec4 d) { return mix(mix(a, b, vMix.y), mix(c, d, vMix.y), vMix.x); }')
        .replace('#include <map_fragment>', 'diffuseColor *= isl(texture2D(tA[0], vIsl), texture2D(tA[1], vIsl), texture2D(tA[2], vIsl), texture2D(tA[3], vIsl));\ndiffuseColor.rgb = mix(diffuseColor.rgb, vec3(0.012, 0.10, 0.15), smoothstep(0.0, -16.0, vDeep));')
        .replace('#include <normal_fragment_maps>', `vec3 islN = isl(texture2D(tN[0], vIsl), texture2D(tN[1], vIsl), texture2D(tN[2], vIsl), texture2D(tN[3], vIsl)).xyz * 2.0 - 1.0;
          vec3 islT = normalize((viewMatrix * vec4(1.0, 0.0, 0.0, 0.0)).xyz); islT = normalize(islT - normal * dot(islT, normal)); vec3 islB = normalize(cross(islT, normal));
          normal = normalize(islT * islN.x + islB * islN.y + normal * islN.z);`);
    };
    view.mat = mat;
  }

  /** Geländenetz neu anlegen, wenn sich die Auflösung ändert; sonst nur Werte tauschen */
  function terrain(o) {
    const { THREE } = V.core(), key = `${o.N}`;
    if (!view.terrain || view.key !== key) {
      if (view.terrain) { view.root.remove(view.terrain); view.terrain.geometry.dispose(); }
      const g = new THREE.BufferGeometry(), n = o.W * o.W, idx = new Uint32Array(o.N * o.N * 6); let q = 0;
      for (let j = 0; j < o.N; j++) for (let i = 0; i < o.N; i++) { const k = j * o.W + i; idx[q++] = k; idx[q++] = k + 1; idx[q++] = k + o.W + 1; idx[q++] = k; idx[q++] = k + o.W + 1; idx[q++] = k + o.W; }
      g.setIndex(new THREE.BufferAttribute(idx, 1));
      for (const [a, s] of [['position', 3], ['normal', 3], ['aMix', 2]]) g.setAttribute(a, new THREE.BufferAttribute(new Float32Array(n * s), s));
      view.terrain = new THREE.Mesh(g, view.mat); view.terrain.frustumCulled = false; view.root.add(view.terrain); view.key = key;
    }
    fill(o, 0, 0, o.N, o.N);
    view.water.scale.setScalar(20000);
  }
  function fill(o, i0, j0, i1, j1) {
    const g = view.terrain.geometry, P = g.attributes.position.array, NN = g.attributes.normal.array, M = g.attributes.aMix.array, { W, N, cell, half, h: H, b } = o;
    for (let j = j0; j <= j1; j++) for (let i = i0; i <= i1; i++) {
      const k = j * W + i, a = k * 3;
      P[a] = i * cell - half; P[a + 1] = H[k]; P[a + 2] = half - j * cell;
      const x0 = Math.max(0, i - 1), x1 = Math.min(N, i + 1), y0 = Math.max(0, j - 1), y1 = Math.min(N, j + 1);
      const nx = -(H[j * W + x1] - H[j * W + x0]) / ((x1 - x0) * cell), nz = (H[y1 * W + i] - H[y0 * W + i]) / ((y1 - y0) * cell), q = 1 / Math.hypot(nx, 1, nz);
      NN[a] = nx * q; NN[a + 1] = q; NN[a + 2] = nz * q;
      M[k * 2] = b[a] / 255; M[k * 2 + 1] = b[a + 1] / 255;
    }
    for (const n of ['position', 'normal', 'aMix']) g.attributes[n].needsUpdate = true;
  }

  async function textures(r) {
    const { THREE } = V.core(), l = G.layersOf(r), key = l.join();
    view.uni.uTile.value = r.tile;
    if (view.texKey === key) return;
    view.texKey = key;
    await Promise.all(l.map(async (id, i) => {
      let t; try { t = await layerTex(id); } catch { return; }
      if (view.texKey !== key) return;
      if (!t.gpu) {
        const mk = (c, srgb) => { const x = new THREE.CanvasTexture(c); x.wrapS = x.wrapT = THREE.RepeatWrapping; x.flipY = false; x.anisotropy = 8; if (srgb) x.colorSpace = THREE.SRGBColorSpace; return x; };
        t.gpu = [mk(t.canvas, true), mk(t.normal, false)];
      }
      view.uni.tA.value[i] = t.gpu[0]; view.uni.tN.value[i] = t.gpu[1]; V.core().invalidate();
    }));
  }

  /** Echte GTA-Modelle einmal laden, danach nur noch vervielfältigen */
  const models = new Map();
  function model(name) {
    if (!models.has(name)) models.set(name, (async () => {
      const r = await window.api.invoke('world:archGlb', { name }); if (!r.ok) return null;
      const root = await V.parseGlb(r.data.glb), parts = []; let tris = 0; root.updateMatrixWorld(true);
      root.traverse((c) => { if (c.isMesh) { for (const m of [].concat(c.material)) { if (m.map && m.alphaTest === 0 && m.transparent) { m.alphaTest = 0.35; m.transparent = false; } } parts.push({ g: c.geometry, m: c.material, w: c.matrixWorld.clone() }); tris += (c.geometry.index ? c.geometry.index.count : c.geometry.attributes.position.count) / 3; } });
      return parts.length ? { parts, tris } : null;
    })().catch(() => null));
    return models.get(name);
  }
  const BUDGET = 4e6;
  async function drawPlants(it) {
    const my = ++view.busy, st = document.querySelector('#is-content .viewer-status'), { THREE } = V.core();
    const by = new Map(); for (const p of it.plants) { if (!by.has(p.m)) by.set(p.m, []); by.get(p.m).push(p); }
    const got = new Map(); let n = 0;
    if (S.showPlants) for (const name of by.keys()) {
      n++; if (st && !models.has(name)) st.textContent = `Pflanzen werden geladen: ${n} / ${by.size} …`;
      const m = await model(name); if (my !== view.busy) return; if (m) got.set(name, m);
    }
    const g = new THREE.Group(); let sum = 0; for (const [k, m] of got) sum += m.tris * by.get(k).length;
    const share = Math.min(1, BUDGET / Math.max(1, sum)), M = new THREE.Matrix4(), q = new THREE.Quaternion(), up = new THREE.Vector3(0, 1, 0), X = new THREE.Matrix4();
    for (const [k, m] of got) {
      const l = by.get(k).filter((p, i) => share >= 1 || p.own || (i * 0.618034) % 1 < share); if (!l.length) continue;
      for (const part of m.parts) {
        const im = new THREE.InstancedMesh(part.g, part.m, l.length); im.frustumCulled = false;
        l.forEach((p, i) => { M.compose(new THREE.Vector3(p.x, p.z, -p.y), q.setFromAxisAngle(up, p.r), new THREE.Vector3(p.s, p.s, p.s)); im.setMatrixAt(i, X.multiplyMatrices(M, part.w)); });
        g.add(im);
      }
    }
    if (view.plants) { view.root.remove(view.plants); view.plants.traverse((c) => c.isInstancedMesh && c.dispose()); }
    view.plants = g; view.root.add(g); V.core().invalidate();
    if (st) st.textContent = info(it) + (share < 1 && S.showPlants ? ` · Vorschau zeigt ${Math.round(share * 100)} % der Pflanzen` : '');
  }
  const info = (it) => { const s = G.stats(it.isle, it.plants); return `${num(s.land / 10000, 1)} ha Land · höchster Punkt ${num(s.top)} m · ${num(s.plants)} Pflanzen & Deko`; };

  let soon = null;
  function refreshSoon() { if (soon) return; soon = setTimeout(() => { soon = null; refresh(); }, 40); }
  /** Insel neu rechnen und zeigen */
  async function refresh() {
    const it = cur(); if (!it) return;
    clearTimeout(soon); soon = null;
    it.isle = G.make(it.r, it.edits); if (it.edits) it.edits = it.isle.edits;
    it.plants = G.plants(it.isle);
    await viewer3d(); if (cur() !== it || App.view !== 'island') return;
    const el = document.querySelector('#is-content .viewer'); if (!el) return;
    setup(); terrain(it.isle); textures(it.r);
    if (S.tab === 'karte') { drawMap(it); return; }
    V.mount(el); V.isleShow(view.root, { size: it.r.size, reset: view.reset }); view.reset = false;
    hookBrush(); V.core().invalidate();
    drawPlants(it);
  }

  // ================================================================ Pinsel

  const TOOLS = [
    ['hoch', '⬆', 'Anheben', 'Berge und Hügel wachsen lassen'], ['tief', '⬇', 'Absenken', 'Täler, Seen und Buchten graben'], ['glatt', '〰', 'Glätten', 'Kanten weich machen'], ['eben', '📏', 'Einebnen', 'Fläche auf die Höhe ziehen, auf der du anfängst (z. B. Straße, Landebahn)'],
    ['malen', '🖌', 'Boden malen', 'Sand, Wiese, Fels oder Waldboden auftragen'], ['auto', '♻', 'Boden zurück', 'Gemalten Boden wieder automatisch wählen lassen'],
    ['kahl', '🪓', 'Pflanzen weg', 'Bäume und Büsche entfernen'], ['wachsen', '🌱', 'Pflanzen zurück', 'Entfernte Pflanzen wieder wachsen lassen'], ['pflanze', '🌴', 'Pflanze setzen', 'Klick = eine Pflanze oder ein Stein'], ['bau', '🏗', 'Bauplatz', 'Klick = ebene Fläche ohne Pflanzen für deine Gebäude'],
  ];
  const CLICK = new Set(['pflanze', 'bau']);
  let hooked = false, stroke = null, hover = null;

  function setTool(t) { S.tool = S.tool === t ? null : t; if (!S.tool && view.ring) { view.ring.visible = false; V.core().invalidate(); } const el = V && V.core().renderer && V.core().renderer.domElement; if (el) el.style.cursor = S.tool ? 'crosshair' : ''; renderSide(); }

  /** Punkt auf dem Gelände unter der Maus */
  function under(e) {
    const it = cur(); if (!it || !it.isle) return null;
    const { THREE, camera, renderer } = V.core(), r = renderer.domElement.getBoundingClientRect();
    const ray = new THREE.Raycaster(); ray.setFromCamera(new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, 1 - ((e.clientY - r.top) / r.height) * 2), camera);
    const o = ray.ray.origin, d = ray.ray.direction, H = it.isle.half, hh = (t) => { const x = o.x + d.x * t, y = -(o.z + d.z * t); return Math.abs(x) > H || Math.abs(y) > H ? null : o.y + d.y * t - G.heightAt(it.isle, x, y); };
    let a = 0; for (let t = 0, n = 0; t < 6000 && n < 3000; n++) {
      const v = hh(t);
      if (v != null && v <= 0) { let b = t; for (let k = 0; k < 14; k++) { const m = (a + b) / 2, w = hh(m); if (w != null && w <= 0) b = m; else a = m; } return [o.x + d.x * b, -(o.z + d.z * b)]; }
      a = t; t += v == null ? 6 : Math.max(0.6, Math.min(v * 0.5, 25));
    }
    return null;
  }
  const radius = () => (S.tool === 'bau' ? S.brush.size : S.tool === 'pflanze' ? 1.5 : S.brush.size);
  function ring(p) {
    const it = cur(); if (!view.ring) return;
    view.ring.visible = !!(p && S.tool); if (view.ring.visible) {
      const a = view.ring.geometry.attributes.position, R = radius();
      for (let i = 0; i <= 96; i++) { const w = (i / 96) * Math.PI * 2, x = p[0] + Math.cos(w) * R, y = p[1] + Math.sin(w) * R; a.setXYZ(i, x, G.heightAt(it.isle, x, y) + 0.3, -y); }
      a.needsUpdate = true;
    }
    V.core().invalidate();
  }
  function hookBrush() {
    if (hooked) return; hooked = true;
    const el = V.core().renderer.domElement, on = () => App.view === 'island' && S.tool && V.isleActive() && cur() && cur().isle;
    el.addEventListener('pointerdown', (e) => {
      if (!on() || e.button !== 0) return;
      const p = under(e); if (!p) return;
      e.stopImmediatePropagation(); e.preventDefault(); el.setPointerCapture(e.pointerId);
      const it = cur(); remember(it); lastKey = '';
      if (CLICK.has(S.tool)) { place(it, p); return; }
      if (!it.edits) it.edits = it.isle.edits;
      stroke = { it, z: G.heightAt(it.isle, ...p), last: performance.now() }; hover = p; dab();
      stroke.timer = setInterval(dab, 45);
    }, true);
    el.addEventListener('pointermove', (e) => {
      if (!on()) return; if (stroke) e.stopImmediatePropagation();
      hover = under(e); ring(hover);
    }, true);
    const end = (e) => {
      if (!stroke) return; e.stopImmediatePropagation();
      clearInterval(stroke.timer); const it = stroke.it; stroke = null;
      it.plants = G.plants(it.isle); touched(it); drawPlants(it); drawUndo();
    };
    el.addEventListener('pointerup', end, true); el.addEventListener('pointercancel', end, true);
    el.addEventListener('pointerleave', () => { if (!stroke && view.ring) ring(null); });
  }
  function dab() {
    if (!stroke || !hover) return;
    const it = stroke.it, o = it.isle, e = o.edits, R = S.brush.size, [px, py] = hover, now = performance.now(), dt = Math.min(0.1, Math.max(0.02, (now - stroke.last) / 1000)); stroke.last = now;
    const i0 = Math.max(1, Math.floor((px - R + o.half) / o.cell)), i1 = Math.min(o.N - 1, Math.ceil((px + R + o.half) / o.cell)), j0 = Math.max(1, Math.floor((py - R + o.half) / o.cell)), j1 = Math.min(o.N - 1, Math.ceil((py + R + o.half) / o.cell));
    if (i0 > i1 || j0 > j1) return;
    const t = S.tool, pw = S.brush.power, src = t === 'glatt' ? o.h.slice() : null;
    for (let j = j0; j <= j1; j++) for (let i = i0; i <= i1; i++) {
      const d = Math.hypot(i * o.cell - o.half - px, j * o.cell - o.half - py) / R; if (d >= 1) continue;
      const k = j * o.W + i, f = 1 - d * d * (3 - 2 * d);
      if (t === 'hoch') e.h[k] += f * (1.5 + pw * R * 0.45) * dt * 100;
      else if (t === 'tief') e.h[k] -= f * (1.5 + pw * R * 0.45) * dt * 100;
      else if (t === 'glatt') { const m = (src[k - 1] + src[k + 1] + src[k - o.W] + src[k + o.W] + src[k]) / 5; e.h[k] += (m - src[k]) * f * (0.25 + 0.75 * pw) * 100; }
      else if (t === 'eben') e.h[k] += (stroke.z - o.h[k]) * Math.min(1, f * 1.6) * (0.06 + 0.35 * pw) * 100;
      else if (t === 'malen') { if (f > 0.12) e.p[k] = S.brush.layer; } else if (t === 'auto') { if (f > 0.12) e.p[k] = 0; }
      else if (t === 'kahl') e.c[k] = 1; else if (t === 'wachsen') e.c[k] = 0;
    }
    const a = Math.max(0, i0 - 2), b = Math.max(0, j0 - 2), c = Math.min(o.N, i1 + 2), d = Math.min(o.N, j1 + 2);
    G.heights(o, a, b, c, d); G.ground(o, a, b, c, d); fill(o, a, b, c, d);
    if ((t === 'kahl' || t === 'wachsen') && now - (stroke.pl || 0) > 250) { stroke.pl = now; it.plants = G.plants(o); drawPlants(it); }
    ring(hover);
  }
  function place(it, [x, y]) {
    x = Math.round(x * 10) / 10; y = Math.round(y * 10) / 10;
    if (S.tool === 'bau') { it.r.sites.push({ x, y, r: S.brush.size, h: null }); touched(it); refresh(); renderSide(); return; }
    const b = S.brush, m = b.model || G.pickFrom(G.palette(it.r.theme)[b.kind], Math.random());
    it.r.extra.push({ kind: b.kind, m, x, y, r: Math.random() * 6.28, s: 1 });
    touched(it); it.plants = G.plants(it.isle); drawPlants(it); drawUndo();
  }

  // ================================================================ Karte

  let mapMesh = null, others = [], siteSeq = 0, siteTimer = null;
  function overlay(it, faded) {
    const { THREE } = V.core(), o = it.isle || (it.isle = G.make(it.r, it.edits)), n = 512;
    const c = document.createElement('canvas'); c.width = c.height = n; c.getContext('2d').putImageData(new ImageData(G.topView(o, n), n, n), 0, 0);
    const t = new THREE.CanvasTexture(c); t.colorSpace = THREE.SRGBColorSpace;
    const m = new THREE.Mesh(new THREE.PlaneGeometry(o.half * 2, o.half * 2), new THREE.MeshBasicMaterial({ map: t, transparent: true, depthTest: false, opacity: faded ? 0.6 : 1, toneMapped: false }));
    m.renderOrder = faded ? 8 : 9; m.rotation.order = 'YXZ'; seat(m, it.r); V.core().scene.add(m); return m;
  }
  const seat = (m, r) => { m.position.set(r.x, 3, -r.y); m.rotation.set(-Math.PI / 2, (r.heading * Math.PI) / 180, 0); };
  function clearMap() { for (const m of [mapMesh, ...others]) if (m) { m.removeFromParent(); m.material.map.dispose(); m.material.dispose(); m.geometry.dispose(); } mapMesh = null; others = []; }

  async function drawMap(it) {
    const el = document.querySelector('#is-content .viewer'), st = el && el.querySelector('.viewer-status'); if (!el) return;
    const fresh = !V.mapIsActive(); V.mount(el);
    if (fresh) {
      let glb = null;
      if (!S.mapLoaded) { st.textContent = 'GTA-Karte wird geladen …'; const r = await window.api.invoke('map:glb'); if (!r.ok) { st.textContent = `Karte nicht verfügbar: ${r.error}`; return; } glb = r.data.glb; }
      if (S.tab !== 'karte' || cur() !== it || App.view !== 'island') return;
      await V.mapShow(glb, { center: [it.r.x, it.r.y], height: 3800 }); S.mapLoaded = true;
      if (S.tab !== 'karte' || cur() !== it) return;
      V.mapOn((x, y) => moveTo(x, y)); hookDrag();
    }
    clearMap(); others = S.items.filter((x) => x !== it).map((x) => overlay(x, true)); mapMesh = overlay(it, false);
    st.textContent = 'Klick = Insel dorthin setzen · Insel ziehen = verschieben · daneben ziehen = Karte bewegen · Mausrad = zoomen';
    V.core().invalidate(); site();
  }
  function moveTo(x, y) {
    const it = cur(); if (!it || S.tab !== 'karte') return;
    const now = Date.now(); if (lastKey !== 'pos' || now - lastAt > 1500) remember(it); lastKey = 'pos'; lastAt = now;
    it.r.x = Math.round(x * 10) / 10; it.r.y = Math.round(y * 10) / 10; moved(it);
  }
  function moved(it) { if (mapMesh) { seat(mapMesh, it.r); V.core().invalidate(); } touched(it); const p = $('is-pos'); if (p) { p.querySelector('.x').value = it.r.x; p.querySelector('.y').value = it.r.y; } clearTimeout(siteTimer); siteTimer = setTimeout(site, 200); drawUndo(); }
  let dragHook = false;
  function hookDrag() {
    if (dragHook) return; dragHook = true;
    const el = V.core().renderer.domElement; let d = null;
    const at = (e) => { const { THREE, camera } = V.core(), r = el.getBoundingClientRect(), ray = new THREE.Raycaster(); ray.setFromCamera(new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, 1 - ((e.clientY - r.top) / r.height) * 2), camera); const p = new THREE.Vector3(); return ray.ray.intersectPlane(new THREE.Plane(new THREE.Vector3(0, 1, 0), 0), p) ? [p.x, -p.z] : null; };
    el.addEventListener('pointerdown', (e) => {
      if (App.view !== 'island' || S.tab !== 'karte' || !mapMesh || e.button !== 0) return;
      const it = cur(), p = at(e); if (!p || Math.hypot(p[0] - it.r.x, p[1] - it.r.y) > it.r.size * 0.55) return;
      e.stopImmediatePropagation(); el.setPointerCapture(e.pointerId); d = { x: it.r.x - p[0], y: it.r.y - p[1] }; el.style.cursor = 'grabbing';
    }, true);
    el.addEventListener('pointermove', (e) => { if (!d) return; e.stopImmediatePropagation(); const p = at(e); if (p) moveTo(p[0] + d.x, p[1] + d.y); }, true);
    const end = (e) => { if (d) { e.stopImmediatePropagation(); d = null; el.style.cursor = ''; } };
    el.addEventListener('pointerup', end, true); el.addEventListener('pointercancel', end, true);
  }
  /** Prüfen, ob die Insel frei im Meer liegt */
  async function site() {
    const it = cur(), box = $('is-site'); if (!it || !box) return;
    const my = ++siteSeq, r = await call('island:site', { x: it.r.x, y: it.r.y, radius: it.r.size * 0.58 }, { quiet: true });
    if (my !== siteSeq || !box.isConnected || !r) return;
    const hit = S.items.find((o) => o !== it && Math.hypot(o.r.x - it.r.x, o.r.y - it.r.y) < (o.r.size + it.r.size) * 0.52);
    const notes = [];
    if (r.land > 0) notes.push(`Die Insel überdeckt GTA-Land (etwa ${Math.max(1, Math.round(r.land * 100))} % der Fläche). Dort stecken Gelände und Gebäude ineinander.`);
    if (r.known && r.water < 0.97) notes.push(`Etwa ${Math.round((1 - r.water) * 100)} % liegen außerhalb der Wasserfläche von GTA. Dort gibt es kein Wasser zum Schwimmen.`);
    if (hit) notes.push(`Sie berührt deine Insel „${hit.r.label}“.`);
    box.className = `notice ${notes.length ? 'warn' : 'info'}`;
    box.replaceChildren(...(notes.length ? [h('b', '⚠ Bitte prüfen'), h('ul', notes.map((n) => h('li', n)))] : [h('span', '✓ Guter Platz: Die Insel liegt frei im Meer.')]));
  }

  // ================================================================ Oberfläche

  function renderAll() {
    const has = !!(S.items && S.items.length);
    $('is-empty').classList.toggle('hidden', has); $('is-main').classList.toggle('hidden', !has);
    updateStatus(); if (!has) return;
    renderTree();
    const it = cur(); if (!it) return;
    clearMap(); if (V && V.mapIsActive()) V.mapHide();
    const st = h('div.viewer-status', 'Insel wird erzeugt …'), viewer = h('div.viewer', st);
    const undoB = h('button.btn.small', { id: 'is-undo', title: 'Rückgängig (Strg+Z)', onclick: () => undo(-1) }, '↶'), redoB = h('button.btn.small', { id: 'is-redo', title: 'Wiederholen (Strg+Y)', onclick: () => undo(1) }, '↷');
    const plantCb = h('input', { type: 'checkbox', checked: S.showPlants, onchange: (e) => { S.showPlants = e.target.checked; if (S.tab !== 'karte') drawPlants(it); } });
    $('is-content').replaceChildren(
      h('div.content-head', h('div.title-block', h('h1', it.r.label), h('div.subtitle', `${it.name} · Durchmesser ${it.r.size} m`)), h('div.row.gap-s.isle-actions',
        h('button.btn.small', { onclick: () => rename(it) }, '✏ Umbenennen'), h('button.btn.small', { onclick: () => duplicate(it) }, '⧉ Kopieren'), h('button.btn.small.danger', { onclick: () => remove(it) }, '🗑 Löschen'))),
      h('div.wheel-edit',
        h('div.wheel-left', h('div.wheel-bar', undoB, redoB, h('button.btn.small', { title: 'Ganze Insel zeigen', onclick: () => { if (S.tab === 'karte') V.mapFocus(it.r.x, it.r.y, 3800); else V.isleShow(view.root, { size: it.r.size, reset: true }); } }, '🎯 Ganze Insel'),
          h('label.check', plantCb, ' Pflanzen zeigen'), h('div.spacer'), h('button.btn.small', { title: 'Gleiche Regler, neue zufällige Form', onclick: () => change('seed' + Math.random(), (r) => { r.seed = seed(); }) }, '🎲 Neu würfeln')), viewer),
        h('div.wheel-side', { id: 'is-side' })));
    renderSide(); refresh();
  }
  function renderTree() {
    $('is-tree').replaceChildren(h('div.tree-title', 'Inseln'), ...S.items.map((x) => h(`div.tree-item${x.name === S.sel ? '.active' : ''}`, { onclick: () => { if (S.sel === x.name) return; S.sel = x.name; S.tool = null; view.reset = true; renderAll(); } }, h('span', '🏝'), h('span.name', x.r.label), h('span.muted.small', `${x.r.size} m`))));
  }
  function updateStatus() { $('is-export').disabled = !(S.items && S.items.length); $('is-status-text').textContent = !S.items ? 'Bereit.' : S.dirty ? 'Es gibt Änderungen, die noch nicht exportiert sind.' : 'Alles exportiert.'; if (App.markDirty) App.markDirty(); }
  function drawUndo() { const it = cur(), a = $('is-undo'), b = $('is-redo'); if (it && a) { a.disabled = !it.past.length; b.disabled = !it.next.length; } }

  const TABS = [['form', '⛰ Form'], ['boden', '🎨 Boden'], ['pflanzen', '🌴 Pflanzen'], ['pinsel', '🖌 Pinsel'], ['karte', '🗺 Karte']];
  const range = (label, key, min, max, step, fmt, title) => {
    const it = cur(), out = h('span.mono', fmt(it.r[key]));
    return h('label.wheel-row', { title: title || '' }, h('span', label), h('input', { type: 'range', min, max, step, value: it.r[key], oninput: (e) => { const v = Number(e.target.value); out.textContent = fmt(v); change(key, (r) => { r[key] = v; }); } }), out);
  };
  const cards = (list, on, pick) => h('div.wheel-cards', list.map(([id, icon, name]) => h(`button.wheel-card${id === on ? '.active' : ''}`, { onclick: () => pick(id) }, h('span', icon), name)));

  function renderSide() {
    const it = cur(), el = $('is-side'); if (!it || !el) return;
    const top = el.scrollTop, r = it.r, m = (v) => `${num(v)} m`;
    const tabs = h('div.row.gap-s.wheel-tabs.isle-tabs', TABS.map(([id, t]) => h(`button.btn.small${S.tab === id ? '.primary' : ''}`, { onclick: () => goTab(id) }, t)));
    let body;
    if (S.tab === 'form') body = [
      h('h3', 'Umriss'), cards(G.SHAPES, r.shape, (id) => change('shape', (x) => { x.shape = id; }, { side: true })),
      range('Größe', 'size', 120, 1200, 10, m, 'Durchmesser der Insel'), range('Zerklüftet', 'coast', 0, 1, 0.01, pct, 'Glatte oder zerklüftete Küste'),
      h('h3', 'Landschaft'), cards(G.RELIEF, r.relief, (id) => change('relief', (x) => { x.relief = id; if (id === 'flach') x.height = Math.min(x.height, 10); else if (x.height < 20) x.height = 45; }, { side: true })),
      range('Höhe', 'height', 3, 250, 1, m), range('Hügelig', 'rough', 0, 1, 0.01, pct, 'Kleine Unebenheiten'),
      h('h3', 'Küste'), range('Strandbreite', 'beach', 0, 80, 1, m), range('Klippen', 'cliffs', 0, 1, 0.01, pct, 'Wie viel der Küste steil abfällt'),
      range('Unter Wasser', 'deep', -120, -10, 5, (v) => m(-v), 'So tief reicht die Insel unter Wasser. Wenn man beim Tauchen unter sie schauen kann, tiefer einstellen.'),
      h('h3', 'Bauplätze'), siteList(it),
    ];
    else if (S.tab === 'boden') body = [
      h('h3', 'Klima'), cards(Object.entries(G.THEMES).map(([k, t]) => [k, t.icon, t.name]), r.theme, (id) => change('theme', (x) => { x.theme = id; x.layers = null; }, { side: true })),
      h('p.muted.small', 'Das Klima bestimmt Boden, Pflanzen und das Gras im Spiel.'),
      h('h3', 'Bodentexturen'), ...G.SLOTS.map((s, i) => layerRow(it, s, i)),
      range('Muster-Größe', 'tile', 2, 30, 0.5, (v) => `${num(v, 1)} m`, 'So oft wiederholt sich die Bodentextur'),
      h('h3', 'Gras im Spiel'), h('div.wheel-chips', ['Keins', 'Kurz', 'Normal', 'Wild'].map((t, i) => h(`button.btn.small${Math.round(r.grass) === i ? '.primary' : ''}`, { onclick: () => change('grass', (x) => { x.grass = i; }, { side: true }) }, t))),
      h('p.muted.small', 'Grashalme und kleine Blumen erzeugt GTA selbst rund um den Spieler. Hier in der Vorschau sieht man sie nicht.'),
    ];
    else if (S.tab === 'pflanzen') body = [
      h('h3', 'Dichte'), range('Bäume', 'trees', 0, 1, 0.01, pct), range('Büsche', 'bushes', 0, 1, 0.01, pct), range('Felsbrocken', 'rocks', 0, 1, 0.01, pct), range('Strand-Deko', 'deko', 0, 1, 0.01, pct, 'Sonnenschirme, Treibholz'),
      h('p.muted.small', 'Es sind Original-Objekte aus GTA, deine Resource bleibt dadurch klein. Welche Pflanzen wachsen, bestimmt das Klima unter „Boden“.'),
      h('div.row.gap-s.wrap', h('button.btn.small', { onclick: () => { S.tab = 'pinsel'; S.tool = null; setTool('pflanze'); } }, '🌴 Einzeln setzen'), h('button.btn.small', { onclick: () => { S.tab = 'pinsel'; S.tool = null; setTool('kahl'); } }, '🪓 Stellen freimachen')),
      r.extra.length ? h('div', h('h3', `Selbst gesetzt: ${r.extra.length}`), h('button.btn.small', { onclick: () => change('extra', (x) => { x.extra = []; }, { side: true }) }, '🗑 Alle selbst gesetzten entfernen')) : '',
    ];
    else if (S.tab === 'pinsel') body = brushSide(it);
    else body = mapSide(it);
    el.replaceChildren(tabs, ...[].concat(body).filter(Boolean)); el.scrollTop = top; drawUndo();
  }
  function goTab(id) {
    if (S.tab === id) return;
    const was = S.tab; S.tab = id; if (id !== 'pinsel') { S.tool = null; if (view.ring) view.ring.visible = false; if (V) V.core().renderer.domElement.style.cursor = ''; }
    renderSide();
    if (id === 'karte' || was === 'karte') { clearMap(); if (V && V.mapIsActive()) V.mapHide(); refresh(); }
  }

  function layerRow(it, label, i) {
    const id = G.layersOf(it.r)[i], own = id.startsWith('bild_'), c = h('canvas.isle-tex', { width: 48, height: 48 });
    layerTex(id).then((t) => c.getContext('2d').drawImage(t.canvas, 0, 0, 512, 512, 0, 0, 48, 48)).catch(() => {});
    const sel = h('select', { onchange: (e) => { if (e.target.value === '*') { e.target.value = own ? '' : id; ownTexture(i); return; } change(`layer${i}`, (r) => { r.layers = G.layersOf(r).slice(); r.layers[i] = e.target.value; }, { side: true }); } },
      own ? h('option', { value: '', selected: true }, 'Eigenes Bild') : null, Object.entries(G.LAYERS).map(([k, t]) => h('option', { value: k, selected: k === id || null }, t)), h('option', { value: '*' }, '📁 Eigenes Bild wählen …'));
    return h('div.isle-layer', c, h('span', label), sel);
  }
  function siteList(it) {
    const r = it.r;
    return h('div', h('p.muted.small', 'Ebene Flächen ohne Bäume, zum Beispiel für ein Haus oder einen Helikopter-Landeplatz.'),
      r.sites.map((s, i) => h('div.isle-site', h('b', `Bauplatz ${i + 1}`), h('button.btn.small.ghost', { title: 'Entfernen', onclick: () => change(`site-${i}`, (x) => { x.sites.splice(i, 1); }, { side: true }) }, '✕'),
        siteRow(it, i, 'Radius', 'r', 5, 200, s.r), siteRow(it, i, 'Höhe', 'h', 1, 150, s.h == null ? Math.round((it.isle && it.isle.sites[i] ? it.isle.sites[i].z : 5) * 2) / 2 : s.h))),
      h('button.btn.small', { onclick: () => { S.tab = 'pinsel'; S.tool = null; setTool('bau'); } }, '🏗 Bauplatz setzen'));
  }
  function siteRow(it, i, label, key, min, max, val) {
    const out = h('span.mono', `${num(val, key === 'h' ? 1 : 0)} m`);
    return h('label.wheel-row', h('span', label), h('input', { type: 'range', min, max, step: key === 'h' ? 0.5 : 1, value: val, oninput: (e) => { const v = Number(e.target.value); out.textContent = `${num(v, key === 'h' ? 1 : 0)} m`; change(`s${i}${key}`, (r) => { r.sites[i][key] = v; }); } }), out);
  }
  function brushSide(it) {
    const b = S.brush, t = TOOLS.find((x) => x[0] === S.tool);
    const row = (label, key, min, max, step, fmt) => { const o = h('span.mono', fmt(b[key])); return h('label.wheel-row', h('span', label), h('input', { type: 'range', min, max, step, value: b[key], oninput: (e) => { b[key] = Number(e.target.value); o.textContent = fmt(b[key]); } }), o); };
    const pal = G.palette(it.r.theme), KIND = { trees: 'Bäume', bushes: 'Büsche', rocks: 'Felsen', beach: 'Strand' };
    return [
      h('h3', 'Werkzeug'), h('div.wheel-cards', TOOLS.map(([id, icon, name, tip]) => h(`button.wheel-card${S.tool === id ? '.active' : ''}`, { title: tip, onclick: () => setTool(id) }, h('span', icon), name))),
      h('p.muted.small', t ? `${t[3]}. ${CLICK.has(t[0]) ? '' : 'Linke Maustaste gedrückt halten und malen. '}Ansicht drehen: Werkzeug mit Esc ablegen.` : 'Werkzeug wählen und direkt auf der Insel malen.'),
      S.tool !== 'pflanze' ? row(S.tool === 'bau' ? 'Radius' : 'Pinselgröße', 'size', 4, 120, 1, (v) => `${v} m`) : null,
      !S.tool || ['hoch', 'tief', 'glatt', 'eben'].includes(S.tool) ? row('Stärke', 'power', 0.05, 1, 0.05, pct) : null,
      S.tool === 'malen' ? h('div', h('h3', 'Boden'), h('div.wheel-chips', G.SLOTS.map((s, i) => h(`button.btn.small${b.layer === i + 1 ? '.primary' : ''}`, { onclick: () => { b.layer = i + 1; renderSide(); } }, s)))) : null,
      S.tool === 'pflanze' ? h('div', h('h3', 'Was setzen?'), h('div.wheel-chips', Object.entries(KIND).map(([k, n]) => h(`button.btn.small${b.kind === k ? '.primary' : ''}`, { onclick: () => { b.kind = k; b.model = ''; renderSide(); } }, n))),
        h('select', { onchange: (e) => { b.model = e.target.value; } }, h('option', { value: '' }, 'Zufällig gemischt'), pal[b.kind].map(([n]) => h('option', { value: n, selected: n === b.model || null }, n)))) : null,
      it.r.sites.length ? h('div', h('h3', 'Bauplätze'), siteList(it)) : null,
      it.edits && (it.edits.h.some((v) => v) || it.edits.p.some((v) => v) || it.edits.c.some((v) => v)) ? h('button.btn.small', { style: { marginTop: '14px' }, onclick: () => { remember(it); it.edits = null; touched(it); refresh(); renderSide(); } }, '🧹 Alle Pinselstriche entfernen') : null,
    ];
  }
  function mapSide(it) {
    const r = it.r, set = (k) => (e) => { const v = Number(e.target.value); if (Number.isFinite(v)) moveTo(k === 'x' ? v : r.x, k === 'y' ? v : r.y); };
    const out = h('span.mono', `${r.heading}°`);
    return [
      h('h3', 'Platz auf der Karte'), h('p.muted.small', 'Klick auf die Karte oder zieh die Insel an ihren Platz. Helle Streifen vor der Küste sind flaches Wasser.'),
      h('div.pos-grid', { id: 'is-pos' }, h('label.pos-row', h('span', 'X'), h('input.x', { type: 'number', step: 1, value: r.x, onchange: set('x') })), h('label.pos-row', h('span', 'Y'), h('input.y', { type: 'number', step: 1, value: r.y, onchange: set('y') }))),
      h('label.wheel-row', h('span', 'Drehung'), h('input', { type: 'range', min: 0, max: 359, step: 1, value: r.heading, oninput: (e) => { const now = Date.now(); if (lastKey !== 'dreh' || now - lastAt > 1500) remember(it); lastKey = 'dreh'; lastAt = now; r.heading = Number(e.target.value); out.textContent = `${r.heading}°`; moved(it); } }), out),
      h('div.notice.info', { id: 'is-site' }, 'Platz wird geprüft …'),
      h('h3', 'Schnell platzieren'), h('div.wheel-chips', [['Vor Los Santos', -2700, -2100], ['Beim Hafen', 2900, -2100], ['Paleto Bay', 600, 7450], ['Nordwest', -2900, 5700], ['Nordost', 3700, 6300], ['Ostküste', 3800, 2300]].map(([t, x, y]) => h('button.btn.small', { onclick: () => { moveTo(x, y); V.mapFocus(x, y, 3800); } }, t))),
      h('label.check', { style: { marginTop: '12px' } }, h('input', { type: 'checkbox', checked: r.blip !== false, onchange: (e) => { r.blip = e.target.checked; touched(it); } }), ' Symbol auf der Karte im Spiel'),
      h('p.muted.small', 'Auf der Minimap im Spiel erscheint nur das Symbol, die Insel selbst ist dort nicht eingezeichnet.'),
    ];
  }

  function rename(it) {
    const i = h('input', { type: 'text', value: it.r.label, maxlength: 40 });
    modal({ title: 'Insel umbenennen', body: h('div.field', h('label', 'Name'), i), buttons: [{ label: 'Abbrechen' }, { label: 'Übernehmen', primary: true, onClick: () => { const v = i.value.trim(); if (!v) return true; it.r.label = v; touched(it); renderAll(); return false; } }] });
  }
  function duplicate(it) {
    const { x, y, label, ...r } = clone(it.r); void x; void y; const e = snap(it).e;
    create(r, `${label.replace(/ \d+$/, '')} 2`).then((n) => { if (n) { n.edits = e; refresh(); toast('Kopie angelegt. Sie liegt an einem anderen freien Platz im Meer.'); } });
  }
  async function remove(it) {
    if (!await UI.confirm('Insel löschen?', `„${it.r.label}“ wird aus dem Paket entfernt.`, 'Löschen', { danger: true })) return;
    await flush(); if (!await call('island:delete', { name: it.name })) return;
    S.items = S.items.filter((x) => x !== it); S.sel = S.items.length ? S.items[0].name : null; S.dirty = S.items.length > 0; S.tool = null; view.reset = true;
    if (!S.items.length) { S.items = null; dropView(); }
    renderAll();
  }

  // ================================================================ Bauen und Export

  async function build(it, text) {
    it.isle = G.make(it.r, it.edits); it.plants = G.plants(it.isle);
    const o = it.isle, ids = G.layersOf(it.r), layers = [];
    for (const id of ids) { const t = await layerTex(id); layers.push({ id, image: t.image, normal: await blob(t.normal, 'image/png') }); }
    const r = await call('island:build', {
      spec: { name: it.name, count: o.N, cell: o.cell, x: it.r.x, y: it.r.y, heading: it.r.heading, tile: it.r.tile, deep: it.r.deep, mats: G.materials(it.r), plants: it.plants.map((p) => ({ m: p.m, x: p.x, y: p.y, z: p.z, r: p.r, s: p.s, l: p.l })) },
      heights: o.h, blend: o.b, layers,
    }, { busyText: text });
    if (!r) return null;
    it.built = true; await save(it);
    if (r.missing.length) toast(`Diese Pflanzen gibt es in deiner GTA-Version nicht: ${r.missing.join(', ')}`, 'warn', 9000);
    return r;
  }

  async function exportDialog() {
    if (!S.items) return;
    await flush();
    const settings = await call('settings:get'), orig = await Sftp.originalName();
    const nameIn = h('input', { type: 'text', value: orig || (S.items.length === 1 ? S.items[0].name : 'inseln') });
    const dirIn = h('input', { type: 'text', value: (settings && (settings.lastResourceDir || settings.lastExportDir)) || '', placeholder: 'Bitte Ordner wählen …' });
    const testCmd = h('input', { type: 'checkbox', checked: true });
    const localField = h('div.field', h('label', 'Zielordner'), h('div.input-row', dirIn, h('button.btn', { onclick: async () => { const r = await call('dialog:open', { kind: 'outdir' }); if (r && r[0]) dirIn.value = r[0]; } }, 'Durchsuchen')));
    const target = Sftp.targetField(localField, dirIn);
    modal({
      title: 'Insel als FiveM-Resource exportieren',
      body: h('div', h('p.muted', 'Erstellt eine fertige Resource mit Gelände, Kollision, Pflanzen und Texturen. Die GTA-Karte selbst wird nicht verändert.'), Sftp.keepNotice(orig),
        h('div.field', h('label', 'Name der Resource'), nameIn), target.el, localField, h('label.check', testCmd, ' Test-Befehl einbauen (', h('code', '/insel'), ' bringt dich im Spiel hin und wieder zurück)')),
      buttons: [{ label: 'Abbrechen' }, { label: '📦 Exportieren', primary: true, onClick: async () => {
        const resourceName = nameIn.value.trim();
        const r = await Sftp.runExport(target.get(), resourceName, async (outDir) => {
          const todo = S.items.filter((x) => !x.built);
          for (const [i, it] of todo.entries()) if (!await build(it, `Insel „${it.r.label}“ wird gebaut${todo.length > 1 ? ` (${i + 1} von ${todo.length})` : ''} …`)) return null;
          for (const it of S.items) await save(it);
          return call('island:export', { outDir, resourceName, testCommand: testCmd.checked }, { busyText: 'Resource wird erstellt …' });
        });
        if (!r) return true;
        S.dirty = false; updateStatus();
        modal({
          title: '✓ Export fertig',
          body: h('div', Sftp.resultPath(r), h('p', `${S.items.length === 1 ? '1 Insel' : `${S.items.length} Inseln`} · ${r.files} Dateien`),
            r.warnings.length ? h('div.notice.warn', h('ul', r.warnings.map((w) => h('li', w)))) : null,
            h('div.notice.info', r.remote ? 'server.cfg: ' : 'Ordner nach „resources“ kopieren → server.cfg: ', h('code', `ensure ${base(r.folder)}`), testCmd.checked ? h('span', ' · Im Spiel ', h('code', '/insel'), ' eingeben.') : null),
            h('p.muted.small', 'Neue Karten lädt FiveM erst nach einem kompletten Neustart des Spiels zuverlässig.')),
          buttons: Sftp.resultButtons(r),
        });
        return false;
      } }],
    });
  }

  return { init, show, open, get dirty() { return S.dirty; }, _state: S, _create: create, _cur: cur, _build: build, _flush: flush, _view: view, _tab: goTab, _tool: setTool, _refresh: refresh };
})();
