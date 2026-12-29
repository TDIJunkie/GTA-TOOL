'use strict';
// Felgen Studio: Felgen bauen (Regler), GTA- und heruntergeladene Felgen umbauen, eigene 3D-Modelle, Reifen mit Profil und Aufschrift, Export

const WheelStudio = (() => {
  const { h, call, toast, modal, base, kb } = UI;
  const G = () => window.WheelGen, F = 18;

  const S = { model: null, sel: null, dirty: false, tab: 'felge', paint: '#aeb4bc', spin: false, blender: {}, catalog: null, shown: null, item: 0, car: null, carPaint: '#2b3442' };
  const eds = new Map();        // Name → { r: Regler, src, parts3d, images, past, next, built }
  const $ = (id) => document.getElementById(id);
  const clone = (o) => JSON.parse(JSON.stringify(o));
  const find = (n) => S.model && S.model.wheels.find((w) => w.name === n);
  const SLUG = (s) => s.toLowerCase().replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss').replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '').slice(0, 32);
  const pct = (v) => `${Math.round(v * 100)} %`;
  const num = (v, n = 1) => Number(v).toFixed(n).replace('.', ',');

  const TIRE_NEW = () => ({ ...clone(WheelGen.TIRE), an: true, side: [
    { type: 'text', text: 'STREET LINE', at: 0.25, y: 0.55, size: 0.36, color: '#e9e9e6', look: 'farbig', font: 'Breit', gap: 0.05 },
  ] });
  const NEW = () => ({ art: 'neu', rim: clone(WheelGen.RIM), reifen: TIRE_NEW() });

  // ================================================================ Start

  function init() {
    document.querySelectorAll('[data-ropen]').forEach((b) => b.addEventListener('click', () => pickAndOpen(b.dataset.ropen, false)));
    $('rs-new').addEventListener('click', () => newWheel());
    $('rs-gta').addEventListener('click', () => gtaDialog());
    $('rs-own').addEventListener('click', () => ownModel());
    $('rs-add').addEventListener('click', addDialog);
    $('rs-close').addEventListener('click', closeAll);
    $('rs-export').addEventListener('click', exportDialog);
    const view = $('view-wheel'), dz = $('rdropzone');
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); });
    view.addEventListener('dragleave', (e) => { if (!view.contains(e.relatedTarget)) dz.classList.remove('over'); });
    view.addEventListener('drop', (e) => {
      e.preventDefault(); dz.classList.remove('over');
      const paths = [...e.dataTransfer.files].map((f) => window.api.pathForFile(f)).filter(Boolean);
      if (!paths.length) return;
      if (paths.length === 1 && /\.(glb|fbx|obj|stl)$/i.test(paths[0])) ownModel(paths[0]);
      else if (S.sel && paths.every((p) => /\.(png|jpe?g|webp)$/i.test(p))) addImage(paths[0]);
      else open(paths, !!(S.model && S.model.wheels.length));
    });
    document.addEventListener('keydown', (e) => {
      if (App.view !== 'wheel' || !S.sel || !(e.ctrlKey || e.metaKey) || document.querySelector('.modal-back')) return;
      if (e.target.closest && e.target.closest('input[type=text], textarea')) return;
      const k = e.key.toLowerCase();
      if (k === 'z' && !e.shiftKey) { e.preventDefault(); undo(-1); } else if (k === 'y' || (k === 'z' && e.shiftKey)) { e.preventDefault(); undo(1); }
    });
    window.api.on('blender', async ({ model, state, error, studio, textures, warnings }) => {
      if (studio !== 'wheel') return;
      const name = base(model).replace(/\.ydr$/i, '');
      if (state === 'applied') {
        // Was aus Blender kommt, ist die neue Vorlage; die Regler fangen darauf neu an
        S.blender[name] = 'open'; S.dirty = true;
        const k = await call('wheel:keep', { name, file: model, asName: 'quelle.felge' }, { quiet: true });
        if (!k) return;
        const w = find(name), r = { art: 'vorlage', quelle: k.file, farben: {}, reifen: { ...TIRE_NEW(), an: false }, radius: w && w.radius };
        eds.set(name, fresh(r));
        await call('wheel:save', { name, label: w.label, cat: w.cat, radius: w.radius, replace: !!w.replaces, recipe: r }, { quiet: true });
        UI.blenderDone({ textures, warnings }, `„${w.label}“ aus Blender übernommen`);
        await reanalyze();
        if (App.view === 'wheel') renderAll();
      } else if (state === 'error') toast(`Blender: ${error}`, 'error', 12000);
      else if (state === 'closed') { delete S.blender[name]; if (App.view === 'wheel' && S.sel === name) renderAll(); }
    });
  }

  const fresh = (r) => ({ r, src: null, parts3d: null, images: {}, past: [], next: [], tex: {}, built: true });

  async function show() {
    await call('studio:set', { studio: 'wheel' }, { quiet: true });
    S.shown = null;
    renderAll();
  }
  async function pickAndOpen(kind, add) { const p = await call('dialog:open', { kind }); if (p && p.length) await open(p, add); }

  async function open(paths, add) {
    if (!add && S.dirty && !await UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true })) return;
    await flush();
    const m = await call('wheel:open', { paths, add }, { busyText: 'Felgen werden gelesen …' });
    if (!m) return;
    if (!add) { eds.clear(); S.dirty = false; S.sel = null; }
    S.model = m; S.shown = null;
    if (!m.wheels.length) toast('In den Dateien wurde keine Felge gefunden. Gebraucht wird mindestens eine .ydr.', 'warn', 9000);
    else { toast(m.wheels.length === 1 ? 'Felge geladen.' : `${m.wheels.length} Felgen geladen.`); if (!find(S.sel)) S.sel = m.wheels[0].name; }
    for (const w of m.warnings.slice(0, 4)) toast(w, 'warn', 9000);
    await register();
    renderAll();
  }
  /** Felgen, die weder in einer carcols.meta stehen noch eine GTA-Felge ersetzen, als zusätzliche Felge eintragen */
  async function register() {
    const l = S.model.wheels.filter((w) => !w.addon && !w.replaces && !w.encrypted);
    if (!l.length) return;
    for (const w of l) {
      try { await viewer3d(); const ed = await ready(w.name), radius = compose(ed, w.name, 0).radius; ed.r.radius = radius; await call('wheel:save', { name: w.name, label: w.label, cat: w.cat, radius, replace: false, recipe: ed.r }, { quiet: true }); } catch (e) { toast(`${w.label}: ${e.message}`, 'warn', 9000); }
    }
    S.dirty = true;
    await reanalyze();
    toast(l.length === 1 ? 'Diese Felge war noch nicht im Tuning-Menü eingetragen. Ich habe sie unter „Sport“ eingetragen – ändern kannst du das bei „Name & Kategorie“.' : `${l.length} Felgen waren noch nicht im Tuning-Menü eingetragen und stehen jetzt unter „Sport“.`, 'ok', 10000);
  }
  async function reanalyze() { const m = await call('wheel:analyze', {}, { quiet: true }); if (m) S.model = m; }
  async function closeAll() {
    if (S.dirty && !await UI.confirm('Schließen?', 'Nicht exportierte Änderungen gehen verloren. Wirklich schließen?', 'Schließen', { danger: true })) return;
    clearTimeout(timer); await chain;
    await call('session:close');
    eds.clear(); Object.assign(S, { model: null, sel: null, dirty: false, shown: null });
    renderAll();
  }
  function addDialog() {
    modal({
      title: 'Weitere Felge hinzufügen',
      body: h('p.muted', 'Die Felge kommt zu den geöffneten dazu und wird zusammen exportiert.'),
      buttons: [
        { label: '🌐 Vom Server (SFTP/FTP)', onClick: () => Sftp.importTo(WheelStudio, true) },
        { label: '📁 Ordner', onClick: () => pickAndOpen('folder', true) },
        { label: '📄 Dateien', onClick: () => pickAndOpen('wheelfiles', true) },
        { label: '🧊 3D-Modell', onClick: () => { ownModel(); } },
        { label: '🏁 GTA-Felge', onClick: () => { gtaDialog(); } },
        { label: '✨ Neue Felge', primary: true, onClick: () => { newWheel(); } },
      ],
    });
  }

  // ================================================================ Anlegen

  /** Neue Felge anlegen und sofort bauen. r = Regler, opt = { label, cat, name, replace } */
  async function create(r, { label, cat = 0, name, replace = false }) {
    await flush();
    // gleiche Namen durchzählen, damit man sie im Tuning-Menü auseinanderhalten kann
    if (S.model && !replace) { const all = new Set(S.model.wheels.map((w) => w.label)), first = label; for (let k = 2; all.has(label); k++) label = `${first} ${k}`; }
    const n = name || (await call('wheel:free', { name: /^wheel/.test(SLUG(label)) ? SLUG(label) : `wheel_${SLUG(label) || 'neu'}` }))?.name;
    if (!n) return null;
    if (!replace && S.catalog && S.catalog.items.some((x) => x.name === n)) return create(r, { label: `${label} Custom`, cat });
    const ed = fresh(r);
    eds.set(n, ed);
    if (!S.model) S.model = await call('wheel:analyze', {}, { quiet: true });
    S.model.wheels = S.model.wheels.filter((w) => w.name !== n);
    S.model.wheels.push({ name: n, file: `stream/${n}.ydr`, label, cat, radius: 0.4, addon: !replace, replaces: replace ? n : null, note: { recipe: r } });
    S.sel = n; S.shown = null; S.dirty = true; ed.built = false;
    return n;
  }

  async function newWheel() {
    const n = await create(NEW(), { label: 'Neue Felge', cat: 0 });
    if (!n) return;
    S.tab = 'felge';
    renderAll(); schedule();
  }

  async function ownModel(file) {
    if (!file) { const p = await call('dialog:open', { kind: 'wheel3d' }); if (!p || !p[0]) return; file = p[0]; }
    const label = base(file).replace(/\.\w+$/, '').slice(0, 30);
    const r = { art: 'modell', modell: { datei: null, achse: 'auto', dreh: false, breite: 1, tiefe: 0, teile: {} }, groesse: 0.39, reifen: TIRE_NEW() };
    const n = await create(r, { label, cat: 0 });
    if (!n) return;
    const k = await call('wheel:keep', { name: n, file, asName: `modell.${file.split('.').pop().toLowerCase()}` }, { busyText: 'Modell wird gelesen …' });
    if (!k) { drop(n); return; }
    r.modell.datei = k.file;
    try { await load3d(eds.get(n)); } catch (e) { toast(`Das 3D-Modell konnte nicht gelesen werden: ${e.message}`, 'error', 9000); drop(n); return; }
    S.tab = 'felge';
    renderAll(); schedule();
    toast('Modell übernommen. Sitzt es falsch herum, hilft „Drehen“ rechts.', 'ok', 7000);
  }
  function drop(n) { eds.delete(n); S.model.wheels = S.model.wheels.filter((w) => w.name !== n); S.sel = S.model.wheels[0] ? S.model.wheels[0].name : null; renderAll(); }

  async function catalog() {
    if (S.catalog) return S.catalog;
    let c = await call('wheel:catalog', {}, { quiet: true });
    if (c && !c.built) c = await call('wheel:catalog', { build: true }, { busyText: 'GTA-Felgen werden gesucht (nur beim ersten Mal) …' });
    if (c && c.built) S.catalog = c;
    return S.catalog;
  }

  async function gtaDialog() {
    if (!App.keys.loaded) { toast('Dafür wird GTA V gebraucht. Bitte in den Einstellungen den GTA-V-Ordner angeben.', 'warn', 8000); App.openSettings(); return; }
    const c = await catalog();
    if (!c) return;
    const st = { cat: 0, name: null, mode: 'add', my: 0 };
    const search = h('input', { type: 'text', placeholder: 'Name suchen …', oninput: () => fill() });
    const cats = h('select', { onchange: () => { st.cat = Number(cats.value); fill(); } }, c.categories.map((n, k) => h('option', { value: k }, `${n} (${c.items.filter((x) => x.cat === k).length})`)));
    const list = h('div.animal-list'), viewer = h('div.viewer.wheel-pick', h('div.viewer-status', 'Links eine Felge anklicken'));
    const pick = async (w) => {
      st.name = w.name; list.querySelectorAll('.tree-item').forEach((e) => e.classList.toggle('active', e.dataset.n === w.name));
      const my = ++st.my, status = viewer.querySelector('.viewer-status');
      status.textContent = 'Felge wird aus GTA gelesen …';
      const r = await window.api.invoke('wheel:read', { gta: w.name });
      if (my !== st.my || !viewer.isConnected) return;
      if (!r.ok) { status.textContent = r.error; return; }
      const ed = fresh({ art: 'vorlage', farben: {}, reifen: { an: false }, radius: w.radius });
      ed.src = await decode(r.data);
      if (my !== st.my || !viewer.isConnected) return;
      const V = await viewer3d(); V.mount(viewer);
      V.loadObject(mesh(ed, w.name), { dir: LOOK });
      S.shown = null;
      status.textContent = `${w.label} · ${w.name}`;
    };
    const fill = () => {
      const q = search.value.trim().toLowerCase();
      const l = c.items.filter((x) => (q ? `${x.label} ${x.name}`.toLowerCase().includes(q) : x.cat === st.cat)).slice(0, 400);
      list.replaceChildren(...l.map((w) => h('div.tree-item', { 'data-n': w.name, onclick: () => pick(w) }, h('span.ico', '🛞'), h('span.name', w.label), h('span.muted.small', w.name.replace(/^wheel_/, '')))));
      if (!l.length) list.append(h('p.muted.small', 'Nichts gefunden.'));
    };
    fill();
    const how = (v, t, s) => h('label.check', h('input', { type: 'radio', name: 'rs-how', checked: st.mode === v || null, onchange: () => { st.mode = v; } }), h('span', ` ${t} `, h('span.muted.small', s)));
    modal({
      title: 'GTA-Felge bearbeiten', wide: true,
      body: h('div', h('div.row.gap-s', cats, search), h('div.wheel-new', list, h('div', viewer,
        how('add', 'Als zusätzliche Felge', '– die Original-Felge bleibt im Spiel'), how('replace', 'Original ersetzen', '– alle Autos mit dieser Felge sehen dann so aus')))),
      buttons: [{ label: 'Abbrechen' }, { label: 'Bearbeiten', primary: true, onClick: async () => {
        const w = c.items.find((x) => x.name === st.name);
        if (!w) { toast('Bitte zuerst links eine Felge anklicken.', 'warn'); return true; }
        const rep = st.mode === 'replace';
        if (rep && find(w.name)) { toast('Diese Felge ist schon im Paket.', 'warn'); return true; }
        const r = { art: 'vorlage', quelle: null, gta: w.name, farben: {}, radius: w.radius, reifen: { ...TIRE_NEW(), an: false } };
        const n = await create(r, { label: rep ? w.label : `${w.label} Custom`, cat: w.cat, name: rep ? w.name : null, replace: rep });
        if (!n) return true;
        const k = await call('wheel:keep', { name: n, gta: w.name, asName: 'quelle.felge' });
        if (!k) { drop(n); return false; }
        r.quelle = k.file; S.tab = 'reifen';
        renderAll(); schedule();
        return false;
      } }],
    });
  }

  // ================================================================ Daten

  const f32 = (s) => { const b = Uint8Array.from(atob(s), (c) => c.charCodeAt(0)); return new Float32Array(b.buffer); };
  const i32 = (s) => { const b = Uint8Array.from(atob(s), (c) => c.charCodeAt(0)); return new Int32Array(b.buffer); };
  const b64 = (a) => { const b = new Uint8Array(a.buffer, a.byteOffset, a.byteLength); let s = ''; for (let k = 0; k < b.length; k += 32768) s += String.fromCharCode(...b.subarray(k, k + 32768)); return btoa(s); };
  const picture = (bytes) => new Promise((ok) => { const u = URL.createObjectURL(new Blob([bytes])), i = new Image(); i.onload = () => { URL.revokeObjectURL(u); ok(i); }; i.onerror = () => { URL.revokeObjectURL(u); ok(null); }; i.src = u; });

  async function decode(d) {
    const images = {};
    await Promise.all(Object.entries(d.images).map(async ([n, b]) => { images[n.toLowerCase()] = await picture(b); }));
    return { mats: d.mats, embedded: d.embedded, images, lods: d.lods.map((l) => l.map((g) => ({ mat: g.mat, layout: g.layout, v: f32(g.v), i: i32(g.i) }))) };
  }

  /** Vorlage, 3D-Modell und Bilder laden, die zu den Reglern gehören */
  async function ready(name) {
    const w = find(name);
    let ed = eds.get(name);
    if (!ed) {
      const r = (w.note && w.note.recipe) || { art: 'vorlage', quelle: null, farben: {}, radius: w.radius, reifen: { ...TIRE_NEW(), an: false } };
      eds.set(name, (ed = fresh(clone(r))));
    }
    if (ed.r.art === 'vorlage' && !ed.src) {
      const r = await window.api.invoke('wheel:read', { file: ed.r.quelle || w.file });
      if (!r.ok) throw new Error(r.error);
      ed.src = await decode(r.data);
    }
    if (ed.r.art === 'modell' && !ed.parts3d) await load3d(ed);
    for (const f of [...(ed.r.reifen.side || []).filter((x) => x.type === 'image').map((x) => x.img), ed.r.reifen.image].filter(Boolean)) {
      if (!ed.images[f]) { const b = await window.api.invoke('wheel:bytes', { file: f }); ed.images[f] = b.ok ? await picture(b.data) : null; }
    }
    return ed;
  }
  async function load3d(ed) {
    const m = ed.r.modell, b = await window.api.invoke('wheel:bytes', { file: m.datei });
    if (!b.ok) throw new Error(b.error);
    if (!window.WheelLoad) await import('./wheelload.js');   // Lader für FBX, OBJ … erst holen, wenn sie gebraucht werden
    ed.parts3d = await window.WheelLoad.load(b.data, m.datei);
    const big = ed.parts3d.reduce((a, x, k) => (x.tris > ed.parts3d[a].tris ? k : a), 0);
    ed.parts3d.forEach((x, k) => { if (!m.teile[k]) m.teile[k] = x.image ? 'bild' : k === big ? 'lack' : x.color; });
  }

  /** Eigenes 3D-Modell in die GTA-Lage bringen: Achse → X, Außenseite → −X, Radius passend */
  function fitModel(ed, lod) {
    const m = ed.r.modell, keep = ed.parts3d.map((p, k) => ({ p, k })).filter(({ k }) => m.teile[k] !== 'aus');
    const key = JSON.stringify([m, ed.r.groesse, lod]);
    ed.fit = ed.fit || {};
    if (ed.fit[lod] && ed.fit[lod].key === key) return ed.fit[lod].list;
    const lo = [1e9, 1e9, 1e9], hi = [-1e9, -1e9, -1e9];
    for (const { p } of keep) for (let k = 0; k < p.v.length; k += 8) for (let j = 0; j < 3; j++) { lo[j] = Math.min(lo[j], p.v[k + j]); hi[j] = Math.max(hi[j], p.v[k + j]); }
    const size = hi.map((x, j) => x - lo[j]), c = hi.map((x, j) => (x + lo[j]) / 2);
    const ax = m.achse === 'auto' ? size.indexOf(Math.min(...size)) : 'xyz'.indexOf(m.achse), o = [1, 2].map((j) => (ax + j) % 3), s = m.dreh ? -1 : 1;
    let rMax = 0;
    for (const { p } of keep) for (let k = 0; k < p.v.length; k += 8) rMax = Math.max(rMax, Math.hypot(p.v[k + o[0]] - c[o[0]], p.v[k + o[1]] - c[o[1]]));
    const R = m.reifen ? 0.5 : (ed.r.groesse || 0.39) - 0.002, sc = R / (rMax || 1), sx = sc * (m.breite || 1), half = (size[ax] / 2) * sx;
    const x0 = Math.max(0, 0.232 - half) * -1 + (m.tiefe || 0);          // Außenkante bündig mit dem Reifen
    const total = keep.reduce((a, { p }) => a + p.v.length / 8, 0), max = [26000, 6000, 1800][lod];
    const list = keep.map(({ p, k }) => {
      const v = [];
      for (let q = 0; q < p.v.length; q += 8) {
        // gedreht wird um die Hochachse (x und y drehen), dadurch bleibt alles seitenrichtig
        const X = s * (p.v[q + ax] - c[ax]) * sx + x0, Y = s * (p.v[q + o[0]] - c[o[0]]) * sc, Z = (p.v[q + o[1]] - c[o[1]]) * sc;
        let n = [(s * p.v[q + 3 + ax]) / (m.breite || 1), s * p.v[q + 3 + o[0]], p.v[q + 3 + o[1]]];
        const l = Math.hypot(...n) || 1; n = n.map((x) => x / l);
        v.push(X, Y, Z, ...n, p.v[q + 6], p.v[q + 7], Math.min(1, Math.max(0, 0.5 - Y * 0.94)), Math.min(1, Math.max(0, 0.5 - Z * 0.94)), 255, 255, 255, 255, 0, 0, 0, 1);
      }
      return { k, p, ...WheelGen.simplify({ v, i: p.i }, Math.max(60, Math.floor((max * (p.v.length / 8)) / total))) };
    });
    ed.fit[lod] = { key, list };
    return list;
  }

  /** Anfang der Namen eigener Texturen. Bringt die Vorlage schon gleichnamige mit, wird ausgewichen. */
  function prefix(ed, name) {
    const have = ed.src ? ed.src.embedded.map((e) => e.name.toLowerCase()) : [];
    for (let k = 1; ; k++) { const p = k === 1 ? name : `${name}_v${k}`; if (!have.some((n) => /^_(farbe|flach|bild\d|flanke|profil)/.test(n.startsWith(p) ? n.slice(p.length) : ''))) return p; }
  }

  /** Alle Teile einer Detailstufe: [{ def, v, i, layout }]. def = Material fürs Backend und die Vorschau */
  function compose(ed, name, lod) {
    const r = ed.r, t = r.reifen, res = [], defs = {}, P = prefix(ed, name), T = (s) => `${P}_${s}`;
    const def = (key, d) => (defs[key] = defs[key] || { key, ...d });
    const paint = () => def('paint', { paint: 4, diffuse: 'vehicle_generic_smallspecmap', spec: 'carbon_mesh_shader_spec' });
    const fix = () => def('fix', { paint: 5, diffuse: T('farbe'), spec: T('farbe_s'), bump: T('flach'), own: ['farbe', 'farbe_s', 'flach'] });
    const uv = (v, u) => { const o = Float32Array.from(v); for (let k = 0; k < o.length; k += F) { o[k + 6] = u[0]; o[k + 7] = u[1]; } return o; };
    let bead = r.groesse || 0.39, half = 0.25, center = 0, own = t.an !== false;
    if (r.art === 'neu') {
      const o = {}; bead = WheelGen.rim(r.rim, lod, o).rimRadius;
      if (r.schmal) half = 0.13;
      WheelGen.fitX(o, half);
      if (o.paint) res.push({ def: paint(), ...o.paint });
      if (o.fix) res.push({ def: fix(), ...o.fix });
    } else if (r.art === 'modell') {
      if (r.modell.reifen) own = false;
      for (const p of fitModel(ed, lod)) {
        const m = r.modell.teile[p.k];
        if (m === 'bild' && p.p.image) res.push({ def: def(`bild${p.k}`, { paint: 5, diffuse: T(`bild${p.k}`), spec: 'carbon_mesh_shader_spec', bump: T('flach'), own: [`bild${p.k}`, 'flach'], image: p.p.image }), v: p.v, i: p.i });
        else if (m === 'lack') res.push({ def: paint(), v: uv(p.v, WheelGen.PAINT_UV), i: p.i });
        else res.push({ def: fix(), v: uv(p.v, WheelGen.slotUv(p.k % 16)), i: p.i });
      }
    } else {
      const src = ed.src.lods[Math.min(lod, ed.src.lods.length - 1)];
      // Radius: aus der carcols bekannt, sonst am Reifen gemessen
      if (!ed.info) { const i = WheelGen.findTire(ed.src.lods[0], r.radius || 0), m = Math.min(...ed.src.lods.map((l) => WheelGen.findTire(l, r.radius || 0).bead)); ed.info = { ...i, bead: r.radius || (m > 0.2 && m < 0.47 ? (i.bead < m * 1.08 ? i.bead : m) : 0.4) }; }
      const info = ed.info, f = WheelGen.findTire(src, info.bead);
      half = Math.max(0.05, (info.xMax - info.xMin) / 2) || 0.25; center = (info.xMax + info.xMin) / 2 || 0;
      if (Math.abs(center) < 0.01) center = 0;
      const size = own ? r.groesse || info.bead : info.bead, k = size / info.bead;
      bead = size;
      ed.used = new Map();
      src.forEach((p, n) => {
        const rest = WheelGen.pick(p, f.flags[n], 0), m = ed.src.mats[p.mat] || {};
        if (rest.i.length) {
          ed.used.set(p.mat, (ed.used.get(p.mat) || 0) + rest.i.length / 3);
          if (k !== 1) for (let q = 0; q < rest.v.length; q += F) { rest.v[q + 1] *= k; rest.v[q + 2] *= k; }
          const c = r.farben[p.mat] || 'orig';
          if (c === 'orig' || (c === 'lack' && m.paint === 4)) res.push({ def: srcDef(p.mat), layout: p.layout, ...rest });
          else if (c === 'lack') res.push({ def: paint(), v: uv(rest.v, WheelGen.PAINT_UV), i: rest.i });
          else res.push({ def: fix(), v: uv(rest.v, WheelGen.slotUv(p.mat % 16)), i: rest.i });
        }
        if (!own) { const tire = WheelGen.pick(p, f.flags[n], 1); if (tire.i.length) res.push({ def: srcDef(p.mat), layout: p.layout, ...tire }); }
      });
    }
    function srcDef(k) { const m = ed.src.mats[k]; return def(`src${k}`, { xml: m.xml, paint: m.paint, diffuse: m.diffuse, bump: m.bump, spec: m.spec, src: true }); }
    if (own) {
      const o = {}; WheelGen.tire(t, bead, lod, o); WheelGen.fitX(o, half, center);
      res.push({ def: def('side', { paint: 5, diffuse: T('flanke'), bump: T('flanke_n'), spec: T('flanke_s'), own: ['flanke', 'flanke_n', 'flanke_s'] }), ...o.side });
      res.push({ def: def('tread', { paint: 5, diffuse: T('profil'), bump: T('profil_n'), spec: T('profil_s'), own: ['profil', 'profil_n', 'profil_s'] }), ...o.tread });
    }
    return { parts: res.filter((p) => p.i.length), radius: bead };
  }

  /** Farben und Glanz der Farbtafel, passend zu den Feldern in compose() */
  function palette(ed) {
    const r = ed.r, c = [], g = [];
    if (r.art === 'neu') WheelGen.SLOTS.forEach((s, k) => { c[k] = r.rim.colors[s]; g[k] = r.rim.gloss[s]; });
    else Object.entries(r.art === 'modell' ? r.modell.teile : r.farben).forEach(([k, v]) => { if (/^#/.test(v)) { c[k % 16] = v; g[k % 16] = r.glanz == null ? 0.75 : r.glanz; } });
    return [c, g];
  }

  /** Selbst gezeichnete Texturen (nur neu, wenn sich etwas geändert hat) */
  function texture(ed, id, radius) {
    const t = ed.r.reifen, group = id.replace(/_[ns]$/, '');
    const memo = (key, make) => { const k = JSON.stringify(key); if (!ed.tex[group] || ed.tex[group].k !== k) ed.tex[group] = { k, v: make() }; return ed.tex[group].v; };
    const pick = (o) => (id.endsWith('_n') ? o.n : id.endsWith('_s') ? o.s : o.d);
    if (group === 'flanke') return pick(memo([t.side, t.stripes, t.repeat, t.rubber, t.small, t.smallText, radius, Object.keys(ed.images)], () => WheelTex.sidewall(t, radius, ed.images)));
    if (group === 'profil') return pick(memo([t.tread, t.gap, t.rubber, t.image, t.imageScale, Object.keys(ed.images)], () => WheelTex.tread(t, ed.images)));
    if (group === 'farbe') { const p = palette(ed); return pick(memo(p, () => WheelTex.atlas(...p))); }
    if (group === 'flach') return memo(1, () => { const c = WheelTex.canvas(8, 8), x = c.getContext('2d'); x.fillStyle = 'rgb(128,128,255)'; x.fillRect(0, 0, 8, 8); return c; });
    return null;
  }

  // ================================================================ Vorschau

  const LOOK = [-1, 0.12, 0.35];   // schräg auf die Außenseite
  const viewer3d = () => new Promise((ok) => { if (window.Viewer3D) ok(window.Viewer3D); else window.addEventListener('viewer3d-ready', () => ok(window.Viewer3D), { once: true }); });

  function mesh(ed, name) {
    const { THREE } = window.Viewer3D.core(), { parts, radius } = compose(ed, name, 0), root = new THREE.Group(), mats = new Map(), P = prefix(ed, name);
    const tex = (img, color, near) => { if (!img) return null; const t = img instanceof HTMLCanvasElement ? new THREE.CanvasTexture(img) : new THREE.Texture(img); t.flipY = false; t.wrapS = t.wrapT = THREE.RepeatWrapping; t.anisotropy = 8; if (color) t.colorSpace = THREE.SRGBColorSpace; if (near) { t.magFilter = THREE.NearestFilter; t.minFilter = THREE.NearestFilter; t.generateMipmaps = false; } t.needsUpdate = true; return t; };
    const own = (n, src) => (!n ? null : src ? ed.src.images[n.toLowerCase()] : n.startsWith(`${P}_`) ? texture(ed, n.slice(P.length + 1), radius) : null);
    let tris = 0;
    for (const p of parts) {
      const v = p.v instanceof Float32Array ? p.v : Float32Array.from(p.v), n = v.length / F, g = new THREE.BufferGeometry();
      const pos = new Float32Array(n * 3), nor = new Float32Array(n * 3), uv = new Float32Array(n * 2);
      for (let k = 0; k < n; k++) {
        const o = k * F;
        pos.set([v[o], v[o + 2], -v[o + 1]], k * 3); nor.set([v[o + 3], v[o + 5], -v[o + 4]], k * 3); uv.set([v[o + 6], v[o + 7]], k * 2);
      }
      g.setAttribute('position', new THREE.BufferAttribute(pos, 3)); g.setAttribute('normal', new THREE.BufferAttribute(nor, 3)); g.setAttribute('uv', new THREE.BufferAttribute(uv, 2));
      g.setIndex(Array.from(p.i)); tris += p.i.length / 3;
      const d = p.def;
      if (!mats.has(d.key)) {
        let m;
        if (d.paint === 4) m = new THREE.MeshStandardMaterial({ color: S.paint, metalness: 0.75, roughness: 0.28 });
        else if (d.key === 'side' || d.key === 'tread') m = new THREE.MeshStandardMaterial({ map: tex(own(d.diffuse), true), normalMap: tex(own(d.bump)), normalScale: new THREE.Vector2(1, -1), roughness: 0.78, metalness: 0 });
        else if (d.key === 'fix') m = new THREE.MeshStandardMaterial({ map: tex(own(d.diffuse), true, true), metalness: 0.6, roughness: 0.35 });
        else if (d.image) m = new THREE.MeshStandardMaterial({ map: tex(d.image, true), metalness: 0.35, roughness: 0.45 });
        else m = new THREE.MeshStandardMaterial({ map: tex(own(d.diffuse, true), true), normalMap: tex(own(d.bump, true)), normalScale: new THREE.Vector2(1, -1), roughness: 0.6, metalness: 0.15, color: own(d.diffuse, true) ? '#ffffff' : '#55585c' });
        mats.set(d.key, m);
      }
      root.add(new THREE.Mesh(g, mats.get(d.key)));
    }
    root.userData = { radius, tris };
    return root;
  }

  let frame = 0;
  /** Vorschau neu zeichnen (höchstens einmal je Bild) */
  function redraw(first) {
    cancelAnimationFrame(frame);
    frame = requestAnimationFrame(() => {
      const box = document.querySelector('#rs-content .viewer'), ed = eds.get(S.sel);
      if (!box || !ed || !window.Viewer3D) return;
      try {
        const key = `${S.sel}|${S.car ? S.car.key : ''}`, keep = !first && S.shown === key, o = mesh(ed, S.sel);
        window.Viewer3D.loadObject(S.car ? onCar(o) : o, { keepCamera: keep, dir: S.car ? CAR_LOOK : LOOK });
        S.shown = key; ed.radius = o.userData.radius;
        box.querySelector('.viewer-status').textContent = `${Math.round(o.userData.tris).toLocaleString('de-DE')} Dreiecke`;
      } catch (e) { box.querySelector('.viewer-status').textContent = e.message; console.error(e); }
    });
  }
  const look = (x, y, z) => window.Viewer3D && window.Viewer3D.view(x, y, z);

  // ---------------------------------------------------------------- Felge am Auto

  const CAR_LOOK = [-0.8, 0.28, -0.75];
  /** Auto (ohne Räder) und die Felge an jedem Radplatz. Durchmesser und Breite richten sich nach dem Originalrad. */
  function onCar(wheel) {
    const { THREE } = window.Viewer3D.core(), root = new THREE.Group();
    S.car.model.removeFromParent();   // bleibt beim Neuzeichnen erhalten, nur die Felge wird neu gebaut
    root.add(S.car.model);
    S.car.wheels.forEach((w, i) => {
      const o = i ? wheel.clone() : wheel, g = new THREE.Group();
      g.add(o); g.scale.set(w.width * 2, w.radius * 2, w.radius * 2);
      g.position.set(w.pos[0], w.pos[2], -w.pos[1]);
      if (w.right) g.rotation.z = Math.PI;   // rechte Seite: Außenseite nach außen
      root.add(g);
    });
    return root;
  }
  function nearWheel() {
    const V = window.Viewer3D, c = V && V.core(), w = S.car && S.car.wheels.find((x) => !x.right && x.pos[1] > 0) || S.car.wheels[0];
    if (!c || !c.main) return;
    const p = new c.THREE.Vector3(w.pos[0], w.pos[2], -w.pos[1]).add(c.main.position);
    c.controls.target.copy(p); c.camera.position.copy(p).add(new c.THREE.Vector3(-1.5, 0.25, -0.75)); c.controls.minDistance = 0.3; c.controls.update(); c.invalidate();
  }
  async function setCar(c) {
    if (!c) { S.car = null; S.shown = null; render(); return; }
    const r = await call('wheel:car', c.gta ? { gta: c.gta } : { file: c.file, ytds: c.ytds }, { busyText: 'Auto wird geladen …' });
    if (!r) return;
    const V = await viewer3d();
    V.setPaint(S.carPaint);
    S.car = { key: c.gta || c.file, label: c.label, model: await V.modelFrom(r.glb), wheels: r.wheels };
    S.shown = null; render();
  }
  /** Auto wählen: zuerst die im Vehicle Studio geöffneten, dann alle GTA-Fahrzeuge */
  async function carDialog() {
    const mine = VehicleStudio.cars.filter((v) => v.file && !v.encrypted);
    let all = [];
    if (App.keys.loaded) {
      let r = await call('gtaVehicles:list', {}, { quiet: true });
      if (r && !r.built) r = await call('gtaVehicles:list', { build: true }, { busyText: 'GTA-Fahrzeuge werden eingelesen (einmalig, etwa 10–20 Sekunden) …' });
      all = (r && r.vehicles) || [];
    }
    if (!mine.length && !all.length) { toast('Dafür wird GTA V gebraucht oder ein Auto, das im Vehicle Studio geöffnet ist.', 'warn', 8000); return; }
    const search = h('input', { type: 'text', placeholder: 'Name, Marke oder Spawn-Name, z. B. Sultan …', oninput: () => fill() }), list = h('div.gta-list');
    const row = (name, sub, pick) => h('button.gta-row', { onclick: () => { m.close(); setCar(pick); } }, h('div.grow', h('div.name', name), h('div.muted.small', sub)));
    const fill = () => {
      const q = search.value.trim().toLowerCase().split(/\s+/).filter(Boolean), hit = (t) => q.every((w) => t.toLowerCase().includes(w));
      const a = mine.filter((v) => hit(`${v.displayName} ${v.model}`)), b = all.filter((v) => !/^(Boote|Flugzeuge|Hubschrauber|Züge|Boats|Planes|Helicopters|Trains)$/i.test(v.group || '') && hit(`${v.name} ${v.make || ''} ${v.model}`));
      list.replaceChildren(...a.map((v) => row(v.displayName, `${v.model} · im Vehicle Studio geöffnet`, { file: v.hiFile || v.file, ytds: v.ytds, label: v.displayName })),
        ...b.slice(0, 200).map((v) => row(v.make ? `${v.make} ${v.name}` : v.name, `${v.model} · ${v.group || '–'}`, { gta: v.model, label: v.name })), a.length + b.length ? '' : h('p.muted', 'Nichts gefunden.'));
    };
    const m = modal({ title: '🚗 Felge am Auto ansehen', body: h('div', h('p.muted', 'Nur zum Ansehen. An der Felge und am Auto ändert sich nichts.'), search, h('div', { style: { height: '10px' } }), list), buttons: [{ label: 'Abbrechen' }] });
    fill(); search.focus();
  }
  let turning = 0;
  function spin() {
    cancelAnimationFrame(turning);
    const step = () => {
      if (!S.spin || App.view !== 'wheel') return;
      const V = window.Viewer3D, c = V && V.core(), o = c && c.controls;
      if (o) { const p = c.camera.position.clone().sub(o.target); p.applyAxisAngle(new c.THREE.Vector3(0, 1, 0), 0.012); c.camera.position.copy(o.target).add(p); o.update(); }
      turning = requestAnimationFrame(step);
    };
    if (S.spin) step();
  }

  // ================================================================ Bauen

  let timer = 0, chain = Promise.resolve();
  function schedule() { S.dirty = true; updateStatus('wird gespeichert …'); clearTimeout(timer); timer = setTimeout(() => { timer = 0; chain = chain.then(buildAll); }, 900); }
  async function flush() { if (timer) { clearTimeout(timer); timer = 0; chain = chain.then(buildAll); } await chain; }
  async function buildAll() { for (const [n, ed] of [...eds]) if (!ed.built) { ed.built = true; if (!await build(n, ed)) { ed.built = false; break; } } updateStatus(); }

  async function build(name, ed) {
    const w = find(name);
    if (!w) return true;
    try {
      if (ed.r.art === 'vorlage' && !ed.r.quelle) {
        const k = await call('wheel:keep', { name, file: w.file, asName: 'quelle.felge' }, { quiet: true });
        if (!k) return false;
        ed.r.quelle = k.file;
      }
      const mats = [], order = new Map(), lods = [], textures = [], images = {};
      let radius = 0.4;
      for (const l of [0, 1, 2]) {
        const c = compose(ed, name, l); radius = c.radius;
        // gleiches Material zusammenfassen, solange es unter 60.000 Punkten bleibt
        const groups = [];
        for (const p of c.parts) {
          let g = p.def.src ? null : groups.find((x) => x.def.key === p.def.key && (x.v.length + p.v.length) / F < 60000);
          if (!g) groups.push((g = { def: p.def, layout: p.layout, v: [], i: [] }));
          const at = g.v.length / F;
          for (const x of p.v) g.v.push(x);
          for (const x of p.i) g.i.push(x + at);
          if (!order.has(p.def.key)) { order.set(p.def.key, mats.length); mats.push(p.def); }
        }
        lods.push(groups.map((g) => { if (!g.def.src) WheelGen.tangents(g); return { mat: order.get(g.def.key), layout: g.layout || null, v: b64(Float32Array.from(g.v)), i: b64(Int32Array.from(g.i)) }; }));
      }
      const need = new Set(mats.flatMap((m) => m.own || []));
      for (const id of need) {
        const c = texture(ed, id, radius) || mats.find((m) => m.image && m.own && m.own.includes(id)).image, n = `${prefix(ed, name)}_${id}`;
        images[n] = new Uint8Array(await (await new Promise((ok) => c.toBlob(ok, 'image/png'))).arrayBuffer());
        textures.push({ name: n });
      }
      // eingebettete Bilder der Vorlage nur mitnehmen, wenn sie noch gebraucht werden
      if (ed.src) { const used = mats.filter((m) => m.src).map((m) => m.xml.toLowerCase()).join(' '); for (const e of ed.src.embedded) if (used.includes(`>${e.name.toLowerCase()}<`)) textures.push({ name: e.name, from: ed.r.quelle }); }
      const spec = { mats: mats.map((m) => (m.src ? { xml: m.xml } : { diffuse: m.diffuse, bump: m.bump, spec: m.spec, paint: m.paint })), lods, textures };
      const r = await call('wheel:build', { name, spec, images, label: w.label, cat: w.cat, radius, replace: !!w.replaces, recipe: ed.r }, { quiet: true });
      if (!r) return false;
      Object.assign(w, { radius, size: r.size }); ed.triangles = r.triangles;
      return true;
    } catch (e) { console.error(e); toast(`Die Felge konnte nicht gespeichert werden: ${e.message}`, 'error', 9000); return false; }
  }

  // ---------------------------------------------------------------- Änderungen

  /** Vor einer Änderung merken (für Rückgängig); mehrere Schritte am selben Regler zählen als einer. */
  let lastKey = null;
  function mark(key) {
    const ed = eds.get(S.sel);
    if (key && key === lastKey) return;
    lastKey = key || null;
    ed.past.push(JSON.stringify(ed.r)); if (ed.past.length > 80) ed.past.shift();
    ed.next = [];
  }
  function changed(full) { const ed = eds.get(S.sel); ed.built = false; redraw(); schedule(); if (full) panel(); else syncUndo(); }
  function undo(d) {
    const ed = eds.get(S.sel), from = d < 0 ? ed.past : ed.next, to = d < 0 ? ed.next : ed.past;
    if (!from.length) return;
    to.push(JSON.stringify(ed.r)); ed.r = JSON.parse(from.pop()); lastKey = null; ed.info = null;
    ready(S.sel).then(() => changed(true));
  }
  function syncUndo() { const ed = eds.get(S.sel); const u = $('rs-undo'), r = $('rs-redo'); if (u) u.disabled = !ed.past.length; if (r) r.disabled = !ed.next.length; }

  // ================================================================ Oberfläche

  function updateStatus(extra) {
    const m = S.model, n = m ? m.wheels.length : 0;
    $('rs-status-text').textContent = n ? `${n} ${n === 1 ? 'Felge' : 'Felgen'}${S.dirty ? ' · ● Änderungen nicht exportiert' : ''} · ${extra || (timer ? 'wird gespeichert …' : 'gespeichert ✓')}` : 'Bereit.';
    $('rs-export').disabled = !n;
  }

  function renderAll() {
    const has = !!(S.model && S.model.wheels.length);
    $('rs-empty').classList.toggle('hidden', has); $('rs-main').classList.toggle('hidden', !has);
    updateStatus();
    if (!has) return;
    if (!find(S.sel)) S.sel = S.model.wheels[0].name;
    const tree = $('rs-tree'); tree.innerHTML = '';
    for (const c of [...new Set(S.model.wheels.map((w) => w.cat))].sort((a, b) => a - b)) {
      tree.append(h('div.tree-label', S.model.categories[c] || `Kategorie ${c}`));
      for (const w of S.model.wheels.filter((x) => x.cat === c)) tree.append(h(`div.tree-item${w.name === S.sel ? '.active' : ''}`, { title: w.name, onclick: () => { S.sel = w.name; S.item = 0; lastKey = null; renderAll(); } }, h('span.ico', w.encrypted ? '🔒' : '🛞'), h('span.name', w.label), w.replaces ? h('span.muted.small', 'ersetzt') : null));
    }
    render();
  }

  let no = 0;
  async function render() {
    const my = ++no, w = find(S.sel), c = $('rs-content');
    const head = h('div.content-head', h('div.title-block', h('h1', w.label), h('div.subtitle', `${w.name} · ${S.model.categories[w.cat]} · ${w.replaces ? 'ersetzt die GTA-Felge' : 'zusätzliche Felge'}`)),
      h('div.row.gap-s',
        h('button.btn', { onclick: () => nameDialog(w) }, '✏ Name & Kategorie'),
        h('button.btn', { onclick: () => duplicate(w), disabled: w.encrypted || null }, '⧉ Duplizieren'),
        h('button.btn', { onclick: () => blender(w), disabled: w.encrypted || S.blender[w.name] ? true : null }, S.blender[w.name] ? '🟠 In Blender offen' : '🟠 Blender'),
        h('button.btn.ghost', { title: 'Felge löschen', onclick: () => remove(w) }, '🗑')));
    if (w.encrypted) { c.replaceChildren(head, h('div.notice.warn', 'Diese Felge ist verschlüsselt (Escrow). Sie bleibt im Paket, lässt sich aber nicht ansehen oder ändern.')); return; }
    const viewer = h('div.viewer', h('div.viewer-status', 'Felge wird geladen …'));
    const color = h('input', { type: 'color', value: S.paint, title: 'Nur für die Vorschau – im Spiel gilt die Felgenfarbe aus der Werkstatt', oninput: () => { S.paint = color.value; redraw(); } });
    const carBtn = S.car ? [h('button.btn.small.primary', { title: 'Anderes Auto wählen', onclick: carDialog }, `🚗 ${S.car.label}`), h('button.btn.small', { title: 'Wieder nur die Felge zeigen', onclick: () => setCar(null) }, '✕')]
      : [h('button.btn.small', { title: 'Zeigt die Felge an einem Auto deiner Wahl', onclick: carDialog }, '🚗 Am Auto')];
    const carColor = h('input', { type: 'color', value: S.carPaint, title: 'Lackfarbe des Autos (nur Vorschau)', oninput: () => { S.carPaint = carColor.value; window.Viewer3D.setPaint(S.carPaint); } });
    const bar = h('div.wheel-bar', carBtn, S.car ? [
      h('button.btn.small', { onclick: () => look(...CAR_LOOK) }, 'Schräg'), h('button.btn.small', { onclick: () => look(-1, 0.06, 0) }, 'Seite'), h('button.btn.small', { onclick: () => look(-0.5, 0.25, 0.9) }, 'Hinten'), h('button.btn.small', { onclick: nearWheel }, 'Nah am Rad'),
      h('button.btn.small', { onclick: (e) => { S.spin = !S.spin; e.target.classList.toggle('primary', S.spin); spin(); } }, '⟳ Drehen'), h('label.row.gap-s.small', color, 'Felge'), h('label.row.gap-s.small', carColor, 'Auto'),
    ] : [
      h('button.btn.small', { onclick: () => look(...LOOK) }, 'Schräg'), h('button.btn.small', { onclick: () => look(-1, 0.02, 0) }, 'Vorne'),
      h('button.btn.small', { onclick: () => look(-0.12, 0.25, 1) }, 'Lauffläche'), h('button.btn.small', { onclick: () => look(1, 0.12, 0.35) }, 'Rückseite'),
      h('button.btn.small', { onclick: (e) => { S.spin = !S.spin; e.target.classList.toggle('primary', S.spin); spin(); } }, '⟳ Drehen'),
      h('label.row.gap-s.small', color, 'Lackfarbe')], h('div.spacer'),
      h('button.btn.small', { id: 'rs-undo', title: 'Rückgängig (Strg+Z)', onclick: () => undo(-1) }, '↶'), h('button.btn.small', { id: 'rs-redo', title: 'Wiederholen (Strg+Y)', onclick: () => undo(1) }, '↷'));
    c.replaceChildren(head, h('div.wheel-edit', h('div.wheel-left', bar, viewer), h('div.wheel-side', { id: 'rs-side' })));
    try {
      const V = await viewer3d();
      await ready(w.name);
      if (my !== no || !viewer.isConnected) return;
      V.mount(viewer);
      redraw(true); panel(); spin();
    } catch (e) { if (my === no) { viewer.querySelector('.viewer-status').textContent = e.message; } }
  }

  // ---------------------------------------------------------------- Regler

  const slider = (label, o, k, min, max, step, fmt = (v) => num(v, 2), after) => {
    const out = h('span.mono', fmt(o[k])), id = `${k}${label}`;
    const inp = h('input', { type: 'range', min, max, step, value: o[k], oninput: () => { mark(id); o[k] = Number(inp.value); out.textContent = fmt(o[k]); if (after) after(); changed(); }, onchange: () => { lastKey = null; } });
    return h('label.wheel-row', h('span', label), inp, out);
  };
  const select = (label, o, k, opts, full) => h('label.wheel-row', h('span', label), h('select', { onchange: (e) => { mark(); o[k] = e.target.value; changed(full); } }, Object.entries(opts).map(([v, t]) => h('option', { value: v, selected: String(o[k]) === v || null }, t))));
  const check = (label, o, k, full, inv) => h('label.check', h('input', { type: 'checkbox', checked: (inv ? !o[k] : !!o[k]) || null, onchange: (e) => { mark(); o[k] = inv ? !e.target.checked : e.target.checked; changed(full); } }), ` ${label}`);
  const colorIn = (label, o, k) => { const i = h('input', { type: 'color', value: /^#/.test(o[k]) ? o[k] : '#888888', oninput: () => { mark(`c${k}${label}`); o[k] = i.value; changed(); }, onchange: () => { lastKey = null; } }); return h('label.wheel-row', h('span', label), i, h('span')); };
  /** Bauteilfarbe: im Spiel lackierbar, feste Farbe und (bei Vorlagen) wie im Original */
  const partColor = (label, o, k, extra = {}) => {
    const cur = o[k] || Object.keys(extra)[0] || 'lack', fixed = /^#/.test(cur);
    const col = h('input', { type: 'color', value: fixed ? cur : '#8d9299', disabled: fixed ? null : true, oninput: () => { mark(`p${k}`); o[k] = col.value; changed(); }, onchange: () => { lastKey = null; } });
    return h('div.wheel-row', h('span', { title: label }, label), h('select', { onchange: (e) => { mark(); o[k] = e.target.value === 'fest' ? col.value : e.target.value; changed(true); } },
      Object.entries({ ...extra, lack: 'Lackierbar im Spiel', fest: 'Feste Farbe' }).map(([v, t]) => h('option', { value: v, selected: (fixed ? 'fest' : cur) === v || null }, t))), col);
  };
  const FINISH = { Chrom: ['#dfe3e8', 1], Silber: ['#a9aeb5', 0.8], Gold: ['#c79a3b', 0.9], Bronze: ['#7d5a36', 0.7], 'Schwarz glänzend': ['#101113', 0.9], 'Schwarz matt': ['#1a1b1d', 0.25], Weiß: ['#e9eaec', 0.6], Rot: ['#a11d1d', 0.8] };
  const finishRow = (use) => h('div.wheel-chips', Object.entries(FINISH).map(([n, [c, g]]) => h('button.btn.small', { onclick: () => { mark(); use(c, g); changed(true); } }, h('span.wheel-dot', { style: `background:${c}` }), n)));

  function panel() {
    const side = $('rs-side'), ed = eds.get(S.sel);
    if (!side || !ed) return;
    const scroll = side.scrollTop, tab = (k, t) => h(`button.btn.small${S.tab === k ? '.primary' : ''}`, { onclick: () => { S.tab = k; panel(); $('rs-side').scrollTop = 0; } }, t);
    side.replaceChildren(h('div.row.gap-s.wheel-tabs', tab('felge', '🛞 Felge'), tab('farben', '🎨 Farben'), tab('reifen', '⚫ Reifen'), tab('schrift', '🔤 Aufschrift')),
      ...(S.tab === 'felge' ? rimPanel(ed) : S.tab === 'farben' ? colorPanel(ed) : S.tab === 'reifen' ? tirePanel(ed) : textPanel(ed)).filter(Boolean));
    side.scrollTop = scroll; syncUndo();
  }

  function rimPanel(ed) {
    const r = ed.r;
    if (r.art === 'neu') {
      const q = r.rim, sync = () => {};
      return [
        h('div.wheel-cards', Object.entries(WheelGen.STYLES).map(([k, s]) => h(`button.wheel-card${q.style === k ? '.active' : ''}`, { onclick: () => { mark(); const { style, ...old } = { ...q }; const reset = { thick: WheelGen.RIM.thick, concave: old.concave < 0 ? WheelGen.RIM.concave : old.concave, hub: WheelGen.RIM.hub, split: 0.5 }; Object.assign(q, reset, s.set, { style: k }); changed(true); } }, h('img.rim', { src: rimThumb(k) }), s.name))),
        h('button.btn.small', { onclick: () => { mark(); random(q); changed(true); } }, '🎲 Zufällige Felge'),
        h('h3', 'Speichen'),
        slider('Anzahl', q, 'spokes', 3, 30, 1, (v) => `${v}`),
        ['loch'].includes(q.style) ? null : slider('Breite innen', q, 'inner', 0.004, 0.11, 0.001, (v) => `${Math.round(v * 1000)}`),
        ['loch'].includes(q.style) ? null : slider('Breite außen', q, 'outer', 0.004, 0.11, 0.001, (v) => `${Math.round(v * 1000)}`),
        ['doppel', 'y', 'v', 'kreuz', 'loch', 'draht'].includes(q.style) ? slider(q.style === 'loch' ? 'Lochgröße' : 'Spreizung', q, 'split', 0.1, 1, 0.01, pct) : null,
        slider('Dicke', q, 'thick', 0.008, 0.1, 0.002, (v) => `${Math.round(v * 1000)}`),
        slider('Verdrehung', q, 'twist', -70, 70, 1, (v) => `${v}°`),
        slider('Kanten', q, 'edge', 0, 0.9, 0.05, pct),
        h('h3', 'Form'),
        slider('Felgengröße', q, 'size', 0.28, 0.45, 0.002, (v) => `${Math.round(v * 200)} %`, sync),
        slider('Wölbung', q, 'concave', -0.12, 0.24, 0.005, (v) => (v > 0.002 ? 'nach innen' : v < -0.002 ? 'nach außen' : 'flach')),
        slider('Wölbungsform', q, 'curve', 0.6, 4, 0.1, (v) => num(v)),
        slider('Randbreite', q, 'lip', 0, 0.12, 0.002, (v) => `${Math.round(v * 1000)}`),
        slider('Tiefbett', q, 'lipDepth', 0, 0.24, 0.004, (v) => `${Math.round(v * 1000)}`),
        h('h3', 'Nabe & Details'),
        slider('Nabe', q, 'hub', 0.045, 0.15, 0.002, (v) => `${Math.round(v * 1000)}`, () => { q.cap = Math.min(q.cap, q.hub - 0.012); }),
        slider('Nabendeckel', q, 'cap', 0.012, 0.1, 0.002, (v) => `${Math.round(v * 1000)}`, () => { q.hub = Math.max(q.hub, q.cap + 0.012); }),
        select('Deckelform', q, 'capShape', { flach: 'Flach', rund: 'Rund', spitz: 'Spitz', tief: 'Vertieft' }),
        slider('Radmuttern', q, 'nuts', 0, 10, 1, (v) => `${v}`),
        slider('Nieten am Rand', q, 'rivets', 0, 48, 1, (v) => (v ? `${v}` : 'keine')),
        check('Bremsscheibe hinter der Felge', q, 'brake'),
        check('Schmales Rad (Motorrad)', r, 'schmal'),
      ];
    }
    if (r.art === 'modell') {
      const m = r.modell;
      return [
        h('p.muted.small', 'Dein 3D-Modell wird automatisch auf die richtige Größe gebracht und vereinfacht.'),
        select('Achse', m, 'achse', { auto: 'Automatisch', x: 'X', y: 'Y', z: 'Z' }),
        h('button.btn.small', { onclick: () => { mark(); m.dreh = !m.dreh; changed(); } }, '⇄ Drehen (Vorder- und Rückseite tauschen)'),
        m.reifen ? null : slider('Felgengröße', r, 'groesse', 0.28, 0.45, 0.002, (v) => `${Math.round(v * 200)} %`),
        slider('Breite', m, 'breite', 0.3, 3, 0.02, pct), slider('Versatz', m, 'tiefe', -0.15, 0.3, 0.005, (v) => `${Math.round(v * 1000)}`),
        check('Das Modell hat schon einen Reifen', m, 'reifen', true),
        h('p.muted.small', 'Welche Teile lackierbar sind oder wegbleiben, stellst du unter „Farben“ ein.'),
      ];
    }
    const own = r.reifen.an !== false;
    if (r.groesse == null) r.groesse = (ed.info && ed.info.bead) || r.radius || 0.4;
    return [
      h('div.notice.info', 'Die Form dieser Felge kommt aus der Vorlage. Farben, Größe, Reifen und Aufschrift kannst du hier ändern. Die Form selbst änderst du mit „🟠 Blender“.'),
      own ? slider('Felgengröße', r, 'groesse', 0.26, 0.46, 0.002, (v) => `${Math.round(v * 200)} %`) : h('p.muted.small', 'Die Größe lässt sich ändern, sobald unter „Reifen“ ein eigener Reifen eingeschaltet ist.'),
      h('button.btn', { onclick: () => { S.tab = 'reifen'; panel(); } }, '⚫ Zum Reifen'),
    ];
  }

  function random(q) {
    const R = (a, b) => a + Math.random() * (b - a), pick = (l) => l[Math.floor(Math.random() * l.length)];
    const k = pick(['gerade', 'stern', 'doppel', 'y', 'v', 'kreuz', 'turbine', 'loch']), s = WheelGen.STYLES[k].set;
    Object.assign(q, { thick: WheelGen.RIM.thick, split: 0.5 }, s, { style: k, spokes: k === 'kreuz' || k === 'turbine' ? Math.round(R(8, 16)) : Math.round(R(5, 9)), twist: Math.random() < 0.4 ? Math.round(R(-30, 30)) : s.twist,
      concave: R(0, 0.16), curve: R(1, 2.6), lip: R(0.004, 0.06), lipDepth: R(0.01, 0.12), edge: R(0.1, 0.7), rivets: Math.random() < 0.3 ? 24 : 0, nuts: pick([4, 5, 5, 6]), capShape: pick(['flach', 'rund', 'tief']) });
  }

  function colorPanel(ed) {
    const r = ed.r;
    if (r.art === 'neu') {
      const q = r.rim, N = { felge: 'Speichen', rand: 'Rand', nabe: 'Nabe', kappe: 'Nabendeckel', schrauben: 'Radmuttern', nieten: 'Nieten', innen: 'Innenbett', bremse: 'Bremsscheibe' };
      return [
        h('p.muted.small', '„Lackierbar im Spiel“ heißt: Die Farbe wählt der Spieler in der Werkstatt. Eine feste Farbe bleibt immer gleich.'),
        ...Object.entries(N).map(([k, t]) => partColor(t, q.colors, k)),
        h('h3', 'Ganze Felge'), finishRow((c, g) => { for (const k of ['felge', 'rand', 'nabe']) { q.colors[k] = c; q.gloss[k] = g; } }),
        h('h3', 'Nur der Rand'), finishRow((c, g) => { q.colors.rand = c; q.gloss.rand = g; }),
        h('button.btn.small', { onclick: () => { mark(); for (const k of ['felge', 'rand', 'nabe']) q.colors[k] = 'lack'; changed(true); } }, 'Alles wieder lackierbar'),
      ];
    }
    if (r.glanz == null) r.glanz = 0.75;
    if (r.art === 'modell') return [
      h('p.muted.small', 'Jedes Material deines Modells kann eine eigene Farbe haben.'),
      ...ed.parts3d.map((p, k) => partColor(p.name, r.modell.teile, k, { ...(p.image ? { bild: 'Bild aus dem Modell' } : {}), aus: 'Weglassen' })), slider('Glanz', r, 'glanz', 0, 1, 0.05, pct)];
    if (!ed.used) compose(ed, S.sel, 0);
    const mats = [...ed.used.keys()].sort((a, b) => a - b);
    const main = mats.filter((k) => ed.src.mats[k].paint === 4);
    return [
      h('p.muted.small', 'Teile mit Felgenfarbe lassen sich im Spiel in der Werkstatt lackieren.'),
      ...mats.map((k) => { const m = ed.src.mats[k]; return partColor(m.paint === 4 ? `Felge (Teil ${k + 1})` : /tyre|tire/i.test(m.diffuse || '') ? `Innenteile (Teil ${k + 1})` : `${m.diffuse || 'Teil'}`, r.farben, k, { orig: m.paint === 4 ? 'Original (lackierbar)' : 'Wie im Original' }); }),
      main.length ? h('h3', 'Ganze Felge') : null, main.length ? finishRow((c, g) => { for (const k of main) r.farben[k] = c; r.glanz = g; }) : null,
      slider('Glanz', r, 'glanz', 0, 1, 0.05, pct),
    ];
  }

  function treadThumb(k) {
    const c = WheelTex.canvas(72, 48), x = c.getContext('2d'), t = WheelTex.tread({ tread: k, rubber: '#5b6067' }).d;
    for (let j = 0; j < 3; j++) x.drawImage(t, 0, 0, 512, 512 * WheelGen.TREAD_V, 0, j * 16, 72, 16);
    // quer zeichnen: rund um den Reifen = von oben nach unten
    const r = WheelTex.canvas(48, 72), y = r.getContext('2d');
    for (let j = 0; j < 3; j++) { y.save(); y.translate(0, j * 24); y.transform(0, 1, 1, 0, 0, 0); y.drawImage(t, 0, 0, 512, 512 * WheelGen.TREAD_V, 0, 0, 24, 48); y.restore(); }
    return r;
  }
  const thumbs = {};
  /** Kleines Bild einer Speichenform, direkt aus dem Baukasten gezeichnet */
  function rimThumb(k) {
    if (thumbs[`rim_${k}`]) return thumbs[`rim_${k}`];
    const o = {}; WheelGen.rim({ ...clone(WheelGen.RIM), ...WheelGen.STYLES[k].set, style: k, size: 0.45, brake: false }, 0, o);
    const c = WheelTex.canvas(112, 112), x = c.getContext('2d'), list = [];
    const { v, i } = o.paint;
    for (let q = 0; q < i.length; q += 3) {
      const p = [0, 1, 2].map((j) => i[q + j] * F), nx = p.reduce((a, b) => a + v[b + 3], 0) / 3, nz = p.reduce((a, b) => a + v[b + 5], 0) / 3;
      if (nx < 0.02) list.push({ x: p.reduce((a, b) => a + v[b], 0) / 3, l: Math.max(0.16, Math.min(1, 0.2 - nx * 0.52 + nz * 0.3)), p });
    }
    list.sort((a, b) => b.x - a.x);
    for (const t of list) {
      x.fillStyle = x.strokeStyle = `rgb(${[222, 228, 240].map((m) => Math.round(m * t.l)).join()})`; x.lineWidth = 0.6;
      x.beginPath(); t.p.forEach((b, j) => x[j ? 'lineTo' : 'moveTo'](56 + v[b + 1] * 120, 56 - v[b + 2] * 120)); x.closePath(); x.fill(); x.stroke();
    }
    return (thumbs[`rim_${k}`] = c.toDataURL());
  }

  function needTire(ed) {
    const t = ed.r.reifen;
    if (ed.r.art === 'modell' && ed.r.modell.reifen) return [h('p.muted', 'Dein Modell bringt den Reifen schon mit. Für einen eigenen Reifen schalte unter „Felge“ den Haken „Das Modell hat schon einen Reifen“ aus.')];
    if (ed.r.art !== 'vorlage') return null;
    const sw = h('label.check', h('input', { type: 'checkbox', checked: t.an || null, onchange: (e) => { mark(); t.an = e.target.checked; ed.r.groesse = ed.info ? ed.info.bead : ed.r.groesse; changed(true); } }), h('b', ' Eigener Reifen'));
    return t.an ? { sw } : [sw, h('p.muted.small', 'Gerade ist der Reifen der Vorlage drauf. Schalte den eigenen Reifen ein, dann kannst du Profil, Form und Aufschrift selbst bestimmen.')];
  }

  function tirePanel(ed) {
    const t = ed.r.reifen, n = needTire(ed);
    if (Array.isArray(n)) return n;
    return [
      n && n.sw,
      h('h3', 'Profil'),
      h('div.wheel-cards', Object.entries(WheelGen.TREADS).map(([k, x]) => { const c = thumbs[k] || (thumbs[k] = treadThumb(k).toDataURL()); return h(`button.wheel-card${t.tread === k ? '.active' : ''}`, { onclick: () => { mark(); t.tread = k; changed(true); if (k === 'eigen' && !t.image) treadImage(); } }, h('img', { src: c }), x.name); })),
      t.tread === 'eigen' ? h('div', h('p.muted.small', 'Dein Bild wird rund um den Reifen wiederholt. Hell = Gummi, dunkel = Rille.'), h('button.btn.small', { onclick: treadImage }, '🖼 Bild wählen …'), t.image ? slider('Bilder pro Kachel', t, 'imageScale', 1, 4, 1, (v) => `${v}`) : null) : null,
      WheelGen.TREADS[t.tread].depth ? slider('Profiltiefe', t, 'depth', 0.2, 2, 0.05, pct) : null,
      WheelGen.TREADS[t.tread].blocks.length ? slider('Rillenbreite', t, 'gap', 0.3, 2, 0.05, pct) : null,
      slider('Blockgröße', t, 'blocks', 0.6, 1.8, 0.05, pct),
      h('h3', 'Form'),
      slider('Breite', t, 'width', 0.7, 1.4, 0.01, pct),
      slider('Schulter', t, 'shoulder', 0, 1, 0.05, (v) => (v < 0.3 ? 'eckig' : v > 0.7 ? 'rund' : 'normal')),
      slider('Bauch', t, 'bulge', 0, 2, 0.05, pct),
      slider('Gespannt (Stretch)', t, 'stretch', 0, 1, 0.05, pct),
      h('p.muted.small', 'Wie hoch der Reifen ist, bestimmt die Felgengröße: große Felge = flacher Reifen.'),
      ed.r.art === 'neu' ? slider('Felgengröße', ed.r.rim, 'size', 0.28, 0.45, 0.002, (v) => `${Math.round(v * 200)} %`) : slider('Felgengröße', ed.r, 'groesse', 0.26, 0.46, 0.002, (v) => `${Math.round(v * 200)} %`),
      h('h3', 'Gummi'), colorIn('Gummifarbe', t, 'rubber'),
      h('div.wheel-chips', Object.entries({ Schwarz: '#17181a', Dunkelgrau: '#2b2c2f', Rot: '#5a1214', Blau: '#14264f', Weiß: '#c9c9c6' }).map(([a, c]) => h('button.btn.small', { onclick: () => { mark(); t.rubber = c; changed(true); } }, h('span.wheel-dot', { style: `background:${c}` }), a))),
    ];
  }

  async function keepImage(file) {
    if (!file) { const p = await call('dialog:open', { kind: 'image' }); if (!p || !p[0]) return null; file = p[0]; }
    const ed = eds.get(S.sel), k = await call('wheel:keep', { name: S.sel, file, asName: `${Date.now().toString(36)}_${SLUG(base(file).replace(/\.\w+$/, ''))}.${file.split('.').pop().toLowerCase()}` });
    if (!k) return null;
    const b = await window.api.invoke('wheel:bytes', { file: k.file }), img = b.ok && await picture(b.data);
    if (!img) { toast('Dieses Bild kann nicht geöffnet werden. Am besten PNG oder JPG nehmen.', 'warn', 8000); return null; }
    ed.images[k.file] = img;
    return k.file;
  }
  async function treadImage() { const f = await keepImage(); if (!f) return; mark(); eds.get(S.sel).r.reifen.image = f; changed(true); }
  async function addImage(file) {
    const ed = eds.get(S.sel);
    if (!ed || Array.isArray(needTire(ed))) { toast('Bitte zuerst unter „Reifen“ den eigenen Reifen einschalten.', 'warn'); S.tab = 'reifen'; panel(); return; }
    const f = await keepImage(file); if (!f) return;
    mark(); ed.r.reifen.side.push({ type: 'image', img: f, at: 0.75, y: 0.55, size: 0.5 }); S.item = ed.r.reifen.side.length - 1; S.tab = 'schrift'; changed(true);
  }

  function textPanel(ed) {
    const t = ed.r.reifen, n = needTire(ed);
    if (Array.isArray(n)) return n;
    const it = t.side[S.item] || t.side[(S.item = 0)];
    const text = it && it.type === 'text' ? h('input', { type: 'text', value: it.text, maxlength: 60, placeholder: 'Dein Text', oninput: () => { mark(`text${S.item}`); it.text = text.value; changed(); const e = document.querySelector('.wheel-items .active span'); if (e) e.textContent = it.text || '(leer)'; }, onchange: () => { lastKey = null; } }) : null;
    const band = (label, y, width, color) => h('button.btn.small', { onclick: () => { mark(); t.stripes.push({ y, width, color }); changed(true); } }, label);
    return [
      h('div.row.gap-s.wrap', h('button.btn.small', { onclick: () => { mark(); t.side.push({ type: 'text', text: 'NEUER TEXT', at: 0.75, y: 0.55, size: 0.3, color: '#e9e9e6', look: 'farbig', font: 'Breit', gap: 0.05 }); S.item = t.side.length - 1; changed(true); } }, '＋ Text'),
        h('button.btn.small', { onclick: () => addImage() }, '＋ Logo / Bild')),
      h('p.muted.small', 'Bilder kannst du auch einfach auf die Felge ziehen.'),
      h('div.wheel-items', t.side.map((x, k) => h(`div.tree-item${k === S.item ? '.active' : ''}`, { onclick: () => { S.item = k; panel(); } }, h('span.name', x.type === 'text' ? x.text || '(leer)' : `🖼 ${base(x.img).replace(/^\w+?_/, '')}`), h('button.btn.small.ghost', { title: 'Entfernen', onclick: (e) => { e.stopPropagation(); mark(); t.side.splice(k, 1); S.item = 0; changed(true); } }, '✕')))),
      it ? h('div', text ? h('div.field', text) : null,
        slider('Position', it, 'at', 0, 1, 0.005, (v) => `${Math.round((v * 360) / t.repeat)}°`), slider('Höhe', it, 'y', 0.1, 0.95, 0.01, pct), slider('Größe', it, 'size', 0.06, 1, 0.01, pct),
        text ? select('Schrift', it, 'font', Object.fromEntries(Object.keys(WheelTex.FONTS).map((f) => [f, f]))) : null,
        text ? select('Art', it, 'look', { farbig: 'Farbig', umriss: 'Nur Umriss', erhaben: 'Erhaben (schwarz)' }) : null,
        text ? slider('Abstand', it, 'gap', -0.05, 0.6, 0.01, pct) : null, text && it.look !== 'erhaben' ? colorIn('Farbe', it, 'color') : null) : null,
      h('h3', 'Wiederholen'), slider('Rundherum', t, 'repeat', 1, 4, 1, (v) => `${v}×`),
      check('Kleine Schrift (Reifengröße)', t, 'small', true),
      t.small ? (() => { const i = h('input', { type: 'text', maxlength: 90, value: t.smallText || '', placeholder: '245/35 R20  95Y  TUBELESS …', oninput: () => { mark('small'); t.smallText = i.value; changed(); }, onchange: () => { lastKey = null; } }); return h('div.field', i); })() : null,
      h('h3', 'Streifen'),
      h('div.wheel-chips', band('Weißwand', 0.36, 0.46, '#e8e6e0'), band('Weiße Linie', 0.72, 0.05, '#e8e6e0'), band('Rote Linie', 0.72, 0.05, '#b81f24'), band('Gelbe Linie', 0.72, 0.05, '#d9b21f')),
      ...t.stripes.map((x, k) => h('div.wheel-stripe', h('div.row.gap-s', h('b', `Streifen ${k + 1}`), h('div.spacer'), h('button.btn.small.ghost', { onclick: () => { mark(); t.stripes.splice(k, 1); changed(true); } }, '✕')),
        colorIn(`Farbe ${k + 1}`, x, 'color'), slider(`Höhe ${k + 1}`, x, 'y', 0, 1, 0.01, pct), slider(`Breite ${k + 1}`, x, 'width', 0.01, 1, 0.01, pct))),
    ];
  }

  // ---------------------------------------------------------------- Aktionen

  function nameDialog(w) {
    const label = h('input', { type: 'text', value: w.label, maxlength: 40 }), file = h('input', { type: 'text', value: w.name, disabled: w.replaces ? true : null });
    const cat = h('select', { disabled: w.replaces ? true : null }, S.model.categories.map((n, k) => h('option', { value: k, selected: k === w.cat || null }, n)));
    modal({
      title: 'Name & Kategorie',
      body: h('div', h('div.field', h('label', 'Name in der Werkstatt'), label), h('div.field', h('label', 'Kategorie'), cat, h('div.hint', w.replaces ? 'Eine ersetzte GTA-Felge bleibt in ihrer Kategorie und behält ihren Namen.' : 'In dieser Liste erscheint die Felge im Tuning-Menü.')),
        h('div.field', h('label', 'Dateiname'), file, h('div.hint', 'Nur Kleinbuchstaben, Zahlen und _. Muss auf dem Server einmalig sein.'))),
      buttons: [{ label: 'Abbrechen' }, { label: 'OK', primary: true, onClick: async () => {
        await flush();
        const nn = SLUG(file.value);
        if (S.blender[w.name] && nn !== w.name) { toast('Die Felge ist noch in Blender offen. Bitte Blender zuerst schließen.', 'warn'); return true; }
        await ready(w.name);
        const ed = eds.get(w.name), old = w.name;
        if (nn !== w.name && S.catalog && S.catalog.items.some((x) => x.name === nn)) { toast('So heißt schon eine GTA-Felge. Bitte einen anderen Dateinamen nehmen.', 'warn'); return true; }
        if (nn !== w.name) { const r = await call('wheel:rename', { name: w.name, newName: nn }); if (!r) return true; }
        if (nn !== old) { ed.r = JSON.parse(JSON.stringify(ed.r).replaceAll(`felgen/${old}/`, `felgen/${nn}/`)); ed.images = {}; ed.past = []; ed.next = []; ed.tex = {}; eds.delete(old); eds.set(nn, ed); }
        S.sel = nn; S.dirty = true;
        const changedCat = Number(cat.value) !== w.cat;
        await call('wheel:save', { name: nn, label: label.value.trim() || nn, cat: Number(cat.value), radius: w.radius || ed.radius || 0.4, replace: !!w.replaces, recipe: ed.r });
        await reanalyze();
        if (changedCat && Number(cat.value) === 6 && ed.r.art === 'neu' && !ed.r.schmal) toast('Tipp: Für Motorräder unter „Felge“ den Haken „Schmales Rad“ setzen.', 'ok', 8000);
        renderAll();
        return false;
      } }],
    });
  }

  async function duplicate(w) {
    await flush(); await ready(w.name);
    const ed = eds.get(w.name), r = clone(ed.r);
    if (r.art === 'vorlage' && !r.quelle) r.quelle = w.file;
    const label = `${w.label.replace(/ \d+$/, '')} 2`, n = await create(r, { label, cat: w.cat });
    if (!n) return;
    // Vorlage und Bilder gehören jeder Felge selbst
    const files = [...new Set([r.quelle, r.modell && r.modell.datei, r.reifen.image, ...r.reifen.side.map((x) => x.img)].filter(Boolean))], map = {};
    for (const f of files) { const k = await call('wheel:keep', { name: n, file: f, asName: f === r.quelle ? 'quelle.felge' : base(f) }); if (!k) { drop(n); return; } map[f] = k.file; }
    let s = JSON.stringify(r); for (const f of files) s = s.replaceAll(JSON.stringify(f), JSON.stringify(map[f]));
    eds.get(n).r = JSON.parse(s);
    renderAll(); await ready(n); schedule();
    toast('Kopie angelegt.');
  }

  async function remove(w) {
    if (S.blender[w.name]) { toast('Die Felge ist noch in Blender offen. Bitte Blender zuerst schließen.', 'warn'); return; }
    if (!await UI.confirm('Felge löschen?', `„${w.label}“ wird aus dem Paket entfernt.`, 'Löschen', { danger: true })) return;
    await flush();
    if (!await call('wheel:delete', { name: w.name })) return;
    eds.delete(w.name); S.sel = null; S.dirty = true;
    await reanalyze(); renderAll();
  }

  async function blender(w) {
    await flush();
    const r = await call('mlo:blender', { file: w.file, ytds: [], studio: 'wheel' }, { busyText: 'Blender wird gestartet …' });
    if (!r) return;
    S.blender[w.name] = 'open'; renderAll();
    toast('In Blender ändern und dort „Speichern & zurück ins Tool“ klicken. Danach ist deine Blender-Fassung die neue Vorlage.', 'ok', 10000);
  }

  // ================================================================ Export

  async function exportDialog() {
    if (!S.model) return;
    await flush();
    if ([...eds.values()].some((e) => !e.built)) { toast('Eine Felge konnte noch nicht gespeichert werden. Bitte die Meldung prüfen.', 'warn', 8000); return; }
    const settings = await call('settings:get'), orig = await Sftp.originalName();
    const nameIn = h('input', { type: 'text', value: orig || 'felgen' });
    const dirIn = h('input', { type: 'text', value: (settings && (settings.lastResourceDir || settings.lastExportDir)) || '', placeholder: 'Bitte Ordner wählen …' });
    const testCmd = h('input', { type: 'checkbox', checked: true });
    const localField = h('div.field', h('label', 'Zielordner'), h('div.input-row', dirIn, h('button.btn', { onclick: async () => { const r = await call('dialog:open', { kind: 'outdir' }); if (r && r[0]) dirIn.value = r[0]; } }, 'Durchsuchen …')));
    const target = Sftp.targetField(localField, dirIn);
    modal({
      title: 'Felgen als FiveM-Resource exportieren',
      body: h('div', h('p.muted', 'Erstellt eine fertige Resource. Zusätzliche Felgen erscheinen im Tuning-Menü in ihrer Kategorie.'), Sftp.keepNotice(orig),
        h('div.field', h('label', 'Name der Resource'), nameIn), target.el, localField, h('label.check', testCmd, ' Test-Befehl einbauen (', h('code', '/felge'), ' baut im Spiel die nächste Felge an)')),
      buttons: [{ label: 'Abbrechen' }, { label: '📦 Exportieren', primary: true, onClick: async () => {
        const resourceName = nameIn.value.trim();
        const r = await Sftp.runExport(target.get(), resourceName, (outDir) => call('wheel:export', { outDir, resourceName, testCommand: testCmd.checked }, { busyText: 'Resource wird erstellt …' }));
        if (!r) return true;
        S.dirty = false; updateStatus();
        modal({
          title: '✓ Export fertig',
          body: h('div', Sftp.resultPath(r), h('p', [r.added ? `${r.added} zusätzliche ${r.added === 1 ? 'Felge' : 'Felgen'}` : null, r.replaced ? `${r.replaced} ersetzte GTA-${r.replaced === 1 ? 'Felge' : 'Felgen'}` : null].filter(Boolean).join(' · ')),
            r.warnings.length ? h('div.notice.warn', h('ul', r.warnings.map((w) => h('li', w)))) : null,
            h('div.notice.info', r.remote ? 'server.cfg: ' : 'Ordner nach „resources“ kopieren → server.cfg: ', h('code', `ensure ${base(r.folder)}`), testCmd.checked && r.added ? h('span', ' · Im Spiel ins Auto setzen und ', h('code', '/felge'), ' eingeben.') : null)),
          buttons: Sftp.resultButtons(r),
        });
        return false;
      } }],
    });
  }

  return { init, show, open, get dirty() { return S.dirty; }, _state: S, _eds: eds, _flush: flush, _own: ownModel, _create: create, _compose: compose, _mesh: mesh, _img: addImage };
})();
