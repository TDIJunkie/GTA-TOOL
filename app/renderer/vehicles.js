'use strict';
// Vehicle Studio: Öffnen, Übersicht, Modelle (Blender), Texturen, FiveM-Export

const VehicleStudio = (() => {
  const { h, call, toast, modal, kb, base } = UI;

  const S = {
    model: null,          // Analyse-Ergebnis aus dem Backend
    sel: null,            // {type, vehicle, part, file}
    open: new Set(),      // aufgeklappte Fahrzeuge
    blender: {},          // model -> 'open' | 'applied' | 'error'
    texCache: {},         // file -> list result
    dirty: false,
    paint: '#9ea3aa',
    mounted: {},          // Fahrzeug -> { Kategorie: Teilname }  (nur Vorschau)
    equip: {},            // Fahrzeug -> Blaulicht/Extras-Info aus dem Backend
    equipForm: {},        // Fahrzeug -> Formularstand (noch nicht übernommen)
    hiddenExtras: {},     // Fahrzeug -> Set der in der Vorschau ausgeblendeten Extras
    sirenPick: {},        // Fahrzeug -> { active, mirror, points } neue Blaulicht-Punkte (noch nicht eingebaut)
    tuningPlace: {},      // Fahrzeug -> dasselbe für neue Tuningteile
    place: {},            // Fahrzeug -> { parts: [{ id, file, name, ytds, pos, rot, always }], sel, mode }  (Teile platzieren)
  };

  // 3D-Vorschau: Cache je Datei, wird bei jeder Änderung geleert
  const preview = { cache: new Map(), lastKey: null, token: 0 };
  function previewChanged() { preview.cache.clear(); }

  const $ = (id) => document.getElementById(id);

  // ================================================================ Init / Öffnen

  function init() {
    document.querySelectorAll('[data-open]').forEach((b) => b.addEventListener('click', () => pickAndOpen(b.dataset.open, false)));
    $('vs-gta').addEventListener('click', () => gtaDialog(false));
    $('vs-add').addEventListener('click', () => addDialog());
    $('vs-close').addEventListener('click', closeAll);
    $('vs-export').addEventListener('click', exportDialog);

    // Drag & Drop: leer → öffnen, geladen → hinzufügen
    const view = $('view-vehicles');
    const dz = $('dropzone');
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); });
    view.addEventListener('dragleave', (e) => { if (e.target === dz || !view.contains(e.relatedTarget)) dz.classList.remove('over'); });
    view.addEventListener('drop', (e) => {
      e.preventDefault();
      dz.classList.remove('over');
      const paths = [...e.dataTransfer.files].map((f) => window.api.pathForFile(f)).filter(Boolean);
      if (paths.length) open(paths, !!S.model);
    });

    window.api.on('blender', onBlender);
    window.api.on('audio:updated', ({ name, note }) => {
      S.dirty = true;
      updateStatus();
      toast(`Sound „${name}“ wurde übernommen.${note ? ' ' + note : ''}`, note ? 'warn' : 'ok', 8000);
    });
    window.api.on('tex:updated', async ({ file, name }) => {
      S.dirty = true;
      delete S.texCache[file];
      previewChanged();
      toast(`Textur „${name}“ wurde übernommen.`);
      if (S.sel && (S.sel.file === file)) await render(true, name);
    });
  }

  function show() {
    renderAll();
  }

  async function pickAndOpen(kind, add) {
    const paths = await call('dialog:open', { kind });
    if (paths && paths.length) await open(paths, add);
  }

  function addDialog() {
    modal({
      title: 'Weitere Dateien hinzufügen',
      body: h('p.muted', 'Die Dateien werden zur aktuellen Auswahl hinzugefügt (z. B. Felgen oder ein zweites Fahrzeug).'),
      buttons: [
        { label: '🎮 Original aus GTA', onClick: () => { gtaDialog(true); } },
        { label: '🌐 Vom Server (SFTP/FTP)', onClick: () => Sftp.importTo(VehicleStudio, true) },
        { label: '📁 Ordner importieren', onClick: () => pickAndOpen('folder', true) },
        { label: '🗜 ZIP / RAR', onClick: () => pickAndOpen('archive', true) },
        { label: '📄 Dateien öffnen', primary: true, onClick: () => pickAndOpen('files', true) },
      ],
    });
  }

  const mayReplace = (add) => add || !S.model || !S.dirty || UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true });

  /**
   * Autopack auf dem Server: erst die Autos zeigen und dann nur die gewählten laden.
   * Ergebnis: 'fertig' (erledigt oder abgebrochen), 'alles' (ganzes Pack laden) oder null (kein Autopack: normal laden).
   */
  async function openServer(pick, add) {
    const p = await call('pack:scan', pick, { busyText: 'Pack auf dem Server wird gelesen …' });
    if (!p) return 'fertig';
    if (p.plain) return null;
    if (!await mayReplace(add)) { await call('pack:cancel'); return 'fertig'; }
    const had = new Set(p.loaded), size = (n) => Sftp.fmtSize(n);
    const keep = await PackPick.choose({
      add, words: {
        title: 'Welches Auto möchtest du laden?', one: 'ein Fahrzeug', many: 'Fahrzeuge', search: 'Name oder Spawn-Name suchen …', all: `Ganzes Pack laden (${size(p.bytes)})`,
        intro: `Auf dem Server liegen ${p.vehicles.length} Fahrzeuge in ${p.files.toLocaleString('de-DE')} Dateien. Geladen wird nur, was du anhakst. Beim Export kommt es wieder an seinen Platz im Pack.`,
      },
      groupLabel: 'Alle Resources',
      items: p.vehicles.map((v) => ({
        id: v.model, name: v.displayName, icon: '🚗', group: p.resources > 1 ? v.resource : null, loaded: had.has(v.model), canPeek: v.hasModel, bytes: v.size,
        sub: `Spawn-Name: ${v.model} · ${v.parts ? `${v.parts} Tuningteile · ` : ''}${size(v.size)}`,
      })),
      size: (l) => size(l.reduce((a, x) => a + x.bytes, 0)),
      peek: (x) => call('pack:peek', { model: x.id }, { busyText: `${x.name} wird für die Vorschau geladen …` }),
    });
    if (!keep) { await call('pack:cancel'); if (S.model) render(true); return 'fertig'; }
    if (keep === 'all') return 'alles';
    const r = await call('pack:take', { keep, add }, { busyText: 'Auswahl wird vom Server geladen …' });
    if (!r) { if (S.model) render(true); return 'fertig'; }
    opened(r, add, keep[0]);
    for (const n of r.notes || []) toast(n, 'warn', 12000);
    return 'fertig';
  }

  /** all = ganzes Pack ohne Nachfrage laden (die Auswahl gab es schon) */
  async function open(paths, add, all) {
    if (!all && !await mayReplace(add)) return;
    let r = await call('session:open', { paths, add, all }, { busyText: 'Dateien werden gelesen …' });
    if (!r) {
      if (!App.keys.loaded) toast('Tipp: Verschlüsselte dlc.rpf brauchen die GTA-Schlüssel. Bitte den GTA-V-Ordner in den Einstellungen angeben.', 'warn', 9000);
      return;
    }
    let first = null;
    if (r.choose) {
      const had = new Set(r.loaded);
      const keep = await PackPick.choose({
        add, words: { title: 'Was möchtest du laden?', one: 'ein Fahrzeug', many: 'Fahrzeuge', search: 'Name oder Spawn-Name suchen …' },
        items: r.vehicles.map((v) => ({
          id: v.model, name: v.displayName, icon: '🚗', sub: `Spawn-Name: ${v.model} · ${v.parts.length} Tuningteile · ${kb(v.size)}`, loaded: had.has(v.model),
          spec: v.file && !v.encrypted ? { file: `${r.dir}/${v.file}`, ytds: v.ytds.map((y) => `${r.dir}/${y}`) } : null,
        })),
      });
      if (!keep) { await call('pack:cancel'); if (S.model) render(true); return; }
      r = await call('session:take', { keep: keep === 'all' ? null : keep, add }, { busyText: keep === 'all' ? 'Pack wird geladen …' : 'Auswahl wird geladen …' });
      if (!r) return;
      if (keep !== 'all') first = keep[0];
    }
    opened(r, add, first);
    for (const n of r.notes || []) toast(n, 'warn', 12000);
  }

  /** Geladene Sitzung übernehmen. name = dieses Fahrzeug gleich zeigen. */
  function opened(r, add, name) {
    S.model = r.model; window.VehicleLamps.reset(); window.VehicleLogos.reset(); window.VehiclePaint.reset();
    S.texCache = {};
    if (!add) { S.dirty = false; S.open = new Set(); S.sel = null; }
    if (S.model.vehicles.length === 1) S.open.add(S.model.vehicles[0].model);
    if (name) { S.sel = { type: 'vehicle', vehicle: name }; S.open.add(name); }
    if (!S.sel) S.sel = S.model.vehicles.length ? { type: 'vehicle', vehicle: S.model.vehicles[0].model } : { type: 'overview' };
    for (const w of r.warnings || []) toast(w, 'warn', 7000);
    const n = S.model.vehicles.length;
    toast(n ? `${n} Fahrzeug${n > 1 ? 'e' : ''} geladen.` : 'Dateien geladen.');
    renderAll();
  }

  /** Original-Fahrzeug direkt aus GTA holen – als eigenes Fahrzeug (Kopie mit neuem Namen) oder um das Original zu ersetzen. */
  async function gtaDialog(add) {
    if (!add && S.model && S.dirty && !await UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true })) return;
    let r = await call('gtaVehicles:list', {}, { busyText: 'Fahrzeugliste wird geladen …' });
    if (!r) return;
    if (!r.built) r = await call('gtaVehicles:list', { build: true }, { busyText: 'GTA-Fahrzeuge werden eingelesen (einmalig, etwa 10–20 Sekunden) …' });
    if (!r || !r.vehicles) return;
    const all = r.vehicles;
    let pick = null;
    const search = h('input', { type: 'text', placeholder: 'Name, Marke oder Spawn-Name, z. B. Sultan, Karin, police …' });
    const group = h('select', h('option', { value: '' }, 'Alle Klassen'), [...new Set(all.map((v) => v.group).filter(Boolean))].sort((a, b) => a.localeCompare(b, 'de')).map((g) => h('option', { value: g }, g)));
    const list = h('div.gta-list'), side = h('div.gta-side');
    const nameIn = h('input', { type: 'text' }), dispIn = h('input', { type: 'text' });
    const partsCb = h('input', { type: 'checkbox', checked: true });
    nameIn.addEventListener('input', () => { const c = cleanName(nameIn.value); if (c !== nameIn.value) nameIn.value = c; });
    let own = true;
    const liveryText = (v) => (v.liveries ? `${v.liveries} Folien (Tuning)` : v.signs ? 'hat Folien' : null);
    const drawSide = () => {
      if (!pick) { side.replaceChildren(h('p.muted', 'Wähle links ein Fahrzeug aus.')); return; }
      const mode = (val, title, text) => h(`label.gta-mode${own === val ? '.on' : ''}`, h('input', { type: 'radio', name: 'gta-mode', checked: own === val || null, onchange: () => { own = val; drawSide(); } }), h('div', h('b', title), h('div.muted.small', text)));
      side.replaceChildren(h('h3', pick.name), h('p.muted.small', [pick.make, pick.group, `Spawn-Name ${pick.model}`].filter(Boolean).join(' · ')),
        mode(true, 'Eigenes Fahrzeug (empfohlen)', 'Kopie mit eigenem Spawn-Namen. Das Original bleibt im Spiel, wie es ist.'),
        mode(false, 'Original ersetzen', 'Alle Fahrzeuge dieses Modells auf deinem Server sehen dann so aus.'),
        ...(own ? [field('Spawn-Name', nameIn, 'Damit spawnst du das Auto. Nur Kleinbuchstaben, Zahlen und „_“.'), field('Anzeigename', dispIn, 'So heißt das Auto im Spiel.'),
          pick.parts ? h('label.check', partsCb, ` Tuningteile mitnehmen (${pick.parts} Teile${pick.liveries ? `, davon ${pick.liveries} Folien` : ''})`) : null].filter(Boolean)
          : [pick.liveries ? h('div.notice.warn', `Dieses Auto hat in GTA schon ${pick.liveries} Folien als Tuningteil. Eigene Folien dazu gehen nur als „Eigenes Fahrzeug“ mit Tuningteilen.`) : null].filter(Boolean)));
    };
    const draw = () => {
      const q = search.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
      const hit = all.filter((v) => (!group.value || v.group === group.value) && q.every((w) => `${v.name} ${v.make || ''} ${v.model}`.toLowerCase().includes(w)));
      list.replaceChildren(...hit.slice(0, 250).map((v) => h(`button.gta-row${pick === v ? '.on' : ''}`, {
        onclick: () => { pick = v; nameIn.value = cleanName(`${v.model}_custom`); dispIn.value = v.name; draw(); drawSide(); },
      }, h('div.grow', h('div.name', v.make ? `${v.make} ${v.name}` : v.name), h('div.muted.small', `${v.model} · ${v.group || '–'}`)), liveryText(v) ? h('span.pill', liveryText(v)) : null)),
      hit.length > 250 ? h('p.muted.small', `… und ${hit.length - 250} weitere. Suche genauer eingeben.`) : hit.length ? '' : h('p.muted', 'Nichts gefunden.'));
    };
    search.addEventListener('input', draw); group.addEventListener('change', draw);
    draw(); drawSide();
    modal({
      title: 'Original-Fahrzeug aus GTA', wide: true,
      body: h('div', h('div.row.gap-s', { style: { marginBottom: '10px' } }, h('div.grow', search), group), h('div.gta-pick', list, side)),
      buttons: [{ label: 'Abbrechen' }, {
        label: '🎮 Laden', primary: true,
        onClick: async () => {
          if (!pick) { toast('Bitte zuerst ein Fahrzeug auswählen.', 'warn'); return true; }
          if (own && !nameIn.value) { toast('Bitte einen Spawn-Namen eingeben.', 'warn'); return true; }
          const x = await call('gtaVehicles:load', { model: pick.model, newModel: own ? nameIn.value : '', displayName: own ? dispIn.value.trim() : '', parts: own && !!pick.parts && partsCb.checked, add }, { busyText: `${pick.name} wird aus GTA geholt …` });
          if (!x) return true;
          opened(x, add, x.name);
          S.dirty = true; updateStatus();
          for (const n of x.notes || []) toast(n, 'warn', 12000);
          return false;
        },
      }],
    });
    setTimeout(() => search.focus(), 50);
  }

  async function reanalyze() {
    const m = await call('session:analyze');
    if (m) S.model = m;
  }

  async function closeAll() {
    if (S.dirty) {
      const ok = await UI.confirm('Schließen?', 'Nicht exportierte Änderungen gehen verloren. Wirklich schließen?', 'Schließen', { danger: true });
      if (!ok) return;
    }
    await call('session:close');
    Object.assign(S, { model: null, sel: null, open: new Set(), texCache: {}, dirty: false });
    renderAll();
  }

  // ================================================================ Rendering

  function renderAll() {
    const loaded = !!S.model;
    $('vs-empty').classList.toggle('hidden', loaded);
    $('vs-main').classList.toggle('hidden', !loaded);
    $('vs-export').disabled = !loaded;
    if (!loaded) { $('vs-status-text').textContent = 'Öffne ein Fahrzeug, um zu beginnen.'; return; }
    $('vs-source').textContent = `Geöffnet: ${S.model.sources.join(', ') || '–'}`;
    const v = S.model.vehicles.length, p = S.model.vehicles.reduce((a, x) => a + x.parts.length, 0);
    $('vs-status-text').textContent = `${v} Fahrzeug${v === 1 ? '' : 'e'} · ${p} Tuningteile · ${S.model.isReplace ? 'Replace' : 'Addon'}${S.dirty ? ' · ● Änderungen nicht exportiert' : ''}`;
    renderTree();
    render();
  }

  function isSel(o) {
    const s = S.sel;
    return s && s.type === o.type && s.vehicle === o.vehicle && s.file === o.file;
  }

  function item(icon, label, selObj, { lock, title, extra } = {}) {
    return h(`div.tree-item${isSel(selObj) ? '.active' : ''}`, {
      title: title || label,
      onclick: () => select(selObj),
    }, h('span.ico', icon), h('span.name', label), extra || null, lock ? h('span.lock', { title: 'verschlüsselt' }, '🔒') : null);
  }

  function select(o) {
    S.sel = o;
    renderTree();
    render();
  }

  function renderTree() {
    const tree = $('vs-tree');
    tree.innerHTML = '';
    tree.append(item('📋', 'Übersicht', { type: 'overview' }));
    if (S.model.soundOnly || (!S.model.vehicles.length && S.model.audioFiles)) tree.append(item('🔊', 'Sound-Pack', { type: 'sound', vehicle: null, file: 'sound:' }));

    for (const v of S.model.vehicles) {
      const isOpen = S.open.has(v.model);
      const title = h(`div.tree-title${isOpen ? '.open' : ''}${isSel({ type: 'vehicle', vehicle: v.model }) ? '.active' : ''}`, {
        onclick: () => {
          if (isSel({ type: 'vehicle', vehicle: v.model })) { isOpen ? S.open.delete(v.model) : S.open.add(v.model); }
          else S.open.add(v.model);
          select({ type: 'vehicle', vehicle: v.model });
        },
        title: v.model,
      }, h('span.chev', '▶'), h('span', '🚗'), h('span.name', v.displayName));
      const group = h('div.tree-group', title);
      if (isOpen) {
        const sub = h('div.tree-sub');
        sub.append(h('div.tree-label', 'Modell'));
        if (v.file) sub.append(item('🚙', `Karosserie (${base(v.file)})`, { type: 'model', vehicle: v.model, file: v.file }, { lock: v.encrypted }));
        const wheels = v.parts.filter((p) => p.category === 'Felgen');
        const parts = v.parts.filter((p) => p.category !== 'Felgen');
        if (parts.length) {
          sub.append(h('div.tree-label', `Tuningteile (${parts.length})`));
          for (const p of parts.sort((a, b) => a.category.localeCompare(b.category) || a.name.localeCompare(b.name))) {
            sub.append(item('🔧', `${p.category}: ${p.name}`, { type: 'model', vehicle: v.model, file: p.file }, { lock: p.encrypted, title: `${p.name}${p.label ? ' – ' + p.label : ''}` }));
          }
        }
        if (wheels.length) {
          sub.append(h('div.tree-label', `Felgen (${wheels.length})`));
          for (const p of wheels) sub.append(item('⭕', p.name, { type: 'model', vehicle: v.model, file: p.file }, { lock: p.encrypted }));
        }
        if (v.file && !v.encrypted) {
          sub.append(item('🔧', 'Tuning-Menü', { type: 'tuning', vehicle: v.model, file: 'tuning:' + v.model }));
          sub.append(h('div.tree-label', 'Licht & Punkte'));
          sub.append(item('💡', 'Scheinwerfer & Lichter', { type: 'lamps', vehicle: v.model, file: 'lamps:' + v.model }));
          sub.append(h('div.tree-label', 'Aussehen'));
          sub.append(item('🎨', 'Lackierbar machen', { type: 'paintwork', vehicle: v.model, file: 'paintwork:' + v.model }));
          sub.append(item('🧽', 'Logos entfernen', { type: 'logos', vehicle: v.model, file: 'logos:' + v.model }));
          sub.append(h('div.tree-label', 'Einsatzfahrzeug'));
          sub.append(item('🚨', 'Blaulicht & Extras', { type: 'equip', vehicle: v.model, file: 'equip:' + v.model }));
        }
        sub.append(h('div.tree-label', 'Sound'));
        sub.append(item('🔊', `Motorsound${S.model.audioFiles ? '' : ' (Standard)'}`, { type: 'sound', vehicle: v.model, file: `sound:${v.model}` }));
        if (v.file && !v.encrypted) {
          sub.append(h('div.tree-label', 'Folierungen'));
          sub.append(item('🖌', 'Folierungen (Livery)', { type: 'livery', vehicle: v.model, file: `livery:${v.model}` }));
        }
        const ytds = [...v.ytds, ...v.parts.filter((p) => p.ytd).map((p) => p.ytd)];
        if (ytds.length) {
          sub.append(h('div.tree-label', 'Texturen'));
          for (const y of ytds) sub.append(item('🎨', base(y), { type: 'ytd', vehicle: v.model, file: y }));
        }
        group.append(sub);
      }
      tree.append(group);
    }

    const others = [...S.model.unassignedModels.map((p) => ({ file: p.file, encrypted: p.encrypted, part: p })), ...S.model.otherFiles];
    if (others.length) {
      tree.append(h('div.tree-label', 'Weitere Dateien'));
      for (const o of others) {
        const f = o.file;
        if (f.endsWith('.ytd')) tree.append(item('🎨', base(f), { type: 'ytd', file: f }, { lock: o.encrypted }));
        else if (f.endsWith('.yft')) tree.append(item('🔧', base(f), { type: 'model', file: f }, { lock: o.encrypted }));
        else tree.append(item('📄', base(f), { type: 'other', file: f }));
      }
    }
    if (S.model.dataFiles.length) {
      tree.append(h('div.tree-label', 'Meta-Dateien'));
      tree.append(item('📝', `${S.model.dataFiles.length} Dateien`, { type: 'meta' }));
    }
  }

  const vehicleOf = (m) => S.model.vehicles.find((v) => v.model === m);
  function findModel(file) {
    for (const v of S.model.vehicles) {
      if (v.file === file) return { vehicle: v, part: null, name: v.model, encrypted: v.encrypted, hiFile: v.hiFile, size: v.size, label: 'Karosserie' };
      const p = v.parts.find((x) => x.file === file);
      if (p) return { vehicle: v, part: p, name: p.name, encrypted: p.encrypted, hiFile: p.hiFile, size: p.size, label: p.category };
    }
    const u = S.model.unassignedModels.find((x) => x.file === file);
    if (u) return { vehicle: null, part: u, name: u.name, encrypted: u.encrypted, hiFile: u.hiFile, size: u.size, label: u.category };
    const o = S.model.otherFiles.find((x) => x.file === file);
    return { vehicle: null, part: null, name: base(file).replace(/\.yft$/, ''), encrypted: o && o.encrypted, size: o && o.size, label: 'Modell' };
  }

  let renderNo = 0;
  async function render(keepScroll = false, flashName = null) {
    const c = $('vs-content'), my = ++renderNo;
    const scroll = c.scrollTop;
    const s = S.sel || { type: 'overview' };
    c.innerHTML = '';
    let view;
    if (s.type === 'overview') view = viewOverview();
    else if (s.type === 'vehicle') view = viewVehicle(vehicleOf(s.vehicle));
    else if (s.type === 'model') view = await viewModel(s);
    else if (s.type === 'ytd') view = await viewYtd(s.file, flashName);
    else if (s.type === 'meta') view = viewMeta();
    else if (s.type === 'livery') view = await viewLivery(vehicleOf(s.vehicle));
    else if (s.type === 'equip') view = await viewEquip(vehicleOf(s.vehicle));
    else if (s.type === 'logos') view = await window.VehicleLogos.view(vehicleOf(s.vehicle), logoCtx);
    else if (s.type === 'paintwork') view = await window.VehiclePaint.view(vehicleOf(s.vehicle), paintCtx);
    else if (s.type === 'tuning') view = await window.VehicleTuning.view(vehicleOf(s.vehicle), tuningCtx);
    else if (s.type === 'lamps') view = await window.VehicleLamps.view(vehicleOf(s.vehicle), lampCtx);
    else if (s.type === 'sound') view = await viewSound(s.vehicle ? vehicleOf(s.vehicle) : null);
    else view = viewOther(s.file);
    if (my !== renderNo) return;      // inzwischen wurde schon neu aufgebaut
    c.replaceChildren(view);
    if (keepScroll) c.scrollTop = scroll;
    const vEl = c.querySelector('.viewer');
    if (vEl && vEl._spec) attachViewer(vEl);
    else if (vEl && vEl._scene) vEl._scene(vEl);
  }

  function warningsBox(list) {
    if (!list || !list.length) return null;
    return h('div.notice.warn', h('b', 'Hinweise'), h('ul', list.map((w) => h('li', w))));
  }

  // ---------------------------------------------------------------- Übersicht

  function viewOverview() {
    const m = S.model;
    return h('div',
      h('div.content-head', h('div.title-block', h('h1', 'Übersicht'), h('div.subtitle', `Quelle: ${m.sources.join(', ')}`))),
      warningsBox(m.warnings),
      m.isReplace ? h('div.notice.info', 'Keine vehicles.meta gefunden – das ist ein Replace: die Fahrzeuge ersetzen gleichnamige GTA-Fahrzeuge. Öffne ein Fahrzeug und klicke „In Addon umwandeln“, um daraus ein eigenes Fahrzeug zu machen.') : null,
      m.soundOnly ? h('div.notice.info', h('b', 'Das ist ein reiner Sound-Pack (Motorsound) ohne Fahrzeug. '),
        'Du kannst ihn anhören, bearbeiten und als eigene FiveM-Resource exportieren. ',
        h('button.btn.small', { onclick: () => select({ type: 'sound', vehicle: null, file: 'sound:' }) }, '🔊 Sounds öffnen')) : null,
      h('div.section',
        h('div.section-head', h('h3', 'Fahrzeuge')),
        m.vehicles.length
          ? h('div.list', m.vehicles.map((v) => h('div.list-row',
            h('span', '🚗'),
            h('div.grow', h('div.name', v.displayName), h('div.muted.small', `Spawn-Name: ${v.model} · ${v.parts.length} Tuningteile · ${kb(v.size)}`)),
            v.encrypted ? h('span.pill.yellow', 'verschlüsselt') : null,
            h('button.btn.small', { onclick: () => { S.open.add(v.model); select({ type: 'vehicle', vehicle: v.model }); } }, 'Öffnen'))))
          : h('p.muted', 'Keine Fahrzeuge erkannt. Einzelne Dateien findest du links unter „Weitere Dateien“.')),
      h('div.actions',
        action('📦', 'Als FiveM-Resource exportieren', 'Fertiges Script für deinen Server', exportDialog)));
  }

  function lodStages(v) {
    const all = S.model.vehicles.filter((x) => x.file && !x.encrypted);
    Lods.open({
      items: all.map((x) => ({ label: x.label || x.model, file: x.file, ytds: x.ytds, kind: 'car' })), index: all.indexOf(v),
      lighten: all.some((x) => x.hiFile) ? 'Auch die Stufe „Nah“ erleichtern (nur bei Autos mit _hi-Datei, die zeigt GTA direkt davor)' : null,
      onClose: (did) => { if (did) S.dirty = true; render(true); },
    });
  }

  function action(icon, title, text, onClick, disabled) {
    return h('button.action', { onclick: onClick, disabled: disabled || null },
      h('span.a-ico', icon), h('span', h('div.a-title', title), h('div.a-text', text)));
  }

  // ---------------------------------------------------------------- Fahrzeug

  function viewVehicle(v) {
    if (!v) return h('p', 'Fahrzeug nicht gefunden.');
    const card = (k, val) => h('div.card', h('div.k', k), h('div.v', val || '–'));
    const warn = [];
    if (v.encrypted) warn.push('Das Modell ist verschlüsselt (FiveM-Escrow). Es kann exportiert, aber nicht bearbeitet werden.');
    if (!v.file) warn.push(`Die Modelldatei ${v.model}.yft fehlt.`);
    if (!v.ytds.length) warn.push(`Keine Texturdatei (${v.txdName || v.model}.ytd) gefunden.`);
    const bState = S.blender[v.model];
    return h('div',
      h('div.content-head', h('div.title-block', h('h1', v.displayName), h('div.subtitle', `Spawn-Name: `, h('code', v.model)))),
      warningsBox(warn),
      viewerPanel(v.encrypted || !v.file ? null : carSpec(v)),
      v.encrypted || !v.file ? null : mountPanel(v),
      bState === 'open' ? h('div.notice.info', 'Die Karosserie ist in Blender geöffnet. Klicke dort in der Seitenleiste (Taste N) unter „GTA Tool“ auf „Speichern & zurück zum GTA Tool“. Geänderte Texturen kommen mit.') : null,
      !v.hasMeta ? h('div.notice.warn',
        h('b', 'Replace-Fahrzeug: '), `Ersetzt im Spiel das GTA-Fahrzeug „${v.model}“. `,
        'Mit „In Addon umwandeln“ wird daraus ein eigenes Fahrzeug mit neuem Spawn-Namen – das Original bleibt im Spiel erhalten.') : null,
      h('div.actions',
        action('🎨', 'Live-Editor', 'Bilder, Logos & Texte direkt auf das 3D-Auto ziehen', () => liveCar(v), !v.file || v.encrypted),
        !v.hasMeta
          ? action('🔁', 'In Addon umwandeln', 'Eigener Spawn-Name, Anzeigename, Marke', () => convertDialog(v))
          : action('✏', 'Namen ändern', 'Spawn-Name, Anzeigename, Marke', () => renameDialog(v)),
        action('🧊', 'Karosserie in Blender bearbeiten', 'Optional: freies Modellieren mit Blender + Sollumz', () => blender(v.model, v.ytds), !v.file || v.encrypted || bState === 'open'),
        action('🖼', 'Texturen bearbeiten', v.ytds.length ? base(v.ytds[0]) : 'keine Texturdatei', () => select({ type: 'ytd', vehicle: v.model, file: v.ytds[0] }), !v.ytds.length),
        action('💡', 'Scheinwerfer & Lichter', 'Lichtkegel, Auspuff, Neon und Sitze richtig setzen', () => select({ type: 'lamps', vehicle: v.model, file: 'lamps:' + v.model }), !v.file || v.encrypted),
        action('🎨', 'Lackierbar machen', 'Autos ohne Lack umstellen, damit sie jede Farbe annehmen', () => select({ type: 'paintwork', vehicle: v.model, file: 'paintwork:' + v.model }), !v.file || v.encrypted),
        action('🧽', 'Logos entfernen', 'Embleme und Schriftzüge automatisch finden und löschen', () => select({ type: 'logos', vehicle: v.model, file: 'logos:' + v.model }), !v.file || v.encrypted),
        action('🔧', 'Tuning-Menü', 'Eigene Teile einbauen, Teile benennen und sortieren', () => select({ type: 'tuning', vehicle: v.model, file: 'tuning:' + v.model }), !v.file || v.encrypted),
        action('🪜', 'Detailstufen', 'Einfachere Fassungen für die Entfernung erzeugen', () => lodStages(v), !v.file || v.encrypted),
        action('🚨', 'Blaulicht & Extras', 'Polizei, Rettung, Feuerwehr · Extras an/aus', () => select({ type: 'equip', vehicle: v.model, file: 'equip:' + v.model }), !v.file || v.encrypted),
        action('📦', 'Als FiveM-Resource exportieren', 'Fertiges Script für deinen Server', exportDialog)),
      h('div.cards',
        card('Spawn-Name', v.model), card('Marke', v.make), card('Handling', v.handlingId),
        card('Typ', (v.type || '').replace('VEHICLE_TYPE_', '')), card('Modellgröße', kb(v.size)),
        card('Tuningteile', String(v.parts.length))),
      v.parts.length ? h('div.section',
        h('div.section-head', h('h3', 'Tuningteile & Felgen')),
        h('div.list', v.parts.slice().sort((a, b) => a.category.localeCompare(b.category)).map((p) => h('div.list-row',
          h('span', p.category === 'Felgen' ? '⭕' : '🔧'),
          h('div.grow', h('div.name', p.name), h('div.muted.small', `${p.category}${p.label ? ' · ' + p.label : ''} · ${kb(p.size)}`)),
          p.encrypted ? h('span.pill.yellow', 'verschlüsselt') : null,
          S.blender[p.name] === 'open' ? h('span.pill.green', 'in Blender') : null,
          h('button.btn.small', { onclick: () => select({ type: 'model', vehicle: v.model, file: p.file }) }, 'Details'),
          h('button.btn.small', { disabled: p.encrypted || S.blender[p.name] === 'open' || null, onclick: () => blender(p.name, [...v.ytds, ...(p.ytd ? [p.ytd] : [])]) }, 'In Blender'))))) : null);
  }

  // ---------------------------------------------------------------- Modell (yft)

  async function viewModel(s) {
    const info = findModel(s.file);
    const v = info.vehicle;
    const ytds = [...(v ? v.ytds : []), ...(info.part && info.part.ytd ? [info.part.ytd] : [])];
    const bState = S.blender[info.name];
    const wrap = h('div',
      h('div.content-head', h('div.title-block', h('h1', info.name), h('div.subtitle', `${info.label}${v ? ' · ' + v.displayName : ''}`))),
      info.encrypted ? h('div.notice.warn', 'Diese Datei ist verschlüsselt (FiveM-Escrow) und kann nicht bearbeitet werden.') : null,
      viewerPanel(info.encrypted ? null : (v && info.part && v.file && !v.encrypted
        ? { main: { file: v.hiFile || v.file, ytds: v.ytds }, overlay: { file: info.hiFile || s.file, ytds, attach: v.file, bone: info.part.bone || 'chassis', livery: liveryFor(v) }, ghost: true }
        : { main: { file: info.hiFile || s.file, ytds } })),
      bState === 'open' ? h('div.notice.info', 'In Blender geöffnet. Nach dem Bearbeiten in Blender rechts in der Seitenleiste (Taste N) → „GTA Tool“ → „Speichern & zurück zum GTA Tool“ klicken. Das Modell und geänderte Texturen werden dann automatisch übernommen.') : null,
      h('div.actions',
        action('🎨', 'Live-Editor', 'Bilder, Logos & Texte direkt auf das 3D-Modell ziehen', () => livePart(info, s.file, ytds, v), info.encrypted),
        action('🧊', 'In Blender bearbeiten', 'Bearbeiten und direkt zurück importieren', () => blender(info.name, ytds), info.encrypted || bState === 'open'),
        action('💾', 'Datei exportieren', `${base(s.file)} speichern`, async () => {
          const r = await call('file:export', { file: s.file });
          if (r) toast(`Gespeichert: ${r.file}`);
        }),
        action('♻', 'Datei ersetzen', 'Durch eine andere .yft ersetzen', async () => {
          const p = await call('dialog:open', { kind: 'yft' });
          if (!p || !p[0]) return;
          const r = await call('file:replace', { file: s.file, source: p[0] }, { busyText: 'Datei wird ersetzt …' });
          if (r) { S.dirty = true; previewChanged(); toast(`${base(s.file)} wurde ersetzt.`); await reanalyze(); renderAll(); }
        })),
      h('div.cards',
        h('div.card', h('div.k', 'Datei'), h('div.v', base(s.file))),
        h('div.card', h('div.k', 'Größe'), h('div.v', kb(info.size))),
        h('div.card', h('div.k', 'Hohe Detailstufe (_hi)'), h('div.v', info.hiFile ? 'vorhanden' : 'nein')),
        ytds.length ? h('div.card', h('div.k', 'Texturdateien'), h('div.v', ytds.map(base).join(', '))) : null));
    if (!info.encrypted) {
      const sec = h('div.section', h('div.section-head', h('h3', 'Eingebettete Texturen')), h('p.muted', 'Wird geladen …'));
      wrap.append(sec);
      const list = await loadTextures(s.file);
      sec.lastChild.remove();
      if (list && list.textures.length) sec.append(textureGrid(s.file, list));
      else sec.append(h('p.muted', 'Dieses Modell hat keine eingebetteten Texturen – die Texturen liegen in der .ytd.'));
    }
    return wrap;
  }

  // ---------------------------------------------------------------- Texturdatei (ytd)

  async function viewYtd(file, flashName) {
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', base(file)), h('div.subtitle', 'Texturdatei'))));
    const owner = S.sel && S.sel.vehicle ? vehicleOf(S.sel.vehicle) : null;
    if (owner && owner.file && !owner.encrypted) wrap.append(viewerPanel(carSpec(owner), true));
    const list = await loadTextures(file);
    if (!list) { wrap.append(h('div.notice.err', 'Die Texturdatei konnte nicht gelesen werden.')); return wrap; }
    wrap.append(h('div.notice.info',
      h('b', 'So bearbeitest du Texturen: '),
      '„Ersetzen“ öffnet die Textur direkt in Paint.NET – bearbeiten oder neues Bild einfügen, speichern (Strg+S), fertig: das Tool übernimmt sie automatisch. ',
      '„Datei …“ ersetzt sie durch eine fertige Bilddatei. Format und Mipmaps werden automatisch erzeugt.'));
    wrap.append(textureGrid(file, list, flashName));
    return wrap;
  }

  async function loadTextures(file, force) {
    if (!force && S.texCache[file]) return S.texCache[file];
    const r = await call('tex:list', { file });
    if (r) S.texCache[file] = r;
    return r;
  }

  function textureGrid(file, list, flashName) {
    const selected = new Set();
    const grid = h('div.tex-grid');
    const count = h('span.muted.small', '');
    const updateCount = () => {
      count.textContent = selected.size ? `${selected.size} ausgewählt` : `${list.textures.length} Texturen`;
      delBtn.disabled = !selected.size;
    };

    const refresh = async (name) => {
      delete S.texCache[file];
      previewChanged();
      S.dirty = true;
      await render(true, name);
      updateStatus();
    };

    const exportSel = async (format) => {
      const names = selected.size ? [...selected] : [];
      const r = await call('tex:export', { file, names, format }, { busyText: 'Texturen werden exportiert …' });
      if (r) {
        toast(`${r.files.length} Textur(en) exportiert.`);
        for (const w of r.warnings) toast(w, 'warn');
        call('shell:open', { target: r.outDir });
      }
    };
    const importTex = async () => {
      const imgs = await call('dialog:open', { kind: 'images' });
      if (!imgs || !imgs.length) return;
      const r = await call('tex:add', { file, images: imgs }, { busyText: 'Texturen werden importiert …' });
      if (r) { toast(`${r.added.length} Textur(en) importiert: ${r.added.join(', ')}. Gleichnamige wurden ersetzt.`); await refresh(); }
    };
    const delBtn = h('button.btn.danger', {
      disabled: true,
      onclick: async () => {
        if (await UI.deleteTextures(file, [...selected])) await refresh();
      },
    }, '🗑 Löschen');

    const toolbar = h('div.tex-toolbar',
      h('button.btn', { onclick: () => exportSel('png') }, '⬇ Exportieren (PNG)'),
      h('button.btn', { onclick: () => exportSel('dds') }, '⬇ Exportieren (DDS)'),
      h('button.btn', { onclick: importTex }, '⬆ Textur importieren'),
      delBtn,
      h('div.spacer'),
      count);

    for (const t of list.textures) {
      const check = h('input.tex-check', { type: 'checkbox', title: 'Auswählen' });
      const card = h(`div.tex${flashName && flashName === t.name ? '.flash' : ''}`,
        check,
        h('div.tex-img', { onclick: () => previewModal(file, t, refresh) }, t.thumb ? h('img', { src: t.thumb, loading: 'lazy' }) : h('span.muted.small', 'keine Vorschau')),
        h('div.tex-info',
          h('div.tex-name', { title: t.name }, t.name),
          h('div.tex-meta', `${t.width}×${t.height} · ${t.format} · ${t.mips} Mips`)),
        h('div.tex-btns',
          h('button.btn', { title: 'In Paint.NET öffnen – speichern ersetzt die Textur automatisch', onclick: () => editTex(file, t.name) }, 'Ersetzen'),
          h('button.btn', { title: 'Durch eine Bilddatei ersetzen (PNG, JPG, DDS …)', onclick: () => replaceTex(file, t.name, refresh) }, 'Datei …'),
          UI.isMapName(t.name) ? null : h('button.btn', {
            title: 'Farbtextur, Normal-, Occlusion-, Specular-, Roughness-, Metallic-, Displacement- oder Opacity-Map einbauen',
            onclick: async () => { const r = await UI.mapsDialog({ file, name: t.name, scope: modelsUsing(file) }); if (r) { S.texCache = {}; await refresh(t.name); } },
          }, '🧱 Maps …'),
          h('button.btn.danger', {
            title: 'Diese Textur löschen',
            disabled: (!list.embedded && list.textures.length < 2) || null,
            onclick: async () => { if (await UI.deleteTextures(file, t.name)) await refresh(); },
          }, '🗑')));
      check.addEventListener('change', () => {
        if (check.checked) selected.add(t.name); else selected.delete(t.name);
        card.classList.toggle('selected', check.checked);
        updateCount();
      });
      grid.append(card);
    }
    updateCount();
    return h('div', toolbar, grid);
  }

  /** Modelle, die diese Texturdatei benutzen (Fahrzeug, Hochdetail, Tuningteile) – nur deren Materialien bekommen neue Maps. */
  function modelsUsing(file) {
    const res = new Set();
    for (const v of (S.model && S.model.vehicles) || []) {
      const own = v.ytds.includes(file);
      if (own) { res.add(v.file); res.add(v.hiFile); }
      for (const p of v.parts) if (own || p.ytd === file) { res.add(p.file); res.add(p.hiFile); }
    }
    return [...res].filter(Boolean);
  }

  async function editTex(file, name) {
    const r = await call('tex:edit', { file, name }, { busyText: 'Textur wird im Bildprogramm geöffnet …' });
    if (r) toast(`„${name}“ ist in Paint.NET geöffnet. Einfach speichern (Strg+S) – das Tool übernimmt die Änderung automatisch.`, 'info', 9000);
  }

  async function replaceTex(file, name, refresh) {
    const p = await call('dialog:open', { kind: 'image' });
    if (!p || !p[0]) return;
    const r = await call('tex:replace', { file, name, image: p[0] }, { busyText: `${name} wird ersetzt …` });
    if (r) { toast(`„${name}“ ersetzt (${r.width}×${r.height}, ${r.format}).`); await refresh(name); }
  }

  async function previewModal(file, t, refresh) {
    const img = h('img', { src: t.thumb || '' });
    const m = modal({
      title: t.name,
      wide: true,
      body: h('div',
        h('div.preview-big', img),
        h('p.muted', { style: { marginTop: '10px' } }, `${t.width}×${t.height} · ${t.format} · ${t.mips} Mipmaps · ${t.sizeKb} KB`)),
      buttons: [
        { label: '⬇ Exportieren', onClick: async () => { const r = await call('tex:export', { file, names: [t.name], format: 'png' }, { busyText: 'Wird exportiert …' }); if (r) toast(`Exportiert nach ${r.outDir}`); return true; } },
        { label: 'Aus Datei ersetzen', onClick: async (close) => { close(); await replaceTex(file, t.name, refresh); } },
        { label: 'Ersetzen in Paint.NET', primary: true, onClick: async () => { await editTex(file, t.name); } },
      ],
    });
    const r = await call('tex:preview', { file, name: t.name }, { quiet: true });
    if (r && r.image && document.body.contains(m.box)) img.src = r.image;
  }

  // ---------------------------------------------------------------- Folierungen (Livery)

  const LIVERY_PART = 'Lackierung (Livery)';

  async function viewLivery(v) {
    if (!v) return h('p', 'Fahrzeug nicht gefunden.');
    const wrap = h('div',
      h('div.content-head', h('div.title-block', h('h1', 'Folierungen'), h('div.subtitle', v.displayName))));
    const info = await call('livery:info', { yft: v.file, ytds: v.ytds, model: v.model });
    if (!info) return wrap;
    const tuning = info.state === 'tuning';
    const list = info.liveries.filter((l) => !tuning || l.kind === 'tuning');
    const signs = list.filter((l) => l.kind === 'sign');
    const liveryMods = v.parts.filter((p) => p.category === LIVERY_PART && !list.some((l) => l.part === p.name));
    const base = info.bases[0];
    const target = signs.length ? signs[0].ytd : info.targetYtd;
    // Vorlage/neue Folie: mindestens 2048 px (Platzhalter-Folien sind oft winzig)
    const size = Math.max(2048, ...list.map((l) => Math.max(l.width, l.height)));
    const modelFile = v.hiFile || v.file;
    const refreshAll = async () => { previewChanged(); S.texCache = {}; S.dirty = true; updateStatus(); await render(true); };
    const mounted = S.mounted[v.model] || (S.mounted[v.model] = {});
    const id = (l) => l.part || l.name;
    const title = (l) => l.label || `Folie ${l.number}`;

    if (info.state === 'none' || info.state === 'fixed') {
      const modeSel = h('select',
        h('option', { value: 'auto' }, 'Automatisch (empfohlen)'),
        h('option', { value: 'neu' }, 'Immer neu: links, rechts, oben, vorne, hinten'));
      wrap.append(h('div.notice.info',
        h('b', info.state === 'fixed' ? 'Dieses Fahrzeug hat einen festen Aufdruck, aber keine auswählbaren Folien. ' : 'Dieses Fahrzeug hat noch keinen Platz für Folien. '),
        'Das Tool kann ihn anlegen: Der Lack wird so umgestellt, dass GTA eine Folie darüberlegt, und das Auto bekommt eine übersichtliche Aufteilung zum Bemalen. ',
        info.state === 'fixed' ? 'Der bisherige Aufdruck kommt auf Folie 1, damit nichts verloren geht. ' : '',
        'Danach kannst du bis zu 30 Folien anlegen, die man im Spiel auswählen kann.'),
      h('div.row.gap-s.wrap', { style: { margin: '10px 0' } },
        h('button.btn.primary', { onclick: async () => { if (await makeSlot(v, modeSel.value)) await render(true); } }, '🎨 Folien-Platz anlegen'),
        info.state === 'fixed' ? h('button.btn', { title: 'Folie 1 = bisheriger Aufdruck, Folie 2 = ohne Folie', onclick: async () => { if (await makeSlot(v, modeSel.value)) await driveBlank(vehicleOf(v.model) || v); } }, '🚗 Ohne Folie fahren') : null,
        h('label.row.gap-s', h('span.muted.small', 'Aufteilung:'), modeSel)));
      wrap.append(viewerPanel(carSpec(v)));
    } else if (info.state === 'nopaint') {
      wrap.append(h('div.notice.warn', h('b', 'Dieses Auto hat noch keinen Lack. '), 'Deshalb nimmt es keine Farbe an und Folien halten nicht. Mit „Lackierbar machen“ behebst du beides: Danach hat es Folie 1 = Aussehen wie jetzt und Folie 2 = ohne Folie.'),
        h('div.actions', action('🎨', 'Lackierbar machen', 'Auto auf echten Lack umstellen', () => select({ type: 'paintwork', vehicle: v.model, file: 'paintwork:' + v.model })), action('🎨', 'Live-Editor', 'Logos & Bilder direkt auf das 3D-Modell ziehen', () => liveCar(v))), viewerPanel(carSpec(v)));
    } else {
      wrap.append(h('div.notice.info',
        h('b', 'So funktionieren Folien: '),
        tuning ? 'Dieses Auto bringt seine Folien als Tuningteile mit – im Spiel wählst du sie in der Werkstatt unter „Lackierung“. Neue Folien trägt das Tool automatisch in das Tuning-Kit ein. '
          : `Jede Folie ist eine Textur ${base}_1, ${base}_2 … in der Fahrzeug-Texturdatei. Im Spiel wählst du die Folie im Tuning-Menü oder per Script (SetVehicleLivery). `,
        'Durchsichtige Stellen zeigen die Lackfarbe. ',
        'Für eigene Folien zuerst die UV-Vorlage öffnen – sie zeigt, wo welche Stelle des Autos auf dem Bild liegt: ',
        h('span.uv-legend', [['#4696ff', 'links'], ['#fa6455', 'rechts'], ['#69d76e', 'oben'], ['#fad23c', 'vorne'], ['#c373f5', 'hinten']].map(([c, t]) => h('span', h('i', { style: { background: c } }), t)))));
      if (!tuning && info.flag === false) {
        wrap.append(h('div.notice.warn', h('b', 'Die Folien sind im Spiel noch nicht auswählbar. '), 'In der vehicles.meta fehlt das Kennzeichen FLAG_HAS_LIVERY. ',
          h('button.btn.small', { onclick: async () => {
            if (!await call('livery:enableFlag', { model: v.model })) return;
            toast('✓ Folien sind jetzt im Spiel auswählbar.'); S.dirty = true; await reanalyze(); updateStatus(); await render(true);
          } }, 'Jetzt freischalten')));
      }

      // 3D mit Folienauswahl
      if (tuning) {
        if (mounted[LIVERY_PART] && !list.some((l) => l.part === mounted[LIVERY_PART])) delete mounted[LIVERY_PART];
      } else if (S.liveryFor !== v.model || S.liveryShown === undefined || (S.liveryShown && S.liveryShown !== '-' && !list.find((l) => l.name === S.liveryShown))) {
        // erste Folie mit Inhalt zeigen (leere Platzhalter überspringen)
        const firstReal = list.find((l) => !l.empty) || list[0];
        S.liveryShown = firstReal ? firstReal.name : '-';
        S.liveryFor = v.model;
      }
      const current = tuning ? mounted[LIVERY_PART] || '-' : S.liveryShown;
      const setShown = (x) => { if (!tuning) { S.liveryFor = v.model; S.liveryShown = x; } else if (x === '-') delete mounted[LIVERY_PART]; else mounted[LIVERY_PART] = x; };
      const show = (x) => { setShown(x); render(true); };
      wrap.append(h('div.livery-chooser',
        h('span.muted.small', 'In 3D zeigen:'),
        h(`button.btn.small${current === '-' ? '.primary' : ''}`, { onclick: () => show('-') }, 'Ohne Folie'),
        list.filter((l, i) => list.findIndex((x) => id(x) === id(l)) === i).map((l) => h(`button.btn.small${current === id(l) ? '.primary' : ''}`, { onclick: () => show(id(l)) }, `${title(l)}${l.empty ? ' (leer)' : ''}`))));
      wrap.append(viewerPanel(carSpec(v)));
      wrap.append(blankBox(v, info, list, tuning));
      wrap.append(mountPanel(v));

      const full = !tuning && signs.length >= info.max;
      /** Neue Tuning-Folie: Name abfragen, anlegen, in 3D zeigen. */
      const addTuning = (image, copy) => new Promise((done) => {
        const nameIn = h('input', { type: 'text', value: copy ? `${title(copy)} (Kopie)` : `Eigene Folie ${list.length + 1}`, maxlength: 40 });
        let made = null;
        modal({
          title: copy ? 'Folie kopieren' : 'Neue Folie', onClose: () => done(made),
          body: field('Name der Folie', nameIn, 'So heißt die Folie im Spiel in der Werkstatt.'),
          buttons: [{ label: 'Abbrechen' }, { label: 'Anlegen', primary: true, onClick: async () => {
            made = await call('livery:addTuning', { model: v.model, image: image || '', copy: copy ? copy.part : '', label: nameIn.value.trim(), size }, { busyText: 'Neue Folie wird angelegt …' });
            return !made;
          } }],
        });
        setTimeout(() => { nameIn.focus(); nameIn.select(); }, 50);
      });
      const added = async (r) => { setShown(r.name); await reanalyze(); renderTree(); await refreshAll(); };

      wrap.append(h('div.actions',
        action('🎨', 'Live-Editor', 'Logos & Bilder direkt auf das 3D-Auto ziehen', () => liveCar(v)),
        action('➕', 'Neue Folie erstellen', full ? `Mehr als ${info.max} Folien kann GTA nicht auswählen` : 'Leere Folie anlegen und in Paint.NET öffnen', async () => {
          const r = tuning ? await addTuning() : await call('livery:create', { ytd: target, base, size }, { busyText: 'Neue Folie wird angelegt …' });
          if (!r) return;
          if (tuning) await added(r); else { setShown(r.name); await refreshAll(); }
          await call('livery:template', { yft: modelFile, size, mode: 'edit' }, { busyText: 'UV-Vorlage wird erstellt …' });
          await call('tex:edit', { file: tuning ? r.file : target, name: r.name });
          liveryHelp(r.name);
        }, full),
        action('⬆', 'Folie importieren', 'Fertiges Bild (PNG, JPG, DDS) als neue Folie', async () => {
          const imgs = await call('dialog:open', { kind: 'images' });
          if (!imgs || !imgs.length) return;
          if (tuning) {
            for (const img of imgs) { const r = await addTuning(img); if (!r) break; await added(r); }
            return;
          }
          const r = await call('livery:add', { ytd: target, base, images: imgs }, { busyText: 'Folie wird importiert …' });
          if (r) { toast(`Neue Folie(n): ${r.added.join(', ')}`); setShown(r.added[r.added.length - 1]); await refreshAll(); }
        }, full),
        action('📐', 'UV-Vorlage in Paint.NET', 'Zeigt, wo welche Fahrzeugstelle liegt', () =>
          call('livery:template', { yft: modelFile, size, mode: 'edit' }, { busyText: 'UV-Vorlage wird erstellt …' })),
        action('💾', 'UV-Vorlage speichern', `PNG ${size}×${size} zum Bearbeiten`, async () => {
          const r = await call('livery:template', { yft: modelFile, size, mode: 'save' }, { busyText: 'UV-Vorlage wird erstellt …' });
          if (r) toast(`Vorlage gespeichert: ${r.file}`);
        })));

      const sec = h('div.section', h('div.section-head', h('h3', `Vorhandene Folien (${list.length})`)));
      if (!list.length) sec.append(h('p.muted', 'Noch keine Folie vorhanden. Erstelle eine neue oder importiere ein Bild.'));
      const grid = h('div.livery-grid');
      for (const l of list) {
        grid.append(h(`div.livery-card${current === id(l) ? '.selected' : ''}`,
          h('div.tex-img', { onclick: () => show(id(l)), title: 'In 3D zeigen' },
            l.thumb ? h('img', { src: l.thumb }) : h('span.muted.small', 'keine Vorschau')),
          h('div.tex-info',
            h('div.tex-name', title(l), l.empty ? h('span.pill', { style: { marginLeft: '8px' }, title: 'Diese Folie ist komplett durchsichtig – im Spiel sieht man nur die Lackfarbe (üblich als „keine Folie“).' }, 'leer') : null),
            h('div.tex-meta', `${id(l)} · ${l.width}×${l.height} · ${l.format}`)),
          h('div.tex-btns.wrap',
            h('button.btn', { title: 'In Paint.NET bearbeiten – speichern übernimmt automatisch', onclick: async () => {
              await call('tex:edit', { file: l.ytd, name: l.name }, { busyText: 'Wird in Paint.NET geöffnet …' });
              setShown(id(l));
              liveryHelp(l.name);
            } }, 'Bearbeiten'),
            h('button.btn', { title: 'Durch eine Bilddatei ersetzen', onclick: () => replaceTex(l.ytd, l.name, refreshAll) }, 'Datei …'),
            h('button.btn', { title: 'Neue Folie, die genauso aussieht', disabled: full || null, onclick: async () => {
              const r = l.part ? await addTuning(null, l)
                : await call('live:newLivery', { ytd: target, base, size, keys: [v.model], copyYtd: l.ytd, copyName: l.name }, { busyText: 'Folie wird kopiert …' });
              if (!r) return;
              if (l.part) await added(r); else { setShown(r.name); await refreshAll(); }
            } }, 'Kopie'),
            h('button.btn', { title: 'Als PNG exportieren', onclick: async () => {
              const r = await call('tex:export', { file: l.ytd, names: [l.name], format: 'png' }, { busyText: 'Wird exportiert …' });
              if (r) { toast(`Exportiert nach ${r.outDir}`); call('shell:open', { target: r.outDir }); }
            } }, 'Export'),
            h('button.btn', { title: 'UV-Vorlage mit dieser Folie als Hintergrund speichern', onclick: async () => {
              const r = await call('livery:template', { yft: modelFile, size: Math.max(1024, l.width, l.height), bgYtd: l.ytd, bgName: l.name, mode: 'save' }, { busyText: 'Wird erstellt …' });
              if (r) toast(`Gespeichert: ${r.file}`);
            } }, '+ Vorlage'),
            h('button.btn.danger', { title: l.part ? 'Folie löschen' : 'Folie löschen (die folgenden rücken nach)', onclick: async () => {
              if (!await UI.confirm('Folie löschen?', `${title(l)} (${id(l)}) löschen?${l.part ? ' Sie verschwindet auch aus dem Tuning-Kit.' : ' Die folgenden Folien rücken eine Nummer nach vorne.'}`, 'Löschen', { danger: true })) return;
              const r = l.part ? await call('livery:removeTuning', { model: v.model, name: l.part }, { busyText: 'Wird gelöscht …' })
                : await call('livery:remove', { ytd: l.ytd, base, name: l.name }, { busyText: 'Wird gelöscht …' });
              if (!r) return;
              toast(`Folie gelöscht${r.renamed && r.renamed.length ? ' – umbenannt: ' + r.renamed.join(', ') : ''}.`);
              if (l.part) { if (mounted[LIVERY_PART] === l.part) delete mounted[LIVERY_PART]; await reanalyze(); renderTree(); } else S.liveryShown = undefined;
              await refreshAll();
            } }, 'Löschen'))));
      }
      sec.append(grid);
      wrap.append(sec);
    }

    if (liveryMods.length) {
      wrap.append(h('div.section',
        h('div.section-head', h('h3', `Weitere Folien-Teile (${liveryMods.length})`)),
        h('p.muted.small', 'Diese Folien-Teile haben kein eigenes Bild dabei. Du bearbeitest sie wie Tuningteile.'),
        h('div.list', liveryMods.map((p) => h('div.list-row', h('span', '🖌'),
          h('div.grow', h('div.name', p.name), h('div.muted.small', p.label || p.category)),
          h('button.btn.small', { onclick: () => select({ type: 'model', vehicle: v.model, file: p.file }) }, 'Öffnen'))))));
    }
    return wrap;
  }

  /** Durchsichtige Folie anlegen (oder die vorhandene zeigen): Im Spiel sieht man dann nur den Lack. */
  async function driveBlank(v, info) {
    // Steckt noch ein festes Muster im Lack (z. B. Streifenwagen schwarz-weiß), wäre das Auto auch ohne Folie nicht einfarbig
    const paint = info && await call('paintwork:info', { model: v.model, ytds: v.ytds }, { busyText: 'Lack wird geprüft …' });
    const fest = paint ? window.VehiclePaint.patterns(paint) : [];
    const choice = !fest.length ? 'leer' : await new Promise((done) => {
      let pick = null;
      const take = (x) => () => { pick = x; };
      modal({
        title: 'Muster mit entfernen?', onClose: () => done(pick),
        body: h('p', 'Dieses Auto hat zusätzlich ein festes Muster im Lack (Streifen, Schrift oder zwei Farben). Es bleibt auch ohne Folie sichtbar. Soll das Tool es auf die vorhandenen Folien übertragen? Die Folien sehen dann aus wie bisher, und ohne Folie ist das Auto wirklich einfarbig.'),
        buttons: [{ label: 'Abbrechen' }, ...(info.liveries.some((l) => l.empty) ? [] : [{ label: 'Nur leere Folie anlegen', onClick: take('leer') }]), { label: 'Ja, übertragen', primary: true, onClick: take('muster') }],
      });
    });
    if (!choice) return;
    if (choice === 'muster') {
      const x = await call('paintwork:apply', { model: v.model, ytds: paintCtx.ytds(v), areas: fest.map((a) => ({ key: a.key, layer: window.VehiclePaint.layerOf(a) })), detail: false, keep: true, parts: v.parts.filter((p) => !p.encrypted && p.file).map((p) => p.file) },
        { busyText: 'Muster wird übertragen …' });
      if (!x) return;
      window.VehiclePaint.reset(); toast('✓ Fertig. Die leere Folie zeigt jetzt nur den Lack, die anderen sehen aus wie bisher.', 'ok', 9000);
      for (const w of x.warnings || []) toast(w, 'warn', 10000);
      await paintCtx.painted(v, x.blank);
      return;
    }
    const r = await call('livery:blank', { model: v.model, yft: v.file, ytds: v.ytds }, { busyText: 'Folie „ohne“ wird angelegt …' });
    if (!r) return;
    S.liveryFor = v.model; S.liveryShown = r.name;
    if (!r.existed) liveDone.onApplied();
    toast(r.existed ? `Folie ${r.number} ist schon leer. Damit fährt das Auto ohne Folie.` : `✓ Folie ${r.number} = ohne Folie. Im Spiel auswählen, dann siehst du nur den Lack.`, 'ok', 8000);
    await render(true);
  }

  /** Kasten „Ohne Folie fahren“ auf der Folien-Seite. */
  function blankBox(v, info, list, tuning) {
    const box = h('div.plain-box', h('h3', '🚗 Ohne Folie fahren'));
    if (tuning) {
      box.append(h('p.muted', info.fixedTexture ? `Auch ohne Folie bleibt ein fester Aufdruck auf dem Lack („${info.fixedTexture}“). Entferne ihn, dann ist das Auto ohne Folie sauber.`
        : 'Dieses Auto fährt von Haus aus ohne Folie. Wähle in der Werkstatt bei „Lackierung“ einfach „Serie“.'));
      if (info.fixedTexture) box.append(h('button.btn', { onclick: async () => {
        const r = await call('logos:clearPrint', { model: v.model, name: info.fixedTexture, ytds: v.ytds }, { busyText: 'Aufdruck wird entfernt …' });
        if (r) { toast('✓ Aufdruck entfernt.'); liveDone.onApplied(); await render(true); }
      } }, 'Festen Aufdruck entfernen'));
      return box;
    }
    const signs = list.filter((l, i) => l.kind === 'sign' && list.findIndex((x) => x.kind === 'sign' && x.number === l.number) === i), blank = signs.find((l) => l.empty), full = signs.length >= info.max;
    box.append(h('p.muted', blank ? `Folie ${blank.number} ist leer: Wählst du sie im Spiel aus, siehst du nur den Lack.`
      : 'Bisher hat jede Folie ein Bild. Das Tool legt eine leere dazu. Wählst du sie im Spiel aus, siehst du nur den Lack.'));
    const row = h('div.row.gap-s.wrap');
    if (!blank) row.append(h('button.btn.primary', { disabled: full || null, title: full ? `Mehr als ${info.max} Folien kann GTA nicht auswählen` : '', onclick: () => driveBlank(v, info) }, '🚗 Ohne Folie fahren'));
    else call('paintwork:info', { model: v.model, ytds: v.ytds }, { quiet: true }).then((p) => {
      if (p && row.isConnected && window.VehiclePaint.patterns(p).length) row.prepend(h('button.btn', { title: 'Im Lack steckt noch ein festes Muster (Streifen, Schrift oder zwei Farben)', onclick: () => driveBlank(v, info) }, '🎨 Festes Muster entfernen'));
    });
    if (info.spawn !== null && signs.length) {
      const opt = (value, text) => h('option', { value, selected: info.spawn === value || null }, text);
      row.append(h('label.row.gap-s', h('span.muted.small', 'Im Spiel erscheint das Auto mit:'), h('select', { onchange: async (e) => {
        const n = Number(e.target.value), r = await call('livery:spawn', { model: v.model, number: n });
        if (r) { liveDone.onApplied(); toast(n ? `✓ Das Auto erscheint jetzt immer mit Folie ${n}. Server-Scripte können das noch ändern.` : '✓ GTA wählt die Folie jetzt zufällig.', 'ok', 7000); }
        await render(true);
      } }, info.spawn === -1 ? h('option', { value: -1, selected: true, disabled: true }, 'je nach Farbe verschieden') : null,
        opt(0, 'zufälliger Folie'), signs.map((l) => opt(l.number, l.empty ? `Folie ${l.number} (ohne Folie)` : `Folie ${l.number}`)))));
    }
    box.append(row);
    return box;
  }

  function liveryHelp(name) {
    toast(`„${name}“ ist in Paint.NET geöffnet (daneben die UV-Vorlage). Tipp: Vorlage mit Strg+A, Strg+C kopieren und in der Folie mit Strg+Umschalt+V als Ebene einfügen. Vor dem Speichern die Vorlagen-Ebene löschen. Speichern (Strg+S) übernimmt die Folie automatisch.`, 'info', 16000);
  }

  // ---------------------------------------------------------------- Replace → Addon / Namen ändern

  const field = (label, input, hint) => h('div.field', h('label', label), input, hint ? h('div.hint', hint) : null);
  const cleanName = (s) => String(s || '').toLowerCase().replace(/[^a-z0-9_]/g, '');

  async function ensureVanilla() {
    const st = await call('vanilla:status');
    if (!st) return false;
    if (st.built && !st.outdated) return true;
    const ok = await UI.confirm('GTA-Fahrzeugdaten einlesen',
      `${st.outdated ? 'GTA wurde aktualisiert. ' : ''}Für die Umwandlung braucht das Tool die Original-Fahrzeugdaten aus deiner GTA-Installation (vehicles.meta, Handling, Farben). Das dauert nur wenige Sekunden und wird gespeichert.`, 'Jetzt einlesen');
    if (!ok) return false;
    const r = await call('vanilla:build', {}, { busyText: 'GTA-Fahrzeugdaten werden gelesen …' });
    if (r) toast(`${r.count} GTA-Fahrzeuge eingelesen.`);
    return !!r;
  }

  async function convertDialog(v) {
    if (!await ensureVanilla()) return;
    const look = await call('vanilla:lookup', { models: [v.model] });
    const orig = look && look.vehicles[0];
    const origIn = h('input', { type: 'text', value: v.model });
    const nameIn = h('input', { type: 'text', value: `${v.model}_addon`.slice(0, 30) });
    const dispIn = h('input', { type: 'text', value: '', placeholder: 'z. B. Sultan RS Custom' });
    const makeIn = h('input', { type: 'text', value: '', placeholder: 'z. B. Karin (optional)' });
    const handlingCb = h('input', { type: 'checkbox', checked: true });
    const origInfo = h('div.hint', orig && orig.found
      ? `✓ GTA-Original gefunden: ${orig.gameName || v.model}${orig.make ? ' · Marke ' + orig.make : ''} · Handling ${orig.handlingId || '–'}`
      : '⚠ Kein GTA-Fahrzeug mit diesem Namen gefunden – bitte den Namen des Originals eintragen, das ersetzt wird (z. B. sultan).');
    nameIn.addEventListener('input', () => { const c = cleanName(nameIn.value); if (c !== nameIn.value) nameIn.value = c; });
    modal({
      title: 'In Addon-Fahrzeug umwandeln',
      body: h('div',
        h('p.muted', 'Aus dem Replace wird ein eigenes Fahrzeug: Die Dateien bekommen den neuen Spawn-Namen und das Tool erzeugt vehicles.meta, carvariations.meta und handling.meta mit den Original-Werten aus GTA. Das Original-Fahrzeug bleibt im Spiel unverändert.'),
        field('Original-Fahrzeug (wird ersetzt)', origIn, null), origInfo,
        field('Neuer Spawn-Name', nameIn, 'Damit spawnst du das Auto (z. B. /car name). Nur Kleinbuchstaben, Zahlen und „_“.'),
        field('Anzeigename', dispIn, 'So heißt das Auto im Spiel (z. B. in der Fahrzeuganzeige).'),
        field('Marke', makeIn, 'Leer lassen = Marke des Originals.'),
        h('label.check', handlingCb, ' Eigenes Handling anlegen (Kopie des Originals – kann später angepasst werden, ohne das Original zu verändern)')),
      buttons: [
        { label: 'Abbrechen' },
        {
          label: '🔁 Umwandeln', primary: true,
          onClick: async () => {
            const r = await call('vehicle:replaceToAddon', {
              oldModel: origIn.value.trim().toLowerCase(), newModel: nameIn.value.trim(),
              displayName: dispIn.value.trim(), makeName: makeIn.value.trim(), ownHandling: handlingCb.checked,
            }, { busyText: 'Fahrzeug wird umgewandelt …' });
            if (!r) return true;
            S.model = r.model2;
            S.dirty = true;
            previewChanged();
            S.texCache = {};
            S.open.add(r.model);
            S.sel = { type: 'vehicle', vehicle: r.model };
            renderAll();
            toast(`✓ Umgewandelt: Spawn-Name „${r.model}“ · Handling: ${r.handling} · Motorsound: ${r.sound}`, 'ok', 9000);
            for (const n of r.notes || []) toast(n, 'warn', 12000);
            return false;
          },
        },
      ],
    });
  }

  function renameDialog(v) {
    const nameIn = h('input', { type: 'text', value: v.model });
    const dispIn = h('input', { type: 'text', value: v.displayName && v.displayName !== v.model ? v.displayName : '', placeholder: 'z. B. Nissan Skyline GT-R' });
    const makeIn = h('input', { type: 'text', value: '', placeholder: 'unverändert lassen' });
    nameIn.addEventListener('input', () => { const c = cleanName(nameIn.value); if (c !== nameIn.value) nameIn.value = c; });
    modal({
      title: 'Namen ändern',
      body: h('div',
        field('Spawn-Name', nameIn, 'Dateien und Meta-Einträge werden automatisch umbenannt.'),
        field('Anzeigename', dispIn, 'Name im Spiel. Die Marke wird automatisch davor angezeigt, wenn sie nicht schon im Namen steht.'),
        field('Marke', makeIn, 'Optional, z. B. Nissan.')),
      buttons: [
        { label: 'Abbrechen' },
        {
          label: 'Übernehmen', primary: true,
          onClick: async () => {
            const r = await call('vehicle:rename', { oldModel: v.model, newModel: nameIn.value.trim(), displayName: dispIn.value.trim(), makeName: makeIn.value.trim() },
              { busyText: 'Wird umbenannt …' });
            if (!r) return true;
            S.model = r.model2;
            S.dirty = true;
            previewChanged();
            S.texCache = {};
            S.open.add(r.model);
            S.sel = { type: 'vehicle', vehicle: r.model };
            renderAll();
            toast(`✓ Gespeichert: ${r.model}${r.renamed.length ? ' · Dateien: ' + r.renamed.join(', ') : ''}`, 'ok', 8000);
            return false;
          },
        },
      ],
    });
  }

  // ---------------------------------------------------------------- Motorsound (mitgelieferte Sounds)

  let audioEl = null;
  async function playSound(awc, index, btn) {
    if (audioEl) { audioEl.pause(); audioEl = null; document.querySelectorAll('.btn.playing').forEach((b) => { b.classList.remove('playing'); b.textContent = '▶'; }); }
    if (btn && btn.dataset.playing === '1') { btn.dataset.playing = ''; return; }
    const r = await call('audio:wav', { awc, index });
    if (!r) return;
    const url = URL.createObjectURL(new Blob([r.wav], { type: 'audio/wav' }));
    audioEl = new Audio(url);
    if (btn) { btn.classList.add('playing'); btn.textContent = '■'; btn.dataset.playing = '1'; }
    audioEl.onended = () => { if (btn) { btn.classList.remove('playing'); btn.textContent = '▶'; btn.dataset.playing = ''; } URL.revokeObjectURL(url); };
    audioEl.play();
  }

  async function viewSound(v) {
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', v ? 'Motorsound' : 'Sound-Pack'), h('div.subtitle', v ? v.displayName : 'ohne Fahrzeug'))));
    const info = await call('audio:info');
    if (!info) return wrap;
    const veh = (v && info.vehicles.find((x) => x.model === v.model)) || {};
    const hasPack = info.packs.some((p) => p.waves.length || p.rels.length);

    // Status
    if (!v) {
      wrap.append(h('div.notice.info',
        h('b', 'Sound-Pack ohne Fahrzeug. '),
        info.customSounds.length ? ['Enthaltene Fahrzeug-Sounds: ', h('code', info.customSounds.join(', ')), '. '] : '',
        'Ein Auto nutzt ihn, wenn in seiner vehicles.meta „audioNameHash“ auf diesen Namen gesetzt ist. ',
        'Öffne dazu das Auto zusätzlich (Hinzufügen) und wähle den Sound unter „Motorsound“ – oder exportiere den Pack als eigene FiveM-Resource.'));
    } else if (hasPack) {
      wrap.append(h('div.notice.info',
        h('b', 'Dieses Auto bringt eigene Sounds mit. '),
        veh.custom
          ? ['Es nutzt den mitgelieferten Sound ', h('code', veh.audioName), '. ']
          : info.customSounds.length
            ? ['In der vehicles.meta steht aber ', h('code', veh.audioName || '–'), ' – unten den mitgelieferten Sound-Namen auswählen und übernehmen, damit das Auto ihn nutzt. ']
            : ['In der vehicles.meta steht ', h('code', veh.audioName || '–'), '. Ein Fahrzeug-Sound-Name wurde in den Sound-Einstellungen nicht gefunden – meist heißt er wie das Auto oder der Pack. '],
        'Die Sounds werden beim FiveM-Export automatisch mit eingebunden (audioconfig + sfx).'));
    } else {
      wrap.append(h('div.notice.warn',
        h('b', 'Bei diesem Auto sind keine eigenen Sounds dabei. '),
        'Es nutzt den GTA-Sound ', h('code', veh.audioName || 'Standard'), '. ',
        'Hast du einen Sound-Pack (Ordner mit audioconfig/sfx oder eine dlc.rpf mit Sounds)? Dann über „Sound-Pack importieren“ hinzufügen.'));
    }

    // Verknüpfung (audioNameHash)
    if (v) {
    const nameIn = h('input', { type: 'text', value: veh.audioName || '', list: 'sound-names', placeholder: 'z. B. Name aus dem Sound-Pack' });
    wrap.append(h('div.section',
      h('div.section-head', h('h3', 'Verknüpfung mit dem Auto')),
      h('p.muted.small', 'Das Auto spielt den Sound, dessen Name in der vehicles.meta unter „audioNameHash“ steht. Mitgelieferte Sounds stehen in der Liste.'),
      h('datalist#sound-names', info.customSounds.map((n) => h('option', { value: n }))),
      h('div.input-row', { style: { maxWidth: '520px' } },
        nameIn,
        h('button.btn.primary', {
          onclick: async () => {
            const r = await call('audio:setName', { model: v.model, name: nameIn.value }, { busyText: 'vehicles.meta wird gespeichert …' });
            if (r) { S.dirty = true; updateStatus(); toast(`Sound gesetzt: ${r.audioName}`); render(true); }
          },
        }, 'Übernehmen')),
      info.customSounds.length ? h('div.row.gap-s.wrap', { style: { marginTop: '8px' } },
        h('span.muted.small', 'Mitgeliefert:'),
        info.customSounds.map((n) => h('button.btn.small', { onclick: () => { nameIn.value = n; } }, n))) : null));
    }

    wrap.append(h('div.actions',
      action('⬆', 'Sound-Pack importieren', 'Ordner oder dlc.rpf mit Sounds hinzufügen', () => addDialog())));

    // Packs
    for (const pack of info.packs) {
      if (!pack.waves.length && !pack.rels.length) continue;
      const sec = h('div.section',
        h('div.section-head', h('h3', `Sound-Pack „${pack.source}“`), h('div.spacer'),
          h('button.btn.small', { onclick: () => call('audio:exportPack', { source: pack.source }, { busyText: 'Wird exportiert …' }) }, '⬇ Ganzen Pack exportieren')));

      for (const w of pack.waves) {
        const streams = w.streams || [];
        const box = h('div.list', { style: { marginBottom: '12px' } },
          h('div.list-row.head',
            h('span', '🎵'),
            h('div.grow', h('div.name', w.name), h('div.muted.small', `Wavepack ${w.pack} · ${streams.length} Sounds · ${kb(w.size)}`)),
            h('button.btn.small', { onclick: () => call('audio:exportAll', { awc: w.file }, { busyText: 'Sounds werden exportiert …' }) }, '⬇ Alle als WAV')),
          w.error ? h('div.list-row', h('span.muted', `Nicht lesbar: ${w.error}`)) : null,
          streams.map((st) => h('div.list-row',
            h('button.btn.small.play', { title: 'Abspielen', onclick: (e) => playSound(w.file, st.index, e.currentTarget) }, '▶'),
            h('div.grow',
              h('div.name', st.name),
              h('div.muted.small', `${st.seconds.toFixed(2)} s · ${st.sampleRate} Hz`, st.granular ? ' · Motor-Sound (granular)' : '')),
            st.midi ? h('span.pill', 'MIDI') : [
              h('button.btn.small', { title: 'Als WAV speichern', onclick: () => call('audio:exportWav', { awc: w.file, index: st.index, name: st.name }, { busyText: 'Wird exportiert …' }) }, 'Export'),
              h('button.btn.small', {
                title: 'Durch eine WAV-Datei ersetzen',
                onclick: async () => {
                  const f = await call('dialog:open', { kind: 'wav' });
                  if (!f || !f[0]) return;
                  const r = await call('audio:replace', { awc: w.file, index: st.index, wav: f[0] }, { busyText: 'Sound wird ersetzt …' });
                  if (r) { S.dirty = true; updateStatus(); toast(`„${st.name}“ ersetzt.${r.note ? ' ' + r.note : ''}`, r.note ? 'warn' : 'ok', 8000); }
                },
              }, 'Ersetzen'),
              h('button.btn.small', {
                title: 'Im Audioprogramm bearbeiten – speichern übernimmt automatisch',
                onclick: async () => {
                  const r = await call('audio:edit', { awc: w.file, index: st.index, name: st.name }, { busyText: 'Sound wird geöffnet …' });
                  if (r) toast(`„${st.name}“ ist geöffnet. Bearbeiten und als WAV speichern (gleicher Name) – das Tool übernimmt es automatisch.`, 'info', 10000);
                },
              }, 'Bearbeiten'),
            ])));
        sec.append(box);
      }

      if (pack.rels.length) {
        sec.append(h('div.list', pack.rels.map((r) => h('div.list-row',
          h('span', '⚙'),
          h('div.grow', h('div.name', r.name), h('div.muted.small', `${r.kind}${r.items ? ` · ${r.items} Einträge` : ''}${r.cars && r.cars.length ? ` · Fahrzeug-Sounds: ${r.cars.join(', ')}` : ''}${r.error ? ' · Fehler: ' + r.error : ''}`)),
          h('button.btn.small', { title: 'Einstellungen als XML bearbeiten (für Fortgeschrittene)', onclick: () => relEditor(r) }, 'Einstellungen')))));
      }
      wrap.append(sec);
    }

    if (hasPack) {
      wrap.append(h('div.notice.warn', { style: { marginTop: '10px' } },
        h('b', 'Hinweis zu Motor-Sounds: '),
        'Motorgeräusche in GTA sind „granular“ – das Spiel schneidet sie anhand von Zeitmarken in kleine Stücke. ',
        'Beim Ersetzen wird die neue WAV deshalb automatisch auf Mono, die Original-Samplerate und die Original-Länge gebracht. ',
        'Am besten die exportierte WAV bearbeiten (z. B. Klang/Lautstärke) statt eine komplett andere Aufnahme einzusetzen.'));
    }
    return wrap;
  }

  async function relEditor(r) {
    const res = await call('audio:relGet', { file: r.file }, { busyText: 'Wird geladen …' });
    if (!res) return;
    const ta = h('textarea.xml-editor', { spellcheck: 'false' });
    ta.value = res.xml;
    modal({
      title: `Sound-Einstellungen: ${r.name}`,
      wide: true,
      body: h('div',
        h('p.muted.small', 'Für Fortgeschrittene: Werte wie Lautstärken oder verknüpfte Sounds direkt ändern. Beim Speichern wird die Datei neu erzeugt (vorher wird ein Backup angelegt).'),
        ta),
      buttons: [
        { label: 'Abbrechen' },
        {
          label: 'Speichern', primary: true,
          onClick: async () => {
            const s = await call('audio:relSet', { file: r.file, xml: ta.value }, { busyText: 'Wird gespeichert …' });
            if (!s) return true;
            S.dirty = true; updateStatus();
            toast(`${r.name} gespeichert.`);
            return false;
          },
        },
      ],
    });
  }

  // ---------------------------------------------------------------- Tuning anbauen (nur Vorschau)

  function liveryFor(v) {
    return S.liveryFor === v.model && S.liveryShown ? S.liveryShown : null;
  }

  /** Welche Folie zeigt die 3D-Ansicht? Folien als Tuningteil haben Vorrang (wie im Spiel); ihr Bild steckt im Hilfsmodell. */
  function shownLivery(v) {
    const id = (S.mounted[v.model] || {})[LIVERY_PART];
    const p = id && v.parts.find((x) => x.name === id && !x.encrypted);
    return p ? { livery: '@', ytds: [p.file, ...v.ytds] } : { livery: liveryFor(v), ytds: v.ytds };
  }

  function mountedParts(v) {
    const m = S.mounted[v.model] || {};
    return Object.values(m).map((name) => v.parts.find((p) => p.name === name)).filter((p) => p && !p.encrypted);
  }

  /** 3D-Beschreibung des Fahrzeugs inkl. angebauter Teile und gewählter Folie. */
  function carSpec(v) {
    const parts = mountedParts(v);
    const { livery, ytds } = shownLivery(v);
    const hide = [...new Set(parts.flatMap((p) => p.turnOffBones || []))].sort();
    return {
      main: { file: v.hiFile || v.file, ytds, livery, hide },
      extras: parts.map((p) => ({
        file: p.hiFile || p.file, ytds: [...ytds, ...(p.ytd ? [p.ytd] : [])],
        attach: v.file, bone: p.bone || 'chassis', livery,
      })),
    };
  }

  // ---------------------------------------------------------------- Live-Editor

  const mainYtd = (v) => v.ytds.find((y) => base(y).toLowerCase() === `${v.model}.ytd`.toLowerCase()) || v.ytds[0] || null;
  const liveDone = {
    onApplied: () => { S.dirty = true; previewChanged(); S.texCache = {}; updateStatus(); },
    onClose: () => { if (App.view === 'vehicles') render(true); },
  };
  /** Eingebettete Texturen gibt es im normalen Modell und in der _hi-Fassung – beide gleich halten. */
  const twin = (a, b) => (t) => (a && b && (t.file === a || t.file === b) ? [{ file: t.file === a ? b : a, name: t.name }] : []);

  /**
   * Folien-Auswahl für den Live-Editor: Folien auf dem Lack (Texturen <basis>_1, _2 …) und Folien, die das Auto als Tuningteil mitbringt.
   * choose/choosePart stellen nur ein – scene() liefert danach die 3D-Beschreibung, refresh() liest die Folien neu aus den Dateien.
   */
  function liverySource(v) {
    let info = null, before = null;   // v wird nach dem Anlegen neuer Teile durch den frischen Stand ersetzt
    const mounted = () => S.mounted[v.model] || (S.mounted[v.model] = {});
    const src = {
      slot: false, items: [], current: '-', tuning: false, canSlot: false, parts: [], part: '',
      choose(id) {
        if (src.tuning) { if (id === '-') delete mounted()[LIVERY_PART]; else mounted()[LIVERY_PART] = id; } else { S.liveryFor = v.model; S.liveryShown = id; }
        src.current = id;
      },
      choosePart() {},
      scene() { const c = carSpec(v); return { main: c.main, extras: c.extras.map((x) => ({ ...x, editable: true })) }; },
      async refresh() {
        const r = await call('livery:info', { yft: v.file, ytds: v.ytds, model: v.model }, { quiet: true });
        if (!r) return;
        info = r; src.tuning = r.state === 'tuning'; src.slot = r.state === 'sign' || src.tuning; src.canSlot = r.state === 'none' || r.state === 'fixed';
        // Folien-Teile dazugekommen oder zurückgenommen? Dann stimmt die Teileliste des Fahrzeugs nicht mehr
        const carriers = r.liveries.filter((l) => l.part).map((l) => l.part);
        if (carriers.some((n) => !v.parts.some((p) => p.name === n)) || r.tuning !== v.parts.filter((p) => p.category === LIVERY_PART).length) { await reanalyze(); v = vehicleOf(v.model) || v; }
        const seen = new Set(), kind = src.tuning ? 'tuning' : 'sign';
        src.items = r.liveries.filter((l) => l.kind === kind && !seen.has(l.part || l.name) && seen.add(l.part || l.name)).map((l) => ({ id: l.part || l.name, name: l.label || `Folie ${l.number}`, thumb: l.thumb, empty: !!l.empty, ytd: l.ytd, size: Math.max(l.width, l.height) }));
        if (!src.slot) return;
        const has = (id) => src.items.some((l) => l.id === id), want = src.tuning ? mounted()[LIVERY_PART] : liveryFor(v);
        const first = src.items.find((l) => !l.empty) || src.items[0];
        src.choose(!first ? '-' : want === '-' || has(want) ? want : has(before) ? before : src.tuning ? '-' : first.id);
      },
      /** Neue Folie: leer oder als Kopie (copy = Eintrag aus items). Danach ist sie ausgewählt; refresh() liest sie ein. */
      async create(copy) {
        const size = Math.max(2048, ...src.items.map((l) => l.size));
        if (src.tuning) {
          const r = await call('livery:addTuning', { model: v.model, copy: copy ? copy.id : '', size, label: `Eigene Folie ${src.items.length + 1}` }, { busyText: 'Neue Folie wird angelegt …' });
          if (!r) return null;
          await reanalyze(); v = vehicleOf(v.model) || v;
          before = src.current; src.choose(r.name); liveDone.onApplied();
          return r.name;
        }
        const target = src.items.length ? src.items[0].ytd : info && info.targetYtd;
        if (!target) { toast('Dieses Auto hat keine Texturdatei (.ytd), in die eine Folie passt.', 'warn'); return null; }
        const r = await call('live:newLivery', {
          ytd: target, base: info.bases[0], size, keys: [v.model],
          copyYtd: copy ? copy.ytd : null, copyName: copy ? copy.id : null,
        }, { busyText: 'Neue Folie wird angelegt …' });
        if (!r) return null;
        before = src.current; src.choose(r.name); liveDone.onApplied();
        return r.name;
      },
      /** Folien-Platz anlegen – danach hat das Auto „Folie 1“. */
      async makeSlot() {
        const r = await makeSlot(v, 'auto');
        if (!r) return null;
        v = vehicleOf(v.model) || v; src.tuning = false; src.choose(r.name);
        return r.name;
      },
    };
    return src;
  }

  /** Platz für Folien anlegen (Modell umstellen + erste Folie). Gibt das Ergebnis zurück oder null. */
  async function makeSlot(v, mode) {
    if (!(await ensureVanilla()) && !v.hasMeta) return null;
    const r = await call('livery:makeSlot', { model: v.model, ytds: [mainYtd(v), ...v.ytds.filter((y) => y !== mainYtd(v))].filter(Boolean), mode }, { busyText: 'Folien-Platz wird angelegt …' });
    if (!r) return null;
    await reanalyze();
    S.liveryFor = v.model; S.liveryShown = r.name;
    liveDone.onApplied();
    toast(r.baked ? '✓ Folien-Platz angelegt. Der bisherige Aufdruck liegt jetzt auf Folie 1.' : '✓ Folien-Platz angelegt. Folie 1 ist noch leer.', 'ok', 8000);
    for (const w of r.warnings || []) toast(w, 'warn', 12000);
    return r;
  }

  async function liveCar(v) {
    const skins = liverySource(v);
    await skins.refresh();
    if (skins.canSlot && await UI.confirm('Folien-Platz anlegen?', 'Dieses Auto hat noch keinen Platz für Folien. Soll das Tool einen anlegen? Deine Bilder kommen dann in eine eigene Folie, die man im Spiel auswählen kann. „Abbrechen“ = Bilder als Aufkleber fest auf den Lack setzen.', 'Folien-Platz anlegen')) {
      if (await skins.makeSlot()) await skins.refresh();
    }
    if (skins.slot && !skins.items.length && v.ytds.length && await UI.confirm('Folie anlegen?', 'Dieses Auto hat einen Platz für Folien, aber noch keine Folie. Soll eine leere Folie angelegt werden? Deine Bilder kommen dann in die Folie und sind im Spiel im Tuning-Menü wählbar. „Abbrechen“ = Bilder als Aufkleber fest auf den Lack setzen.', 'Leere Folie anlegen')) {
      if (await skins.create(null)) await skins.refresh();
    }
    const shown = v.hiFile || v.file, other = v.hiFile && v.hiFile !== v.file ? v.file : null;
    return window.LiveEdit.open({
      title: v.displayName, ...skins.scene(), skins, paint: S.paint, keys: [v.model],
      partners: twin(shown, other), decals: { models: [shown, other].filter(Boolean), ytd: mainYtd(v), vehicle: true }, prefer: 'sticker',
      note: skins.slot ? null : 'Auf dem Lack wird das Bild ein „Aufkleber“ – scharf und nur an dieser Stelle. Teile mit eigener Textur werden direkt bemalt. '+ (skins.canSlot ? 'Für auswählbare Folien rechts „Folien-Platz anlegen“ klicken.' : 'Eigene Folien zum Auswählen gehen hier nicht, weil das Fahrzeug keinen passenden Lack hat.'),
      ...liveDone,
    });
  }

  function livePart(info, file, ytds, v) {
    const shown = info.hiFile || file, other = shown !== file ? file : null;
    return window.LiveEdit.open({
      title: info.name, main: { file: shown, ytds, livery: v ? liveryFor(v) : null }, paint: S.paint, keys: [info.name],
      partners: twin(shown, other), decals: { models: [shown, other].filter(Boolean), ytd: (info.part && info.part.ytd) || (v ? mainYtd(v) : ytds[0]) || null, vehicle: true },
      prefer: 'sticker', note: v && info.part ? 'Texturen, die sich das Teil mit dem Auto teilt, ändern sich auch am Auto.' : null, ...liveDone,
    });
  }

  function mountPanel(v) {
    const parts = v.parts.filter((p) => !p.encrypted && p.category !== 'Felgen');
    if (!parts.length) return null;
    const cur = S.mounted[v.model] || (S.mounted[v.model] = {});
    const cats = [...new Set(parts.map((p) => p.category))].sort((a, b) => a.localeCompare(b));
    const count = Object.keys(cur).length;
    const body = h('div.mount-grid', cats.map((cat) => {
      const sel = h('select', {
        onchange: (e) => {
          if (e.target.value) cur[cat] = e.target.value; else delete cur[cat];
          render(true);
        },
      }, h('option', { value: '' }, 'Serie'),
      parts.filter((p) => p.category === cat).sort((a, b) => a.name.localeCompare(b.name)).map((p) =>
        h('option', { value: p.name, selected: cur[cat] === p.name || null }, p.label ? `${p.label} (${p.name})` : p.name)));
      return h('label.mount-item', h('span.muted.small', cat), sel);
    }));
    const det = h('details.mount-panel', { open: S.mountOpen || null, ontoggle: (e) => { S.mountOpen = e.target.open; } },
      h('summary', `🔧 Tuningteile anbauen (nur Vorschau)${count ? ` – ${count} angebaut` : ''}`),
      h('p.muted.small', 'Zeigt das Auto mit den gewählten Teilen und der Folie. Ändert nichts an den Dateien.'),
      body,
      count ? h('button.btn.small', { onclick: () => { S.mounted[v.model] = {}; render(true); } }, 'Alle auf Serie zurücksetzen') : null);
    return det;
  }

  // ---------------------------------------------------------------- 3D-Ansicht

  const PAINTS = [['#9ea3aa', 'Silber'], ['#15171a', 'Schwarz'], ['#e9ebee', 'Weiß'], ['#a3161b', 'Rot'], ['#1c4fa8', 'Blau'], ['#e3b81c', 'Gelb'], ['#2f6b3a', 'Grün']];

  function viewerPanel(spec, small) {
    if (!spec) return null;
    const status = h('div.viewer-status', '3D-Modell wird erstellt …');
    const swatches = h('div.swatches', PAINTS.map(([c, n]) => h(`button.swatch${S.paint === c ? '.on' : ''}`, {
      title: `Lackfarbe ${n} (nur Vorschau)`,
      style: { background: c },
      onclick: (e) => {
        S.paint = c;
        if (window.Viewer3D) window.Viewer3D.setPaint(c);
        const me = e.currentTarget;
        me.parentNode.querySelectorAll('.swatch').forEach((x) => x.classList.toggle('on', x === me));
      },
    })));
    const el = h(`div.viewer${small ? '.small' : ''}`,
      status,
      h('div.viewer-bar',
        swatches,
        h('button.btn.small', { onclick: () => window.Viewer3D && window.Viewer3D.resetView(), title: 'Kamera zurücksetzen' }, '⟲ Ansicht'),
        small ? null : IconShot.button(() => iconItems(spec)),
        h('span.viewer-hint', 'Linke Maustaste: drehen · Rechte: verschieben · Mausrad: zoomen')));
    el._spec = spec;
    el._status = status;
    return el;
  }

  /** Bilder fürs Autohaus: das gezeigte Modell und alle Fahrzeuge der Sitzung, jeweils mit angebauten Teilen und Lackfarbe. */
  function iconItems(spec) {
    const cars = S.model.vehicles.filter((v) => v.file && !v.encrypted).map((v) => ({ name: v.model, label: v.displayName && v.displayName !== v.model ? `${v.displayName} (${v.model})` : v.model, ...carSpec(v) }));
    let index = cars.findIndex((c) => c.main.file === spec.main.file);
    if (index < 0) { cars.unshift({ name: base((spec.overlay || spec.main).file).replace(/\.[^.]+$/, ''), ...spec }); index = 0; }
    return { items: cars, index, dir: [0.75, 0.3, -0.85], before: (V) => V.setPaint(S.paint), onClose: () => { preview.lastKey = null; if (App.view === 'vehicles') render(true); } };
  }

  function viewerReady() {
    if (window.Viewer3D) return Promise.resolve();
    return new Promise((r) => window.addEventListener('viewer3d-ready', r, { once: true }));
  }

  function getGlb(m) {
    const key = `${m.file}|${(m.ytds || []).join(',')}|${m.attach || ''}|${m.bone || ''}|${m.livery || ''}|${(m.hide || []).join(',')}|${m.areas ? 'F' : ''}`;
    if (!preview.cache.has(key)) {
      const p = window.api.invoke('model:preview', { file: m.file, ytds: m.ytds, attach: m.attach, bone: m.bone, livery: m.livery, hide: m.hide, areas: m.areas }).then((r) => {
        if (!r.ok) { preview.cache.delete(key); throw new Error(r.error); }
        return r.data;
      });
      preview.cache.set(key, p);
    }
    return preview.cache.get(key);
  }

  async function attachViewer(el) {
    const spec = el._spec;
    const token = ++preview.token;
    const key = `${spec.main.file}|${spec.overlay ? spec.overlay.file : ""}`;
    const keepCamera = preview.lastKey === key;
    await viewerReady();
    const V = window.Viewer3D;
    V.mount(el);
    if (V.pickPoint) V.pickPoint(null);
    if (V.setMarks) V.setMarks(null);
    V.setGround('main');
    V.setMainOffset(0, 0, 0, 1);
    V.setPaint(S.paint);
    try {
      const [m, o] = await Promise.all([getGlb(spec.main), spec.overlay ? getGlb(spec.overlay) : null]);
      if (token !== preview.token) return;
      await V.load(m.glb, { keepCamera, ghost: !!spec.ghost });
      if (o) await V.loadOverlay(o.glb, { keepCamera }); else V.clearOverlay();
      const ex = spec.extras && spec.extras.length ? await Promise.all(spec.extras.map(getGlb)) : [];
      const glbs = ex.map((x) => x.glb);
      if (token !== preview.token) return;
      await V.setExtras(glbs);
      preview.lastKey = key;
      if (el._afterLoad) el._afterLoad(V);
      const info = o || m;
      const missing = (m.missingTextures || 0) + (o ? o.missingTextures || 0 : 0);
      el._status.textContent = `${info.triangles.toLocaleString('de-DE')} Dreiecke` +
        (missing ? ` · ${missing} Standard-Texturen aus GTA nicht enthalten` : '') +
        (keepCamera ? ' · aktualisiert ✓' : '');
    } catch (e) {
      if (token !== preview.token) return;
      V.clear();
      el._status.textContent = `3D-Ansicht nicht möglich: ${e.message}`;
      el._status.classList.add('err');
    }
  }

  // ---------------------------------------------------------------- Blaulicht & Extras (Einsatzfahrzeuge)

  const KINDS = [
    ['civil', '🚗 Zivilfahrzeug (kein Einsatzfahrzeug)'], ['police', '🚓 Polizei'], ['sheriff', '⭐ Sheriff'],
    ['ambulance', '🚑 Rettungsdienst / Krankenwagen'], ['fire', '🚒 Feuerwehr'], ['utility', '🚧 Abschlepp / Pannenhilfe / Bau'],
  ];
  const SOUNDS = [
    ['keep', 'Nicht ändern'], ['POLICE', 'Polizei'], ['POLICE3', 'Polizei (Interceptor)'], ['SHERIFF', 'Sheriff'],
    ['FBI', 'FBI / Zivilstreife'], ['AMBULANCE', 'Krankenwagen'], ['FIRETRUK', 'Feuerwehr'], ['orig', 'Ursprünglichen Sound wiederherstellen'],
  ];
  const KIND_DEFAULTS = {
    police: { lights: true, colors: 'blue', pattern: 'double', sound: 'POLICE' },
    sheriff: { lights: true, colors: 'blue_red', pattern: 'alternate', sound: 'SHERIFF' },
    ambulance: { lights: true, colors: 'blue', pattern: 'double', sound: 'AMBULANCE' },
    fire: { lights: true, colors: 'blue', pattern: 'double', sound: 'FIRETRUK' },
    utility: { lights: true, colors: 'amber', pattern: 'rotate', sound: 'keep' },
    civil: { lights: false, sound: 'keep' },
  };
  const extraBone = (n) => (n === 10 ? 'extra_ten' : `extra_${n}`);

  function equipSelect(list, value, onchange) {
    return h('select', { onchange: (e) => onchange(e.target.value) },
      list.map(([k, label]) => h('option', { value: k, selected: k === value || null }, label)));
  }

  // ---------------------------------------------------------------- Teile aufs Auto setzen (Lichtbalken, Gitter, Rufnamen …)

  // Quaternion ⇄ Winkel (Grad), GTA-Achsen (wie im MLO Studio)
  function toEuler(q) {
    const [x, y, z, w] = q;
    const roll = Math.atan2(2 * (w * x + y * z), 1 - 2 * (x * x + y * y));
    const pitch = Math.asin(Math.max(-1, Math.min(1, 2 * (w * y - z * x))));
    const yaw = Math.atan2(2 * (w * z + x * y), 1 - 2 * (y * y + z * z));
    return [roll, pitch, yaw].map((a) => Math.round(a * 180 / Math.PI * 100) / 100);
  }
  function fromEuler(rx, ry, rz) {
    const [r, p, y] = [rx, ry, rz].map((d) => d * Math.PI / 360);
    const cr = Math.cos(r), sr = Math.sin(r), cp = Math.cos(p), sp = Math.sin(p), cy = Math.cos(y), sy = Math.sin(y);
    return [sr * cp * cy - cr * sp * sy, cr * sp * cy + sr * cp * sy, cr * cp * sy - sr * sp * cy, cr * cp * cy + sr * sp * sy];
  }

  let placeSeq = 0;
  /** Vor jeder Änderung an den aufgesetzten Teilen: Stand für „Rückgängig“ merken. */
  function placeStep(place) { (place.undo || (place.undo = [])).push(JSON.stringify(place.parts)); if (place.undo.length > 60) place.undo.shift(); place.redo = []; }
  function placeUndo(place, redo) {
    const from = (redo ? place.redo : place.undo) || [];
    if (!from.length) return;
    const to = redo ? 'undo' : 'redo';
    (place[to] || (place[to] = [])).push(JSON.stringify(place.parts));
    place.parts = JSON.parse(from.pop());
    if (!place.parts.some((p) => p.id === place.sel)) place.sel = null;
    render(true);
  }
  const round3 = (a) => a.map((n) => Math.round(n * 1000) / 1000);

  /** Teil zur Platzier-Liste: Startposition = Bone des Tuningteils (z. B. Dach), sonst Fahrzeugmitte. */
  function addPlacePart(v, info, place, part) {
    const bones = (info.modelInfo && info.modelInfo.bones) || [];
    const b = part.bone && bones.find((x) => x.name && x.name.toLowerCase() === part.bone.toLowerCase());
    const p = { id: `teil${++placeSeq}`, file: part.file, name: part.name, ytds: part.ytds || [], pos: b && b.pos ? [...b.pos] : [0, 0, 0], rot: [0, 0, 0, 1], always: true };
    placeStep(place);
    place.parts.push(p);
    place.sel = p.id;
    render(true);
  }

  /** Auswahl: Teile aus dem Paket, eigene Datei oder GTA-Objekt. */
  function placePickDialog(v, info, place) {
    const fromPack = [
      ...v.parts.filter((p) => p.category !== 'Felgen' && !p.encrypted).map((p) => ({ file: p.file, name: p.name, label: `${p.category}${p.label ? ' · ' + p.label : ''}`, bone: p.bone, ytds: [...v.ytds, ...(p.ytd ? [p.ytd] : [])] })),
      ...S.model.unassignedModels.filter((p) => !p.encrypted).map((p) => ({ file: p.file, name: p.name, label: 'Weiteres Teil im Paket', bone: p.bone, ytds: [...v.ytds, ...(p.ytd ? [p.ytd] : [])] })),
    ];
    const search = h('input', { type: 'text', placeholder: 'Suchen, z. B. lightbar, cage, csign, push …' });
    const list = h('div.gta-list');
    let chosen = null;
    const fill = (items, note) => {
      list.innerHTML = '';
      if (note) list.append(h('p.muted.small', { style: { padding: '8px' } }, note));
      for (const it of items) {
        list.append(h('div.list-row.clickable', {
          onclick: (ev) => { chosen = it; list.querySelectorAll('.list-row').forEach((r) => r.classList.remove('active')); ev.currentTarget.classList.add('active'); },
          ondblclick: () => { chosen = it; done(); },
        }, h('span', it.gta ? '🪑' : '🧩'), h('div.grow', h('div.name', it.name), h('div.muted.small', it.label || ''))));
      }
      if (!items.length) list.append(h('p.muted', { style: { padding: '8px' } }, 'Nichts gefunden.'));
    };
    let timer = null;
    const refresh = () => {
      const q = search.value.trim().toLowerCase();
      const pack = fromPack.filter((p) => !q || p.name.toLowerCase().includes(q) || (p.label || '').toLowerCase().includes(q));
      fill(pack, fromPack.length ? `${pack.length} Teile aus dem Paket${q.length >= 3 ? ' – GTA-Objekte werden gesucht …' : ''}` : 'Im Paket gibt es keine Teile. Suche nach GTA-Objekten (mind. 3 Buchstaben) oder wähle eine Datei.');
      clearTimeout(timer);
      if (q.length < 3) return;
      timer = setTimeout(async () => {
        const r = await call('props:search', { term: q }, { quiet: true });
        if (!r || search.value.trim().toLowerCase() !== q) return;
        fill([...pack, ...r.items.slice(0, 150).map((n) => ({ name: n, label: 'GTA-Objekt', gta: true }))],
          `${pack.length} aus dem Paket · ${Math.min(150, r.items.length)} GTA-Objekte`);
      }, 300);
    };
    search.addEventListener('input', refresh);
    refresh();
    let close = null;
    const done = async () => {
      if (!chosen) { toast('Bitte ein Teil auswählen.', 'warn'); return true; }
      let it = chosen;
      if (it.gta) {
        const r = await call('vehicle:gtaProp', { name: it.name }, { busyText: `${it.name} wird aus GTA geholt …` });
        if (!r) return true;
        it = { file: r.model, name: it.name, ytds: r.ytds || [] };
      }
      addPlacePart(v, info, place, it);
      if (close) close();
      return false;
    };
    const m = modal({
      title: '🧩 Teil aufs Auto setzen',
      wide: true,
      body: h('div',
        h('p.muted', 'Wähle ein Teil – z. B. Lichtbalken, Gitter, Rufnummer oder Rammschutz. Danach ziehst du es im 3D-Fenster mit der Maus an die richtige Stelle – es bleibt dabei auf der Karosserie.'),
        search, list,
        h('div.row.gap-s', { style: { marginTop: '10px' } },
          h('button.btn', {
            onclick: async () => {
              const paths = await call('dialog:open', { kind: 'partfile' });
              if (!paths || !paths.length) return;
              for (const p of paths) addPlacePart(v, info, place, { file: p, name: base(p).replace(/\.(yft|ydr)$/i, ''), ytds: v.ytds });
              if (close) close();
            },
          }, '📄 Eigene Datei (.yft / .ydr) …'))),
      buttons: [{ label: 'Abbrechen' }, { label: 'Aufsetzen', primary: true, onClick: done }],
    });
    close = m.close;
    setTimeout(() => search.focus(), 50);
  }

  /** 3D: Auto (gesperrt) + Teile als verschiebbare Objekte. */
  function placeViewer(v, spec, place) {
    const V = () => window.Viewer3D;
    const status = h('div.viewer-status', 'Auto und Teile werden geladen …');
    const el = h('div.viewer.tall', status,
      h('div.viewer-bar', h('span.viewer-hint', 'Klick: Teil wählen · Teil ziehen: über das Auto schieben · Mausrad dabei: drehen · daneben ziehen: Ansicht drehen')));
    const part = (id) => place.parts.find((x) => x.id === id);
    const copy = (ids, change) => {
      placeStep(place);
      const made = ids.map(part).filter(Boolean).map((p) => ({ ...p, ...change(p), id: `teil${++placeSeq}` }));
      place.parts.push(...made);
      place.sel = made.length ? made[0].id : null; place.picked = made.map((p) => p.id);
      render(true);
    };
    const ed = Placer.create({
      id: 'auto', viewer: el, side: h('div#vs-place-list.list'), stick: 'body', align: true, wall: false, magnet: false, carry: false,
      sticks: [['body', 'Karosserie'], ['floor', 'Fläche darunter'], ['free', 'Nichts (Höhe bleibt)']],
      commit: async (items) => { placeStep(place); for (const i of items) { const p = part(i.id); if (p) { p.pos = round3(i.pos); p.rot = i.rot; } } renderPlaceList(v, place); },
      live: (id, pos, rot) => { const f = place.fields; if (f && f.id === id) [...pos, ...toEuler(rot)].forEach((n, k) => { f.inputs[k].value = n.toFixed(k < 3 ? 3 : 0); }); },
      select: (id, ids) => { place.sel = id; place.picked = ids; renderPlaceList(v, place); },
      remove: (ids) => { placeStep(place); place.parts = place.parts.filter((p) => !ids.includes(p.id)); place.sel = null; place.picked = []; render(true); },
      duplicate: (ids) => copy(ids, (p) => ({ pos: round3([p.pos[0], p.pos[1], p.pos[2] + 0.15]) })),
      undo: (redo) => placeUndo(place, redo),
      undoState: () => ({ undo: (place.undo || []).length, redo: (place.redo || []).length }),
      extra: [
        { label: '⇋ Andere Seite', title: 'Gespiegelte Kopie auf die andere Autoseite setzen', run: (ids) => copy(ids, (p) => ({ pos: [-p.pos[0], p.pos[1], p.pos[2]], rot: [p.rot[0], -p.rot[1], -p.rot[2], p.rot[3]] })) },
        { label: '↔ Mittig', title: 'Genau auf die Mitte des Autos', run: (ids) => { placeStep(place); for (const id of ids) { const p = part(id); p.pos = [0, p.pos[1], p.pos[2]]; V().sceneUpdate(id, { position: p.pos, rotation: p.rot, scale: [1, 1] }); } renderPlaceList(v, place); ed.refresh(); } },
      ],
    });
    el._scene = async () => {
      const token = ++preview.token;
      await viewerReady();
      const Vw = V();
      Vw.mount(el);
      try {
        const car = await getGlb(spec.main);
        const items = [{ name: `__auto|${(spec.main.hide || []).join(',')}`, glb: car.glb }];
        for (const p of place.parts) {
          let glb = null;
          try { glb = (await getGlb({ file: p.file, ytds: p.ytds })).glb; } catch (e) { toast(`${p.name}: ${e.message}`, 'warn', 8000); }
          items.push({ name: p.file, glb });
        }
        if (token !== preview.token) return;
        const ents = [{ id: '__auto', name: items[0].name, position: [0, 0, 0], rotation: [0, 0, 0, 1], scale: [1, 1], locked: true },
          ...place.parts.map((p) => ({ id: p.id, name: p.file, position: p.pos, rotation: p.rot, scale: [1, 1] }))];
        const keep = preview.sceneKey === v.model;
        await Vw.sceneLoad(items, ents, { keepCamera: keep });
        preview.sceneKey = v.model;
        preview.lastKey = null;
        if (place.sel) Vw.sceneSelect(place.sel, (place.picked || []).filter((id) => part(id)));
        ed.attach();
        status.textContent = `${place.parts.length} Teil${place.parts.length === 1 ? '' : 'e'} – noch nicht eingebaut`;
      } catch (e) {
        status.textContent = `3D-Ansicht nicht möglich: ${e.message}`;
        status.classList.add('err');
      }
    };
    return ed.el;
  }

  function renderPlaceList(v, place) {
    const box = document.getElementById('vs-place-list');
    if (!box) return;
    box.innerHTML = '';
    place.fields = null;
    for (const p of place.parts) {
      const sel = p.id === place.sel;
      const row = h(`div.list-row${sel ? '.active' : ''}`, {
        onclick: (e) => { if (e.target.closest('input,button,label')) return; place.sel = p.id; if (window.Viewer3D) window.Viewer3D.sceneSelect(p.id); renderPlaceList(v, place); },
      }, h('span', '🧩'), h('div.grow', h('div.name', p.name), h('div.muted.small', `Position ${p.pos.map((n) => n.toFixed(2)).join(' / ')} · Drehung ${toEuler(p.rot).map((n) => n.toFixed(0) + '°').join(' / ')}`)),
      place.rowExtra ? place.rowExtra(p) : h('label.check.small', { title: 'Beim Spawnen immer dran (sonst im Spiel als Extra zuschaltbar)' },
        h('input', { type: 'checkbox', checked: p.always || null, onchange: (e) => { p.always = e.target.checked; } }), ' immer dran'),
      h('button.btn.small', { title: 'Entfernen', onclick: () => { placeStep(place); place.parts = place.parts.filter((x) => x !== p); if (place.sel === p.id) place.sel = null; render(true); } }, '✕'));
      box.append(row);
      if (sel) {
        const num = (val, step) => h('input.num', { type: 'number', step, value: Number(val).toFixed(step === '1' ? 0 : 3) });
        const eu = toEuler(p.rot);
        const px = num(p.pos[0], '0.01'), py = num(p.pos[1], '0.01'), pz = num(p.pos[2], '0.01');
        const rx = num(eu[0], '1'), ry = num(eu[1], '1'), rz = num(eu[2], '1');
        place.fields = { id: p.id, inputs: [px, py, pz, rx, ry, rz] };
        const apply = () => {
          placeStep(place);
          p.pos = [px, py, pz].map((i) => Number(i.value) || 0);
          p.rot = fromEuler(Number(rx.value) || 0, Number(ry.value) || 0, Number(rz.value) || 0);
          if (window.Viewer3D) window.Viewer3D.sceneUpdate(p.id, { position: p.pos, rotation: p.rot, scale: [1, 1] });
          renderPlaceList(v, place);
        };
        for (const i of [px, py, pz, rx, ry, rz]) i.addEventListener('change', apply);
        if (place.rowForm) box.append(place.rowForm(p));
        box.append(h('div.entity-panel',
          h('div.entity-grid',
            h('label', 'X (links/rechts)', px), h('label', 'Y (vorne/hinten)', py), h('label', 'Z (Höhe)', pz),
            h('label', 'Drehung X°', rx), h('label', 'Drehung Y°', ry), h('label', 'Drehung Z°', rz)),
          h('p.muted.small', 'Feinjustieren: Pfeiltasten und Bild auf/ab, mit Umschalt je 1 cm.')));
      }
    }
  }

  function placePanel(v, info, place) {
    const box = h('div.section',
      h('div.section-head', h('h3', '🧩 Teile aufs Auto setzen'), h('span.spacer'),
        h('button.btn.small', { onclick: () => placePickDialog(v, info, place) }, '➕ Teil hinzufügen')),
      h('p.muted.small', 'Lichtbalken, Gitter, Rufnummer, Rammschutz … aus dem Paket, als Datei oder als GTA-Objekt aufs Auto setzen, verschieben und drehen. „Fest einbauen“ baut sie als Extras ins Modell – mit „immer dran“ spawnt das Auto direkt damit.'));
    if (!place.parts.length) return box;
    box.append(h('div.row.gap-s.wrap', { style: { marginTop: '8px' } },
      h('button.btn.primary', {
        disabled: S.blender[v.model] === 'open' || null,
        onclick: async () => {
          const used = ((info.modelInfo && info.modelInfo.extras) || []).length;
          if (used + place.parts.length > 14) { toast(`GTA erlaubt höchstens 14 Extras – das Auto hat schon ${used}.`, 'error', 9000); return; }
          if (!await UI.confirm('Teile fest einbauen?', `${place.parts.length} Teil(e) werden als Extras ins Modell ${v.model} eingebaut. Vorher wird eine Sicherung angelegt.`, 'Einbauen')) return;
          const r = await call('vehicle:bakeParts', { model: v.model, ytds: v.ytds, parts: place.parts.map((p) => ({ file: p.file, pos: p.pos, rot: p.rot })) }, { busyText: 'Teile werden eingebaut …' });
          if (!r) return;
          const always = r.attached.filter((a, i) => place.parts[i] && place.parts[i].always).map((a) => a.extra);
          S.dirty = true;
          previewChanged();
          delete S.equip[v.model];
          for (const w of r.warnings || []) toast(w, 'warn', 10000);
          if (always.length) {
            const cur = await call('vehicle:equipInfo', { model: v.model }, { quiet: true });
            const mode = cur && cur.extrasMode === 'all' ? 'all' : 'fixed';
            const on = [...new Set([...((cur && cur.extrasMode === 'fixed') ? cur.extrasOn : []), ...always])];
            await call('vehicle:equipApply', { model: v.model, settings: { kind: 'keep', lights: null, sirenSound: 'keep', extrasMode: mode, extrasOn: on } }, { quiet: true });
            delete S.equip[v.model];
            delete S.equipForm[v.model];
          }
          place.parts = []; place.undo = []; place.redo = [];
          place.sel = null;
          toast(`✓ Eingebaut als Extra ${r.attached.map((a) => a.extra).join(', ')}${always.length ? ` · immer dran: ${always.join(', ')}` : ''}`, 'ok', 9000);
          await reanalyze();
          updateStatus();
          render(true);
        },
      }, '🔧 Fest einbauen'),
      h('button.btn', { onclick: () => { placeStep(place); place.parts = []; place.sel = null; render(true); } }, 'Alle verwerfen'),
      h('span.muted.small', 'Tipp: Blaulicht-Punkte für einen neuen Lichtbalken setzt du danach unten unter „Blaulicht-Punkte & Extras im Modell ändern“.')));
    setTimeout(() => renderPlaceList(v, place), 0);
    return box;
  }

  async function viewEquip(v) {
    if (!v) return h('p', 'Fahrzeug nicht gefunden.');
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', '🚨 Blaulicht & Extras'), h('div.subtitle', `${v.displayName} · `, h('code', v.model)))));
    if (!v.hasMeta) {
      wrap.append(h('div.notice.warn', h('b', 'Replace-Fahrzeug: '),
        'Blaulicht und Fahrzeugtyp stehen in den Meta-Dateien des Fahrzeugs. Ein Replace benutzt die Metas von GTA – bitte zuerst in ein Addon umwandeln. ',
        h('button.btn.small', { onclick: () => convertDialog(v) }, '🔁 In Addon umwandeln')));
      return wrap;
    }
    let info = S.equip[v.model];
    if (!info) { info = await call('vehicle:equipInfo', { model: v.model }, { quiet: true }); if (info) S.equip[v.model] = info; }
    if (!info) { wrap.append(h('div.notice.warn', 'Die Fahrzeugdaten konnten nicht gelesen werden.')); return wrap; }
    const mi = info.modelInfo || { sirens: [], extras: [], glass: [] };
    const d0 = KIND_DEFAULTS[info.kind] || {};
    const f = S.equipForm[v.model] || (S.equipForm[v.model] = {
      kind: info.kind, lights: info.lights, siren: VehicleSirens.init(info, d0),
      sound: 'keep', extrasMode: info.extrasMode, extrasOn: [...info.extrasOn], sirenId: 0,
    });
    VehicleSirens.sync(info, f.siren, d0);
    const hidden = S.hiddenExtras[v.model] || (S.hiddenExtras[v.model] = new Set());
    const redraw = () => render(true);
    const bState = S.blender[v.model];

    // 3D-Vorschau mit Blaulicht-Markern und ausgeblendeten Extras
    const spec = carSpec(v);
    spec.main = { ...spec.main, hide: [...new Set([...(spec.main.hide || []), ...[...hidden].map(extraBone)])].sort() };
    const place = S.place[v.model] || (S.place[v.model] = { parts: [], sel: null });
    const pick = S.sirenPick[v.model] || (S.sirenPick[v.model] = { active: false, mirror: true, points: [] });
    const vp = place.parts.length ? placeViewer(v, spec, place) : viewerPanel(spec);
    let sirenBox = null;
    const showLight = (n) => { f.siren.sel = n; if (sirenBox) { sirenBox.redraw(); const row = sirenBox.querySelector(`[data-n="${n}"]`); if (row) row.scrollIntoView({ block: 'nearest', behavior: 'smooth' }); } else sirenView.draw(); };
    const sirenView = !place.parts.length && mi.sirens.length ? VehicleSirens.attach(vp, v, info, f.siren, () => f.lights, showLight) : { draw() {}, ready() {}, mirrorOf: () => null };
    if (!place.parts.length && vp) { if (mi.sirens.length) vp.classList.add('tall'); vp._afterLoad = (V) => { sirenPickSync(V, pick, v); sirenView.ready(); }; }
    wrap.append(vp);
    wrap.append(placePanel(v, info, place));
    if (bState === 'open') wrap.append(h('div.notice.info', 'Das Fahrzeug ist in Blender geöffnet. Nach „Speichern & zurück zum GTA Tool“ erscheinen neue Blaulicht-Punkte und Extras hier automatisch.'));
    if (info.modelError) wrap.append(h('div.notice.warn', `Modell: ${info.modelError}`));

    // ---- Fahrzeugtyp
    wrap.append(h('div.section',
      h('div.section-head', h('h3', 'Fahrzeugtyp')),
      h('p.muted.small', 'Bestimmt, wie GTA das Fahrzeug behandelt: Einsatzfahrzeuge haben Sirene, Polizeifahrzeuge melden Verbrechen und zählen für die Fahndung.'),
      equipSelect(KINDS, f.kind, (k) => {
        const d = KIND_DEFAULTS[k] || {};
        f.kind = k;
        if (d.lights !== undefined) f.lights = d.lights;
        if (d.colors && (!info.siren || info.sirenOurs)) { f.siren.colors = d.colors; f.siren.pattern = d.pattern; VehicleSirens.rebuild(info, f.siren); }   // fremde Muster bleiben
        f.sound = d.sound && d.sound !== 'keep' && info.audio !== d.sound ? d.sound : 'keep';
        if (k === 'civil' && info.origAudio && info.origAudio !== info.audio) f.sound = 'orig';
        redraw();
      })));

    // ---- Blaulicht
    const pts = mi.sirens.length;
    const lightBox = h('div.section',
      h('div.section-head', h('h3', 'Blaulicht')),
      h('div.muted.small', pts
        ? `Das Modell hat ${pts} Blaulicht-Punkt${pts === 1 ? '' : 'e'} (${mi.sirens.map((x) => x.number).join(', ')})${mi.glass.length ? ` und ${mi.glass.length} leuchtende Gläser` : ''}. In der Vorschau blinken sie wie im Spiel.`
        : 'Das Modell hat noch keine Blaulicht-Punkte.'),
      h('label.check', h('input', { type: 'checkbox', checked: f.lights || null, onchange: (e) => { f.lights = e.target.checked; redraw(); } }),
        h('span', h('b', 'Blaulicht einschalten'), h('br'), h('span.muted.small', 'Ausschalten entfernt nur das Licht – das Modell (z. B. der Lichtbalken) bleibt. Ganz entfernen: unten unter „Blaulicht-Punkte & Extras im Modell ändern“.'))));
    if (f.lights) {
      lightBox.append(sirenBox = VehicleSirens.panel(v, info, f.siren, sirenView),
        h('div.mount-grid', h('label.mount-item', h('span.muted.small', `Sirenen-Ton (jetzt: ${info.audio || '–'})`), equipSelect(SOUNDS, f.sound, (x) => { f.sound = x; }))),
      h('p.muted.small', 'Hinweis: Der Sirenen-Ton gehört in GTA zum Fahrzeug-Sound – wer ihn ändert, ändert auch den Motorsound. „Nicht ändern“ lässt den Sound, wie er ist (viele Server nutzen ein eigenes Sirenen-Script).'));
      if (!pts) lightBox.append(h('div.notice.warn', 'Ohne Blaulicht-Punkte leuchtet nichts. Setze sie unten per Klick in der 3D-Ansicht – die Einstellungen hier werden trotzdem gespeichert.'));
    }
    lightBox.append(h('details',
      h('summary.muted.small', 'Erweitert'),
      h('label.mount-item', h('span.muted.small', `Sirenen-ID (0 = automatisch${info.sirenId ? `, jetzt ${info.sirenId}` : ''})`),
        h('input.num', { type: 'number', min: 0, max: 255, value: f.sirenId || 0, oninput: (e) => { f.sirenId = Number(e.target.value) || 0; } })),
      h('p.muted.small', 'Jedes Blaulicht-Muster braucht auf dem Server eine eigene Nummer (1–255). 0–20 benutzt GTA selbst; das Tool wählt automatisch eine freie ab 100. Nur ändern, wenn sich zwei Fahrzeuge auf deinem Server in die Quere kommen.')));
    wrap.append(lightBox);

    // ---- Extras
    const exBox = h('div.section', h('div.section-head', h('h3', `Extras (${mi.extras.length})`)));
    if (!mi.extras.length) exBox.append(h('p.muted', 'Das Modell hat keine Extras. Neue Extras (z. B. Lichtbalken, Rammschutz, Antenne) baust du oben unter „Teile aufs Auto setzen“ ein.'));
    else {
      exBox.append(h('p.muted.small', 'Extras sind Teile, die im Spiel an- und abgeschaltet werden können (z. B. Lichtbalken, Trennwand, Rammschutz). Das Auge blendet sie nur in der Vorschau aus.'),
        h('label.mount-item', h('span.muted.small', 'Beim Spawnen'), equipSelect([
          ['random', 'Zufällig (GTA-Standard)'], ['all', 'Alle immer an'], ['fixed', 'Ausgewählte immer an'],
        ], f.extrasMode, (x) => { f.extrasMode = x; redraw(); })));
      exBox.append(h('div.list', mi.extras.map((x) => h('div.list-row',
        h('button.btn.small', { title: 'In der Vorschau ein-/ausblenden', onclick: () => { if (hidden.has(x.number)) hidden.delete(x.number); else hidden.add(x.number); redraw(); } }, hidden.has(x.number) ? '🙈' : '👁'),
        h('div.grow', h('div.name', `Extra ${x.number}`), h('div.muted.small', `${x.name} · Position ${x.pos.map((n) => n.toFixed(2)).join(' / ')}${x.switchable ? '' : ' · ⚠ ohne eigene Kollision – im Spiel evtl. nicht schaltbar'}`)),
        f.extrasMode === 'fixed' ? h('label.check.small', h('input', {
          type: 'checkbox', checked: f.extrasOn.includes(x.number) || null,
          onchange: (e) => { f.extrasOn = e.target.checked ? [...new Set([...f.extrasOn, x.number])] : f.extrasOn.filter((n) => n !== x.number); },
        }), ' immer an') : null))));
      exBox.append(h('p.muted.small', 'Nicht gewählte Extras sind zufällig und lassen sich im Spiel per Menü oder Script schalten. Damit ein Extra nie erscheint: unten entfernen.'));
    }
    wrap.append(exBox);

    // ---- Übernehmen
    wrap.append(h('div.row.gap-s.wrap', { style: { margin: '12px 0' } },
      h('button.btn.primary', {
        onclick: async () => {
          const moves = Object.entries(f.siren.move).map(([name, pos]) => ({ name, pos }));
          if (moves.length && !await call('vehicle:setPoints', { model: v.model, points: moves }, { busyText: 'Blaulicht-Punkte werden verschoben …' })) return;
          if (moves.length) { f.siren.move = {}; previewChanged(); }
          const settings = {
            kind: f.kind, ...VehicleSirens.payload(info, f.siren, f.lights, f.sirenId),
            sirenSound: f.lights || f.sound === 'orig' ? f.sound : 'keep', sirenId: f.sirenId || 0,
            extrasMode: mi.extras.length ? f.extrasMode : 'keep', extrasOn: f.extrasOn,
          };
          const r = await call('vehicle:equipApply', { model: v.model, settings }, { busyText: 'Wird gespeichert …' });
          if (!r) return;
          S.equip[v.model] = r.info;
          delete S.equipForm[v.model];
          S.dirty = true;
          for (const w of r.warnings || []) toast(w, 'warn', 10000);
          toast(r.changed.length || moves.length ? `✓ Gespeichert (${[...r.changed.map(base), ...(moves.length ? ['Modell'] : [])].join(', ')})${r.sirenId ? ` · Sirenen-ID ${r.sirenId}` : ''}` : 'Keine Änderung nötig.');
          await reanalyze();
          updateStatus();
          redraw();
        },
      }, '✓ Übernehmen'),
      h('button.btn', { onclick: () => { delete S.equipForm[v.model]; redraw(); } }, 'Zurücksetzen'),
      h('span.muted.small', 'Danach wie gewohnt „Als FiveM-Resource exportieren“ – Polizei, Rettung usw. sind dann fertig eingestellt.')));

    // ---- Modell ändern (ohne Blender)
    wrap.append(modelEditPanel(v, mi, pick, place, bState));
    return wrap;
  }

  /** Punktwahl in der 3D-Ansicht an den aktuellen Zustand anpassen. */
  function sirenPickSync(V, pick, v) {
    const pts = [];
    for (const p of pick.points) { pts.push(p); if (pick.mirror && Math.abs(p[0]) > 0.02) pts.push([-p[0], p[1], p[2]]); }
    V.setPointMarkers(pts);
    V.pickPoint(pick.active ? (pt) => {
      pick.points.push(pt);
      sirenPickSync(V, pick, v);
      const list = document.getElementById('vs-siren-pending');
      if (list) list.replaceWith(sirenPendingList(v, pick));
      const btns = document.getElementById('vs-siren-buttons');
      if (btns) btns.replaceWith(sirenButtons(v, pick, pick.busy, pick.free));
    } : null);
  }

  function sirenCount(pick) {
    return pick.points.reduce((a, p) => a + (pick.mirror && Math.abs(p[0]) > 0.02 ? 2 : 1), 0);
  }

  function sirenPendingList(v, pick) {
    const n = sirenCount(pick);
    return h('div#vs-siren-pending', pick.points.length
      ? h('div',
        h('div.list', pick.points.map((p, i) => h('div.list-row',
          h('span', '🔵'),
          h('div.grow', h('div.name', `Punkt ${i + 1}`),
            h('div.muted.small', `X ${p[0].toFixed(2)} · Y ${p[1].toFixed(2)} · Z ${p[2].toFixed(2)}${pick.mirror && Math.abs(p[0]) > 0.02 ? ' (+ gespiegelt)' : ''}`)),
          h('button.btn.small', { title: 'Punkt verwerfen', onclick: () => { pick.points.splice(i, 1); render(true); } }, '✕')))),
        h('div.muted.small', `${n} neue${n === 1 ? 'r' : ''} Blaulicht-Punkt${n === 1 ? '' : 'e'} – gelb markiert in der 3D-Ansicht`))
      : h('p.muted.small', pick.active
        ? 'Jetzt in der 3D-Ansicht oben auf die Stelle klicken, an der ein Licht sitzen soll (z. B. auf den Lichtbalken). Drehen geht weiter mit gedrückter Maustaste.'
        : 'Noch keine neuen Punkte.'));
  }

  function sirenButtons(v, pick, busy, free) {
    return h('div#vs-siren-buttons.row.gap-s.wrap',
      h(`button.btn${pick.active ? '.primary' : ''}`, {
        disabled: busy || free <= 0 || null,
        onclick: () => { pick.active = !pick.active; render(true); },
      }, pick.active ? '✋ Punkte setzen beenden' : '➕ Punkte per Klick setzen'),
      h('label.row.gap-s', h('input', { type: 'checkbox', checked: pick.mirror || null, onchange: (e) => { pick.mirror = e.target.checked; render(true); } }), 'gespiegelt (links + rechts)'),
      pick.points.length ? h('button.btn.primary', {
        disabled: busy || null,
        onclick: async () => {
          if (sirenCount(pick) > free) { toast(`GTA erlaubt höchstens 20 Blaulicht-Punkte – frei sind noch ${free}.`, 'error', 8000); return; }
          const r = await call('vehicle:addSirens', { model: v.model, points: pick.points, mirror: pick.mirror }, { busyText: 'Blaulicht-Punkte werden eingebaut …' });
          if (!r) return;
          pick.points = []; pick.active = false;
          await VehicleSirens.refit(v);
          await modelChanged(v, `✓ Blaulicht-Punkte angelegt: ${r.sirens.join(', ')}. Farben und Muster stellst du oben ein.`);
        },
      }, '✓ Punkte einbauen') : null,
      pick.points.length ? h('button.btn', { onclick: () => { pick.points = []; render(true); } }, 'Verwerfen') : null);
  }

  function modelEditPanel(v, mi, pick, place, bState) {
    const busy = bState === 'open';
    const box = h('div.section',
      h('div.section-head', h('h3', '🛠 Blaulicht-Punkte & Extras im Modell ändern')),
      h('p.muted.small', 'Direkt hier im Tool – ohne Blender. Vorher wird jeweils eine Sicherung angelegt.'));
    if (busy) box.append(h('div.notice.info', 'Das Fahrzeug ist gerade in Blender geöffnet – bitte dort zuerst „Speichern & zurück“ und Blender schließen.'));

    // Blaulicht-Punkte
    const free = 20 - mi.sirens.length;
    pick.free = free; pick.busy = busy;
    box.append(h('h4', `🔵 Blaulicht-Punkte (${mi.sirens.length} von 20)`));
    if (place.parts.length) box.append(h('p.muted.small', 'Erst die Teile oben fest einbauen oder verwerfen – dann kannst du hier Punkte setzen.'));
    else {
      box.append(sirenButtons(v, pick, busy, free));
      box.append(sirenPendingList(v, pick));
    }
    if (mi.sirens.length) box.append(h('div.row.gap-s', { style: { marginTop: '6px' } }, h('button.btn.small', {
      disabled: busy || null,
      onclick: async () => {
        if (!await UI.confirm('Alle Blaulichter entfernen?', `Alle ${mi.sirens.length} Blaulicht-Punkte und leuchtenden Gläser (siren…) werden aus dem Modell gelöscht – samt den Leuchten, die daran hängen.`, 'Entfernen')) return;
        const r = await call('vehicle:removeSirens', { model: v.model }, { busyText: 'Blaulichter werden entfernt …' });
        if (r) await modelChanged(v, `✓ ${r.removed} Blaulicht-Bones entfernt.`);
      },
    }, '🗑 Alle Blaulichter entfernen')));

    // Extras
    box.append(h('h4', { style: { marginTop: '14px' } }, `🧩 Extras im Modell (${mi.extras.length} von 14)`));
    if (!mi.extras.length) box.append(h('p.muted.small', 'Keine Extras. Eigene Teile baust du oben unter „Teile aufs Auto setzen“ als Extra ein.'));
    else box.append(h('div.list', mi.extras.map((x) => h('div.list-row',
      h('span', '🧩'),
      h('div.grow', h('div.name', `Extra ${x.number}`), h('div.muted.small', `${x.name}${x.switchable ? '' : ' · ohne eigene Kollision (im Spiel evtl. nicht schaltbar)'}`)),
      h('button.btn.small', {
        disabled: busy || null,
        onclick: async () => {
          if (!await UI.confirm(`Extra ${x.number} entfernen?`, 'Das Teil wird samt Kollision aus dem Modell gelöscht – auch alles, was daran hängt (beim GTA-Polizeiauto z. B. der Lichtbalken mit seinen Blaulichtern).', 'Entfernen')) return;
          const r = await call('vehicle:removeExtra', { model: v.model, number: x.number }, { busyText: `Extra ${x.number} wird entfernt …` });
          if (r) await modelChanged(v, `✓ Extra ${x.number} entfernt (${r.removed} Bones).`);
        },
      }, '🗑 Entfernen')))));

    // Blender nur noch optional
    box.append(h('details', { style: { marginTop: '14px' } },
      h('summary.muted.small', 'Freies Modellieren (optional, mit Blender + Sollumz)'),
      h('p.muted.small', 'Nur nötig, wenn du die Form selbst verändern willst. Nach „Speichern & zurück zum GTA Tool“ wird alles automatisch übernommen.'),
      h('button.btn.small', { disabled: busy || null, onclick: () => blender(v.model, v.ytds) }, busy ? 'In Blender geöffnet' : '🧊 In Blender öffnen')));
    return box;
  }

  /** Was die Licht-Ansicht (vehiclelamps.js) vom Vehicle Studio braucht. */
  const logoCtx = { viewerPanel, carSpec, changed: async () => { S.dirty = true; S.texCache = {}; previewChanged(); updateStatus(); await render(true); } };
  const paintCtx = {
    viewerPanel, carSpec, ytds: (v) => [mainYtd(v), ...v.ytds.filter((y) => y !== mainYtd(v))].filter(Boolean), ensure: async (v) => await ensureVanilla() || v.hasMeta,
    painted: async (v, blank) => { liveDone.onApplied(); await reanalyze(); if (S.liveryFor === v.model || blank) { S.liveryFor = v.model; S.liveryShown = blank || undefined; } renderTree(); await render(true); },
  };
  const tuningCtx = {
    viewerPanel, carSpec, placeViewer, renderList: renderPlaceList, render: () => render(true), convert: (v) => convertDialog(v),
    pick: (v, info, place) => placePickDialog(v, info, place),
    place: (v) => S.tuningPlace[v.model] || (S.tuningPlace[v.model] = { parts: [], sel: null }),
    changed: async () => { S.dirty = true; previewChanged(); await reanalyze(); renderTree(); updateStatus(); await render(true); },
  };
  const lampCtx = {
    viewer: (v) => viewerPanel(carSpec(v)), changed: (v, msg) => modelChanged(v, msg), convert: (v) => convertDialog(v),
    inBlender: (v) => S.blender[v.model] === 'open', session: () => S.model,
    metaChanged: async (msg) => { S.dirty = true; toast(msg, 'ok', 7000); await reanalyze(); updateStatus(); render(true); },
  };

  async function modelChanged(v, msg) {
    S.dirty = true;
    previewChanged();
    delete S.equip[v.model];
    toast(msg, 'ok', 9000);
    await reanalyze();
    updateStatus();
    render(true);
  }

  // ---------------------------------------------------------------- Meta / Sonstiges

  function viewMeta() {
    return h('div',
      h('div.content-head', h('div.title-block', h('h1', 'Meta-Dateien'), h('div.subtitle', 'Werden beim Export automatisch in die fxmanifest.lua eingetragen.'))),
      h('div.list', S.model.dataFiles.map((f) => h('div.list-row', h('span', '📝'), h('div.grow', h('div.name', base(f)), h('div.muted.small', f))))));
  }

  function viewOther(file) {
    return h('div',
      h('div.content-head', h('div.title-block', h('h1', base(file)))),
      h('div.actions', action('💾', 'Datei exportieren', 'Kopie speichern', async () => {
        const r = await call('file:export', { file });
        if (r) toast(`Gespeichert: ${r.file}`);
      })));
  }

  // ================================================================ Blender

  async function blender(model, ytds) {
    const r = await call('model:blender', { model, ytds }, { busyText: `${model} wird für Blender vorbereitet …` });
    if (!r) return;
    S.blender[model] = 'open';
    toast(`Blender startet mit ${model}. Zum Übernehmen in Blender: Seitenleiste (N) → „GTA Tool“ → „Speichern & zurück“.`, 'info', 10000);
    render(true);
  }

  async function onBlender({ model, state, error, files, studio, warnings, textures }) {
    if (studio || (S.model && !S.model.vehicles.some((v) => v.model === model || v.parts.some((p) => p.name === model)) && state !== 'closed')) return;
    if (state === 'applied') {
      S.dirty = true;
      S.blender[model] = 'open';
      S.texCache = {};
      delete S.equip[model];
      previewChanged();
      UI.blenderDone({ textures, warnings }, `Aus Blender übernommen: ${(files || []).join(', ')}`);
      await reanalyze();
      updateStatus();
      if (App.view === 'vehicles') render(true);
    } else if (state === 'error') {
      toast(`Blender (${model}): ${error}`, 'error');
    } else if (state === 'closed') {
      delete S.blender[model];
      if (App.view === 'vehicles' && S.model) render(true);
    }
  }

  function updateStatus() {
    if (!S.model) return;
    const v = S.model.vehicles.length, p = S.model.vehicles.reduce((a, x) => a + x.parts.length, 0);
    $('vs-status-text').textContent = `${v} Fahrzeug${v === 1 ? '' : 'e'} · ${p} Tuningteile · ${S.model.isReplace ? 'Replace' : 'Addon'}${S.dirty ? ' · ● Änderungen nicht exportiert' : ''}`;
  }

  // ================================================================ FiveM-Export

  const changeIcon = { neu: '➕', gelöscht: '🗑', umbenannt: '✏', Einträge: '📝', geändert: '🔁' };
  async function exportDialog() {
    if (!S.model) return;
    const info = await call('pack:info', {}, { quiet: true });
    if (info && info.packs.length) packDialog(info); else resourceDialog([]);
  }

  /** Autos aus einem Pack auf dem Server: Änderungen wieder an ihren Platz im Pack schreiben. */
  function packDialog(first) {
    let info = first;
    const include = new Set(), body = h('div');
    const changed = () => info.packs.filter((p) => p.changes.length);
    const draw = () => {
      body.replaceChildren(
        h('p.muted', 'Im Pack auf dem Server wird nur ersetzt, was du geändert hast. Alle anderen Autos bleiben, wie sie sind. Vorher wird alles Betroffene auf deinem PC gesichert.'),
        ...info.packs.map((p) => h('div.pack-back',
          h('h3', `📦 ${p.name}`), h('p.muted.small', `${p.serverName || 'Server'} · ${p.remote}`),
          h('p', p.cars.map((c) => h('span.pill', c.old ? `${c.old} → ${c.model}` : c.isNew ? `${c.model} (neu im Pack)` : c.model))),
          p.changes.length
            ? h('div.list', p.changes.map((c) => h('div.list-row', h('span', changeIcon[c.what] || '🔁'), h('div.grow', h('div.name', c.name), c.info ? h('div.muted.small', c.info) : null), h('span.muted.small', c.what === 'Einträge' ? 'nur diese Einträge' : c.what))))
            : h('div.notice.info', 'Hier hast du noch nichts geändert.'))),
        ...info.foreign.map((m) => h('label.check', h('input', { type: 'checkbox', checked: include.has(m) || null, onchange: async (e) => { e.target.checked ? include.add(m) : include.delete(m); info = await call('pack:info', { include: [...include] }) || info; draw(); } }), ` „${m}“ stammt nicht aus dem Pack. Auch dort hineinlegen`)));
    };
    draw();
    modal({
      title: 'Zurück ins Pack', wide: true, body,
      buttons: [
        { label: 'Abbrechen' },
        { label: '📦 Als eigene Resource …', onClick: () => { resourceDialog(info.packs); } },
        {
          label: '⬆ Zurück ins Pack', primary: true,
          onClick: async () => {
            const todo = changed(), done = [];
            if (!todo.length) { toast('Du hast noch nichts geändert.', 'warn'); return true; }
            for (const p of todo) {
              let r = await call('pack:back', { key: p.key, include: [...include] }, { busyText: 'Änderungen werden zusammengestellt …' });
              if (!r) return true;
              if (r.nothing || !(r.puts.length + r.dels.length)) { done.push({ r: { ...r, name: p.name, remote: p.remote, serverName: p.serverName, warnings: r.warnings || [] }, up: null }); continue; }
              r = await Sftp.shrinkStep(r);
              const up = await call('pack:upload', {}, { busyText: 'Wird ins Pack geschrieben …' });
              if (!up) return true;
              done.push({ r, up });
            }
            S.dirty = false; S.equip = {}; S.equipForm = {};
            await reanalyze();
            renderAll();
            packResult(done);
            return false;
          },
        },
      ],
    });
  }

  function packResult(done) {
    const backups = done.filter((d) => d.up && d.up.backup).map((d) => d.up.backup);
    modal({
      title: '✓ Pack aktualisiert',
      body: h('div', done.map(({ r, up }) => h('div.pack-back',
        h('h3', `📦 ${r.name}`), h('p.muted.small', `${r.serverName || 'Server'} · ${r.remote}`),
        up ? h('div.cards', h('div.card', h('div.k', 'Ersetzt'), h('div.v', String(up.replaced))), h('div.card', h('div.k', 'Neu'), h('div.v', String(up.added))), h('div.card', h('div.k', 'Gelöscht'), h('div.v', String(up.deleted))), h('div.card', h('div.k', 'Hochgeladen'), h('div.v', Sftp.fmtSize(up.bytes))))
          : h('p', 'Auf dem Server war schon alles aktuell.'),
        warningsBox(r.warnings),
        h('div.notice.info', 'Damit alle die Änderung sehen: Server neu starten oder ', h('code', `restart ${r.name}`), ' eingeben und neu verbinden.'))),
      backups.length ? h('p.muted', '💾 Die vorherige Fassung wurde gesichert: ', backups.map((b) => h('code', b))) : null),
      buttons: [...(backups.length ? [{ label: '💾 Sicherung öffnen', onClick: () => { call('shell:open', { target: backups[0] }); return true; } }] : []), { label: 'Schließen', primary: true }],
    });
  }

  async function resourceDialog(packs) {
    const settings = await call('settings:get');
    const defName = S.model.vehicles.length === 1 ? S.model.vehicles[0].model : (S.model.sources[0] || 'fahrzeuge');
    const orig = await Sftp.originalName();
    const nameIn = h('input', { type: 'text', value: orig || defName });
    const dirIn = h('input', { type: 'text', value: (settings && (settings.lastResourceDir || settings.lastExportDir)) || '', placeholder: 'Bitte Ordner wählen …' });
    const preview = h('div.hint');
    const upd = () => { preview.textContent = dirIn.value ? `Wird erstellt: ${dirIn.value.replace(/[\\/]$/, '')}\\${nameIn.value.trim().replace(/[^\x21-\x7E]|[<>:"/\\|?*]/g, '_').replace(/\.+$/, '')}` : ''; };
    nameIn.addEventListener('input', upd); dirIn.addEventListener('input', upd); upd();
    const localField = h('div.field', h('label', 'Zielordner'), h('div.input-row', dirIn, h('button.btn', {
      onclick: async () => { const r = await call('dialog:open', { kind: 'outdir' }); if (r && r[0]) { dirIn.value = r[0]; upd(); } },
    }, 'Durchsuchen …')), preview);
    const target = Sftp.targetField(localField, dirIn);
    modal({
      title: 'Als FiveM-Resource exportieren',
      body: h('div',
        h('p.muted', 'Erstellt einen fertigen Resource-Ordner (fxmanifest.lua, stream, data) – auf deinem PC oder direkt auf deinem Server. Danach in der server.cfg „ensure <name>“ eintragen.'),
        Sftp.keepNotice(orig),
        h('div.field', h('label', 'Name der Resource'), nameIn, h('div.hint', orig ? 'Gleicher Name = die Resource wird aktualisiert. Anderer Name = neue Resource.' : 'Am besten nur Buchstaben, Zahlen, „_“ und „-“.')),
        target.el,
        localField),
      buttons: [
        { label: 'Abbrechen' },
        {
          label: '📦 Exportieren', primary: true,
          onClick: async () => {
            const resourceName = nameIn.value.trim();
            if (packs.some((p) => p.name.toLowerCase() === resourceName.toLowerCase())) { toast(`„${resourceName}“ heißt das ganze Pack auf dem Server. Damit würde es durch deine Auswahl ersetzt. Nimm einen anderen Namen oder „Zurück ins Pack“.`, 'error', 12000); return true; }
            const r = await Sftp.runExport(target.get(), resourceName,
              (outDir) => call('fivem:export', { outDir, resourceName }, { busyText: 'FiveM-Resource wird erstellt …' }));
            if (!r) return true;
            S.dirty = false;
            updateStatus();
            exportResult(r);
            return false;
          },
        },
      ],
    });
  }

  function exportResult(r) {
    modal({
      title: '✓ Export fertig',
      body: h('div',
        h('p', 'Die Resource wurde erstellt:'),
        Sftp.resultPath(r),
        h('div.cards',
          h('div.card', h('div.k', 'Stream-Dateien'), h('div.v', String(r.streamFiles))),
          h('div.card', h('div.k', 'Meta-Dateien'), h('div.v', String(r.metaFiles))),
          r.vehicles.length ? h('div.card', h('div.k', 'Spawn-Namen'), h('div.v', r.vehicles.join(', '))) : null),
        warningsBox(r.warnings),
        h('div.notice.info', r.remote ? 'Auf dem Server: in server.cfg ' : 'Auf dem Server: Ordner nach „resources“ kopieren → in server.cfg ', h('code', `ensure ${base(r.folder)}`), ' → Server neu starten.')),
      buttons: Sftp.resultButtons(r),
    });
  }

  return {
    _state: S, get cars() { return S.model ? S.model.vehicles : []; },
    init, show, open, openServer,
    serverTip: 'Tipp: Bei einem Autopack den Pack-Ordner anhaken. Du wählst dann aus, welches Auto geladen wird.',
    refreshPreview: () => { previewChanged(); return render(true); },
    get dirty() { return S.dirty; },
  };
})();
