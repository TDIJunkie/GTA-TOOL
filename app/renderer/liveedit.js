// Live-Editor – Oberfläche: Bilder, Logos, Texte und Farben direkt auf das 3D-Modell ziehen, schieben, drehen, anpassen.
import { CollisionEditor, SHAPES as COLL_SHAPES } from './livecoll.js';
import { LiveEngine, axes } from './live3d.js';
import { SHAPE_GROUPS, shapeOf, newShape, shapeAspect, drawShape, shapeThumb } from './liveshapes.js';

const { h, call, toast } = UI;
const FONTS = ['Arial', 'Arial Black', 'Impact', 'Bahnschrift', 'Segoe UI', 'Verdana', 'Trebuchet MS', 'Georgia', 'Times New Roman', 'Comic Sans MS', 'Courier New'];
const IMAGE_EXT = /\.(png|jpe?g|webp|gif|svg|bmp|tga|dds|tiff?)$/i;
const LIB = new Map();        // Bilder dieser Programm-Sitzung: id → { id, name, canvas, thumb }
const derived = new Map();    // abgeleitete Bilder (Hintergrund entfernt, Text) – die ältesten fliegen raus
const shapeThumbs = new Map();
const remember = (k, v) => { try { if (v === undefined) return localStorage.getItem(k); localStorage.setItem(k, v); } catch { /* dann eben ohne */ } return null; };
let nextId = 1, open = null;

// ================================================================== Bilder

function makeCanvas(w, h2) { const c = document.createElement('canvas'); c.width = Math.max(1, Math.round(w)); c.height = Math.max(1, Math.round(h2)); return c; }

function thumbOf(canvas) {
  const f = Math.min(1, 96 / Math.max(canvas.width, canvas.height)), c = makeCanvas(canvas.width * f, canvas.height * f);
  const g = c.getContext('2d'); g.imageSmoothingQuality = 'high'; g.drawImage(canvas, 0, 0, c.width, c.height);
  return c.toDataURL('image/png');
}

function register(canvas, name, extra = {}) {
  const thumb = thumbOf(canvas);
  for (const x of LIB.values()) if (x.name === name && x.thumb === thumb && x.canvas.width === canvas.width && x.canvas.height === canvas.height) return x;   // schon in der Liste
  const id = `b${nextId++}`;
  const im = { id, name, canvas, thumb, ...extra };
  LIB.set(id, im);
  return im;
}

async function decode(bytes, type, name) {
  const url = URL.createObjectURL(new Blob([bytes], { type }));
  try {
    const img = new Image();
    img.src = url;
    await img.decode().catch(() => { throw new Error(`${name} konnte nicht gelesen werden.`); });
    let w = img.naturalWidth || 512, h2 = img.naturalHeight || 512;
    // Vektorgrafiken groß genug zeichnen, riesige Fotos verkleinern
    const f = type === 'image/svg+xml' ? 1024 / Math.max(w, h2) : Math.min(1, 4096 / Math.max(w, h2));
    const c = makeCanvas(w * f, h2 * f), g = c.getContext('2d');
    g.imageSmoothingQuality = 'high'; g.drawImage(img, 0, 0, c.width, c.height);
    // durchsichtigen Rand abschneiden – sonst sitzt der Rahmen weit weg vom Logo
    return trim(c);
  } finally { URL.revokeObjectURL(url); }
}

function trim(c) {
  const d = c.getContext('2d', { willReadFrequently: true }).getImageData(0, 0, c.width, c.height).data;
  let x0 = c.width, y0 = c.height, x1 = -1, y1 = -1;
  for (let y = 0; y < c.height; y++) for (let x = 0; x < c.width; x++) if (d[(y * c.width + x) * 4 + 3] > 3) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
  if (x1 < 0 || (x0 === 0 && y0 === 0 && x1 === c.width - 1 && y1 === c.height - 1)) return c;
  const o = makeCanvas(x1 - x0 + 1, y1 - y0 + 1);
  o.getContext('2d').drawImage(c, -x0, -y0);
  return o;
}

/** Einfarbigen Hintergrund vom Rand her entfernen (weiches Ende an den Kanten). */
function removeBackground(src, tol) {
  const w = src.width, h2 = src.height, c = makeCanvas(w, h2), g = c.getContext('2d', { willReadFrequently: true });
  g.drawImage(src, 0, 0);
  const im = g.getImageData(0, 0, w, h2), d = im.data;
  // Hintergrundfarbe = häufigste Farbe am Rand
  const count = new Map();
  const edge = (x, y) => { const o = (y * w + x) * 4; if (d[o + 3] < 128) return; const k = (d[o] >> 4) << 8 | (d[o + 1] >> 4) << 4 | d[o + 2] >> 4; const e = count.get(k) || { n: 0, r: 0, g: 0, b: 0 }; e.n++; e.r += d[o]; e.g += d[o + 1]; e.b += d[o + 2]; count.set(k, e); };
  for (let x = 0; x < w; x++) { edge(x, 0); edge(x, h2 - 1); }
  for (let y = 0; y < h2; y++) { edge(0, y); edge(w - 1, y); }
  const best = [...count.values()].sort((a, b) => b.n - a.n)[0];
  if (!best) return src;
  const bg = [best.r / best.n, best.g / best.n, best.b / best.n], lim = 8 + tol * 1.6, soft = lim * 1.6 + 12;
  const dist = (o) => Math.max(Math.abs(d[o] - bg[0]), Math.abs(d[o + 1] - bg[1]), Math.abs(d[o + 2] - bg[2]));
  const seen = new Uint8Array(w * h2), stack = [];
  const push = (x, y) => { if (x < 0 || y < 0 || x >= w || y >= h2) return; const i = y * w + x; if (seen[i]) return; seen[i] = 1; const v = d[i * 4 + 3] < 8 ? 0 : dist(i * 4); if (v <= lim) { d[i * 4 + 3] = 0; stack.push(i); } else if (v < soft) d[i * 4 + 3] = Math.round(d[i * 4 + 3] * (v - lim) / (soft - lim)); };
  for (let x = 0; x < w; x++) { push(x, 0); push(x, h2 - 1); }
  for (let y = 0; y < h2; y++) { push(0, y); push(w - 1, y); }
  while (stack.length) { const i = stack.pop(), x = i % w, y = (i / w) | 0; push(x + 1, y); push(x - 1, y); push(x, y + 1); push(x, y - 1); }
  g.putImageData(im, 0, 0);
  return c;
}

function drawText(t) {
  const size = 220, font = `${t.italic ? 'italic ' : ''}${t.bold ? '700' : '400'} ${size}px "${t.font}", sans-serif`;
  const lines = String(t.text || ' ').split('\n'), m = makeCanvas(8, 8).getContext('2d');
  m.font = font;
  const sw = (t.stroke ? t.strokeW : 0) * size / 100, pad = Math.ceil(sw + size * 0.12);
  const w = Math.min(4000, Math.max(...lines.map((l) => m.measureText(l || ' ').width)) + pad * 2), lh = size * 1.12;
  const c = makeCanvas(w, lh * lines.length + pad * 2), g = c.getContext('2d');
  g.font = font; g.textAlign = 'center'; g.textBaseline = 'middle'; g.lineJoin = 'round';
  lines.forEach((l, i) => {
    const y = pad + lh * (i + 0.5);
    if (sw) { g.strokeStyle = t.stroke; g.lineWidth = sw * 2; g.strokeText(l, c.width / 2, y, c.width - pad); }
    g.fillStyle = t.color; g.fillText(l, c.width / 2, y, c.width - pad);
  });
  return trim(c);
}

/** Fertiges Bild einer Ebene (Text gezeichnet, Hintergrund entfernt). */
function imageOf(l) {
  let key, make;
  if (l.text) { key = `t${JSON.stringify(l.text)}`; make = () => drawText(l.text); }
  else if (l.shape) {
    const whole = l.type === 'fill', a = whole ? 1 : shapeAspect(l.shape, l.w, l.h);
    key = `s${whole ? 'w' : a.toFixed(4)}${JSON.stringify(l.shape)}`; make = () => drawShape(l.shape, { aspect: a, whole });
  } else if (l.color) { key = `f${l.color}`; make = () => { const c = makeCanvas(4, 4), g = c.getContext('2d'); g.fillStyle = l.color; g.fillRect(0, 0, 4, 4); return c; }; }
  else {
    const im = LIB.get(l.img);
    if (!im) return null;
    if (!l.bg) return im;
    key = `${im.id}~${l.bg}`; make = () => trim(removeBackground(im.canvas, l.bg));
  }
  let r = derived.get(key);
  if (r) derived.delete(key); else r = { id: key, canvas: make() };
  derived.set(key, r);
  if (derived.size > 30) derived.delete(derived.keys().next().value);
  return r;
}
const thumb = (l) => { if (!l.text && !l.color && !l.shape && !l.bg) return (LIB.get(l.img) || {}).thumb; const im = imageOf(l); if (!im) return null; im.thumb = im.thumb || thumbOf(im.canvas); return im.thumb; };

const placeholder = (() => {
  let im = null;
  return () => {
    if (im) return im;
    const c = makeCanvas(256, 256), g = c.getContext('2d');
    g.fillStyle = 'rgba(61,187,132,.35)'; g.fillRect(0, 0, 256, 256);
    g.strokeStyle = '#fff'; g.lineWidth = 10; g.setLineDash([26, 16]); g.strokeRect(10, 10, 236, 236);
    g.setLineDash([]); g.lineWidth = 16; g.beginPath(); g.moveTo(128, 82); g.lineTo(128, 174); g.moveTo(82, 128); g.lineTo(174, 128); g.stroke();
    im = register(c, 'Platzhalter', { hidden: true });
    return im;
  };
})();

// ================================================================== Editor

/**
 * spec: {
 *   title, main: { file, ytds, … wie model:preview }, extras: [{ …, editable }], ground: 'main'|'all', paint, keys: [Blender-Schlüssel],
 *   partners(target) → [{ file, name }] (Dateien, die immer mitgeändert werden, z. B. +hi),
 *   variants(target) → [{ file, name }] (nur auf Wunsch, Farbvarianten), variantsLabel,
 *   decals: { models, ytd, vehicle } | null, prefer: 'paint' | 'sticker', spread, note,
 *   collision: true = Kollision des Modells bearbeiten (nur .ydr), Text = Grund, warum es hier nicht geht,
 *   scene: statt main – ganzes Interior, nur Kollision: { file, pos, rot, rooms: [{ index, min, max }], refs() → [glb] },
 *   skins: Folien-Auswahl (nur Fahrzeuge, siehe liverySource in vehicles.js),
 *   onApplied(files), onClose(changed)
 * }
 */
async function openEditor(spec) {
  if (open) return;
  const V = window.Viewer3D, api = V.raw;
  const st = { spec, doc: { layers: [], res: {} }, sel: null, undo: [], redo: [], changed: false, allVariants: false, undoCount: 0, stickers: [], hover: null, closing: false, mode: spec.scene ? 'coll' : 'design' };
  open = st;

  // ---- Grundgerüst
  const stage = h('div.live-stage');
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.classList.add('live-handles');
  const hint = h('div.live-hint');
  const drawHint = () => hint.replaceChildren(...(st.mode === 'coll'
    ? [h('div.big', '🧱'), h('b', spec.scene ? 'Form von unten in das Interior ziehen' : 'Form von unten auf das Modell ziehen'), h('div.muted.small', 'Sie legt sich von selbst um das Teil unter der Maus')]
    : [h('div.big', '🖼'), h('b', 'Bild hierher auf das Modell ziehen'), h('div.muted.small', 'PNG, JPG, SVG, WebP, TGA, DDS … – oder mit Strg+V einfügen')]));
  const bar = h('div.live-help.muted.small');
  stage.append(svg, hint, bar);
  const panel = h('div.live-panel'), shelf = h('div.live-shelf');
  const bUndo = h('button.btn.small', { onclick: () => travel(st.undo, st.redo), title: 'Rückgängig (Strg+Z)' }, '↶');
  const bRedo = h('button.btn.small', { onclick: () => travel(st.redo, st.undo), title: 'Wiederholen (Strg+Y)' }, '↷');
  const bApply = h('button.btn.primary', { onclick: () => apply() }, '✓ Übernehmen');
  const modes = h('div.live-modes');
  const root = h('div#live-editor.live',
    h('header.topbar',
      h('div.brand', h('span.logo', '🎨'), 'Live-Editor'), h('span.muted.live-title', spec.title || ''), modes, h('div.spacer'),
      bUndo, bRedo, h('button.btn.small', { onclick: () => home(), title: 'Kamera zurücksetzen' }, '⟲ Ansicht'),
      h('button.btn', { onclick: () => close() }, 'Schließen'), bApply),
    h('div.live-main', h('div.live-left', stage, shelf), panel));
  document.body.append(root);

  const putBack = V.keepPlace();   // beim Schließen: 3D-Ansicht und Kamera zurück ins Studio
  V.raw.mount(stage);
  const core = V.core();
  const engine = st.engine = new LiveEngine(core, {
    loadPixels: (a) => call('live:pixels', a, { quiet: true }),
    image: (l) => imageOf(l),
    onTarget: (t) => {
      if (t.state === 'failed') { toast(`Die Textur „${t.name}“ konnte nicht gelesen werden – hier geht kein Bild.`, 'error'); drawPanel(); return; }
      const big = Math.max(t.w, t.h);
      if (t.livery && big < 1024 && !st.doc.res[t.key] && t.px.base.image.data.every((v, i) => i % 4 !== 3 || v < 8)) st.doc.res[t.key] = [Math.round((t.w * 2048) / big), Math.round((t.h * 2048) / big)];
      engine.touch(); drawPanel();
    },
  });
  if (spec.scene) api.sceneSelect(null);
  const coll = spec.scene || spec.collision === true ? new CollisionEditor({
    core, engine, stage, scene: spec.scene || null,
    hooks: { doc: () => st.doc, commit: () => commit(), panel: () => drawPanel(), handles: () => drawHandles(), field: (f) => fields.push(f), fields: () => syncFields() },
  }) : null;
  const collOn = () => !!coll && st.mode === 'coll';
  const dirty = () => st.doc.layers.length > 0 || !!(coll && coll.changed);
  V.setLive({ before: () => { if (!spec.scene) engine.before(); }, after: () => drawHandles() });

  // ---- Dokument & Verlauf
  const layer = () => (st.mode === 'coll' ? null : st.doc.layers.find((l) => l.id === st.sel) || null);
  const touch = () => { engine.doc = st.hover ? { ...st.doc, layers: [...st.doc.layers, st.hover] } : st.doc; engine.touch(); drawHandles(); };
  let saved = JSON.stringify(st.doc);
  const commit = () => {   // nach jeder abgeschlossenen Änderung
    const now = JSON.stringify(st.doc);
    if (now === saved) return;
    st.undo.push(saved); if (st.undo.length > 100) st.undo.shift();
    st.redo = []; saved = now; buttons();
  };
  const travel = (from, to) => {
    commit();
    if (!from.length) return;
    to.push(saved); saved = from.pop(); st.doc = JSON.parse(saved);
    if (!st.doc.layers.some((l) => l.id === st.sel)) st.sel = null;
    if (coll) coll.sync();
    touch(); drawPanel(); buttons();
  };
  function setMode(m) {
    if (m === 'coll' && st.collBroken) { toast('Die Kollision in diesem Modell ist nicht lesbar und kann hier nicht bearbeitet werden.', 'warn', 9000); return; }
    if (m === 'coll' && !coll) { toast(spec.collision || 'Hier gibt es keine Kollision zu bearbeiten.', 'info', 10000); return; }
    if (m === st.mode) return;
    commit(); clearHover();
    st.mode = m; coll.setActive(m === 'coll');
    drawModes(); drawHint(); drawShelf(); drawPanel(); buttons(); drawHandles();
  }
  const drawModes = () => modes.replaceChildren(...(spec.scene || !spec.collision ? [] : [seg([['design', '🎨 Gestalten', 'Bilder, Logos, Texte und Muster'], ['coll', '🧱 Kollision', 'Festlegen, was im Spiel fest ist: Hier läuft man nicht hindurch']], st.mode, setMode)]));
  const buttons = () => {
    bUndo.disabled = !st.undo.length; bRedo.disabled = !st.redo.length;
    bApply.disabled = !st.doc.layers.some((l) => l.visible !== false) && !(coll && coll.changed);
    hint.classList.toggle('hidden', collOn() ? !!coll.parts.length || !!coll.hover : !!st.doc.layers.length || !!st.hover);
    bar.textContent = collOn() ? (coll.part() ? 'Punkte ziehen = Größe · Kreuz in der Mitte = verschieben · Tasten 1/2/3 = Größe, Schieben, Drehen · Umschalt = einrasten · daneben ziehen = Kamera' : `Teil anklicken = auswählen (nochmal = das dahinter) · Ziehen = Kamera drehen · Mausrad = Zoom · ${spec.scene ? 'Doppelklick = dorthin springen' : 'rechte Maustaste = verschieben'}`)
      : st.doc.layers.length ? 'Bild anfassen = verschieben · Ecken = Größe · Kreis = drehen · Umschalt+Mausrad = Größe · Alt+Mausrad = drehen · daneben ziehen = Kamera' : 'Ziehen = Kamera drehen · Mausrad = Zoom · rechte Maustaste = verschieben';
  };

  // ---- Modell laden
  const home = () => (spec.scene ? api.fitObject() : engine.lookAtModel(spec.view));
  async function loadCollision() {
    if (!coll) return;
    const s = spec.scene, r = await call('live:collision', s ? { file: s.file, interior: true } : { file: spec.main.file });
    if (!r && s) throw new Error('Die Datei ist nicht lesbar.');
    st.collBroken = !r;   // Bilder gehen trotzdem
    coll.setLoaded(r); saved = JSON.stringify(st.doc);
    if (st.mode === 'coll') coll.setActive(true);
  }
  /** Ganzes Interior: die Szene des MLO Studios ist schon geladen. */
  async function loadInterior() {
    UI.busy('Kollision wird geladen …');
    try {
      const s = spec.scene, box = new core.THREE.Box3();
      const rooms = s.rooms.filter((r) => r.index > 0);
      for (const r of rooms.length ? rooms : s.rooms) { box.expandByPoint(new core.THREE.Vector3(r.min[0], r.min[2], -r.min[1])); box.expandByPoint(new core.THREE.Vector3(r.max[0], r.max[2], -r.max[1])); }
      engine.collectScene(core.sceneRoot, box);
      await loadCollision();
      if (!coll.refs) {
        const glbs = await s.refs();
        if (glbs.length) coll.refs = { on: true, show: (v) => { coll.refs.on = v; api.sceneSetCollision(glbs, v, true); } };
        if (coll.refs) coll.refs.show(true); else api.sceneSetCollision([], false);
      }
      const u = await call('live:undoInfo', {}, { quiet: true }); st.undoCount = (u && u.count) || 0;
      touch();
      return true;
    } catch (e) { toast(`Die Kollision konnte nicht geladen werden: ${e.message}`, 'error'); return false; }
    finally { UI.done(); }
  }
  async function loadModel(keepCamera) {
    if (spec.scene) return loadInterior();
    UI.busy('3D-Modell wird geladen …');
    try {
      const m = await call('model:preview', spec.main);
      if (!m) return false;
      const ex = [];
      for (const x of spec.extras || []) { const r = await call('model:preview', x, { quiet: true }); if (r) ex.push({ ...r, editable: !!x.editable }); }
      engine.reset();
      api.mount(stage); api.setGround(spec.ground || 'main'); api.setMainOffset(0, 0, 0, 1);
      if (spec.paint) api.setPaint(spec.paint);
      await api.load(m.glb, { keepCamera });
      await api.setExtras(ex.map((x) => x.glb));
      engine.collect({ sources: m.sources || [], extras: ex.map((x) => ({ sources: x.sources, editable: x.editable })) });
      if (!keepCamera) home();
      if (spec.decals) { const s = await call('live:stickers', { file: spec.main.file, ytds: spec.main.ytds || [] }, { quiet: true }); st.stickers = (s && s.stickers) || []; }
      await loadCollision();
      const u = await call('live:undoInfo', {}, { quiet: true }); st.undoCount = (u && u.count) || 0;
      touch();
      return true;
    } catch (e) { toast(`Das Modell konnte nicht angezeigt werden: ${e.message}`, 'error'); return false; }
    finally { UI.done(); }
  }

  // ---- Folierung wählen & anlegen (Fahrzeuge)
  const skins = spec.skins || null;
  const skinName = (id) => (skins.items.find((x) => x.id === id) || { name: 'Ohne Folie' }).name;
  const skinKeys = () => new Set(engine.prims.filter((p) => p.livery && p.key).map((p) => p.key));
  /** Nach dem Wechsel: Bilder der alten Folie auf die neue umhängen – auch im Verlauf. Was keine Fläche mehr hat, fällt weg. */
  function rehang(old, oldW) {
    const p = engine.prims.find((x) => x.livery && x.key), key = p ? p.key : null;
    const have = new Set(engine.prims.filter((x) => x.editable && x.key).map((x) => x.key));
    const fit = (d) => {
      for (const l of d.layers) if (old.has(l.target) && l.target !== key) { l.target = key; if (l.density && p && oldW) l.density = Math.round((l.density * p.gta.w) / oldW); }
      d.layers = d.layers.filter((l) => l.kind !== 'paint' || have.has(l.target));
      for (const k of old) if (k !== key) delete d.res[k];
      return d;
    };
    fit(st.doc); saved = JSON.stringify(st.doc);
    const history = (list, end) => list.map((x) => JSON.stringify(fit(JSON.parse(x)))).filter((x, i, a) => x !== (i + 1 < a.length ? a[i + 1] : end));
    st.undo = history(st.undo, saved); st.redo = history(st.redo, saved);
    if (!layer()) st.sel = null;
  }
  /** Es liegen noch Bilder auf der bisherigen Folie: Was soll mit ihnen passieren? → 'apply' | 'move' | 'drop' | null */
  const askLayers = (n, from, to) => new Promise((resolve) => {
    const pick = (v) => () => resolve(v), many = n > 1;
    UI.modal({
      title: 'Was soll mit deinen Bildern passieren?',
      body: h('p', `Auf „${from}“ ${many ? `liegen noch ${n} Bilder, die` : 'liegt noch ein Bild, das'} noch nicht übernommen ${many ? 'sind' : 'ist'}.`),
      buttons: [
        { label: 'Abbrechen', onClick: pick(null) },
        to ? { label: `Auf „${to}“ mitnehmen`, onClick: pick('move') } : { label: 'Verwerfen', danger: true, onClick: pick('drop') },
        { label: `Erst auf „${from}“ übernehmen`, primary: true, onClick: pick('apply') },
      ],
      onClose: pick(null),
    });
  });
  /**
   * go() stellt die neue Folie ein oder legt sie an (falsch = abgebrochen). from/to: Namen für die Rückfrage (to leer = Bilder können nicht mit).
   * held: Bilder, die am Bisherigen hängen; files: go() ändert Dateien.
   */
  async function switchSkin(go, { from, to, held, files }) {
    if (st.switching) return;
    st.switching = true;
    try {
      commit();
      const what = held.length ? await askLayers(held.length, from, to) : 'move';
      if (!what || st.closing) { drawPanel(); return; }
      if (what === 'apply') { await apply(go); drawPanel(); return; }
      const old = skinKeys(), was = engine.prims.find((p) => p.livery && p.key), oldW = was && was.gta.w;
      if (!await go()) { drawPanel(); return; }
      if (what === 'drop') st.doc.layers = st.doc.layers.filter((l) => !held.includes(l));
      if (files) { st.changed = true; await skins.refresh(); }
      Object.assign(spec, skins.scene());
      if (await loadModel(true)) rehang(old, oldW);
      touch(); drawPanel(); buttons();
    } finally { st.switching = false; }
  }
  const onSkin = () => { const k = skinKeys(); return st.doc.layers.filter((l) => l.kind === 'paint' && k.has(l.target)); };
  function chooseSkin(id) {
    if (id === skins.current) return undefined;
    return switchSkin(() => { skins.choose(id); return true; }, { from: skinName(skins.current), to: id === '-' ? null : skinName(id), held: onSkin() });
  }
  function newSkin(copy) {
    return switchSkin(async () => {
      const name = await skins.create(copy);
      const label = name && `Folie ${(name.match(/\d+$/) || [''])[0]}`;
      if (name) toast(copy ? `✓ ${label} angelegt – eine Kopie von ${copy.name}.` : `✓ ${label} angelegt. Zieh jetzt deine Bilder auf das Auto.`, 'ok', 7000);
      return !!name;
    }, { from: skinName(skins.current), to: 'Neue Folie', held: onSkin(), files: true });
  }
  function choosePart(id) {
    // Bilder, die nur auf angebauten Teilen liegen, können nicht mitkommen
    const main = new Set(engine.prims.filter((p) => p.isMain && p.key).map((p) => p.key));
    return switchSkin(() => { skins.choosePart(id); return true; }, { from: 'Tuningteil', to: null, held: st.doc.layers.filter((l) => l.kind === 'paint' && !main.has(l.target)) });
  }
  /** Folien-Platz anlegen; Bilder, die schon als Aufkleber auf dem Lack liegen, wandern in die neue Folie. */
  async function newSlot() {
    await switchSkin(async () => !!await skins.makeSlot(), { from: 'Aufkleber', to: 'Folie 1', held: [], files: true });
    const lack = skins.slot && engine.prims.find((p) => p.livery && p.key && p.editable);
    if (!lack) return;
    spec.note = null;
    for (const l of st.doc.layers) if (l.kind === 'sticker' && !l.target) { l.kind = 'paint'; l.target = lack.key; }
    touch(); commit(); drawPanel(); buttons();
  }
  function skinSection() {
    if (!skins || !(skins.slot || skins.canSlot || skins.parts.length)) return null;
    const cur = skins.items.find((x) => x.id === skins.current), out = [];
    const bare = engine.prims.some((p) => p.isMain && !p.child && p.gta.kind === 'paint' && !p.livery);   // Lack ohne Folien-Fläche
    if (skins.slot) {
      if (skins.items.length) {
        out.push(h('div.live-skins', [{ id: '-', name: 'Ohne Folie' }, ...skins.items].map((x) => h(`button.live-skin${x.id === skins.current ? '.on' : ''}`, { title: x.id === '-' ? 'Nur der Lack' : x.id, onclick: () => chooseSkin(x.id) },
          h('span.pic', x.thumb ? h('img', { src: x.thumb, draggable: 'false' }) : h('span', x.id === '-' ? '🚗' : '?')), h('span.name', `${x.name}${x.empty ? ' (leer)' : ''}`)))));
      }
      out.push(h('p.muted.small', { style: { margin: 0 } }, cur ? `Bilder auf dem Lack kommen in „${cur.name}“. Durchsichtige Stellen zeigen die Lackfarbe.${bare ? ' Dieses Auto hat auch Lackteile ohne Folie – dort werden Bilder zu Aufklebern.' : ''}`
        : skins.items.length ? 'Ohne Folie werden Bilder zu Aufklebern fest auf dem Lack – man sieht sie dann bei jeder Folie.' : 'Dieses Auto hat noch keine Folie. Ohne Folie werden Bilder zu Aufklebern fest auf dem Lack.'),
      h('div.row.gap-s.wrap',
        h('button.btn.small', { onclick: () => newSkin(null), title: 'Leere Folie anlegen und gleich bearbeiten' }, '➕ Neue Folie'),
        cur ? h('button.btn.small', { onclick: () => newSkin(cur), title: 'Neue Folie, die genauso aussieht – das Original bleibt, wie es ist' }, `⧉ Kopie von ${cur.name}`) : null));
    }
    if (skins.canSlot) {
      out.push(h('p.muted.small', { style: { margin: 0 } }, 'Dieses Auto hat noch keinen Platz für Folien. Bilder werden zu Aufklebern fest auf dem Lack.'),
        h('button.btn.small', { title: 'Lack umstellen und Folie 1 anlegen – im Spiel auswählbar', onclick: newSlot }, '🎨 Folien-Platz anlegen'));
    }
    if (skins.parts.length) {
      out.push(h('label.live-field', { title: 'Dieses Auto bringt Folien als eigenes Tuningteil mit' }, h('span.live-label', 'Als Tuningteil'), h('select', { 'data-f': 'skinpart', onchange: (e) => choosePart(e.target.value) },
        h('option', { value: '' }, 'Keine'), skins.parts.map((p) => h('option', { value: p.id, selected: p.id === skins.part || null }, p.name)))));
    }
    return section('Folierung', ...out);
  }

  // ---- Platzieren
  const canSticker = (p) => !!spec.decals && p.isMain && !p.child && !p.gta.decal;
  /** Womit wird das Bild an dieser Stelle aufgebracht? → { kind } oder { why } */
  function decide(hit, want) {
    const paint = engine.canPaint(hit.prim), sticker = canSticker(hit.prim);
    if (want === 'sticker' && sticker) return { kind: 'sticker' };
    if (want === 'paint' && paint.ok) return { kind: 'paint' };
    if (!paint.ok && !sticker) return { why: `${paint.why} Hier geht leider kein Bild.` };
    if (!paint.ok) return { kind: 'sticker', why: paint.why };
    if (!sticker || hit.prim.livery) return { kind: 'paint' };
    if (spec.prefer === 'sticker' || paint.tiled || Math.max(hit.prim.gta.w, hit.prim.gta.h) < 128 || engine.repeats(hit)) return { kind: 'sticker' };
    return { kind: 'paint' };
  }

  function newLayer(src, hit, { whole = false } = {}) {
    const im = imageOf(src);
    if (!im) return null;
    const l = { id: `e${nextId++}`, type: 'logo', visible: true, opacity: 1, blend: 'normal', rot: 0, adj: { b: 0, c: 0, s: 0, h: 0 }, wrap: 0.35, spread: !!spec.spread, ...src };
    const def = src.shape && shapeOf(src.shape.id), long = !!def && !!(def.band || def.tile);
    if (def) {
      l.shape = { ...src.shape };
      if (long) l.along = true;
      if (spec.decals && spec.decals.vehicle && hit.prim.gta.kind === 'paint') l.lack = true;   // Scheiben und Innenraum frei lassen
    }
    const paint = engine.canPaint(hit.prim);
    if (whole) {
      if (!paint.ok) { toast(`${paint.why} Eine ganze Fläche kann hier nicht belegt werden.`, 'warn', 8000); return null; }
      Object.assign(l, { type: 'fill', kind: 'paint', target: hit.prim.key, rep: 1, off: [0, 0] });
    } else {
      const d = decide(hit);
      if (!d.kind) { toast(d.why, 'warn', 8000); return null; }
      const a = im.canvas.width / im.canvas.height, s = Math.min(engine.viewHeight(hit.distance) * (long ? 0.45 : 0.25), engine.size * 0.4);
      l.w = a >= 1 ? s : s * a; l.h = a >= 1 ? s / a : s;
      l.kind = d.kind; l.target = hit.prim.key;
      engine.place(l, hit);
    }
    return l;
  }
  /** Ganze Fläche statt einzelnes Bild? Muster von selbst, Bilder mit gedrückter Strg-Taste. */
  const wantsWhole = (src, hit, ctrl) => (src.shape ? !!shapeOf(src.shape.id).tile && (ctrl || spec.prefer !== 'sticker') && engine.canPaint(hit.prim).ok : ctrl);
  function add(src, hit, opt) {
    const l = newLayer(src, hit, opt);
    if (!l) return null;
    st.doc.layers.push(l); st.sel = l.id;
    touch(); commit(); drawPanel(); buttons();
    if (l.type === 'logo' && l.kind === 'paint') afterPlace(l, hit);
    return l;
  }
  /** Nach dem Ablegen auf mögliche Überraschungen hinweisen. */
  function afterPlace(l, hit) {
    if (engine.repeats(hit)) toast('Diese Stelle der Textur wird auf dem Modell mehrfach benutzt – das Bild erscheint auch dort.' + (canSticker(hit.prim) ? ' Als „Aufkleber“ (rechts) sitzt es nur hier.' : ''), 'info', 10000);
    l.density = Math.round(engine.density(hit)); saved = JSON.stringify(st.doc);
    drawPanel();
  }
  /** Mitte der Ansicht (für Klick auf ein Bild statt Ziehen). */
  const middle = () => {
    const r = stage.getBoundingClientRect();
    for (const [x, y] of [[0.5, 0.5], [0.5, 0.42], [0.5, 0.58], [0.42, 0.5], [0.58, 0.5], [0.4, 0.35], [0.6, 0.35], [0.4, 0.65], [0.6, 0.65]]) {
      const p = engine.pick(r.left + r.width * x, r.top + r.height * y);
      if (p) return p;
    }
    toast('In der Mitte der Ansicht ist nichts zum Bekleben. Bitte das Modell drehen oder das Bild direkt daraufziehen.', 'warn');
    return null;
  };
  const addMiddle = (src, opt) => { const p = middle(); return p && add(src, p, opt || { whole: wantsWhole(src, p, false) }); };

  async function readImages(list) {   // [{ file } | { path }]
    const out = [];
    for (const x of list) {
      const name = x.file ? x.file.name || 'Bild.png' : UI.base(x.path);
      try {
        let data, type;
        if (x.file && /^image\/(png|jpeg|webp|gif|bmp|svg\+xml)$/.test(x.file.type)) { data = await x.file.arrayBuffer(); type = x.file.type; }
        else {
          const r = await call('live:image', x.file ? { name, data: new Uint8Array(await x.file.arrayBuffer()) } : { path: x.path });
          if (!r) continue;
          ({ data, type } = r);
        }
        out.push(register(await decode(data, type, name), name.replace(/\.[^.]+$/, '')));
      } catch (e) { toast(e.message, 'error'); }
    }
    if (out.length) drawPanel();
    return out;
  }
  async function choose() {
    const list = await call('dialog:open', { kind: 'liveimages' });
    if (!list || !list.length) return;
    const ims = await readImages(list.map((path) => ({ path })));
    if (ims.length === 1) addMiddle({ img: ims[0].id, name: ims[0].name });
    else if (ims.length) toast('Bilder sind bereit – jetzt aus der Liste rechts auf das Modell ziehen.', 'info');
  }

  // ---- Ziehen & Ablegen (Dateien von außen oder Bilder aus der Liste)
  let dragSrc = null, dragFrame = 0;
  const overStage = (e) => { const r = stage.getBoundingClientRect(); return e.clientX >= r.left && e.clientX <= r.right && e.clientY >= r.top && e.clientY <= r.bottom; };
  const clearHover = () => { cancelAnimationFrame(dragFrame); dragFrame = 0; if (coll && coll.hover) { coll.hover = null; coll.sync(); drawHandles(); buttons(); } if (st.hover) { st.hover = null; touch(); buttons(); } };
  const onDragOver = (e) => {
    e.preventDefault(); e.stopPropagation();
    e.dataTransfer.dropEffect = 'copy';
    if (!overStage(e)) { clearHover(); return; }
    if (dragFrame) return;
    const { clientX: x, clientY: y, ctrlKey } = e;
    dragFrame = requestAnimationFrame(() => {
      dragFrame = 0;
      const hit = engine.pick(x, y);
      if (st.mode === 'coll') { if (dragSrc && dragSrc.coll) { coll.hover = coll.create(dragSrc.coll, hit, ctrlKey); coll.sync(); drawHandles(); buttons(); } return; }
      if (!hit) { st.hover = null; touch(); return; }
      const src = dragSrc || { img: placeholder().id };
      const whole = wantsWhole(src, hit, ctrlKey) && engine.canPaint(hit.prim).ok;
      if (!st.hover || (st.hover.type === 'fill') !== whole || st.hoverPrim !== hit.prim) {
        st.hoverPrim = hit.prim;
        const quiet = !decide(hit).kind && !whole;
        st.hover = quiet ? null : newLayer(src, hit, { whole });
      } else if (!whole) engine.place(st.hover, hit);
      touch(); buttons();
    });
  };
  const onDrop = async (e) => {
    e.preventDefault(); e.stopPropagation();
    const { clientX: x, clientY: y, ctrlKey: whole } = e, on = overStage(e), src = dragSrc;
    const files = [...(e.dataTransfer.files || [])];
    clearHover(); dragSrc = null;
    const hit = on ? engine.pick(x, y) : null;
    if (st.mode === 'coll') {
      if (!src || !src.coll) { toast(spec.scene ? 'Hier geht es nur um die Kollision. Bilder kannst du über „Live-Editor“ am einzelnen Objekt einfügen.' : 'Für Bilder bitte oben auf „🎨 Gestalten“ wechseln.', 'info', 8000); return; }
      const p = on ? coll.create(src.coll, hit, whole) : null;
      if (p) coll.add(p); else if (on) toast('Bitte direkt auf das Modell ziehen.', 'info');
      return;
    }
    if (src) { if (hit) add(src, hit, { whole: wantsWhole(src, hit, whole) }); else if (on) toast('Bitte direkt auf das Modell ziehen.', 'info'); return; }
    if (!files.length) { toast('Bilder aus dem Browser bitte zuerst speichern (oder kopieren und hier Strg+V drücken).', 'info', 8000); return; }
    const bad = files.filter((f) => !IMAGE_EXT.test(f.name) && !f.type.startsWith('image/'));
    if (bad.length) toast(`${bad.map((f) => f.name).join(', ')}: Hier gehen nur Bilder. GTA-Dateien bitte im Studio öffnen.`, 'warn', 8000);
    const ims = await readImages(files.filter((f) => !bad.includes(f)).map((file) => ({ file })));
    if (!ims.length || st.closing) return;
    if (hit) add({ img: ims[0].id, name: ims[0].name }, hit, { whole });
    else if (on) toast('Bitte direkt auf das Modell ziehen – das Bild liegt jetzt rechts in der Liste.', 'info');
  };
  root.addEventListener('dragenter', (e) => { e.preventDefault(); e.stopPropagation(); });
  root.addEventListener('dragover', onDragOver);
  root.addEventListener('dragleave', (e) => { e.stopPropagation(); if (!e.relatedTarget) clearHover(); });
  root.addEventListener('drop', onDrop);

  // ---- Griffe
  const el = (tag, at) => { const n = document.createElementNS('http://www.w3.org/2000/svg', tag); for (const [k, v] of Object.entries(at)) n.setAttribute(k, v); return n; };
  function drawHandles() {
    if (st.mode === 'coll') {
      svg.replaceChildren(...coll.grips().flatMap((g) => (g.ax < 0 ? [el('circle', { cx: g.s.x, cy: g.s.y, r: 11, class: 'h mid', 'data-g': 'c' }), el('path', { d: `M${g.s.x - 6} ${g.s.y}h12M${g.s.x} ${g.s.y - 6}v12`, class: 'cross' })]
        : [el('circle', { cx: g.s.x, cy: g.s.y, r: 6.5, class: 'h face', 'data-g': `${g.ax}${g.sg > 0 ? '+' : '-'}` })])));
      return;
    }
    const l = layer(), f = l && l.visible !== false ? engine.frame(l) : null;
    if (!f || f.center.behind) { if (svg.childNodes.length) svg.replaceChildren(); return; }
    const P = (p) => `${p.x.toFixed(1)},${p.y.toFixed(1)}`, dim = f.facing ? '' : ' away';
    const top = f.sides[0], dx = top.x - f.center.x, dy = top.y - f.center.y, len = Math.hypot(dx, dy) || 1;
    const rot = { x: top.x + (dx / len) * 30, y: top.y + (dy / len) * 30 };
    const out = [el('polygon', { points: f.corners.map(P).join(' '), class: `box${dim}` })];
    if (f.facing) {
      out.push(el('line', { x1: top.x, y1: top.y, x2: rot.x, y2: rot.y, class: 'stem' }), el('circle', { cx: rot.x, cy: rot.y, r: 8, class: 'h rot', 'data-h': 'rot' }));
      f.sides.forEach((p, i) => out.push(el('circle', { cx: p.x, cy: p.y, r: 5, class: 'h side', 'data-h': i % 2 ? 'w' : 'h' })));
      f.corners.forEach((p) => out.push(el('rect', { x: p.x - 6, y: p.y - 6, width: 12, height: 12, rx: 2, class: 'h corner', 'data-h': 'size' })));
    }
    svg.replaceChildren(...out);
  }

  let grab = null, moveFrame = 0;
  const local = (e) => { const r = stage.getBoundingClientRect(); return { x: e.clientX - r.left, y: e.clientY - r.top }; };
  const minSize = 0.01, maxSize = () => engine.size * 3;
  const setSize = (l, w, h2) => { const k = Math.min(maxSize() / Math.max(w, h2), Math.max(1, minSize / Math.min(w, h2))); l.w = w * (k < 1 ? k : Math.max(1, k)); l.h = h2 * (k < 1 ? k : Math.max(1, k)); };
  const onDown = (e) => {
    if (e.button !== 0 || e.target.closest('.live-hint button')) return;
    if (st.mode === 'coll') {
      if (!coll.down(e)) return;
      e.preventDefault(); e.stopPropagation(); stage.setPointerCapture(e.pointerId);
      if (document.activeElement && document.activeElement !== document.body) document.activeElement.blur();
      return;
    }
    const kind = e.target.dataset && e.target.dataset.h, l = layer();
    if (kind && l) {
      const f = engine.frame(l), p = local(e);
      grab = { kind, id: l.id, f, p, w: l.w, h: l.h, rot: l.rot || 0, a: Math.atan2(p.y - f.center.y, p.x - f.center.x) };
    } else {
      const hit = engine.pick(e.clientX, e.clientY);
      const vis = st.doc.layers.filter((x) => x.visible !== false);
      let on = null;
      if (hit) {
        // das ausgewählte Bild hat Vorrang, sonst das oberste an dieser Stelle
        if (l && l.visible !== false && (engine.inside(l, hit.point, hit.normal) || (l.type === 'fill' && l.target === hit.prim.key))) on = l;
        else on = [...vis].reverse().find((x) => engine.inside(x, hit.point, hit.normal));
      }
      if (!on) { grab = { kind: 'cam', x: e.clientX, y: e.clientY }; return; }
      if (st.sel !== on.id) { st.sel = on.id; drawPanel(); drawHandles(); }
      const f = engine.frame(on), p = local(e);
      grab = on.type === 'fill' ? { kind: 'slide', id: on.id, uv: hit.uv, off: [...on.off] } : { kind: 'move', id: on.id, dx: f.center.x - p.x, dy: f.center.y - p.y };
    }
    e.preventDefault(); e.stopPropagation();
    stage.setPointerCapture(e.pointerId);
    if (document.activeElement && document.activeElement !== document.body) document.activeElement.blur();
  };
  const onMove = (e) => {
    if (st.mode === 'coll') { if (coll.move(e)) e.stopPropagation(); return; }
    if (!grab || grab.kind === 'cam') return;
    e.stopPropagation();
    if (moveFrame) return;
    const ev = { clientX: e.clientX, clientY: e.clientY, shiftKey: e.shiftKey };
    moveFrame = requestAnimationFrame(() => { moveFrame = 0; drag(ev); });
  };
  function drag(e) {
    const l = grab && st.doc.layers.find((x) => x.id === grab.id);
    if (!l) return;
    const p = local(e);
    if (grab.kind === 'move') {
      const hit = engine.pick(e.clientX + grab.dx, e.clientY + grab.dy);
      if (!hit) return;
      if (l.kind === 'paint') { if (!engine.canPaint(hit.prim).ok) return; l.target = hit.prim.key; } else if (!canSticker(hit.prim)) return;
      engine.place(l, hit); grab.hit = hit;
    } else if (grab.kind === 'slide') {
      const hit = engine.pick(e.clientX, e.clientY);
      if (!hit || hit.prim.key !== l.target || !hit.uv || !grab.uv) return;
      const t = engine.targets.get(l.target), asp = l.shape && t ? t.w / t.h : 1;
      const c = Math.cos(l.rot || 0), s = Math.sin(l.rot || 0), du = (hit.uv.x - grab.uv.x) * asp, dv = hit.uv.y - grab.uv.y;
      l.off = [grab.off[0] - (du * c + dv * s) * (l.flip ? -1 : 1) * l.rep, grab.off[1] - (-du * s + dv * c) * l.rep];
    } else if (grab.kind === 'rot') {
      let a = grab.rot - (Math.atan2(p.y - grab.f.center.y, p.x - grab.f.center.x) - grab.a);
      if (e.shiftKey) a = Math.round(a / (Math.PI / 12)) * (Math.PI / 12);
      l.rot = Math.atan2(Math.sin(a), Math.cos(a));
    } else {
      const c = grab.f.center;
      if (grab.kind === 'size') {
        const k = Math.max(0.02, Math.hypot(p.x - c.x, p.y - c.y) / Math.max(4, Math.hypot(grab.p.x - c.x, grab.p.y - c.y)));
        setSize(l, grab.w * k, grab.h * k);
      } else {
        const s = grab.f.sides[grab.kind === 'w' ? 1 : 0], ax = s.x - c.x, ay = s.y - c.y;
        const k = Math.max(0.02, Math.abs(((p.x - c.x) * ax + (p.y - c.y) * ay) / Math.max(1, ax * ax + ay * ay)));
        if (grab.kind === 'w') setSize(l, grab.w * k, l.h); else setSize(l, l.w, grab.h * k);
      }
    }
    touch(); syncFields();
  }
  const onUp = (e) => {
    if (st.mode === 'coll') { if (coll.up(e)) e.stopPropagation(); return; }
    if (!grab) return;
    const g = grab; grab = null;
    if (g.kind === 'cam') { if (Math.abs(e.clientX - g.x) + Math.abs(e.clientY - g.y) < 4 && st.sel) { st.sel = null; drawPanel(); drawHandles(); } return; }
    e.stopPropagation();
    if (moveFrame) { cancelAnimationFrame(moveFrame); moveFrame = 0; }
    grab = g; drag(e); grab = null;
    if (g.hit) { const l = layer(); if (l && l.kind === 'paint') l.density = Math.round(engine.density(g.hit)); }
    commit(); drawPanel();
  };
  stage.addEventListener('pointerdown', onDown, true);
  stage.addEventListener('pointermove', onMove, true);
  stage.addEventListener('pointerup', onUp, true);
  stage.addEventListener('pointercancel', () => { if (st.mode === 'coll') { coll.grab = null; commit(); return; } if (grab && grab.kind !== 'cam') commit(); grab = null; }, true);
  /** Im Interior: Doppelklick bringt die Kamera zu dieser Stelle. */
  if (spec.scene) stage.addEventListener('dblclick', (e) => {
    const hit = engine.pick(e.clientX, e.clientY);
    if (!hit) return;
    const { camera, controls } = core, to = hit.point.clone().applyMatrix4(engine.root.matrixWorld), dir = camera.position.clone().sub(to);
    camera.position.copy(to).addScaledVector(dir.normalize(), Math.max(1.5, Math.min(5, hit.distance * 0.5)));
    camera.near = Math.min(camera.near, 0.05); camera.updateProjectionMatrix();
    controls.target.copy(to); controls.minDistance = Math.min(controls.minDistance, 0.3); controls.update(); core.invalidate();
  });
  let wheelTimer = 0;
  stage.addEventListener('wheel', (e) => {
    const l = layer();
    if (!l || !(e.shiftKey || e.altKey)) return;
    e.preventDefault(); e.stopPropagation();
    const d = -Math.sign(e.deltaY || e.deltaX);
    if (e.altKey) l.rot = (l.rot || 0) - d * (Math.PI / 60);
    else if (l.type === 'fill') l.rep = Math.max(0.1, Math.min(50, l.rep * (d > 0 ? 1 / 1.06 : 1.06)));
    else setSize(l, l.w * (d > 0 ? 1.06 : 1 / 1.06), l.h * (d > 0 ? 1.06 : 1 / 1.06));
    touch(); syncFields();
    clearTimeout(wheelTimer); wheelTimer = setTimeout(commit, 400);
  }, { capture: true, passive: false });

  // ---- Tastatur
  const modalOpen = () => document.getElementById('modal-root').childElementCount > 0 || !document.getElementById('busy').classList.contains('hidden');
  const onKey = (e) => {
    if (modalOpen()) return;
    const typing = e.target.closest && e.target.closest('textarea, input:not([type=range]):not([type=checkbox]):not([type=color]), select');
    const k = e.key.toLowerCase(), ctrl = e.ctrlKey || e.metaKey, l = layer();
    let used = true;
    if (typing) { if (e.key === 'Escape') e.target.blur(); else used = false; }
    else if (ctrl && k === 'z' && !e.shiftKey) travel(st.undo, st.redo);
    else if (ctrl && (k === 'y' || k === 'z')) travel(st.redo, st.undo);
    else if (st.mode === 'coll') { if (!coll.key(e)) { if (e.key === 'Escape') close(); else used = false; } }
    else if (ctrl && k === 'd' && l) duplicate(l);
    else if ((e.key === 'Delete' || e.key === 'Backspace') && l) remove(l);
    else if (e.key === 'Escape') { if (l) { st.sel = null; drawPanel(); drawHandles(); } else close(); }
    else if (e.key.startsWith('Arrow') && l && l.type !== 'fill') {
      const { r, u } = axes(l), step = (e.shiftKey ? 0.01 : 0.002) * Math.max(0.3, engine.size), v = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, 1], ArrowDown: [0, -1] }[e.key];
      l.c = [0, 1, 2].map((i) => l.c[i] + (r.getComponent(i) * v[0] + u.getComponent(i) * v[1]) * step);
      touch(); clearTimeout(wheelTimer); wheelTimer = setTimeout(commit, 400);
    } else used = false;
    if (used) e.preventDefault();
    e.stopPropagation();   // die Tasten der Studios darunter bleiben still
  };
  const onPaste = async (e) => {
    if (modalOpen() || (e.target.closest && e.target.closest('textarea, input[type=text]'))) return;
    const files = [...((e.clipboardData && e.clipboardData.files) || [])].filter((f) => f.type.startsWith('image/') || IMAGE_EXT.test(f.name));
    if (!files.length) return;
    e.preventDefault(); e.stopPropagation();
    if (st.mode === 'coll') { toast('Für Bilder bitte zuerst zum Gestalten wechseln.', 'info'); return; }
    const [im] = await readImages(files.map((file) => ({ file })));
    if (im) addMiddle({ img: im.id, name: im.name });
  };
  document.addEventListener('keydown', onKey, true);
  document.addEventListener('paste', onPaste, true);

  // ---- Ebenen-Aktionen
  function duplicate(l) {
    const c = { ...JSON.parse(JSON.stringify(l)), id: `e${nextId++}` };
    if (c.type !== 'fill') { const { r, u } = axes(l); c.c = [0, 1, 2].map((i) => l.c[i] + (r.getComponent(i) - u.getComponent(i)) * Math.min(l.w, l.h) * 0.25); }
    st.doc.layers.splice(st.doc.layers.indexOf(l) + 1, 0, c); st.sel = c.id;
    touch(); commit(); drawPanel(); buttons();
  }
  function remove(l) { st.doc.layers = st.doc.layers.filter((x) => x !== l); if (st.sel === l.id) st.sel = null; touch(); commit(); drawPanel(); buttons(); }
  function order(l, d) { const a = st.doc.layers, i = a.indexOf(l), j = i + d; if (j < 0 || j >= a.length) return; [a[i], a[j]] = [a[j], a[i]]; touch(); commit(); drawPanel(); }
  function setKind(l, kind) {
    if (l.kind === kind) return;
    if (kind === 'paint') { const p = engine.prims.find((x) => x.key && x.key === l.target && x.editable); if (!p) { toast('Unter dem Bild liegt keine eigene Textur – es bleibt ein Aufkleber.', 'warn', 7000); return; } }
    l.kind = kind; touch(); commit(); drawPanel();
  }

  // ---- Bedienfeld
  let fields = [];
  const syncFields = () => { for (const f of fields) f(); };
  function slider(label, { get, set, min, max, step = 1, text, title, reset }) {
    const val = h('span.mono.live-val'), inp = h('input', { type: 'range', min, max, step });
    const sync = () => { if (document.activeElement !== inp || !inp.matches(':active')) inp.value = get(); val.textContent = text(get()); };
    inp.addEventListener('input', () => { set(Number(inp.value)); val.textContent = text(get()); touch(); });
    inp.addEventListener('change', () => { commit(); syncFields(); });
    if (reset !== undefined) inp.addEventListener('dblclick', () => { set(reset); touch(); commit(); syncFields(); });
    fields.push(sync); sync();
    return h('label.live-field', { title: title || (reset !== undefined ? 'Doppelklick = zurücksetzen' : null) }, h('span.live-label', label), inp, val);
  }
  const check = (label, get, set, title) => {
    const c = h('input', { type: 'checkbox', checked: !!get(), onchange: () => { set(c.checked); touch(); commit(); drawPanel(); } });
    return h('label.check.small', { title }, c, label);
  };
  const seg = (items, cur, pick) => h('div.live-seg', items.map(([v, label, title, off]) => h(`button${v === cur ? '.on' : ''}`, { title, disabled: off || null, onclick: () => pick(v) }, label)));
  const cm = (m) => (m >= 1 ? `${m.toFixed(2)} m` : `${(m * 100).toFixed(m < 0.1 ? 1 : 0)} cm`);
  const section = (title, ...body) => h('section.live-sec', title ? h('h3', title) : null, ...body);

  /** Kleines Bild zum Ziehen oder Anklicken. src() liefert die neue Ebene. */
  function dragItem(src, th, name, cls = 'live-thumb', tip = 'Auf das Modell ziehen (Strg = ganze Fläche) oder anklicken') {
    const n = h(`div.${cls}`, { draggable: 'true', title: `${name}\n${tip}` }, h('img', { src: th, draggable: 'false' }));
    n.addEventListener('dragstart', (e) => { dragSrc = src(); e.dataTransfer.setData('text/plain', name); e.dataTransfer.effectAllowed = 'copy'; });
    n.addEventListener('dragend', () => { dragSrc = null; clearHover(); });
    n.addEventListener('click', () => { const s = src(); if (s.coll) addShape(s.coll); else addMiddle(s); });
    return n;
  }

  // ---- Leiste mit Formen & Mustern
  let shelfOpen = remember('live.formen') !== '0', shelfTab = remember('live.formen.tab') || SHAPE_GROUPS[0].id;
  /** Kollisionsform anklicken statt ziehen: in die Mitte der Ansicht */
  function addShape(id) {
    const auto = COLL_SHAPES.find((x) => x.id === id).auto && !spec.scene;
    const hit = auto ? null : middle();
    if (auto || hit) { const p = coll.create(id, hit); if (p) coll.add(p); }
  }
  function drawShelf() {
    if (st.mode === 'coll') {
      shelf.classList.remove('hidden');
      shelf.replaceChildren(h('div.live-shelf-head', h('b.small', 'Kollisionsformen'), h('span.muted.small', 'Auf ein Teil ziehen: Die Form passt sich an (z. B. an ein Tischbein). Mit Strg = frei hinstellen. Anklicken = in die Mitte.')),
        h('div.live-shelf-row', COLL_SHAPES.map((s) => {
          const it = dragItem(() => ({ coll: s.id }), s.icon, s.name, 'live-shape', s.tip || 'Auf das Modell ziehen (Strg = frei hinstellen) oder anklicken');
          it.classList.add('solid'); it.append(h('span', s.name));
          return it;
        })));
      return;
    }
    shelf.classList.toggle('hidden', !shelfOpen);
    if (!shelfOpen) return;
    const group = SHAPE_GROUPS.find((x) => x.id === shelfTab) || SHAPE_GROUPS[0];
    const row = h('div.live-shelf-row', group.items.map((d) => {
      if (!shapeThumbs.has(d.id)) shapeThumbs.set(d.id, shapeThumb(d.id));
      const it = dragItem(() => ({ name: d.name, shape: newShape(d.id) }), shapeThumbs.get(d.id), d.name, 'live-shape', d.tile && spec.prefer !== 'sticker' ? 'Auf das Modell ziehen oder anklicken – füllt die ganze Fläche' : 'Auf das Modell ziehen oder anklicken');
      if (d.tile) it.classList.add('pattern');
      it.append(h('span', d.name));
      return it;
    }));
    row.addEventListener('wheel', (e) => { if (!e.deltaX) { row.scrollLeft += e.deltaY; e.preventDefault(); } }, { passive: false });
    shelf.replaceChildren(h('div.live-shelf-head', seg(SHAPE_GROUPS.map((x) => [x.id, x.label]), group.id, (v) => { shelfTab = v; remember('live.formen.tab', v); drawShelf(); }),
      h('span.muted.small', 'Auf das Modell ziehen oder anklicken – Farben und Form danach rechts einstellen'), h('div.spacer'),
      h('button.icon', { title: 'Leiste schließen', onclick: () => toggleShelf() }, '✕')), row);
  }
  function toggleShelf() { shelfOpen = !shelfOpen; remember('live.formen', shelfOpen ? '1' : '0'); drawShelf(); drawPanel(); }

  function drawPanel() {
    if (st.closing) return;
    const keep = panel.scrollTop, focus = document.activeElement && panel.contains(document.activeElement) ? document.activeElement.dataset.f : null;
    fields = [];
    const last = () => (st.undoCount ? [section(null, h('button.btn.small', { onclick: undoApply, title: `Stellt die Dateien vor dem letzten „Übernehmen“${skins ? ' (oder Anlegen einer Folie)' : ''} wieder her` }, '↩ Letzte Änderung zurücknehmen'))] : []);
    if (st.mode === 'coll') {
      const body = coll.sections(section, seg);
      if (spec.scene) body.push(section(null, h('p.muted.small', { style: { margin: 0 } }, 'Deine Teile bleiben hier immer einzeln bearbeitbar. Beim Export baut das Tool sie in die Kollision des Interiors ein.')));
      const listTop = (panel.querySelector('.live-layers') || {}).scrollTop || 0;
      panel.replaceChildren(...body, ...last());
      panel.scrollTop = keep;
      const list = panel.querySelector('.live-layers'), on = list && list.querySelector('.sel');
      if (list) list.scrollTop = listTop;
      if (on) { const y = on.offsetTop - list.offsetTop; list.scrollTop = Math.min(y, Math.max(listTop, y + on.offsetHeight + 4 - list.clientHeight)); }
      if (focus) { const n = panel.querySelector(`[data-f="${focus}"]`); if (n) n.focus(); }
      return;
    }
    const l = layer(), lib = [...LIB.values()].filter((x) => !x.hidden).reverse();
    const skinList = panel.querySelector('.live-skins'), skinTop = skinList && st.skinShown === skins.current ? skinList.scrollTop : null;
    const skinSec = skinSection();
    const parts = [
      ...(skinSec ? [skinSec] : []),
      section('Bild auf das Modell ziehen',
        h('div.row.gap-s.wrap',
          h('button.btn.small', { onclick: choose }, '📁 Bild wählen …'),
          h('button.btn.small', { onclick: () => { const n = addMiddle({ name: 'Text', text: { text: 'TEXT', font: 'Impact', color: '#ffffff', stroke: null, strokeW: 4, bold: false, italic: false } }); if (n) setTimeout(() => { const t = panel.querySelector('textarea'); if (t) { t.focus(); t.select(); } }, 30); }, title: 'Schriftzug auf das Modell setzen' }, '🔤 Text'),
          h('button.btn.small', { onclick: () => addMiddle({ name: 'Farbe', color: '#c62828', blend: 'color' }, { whole: true }), title: 'Fläche in der Mitte der Ansicht umfärben' }, '🎨 Umfärben'),
          h(`button.btn.small${shelfOpen ? '.primary' : ''}`, { onclick: toggleShelf, title: 'Streifen, Wellen, Sterne, Tarnmuster … (Leiste unter der 3D-Ansicht)' }, '✨ Formen & Muster')),
        lib.length ? h('div.live-lib', lib.slice(0, 40).map((im) => dragItem(() => ({ img: im.id, name: im.name }), im.thumb, im.name)))
          : h('p.muted.small', { style: { margin: '8px 0 0' } }, 'Ziehe ein Bild aus dem Ordner direkt auf das 3D-Modell. Mit gedrückter Strg-Taste füllt es die ganze Fläche.'),
        spec.note ? h('p.muted.small', { style: { margin: '8px 0 0' } }, spec.note) : null),
    ];
    if (st.doc.layers.length) {
      parts.push(section('Ebenen', h('div.live-layers', [...st.doc.layers].reverse().map((x) => h(`div.live-layer${x.id === st.sel ? '.sel' : ''}`, { onclick: () => { st.sel = x.id; drawPanel(); drawHandles(); } },
        h('button.icon', { title: x.visible === false ? 'Einblenden' : 'Ausblenden', onclick: (e) => { e.stopPropagation(); x.visible = x.visible === false; touch(); commit(); drawPanel(); buttons(); } }, x.visible === false ? '🚫' : '👁'),
        h('img', { src: thumb(x) || '' }),
        h('span.grow.name', x.text ? x.text.text.replace(/\n/g, ' ') : x.name || 'Bild'),
        h('span.muted.small', x.type === 'fill' ? 'Fläche' : x.kind === 'sticker' ? 'Aufkleber' : 'Textur'),
        h('button.icon', { title: 'Nach vorne', onclick: (e) => { e.stopPropagation(); order(x, 1); } }, '▲'),
        h('button.icon', { title: 'Nach hinten', onclick: (e) => { e.stopPropagation(); order(x, -1); } }, '▼'),
        h('button.icon', { title: 'Löschen (Entf)', onclick: (e) => { e.stopPropagation(); remove(x); } }, '✕'))))));
    }
    if (l) parts.push(...properties(l));
    if (st.stickers.length) {
      parts.push(section('Eingebaute Aufkleber', h('div.live-layers', st.stickers.map((s, i) => h('div.live-layer', h('img', { src: s.thumb || '' }), h('span.grow.name', `Aufkleber ${i + 1}`),
        h('button.icon', { title: 'Aus dem Modell entfernen', onclick: () => removeSticker(s) }, '✕'))))));
    }
    parts.push(...last());
    panel.replaceChildren(...parts);
    panel.scrollTop = keep;
    const list = panel.querySelector('.live-skins');
    if (list) {   // Rollstand der Folien behalten, nach einem Wechsel die gewählte zeigen
      const on = list.querySelector('.on');
      list.scrollTop = skinTop !== null ? skinTop : on ? on.offsetTop - list.offsetTop - 4 : 0;
      st.skinShown = skins.current;
    }
    if (focus) { const n = panel.querySelector(`[data-f="${focus}"]`); if (n) n.focus(); }
  }

  function properties(l) {
    const out = [], a = l.adj, fill = l.type === 'fill', t = l.kind === 'paint' ? engine.targets.get(l.target) : null;
    const prim = engine.prims.find((p) => p.key && p.key === l.target && p.editable);
    if (l.text) {
      const x = l.text, upd = () => { const im = imageOf(l); const k = im.canvas.width / im.canvas.height; l.w = l.h * k; touch(); syncFields(); drawHandles(); };
      const area = h('textarea', { rows: 2, 'data-f': 'text', oninput: () => { x.text = area.value; const lines = Math.max(1, area.value.split('\n').length); l.h = l.h / (x.n || 1) * lines; x.n = lines; upd(); }, onchange: () => { commit(); drawPanel(); } });
      area.value = x.text;
      out.push(section('Text', area,
        h('div.row.gap-s.wrap', { style: { marginTop: '6px' } },
          h('select', { onchange: (e) => { x.font = e.target.value; upd(); commit(); } }, FONTS.map((f) => h('option', { value: f, selected: f === x.font || null }, f))),
          h('input', { type: 'color', value: x.color, title: 'Schriftfarbe', oninput: (e) => { x.color = e.target.value; upd(); }, onchange: () => { commit(); drawPanel(); } }),
          h(`button.btn.small${x.bold ? '.primary' : ''}`, { onclick: () => { x.bold = !x.bold; upd(); commit(); drawPanel(); }, title: 'Fett' }, 'F'),
          h(`button.btn.small${x.italic ? '.primary' : ''}`, { onclick: () => { x.italic = !x.italic; upd(); commit(); drawPanel(); }, title: 'Kursiv' }, 'K')),
        h('div.row.gap-s', { style: { marginTop: '6px' } }, check('Umrandung', () => x.stroke, (v) => { x.stroke = v ? '#000000' : null; upd(); }),
          x.stroke ? h('input', { type: 'color', value: x.stroke, oninput: (e) => { x.stroke = e.target.value; upd(); }, onchange: commit }) : null,
          x.stroke ? h('input', { type: 'range', min: 1, max: 15, value: x.strokeW, style: { width: '90px' }, title: 'Dicke', oninput: (e) => { x.strokeW = Number(e.target.value); upd(); }, onchange: commit }) : null)));
    }
    const def = l.shape ? shapeOf(l.shape.id) : null, long = !!def && !!(def.band || def.tile);
    if (def) {
      const x = l.shape, redraw = () => { touch(); syncFields(); };
      const swap = (id) => {
        const next = shapeOf(id), nl = !!(next.band || next.tile);
        l.shape = newShape(id, x); l.name = next.name;
        if (nl) l.along = true; else delete l.along;
        if (!fill && long && !nl) { l.h *= 1.5; l.w = l.h * next.aspect; l.wrap = 0.35; }   // langes Band → Figur in passender Größe
        else if (!fill && !(nl && long)) l.h = l.w / next.aspect;
        touch(); commit(); drawPanel();
      };
      const groups = fill ? SHAPE_GROUPS.filter((q) => q.items[0].tile) : SHAPE_GROUPS;
      out.push(section('Form',
        h('label.live-field', h('span.live-label', 'Vorlage'), h('select', { onchange: (e) => swap(e.target.value) },
          groups.map((q) => h('optgroup', { label: q.label }, q.items.map((d) => h('option', { value: d.id, selected: d.id === x.id || null }, d.name)))))),
        ...def.colors.map(([k, label, base, nullable]) => h('div.live-field.live-color',
          nullable ? h('label.check.small.live-label', h('input', { type: 'checkbox', checked: !!x[k], onchange: (e) => { x[k] = e.target.checked ? base || '#000000' : null; if (e.target.checked && k === 'c2' && x.o === 0) x.o = 0.15; redraw(); commit(); drawPanel(); } }), label) : h('span.live-label', label),
          x[k] ? h('input', { type: 'color', value: x[k], oninput: (e) => { x[k] = e.target.value; redraw(); }, onchange: () => { commit(); drawPanel(); } }) : h('span.muted.small', 'durchsichtig'))),
        ...[...def.opts, ...(def.tile && !fill ? [['k', 'Wiederholen', 0.5, 12, 0.1, 2, '×']] : [])].filter(([, , min, max]) => min < max).map(([k, label, min, max, step, base, unit]) =>
          slider(label, { get: () => x[k], set: (v) => { x[k] = v; }, min, max, step, reset: base, text: (v) => (unit === '%' ? `${Math.round(v * 100)} %` : unit ? `${v.toFixed(1)}${unit}` : `${v}`) })),
        def.seed !== undefined ? h('div', h('button.btn.small', { onclick: () => { x.seed = (x.seed || 0) + 1; redraw(); commit(); drawPanel(); }, title: 'Gleiche Vorlage, zufällig neu verteilt' }, '🎲 Neu würfeln')) : null));
    }
    const pos = [];
    if (l.color) pos.push(h('div.row.gap-s', h('span.live-label', 'Farbe'), h('input', { type: 'color', value: l.color, oninput: (e) => { l.color = e.target.value; touch(); }, onchange: () => { commit(); drawPanel(); } })));
    if (!fill && spec.decals) {
      pos.push(h('div.muted.small', 'Wie soll das Bild aufs Modell?'), seg([
        ['paint', 'In die Textur', 'Das Bild wird fest in die Textur gemalt', !prim],
        ['sticker', 'Aufkleber', 'Eigenes, hauchdünnes Teil auf der Oberfläche – gestochen scharf und nur an dieser einen Stelle']], l.kind, (k) => setKind(l, k)));
    }
    if (!l.text && !l.color && (!def || def.tile)) {
      pos.push(seg([['logo', def ? 'Eine Stelle' : 'Logo', 'Einzelnes Bild an einer Stelle'], ['fill', 'Ganze Fläche', 'Das Bild ersetzt oder überdeckt die komplette Textur', !prim]], l.type, (v) => {
        if (v === l.type) return;
        if (v === 'fill') Object.assign(l, { type: 'fill', kind: 'paint', rep: l.rep || 1, off: l.off || [0, 0], rot: 0 });
        else { const p = l.c ? null : middle(); if (!l.c && !p) return; l.type = 'logo'; if (p) { const n = newLayer({ img: l.img, bg: l.bg, shape: l.shape }, p); if (!n) { l.type = 'fill'; return; } Object.assign(l, { w: n.w, h: n.h, c: n.c, n: n.n, up: n.up, kind: n.kind, target: n.target, along: n.along, lack: n.lack }); } }
        touch(); commit(); drawPanel();
      }));
    }
    if (fill) {
      if (!l.color) {
        pos.push(slider('Wiederholen', { get: () => Math.log2(l.rep), set: (v) => { l.rep = 2 ** v; }, min: -3, max: 5, step: 0.05, reset: 0, text: () => `${l.rep.toFixed(l.rep < 10 ? 1 : 0)}×` }),
          slider('Schieben ↔', { get: () => l.off[0], set: (v) => { l.off[0] = v; }, min: -1, max: 1, step: 0.005, reset: 0, text: (v) => `${Math.round(v * 100)} %` }),
          slider('Schieben ↕', { get: () => l.off[1], set: (v) => { l.off[1] = v; }, min: -1, max: 1, step: 0.005, reset: 0, text: (v) => `${Math.round(v * 100)} %` }));
      }
    } else {
      const lo = Math.log(minSize), hi = Math.log(maxSize());
      pos.push(slider('Größe', { get: () => Math.log(Math.max(l.w, l.h)), set: (v) => { const k = Math.exp(v) / Math.max(l.w, l.h); l.w *= k; l.h *= k; }, min: lo, max: hi, step: 0.005, text: () => `${cm(l.w)} × ${cm(l.h)}` }));
    }
    if (!l.color) {
      pos.push(slider('Drehen', { get: () => Math.round((-(l.rot || 0) * 180) / Math.PI), set: (v) => { l.rot = (-v * Math.PI) / 180; }, min: -180, max: 180, reset: 0, text: (v) => `${v}°` }));
      pos.push(h('div.row.gap-s.wrap',
        h('button.btn.small', { onclick: () => { l.flip = !l.flip; touch(); commit(); } }, '⇋ Spiegeln'),
        !fill && long ? h('button.btn.small', { onclick: () => { if (!engine.fullLength(l)) { toast('Hier wurde keine passende Fläche gefunden.', 'warn'); return; } touch(); commit(); drawPanel(); }, title: 'Der Länge nach über das ganze Teil ziehen (z. B. von der Haube bis zum Heck)' }, '↔ Ganze Länge') : null,
        !fill && !long ? h('button.btn.small', { onclick: () => { const im = imageOf(l), k = im.canvas.width / im.canvas.height; l.h = l.w / k; touch(); commit(); syncFields(); }, title: 'Verzerrung zurücknehmen' }, 'Seitenverhältnis') : null,
        !fill ? h('button.btn.small', { onclick: () => { l.rot = 0; l.up = null; const v = axes({ ...l, up: [0, 1, 0] }).n; l.up = l.along ? engine.upAlong(v, null) : engine.upFor(v, null); touch(); commit(); syncFields(); } }, 'Gerade') : null,
        h('button.btn.small', { onclick: () => duplicate(l), title: 'Strg+D' }, '⧉ Kopie')));
    }
    if (!fill) {
      pos.push(slider('Rundung', { get: () => l.wrap ?? 0.35, set: (v) => { l.wrap = v; }, min: 0.03, max: 1.5, step: 0.01, reset: 0.35, text: (v) => `${Math.round(v * 100)} %`, title: 'Wie weit das Bild um Rundungen und Kanten herumreicht. Kleiner = nur die direkte Fläche.' }),
        check('Auch auf die andere Seite', () => l.mirror, (v) => { l.mirror = v; }, 'Dasselbe Bild an der gleichen Stelle gegenüber (links/rechts). Schrift bleibt lesbar.'));
      if (l.kind === 'sticker' && spec.decals.vehicle) pos.push(check('Nur auf dem Lack', () => l.lack, (v) => { l.lack = v; }, 'Scheiben, Lampen, Kunststoff und Innenraum bleiben frei'));
      if (l.kind === 'paint' && !(prim && prim.livery) && engine.prims.some((p) => p.editable && p.key && p.key !== l.target && !p.livery)) pos.push(check('Auch über angrenzende Materialien', () => l.spread, (v) => { l.spread = v; }, 'Das Bild läuft über Nähte zu Teilen mit anderer Textur weiter'));
    }
    out.push(section('Position', ...pos));

    const pct = (v) => `${v > 0 ? '+' : ''}${Math.round(v * 100)}`;
    const look = [slider('Deckkraft', { get: () => l.opacity, set: (v) => { l.opacity = v; }, min: 0, max: 1, step: 0.01, reset: 1, text: (v) => `${Math.round(v * 100)} %` })];
    if (l.kind === 'paint') {
      look.push(h('label.live-field', h('span.live-label', 'Mischen'), h('select', { onchange: (e) => { l.blend = e.target.value; touch(); commit(); } },
        [['normal', 'Deckend'], ['color', 'Einfärben (Falten bleiben)'], ['multiply', 'Abdunkeln (auf hellem Stoff)'], ['screen', 'Aufhellen (auf dunklem Stoff)'], ['overlay', 'Einarbeiten']].map(([v, n]) => h('option', { value: v, selected: v === l.blend || null }, n)))));
    }
    if (!l.color && !def) {
      look.push(slider('Helligkeit', { get: () => a.b, set: (v) => { a.b = v; }, min: -0.6, max: 0.6, step: 0.01, reset: 0, text: pct }),
        slider('Kontrast', { get: () => a.c, set: (v) => { a.c = v; }, min: -0.8, max: 1, step: 0.01, reset: 0, text: pct }),
        slider('Sättigung', { get: () => a.s, set: (v) => { a.s = v; }, min: -1, max: 1, step: 0.01, reset: 0, text: pct }),
        slider('Farbton', { get: () => a.h, set: (v) => { a.h = v; }, min: -180, max: 180, reset: 0, text: (v) => `${v}°` }));
      if (!l.text) {
        look.push(h('div.row.gap-s', check('Einfarbig', () => l.mono, (v) => { l.mono = v ? '#ffffff' : null; }, 'Ganzes Logo in einer Farbe'),
          l.mono ? h('input', { type: 'color', value: l.mono, oninput: (e) => { l.mono = e.target.value; touch(); }, onchange: commit }) : null),
        check('Hintergrund entfernen', () => l.bg, (v) => { l.bg = v ? 20 : 0; }, 'Einfarbigen Hintergrund (z. B. Weiß) durchsichtig machen'));
        if (l.bg) look.push(slider('Stärke', { get: () => l.bg, set: (v) => { l.bg = v; }, min: 1, max: 100, text: (v) => `${v}` }));
      }
    }
    out.push(section('Aussehen', ...look));

    if (t && t.state === 'failed') out.push(section(null, h('p.small.live-warn', 'Die Textur dieser Fläche konnte nicht gelesen werden.')));
    if (t && t.state === 'ready') {
      const [w, h2] = st.doc.res[t.key] || [t.w, t.h], sizes = [1, 2, 4, 8].map((k) => [t.w * k, t.h * k]).filter(([x, y]) => Math.max(x, y) <= 4096 || (x === t.w && y === t.h));
      const px = !fill && l.density ? Math.round(Math.max(l.w, l.h) * l.density * (w / t.w)) : 0;
      out.push(section('Textur', h('div.small', h('b', t.name), h('span.muted', ` · ${t.format}`)),
        h('label.live-field', h('span.live-label', 'Auflösung'), h('select', { onchange: (e) => { const s = sizes[e.target.selectedIndex]; if (s[0] === t.w) delete st.doc.res[t.key]; else st.doc.res[t.key] = s; touch(); commit(); drawPanel(); } },
          sizes.map(([x, y]) => h('option', { selected: x === w || null }, `${x} × ${y}${x === t.w ? ' (Original)' : ''}`)))),
        px && px < 256 && Math.max(w, h2) < 4096 ? h('p.small.live-warn', `Das Bild hat hier nur etwa ${px} Bildpunkte und wirkt im Spiel unscharf. Tipp: Auflösung erhöhen${spec.decals ? ' oder „Aufkleber“ wählen' : ''}.`) : null,
        spec.variants && spec.variants(t).length ? check(spec.variantsLabel || 'Für alle Farbvarianten übernehmen', () => st.allVariants, (v) => { st.allVariants = v; }) : null));
    }
    return out;
  }

  // ---- Übernehmen
  /** then: läuft nach dem Schreiben und vor dem Neuladen (z. B. auf eine andere Folie wechseln). */
  async function apply(then) {
    commit();
    const solid = !!coll && coll.changed, pictures = st.doc.layers.some((l) => l.visible !== false);
    if (!pictures && !solid) { toast(st.mode === 'coll' ? 'An der Kollision hat sich nichts geändert.' : 'Es liegt noch kein Bild auf dem Modell.', 'info'); return; }
    let res = null, r = null;
    UI.busy(pictures ? 'Bilder werden eingerechnet …' : 'Kollision wird gebaut …');
    try {
      await new Promise((k) => setTimeout(k, 30));   // Anzeige zuerst zeichnen lassen
      engine.doc = st.doc;
      res = !pictures ? { textures: [], stickers: [], failed: [] } : await engine.bake({ partners: (t) => [...(spec.partners ? spec.partners(t) : []), ...(st.allVariants && spec.variants ? spec.variants(t) : [])], onStep: (n) => UI.progress({ text: `${n} wird eingerechnet …` }) });
      if (res.failed.length) toast(`Nicht lesbar: ${res.failed.join(', ')}`, 'warn', 9000);
      if (!res.textures.length && !res.stickers.length && !solid) { toast('Die Bilder treffen keine bearbeitbare Fläche.', 'warn'); return; }
      r = await call('live:apply', { textures: res.textures, stickers: res.stickers, ...(res.stickers.length ? spec.decals : {}), keys: spec.keys || [], label: spec.title || '',
        collision: solid ? { file: spec.scene ? spec.scene.file : spec.main.file, parts: coll.output(), interior: spec.scene ? { rooms: spec.scene.rooms } : null } : null });
    } catch (e) { toast(`Übernehmen fehlgeschlagen: ${e.message}`, 'error'); } finally { UI.done(); }
    if (!r) return;
    if (!r.files.length) { toast('Es hat sich nichts geändert – das Bild trifft keine sichtbare Stelle der Textur.', 'warn', 8000); return; }
    if (r.collision && r.collision.parts && !r.collision.linked) toast('Die Kollision ist im Modell, aber kein Archetyp (.ytyp) im Paket verweist darauf. Ohne den benutzt das Spiel sie nicht.', 'warn', 12000);
    const names = [...new Set(r.files.map(UI.base))];
    toast(`✓ Übernommen: ${names.slice(0, 3).join(', ')}${names.length > 3 ? ` und ${names.length - 3} weitere Dateien` : ''}`, 'ok', 7000);
    await fresh(r.files, then);
  }
  async function fresh(files, then) {
    st.changed = true;
    st.doc = { layers: [], res: {} }; st.sel = null; st.undo = []; st.redo = []; saved = JSON.stringify(st.doc);
    if (spec.onApplied) await spec.onApplied(files);
    if (then) await then();
    if (skins) { await skins.refresh(); Object.assign(spec, skins.scene()); }
    await loadModel(true);
    drawPanel(); buttons(); drawHandles();
  }
  async function undoApply() {
    if (dirty() && !await UI.confirm('Zurücknehmen?', 'Alles, was gerade auf dem Modell liegt und noch nicht übernommen ist, geht dabei verloren.', 'Zurücknehmen')) return;
    const r = await call('live:undo', { keys: spec.keys || [] }, { busyText: 'Wird zurückgenommen …' });
    if (!r) return;
    toast('↩ Der Stand vor der letzten Änderung ist wieder da.');
    fresh(r.files);
  }
  async function removeSticker(s) {
    if (dirty()) { toast('Bitte zuerst die aktuellen Änderungen übernehmen oder löschen.', 'info'); return; }
    if (!await UI.confirm('Aufkleber entfernen?', 'Der Aufkleber wird aus dem Modell gelöscht.', 'Entfernen', { danger: true })) return;
    const r = await call('live:removeStickers', { models: spec.decals.models, names: [s.name], ytds: spec.decals.ytd ? [spec.decals.ytd] : [], keys: spec.keys || [] }, { busyText: 'Aufkleber wird entfernt …' });
    if (r) fresh(r.files);
  }

  async function close(force) {
    if (st.closing) return;
    if (!force && dirty()) {
      const ok = await UI.confirm('Ohne Übernehmen schließen?', 'Deine Änderungen sind noch nicht in die Dateien übernommen und gehen verloren.', 'Verwerfen', { danger: true });
      if (!ok) return;
    }
    st.closing = true;
    document.removeEventListener('keydown', onKey, true); document.removeEventListener('paste', onPaste, true);
    cancelAnimationFrame(dragFrame); cancelAnimationFrame(moveFrame); clearTimeout(wheelTimer);
    if (coll) coll.dispose();
    engine.dispose();
    if (spec.scene) await api.sceneSetCollision([], false); else { api.clear(); api.setGround('main'); }
    V.setLive(null);
    putBack();
    root.remove(); open = null;
    if (spec.onClose) spec.onClose(st.changed);
  }

  st.api = { coll, setMode, addShape, add, addMiddle, touch, commit, apply, close, drawPanel, layer, readImages, pick: (x, y) => engine.pick(x, y) };   // auch für Tests
  drawModes(); drawHint(); drawShelf();
  if (!await loadModel(false)) { await close(true); return; }
  drawPanel(); buttons();
}

window.LiveEdit = {
  open: (spec) => {
    if (!window.Viewer3D) { toast('Die 3D-Ansicht lädt noch – bitte gleich nochmal.', 'info'); return undefined; }
    return openEditor(spec);
  },
  isOpen: () => !!open,
  /** Lässt sich die Kollision dieser Datei bearbeiten? true oder der Grund, warum nicht. */
  collision: (file) => (/\.ydr$/i.test(file) ? true
    : /\.yft$/i.test(file) ? 'Das ist ein bewegliches Objekt (.yft). Es bringt seine Kollision schon mit – ändern lässt sie sich in Blender.'
      : 'Dieses Dateiformat (.ydd) kann keine Kollision enthalten. Kollision geht nur bei .ydr-Modellen.'),
  get state() { return open; },
  register,
};
