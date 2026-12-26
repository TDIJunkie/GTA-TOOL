'use strict';
// Tattoo Studio: eigene Tattoos zeichnen oder zusammensetzen, auf dem Körper platzieren, Originale übernehmen oder ersetzen, als FiveM-Paket exportieren.

const TattooStudio = (() => {
  const { h, call, toast, modal, base } = UI, D = TattooDraw, K = SkinView;
  const $ = (id) => document.getElementById(id), clone = (o) => JSON.parse(JSON.stringify(o, (k, v) => (k[0] === '_' ? undefined : v)));
  const num = (v, n = 0) => Number(v).toLocaleString('de-DE', { maximumFractionDigits: n, minimumFractionDigits: n });
  const MOTIFS = [['rose', 'Rose'], ['totenkopf', 'Totenkopf'], ['drache', 'Drache'], ['wolf', 'Wolf'], ['loewe', 'Löwe'], ['tiger', 'Tiger'], ['adler', 'Adler'], ['eule', 'Eule'], ['schlange', 'Schlange & Dolch'], ['koi', 'Koi'], ['phoenix', 'Phönix'], ['panther', 'Panther'], ['krake', 'Krake'], ['rabe', 'Rabe'], ['schwalbe', 'Schwalbe'], ['schmetterling', 'Schmetterling'], ['skorpion', 'Skorpion'], ['netz', 'Spinnennetz'], ['oni', 'Oni-Maske'], ['fluegel', 'Flügel'], ['feder', 'Federn'], ['lotus', 'Lotus'], ['mandala', 'Mandala'], ['tribal', 'Tribal'], ['kompass', 'Kompass'], ['anker', 'Anker'], ['schiff', 'Segelschiff'], ['uhr', 'Taschenuhr'], ['krone', 'Krone'], ['herz', 'Herz'], ['kreuz', 'Kreuz'], ['karten', 'Karten & Würfel']];
  // Gute Stellen zum Anfangen: Bereich, x, y, Größe in cm, Drehung, Ansicht, Abweichung bei Frauen
  const SPOTS = [['Brust', 0, 0.727, 0.585, 22, 0, 'vorne', { x: 0.741, y: 0.675, cm: 11 }], ['Herzseite', 0, 0.82, 0.66, 11, 0, 'vorne', { y: 0.7, cm: 8 }], ['Bauch', 0, 0.727, 0.42, 16, 0, 'vorne', { y: 0.4 }], ['Rücken', 0, 0.237, 0.56, 32, 0, 'ruecken'], ['Schulterblatt', 0, 0.33, 0.66, 13, 0, 'ruecken'], ['Steiß', 0, 0.226, 0.31, 15, 0, 'ruecken', { x: 0.237, y: 0.38, cm: 18 }],
    ['Oberarm links', 2, 0.5, 0.72, 11, 0, 'links'], ['Unterarm links', 2, 0.5, 0.46, 9, 0, 'links'], ['Handrücken links', 2, 0.5, 0.25, 6, 0, 'links', { y: 0.2, cm: 5 }], ['Oberarm rechts', 3, 0.5, 0.72, 11, 0, 'rechts'], ['Unterarm rechts', 3, 0.5, 0.46, 9, 0, 'rechts'], ['Handrücken rechts', 3, 0.5, 0.25, 6, 0, 'rechts', { y: 0.2, cm: 5 }],
    ['Oberschenkel links', 4, 0.5, 0.72, 16, 0, 'beine'], ['Wade links', 4, 0.675, 0.4, 13, 0, 'beinehinten', { x: 0.75 }], ['Schienbein links', 4, 0.5, 0.36, 13, 0, 'beine'], ['Oberschenkel rechts', 5, 0.5, 0.72, 16, 0, 'beine'], ['Wade rechts', 5, 0.325, 0.4, 13, 0, 'beinehinten', { x: 0.25 }], ['Schienbein rechts', 5, 0.5, 0.36, 13, 0, 'beine'],
    ['Hals links', 1, 0.75, 0.34, 7, 0, 'profil'], ['Hals rechts', 1, 0.25, 0.34, 7, 0, 'gesicht'], ['Nacken', 1, 0.0, 0.42, 8, 0, 'nacken'], ['Wange', 1, 0.64, 0.56, 3.5, 0, 'gesicht'], ['Stirn', 1, 0.5, 0.72, 6, 0, 'gesicht']];

  const S = { items: null, sel: null, dirty: false, sex: 'm', tab: 'motiv', mode: 'body', layer: 0, tone: 0.1, coll: 'meine_tattoos', scale: {}, others: true };
  const cur = () => (S.items && S.items.find((x) => x.id === S.sel)) || null;
  // Eintrag: { id, label, zone, layers, look, m/f: { x, y, cm, ratio, r, flip, on }, same, cost, vis, replace, orig, type, scalp }
  const hist = { past: [], next: [], key: null, at: 0 };

  // ================================================================ Start

  function init() {
    document.querySelectorAll('[data-ttopen]').forEach((b) => b.addEventListener('click', async () => { const p = await call('dialog:open', { kind: b.dataset.ttopen }); if (p && p.length) open(p); }));
    $('tt-new').addEventListener('click', newDialog); $('tt-add').addEventListener('click', newDialog); $('tt-gta').addEventListener('click', () => gtaDialog());
    $('tt-close').addEventListener('click', closeAll); $('tt-export').addEventListener('click', exportDialog);
    const view = $('view-tattoo'), dz = $('tt-drop');
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); });
    view.addEventListener('dragleave', (e) => { if (!view.contains(e.relatedTarget)) dz.classList.remove('over'); });
    view.addEventListener('drop', async (e) => {
      e.preventDefault(); dz.classList.remove('over'); const files = [...e.dataTransfer.files], pics = files.filter(isPic), paths = files.filter((f) => !isPic(f)).map((f) => window.api.pathForFile(f)).filter(Boolean);
      if (paths.length) return open(paths);
      // Bild auf den Körper ziehen: genau dort landet das neue Tattoo
      const at = S.mode === 'body' && K.api && e.target.tagName === 'CANVAS' ? K.pick(e) : null, onTable = S.mode === 'table' && e.target.closest('.tt-tablebox');
      for (const f of pics) { const file = await keepBlob(f); if (!file) continue; if (onTable && cur()) addLayer(imageLayer(file, f.name)); else await create({ label: nameOf(f.name), layers: [imageLayer(file, f.name)], at }); }
      if (!pics.length && files.length) toast('Hier kannst du Bilder oder ein fertiges Tattoo-Paket ablegen.', 'warn');
    });
    document.addEventListener('paste', async (e) => { if (App.view !== 'tattoo' || document.querySelector('.modal-back')) return; const f = [...(e.clipboardData?.files || [])].find(isPic); if (!f) return; const file = await keepBlob(f); if (!file) return; if (S.mode === 'table' && cur()) addLayer(imageLayer(file, 'Eingefügt')); else create({ label: 'Eingefügtes Bild', layers: [imageLayer(file, 'Eingefügt')] }); });
    document.addEventListener('keydown', (e) => {
      if (App.view !== 'tattoo' || !cur() || document.querySelector('.modal-back') || (e.target.closest && e.target.closest('input[type=text], input[type=number], textarea'))) return;
      const k = e.key.toLowerCase(), ctrl = e.ctrlKey || e.metaKey;
      if (ctrl && k === 'z' && !e.shiftKey) { e.preventDefault(); undo(-1); } else if (ctrl && (k === 'y' || (k === 'z' && e.shiftKey))) { e.preventDefault(); undo(1); } else if (ctrl && k === 'd') { e.preventDefault(); duplicate(cur()); }
      else if (k === 'delete') { if (S.mode === 'table') dropLayer(); else remove(cur()); }
      else if (k.startsWith('arrow') && S.mode === 'body') { const it = cur(), s = it[S.sex]; if (it.replace) return; e.preventDefault(); const d = e.shiftKey ? 0.01 : 0.002; before('pfeil'); s.x += k === 'arrowright' ? d : k === 'arrowleft' ? -d : 0; s.y += k === 'arrowup' ? d : k === 'arrowdown' ? -d : 0; moved(it); }
    });
  }
  const isPic = (f) => /^image\//.test(f.type) || /\.(png|jpe?g|webp|gif|bmp|svg|tga|dds|tiff?)$/i.test(f.name);
  const nameOf = (n) => (n || 'Tattoo').replace(/\.[^.]+$/, '').replace(/[_-]+/g, ' ').trim().slice(0, 40) || 'Tattoo';
  const imageLayer = (file, name) => ({ t: 'img', file, name: nameOf(name), x: 0.5, y: 0.5, s: 1, r: 0, op: 1 });

  async function show() { await call('studio:set', { studio: 'tattoo' }, { quiet: true }); await renderAll(); }

  /** Bild (Datei vom PC oder Zwischenablage) auf höchstens 1024 Pixel bringen, leeren Rand abschneiden und in der Sitzung ablegen */
  async function keepBlob(f) {
    const path = window.api.pathForFile(f), r = await call('live:image', { path: path || null, data: path ? null : new Uint8Array(await f.arrayBuffer()), name: f.name || 'bild.png' }); if (!r) return null;
    let img; try { img = r.type === 'image/svg+xml' ? await svg(r.data) : await createImageBitmap(new Blob([r.data], { type: r.type })); } catch { toast(`${f.name || 'Das Bild'} konnte nicht gelesen werden.`, 'error'); return null; }
    return keepImage(img);
  }
  const svg = (d) => new Promise((ok, no) => { const i = new Image(), u = URL.createObjectURL(new Blob([d], { type: 'image/svg+xml' })); i.onload = () => { const c = D.canvas(1024), k = 1024 / Math.max(i.width || 1, i.height || 1), w = (i.width || 1024) * k, q = (i.height || 1024) * k; c.width = w; c.height = q; c.getContext('2d').drawImage(i, 0, 0, w, q); URL.revokeObjectURL(u); ok(c); }; i.onerror = no; i.src = u; });
  async function keepImage(img) {
    const k = Math.min(1, 1024 / Math.max(img.width, img.height)), c = document.createElement('canvas'); c.width = Math.max(1, Math.round(img.width * k)); c.height = Math.max(1, Math.round(img.height * k)); const g = c.getContext('2d', { willReadFrequently: true }); g.imageSmoothingQuality = 'high'; g.drawImage(img, 0, 0, c.width, c.height);
    const d = g.getImageData(0, 0, c.width, c.height).data, W = c.width; let x0 = W, x1 = -1, y0 = c.height, y1 = -1; for (let i = 3; i < d.length; i += 4) if (d[i] > 6) { const p = i >> 2, x = p % W, y = (p / W) | 0; if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
    if (x1 < 0) { toast('Das Bild ist leer.', 'warn'); return null; }
    const o = document.createElement('canvas'); o.width = x1 - x0 + 1; o.height = y1 - y0 + 1; o.getContext('2d').drawImage(c, -x0, -y0); return keepCanvas(o);
  }
  async function keepCanvas(c) { const b = await new Promise((r) => c.toBlob(r, 'image/png')), x = await call('skin:keep', { data: new Uint8Array(await b.arrayBuffer()), ext: 'png' }); return x && x.file; }

  // ================================================================ Größe in cm ⇄ Werte des Spiels

  const zi = (it) => Math.max(0, K.ZONES.findIndex((z) => z.id === it.zone));
  function spot(it, sex) {
    const s = it[sex]; if (s.raw) return s.raw;
    const [u, v] = S.scale[sex](zi(it), s.x, s.y), a = (s.r * Math.PI) / 180, m = s.cm / 200, w = m / Math.hypot(Math.cos(a) * u, Math.sin(a) * v), q = (m * s.ratio) / Math.hypot(Math.sin(a) * u, Math.cos(a) * v);
    return { x: s.x, y: s.y, w: s.flip ? -w : w, h: q, r: s.r };
  }
  function fromGame(p, sex, zone, on = true) {
    const [u, v] = S.scale[sex](Math.max(0, K.ZONES.findIndex((z) => z.id === zone)), p.x, p.y), a = (p.r * Math.PI) / 180, w = Math.abs(p.w) * 200 * Math.hypot(Math.cos(a) * u, Math.sin(a) * v), q = Math.abs(p.h) * 200 * Math.hypot(Math.sin(a) * u, Math.cos(a) * v);
    return { x: p.x, y: p.y, cm: w, ratio: q / w, r: p.r, flip: p.w < 0, on, raw: p };
  }
  async function ready() { for (const s of ['m', 'f']) if (!S.scale[s]) { const b = await K.body(s); if (!b) return false; S.scale[s] = b.scale; } return true; }

  // ================================================================ Anlegen, öffnen

  async function create({ label, layers, at = null, place = SPOTS[0], extra = {}, table = false }) {
    if (!await ready()) return null; await call('skin:new', null, { quiet: true });
    if (!S.items) { S.items = []; hist.past = []; hist.next = []; } before();
    const names = new Set(S.items.map((x) => x.label)), first = label || 'Tattoo'; label = first; for (let k = 2; names.has(label); k++) label = `${first} ${k}`;
    let n = 1; while (S.items.some((x) => x.id === `t${String(n).padStart(3, '0')}`)) n++;
    const p = at ? { x: at.x, y: at.y, cm: at.zone === 1 ? 7 : at.zone === 0 ? 20 : 11 } : { x: place[2], y: place[3], cm: place[4] }, one = (s) => ({ x: p.x, y: p.y, cm: p.cm, ratio: 1, r: 0, flip: false, on: true, ...(s === 'f' && !at ? place[7] : null) });
    const it = { id: `t${String(n).padStart(3, '0')}`, kind: 'tattoo', label, zone: K.ZONES[at ? at.zone : place[1]].id, layers, look: {}, m: one('m'), f: one('f'), same: true, off: at ? undefined : offset(place), cost: 500, vis: true, ...extra };
    S.items.push(it); S.sel = it.id; S.layer = Math.max(0, layers.length - 1); S.dirty = true; S.tab = table ? 'motiv' : S.tab; S.mode = table ? 'table' : 'body'; save(); await renderAll(); if (!at && !table) K.look(place[6]); return it;
  }

  async function open(paths) {
    if (S.dirty && !await UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true })) return;
    if (!await ready() || !await loadCat()) return; await flush();
    const m = await call('skin:open', { paths }, { busyText: 'Tattoos werden geöffnet …' }); if (!m) return;
    for (const w of m.warnings.slice(0, 5)) toast(w, 'warn', 10000); D.forget();
    const list = (m.notes && m.notes.items) || []; S.items = list.length ? list.map((x) => revive(x)) : null; S.coll = (m.notes && m.notes.coll) || 'meine_tattoos'; S.sel = S.items ? S.items[0].id : null; S.dirty = false; S.mode = 'body'; S.last = null; hist.past = []; hist.next = [];
    toast(S.items ? `${S.items.length} Tattoos geladen.` : 'In dem Paket sind keine Tattoos.', S.items ? 'ok' : 'warn', 7000); renderAll();
  }
  function revive(x) {
    const it = { kind: 'tattoo', look: {}, cost: 500, vis: true, same: false, ...x };
    if (it.replace) { const c = gtaSpots(it.replace); it.zone = c.zone; it.m = c.m; it.f = c.f; }
    else for (const s of ['m', 'f']) { const o = x[s] || x[s === 'm' ? 'f' : 'm']; it[s] = x.ui && x.ui[s] ? x.ui[s] : fromGame(o, s, it.zone, !!x[s]); }
    delete it.ui; return it;
  }
  function gtaSpots(txd) {
    const l = (K_CAT() || []).filter((p) => p.txd.toLowerCase() === txd.toLowerCase()), a = l.find((p) => p.gender !== 'f') || l[0], b = l.find((p) => p.gender !== 'm') || a; if (!a) return { zone: 'ZONE_TORSO', m: { x: 0.737, y: 0.6, cm: 15, ratio: 1, r: 0, on: true }, f: { x: 0.737, y: 0.6, cm: 15, ratio: 1, r: 0, on: true } };
    return { zone: a.zone, m: fromGame(a, 'm', a.zone), f: fromGame(b, 'f', b.zone) };
  }
  let cat = null; const K_CAT = () => cat;
  const loadCat = async () => { const c = await K.catalog(); cat = c && c.presets; return cat; };

  async function closeAll() {
    if (S.dirty && !await UI.confirm('Schließen?', 'Nicht exportierte Änderungen gehen verloren. Wirklich schließen?', 'Schließen', { danger: true })) return;
    clearTimeout(saveTimer); await chain; await call('session:close'); D.forget(); Object.assign(S, { items: null, sel: null, dirty: false, mode: 'body' }); hist.past = []; hist.next = []; renderAll();
  }

  // ================================================================ Rückgängig, speichern

  const snap = () => JSON.stringify({ items: clone(S.items || []), sel: S.sel, layer: S.layer });
  /** Vor einer Änderung aufrufen. key: gleiche Bedienung kurz hintereinander zählt als ein Schritt */
  function before(key) { const now = Date.now(); if (key && hist.key === key && now - hist.at < 1200) { hist.at = now; return; } hist.key = key || null; hist.at = now; hist.past.push(snap()); if (hist.past.length > 80) hist.past.shift(); hist.next = []; }
  function undo(d) {
    const from = d < 0 ? hist.past : hist.next, to = d < 0 ? hist.next : hist.past; if (!from.length) return; to.push(snap()); hist.key = null; const o = JSON.parse(from.pop());
    S.items = o.items; S.sel = o.items.some((x) => x.id === o.sel) ? o.sel : o.items[0]?.id || null; S.layer = o.layer; if (!S.items.length) S.items = null; changed(); renderAll();
  }
  let saveTimer = null, chain = Promise.resolve();
  function changed() { S.dirty = true; updateStatus(); save(); }
  function save() { clearTimeout(saveTimer); saveTimer = setTimeout(flush, 900); }
  function notes() {
    return { version: 1, coll: S.coll, items: (S.items || []).map((x) => { const o = clone(x), ui = { m: o.m, f: o.f }; if (!x.replace) for (const s of ['m', 'f']) o[s] = x[s].on ? spot(x, s) : null; else { delete o.m; delete o.f; } delete o.vis; return { ...o, vis: x.vis, ui }; }) };
  }
  function flush() { clearTimeout(saveTimer); if (S.items && S.scale.m) { const n = notes(); chain = chain.then(() => call('skin:save', { notes: n }, { quiet: true })); } return chain; }

  // ================================================================ Zeichnen auf dem Körper

  const looks = new Map();    // id → { key, c }
  async function image(it, n = 512) {
    const key = JSON.stringify(clone({ l: it.layers, k: it.look })), e = looks.get(it.id); if (e && e.key === key && e.n === n) return e.c;
    const c = await D.compose(it, n); looks.set(it.id, { key, c, n }); return c;
  }
  let painting = false, dirtyZones = new Set();
  /** Bereiche neu malen (nur was sich geändert hat) */
  async function paint(zones = [0, 1, 2, 3, 4, 5]) {
    zones.forEach((z) => dirtyZones.add(z)); if (painting) return; painting = true;
    try {
      while (dirtyZones.size && S.items && App.view === 'tattoo' && K.api) {
        const zs = [...dirtyZones]; dirtyZones.clear(); const list = S.items.filter((x) => x.vis !== false && x[S.sex].on !== false && (S.others || x.id === S.sel) && zs.includes(zi(x))), pics = [];
        for (const x of list) pics.push([x, await image(x, x.id === S.sel ? 768 : 512)]);
        for (const z of zs) K.paintZone(z, (g) => { for (const [x, c] of pics) if (zi(x) === z) { const p = spot(x, S.sex); K.stamp(g, c, p); if (drag && drag.it === x) frame(g, p); } });
      }
    } finally { painting = false; }
  }
  function frame(g, p) { const n = g.canvas.width, x0 = ((p.x % 1) + 1) % 1; for (const o of [-1, 0, 1]) { g.save(); g.translate((x0 + o) * n, (1 - p.y) * n); g.rotate((-p.r * Math.PI) / 180); g.strokeStyle = 'rgba(255,255,255,.9)'; g.lineWidth = 2; g.setLineDash([9, 7]); g.strokeRect(-Math.abs(p.w) * n, -Math.abs(p.h) * n, Math.abs(p.w) * 2 * n, Math.abs(p.h) * 2 * n); g.restore(); } }
  /** „Gleicher Platz bei beiden“: anderen Körper mitziehen. it.off = kleine Abweichung bei Frauen, z. B. auf der Brust */
  function follow(it) { if (!it.same) return; const s = it[S.sex], o = S.sex === 'm' ? 'f' : 'm', d = { x: 0, y: 0, cm: 1, ...it.off }, k = o === 'f' ? 1 : -1; it[o] = { ...clone(s), x: s.x + d.x * k, y: s.y + d.y * k, cm: s.cm * d.cm ** k, on: it[o].on }; }
  const offset = (p) => (p[7] ? { x: (p[7].x ?? p[2]) - p[2], y: (p[7].y ?? p[3]) - p[3], cm: (p[7].cm ?? p[4]) / p[4] } : undefined);
  /** Lage geändert */
  function moved(it, zones) { const s = it[S.sex]; delete s.raw; follow(it); changed(); paint(zones || [zi(it)]); fillPlace(); }
  /** Bild geändert */
  function redrawn(it) { looks.delete(it.id); changed(); if (S.mode === 'table') { if (desk) desk.draw(); } else paint([zi(it)]); thumbLater(it); }

  // ---------------------------------------------------------------- Maus auf dem Körper
  let hooked = false, drag = null;
  function inside(it, p) { const s = spot(it, S.sex), a = (-s.r * Math.PI) / 180; let dx = p.x - (((s.x % 1) + 1) % 1); dx -= Math.round(dx); const dy = p.y - s.y, u = dx * Math.cos(a) - dy * Math.sin(a), v = dx * Math.sin(a) + dy * Math.cos(a); return Math.abs(u) <= Math.abs(s.w) && Math.abs(v) <= Math.abs(s.h); }
  function under(p) { if (!p) return null; const l = S.items.filter((x) => x.vis !== false && x[S.sex].on !== false && zi(x) === p.zone && inside(x, p)); return l.find((x) => x.id === S.sel) || l[l.length - 1] || null; }
  function hook() {
    if (hooked) return; hooked = true; const el = window.Viewer3D.core().renderer.domElement, mine = () => App.view === 'tattoo' && S.mode === 'body' && S.items && K.api && K.api.el && K.api.el.isConnected;
    el.addEventListener('pointerdown', (e) => {
      if (!mine() || e.button !== 0) return; const p = K.pick(e), it = under(p); if (!it) return; e.stopImmediatePropagation();
      if (it.id !== S.sel) { S.sel = it.id; S.layer = Math.max(0, it.layers.length - 1); renderTree(); renderHead(); renderSide(); }
      if (it.replace) { toast('Dieses Tattoo ersetzt ein Original. Sein Platz ist im Spiel fest vorgegeben.', 'warn'); return; }
      el.setPointerCapture(e.pointerId); const s = it[S.sex]; let dx = s.x - p.x; dx -= Math.round(dx); drag = { it, dx, dy: s.y - p.y, zone: p.zone, sx: e.clientX, sy: e.clientY, on: false }; el.style.cursor = 'grabbing';
    }, true);
    el.addEventListener('pointermove', (e) => {
      if (!mine()) return; if (!drag) { if (!e.buttons) el.style.cursor = under(K.pick(e)) ? 'grab' : ''; return; } e.stopImmediatePropagation();
      if (!drag.on) { if (Math.hypot(e.clientX - drag.sx, e.clientY - drag.sy) < 4) return; drag.on = true; before(); }
      const p = K.pick(e); if (!p) return; const it = drag.it, s = it[S.sex], old = zi(it); if (p.zone !== old) { it.zone = K.ZONES[p.zone].id; delete it.off; if (!it.same) { const o = S.sex === 'm' ? 'f' : 'm'; it[o] = { ...clone(s), raw: undefined, on: it[o].on }; it.same = true; } drag.dx = drag.dy = 0; }
      s.x = (((p.x + drag.dx) % 1) + 1) % 1; s.y = p.y + drag.dy; moved(it, [...new Set([old, p.zone])]);
    }, true);
    const end = (e) => { if (!drag) return; e.stopImmediatePropagation(); const it = drag.it, z = drag.on; drag = null; el.style.cursor = ''; if (z) { paint([zi(it)]); renderTree(); } };
    el.addEventListener('pointerup', end, true); el.addEventListener('pointercancel', end, true);
    el.addEventListener('dblclick', (e) => { if (!mine()) return; const p = K.pick(e), it = cur(); if (!p || !it || it.replace || under(p)) return; const old = zi(it); before(); if (p.zone !== old) { it.same = true; delete it.off; } it.zone = K.ZONES[p.zone].id; it[S.sex].x = p.x; it[S.sex].y = p.y; moved(it, [old, p.zone]); renderTree(); });
    el.addEventListener('wheel', (e) => {
      if (!mine() || !(e.shiftKey || e.altKey)) return; const it = cur(); if (!it || it.replace) return; e.preventDefault(); e.stopImmediatePropagation(); const up = (e.deltaY || e.deltaX) < 0, s = it[S.sex]; before('rad');
      if (e.altKey) s.r = turn(s.r + (up ? 3 : -3)); else s.cm = Math.min(90, Math.max(1.5, s.cm * (up ? 1.05 : 0.95))); moved(it);
    }, { capture: true, passive: false });
  }
  const turn = (r) => ((((Math.round(r * 10) / 10 + 180) % 360) + 360) % 360) - 180;

  // ================================================================ Oberfläche

  let desk = null;
  async function renderAll() {
    const has = !!(S.items && S.items.length); $('tt-empty').classList.toggle('hidden', has); $('tt-main').classList.toggle('hidden', !has); updateStatus(); if (!has) return; if (!await ready()) return;
    if (App.view !== 'tattoo') return; if (!cur()) S.sel = S.items[0].id;
    renderTree(); const bar = h('div.wheel-bar', { id: 'tt-tools' }), stage = h('div.tt-stage', { id: 'tt-stage' });
    $('tt-content').replaceChildren(h('div', { id: 'tt-head' }), h('div.wheel-edit', h('div.wheel-left', bar, stage), h('div.wheel-side', { id: 'tt-side' }))); renderHead(); await renderStage(); renderSide();
  }
  function updateStatus() { $('tt-export').disabled = !S.items; $('tt-status-text').textContent = !S.items ? 'Bereit.' : S.dirty ? 'Es gibt Änderungen, die noch nicht exportiert sind.' : 'Alles exportiert.'; App.markDirty && App.markDirty(); const a = $('tt-undo'), b = $('tt-redo'); if (a) a.disabled = !hist.past.length; if (b) b.disabled = !hist.next.length; }
  function renderHead() {
    const it = cur(), el = $('tt-head'); if (!it || !el) return;
    el.replaceChildren(h('div.content-head', h('div.title-block', h('h1', it.label), h('div.subtitle', it.replace ? `Ersetzt das Original ${it.replace}` : `${K.ZONES[zi(it)].name} · neues Tattoo`)), h('div.row.gap-s.isle-actions', h('button.btn.small', { onclick: () => duplicate(it), title: 'Strg+D' }, '⧉ Kopieren'), h('button.btn.small.danger', { onclick: () => remove(it) }, '🗑 Löschen'))));
  }
  const thumbs = new Map(); let thumbTimer = null;
  function thumbLater(it) { clearTimeout(thumbTimer); thumbTimer = setTimeout(() => { const c = thumbs.get(it.id); if (c && c.isConnected) thumb(it, c); }, 300); }
  async function thumb(it, c) { const i = await image(it, 512), g = c.getContext('2d'); g.clearRect(0, 0, c.width, c.height); g.imageSmoothingQuality = 'high'; g.drawImage(i, 0, 0, c.width, c.height); }
  function renderTree() {
    const t = $('tt-tree'); if (!t || !S.items) return; const out = [];
    K.ZONES.forEach((z, i) => {
      const l = S.items.filter((x) => zi(x) === i); if (!l.length) return; out.push(h('div.tree-group', z.name));
      for (const it of l) { const c = h('canvas.tt-thumb', { width: 64, height: 64 }); thumbs.set(it.id, c); thumb(it, c);
        out.push(h(`div.tree-item.tt-item${it.id === S.sel ? '.active' : ''}`, { onclick: () => pickItem(it) }, c, h('span.name', it.label), it.replace ? h('span.muted.small', 'ersetzt') : null, h('button.btn.small.ghost', { title: it.vis === false ? 'Auf dem Körper zeigen' : 'Auf dem Körper ausblenden', onclick: (e) => { e.stopPropagation(); it.vis = it.vis === false; renderTree(); paint([zi(it)]); save(); } }, it.vis === false ? '🙈' : '👁'))); }
    }); t.replaceChildren(...out);
  }
  function pickItem(it) {
    const change = it.id !== S.sel; S.sel = it.id; S.layer = Math.max(0, it.layers.length - 1); renderTree(); renderHead(); renderSide(); if (S.mode === 'table') renderStage(); else if (change) { focus(it); if (!S.others) paint(); }
  }
  /** Kamera auf die Stelle des Tattoos richten */
  function focus(it) {
    const A = K.api; if (!A) return; const s = spot(it, S.sex), z = zi(it), x = ((s.x % 1) + 1) % 1; let best = null, bd = 9; const { THREE: T, camera, controls } = window.Viewer3D.core();
    for (const m of A.skin) { if (m.userData.comp === 'jbib') continue; const u = m.geometry.attributes.uv1, p = m.geometry.attributes.position, n = m.geometry.attributes.normal; for (let i = 0; i < u.count; i++) { if (K.zoneOf(u.getY(i)) !== z) continue; let dx = (((u.getX(i) % 1) + 1) % 1) - x; dx -= Math.round(dx); const d = dx * dx + (-u.getY(i) - 2 * z - s.y) ** 2; if (d < bd) { bd = d; best = [m.localToWorld(new T.Vector3().fromBufferAttribute(p, i)), new T.Vector3().fromBufferAttribute(n, i), m]; } } }
    if (!best) return; { const p = best[2].geometry.attributes.position, n = best[2].geometry.attributes.normal, v = new T.Vector3(), q = new T.Vector3(), first = best[1].clone(); for (let i = 0; i < p.count; i++) if (v.fromBufferAttribute(p, i).distanceTo(best[0]) < 0.06 && q.fromBufferAttribute(n, i).dot(first) > 0) best[1].add(q); best[1].normalize(); }
    const dist = Math.max(0.55, Math.min(2.2, (it[S.sex].cm / 100) * 3.4)), dir = best[1].setY(best[1].y * 0.35).normalize(); controls.target.copy(best[0]); camera.position.copy(best[0]).addScaledVector(dir, dist); controls.minDistance = 0.15; controls.update(); K.refresh();
  }

  async function renderStage() {
    const it = cur(), stage = $('tt-stage'), bar = $('tt-tools'); if (!it || !stage) return; desk = null;
    const sw = h('div.seg', h(`button.btn.small${S.mode === 'body' ? '.primary' : ''}`, { onclick: () => { S.mode = 'body'; renderStage(); renderSide(); } }, '🧍 Körper'), h(`button.btn.small${S.mode === 'table' ? '.primary' : ''}`, { onclick: () => { S.mode = 'table'; S.tab = 'motiv'; renderStage(); renderSide(); } }, '✏ Zeichentisch'));
    const ub = h('button.btn.small', { id: 'tt-undo', title: 'Rückgängig (Strg+Z)', onclick: () => undo(-1) }, '↶'), rb = h('button.btn.small', { id: 'tt-redo', title: 'Wiederholen (Strg+Y)', onclick: () => undo(1) }, '↷');
    if (S.mode === 'table') {
      const T = D.TOOLS, tools = [['move', '✋', 'Verschieben (Mausrad: Größe, Umschalt+Mausrad: drehen)'], ['stift', '✏', 'Stift: frei zeichnen'], ['linie', '➖', 'Linie'], ['kreis', '◯', 'Kreis'], ['rechteck', '▭', 'Rechteck'], ['radierer', '🧽', 'Radierer']];
      bar.replaceChildren(sw, ub, rb, h('span.tt-sep'), ...tools.map(([k, i, t]) => h(`button.btn.small${T.tool === k ? '.primary' : ''}`, { title: t, onclick: () => { T.tool = k; renderStage(); } }, i)),
        h('input', { type: 'color', value: T.color, title: 'Farbe', oninput: (e) => { T.color = e.target.value; } }), h('input.tt-size', { type: 'range', min: 0, max: 1, step: 0.01, value: Math.sqrt((T.size - 0.002) / 0.12), title: 'Strichstärke (oder Mausrad)', oninput: (e) => { T.size = 0.002 + e.target.value ** 2 * 0.12; } }),
        h('select', { title: 'Spiegeln beim Zeichnen', onchange: (e) => { T.sym = e.target.value; } }, [['aus', 'Ohne Spiegeln'], ['spiegel', 'Links/rechts spiegeln'], ['kreis4', 'Im Kreis ×4'], ['kreis6', 'Im Kreis ×6'], ['kreis8', 'Im Kreis ×8'], ['kreis12', 'Im Kreis ×12']].map(([v, t]) => h('option', { value: v, selected: T.sym === v || null }, t))),
        h('label.check.small', { title: 'Striche laufen spitz aus wie bei einem Pinsel' }, h('input', { type: 'checkbox', checked: T.brush || null, onchange: (e) => { T.brush = e.target.checked; } }), ' Spitz auslaufend'));
      const st = { get layer() { return S.layer; }, set layer(v) { S.layer = v; } };
      desk = D.table(it, { before, change: (final) => { looks.delete(it.id); if (final) { changed(); renderSide(); thumbLater(it); } }, select: () => renderSide(), keep: keepCanvas }, st); stage.replaceChildren(desk.el); updateStatus(); return;
    }
    const views = [['ganz', 'Ganz'], ['vorne', 'Vorne'], ['ruecken', 'Rücken'], ['links', 'Linker Arm'], ['rechts', 'Rechter Arm'], ['beine', 'Beine'], ['gesicht', 'Kopf'], ['nacken', 'Nacken']];
    bar.replaceChildren(sw, ub, rb, h('span.tt-sep'), ...['m', 'f'].map((s) => h(`button.btn.small${S.sex === s ? '.primary' : ''}`, { onclick: () => { S.sex = s; renderStage(); renderSide(); } }, s === 'm' ? 'Mann' : 'Frau')), h('select', { title: 'Ansicht', onchange: (e) => { K.look(e.target.value); e.target.value = ''; } }, h('option', { value: '' }, 'Ansicht …'), views.map(([v, t]) => h('option', { value: v }, t))),
      h('button.btn.small', { title: 'Zum ausgewählten Tattoo', onclick: () => focus(cur()) }, '🎯'), h('label.check.small', h('input', { type: 'checkbox', checked: !S.others || null, onchange: (e) => { S.others = !e.target.checked; paint(); } }), ' Nur dieses'));
    const st = h('div.viewer-status', 'Körper wird geladen …'), v = h('div.viewer', st); stage.replaceChildren(v); updateStatus();
    const first = !K.api, ok = await K.show(v, S.sex); if (!ok) { st.textContent = 'Der Körper konnte nicht geladen werden.'; return; } hook(); K.setTone(S.tone); K.clear(); if (first || S.last !== 'tattoo') focus(it); S.last = 'tattoo';
    st.textContent = 'Tattoo ziehen = verschieben · Umschalt+Mausrad = Größe · Alt+Mausrad = drehen · Doppelklick auf die Haut = hierher setzen'; paint();
  }

  // ================================================================ Rechte Seite

  const row = (name, input, val) => h('div.wheel-row', h('span', { title: name }, name), input, val || h('span'));
  function range(name, get, set, min, max, step, fmt, key) { const v = h('span.mono', fmt(get())), i = h('input', { type: 'range', min, max, step, value: get(), oninput: () => { before(key || name); set(Number(i.value)); v.textContent = fmt(Number(i.value)); } }); i._sync = () => { if (document.activeElement !== i) i.value = get(); v.textContent = fmt(get()); }; return row(name, i, v); }
  const check = (text, on, set, title) => h('label.check', { title }, h('input', { type: 'checkbox', checked: on || null, onchange: (e) => set(e.target.checked) }), ` ${text}`);
  const pct = (v) => `${Math.round(v * 100)} %`;

  function renderSide() {
    const it = cur(), el = $('tt-side'); if (!it || !el) return; const top = el.scrollTop, tabs = [['motiv', '🖋 Motiv'], ['platz', '📍 Platz'], ['aussehen', '🎨 Aussehen'], ['spiel', '🎮 Im Spiel']];
    el.replaceChildren(h('div.row.gap-s.wheel-tabs.isle-tabs', tabs.map(([k, t]) => h(`button.btn.small${S.tab === k ? '.primary' : ''}`, { onclick: () => { S.tab = k; renderSide(); } }, t))), ...({ motiv: sideMotif, platz: sidePlace, aussehen: sideLook, spiel: sideGame }[S.tab](it))); el.scrollTop = top;
  }
  function sideMotif(it) {
    const l = it.layers[S.layer], out = [h('h3', 'Hinzufügen'), h('div.wheel-cards',
      h('button.wheel-card', { onclick: async () => { const p = await call('dialog:open', { kind: 'liveimages' }); for (const f of p || []) { const file = await keepPath(f); if (file) addLayer(imageLayer(file, base(f))); } } }, h('span', '🖼'), 'Eigenes Bild'),
      h('button.wheel-card', { onclick: () => motifDialog((id, name) => addLayer({ t: 'motif', id, name, x: 0.5, y: 0.5, s: it.layers.length ? 0.6 : 1, r: 0, op: 1 })) }, h('span', '🌹'), 'Fertiges Motiv'),
      h('button.wheel-card', { onclick: () => addLayer({ t: 'text', name: 'Schrift', text: 'Dein Text', font: D.fontList()[0][0], color: '#141416', x: 0.5, y: it.layers.length ? 0.85 : 0.5, s: 0.8, r: 0, op: 1 }) }, h('span', '🔤'), 'Schriftzug'),
      h('button.wheel-card', { onclick: () => { S.mode = 'table'; D.TOOLS.tool = 'stift'; renderStage(); renderSide(); } }, h('span', '✏'), 'Selbst zeichnen'),
      h('button.wheel-card', { onclick: () => gtaDialog((file, name) => addLayer({ ...imageLayer(file, name), s: it.layers.length ? 0.6 : 1 })) }, h('span', '🎮'), 'Aus GTA'))];
    out.push(h('h3', 'Ebenen'), h('p.muted.small', it.layers.length ? 'Oben in der Liste liegt vorne. Verschieben kannst du die Teile auf dem Zeichentisch.' : 'Noch leer. Füge oben etwas hinzu oder zeichne los.'));
    out.push(h('div.wheel-items', [...it.layers.keys()].reverse().map((i) => { const x = it.layers[i]; return h(`div.tree-item${i === S.layer ? '.active' : ''}`, { onclick: () => { S.layer = i; if (S.mode === 'table') { D.TOOLS.tool = D.TOOLS.tool === 'stift' && x.t === 'draw' ? 'stift' : 'move'; renderStage(); } renderSide(); } }, h('span', { text: 700, motif: 1 }[x.t] ? (x.t === 'text' ? '🔤' : '🌹') : x.t === 'draw' ? '✏' : '🖼'), h('span.name', x.t === 'text' ? (x.text || '').split('\n')[0] || 'Schrift' : x.name || 'Bild'),
      h('button.btn.small.ghost', { title: 'Nach vorne', disabled: i === it.layers.length - 1 || null, onclick: (e) => { e.stopPropagation(); swap(it, i, i + 1); } }, '↑'), h('button.btn.small.ghost', { title: x.off ? 'Zeigen' : 'Ausblenden', onclick: (e) => { e.stopPropagation(); before(); x.off = !x.off; redrawn(it); renderSide(); } }, x.off ? '🙈' : '👁'), h('button.btn.small.ghost', { title: 'Ebene löschen', onclick: (e) => { e.stopPropagation(); S.layer = i; dropLayer(); } }, '✕')); })));
    if (!l) return out; const upd = () => redrawn(it);
    if (l.t === 'text') {
      const area = h('textarea.tt-text', { rows: 2, oninput: () => { before('text'); l.text = area.value; upd(); } }, l.text);
      out.push(h('h3', 'Schrift'), area, row('Schriftart', h('select', { onchange: (e) => { before(); l.font = e.target.value; upd(); } }, D.fontList().map(([f, n]) => h('option', { value: f, selected: l.font === f || null, style: { fontFamily: f } }, n)))),
        row('Farbe', h('input', { type: 'color', value: l.color, oninput: (e) => { before('farbe'); l.color = e.target.value; upd(); } })), range('Bogen', () => l.curve || 0, (v) => { l.curve = v; upd(); }, -1, 1, 0.02, pct), range('Kontur', () => l.line || 0, (v) => { l.line = v; upd(); }, 0, 8, 0.25, (v) => num(v, 1)),
        row('Konturfarbe', h('input', { type: 'color', value: l.edge || '#141416', oninput: (e) => { before('kontur'); l.edge = e.target.value; upd(); } })), h('div.wheel-chips', check('Fett', l.bold, (v) => { before(); l.bold = v; upd(); }), check('Kursiv', l.italic, (v) => { before(); l.italic = v; upd(); }), check('Nur Kontur', l.hollow, (v) => { before(); l.hollow = v; if (v && !l.line) l.line = 1.5; upd(); renderSide(); })));
    } else out.push(h('h3', 'Hintergrund entfernen'), h('div.wheel-chips', [['', 'Nein'], ['rand', 'Nur außen herum'], ['ink', 'Alles Weiße']].map(([v, t]) => h(`button.btn.small${(l.bg || '') === v ? '.primary' : ''}`, { onclick: () => { before(); l.bg = v; upd(); renderSide(); } }, t))), l.bg ? range('Stärke', () => l.bgs ?? 0.3, (v) => { l.bgs = v; upd(); }, 0, 1, 0.02, pct) : h('p.muted.small', '„Alles Weiße“ passt für Zeichnungen auf Papier: Übrig bleibt nur die Tinte.'));
    out.push(h('h3', 'Diese Ebene'), range('Größe', () => l.s, (v) => { l.s = v; upd(); }, 0.05, 2, 0.01, pct), range('Drehung', () => l.r || 0, (v) => { l.r = v; upd(); }, -180, 180, 1, (v) => `${v}°`), range('Deckkraft', () => l.op ?? 1, (v) => { l.op = v; upd(); }, 0.05, 1, 0.01, pct),
      h('div.wheel-chips', h('button.btn.small', { onclick: () => { before(); l.flip = !l.flip; upd(); } }, '⇋ Spiegeln'), h('button.btn.small', { onclick: () => { before(); l.x = l.y = 0.5; upd(); } }, 'Mittig'), h('button.btn.small', { onclick: () => { before(); it.layers.splice(S.layer + 1, 0, { ...clone(l), x: l.x + 0.05, y: l.y + 0.05 }); S.layer++; upd(); renderSide(); } }, '⧉ Doppelt')));
    return out;
  }
  async function keepPath(f) { const r = await call('live:image', { path: f, name: base(f) }); if (!r) return null; try { return await keepImage(r.type === 'image/svg+xml' ? await svg(r.data) : await createImageBitmap(new Blob([r.data], { type: r.type }))); } catch { toast(`${base(f)} konnte nicht gelesen werden.`, 'error'); return null; } }
  function addLayer(l) { const it = cur(); if (!it) return; before(); it.layers.push(l); S.layer = it.layers.length - 1; if (D.TOOLS.tool !== 'move') { D.TOOLS.tool = 'move'; if (S.mode === 'table') renderStage(); } redrawn(it); renderSide(); }
  function dropLayer() { const it = cur(); if (!it || !it.layers[S.layer]) return; before(); it.layers.splice(S.layer, 1); S.layer = Math.max(0, Math.min(S.layer, it.layers.length - 1)); redrawn(it); renderSide(); }
  function swap(it, a, b) { before(); [it.layers[a], it.layers[b]] = [it.layers[b], it.layers[a]]; if (S.layer === a) S.layer = b; else if (S.layer === b) S.layer = a; redrawn(it); renderSide(); }

  /** Schnellplatz für Mann und Frau setzen (bei Frauen liegt manches etwas anders) */
  function setSpot(it, p) { it.zone = K.ZONES[p[1]].id; const at = (s) => ({ x: p[2], y: p[3], cm: p[4], r: p[5], ...(s === 'f' ? p[7] : null) }); for (const s of ['m', 'f']) { delete it[s].raw; Object.assign(it[s], at(s)); } it.off = offset(p); }

  let placeRows = [];
  const fillPlace = () => { if (S.tab === 'platz') placeRows.forEach((r) => r.querySelector('input[type=range]')._sync()); };
  function sidePlace(it) {
    if (it.replace) return [h('div.notice.info', { style: { marginTop: '12px' } }, 'Dieses Tattoo ersetzt ein Original. Platz und Größe gibt GTA vor. Für einen freien Platz stellst du es unter „Im Spiel“ auf „Neues Tattoo“ um.')];
    const s = it[S.sex], set = (k) => (v) => { it[S.sex][k] = v; moved(it); };
    placeRows = [range('Größe', () => it[S.sex].cm, set('cm'), 2, 70, 0.5, (v) => `${num(v, 1)} cm`), range('Höher/flacher', () => it[S.sex].ratio, set('ratio'), 0.4, 2.5, 0.01, pct), range('Drehung', () => it[S.sex].r, set('r'), -180, 180, 1, (v) => `${num(v)}°`), range('Links/rechts', () => ((it[S.sex].x % 1) + 1) % 1, set('x'), 0, 1, 0.002, (v) => num(v, 3)), range('Hoch/runter', () => it[S.sex].y, set('y'), 0, 1, 0.002, (v) => num(v, 3))];
    return [h('h3', 'Schnell hinsetzen'), h('div.wheel-chips', SPOTS.map((p) => h('button.btn.small', { onclick: () => { const old = zi(it); before(); setSpot(it, p); moved(it, [old, p[1]]); renderTree(); renderHead(); if (S.mode === 'body') focus(it); } }, p[0]))),
      h('h3', `Genau einstellen (${S.sex === 'm' ? 'Mann' : 'Frau'})`), ...placeRows, h('div.wheel-chips', h('button.btn.small', { onclick: () => { before(); s.flip = !s.flip; moved(it); } }, '⇋ Spiegeln'), h('button.btn.small', { onclick: () => { before(); s.r = 0; moved(it); } }, 'Gerade'), h('button.btn.small', { onclick: () => mirrorCopy(it), title: 'Kopie auf der anderen Körperseite anlegen' }, '⧉ Andere Seite')),
      h('h3', 'Mann und Frau'), check('Bei Männern', it.m.on, (v) => { before(); it.m.on = v; changed(); paint([zi(it)]); }), check('Bei Frauen', it.f.on, (v) => { before(); it.f.on = v; changed(); paint([zi(it)]); }), check('Gleicher Platz bei beiden', it.same, (v) => { before(); it.same = v; delete it.off; if (v) moved(it); else changed(); }, 'Ausschalten, wenn das Tattoo bei Mann und Frau an verschiedenen Stellen sitzen soll'),
      it.same ? null : h('p.muted.small', `Du stellst gerade den Platz für ${S.sex === 'm' ? 'Männer' : 'Frauen'} ein. Oben über dem Körper wechselst du.`), h('h3', 'Hautton der Vorschau'), row('Hautton', h('input', { type: 'range', min: 0, max: 1, step: 0.02, value: S.tone, oninput: (e) => { S.tone = Number(e.target.value); K.setTone(S.tone); } }))].filter(Boolean);
  }
  async function mirrorCopy(it) {
    const z = zi(it), to = [0, 1, 3, 2, 5, 4][z], o = clone(it), f = (s) => { const x = ((s.x % 1) + 1) % 1; return { ...s, x: z === 0 ? (((0.737 * 2 - x) % 1) + 1) % 1 : z === 1 ? 1 - x : (1.0 - x + 1) % 1, r: -s.r, flip: !s.flip, raw: undefined }; };
    await create({ label: `${it.label} (andere Seite)`, layers: o.layers, extra: { zone: K.ZONES[to].id, m: f(o.m), f: f(o.f), look: o.look, same: o.same, cost: o.cost, type: o.type } }); focus(cur());
  }
  function sideLook(it) {
    const k = it.look, get = (n, d) => () => k[n] ?? d, set = (n) => (v) => { k[n] = v; redrawn(it); };
    return [h('h3', 'Tinte'), h('div.wheel-chips', [['farbe', 'Bunt'], ['schwarz', 'Schwarz-Grau'], ['eine', 'Eine Farbe']].map(([v, t]) => h(`button.btn.small${(k.mode || 'farbe') === v ? '.primary' : ''}`, { onclick: () => { before(); k.mode = v; redrawn(it); renderSide(); } }, t))),
      k.mode === 'eine' ? row('Tintenfarbe', h('input', { type: 'color', value: k.color || '#1c2b4a', oninput: (e) => { before('tinte'); k.color = e.target.value; redrawn(it); } })) : null,
      range('Deckkraft', get('op', 1), set('op'), 0.1, 1, 0.01, pct), range('Kontrast', get('con', 0), set('con'), -0.5, 1, 0.02, pct), range('Helligkeit', get('light', 0), set('light'), -1, 1, 0.02, pct), (k.mode || 'farbe') === 'farbe' ? range('Farbkraft', get('sat', 1), set('sat'), 0, 2, 0.02, pct) : null,
      h('h3', 'Alter'), h('div.wheel-chips', [['Frisch', 0], ['Verheilt', 0.18], ['10 Jahre alt', 0.5], ['Sehr alt', 0.9]].map(([t, v]) => h('button.btn.small', { onclick: () => { before(); k.age = v; redrawn(it); renderSide(); } }, t))), range('Verblasst', get('age', 0), set('age'), 0, 1, 0.01, pct),
      h('h3', 'Umrandung'), range('Breite', get('edge', 0), set('edge'), 0, 1, 0.02, pct), row('Farbe', h('input', { type: 'color', value: k.edgeColor || '#141416', oninput: (e) => { before('rand'); k.edgeColor = e.target.value; redrawn(it); } })),
      h('p.muted.small', 'Tipp: Mit „Verheilt“ sehen Tattoos im Spiel am natürlichsten aus, weil reines Schwarz auf der Haut sonst wie aufgeklebt wirkt.')].filter(Boolean);
  }
  function sideGame(it) {
    const name = h('input', { type: 'text', value: it.label, maxlength: 40, oninput: () => { before('name'); it.label = name.value.trim() || 'Tattoo'; changed(); renderTree(); renderHead(); } }), cost = h('input', { type: 'number', min: 0, max: 1000000, step: 50, value: it.cost, onchange: () => { before(); it.cost = Math.max(0, Math.round(Number(cost.value) || 0)); changed(); } });
    return [h('h3', 'Name und Preis'), h('div.field', h('label', 'Name'), name), h('div.field', h('label', 'Preis im Tattoo-Laden'), cost), h('h3', 'Art'),
      h('label.check', h('input', { type: 'radio', name: 'ttart', checked: !it.replace || null, onchange: () => { before(); delete it.replace; for (const s of ['m', 'f']) delete it[s].raw; changed(); renderAll(); } }), h('span', 'Neues Tattoo ', h('span.muted.small', '– kommt zu den vorhandenen dazu'))),
      h('label.check', h('input', { type: 'radio', name: 'ttart', checked: !!it.replace || null, onchange: () => gtaDialog(null, async (p) => { before(); it.replace = p.txd.toLowerCase(); delete it.orig; Object.assign(it, gtaSpots(p.txd)); it.same = false; changed(); await renderAll(); focus(it); }, () => renderSide()) }), h('span', 'Original ersetzen ', h('span.muted.small', it.replace ? `– ${it.replace}` : '– ein GTA-Tattoo sieht dann so aus'))),
      h('div.notice.info', { style: { marginTop: '10px' } }, it.replace ? 'Ersetzte Originale erscheinen ohne weitere Einstellungen überall, wo es das GTA-Tattoo schon gibt.' : 'Neue Tattoos muss dein Tattoo-Script kennen. Beim Export bekommst du fertige Listen zum Einfügen und einen Test-Befehl.')];
  }

  // ================================================================ Dialoge

  function motifDialog(done) {
    const grid = h('div.tt-grid'); MOTIFS.forEach(([id, name]) => { const c = h('canvas', { width: 160, height: 160 }); D.motif(id).then((i) => { if (i) { const g = c.getContext('2d'); g.imageSmoothingQuality = 'high'; g.drawImage(i, 6, 6, 148, 148); } }); grid.append(h('button.tt-card', { onclick: () => { m.close(); done(id, name); } }, c, h('span', name))); });
    const m = modal({ title: 'Motiv auswählen', wide: true, body: h('div', h('p.muted', 'Diese Motive gehören zum GTA Tool. Du kannst sie frei verändern, kombinieren und auf deinem Server verwenden.'), grid), buttons: [{ label: 'Abbrechen' }] });
  }
  function newDialog() {
    const card = (i, t, x, f) => h('button.isle-preset.tt-start', { onclick: () => { m.close(); f(); } }, h('span.tt-ico', i), h('b', t), h('span', x));
    const m = modal({ title: 'Neues Tattoo', wide: true, body: h('div', h('p.muted', 'Womit möchtest du anfangen? Du kannst später alles miteinander kombinieren.'), h('div.isle-presets',
      card('✏', 'Selbst zeichnen', 'Leerer Zeichentisch mit Stift, Linien und Spiegeln', async () => { D.TOOLS.tool = 'stift'; await create({ label: 'Meine Zeichnung', layers: [], table: true }); }),
      card('🖼', 'Eigenes Bild', 'PNG, JPG oder Foto einer Zeichnung', async () => { const p = await call('dialog:open', { kind: 'liveimages' }); for (const f of p || []) { const file = await keepPath(f); if (file) { await create({ label: nameOf(base(f)), layers: [imageLayer(file, base(f))] }); S.tab = 'motiv'; renderSide(); } } }),
      card('🔤', 'Schriftzug', 'Name, Spruch oder Datum', async () => { D.TOOLS.tool = 'move'; await create({ label: 'Schriftzug', layers: [{ t: 'text', name: 'Schrift', text: 'Dein Text', font: D.fontList()[0][0], color: '#141416', x: 0.5, y: 0.5, s: 0.95, r: 0, op: 1 }], table: true }); }),
      card('🌹', 'Fertiges Motiv', `${MOTIFS.length} Motive zum Anpassen`, () => motifDialog((id, name) => create({ label: name, layers: [{ t: 'motif', id, name, x: 0.5, y: 0.5, s: 1, r: 0, op: 1 }], extra: { look: { age: 0.12 } } }))),
      card('🎮', 'Aus GTA', 'Original übernehmen, ändern oder ersetzen', () => gtaDialog()))), buttons: [{ label: 'Abbrechen' }] });
  }

  const DLC = { multiplayer: 'GTA Online', mpbeach: 'Strand', mpbusiness: 'Business', mphipster: 'Hipster', mpindependence: 'Unabhängigkeitstag', mpairraces: 'Smuggler: Luftrennen', mpbiker: 'Biker', mpchristmas2: 'Weihnachten 2', mpchristmas2017: 'Weihnachten 2017', mpchristmas2018: 'Arena War', mpchristmas3: 'Drug Wars', mpgunrunning: 'Gunrunning', mpheist3: 'Casino Heist', mpheist4: 'Cayo Perico', mpimportexport: 'Import/Export', mplowrider: 'Lowrider', mplowrider2: 'Lowrider 2', mpluxe: 'Luxe', mpluxe2: 'Luxe 2', mpsmuggler: 'Smuggler’s Run', mpstunt: 'Stunt', mpsum2: 'Criminal Enterprises', mpvinewood: 'Casino', mpsecurity: 'The Contract' };
  const pack = (d) => DLC[d.toLowerCase()] || d.replace(/^mp/i, '').replace(/_/g, ' ');
  /** Original-Tattoos durchsehen. forLayer(file, name): nur das Bild übernehmen, pickReplace(p): eines zum Ersetzen wählen */
  async function gtaDialog(forLayer, pickReplace, cancelled) {
    if (!await ready() || !await loadCat()) return; let used = false;
    const seen = new Set(), list = cat.filter((p) => p.type === 'TYPE_TATTOO' && !(p.zone === 'ZONE_HEAD' && Math.abs(p.w) >= 0.55 && Math.abs(p.h) >= 0.45) && !seen.has(p.txd.toLowerCase()) && seen.add(p.txd.toLowerCase()));
    const st = { zone: '', dlc: '', page: 0 }, PER = 40, zs = h('select', { onchange: (e) => { st.zone = e.target.value; st.page = 0; draw(); } }, h('option', { value: '' }, 'Alle Körperstellen'), K.ZONES.map((z) => h('option', { value: z.id }, z.name))), ds = h('select', { onchange: (e) => { st.dlc = e.target.value; st.page = 0; draw(); } }, h('option', { value: '' }, 'Alle Updates'), [...new Set(list.map((p) => p.dlc))].map((d) => [d, pack(d)]).sort((a, b) => a[1].localeCompare(b[1], 'de')).map(([d, n]) => h('option', { value: d }, n)));
    const grid = h('div.tt-grid'), info = h('span.muted'), prev = h('button.btn.small', { onclick: () => { st.page--; draw(); } }, '←'), next = h('button.btn.small', { onclick: () => { st.page++; draw(); } }, '→');
    const m = modal({ title: pickReplace ? 'Welches Original ersetzen?' : 'Original-Tattoos aus GTA', wide: true, onClose: () => { if (!used && cancelled) cancelled(); }, body: h('div', h('div.row.gap.wrap', zs, ds, h('div.spacer'), prev, info, next), grid), buttons: [{ label: 'Schließen' }] });
    let seq = 0;
    async function draw() {
      const l = list.filter((p) => (!st.zone || p.zone === st.zone) && (!st.dlc || p.dlc === st.dlc)), pages = Math.max(1, Math.ceil(l.length / PER)); st.page = Math.min(pages - 1, Math.max(0, st.page)); prev.disabled = !st.page; next.disabled = st.page >= pages - 1; info.textContent = `${l.length} Tattoos · Seite ${st.page + 1} von ${pages}`;
      const now = l.slice(st.page * PER, (st.page + 1) * PER), my = ++seq, cs = now.map((p) => { const c = h('canvas', { width: 160, height: 160 }), b = h('button.tt-card', { title: `${p.txd}`, onclick: () => choose(p) }, c, h('span', `${pack(p.dlc)} · ${K.ZONES.find((z) => z.id === p.zone)?.name || ''}`)); return [p, c, b]; }); grid.replaceChildren(...cs.map((x) => x[2])); grid.scrollTop = 0;
      const im = await K.gtaImages(now.map((p) => p.txd)); if (my !== seq) return; for (const [p, c] of cs) { const i = im.get(p.txd.toLowerCase()); if (i) { const g = c.getContext('2d'); g.imageSmoothingQuality = 'high'; g.drawImage(i, 4, 4, 152, 152); } }
    }
    async function choose(p) {
      if (pickReplace) { if (S.items.some((x) => x !== cur() && x.replace === p.txd.toLowerCase())) { toast('Dieses Original ersetzt schon ein anderes deiner Tattoos.', 'warn'); return; } used = true; m.close(); pickReplace(p); return; }
      const im = (await K.gtaImages([p.txd])).get(p.txd.toLowerCase()); if (!im) { toast('Das Bild konnte nicht aus GTA gelesen werden.', 'error'); return; } const name = `${pack(p.dlc)} ${(/(\d+)\D*$/.exec(p.txd) || [])[1] || ''}`.trim();
      await call('skin:new', null, { quiet: true }); const c = D.canvas(512); c.width = im.width; c.height = im.height; c.getContext('2d').drawImage(im, 0, 0); const file = await keepCanvas(c); if (!file) return;
      if (forLayer) { used = true; m.close(); forLayer(file, name); return; }
      const g = gtaSpots(p.txd), go = async (replace) => { used = true; ask.close(); m.close(); if (replace && (S.items || []).some((x) => x.replace === p.txd.toLowerCase())) { toast('Dieses Original ist schon in deiner Liste.', 'warn'); return; } await create({ label: name, layers: [imageLayer(file, name)], extra: { ...g, same: false, ...(replace ? { replace: p.txd.toLowerCase() } : {}) } }); focus(cur()); };
      const ask = modal({ title: name, body: h('p', 'Möchtest du daraus ein neues Tattoo machen oder das Original im Spiel verändern?'), buttons: [{ label: 'Abbrechen' }, { label: 'Original ersetzen', onClick: async () => { await go(true); } }, { label: 'Neues Tattoo daraus machen', primary: true, onClick: async () => { await go(false); } }] });
    }
    draw();
  }

  async function duplicate(it) { const o = clone(it); delete o.replace; delete o.orig; for (const s of ['m', 'f']) delete o[s].raw; const { id, label, layers, ...extra } = o; void id; extra.m.y -= 0.03; extra.f.y -= 0.03; await create({ label: label.replace(/ \d+$/, ''), layers, extra }); }
  async function remove(it) { before(); const z = zi(it); S.items = S.items.filter((x) => x !== it); S.sel = S.items[0]?.id || null; looks.delete(it.id); if (!S.items.length) S.items = null; changed(); toast(`„${it.label}“ gelöscht. Mit Strg+Z holst du es zurück.`); if (S.items) { await renderAll(); paint([z]); } else renderAll(); }

  // ================================================================ Export

  async function bakeAll() {
    for (const it of S.items) { const big = Math.max(it.m.cm * Math.max(1, it.m.ratio), it.f.cm) > 17, c = await D.compose(it, big ? 1024 : 512), b = await new Promise((r) => c.toBlob(r, 'image/png')); if (!await call('skin:bake', { id: it.id, data: new Uint8Array(await b.arrayBuffer()) })) return false; }
    return true;
  }
  async function exportDialog() {
    if (!S.items) return; const empty = S.items.filter((x) => !x.layers.some((l) => !l.off)); if (empty.length) { toast(`„${empty[0].label}“ ist noch leer. Zeichne etwas oder lösche den Eintrag.`, 'warn', 7000); pickItem(empty[0]); return; }
    const settings = await call('settings:get'), orig = await Sftp.originalName(), adds = S.items.some((x) => !x.replace);
    const nameIn = h('input', { type: 'text', value: orig || S.coll.replace(/_overlays$/, '') }), collIn = h('input', { type: 'text', value: S.coll.replace(/_overlays$/, '') }), dirIn = h('input', { type: 'text', value: (settings && (settings.lastResourceDir || settings.lastExportDir)) || '', placeholder: 'Bitte Ordner wählen …' }), testCmd = h('input', { type: 'checkbox', checked: true });
    const localField = h('div.field', h('label', 'Zielordner'), h('div.input-row', dirIn, h('button.btn', { onclick: async () => { const r = await call('dialog:open', { kind: 'outdir' }); if (r && r[0]) dirIn.value = r[0]; } }, 'Durchsuchen'))), target = Sftp.targetField(localField, dirIn);
    modal({ title: 'Tattoos als FiveM-Resource exportieren', body: h('div', h('p.muted', 'Erstellt eine fertige Resource mit allen Tattoos und Listen für die gängigen Tattoo-Scripte.'), Sftp.keepNotice(orig), h('div.field', h('label', 'Name der Resource'), nameIn), adds ? h('div.field', h('label', 'Name der Sammlung'), collIn, h('div.hint', 'Unter diesem Namen findet dein Tattoo-Script die neuen Tattoos. Später nicht mehr ändern, sonst verlieren Spieler ihre Tattoos.')) : null, target.el, localField, h('label.check', testCmd, ' Test-Befehl einbauen (', h('code', '/tattoo'), ' zeigt die Tattoos an deinem Charakter)')),
      buttons: [{ label: 'Abbrechen' }, { label: '📦 Exportieren', primary: true, onClick: async () => {
        const resourceName = nameIn.value.trim(); S.coll = collIn.value.trim() || 'meine_tattoos';
        const r = await Sftp.runExport(target.get(), resourceName, async (outDir) => { UI.busy('Tattoos werden gezeichnet …'); try { if (!await bakeAll()) return null; await flush(); } finally { UI.done(); } return call('skin:export', { outDir, resourceName, testCommand: testCmd.checked }, { busyText: 'Resource wird erstellt …' }); }); if (!r) return true;
        S.dirty = false; updateStatus();
        modal({ title: '✓ Export fertig', body: h('div', Sftp.resultPath(r), h('p', [r.addons ? `${r.addons} neue Tattoos` : '', r.replaced ? `${r.replaced} ersetzte Originale` : ''].filter(Boolean).join(' · ')), r.warnings.length ? h('div.notice.warn', h('ul', r.warnings.map((w) => h('li', w)))) : null, h('div.notice.info', r.remote ? 'server.cfg: ' : 'Ordner nach „resources“ kopieren → server.cfg: ', h('code', `ensure ${base(r.folder)}`), testCmd.checked && r.addons ? h('span', ' · Im Spiel ', h('code', '/tattoo'), ' eingeben.') : null), r.addons ? h('p.muted.small', 'Für den Tattoo-Laden: Im Ordner „anbindung“ liegen fertige Listen. In der LIESMICH.txt steht, wohin sie gehören.') : null), buttons: Sftp.resultButtons(r) }); return false;
      } }] });
  }

  return { init, show, open, get dirty() { return S.dirty; }, _state: S, _create: create, _cur: cur, _tab: (t) => { S.tab = t; renderSide(); }, _mode: async (m) => { S.mode = m; await renderStage(); renderSide(); }, _spot: spot, _bake: bakeAll, _flush: flush, _focus: focus, _gta: gtaDialog, _paint: paint, _side: renderSide, _SPOTS: SPOTS, _setSpot: setSpot, _open: open };
})();
