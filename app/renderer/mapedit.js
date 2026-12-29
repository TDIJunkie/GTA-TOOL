'use strict';
// Map Studio: Objekte frei auf der GTA-Karte aufstellen (Absperrungen, Deko, Zäune …), Original-Objekte ausblenden, als FiveM-Karte exportieren.
// Alle Lagen stehen in Weltkoordinaten; die 3D-Ansicht rechnet relativ zum gewählten Ort (S.origin).

const MapStudio = (() => {
  const { h, call, toast, modal, base } = UI;
  const $ = (id) => document.getElementById(id), clone = (o) => JSON.parse(JSON.stringify(o)), V = () => window.Viewer3D;
  const fresh = () => ({ on: false, objects: [], hides: [], maps: [], own: [], origin: null, radius: 120, sel: null, picked: [], dirty: false, tab: 'add', cat: 0, many: false, past: [], next: [], loaded: [], env: new Map() });
  const S = fresh();
  let ids = 0, token = 0, placer = null, stamp = null, status = null, side = null, shown = false, term = '', found = null;

  const QUICK = [['Polizei Mission Row', 428, -980, 30.7], ['Krankenhaus Pillbox', 298, -584, 43.3], ['Würfelpark', 195, -934, 30.7], ['Autohaus', -45, -1098, 26.4], ['Flughafen', -1037, -2737, 20.2],
    ['Strand Vespucci', -1222, -1500, 4.4], ['Sheriff Sandy Shores', 1855, 3683, 34.3], ['Sheriff Paleto Bay', -440, 6020, 31.5], ['Fort Zancudo', -2045, 3132, 32.8], ['Hafen', 1000, -3000, 5.9]];
  const CATS = MapObjects;

  const rel = (p) => p.map((v, i) => v - S.origin[i]), abs = (p) => p.map((v, i) => v + S.origin[i]);
  const r3 = (v) => Math.round(v * 1000) / 1000;
  const label = (n) => MapObjects.label(n) || n;
  const obj = (id) => S.objects.find((o) => o.id === id);
  const heading = (q) => { const a = (Math.atan2(2 * (q[3] * q[2] + q[0] * q[1]), 1 - 2 * (q[1] * q[1] + q[2] * q[2])) * 180) / Math.PI; return (Math.round(((a % 360) + 360) % 360 * 10) / 10) % 360; };
  const mul = (a, b) => [a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1], a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0], a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3], a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2]];
  const zRot = (deg) => { const r = (deg * Math.PI) / 360; return [0, 0, Math.sin(r), Math.cos(r)]; };
  const ent = (o) => ({ id: o.id, name: o.name, position: rel(o.pos), rotation: o.rot, scale: o.scale });
  const envId = (e) => `u:${e.name}|${e.position.map((v) => v.toFixed(1)).join('|')}`;
  const isHidden = (e) => S.hides.some((x) => x.name === e.name && Math.hypot(...x.pos.map((v, i) => v - e.position[i])) < 0.6);
  const say = (t) => { if (status) status.textContent = t; };

  // ================================================================ Start

  function init() {
    document.querySelectorAll('[data-kopen]').forEach((b) => b.addEventListener('click', async () => { const p = await call('dialog:open', { kind: b.dataset.kopen }); if (p && p.length) open(p); }));
    $('ks-new').addEventListener('click', () => begin()); $('ks-close').addEventListener('click', closeAll); $('ks-export').addEventListener('click', exportDialog);
    $('ks-place').addEventListener('click', placeDialog); $('ks-props').addEventListener('click', propsDialog);
    const view = $('view-map'), dz = $('ks-drop');
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); });
    view.addEventListener('dragleave', (e) => { if (!view.contains(e.relatedTarget)) dz.classList.remove('over'); });
    view.addEventListener('drop', async (e) => {
      e.preventDefault(); dz.classList.remove('over');
      const paths = [...e.dataTransfer.files].map((f) => window.api.pathForFile(f)).filter(Boolean); if (!paths.length) return;
      if (S.on && paths.every((p) => /\.(ydr|ytd|ytyp|ybn)$/i.test(p))) addProps({ paths }); else open(paths);
    });
    document.addEventListener('keydown', (e) => { if (e.key === 'Escape' && stamp && App.view === 'map' && !document.querySelector('.modal-back')) { e.preventDefault(); e.stopPropagation(); setStamp(null); } }, true);
  }
  async function show() { await call('studio:set', { studio: 'map' }, { quiet: true }); render(); }

  async function begin() {
    if (!await ready()) return;
    const at = await placeAsk('Wo soll gebaut werden?'); if (!at) return;
    if (!await call('map:new')) return;
    Object.assign(S, fresh(), { on: true, origin: at }); render();
  }
  async function open(paths) {
    if (S.dirty && !await UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true })) return;
    if (!await ready()) return;
    const r = await call('map:open', { paths }, { busyText: 'Karte wird geöffnet …' }); if (!r) return;
    for (const w of r.warnings.slice(0, 4)) toast(w, 'warn', 9000);
    if (!r.objects.length && !r.hides.length) {
      toast(r.maps.length ? `Darin ist nichts, was sich ändern lässt: ${r.maps[0].file} ${r.maps[0].why || ''}.` : 'Darin ist keine Karte (.ymap). Eigene Modelle kannst du in eine offene Karte dazunehmen.', 'warn', 11000); return;
    }
    Object.assign(S, fresh(), { on: true, objects: r.objects.map((o) => ({ ...o, id: `o${++ids}` })), hides: r.hides, maps: r.maps, own: r.own });
    S.origin = middle(); const locked = r.maps.filter((m) => !m.edit);
    if (locked.length) toast(`${locked.length === 1 ? `${locked[0].file} bleibt` : `${locked.length} Karten bleiben`} unverändert dabei: ${locked[0].why}.`, 'info', 10000);
    render();
  }
  /** Mitte der größten Gruppe von Objekten */
  function middle() {
    const all = [...S.objects, ...S.hides]; let best = all[0], n = -1;
    for (const o of all.slice(0, 400)) { const k = all.filter((x) => Math.hypot(x.pos[0] - o.pos[0], x.pos[1] - o.pos[1]) < 80).length; if (k > n) { n = k; best = o; } }
    return best.pos.map((v, i) => (i < 2 ? Math.round(v) : Math.round(v * 10) / 10));
  }
  async function closeAll() {
    if (S.dirty && !await UI.confirm('Schließen?', 'Nicht exportierte Änderungen gehen verloren. Wirklich schließen?', 'Schließen', { danger: true })) return;
    leave(); await call('session:close'); Object.assign(S, fresh()); render();
  }
  function leave() { token++; stamp = null; if (shown && V()) V().mapHide(); if (shown && V()) V().worldHide(); shown = false; }
  /** Katalog der Objekte und die GTA-Welt einmalig einlesen */
  async function ready() {
    const st = await call('props:status', {}, { quiet: true });
    if (st && !st.built && !await call('props:build', {}, { busyText: 'GTA-Objekte werden eingelesen (einmalig) …' })) return false;
    return WorldPlace.ensureIndex();
  }

  // ================================================================ Ort wählen

  function placeAsk(title) {
    return new Promise((resolve) => {
      let at = null, done = false; const v = V();
      const info = h('span.muted', 'Klick auf die Karte'), go = () => $('ks-here');
      const paste = h('input', { type: 'text', placeholder: 'oder Koordinaten einfügen, z. B. vector3(428.0, -980.0, 30.7)' });
      const mapEl = h('div.viewer', { style: { height: '420px' } }, h('div.viewer-status', 'Karte wird geladen …'), h('div.viewer-bar', h('span.viewer-hint', 'Klick: Ort wählen · Ziehen: Karte verschieben · Mausrad: zoomen')));
      const set = async (x, y, z, look) => {
        x = Math.round(x); y = Math.round(y); info.textContent = 'Höhe wird gesucht …';
        if (z == null) { const r = await call('map:height', { x, y }, { quiet: true }); z = r && r.inside ? r.min : 30; }
        at = [x, y, Math.round(z * 10) / 10]; info.textContent = `Gewählt: ${at.join(', ')}`; if (go()) go().disabled = false;
        if (v.mapIsActive()) { v.mapSetMarker(x, y, 0, 20, 20); if (look) v.mapFocus(x, y, 1200); }
      };
      paste.addEventListener('input', () => { const n = (paste.value.replace(/vec(?:tor)?[234]/gi, ' ').match(/-?\d+(?:\.\d+)?/g) || []).map(Number); if (n.length >= 2) set(n[0], n[1], n.length > 2 ? n[2] : null, true); });
      leave();
      modal({
        title, wide: true, onClose: () => { v.mapHide(); if (!done) resolve(null); },
        body: h('div', h('div.row.gap-s.wrap', { style: { marginBottom: '8px' } }, QUICK.map(([t, x, y, z]) => h('button.btn.small', { onclick: () => set(x, y, z, true) }, t))), mapEl, h('div.row.gap', { style: { marginTop: '8px' } }, h('div.grow', paste), info)),
        buttons: [{ label: 'Abbrechen' }, { label: '📍 Hier bauen', primary: true, onClick: () => { if (!at) { toast('Bitte zuerst auf die Karte klicken.', 'warn'); return true; } done = true; setTimeout(() => resolve(at), 0); return false; } }],
      });
      setTimeout(async () => {
        v.mount(mapEl); const r = await window.api.invoke('map:glb'); if (!mapEl.isConnected) return;
        if (!r.ok) { mapEl.querySelector('.viewer-status').textContent = `Karte nicht verfügbar: ${r.error}`; return; }
        const c = S.origin || [-200, -900]; await v.mapShow(r.data.glb, { center: [c[0], c[1]], height: S.origin ? 2500 : 5000 });
        v.mapOn((x, y) => set(x, y, null, false)); mapEl.querySelector('.viewer-status').textContent = 'GTA-Karte';
      }, 30);
    });
  }
  async function placeDialog() { const at = await placeAsk('Anderer Ort'); if (at) S.origin = at; render(); }

  // ================================================================ Änderungen, rückgängig

  const snap = () => JSON.stringify({ o: S.objects, h: S.hides });
  function step(fn) { const b = snap(); fn(); const a = snap(); if (a === b) return; S.past.push(b); if (S.past.length > 100) S.past.shift(); S.next = []; S.dirty = true; updateStatus(); if (placer) placer.refresh(); }
  async function undo(redo) {
    const from = redo ? S.next : S.past, to = redo ? S.past : S.next, x = from.pop(); if (!x) return;
    to.push(snap()); const d = JSON.parse(x); S.objects = d.o; S.hides = d.h; S.dirty = true; S.sel = null; S.picked = [];
    const v = V(); v.sceneSelect(null); v.yardRemove(v.sceneIds().filter((i) => !String(i).startsWith('u:'))); await stand(S.objects); refreshHidden(); placer.selected(null, [], false); renderTree(); renderSide(); updateStatus();
  }

  // ================================================================ 3D

  const glbs = new Map();
  function model(name) {
    const own = S.own.includes(name), k = own ? `own:${name}` : name;
    if (!glbs.has(k)) glbs.set(k, window.api.invoke(own ? 'map:ownGlb' : 'world:archGlb', { name }).then((r) => { if (!r.ok) { glbs.delete(k); return null; } return r.data.glb; }));
    return glbs.get(k);
  }
  /** Objekte in die Szene stellen (jedes Modell einmal laden) */
  async function stand(list) {
    const my = token, by = new Map(); for (const o of list) { if (!by.has(o.name)) by.set(o.name, []); by.get(o.name).push(o); }
    for (const [name, all] of by) { const g = V().yardHas(name) ? null : await model(name); if (my !== token || App.view !== 'map') return; await V().yardAdd(name, g, all.filter((o) => S.objects.includes(o)).map(ent)); }
  }
  async function loadEnv(at) {
    const my = token; say('Umgebung wird abgefragt …');
    const area = await call('world:area', { x: at[0], y: at[1], radius: S.radius }, { quiet: true }); if (my !== token || App.view !== 'map') return;
    if (!area) { say('Die Umgebung konnte nicht geladen werden (GTA-Ordner in den Einstellungen prüfen).'); return; }
    const by = new Map(); let n = 0, bad = 0;
    for (const e of area.entities) { const id = envId(e); if (S.env.has(id)) continue; S.env.set(id, e); if (!by.has(e.name)) by.set(e.name, []); by.get(e.name).push({ ...e, id, position: rel(e.position), hidden: isHidden(e) }); }
    let set = false, look = null;
    for (const [name, list] of by) {
      say(`Umgebung wird geladen: ${++n} / ${by.size} Modelle …`);
      let g = null; if (!V().worldHas(name)) { const r = await window.api.invoke('world:archGlb', { name }); if (my !== token || App.view !== 'map') return; if (!r.ok) { bad++; continue; } g = r.data.glb; }
      await V().yardEnv(name, g, list); if (my !== token || App.view !== 'map') return;
      if (!set) { const p = V().yardGround([at[0] - S.origin[0], at[1] - S.origin[1], at[2] - S.origin[2]], 5); if (p && Math.abs(p[2] + S.origin[2] - at[2]) < 15) { set = true; look = p; if (!S.objects.length && !V().yardMoved()) V().yardLook(p, 28); } }
    }
    if (look && !V().yardMoved()) V().yardLook(S.objects.length ? V().yardCenter() : look, 28);
    say(`${S.env.size.toLocaleString('de-DE')} GTA-Objekte in der Umgebung${bad ? ` · ${bad} Modelle nicht darstellbar` : ''}`);
  }
  function refreshHidden() { for (const [id, e] of S.env) V().yardVisible(id, !isHidden(e)); }

  // ================================================================ Seite

  function render() {
    const has = S.on; $('ks-empty').classList.toggle('hidden', has); $('ks-main').classList.toggle('hidden', !has); updateStatus();
    if (App.view !== 'map') return; if (!has) { leave(); return; }
    leave(); const my = token, content = $('ks-content');
    status = h('div.viewer-status', 'Wird geladen …'); side = h('div.map-side');
    const viewer = h('div.viewer', status, h('div.viewer-bar', h('span.viewer-hint', 'Linke Maustaste: drehen · Rechte: verschieben · Mausrad: zoomen')));
    const radius = h('select', { onchange: (e) => { S.radius = Number(e.target.value); loadEnv(abs(V().yardCenter())); } }, [80, 120, 200, 300].map((r) => h('option', { value: r, selected: r === S.radius || null }, `${r} m`)));
    placer = Placer.create({
      id: 'map', viewer, side, sticks: [['floor', 'Boden'], ['wall', 'Wand'], ['auto', 'Automatisch'], ['free', 'Nichts (Höhe bleibt)']], stick: 'floor',
      commit: (l) => { step(() => { for (const x of l) { const o = obj(x.id); if (o) { o.pos = abs(x.pos).map(r3); o.rot = x.rot; } } }); renderSide(); },
      select: (id, all) => { S.sel = id; S.picked = all; if (id) S.tab = 'sel'; renderSide(); marks(); }, remove, duplicate, undo, undoState: () => ({ undo: S.past.length, redo: S.next.length }),
      extra: [{ label: '⇋ Reihe', title: 'Mehrere davon nebeneinander aufstellen (Zaun, Absperrung …)', run: rowDialog }],
      tools: [h('label.placer-pick', { title: 'So weit wird die GTA-Umgebung geladen' }, h('span', 'Umgebung'), radius), h('button.btn.small', { title: 'Umgebung dort nachladen, wohin die Kamera schaut', onclick: () => loadEnv(abs(V().yardCenter())) }, '⟳ Hier nachladen')],
    });
    content.replaceChildren(h('div.map-edit', placer.el)); renderTree(); renderSide();
    setTimeout(async () => {
      if (my !== token || !viewer.isConnected) return; const v = V(); v.mount(viewer); shown = true; S.env = new Map();
      await v.yardShow(); if (my !== token || App.view !== 'map') return;
      v.yardLook([0, 0, 0], 40); placer.attach(); say('Objekte werden geladen …');
      await stand(S.objects); if (my !== token || App.view !== 'map') return;
      if (S.objects.length) { const near = S.objects.filter((o) => Math.hypot(o.pos[0] - S.origin[0], o.pos[1] - S.origin[1]) < 150); if (near.length) { const c = [0, 1, 2].map((i) => near.reduce((a, o) => a + o.pos[i], 0) / near.length); v.yardLook(rel(c), 35); } }
      await loadEnv(S.origin);
    }, 0);
  }
  function updateStatus() {
    const n = S.objects.length, k = S.hides.length;
    $('ks-status-text').textContent = S.on ? [`${n} ${n === 1 ? 'Objekt' : 'Objekte'}`, k ? `${k} ausgeblendet` : null, S.dirty ? '● Änderungen nicht exportiert' : null].filter(Boolean).join(' · ') : 'Bereit.';
    $('ks-export').disabled = !S.on || (!n && !k);
  }
  function renderTree() {
    const by = new Map(); for (const o of S.objects) { if (!by.has(o.name)) by.set(o.name, []); by.get(o.name).push(o); }
    const kids = [...by].sort((a, b) => label(a[0]).localeCompare(label(b[0]), 'de')).map(([n, l]) => h('div.tree-item', { 'data-name': n, title: `${n} – alle auswählen`, onclick: () => pick(l.map((o) => o.id)) }, h('span.grow', label(n)), l.length > 1 ? h('span.count', `${l.length}×`) : null));
    $('ks-tree').replaceChildren(h('div.tree-section', `Auf der Karte (${S.objects.length})`), ...(kids.length ? kids : [h('p.muted.small', { style: { padding: '0 10px' } }, 'Noch nichts. Wähle rechts ein Objekt und klick in das 3D-Bild.')]),
      ...(S.hides.length ? [h('div.tree-section', `Ausgeblendet (${S.hides.length})`), ...S.hides.map((x) => h('div.tree-item', { title: 'Original-Objekt von GTA' }, h('span.grow', label(x.name)), h('button.btn.small.ghost', { title: 'Wieder zeigen', onclick: () => { step(() => { S.hides = S.hides.filter((y) => y !== x); }); refreshHidden(); renderTree(); } }, '👁')))] : []),
      ...(S.maps.some((m) => !m.edit) ? [h('div.tree-section', 'Bleibt unverändert'), ...S.maps.filter((m) => !m.edit).map((m) => h('div.tree-item', { title: `${m.file} ${m.why}` }, h('span.grow', m.file)))] : []));
    marks();
  }
  function marks() { const names = new Set(S.picked.map((i) => (obj(i) || {}).name)); document.querySelectorAll('#ks-tree [data-name]').forEach((e) => e.classList.toggle('active', names.has(e.dataset.name))); }
  function pick(list) { setStamp(null); V().sceneSelect(list[0], list); placer.selected(list[0], list, true); V().sceneFocus(list[0]); }

  // ---------------------------------------------------------------- rechte Seite

  function renderSide() {
    if (!side) return; const n = S.picked.length;
    if (S.tab === 'sel' && !n) S.tab = 'add';
    const tab = (k, t) => h(`button.btn.small${S.tab === k ? '.primary' : ''}`, { onclick: () => { S.tab = k; renderSide(); } }, t);
    const keep = S.tab === 'add' && side.querySelector('.map-list') ? side.querySelector('.map-list').scrollTop : 0;
    side.replaceChildren(h('div.row.gap-s', { style: { marginBottom: '8px' } }, tab('add', '➕ Hinzufügen'), n ? tab('sel', `Auswahl${n > 1 ? ` (${n})` : ''}`) : null, tab('hide', '🙈 Ausblenden')),
      S.tab === 'add' ? addPanel() : S.tab === 'hide' ? hidePanel() : selPanel());
    const l = side.querySelector('.map-list'); if (l) l.scrollTop = keep;
    if (S.tab === 'hide') { setStamp(null, true); V().yardTap(onHide); } else if (!stamp) V().yardTap(null);
  }

  // Bilder der Objekte: einmal gerendert, dann von der Platte
  const pics = new Map(); let queue = [], busy = false;
  function picture(name) {
    const el = h('div.map-pic'); const have = pics.get(name); if (have) { el.style.backgroundImage = `url(${have})`; return el; }
    queue.push([name, el]); if (!busy) work(); return el;
  }
  async function work() {
    busy = true;
    while (queue.length) {
      const [name, el] = queue.shift(); if (!el.isConnected && !pics.has(name)) { await new Promise((r) => setTimeout(r, 0)); if (!el.isConnected) continue; }
      if (!pics.has(name)) {
        const own = S.own.includes(name); let blob = null; const r = own ? null : await window.api.invoke('map:picture', { name });
        if (r && r.ok && r.data) blob = new Blob([r.data], { type: 'image/png' });
        else {
          const g = await model(name); if (!g || !V() || App.view !== 'map') { if (!g) el.classList.add('none'); continue; }
          const c = await V().thumb(g, 140); if (!c) { el.classList.add('none'); continue; }
          blob = await new Promise((ok) => c.toBlob(ok, 'image/png')); if (!own && blob) window.api.invoke('map:keepPicture', { name, data: new Uint8Array(await blob.arrayBuffer()) });
        }
        if (blob) pics.set(name, URL.createObjectURL(blob));
      }
      const u = pics.get(name); if (u) document.querySelectorAll('.map-pic').forEach((e) => { if (e === el) e.style.backgroundImage = `url(${u})`; });
    }
    busy = false;
  }
  function addPanel() {
    const q = term.trim().toLowerCase(), list = h('div.map-list');
    const search = h('input', { type: 'text', value: term, placeholder: 'Suchen, z. B. Zaun, barrier, bench …' }); let timer = 0;
    search.addEventListener('input', () => { term = search.value; clearTimeout(timer); timer = setTimeout(fill, 250); });
    const card = (name) => h(`button.map-card${stamp === name ? '.on' : ''}`, { title: name, 'data-stamp': name, onclick: () => setStamp(stamp === name ? null : name) }, picture(name), h('span', label(name)));
    async function fill() {
      const t = term.trim().toLowerCase(); queue = [];
      if (!t) { found = null; list.replaceChildren(...(S.cat === 'own' ? S.own : CATS.list[S.cat].items.map((x) => x[0])).map(card)); if (S.cat === 'own' && !S.own.length) list.append(h('p.muted', 'Noch keine eigenen Modelle. Mit „+ Eigene Modelle“ links nimmst du welche dazu.')); return; }
      const mine = [...S.own.filter((n) => n.includes(t)), ...MapObjects.find(t)];
      const r = t.length > 2 ? await call('props:search', { term: t }, { quiet: true }) : null; if (term.trim().toLowerCase() !== t || !list.isConnected) return;
      found = [...new Set([...mine, ...(r ? r.items : [])])].slice(0, 120); list.replaceChildren(...found.map(card));
      if (!found.length) list.append(h('p.muted', 'Nichts gefunden. Die meisten Namen sind englisch, z. B. fence, light, chair.'));
    }
    if (q && found) list.append(...found.map(card)); else setTimeout(fill, 0);
    const many = h('input', { type: 'checkbox', checked: S.many || null, onchange: (e) => { S.many = e.target.checked; } });
    return h('div.map-add', search, h('div.map-cats', CATS.list.map((c, i) => h(`button.btn.small${S.cat === i && !q ? '.primary' : ''}`, { onclick: () => { S.cat = i; term = ''; found = null; renderSide(); } }, c.name)),
      h(`button.btn.small${S.cat === 'own' && !q ? '.primary' : ''}`, { onclick: () => { S.cat = 'own'; term = ''; found = null; renderSide(); } }, `Eigene${S.own.length ? ` (${S.own.length})` : ''}`)),
    list, h('label.check.small', many, ' Mehrere nacheinander setzen (Esc beendet)'), h('p.muted.small', 'Objekt anklicken, dann in das 3D-Bild klicken: Dort wird es aufgestellt.'));
  }
  function setStamp(name, quiet) {
    stamp = name; document.querySelectorAll('.map-card').forEach((c) => c.classList.toggle('on', c.dataset.stamp === name)); if (!V() || !shown) return;
    V().yardTap(name ? onStamp : null, true); if (name) { V().sceneSelect(null); placer.selected(null, [], false); S.sel = null; S.picked = []; marks(); model(name); say(`„${label(name)}“: Klick in das Bild stellt es auf. Esc beendet.`); } else if (!quiet) say('');
  }
  async function onStamp(hit) {
    const name = stamp; if (!name) return; const many = S.many || hit.shift, my = token; if (!many) setStamp(null);
    if (!V().yardHas(name)) await V().yardAdd(name, await model(name), []); if (my !== token || App.view !== 'map') return;
    const last = [...S.objects].reverse().find((o) => o.name === name && Math.abs(o.rot[0]) + Math.abs(o.rot[1]) < 1e-3), rot = last ? last.rot.slice() : zRot(0);
    const p = abs(hit.pos); p[2] -= V().yardLow(name, rot);
    const o = { id: `o${++ids}`, name, pos: p.map(r3), rot, scale: [1, 1], fix: true, lod: 0 };
    step(() => S.objects.push(o)); await V().yardAdd(name, null, [ent(o)]); renderTree();
    if (!many) { V().sceneSelect(o.id); placer.selected(o.id, [o.id], true); say('Zum Verschieben am Objekt ziehen, Mausrad dabei dreht.'); }
  }

  function selPanel() {
    const all = S.picked.map(obj).filter(Boolean), o = all[0]; if (!o) return h('div');
    const num = (v, set, st) => h('input', { type: 'number', step: st || 0.1, value: v, onchange: (e) => { const n = parseFloat(e.target.value); if (Number.isFinite(n)) { step(() => set(n)); V().sceneUpdate(o.id, ent(o)); renderSide(); } } });
    const one = all.length === 1, fix = h('input', { type: 'checkbox', checked: all.every((x) => x.fix) || null, onchange: (e) => step(() => { for (const x of all) x.fix = e.target.checked; }) });
    const lods = [0, 50, 100, 200, 400, 800], lod = h('select', { onchange: (e) => step(() => { for (const x of all) x.lod = Number(e.target.value); }) }, [...new Set([...lods, o.lod])].sort((a, b) => a - b).map((v) => h('option', { value: v, selected: v === o.lod || null }, v ? `${Math.round(v)} m` : 'Automatisch')));
    const row = (t, ...x) => h('label.pos-row', h('span', t), ...x);
    return h('div', h('h3', one ? label(o.name) : `${all.length} Objekte`), one && label(o.name) !== o.name ? h('p.muted.small', h('code', o.name)) : null,
      one ? h('div.pos-grid', row('X', num(o.pos[0], (n) => { o.pos[0] = n; })), row('Y', num(o.pos[1], (n) => { o.pos[1] = n; })), row('Höhe', num(o.pos[2], (n) => { o.pos[2] = n; }, 0.05)), row('Richtung', num(heading(o.rot), (n) => { o.rot = mul(zRot(n - heading(o.rot)), o.rot); }, 5))) : null,
      h('label.check', { style: { marginTop: '10px' }, title: 'Ohne Haken lässt es sich umfahren und wegschieben (falls das Objekt das in GTA kann)' }, fix, ' Steht fest (kann nicht umgefahren werden)'),
      h('div.field', { style: { marginTop: '8px' } }, h('label', 'Zu sehen bis'), lod),
      h('div.row.gap-s.wrap', { style: { marginTop: '8px' } }, h('button.btn.small', { onclick: () => rowDialog(S.picked) }, '⇋ Reihe daraus machen'), h('button.btn.small', { onclick: () => { S.tab = 'add'; renderSide(); setStamp(o.name); } }, '➕ Noch eins davon'),
        one ? h('button.btn.small', { onclick: () => { navigator.clipboard.writeText(`vector4(${o.pos.map((v) => v.toFixed(2)).join(', ')}, ${heading(o.rot).toFixed(1)})`); toast('Koordinaten kopiert.'); } }, '📋 Koordinaten') : null,
        h('button.btn.small.danger', { onclick: () => remove(S.picked) }, '🗑 Löschen')));
  }
  function hidePanel() {
    return h('div', h('p', 'Klick im 3D-Bild auf ein Objekt von GTA (Bank, Mülltonne, Zaun …): Es verschwindet dann auch im Spiel.'),
      h('div.notice.info', 'Aus großer Entfernung kann ein grobes Modell davon sichtbar bleiben. Die Original-Karte selbst wird nicht verändert.'),
      S.hides.length ? h('p.muted.small', 'Links unter „Ausgeblendet“ holst du es mit dem Auge zurück.') : null);
  }
  async function onHide(hit) {
    const e = S.env.get(hit.id); if (!e) return;
    if (hit.size > 40 && !await UI.confirm('So etwas Großes ausblenden?', `„${e.name}“ ist ${Math.round(hit.size)} m groß, wahrscheinlich ein Gebäude oder ein Stück Boden. Wände und Boden bleiben dort im Spiel teilweise als unsichtbare Hindernisse stehen oder fehlen ganz.`, 'Ausblenden', { danger: true })) return;
    // Das Spiel blendet alle gleichen Objekte im Umkreis aus: Stehen mehrere dicht beieinander (Poller, Stühle), muss er kleiner sein
    const next = Math.min(...[...S.env.values()].filter((x) => x !== e && x.name === e.name).map((x) => Math.hypot(...x.position.map((v, i) => v - e.position[i]))).filter((d) => d > 0.05), 9);
    step(() => S.hides.push({ name: e.name, model: 0, pos: e.position.map(r3), r: r3(Math.max(0.25, Math.min(2, next * 0.45))) })); V().yardVisible(hit.id, false); renderTree(); renderSide();
  }

  // ---------------------------------------------------------------- Bearbeiten

  function remove(list) { const gone = new Set(list); step(() => { S.objects = S.objects.filter((o) => !gone.has(o.id)); }); V().yardRemove(list); S.sel = null; S.picked = []; placer.selected(null, [], false); renderTree(); renderSide(); }
  async function put(list) { step(() => S.objects.push(...list)); for (const o of list) await V().yardAdd(o.name, null, [ent(o)]); renderTree(); const l = list.map((o) => o.id); V().sceneSelect(l[0], l); placer.selected(l[0], l, true); }
  const copy = (o) => { const c = clone(o); c.id = `o${++ids}`; delete c.src; delete c.index; return c; };
  function duplicate(list) { put(list.map(obj).filter(Boolean).map((o) => { const c = copy(o); c.pos[0] = r3(c.pos[0] + 0.8); c.pos[1] = r3(c.pos[1] + 0.8); return c; })); }
  function rowDialog(list) {
    const o = obj(list[0]); if (!o) return; const s = V().yardSize(o.name), wide = s[0] >= s[1] * 0.6;
    const n = h('input', { type: 'number', min: 1, max: 100, value: 5 }), gap = h('input', { type: 'number', step: 0.1, value: 0 }), dir = h('select', h('option', { value: 'x', selected: wide || null }, 'nebeneinander'), h('option', { value: 'y', selected: !wide || null }, 'hintereinander')), down = h('input', { type: 'checkbox', checked: true });
    modal({
      title: `Reihe: ${label(o.name)}`, body: h('div', h('div.pos-grid', h('label.pos-row', h('span', 'Weitere Stück'), n), h('label.pos-row', h('span', 'Abstand (m)'), gap), h('label.pos-row', h('span', 'Anordnung'), dir)), h('label.check', down, ' Jedes auf den Boden stellen')),
      buttons: [{ label: 'Abbrechen' }, { label: 'Aufstellen', primary: true, onClick: () => {
        const count = Math.min(100, Math.max(1, Math.round(Number(n.value)) || 0)), a = (heading(o.rot) * Math.PI) / 180, x = dir.value === 'x', len = s[x ? 0 : 1] * o.scale[0] + (parseFloat(gap.value) || 0), d = x ? [Math.cos(a), Math.sin(a)] : [-Math.sin(a), Math.cos(a)], res = [];
        const low = V().yardLow(o.name, o.rot); let z = o.pos[2];
        for (let i = 1; i <= count; i++) { const c = copy(o); c.pos = [o.pos[0] + d[0] * len * i, o.pos[1] + d[1] * len * i, z]; if (down.checked) { const g = V().yardGround([c.pos[0] - S.origin[0], c.pos[1] - S.origin[1], z + low - S.origin[2]], 1.5); if (g) { c.pos[2] = g[2] + S.origin[2] - low; z = c.pos[2]; } } c.pos = c.pos.map(r3); res.push(c); }
        put(res); return false;
      } }],
    });
  }

  // ---------------------------------------------------------------- Eigene Modelle

  function propsDialog() {
    const inProps = (PropStudio._state.model ? PropStudio._state.model.props : []).filter((p) => !p.encrypted), pickFrom = async (kind) => { const p = await call('dialog:open', { kind }); if (p && p.length) addProps({ paths: p }); };
    const m = modal({
      title: 'Eigene Modelle dazunehmen', body: h('div', h('p.muted', 'Die Modelle kommen mit in die Karte. Fertige Props (.ydr) oder ganze Prop-Ordner gehen beide.'),
        h('div.row.gap-s.wrap', h('button.btn', { onclick: () => { m.close(); pickFrom('propfiles'); } }, '📄 Dateien (.ydr, .ytd)'), h('button.btn', { onclick: () => { m.close(); pickFrom('folder'); } }, '📁 Ordner'),
          inProps.length ? h('button.btn', { onclick: () => { m.close(); addProps({ studio: true }); } }, `🪑 Aus dem Prop Studio (${inProps.length})`) : null)), buttons: [{ label: 'Abbrechen' }],
    });
  }
  async function addProps(from) {
    const r = await call('map:addProps', from, { busyText: 'Modelle werden übernommen …' }); if (!r) return;
    for (const w of r.warnings) toast(w, 'warn', 9000); S.own = r.own; S.cat = 'own'; S.tab = 'add'; term = ''; found = null; renderSide(); toast(r.added.length ? `${r.added.length} ${r.added.length === 1 ? 'Modell' : 'Modelle'} dazugenommen.` : 'Diese Modelle sind schon dabei.');
  }

  // ================================================================ Export

  async function exportDialog() {
    if (!S.on) return; const settings = await call('settings:get'), orig = await Sftp.originalName();
    const nameIn = h('input', { type: 'text', value: orig || 'meine_karte' }), dirIn = h('input', { type: 'text', value: (settings && (settings.lastResourceDir || settings.lastExportDir)) || '', placeholder: 'Bitte Ordner wählen …' });
    const localField = h('div.field', h('label', 'Zielordner'), h('div.input-row', dirIn, h('button.btn', { onclick: async () => { const r = await call('dialog:open', { kind: 'outdir' }); if (r && r[0]) dirIn.value = r[0]; } }, 'Durchsuchen'))), target = Sftp.targetField(localField, dirIn);
    modal({
      title: 'Karte als FiveM-Resource exportieren',
      body: h('div', h('p.muted', 'Erstellt eine fertige Resource mit deinen Objekten. Die Karte von GTA selbst wird nicht verändert.'), Sftp.keepNotice(orig), h('div.field', h('label', 'Name der Resource'), nameIn), target.el, localField),
      buttons: [{ label: 'Abbrechen' }, { label: '📦 Exportieren', primary: true, onClick: async () => {
        const resourceName = nameIn.value.trim(), state = { objects: S.objects.map(({ id, ...o }) => o), hides: S.hides };
        const r = await Sftp.runExport(target.get(), resourceName, (outDir) => call('map:export', { outDir, resourceName, state }, { busyText: 'Karte wird geschrieben …' })); if (!r) return true;
        S.dirty = false; updateStatus();
        modal({
          title: '✓ Export fertig',
          body: h('div', Sftp.resultPath(r), h('p', [`${r.objects} ${r.objects === 1 ? 'Objekt' : 'Objekte'}`, r.hides ? `${r.hides} ausgeblendet` : null, `${r.files} Dateien`].filter(Boolean).join(' · ')), r.warnings.length ? h('div.notice.warn', h('ul', r.warnings.map((w) => h('li', w)))) : null,
            h('div.notice.info', r.remote ? 'server.cfg: ' : 'Ordner nach „resources“ kopieren → server.cfg: ', h('code', `ensure ${base(r.folder)}`)), h('p.muted.small', 'Neue Karten lädt FiveM erst nach einem kompletten Neustart des Spiels zuverlässig.')), buttons: Sftp.resultButtons(r),
        }); return false;
      } }],
    });
  }

  return { init, show, open, _state: S, get dirty() { return S.dirty; } };
})();
