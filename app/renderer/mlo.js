'use strict';
// MLO Studio: Interiors anzeigen, Objekte verschieben/drehen/einfügen/löschen, Kollisionen, Texturen, Blender, YMAP-Platzierung, Export

const MloStudio = (() => {
  const { h, call, toast, modal, kb, base } = UI;

  const S = {
    model: null,        // mlo.analyze
    sel: { type: 'overview' },
    mloKey: null,
    scene: null,        // mlo.scene
    entityId: null,
    picked: [],         // alle ausgewählten Objekte (Umschalt-Klick)
    showCollision: false,
    room: -1,
    furn: { open: false, room: -1, preset: 'wohnung', level: 2, seed: 1, info: null },
    filter: '',
    dirty: false,
    version: {},        // Archetyp/Datei → Version (für 3D-Cache)
    texCache: {},
    blender: {},
    viewerBusy: false,  // ein Dialog (Karte/3D-Welt) benutzt gerade das 3D-Fenster
    walk: [],           // begehbar gemachte Häuser, Wohnwagen … (Pläne dieser Sitzung)
  };
  const $ = (id) => document.getElementById(id);
  const glbCache = new Map();

  // ================================================================ Grundgerüst

  function init() {
    document.querySelectorAll('[data-mopen]').forEach((b) => b.addEventListener('click', () => (b.dataset.mopen === 'multi' ? multiFolderDialog(false) : pickAndOpen(b.dataset.mopen, false))));
    $('ms-add').addEventListener('click', () => modal({
      title: 'Weitere Dateien hinzufügen',
      body: h('div',
        h('p.muted', 'Alles kommt zum bereits Geöffneten dazu: z. B. der zweite Ordner eines aufgeteilten Interiors, ein weiteres MLO oder eigene Props.'),
        h('p.muted.small', 'Beim Export landet alles zusammen in einer Resource.')),
      buttons: [{ label: '✨ Neues Interior', onClick: () => newMloDialog() },
        { label: '🚪 Gebäude begehbar', onClick: () => walkDialog() },
        { label: '🌐 Vom Server (SFTP/FTP)', onClick: () => Sftp.importTo(MloStudio, true) },
        { label: '🗜 ZIP / RAR', onClick: () => pickAndOpen('archive', true) },
        { label: '📄 Dateien öffnen', onClick: () => pickAndOpen('files', true) },
        { label: '📁 Ordner hinzufügen', primary: true, onClick: () => pickAndOpen('folder', true) }],
    }));
    $('ms-new').addEventListener('click', () => newMloDialog());
    $('ms-walk').addEventListener('click', () => walkDialog());
    $('ms-close').addEventListener('click', closeAll);
    $('ms-export').addEventListener('click', exportDialog);
    const view = $('view-mlo');
    const dz = $('mdropzone');
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); });
    view.addEventListener('dragleave', (e) => { if (!view.contains(e.relatedTarget)) dz.classList.remove('over'); });
    view.addEventListener('drop', (e) => {
      e.preventDefault(); dz.classList.remove('over');
      const paths = [...e.dataTransfer.files].map((f) => window.api.pathForFile(f)).filter(Boolean);
      if (paths.length) open(paths, !!S.model);
    });
    window.api.on('tex:updated', ({ file, name }) => {
      if (App.view !== 'mlo' || !S.model) return;
      changedFile(file);
      toast(`Textur „${name}“ wurde übernommen.`);
      render(true);
    });
    window.api.on('blender', async ({ model, state, error, studio, name, warnings, textures, changed }) => {
      if (studio !== 'mlo') return;
      if (state === 'applied' && String(model).startsWith('newmlo:')) {
        S.blender[model] = 'open'; S.dirty = true; glbCache.clear(); S.texCache = {}; S.scene = null; S.entityId = null;
        await reanalyze();
        const mm = S.model && S.model.mlos.find((x) => x.name === name);
        if (mm) { S.mloKey = mm.key; S.sel = { type: 'mlo' }; }
        toast(`✓ Interior „${name}“ aus Blender übernommen.`);
        for (const w of warnings || []) toast(w, 'warn', 10000);
        if (App.view === 'mlo') renderAll();
        return;
      }
      if (state === 'applied') {
        S.blender[model] = 'open'; changedFile(model);
        for (const f of changed || []) changedFile(f);
        UI.blenderDone({ textures, warnings });
        await reanalyze();
        if (App.view === 'mlo') render(true);
      }
      else if (state === 'error') toast(`Blender: ${error}`, 'error');
      else if (state === 'closed') { delete S.blender[model]; if (App.view === 'mlo') render(true); }
    });
  }

  async function show() {
    S.lastMloShown = null;   // Kamera neu ausrichten – die 3D-Ansicht hat inzwischen evtl. ein anderes Studio benutzt
    await call('studio:set', { studio: 'mlo' }, { quiet: true });
    renderAll();
  }

  async function pickAndOpen(kind, add) {
    const paths = await call('dialog:open', { kind });
    if (paths && paths.length) await open(paths, add);
  }

  /** Mehrere Ordner auf einmal (z. B. ein MLO, dessen Dateien auf 2 Ordner aufgeteilt sind, oder 2 MLOs). */
  function multiFolderDialog(add) {
    const chosen = [];
    const list = h('div.list', { style: { minHeight: '60px', marginTop: '8px' } });
    const draw = () => {
      list.innerHTML = '';
      if (!chosen.length) { list.append(h('p.muted', { style: { padding: '10px' } }, 'Noch kein Ordner gewählt.')); return; }
      chosen.forEach((p, i) => list.append(h('div.list-row',
        h('span', '📁'), h('div.grow', h('div.name', base(p)), h('div.muted.small', p)),
        h('button.btn.small.ghost', { title: 'Entfernen', onclick: () => { chosen.splice(i, 1); draw(); } }, '✕'))));
    };
    draw();
    modal({
      title: '📁📁 Mehrere Ordner laden',
      body: h('div',
        h('p.muted', 'Für Interiors, deren Dateien auf mehrere Ordner aufgeteilt sind (z. B. „mlo_teil1“ und „mlo_teil2“), oder um mehrere MLOs zusammen zu öffnen. Alles wird zusammengeführt und beim Export zu einer Resource.'),
        h('button.btn', {
          onclick: async () => {
            const p = await call('dialog:open', { kind: 'folder' });
            for (const x of p || []) if (!chosen.some((c) => c.toLowerCase() === x.toLowerCase())) chosen.push(x);
            draw();
          },
        }, '➕ Ordner hinzufügen …'),
        list,
        h('p.muted.small', { style: { marginTop: '8px' } }, 'Tipp: Im Ordner-Fenster kannst du mit Strg+Klick auch mehrere Ordner auf einmal markieren.')),
      buttons: [
        { label: 'Abbrechen' },
        {
          label: 'Alle laden', primary: true,
          onClick: async () => {
            if (!chosen.length) { toast('Bitte mindestens einen Ordner hinzufügen.', 'warn'); return true; }
            await open(chosen.slice(), add);
            return false;
          },
        },
      ],
    });
  }

  async function open(paths, add) {
    if (!add && S.model && S.dirty && !await UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true })) return;
    const before = add && S.model ? S.model.mlos.length : 0;
    const m = await call('mlo:open', { paths, add }, { busyText: paths.length > 1 ? `${paths.length} Ordner/Dateien werden gelesen …` : 'Interior wird gelesen …' });
    if (!m) return;
    S.model = m;
    if (!add) { S.dirty = false; S.version = {}; glbCache.clear(); S.texCache = {}; S.scene = null; S.entityId = null; S.sources = []; }
    else { glbCache.clear(); S.texCache = {}; S.scene = null; S.entityId = null; } // neue Dateien können fehlende Modelle/Texturen liefern
    S.sources = [...(S.sources || []), ...paths];
    for (const n of m.notes || []) toast(n, 'info', 15000);
    if (m.notes && m.notes.length) S.dirty = true;
    const dup = m.warnings.filter((w) => w.includes('doppelt'));
    if (dup.length) toast(dup.length === 1 ? dup[0] : `${dup.length} Dateien kommen in mehreren Ordnern vor – jeweils die zuletzt geladene wird verwendet (Details in der Übersicht).`, 'warn', 10000);
    if (!m.mlos.length) toast('Kein Interior (MLO) gefunden – Modelle, Texturen und Kollisionen lassen sich trotzdem bearbeiten.', 'warn', 8000);
    // beim Hinzufügen beim aktuellen Interior bleiben (außer es kam ein neues dazu → das neue zeigen)
    const keep = add && m.mlos.find((x) => x.key === S.mloKey);
    if (add && m.mlos.length > before && before > 0) {
      const fresh = m.mlos.find((x) => !S.knownMlos || !S.knownMlos.includes(x.key));
      S.mloKey = (fresh || keep || m.mlos[0]).key;
      toast(`✓ Jetzt ${m.mlos.length} Interiors geladen – links in der Liste umschalten.`, 'ok', 7000);
    } else if (keep) {
      S.mloKey = keep.key;
      toast(`✓ ${paths.length > 1 ? `${paths.length} Ordner` : base(paths[0])} hinzugefügt.`);
    } else S.mloKey = m.mlos[0] ? m.mlos[0].key : null;
    S.knownMlos = m.mlos.map((x) => x.key);
    S.sel = S.mloKey ? { type: 'mlo' } : { type: 'overview' };
    await ensureCatalog();
    await loadWalk();
    renderAll();
    if (m.ymaps.length) await convertOld(false);
  }

  /**
   * Frühere Fassungen haben beim Begehbarmachen Original-Karten von GTA umgeschrieben. Die ersetzen im Spiel die ganze Karte dort.
   * Steckt so etwas in der geöffneten Resource, nach Rückfrage umwandeln. false = es bleibt etwas zum Umwandeln übrig.
   */
  async function convertOld(exporting) {
    const o = await call('mlo:oldMaps', null, { busyText: 'Karten-Dateien werden geprüft …' });
    if (!o || !o.files.length) return true;
    const n = (k, one, many) => (k === 1 ? `1 ${one}` : `${k} ${many}`);
    const ok = await UI.confirm('Alte Karten-Dateien umwandeln?',
      h('div',
        h('p', `In dieser Resource ${o.files.length === 1 ? 'steckt eine Original-Karte' : `stecken ${o.files.length} Original-Karten`} von GTA, die eine ältere Fassung dieses Tools umgeschrieben hat. ${o.files.length === 1 ? 'Sie ersetzt' : 'Sie ersetzen'} im Spiel die echte Karte dieser Gegend und ${o.files.length === 1 ? 'verträgt' : 'vertragen'} sich nicht mit anderen Resources und GTA-Updates.`),
        h('p.small', h('code', o.files.slice(0, 8).join(', ') + (o.files.length > 8 ? ' …' : ''))),
        h('p', `Beim Umwandeln ${o.objects.length === 1 ? 'kommt' : 'kommen'} ${n(o.objects.length, 'eigenes Objekt', 'eigene Objekte')} in eine eigene Karte, ${n(o.hidden.length, 'Original-Objekt blendet', 'Original-Objekte blendet')} ein kleines Skript aus. Die Original-Karten fallen aus dem Paket.`),
        exporting ? h('p', 'Ohne Umwandeln lässt sich die Resource nicht exportieren.') : null),
      'Umwandeln');
    if (!ok) { if (!exporting) toast('Nicht umgewandelt. Vor dem Export fragt das Tool noch einmal nach.', 'warn', 8000); return false; }
    const r = await call('mlo:convertMaps', null, { busyText: 'Karten-Dateien werden umgewandelt …' });
    if (!r) return false;
    S.dirty = true;
    await reanalyze();
    renderAll();
    toast(`✓ Umgewandelt: ${r.removed.length === 1 ? '1 Original-Karte ist' : `${r.removed.length} Original-Karten sind`} aus dem Paket raus. Bitte die Resource neu exportieren.`, 'ok', 12000);
    return true;
  }

  async function ensureCatalog() {
    const st = await call('props:status', {}, { quiet: true });
    if (st && st.built) return;
    const ok = await UI.confirm('GTA-Objekte einlesen',
      'Interiors benutzen meist Original-Objekte aus GTA (Möbel, Pflanzen …). Damit sie angezeigt und neu eingefügt werden können, liest das Tool einmalig die Objektliste aus deiner GTA-Installation (wenige Sekunden).', 'Einlesen');
    if (!ok) return;
    const r = await call('props:build', {}, { busyText: 'GTA-Objekte werden gelesen …' });
    if (r) toast(`${r.archetypes.toLocaleString('de-DE')} GTA-Objekte eingelesen.`);
  }

  async function reanalyze() { const m = await call('mlo:analyze'); if (m) S.model = m; await loadWalk(); }

  async function loadWalk() { const r = await call('walkin:list', null, { quiet: true }); S.walk = r ? r.plans : []; }

  async function closeAll() {
    if (S.dirty && !await UI.confirm('Schließen?', 'Nicht exportierte Änderungen gehen verloren. Wirklich schließen?', 'Schließen', { danger: true })) return;
    await call('session:close');
    Object.assign(S, { model: null, sel: { type: 'overview' }, mloKey: null, scene: null, entityId: null, dirty: false, sources: [], knownMlos: null, walk: [] });
    if (window.Viewer3D) window.Viewer3D.sceneClear();
    renderAll();
  }

  function changedFile(file) {
    const name = base(file).replace(/\.[^.]+$/, '');
    S.version[name] = (S.version[name] || 0) + 1;
    for (const k of [...glbCache.keys()]) if (k.startsWith(name + '|')) glbCache.delete(k);
    delete S.texCache[file];
    // Archetypen, deren Texturdatei geändert wurde, ebenfalls neu laden
    if (S.scene) for (const a of S.scene.archetypes) if (a.ytds.some((y) => y === file) || a.model === file) { S.version[a.name] = (S.version[a.name] || 0) + 1; }
    S.dirty = true;
    updateStatus();
  }

  // ================================================================ Rendering

  function renderAll() {
    const loaded = !!S.model;
    $('ms-empty').classList.toggle('hidden', loaded);
    $('ms-main').classList.toggle('hidden', !loaded);
    $('ms-export').disabled = !loaded;
    updateStatus();
    if (!loaded) return;
    renderTree();
    render();
  }

  function updateStatus() {
    if (!S.model) { $('ms-status-text').textContent = 'Öffne einen MLO-Ordner (stream mit .ytyp, .ymap, .ydr …).'; return; }
    const m = S.model.mlos.find((x) => x.key === S.mloKey);
    $('ms-status-text').textContent = `${S.model.mlos.length} Interior(s) · ${S.model.models.length} Modelle · ${S.model.collisions.length} Kollisionen${m ? ` · ${m.entities} Objekte` : ''}${S.dirty ? ' · ● Änderungen nicht exportiert' : ''}`;
  }

  function select(sel) { S.sel = sel; renderTree(); render(); }

  function item(icon, label, selObj, extra) {
    const active = S.sel.type === selObj.type && (S.sel.file || '') === (selObj.file || '') && (selObj.type !== 'mlo' || S.mloKey === selObj.key);
    return h(`div.tree-item${active ? '.active' : ''}`, {
      title: label, onclick: () => { if (selObj.key) { S.mloKey = selObj.key; S.scene = null; S.entityId = null; } select(selObj); },
    }, h('span.ico', icon), h('span.name', label), extra || null);
  }

  function renderTree() {
    const t = $('ms-tree');
    t.innerHTML = '';
    const m = S.model;
    t.append(item('📋', 'Übersicht', { type: 'overview' }));
    if (m.mlos.length) {
      t.append(h('div.tree-label', 'Interiors'));
      for (const x of m.mlos) t.append(item('🏠', x.name, { type: 'mlo', key: x.key }, h('span.pill', String(x.entities))));
    }
    if (m.models.length) {
      t.append(h('div.tree-label', `Modelle im Paket (${m.models.length})`));
      for (const x of m.models) t.append(item('🧱', x.name, { type: 'model', file: x.file }, x.encrypted ? h('span.lock', '🔒') : null));
    }
    if (m.ytds.length) {
      t.append(h('div.tree-label', 'Texturdateien'));
      for (const y of m.ytds) t.append(item('🎨', base(y), { type: 'ytd', file: y }));
    }
    if (m.collisions.length) {
      t.append(h('div.tree-label', 'Kollisionen'));
      for (const c of m.collisions) t.append(item('🧊', base(c), { type: 'collision', file: c }));
    }
  }

  let renderNo = 0;
  async function render(keepScroll) {
    const c = $('ms-content'), my = ++renderNo;
    const scroll = c.scrollTop;
    c.innerHTML = '';
    const s = S.sel;
    const view = s.type === 'mlo' ? await viewMlo() : s.type === 'model' ? await viewModel(s.file) : s.type === 'ytd' ? await viewYtd(s.file)
      : s.type === 'collision' ? viewCollision(s.file) : viewOverview();
    if (my !== renderNo) return;      // inzwischen wurde schon neu aufgebaut
    c.replaceChildren(view);
    if (keepScroll) c.scrollTop = scroll;
  }

  const action = (icon, title, text, onClick, disabled) =>
    h('button.action', { onclick: onClick, disabled: disabled || null }, h('span.a-ico', icon), h('span', h('div.a-title', title), h('div.a-text', text)));

  // ---------------------------------------------------------------- Übersicht

  function viewOverview() {
    const m = S.model;
    return h('div',
      h('div.content-head', h('div.title-block', h('h1', 'Übersicht'), h('div.subtitle', `${m.mlos.length} Interior(s)`))),
      m.warnings.length ? h('div.notice.warn', h('b', 'Hinweise'), h('ul', m.warnings.map((w) => h('li', w)))) : null,
      h('div.cards',
        card('Interiors', m.mlos.length), card('Modelle', m.models.length), card('Texturdateien', m.ytds.length),
        card('Kollisionen', m.collisions.length), card('YMAPs', m.ymaps.length), card('YTYPs', m.ytyps.length)),
      (S.sources || []).length ? h('div.section', h('div.section-head', h('h3', `Geladen (${S.sources.length})`)),
        h('div.list', S.sources.map((p) => h('div.list-row', h('span', /\.[a-z0-9]{2,5}$/i.test(p) ? '📄' : '📁'), h('div.grow', h('div.name', base(p)), h('div.muted.small', p)))))) : null,
      S.walk.length ? h('div.section', h('div.section-head', h('h3', `Begehbar gemacht (${S.walk.length})`)),
        h('p.muted.small', 'Tür und Raum lassen sich anpassen, solange dieses Paket geöffnet ist.'),
        h('div.list', S.walk.map((p) => h('div.list-row', h('span', '🚪'), h('div.grow', h('div.name', p.name), h('div.muted.small', p.arch)), walkButtons(p))))) : null,
      h('div.actions',
        action('📁', 'Weiteren Ordner dazuladen', 'Zweiter Teil eines aufgeteilten Interiors oder ein weiteres MLO', () => pickAndOpen('folder', true)),
        action('📁📁', 'Mehrere Ordner dazuladen', 'Mehrere Ordner auswählen und zusammen laden', () => multiFolderDialog(true)),
        action('✨', 'Neues Interior erstellen', 'Auf der Karte platzieren und in Blender bauen', () => newMloDialog()),
        action('🚪', 'Gebäude begehbar machen', 'Haus, Wohnwagen, Hütte oder Container auf der Karte wählen – Tür, Raum, Portal und Kollision baut das Tool', () => walkDialog()),
        action('📦', 'Als FiveM-Resource exportieren', 'Fertige Map-Resource (this_is_a_map) – alle geladenen Ordner zusammen', exportDialog)));
  }
  const card = (k, v) => h('div.card', h('div.k', k), h('div.v', String(v)));

  // ---------------------------------------------------------------- Interior

  const curMlo = () => S.model && S.model.mlos.find((x) => x.key === S.mloKey);
  const entity = (id) => S.scene && S.scene.entities.find((e) => e.id === id);

  let sceneSeq = 0;
  async function loadScene(keepCamera) {
    // Großes Interior lädt lange: Wird inzwischen ein anderes Studio oder Interior geöffnet, hier aufhören – die 3D-Ansicht
    // und die Sitzung im Hintergrund gehören dann schon dem anderen.
    const my = ++sceneSeq;
    S.sceneReady = false;
    const gone = () => my !== sceneSeq || App.view !== 'mlo' || S.viewerBusy;
    if (!keepCamera && window.Viewer3D) { window.Viewer3D.clear(); window.Viewer3D.sceneClear(); }
    const sc = await call('mlo:scene', { key: S.mloKey });
    if (gone()) return;
    S.scene = sc;
    if (!S.scene) return;
    const status = document.querySelector('#ms-content .viewer-status');
    const items = [];
    let n = 0;
    for (const a of S.scene.archetypes) {
      n++;
      if (status) status.textContent = `Objekte werden geladen (${n}/${S.scene.archetypes.length}) …`;
      if (a.source === 'missing') { items.push({ name: a.name, glb: null }); continue; }
      const key = `${a.name}|${S.version[a.name] || 0}`;
      if (!glbCache.has(key)) {
        glbCache.set(key, window.api.invoke('mlo:archGlb', { name: a.name, version: S.version[a.name] || 0 }).then((r) => (r.ok ? r.data.glb : null)));
      }
      const glb = await glbCache.get(key);
      if (!glb) glbCache.delete(key);   // Fehler nicht merken – beim nächsten Mal neu versuchen
      if (gone()) return;
      items.push({ name: a.name, glb });
    }
    const V = window.Viewer3D;
    await V.sceneLoad(items, S.scene.entities, { keepCamera });
    if (gone()) return;
    S.sceneReady = true;
    applyFilter();
    if (!entity(S.entityId)) { S.entityId = null; S.picked = []; } else if (!S.picked.includes(S.entityId)) S.picked = [S.entityId];
    V.sceneSelect(S.entityId, S.picked.filter((id) => entity(id)));
    if (S.placer) S.placer.selected(S.entityId, V.sceneSelection(), false);
    if (S.showCollision) await loadCollision();
    const miss = S.scene.archetypes.filter((a) => a.source === 'missing').length;
    if (status) status.textContent = `${S.scene.entities.length} Objekte · ${S.scene.archetypes.length} Modelle${miss ? ` · ${miss} nicht gefunden (orange Boxen)` : ''}`;
    renderMissing();
    return true;
  }

  /** Hinweis: Objekte, deren Modell weder im Paket noch in GTA existiert (z. B. Türen aus einem Extra-Paket). */
  function renderMissing() {
    const box = $('ms-missing');
    if (!box || !S.scene) return;
    box.innerHTML = '';
    const miss = S.scene.archetypes.filter((a) => a.source === 'missing');
    if (!miss.length) return;
    const count = (n) => S.scene.entities.filter((e) => e.name === n).length;
    box.append(h('div.notice.warn',
      h('div', h('b', `${miss.length} Modell${miss.length > 1 ? 'e fehlen' : ' fehlt'} – im 3D-Fenster als orange Boxen. `),
        'Sie sind weder in diesem Paket noch in GTA enthalten, stammen also aus einer anderen Resource (oft Türen oder Deko aus einem Extra-Paket des MLO-Erstellers). ',
        'Im Spiel sind sie ebenfalls unsichtbar. Lösung: die fehlenden Dateien mit „+ Hinzufügen“ dazuladen oder die Objekte durch ein anderes Modell ersetzen (z. B. eine GTA-Tür).'),
      h('div.row.gap-s.wrap', { style: { marginTop: '8px' } }, miss.map((a) => {
        const first = S.scene.entities.find((e) => e.name === a.name);
        return h('button.btn.small', {
          onclick: () => { if (!first) return; S.entityId = first.id; window.Viewer3D.sceneSelect(first.id); window.Viewer3D.sceneFocus(first.id); renderEntity(); highlightList(); },
        }, `⚠ ${a.name} (${count(a.name)}×)`);
      }))));
  }

  async function loadCollision() { await window.Viewer3D.sceneSetCollision(await collisionGlbs(() => true), true); }
  async function collisionGlbs(want) {
    const m = curMlo();
    const bufs = [];
    // nur der Bereich des Interiors (Räume), nicht die ganze Umgebung
    let clipMin = null, clipMax = null;
    for (const r of (S.scene && S.scene.rooms) || []) {
      if (r.name === 'limbo' && S.scene.rooms.length > 1) continue;
      clipMin = clipMin ? clipMin.map((v, i) => Math.min(v, r.bbMin[i])) : [...r.bbMin];
      clipMax = clipMax ? clipMax.map((v, i) => Math.max(v, r.bbMax[i])) : [...r.bbMax];
    }
    for (const c of S.model.collisions.filter(want)) {
      const r = await call('mlo:collision', { ybn: c, pos: m && m.instance ? m.instance.position : null, rot: m && m.instance ? m.instance.rotation : null, clipMin, clipMax }, { quiet: true });
      if (r) bufs.push(r.glb);
    }
    return bufs;
  }

  function applyFilter() {
    const q = S.filter.trim().toLowerCase();
    window.Viewer3D.sceneFilter((id) => {
      const e = entity(id);
      if (!e) return true;
      if (S.room >= 0 && e.room !== S.room) return false;
      return !q || e.name.toLowerCase().includes(q);
    });
  }

  async function viewMlo() {
    const m = curMlo();
    if (!m) return h('p', 'Interior nicht gefunden.');
    if (!window.Viewer3D) await new Promise((r) => window.addEventListener('viewer3d-ready', r, { once: true }));
    const V = window.Viewer3D;
    const wrap = h('div',
      h('div.content-head', h('div.title-block', h('h1', m.name), h('div.subtitle#ms-sub',
        `${m.entities} Objekte · ${(m.rooms || []).length} Räume · ${m.portals} Portale · ${base(m.ytyp)}${m.instance ? ` · platziert in ${base(m.instance.ymap)}` : ' · ⚠ keine YMAP-Platzierung'}`))));

    const walk = walkOf(m);
    if (walk) wrap.append(h('div.notice.info', h('div', `🚪 Begehbar gemacht aus „${walk.arch}“. Möbel und andere Objekte kannst du unten wie gewohnt einfügen – sie bleiben beim Anpassen an ihrem Platz.`), h('div.row.gap-s', { style: { marginTop: '6px' } }, walkButtons(walk))));
    const blendKey = `newmlo:${m.name}`;
    const src = await call('mlo:blendSource', { name: m.name }, { quiet: true });
    if (S.blender[blendKey] === 'open') {
      wrap.append(h('div.notice.info', '🧊 In Blender geöffnet. Rechts (Taste N) → „GTA Tool“: Räume, Portale, Türen anpassen, dann „Speichern & zurück zum GTA Tool“. Hier eingefügte Objekte bleiben dabei erhalten.'));
    } else if (src && src.exists) {
      wrap.append(h('div.notice.info', 'Dieses Interior wurde mit dem GTA Tool in Blender gebaut. ',
        h('button.btn.small', { onclick: () => reopenInBlender(m) }, '🧊 In Blender weiterbearbeiten'),
        ' (Gebäude, Räume, Portale, Türen – hier eingefügte Objekte bleiben erhalten)'));
    }

    const roomSel = h('select', { onchange: (e) => { S.room = Number(e.target.value); applyFilter(); renderList(); } },
      h('option', { value: -1 }, 'Alle Räume'), (m.rooms || []).map((r) => h('option', { value: r.index, selected: S.room === r.index || null }, `Raum: ${r.name}`)));
    const top = h('div', h('div.mlo-toolbar',
      h('label.check.small', h('input', { type: 'checkbox', checked: S.showCollision || null, onchange: async (e) => { S.showCollision = e.target.checked; if (S.showCollision) await loadCollision(); else await V.sceneSetCollision([], false); } }), ' Kollision anzeigen'),
      roomSel,
      h('span.spacer'),
      h('button.btn.small', { onclick: () => addDialog() }, '➕ Objekt einfügen'),
      h('button.btn.small', { onclick: () => toggleFurnish(), title: 'Räume mit einem Klick einrichten: Wohnung, Büro, Laden, Bar …' }, '🛋 Einrichten'),
      h('button.btn.small', { onclick: () => liveCollision(), title: 'Wände, Böden, Rampen und andere feste Formen direkt in das Interior ziehen' }, '🧱 Kollision einfügen')),
      h('div#ms-furnish'));

    if (S.furn.open) setTimeout(renderFurnish, 0);
    const viewer = h('div.viewer.tall', h('div.viewer-status', 'Interior wird geladen …'),
      h('div.viewer-bar', h('span.viewer-hint', 'Klick: auswählen · Ausgewähltes ziehen: verschieben · daneben ziehen: Ansicht drehen · Rechte Maustaste: Ansicht schieben')));
    const side = h('div', h('div#ms-entity'), h('div.section', h('div.section-head', h('h3', 'Objekte'), h('span.spacer'),
      h('input.search', { type: 'text', placeholder: 'Suchen …', value: S.filter, oninput: (e) => { S.filter = e.target.value; applyFilter(); renderList(); } })),
      h('div#ms-list.list.entity-list')));
    const placer = Placer.create({
      id: 'mlo', viewer, top, side, cut: true,
      sticks: [['auto', 'Automatisch'], ['floor', 'Boden & Möbel'], ['wall', 'Wand'], ['free', 'Nichts (Höhe bleibt)']],
      commit: onMoved, live: onLive,
      select: (id, ids) => { S.entityId = id; S.picked = ids; renderEntity(); highlightList(); },
      remove: removeEntities, duplicate: duplicateEntities,
      undo: undoStep, undoState: async () => (await call('mlo:undoState', { key: S.mloKey }, { quiet: true })) || { undo: 0, redo: 0 },
    });
    wrap.append(placer.el, h('div#ms-missing'), placementPanel(m));

    setTimeout(async () => {
      if (S.viewerBusy || !viewer.isConnected) return;
      V.mount(viewer);
      S.placer = placer;
      const keep = S.scene && S.lastMloShown === S.mloKey;
      const done = await loadScene(!!(S.scene && keep));
      if (!done) return;
      S.lastMloShown = S.mloKey;
      placer.attach();
      renderEntity(); renderList();
    }, 0);
    return wrap;
  }

  async function onMoved(items) {
    const r = await call('mlo:setEntity', { key: S.mloKey, items });
    if (!r) { await loadScene(true); return; }
    for (const i of items) { const e = entity(i.id); if (e) { e.position = i.pos; e.rotation = i.rot; } }
    S.dirty = true; updateStatus();
    renderEntity();
    $('ms-status-text').textContent += ' · gespeichert ✓';
  }

  /** Zahlenfelder während des Ziehens mitlaufen lassen. */
  function onLive(id, pos, rot) {
    const f = S.fields;
    if (!f || f.id !== id) return;
    const v = [...pos, ...toEuler(rot)];
    f.inputs.forEach((i, k) => { i.value = v[k].toFixed(k < 3 ? 3 : 1); });
  }

  async function removeEntities(ids) {
    const one = ids.length === 1 && entity(ids[0]);
    if (ids.length > 1 && !await UI.confirm('Objekte löschen?', `${ids.length} Objekte aus dem Interior entfernen? Mit „Rückgängig“ holst du sie zurück.`, 'Löschen', { danger: true })) return;
    const r = await call('mlo:deleteEntity', { key: S.mloKey, ids }, { busyText: 'Wird gelöscht …' });
    if (!r) return;
    S.entityId = null; S.picked = []; S.dirty = true;
    window.Viewer3D.sceneSelect(null);
    await afterStructureChange();
    toast(one ? `„${one.name}“ gelöscht – Strg+Z holt es zurück.` : `${ids.length} Objekte gelöscht – Strg+Z holt sie zurück.`);
  }

  async function duplicateEntities(ids) {
    const items = ids.map((id) => { const e = entity(id); return { copyFrom: id, pos: [e.position[0] + 0.5, e.position[1], e.position[2]] }; });
    const r = await call('mlo:addEntity', { key: S.mloKey, items }, { busyText: 'Wird dupliziert …' });
    if (!r) return;
    S.entityId = r.ids[0]; S.picked = r.ids; S.dirty = true;
    await afterStructureChange();
    toast(ids.length > 1 ? `${ids.length} Objekte dupliziert – die Kopien sind ausgewählt.` : 'Dupliziert – die Kopie ist ausgewählt.');
  }

  async function undoStep(redo) {
    const r = await call('mlo:undo', { key: S.mloKey, redo: !!redo });
    if (!r) return;
    if (!r.done) { toast(redo ? 'Nichts zu wiederholen.' : 'Nichts mehr rückgängig zu machen.'); return; }
    S.dirty = true;
    const n = S.scene ? S.scene.entities.length : 0;
    const m = await call('mlo:analyze', null, { quiet: true });
    const now = m && m.mlos.find((q) => q.key === S.mloKey);
    if (!now || now.entities !== n) { S.entityId = null; S.picked = []; window.Viewer3D.sceneSelect(null); }   // die Nummern der Objekte haben sich verschoben
    await afterStructureChange();
    if (S.furn.open) await renderFurnish();
  }

  // Quaternion ⇄ Winkel (Grad), GTA-Achsen
  function toEuler(q) {
    const [x, y, z, w] = q;
    const roll = Math.atan2(2 * (w * x + y * z), 1 - 2 * (x * x + y * y));
    const pitch = Math.asin(Math.max(-1, Math.min(1, 2 * (w * y - z * x))));
    const yaw = Math.atan2(2 * (w * z + x * y), 1 - 2 * (y * y + z * z));
    return [roll, pitch, yaw].map((v) => Math.round(v * 180 / Math.PI * 100) / 100);
  }
  function fromEuler(rx, ry, rz) {
    const [r, p, y] = [rx, ry, rz].map((d) => d * Math.PI / 360);
    const cr = Math.cos(r), sr = Math.sin(r), cp = Math.cos(p), sp = Math.sin(p), cy = Math.cos(y), sy = Math.sin(y);
    return [sr * cp * cy - cr * sp * sy, cr * sp * cy + sr * cp * sy, cr * cp * sy - sr * sp * cy, cr * cp * cy + sr * sp * sy];
  }

  function renderEntity() {
    const box = $('ms-entity');
    if (!box) return;
    box.innerHTML = '';
    S.fields = null;
    const e = entity(S.entityId);
    if (!e) { box.append(h('div.notice.info', 'Klicke im 3D-Fenster oder in der Liste auf ein Objekt und zieh es dann mit der Maus an seinen Platz. Mehrere wählst du mit Umschalt + Klick.')); return; }
    const num = (v) => h('input.num', { type: 'number', step: '0.01', value: Number(v).toFixed(3) });
    const px = num(e.position[0]), py = num(e.position[1]), pz = num(e.position[2]);
    const eul = toEuler(e.rotation);
    const rx = num(eul[0]), ry = num(eul[1]), rz = num(eul[2]);
    const sc = num(e.scale[0]);
    S.fields = { id: e.id, inputs: [px, py, pz, rx, ry, rz] };
    const room = S.scene.rooms && e.room >= 0 ? S.scene.rooms[e.room].name : '–';
    const arch = S.scene.archetypes.find((a) => a.name === e.name);
    const apply = async () => {
      const pos = [px, py, pz].map((i) => Number(i.value));
      const rot = fromEuler(Number(rx.value), Number(ry.value), Number(rz.value));
      const s = Number(sc.value) || 1;
      const r = await call('mlo:setEntity', { key: S.mloKey, id: e.id, pos, rot, scale: [s, s] }, { busyText: 'Wird gespeichert …' });
      if (!r) return;
      e.position = pos; e.rotation = rot; e.scale = [s, s];
      window.Viewer3D.sceneUpdate(e.id, e);
      S.dirty = true; updateStatus();
      if (S.placer) S.placer.refresh();
      toast('✓ Objekt gespeichert.');
    };
    const same = S.scene.entities.filter((x) => x.name === e.name).length;
    box.append(h('div.entity-panel',
      e.source === 'missing' ? h('div.notice.warn', { style: { marginBottom: '10px' } },
        `Das Modell „${e.name}“ fehlt (nicht im Paket, nicht in GTA) – es kommt aus einer anderen Resource und ist so auch im Spiel unsichtbar. `,
        'Fehlende Dateien mit „+ Hinzufügen“ dazuladen oder unten „Modell ersetzen“ wählen.') : null,
      h('div.entity-head',
        h('div', h('b', e.name), h('div.muted.small', `${e.source === 'pack' ? 'Aus dem Paket' : e.source === 'gta' ? 'GTA-Original' : '⚠ Modell nicht gefunden'} · Raum: ${room}${e.set ? ` · Objekt-Set: ${e.set}` : ''} · ${e.id}`)),
        h('span.spacer'),
        h('button.btn.small', { onclick: () => window.Viewer3D.sceneFocus(e.id) }, '🎯 Hinspringen')),
      h('div.entity-grid',
        h('label', 'Position X', px), h('label', 'Position Y', py), h('label', 'Position Z (Höhe)', pz),
        h('label', 'Drehung X°', rx), h('label', 'Drehung Y°', ry), h('label', 'Drehung Z° (links/rechts)', rz),
        h('label', 'Größe', sc)),
      h('div.row.gap-s.wrap',
        h('button.btn.primary', { onclick: apply }, 'Übernehmen'),
        h('button.btn', { onclick: () => duplicateEntities([e.id]) }, '⧉ Duplizieren'),
        h('button.btn.danger', { onclick: () => removeEntities([e.id]) }, '🗑 Löschen'),
        h('button.btn', { onclick: () => addDialog({ swap: e, same }) }, '🔁 Modell ersetzen …'),
        arch && arch.model && !arch.encrypted ? h('button.btn', { onclick: () => liveModel(arch.model, arch.ytds, true), title: 'Bilder, Logos, Texte und Kollision direkt auf diesem Objekt' }, '🎨 Live-Editor') : null,
        e.source === 'gta' ? h('button.btn', { onclick: () => ownCopyDialog(e, same), title: 'Eigene Kopie anlegen und mit Bildern gestalten' }, '🎨 Live-Editor (eigene Kopie)') : null,
        arch && arch.model ? h('button.btn', { onclick: () => select({ type: 'model', file: arch.model }) }, '🧱 Modell / Texturen bearbeiten') : null)));
  }

  async function afterStructureChange() {
    await reanalyze();
    const m = curMlo();
    const sub = document.getElementById('ms-sub');
    if (m && sub) sub.textContent = `${m.entities} Objekte · ${(m.rooms || []).length} Räume · ${m.portals} Portale · ${base(m.ytyp)}${m.instance ? ` · platziert in ${base(m.instance.ymap)}` : ''}`;
    renderTree();
    await loadScene(true);
    renderEntity(); renderList(); updateStatus();
  }

  function renderList() {
    const box = $('ms-list');
    if (!box || !S.scene) return;
    box.innerHTML = '';
    const q = S.filter.trim().toLowerCase();
    const list = S.scene.entities.filter((e) => (S.room < 0 || e.room === S.room) && (!q || e.name.toLowerCase().includes(q)));
    for (const e of list.slice(0, 500)) {
      box.append(h(`div.list-row.clickable${e.id === S.entityId ? '.active' : ''}`, {
        'data-id': e.id,
        onclick: (ev) => { const V = window.Viewer3D; V.sceneSelect(e.id, ev.shiftKey); const ids = V.sceneSelection(); S.entityId = ids.includes(e.id) ? e.id : ids[0]; S.picked = ids; if (!ev.shiftKey) V.sceneFocus(e.id); if (S.placer) S.placer.selected(S.entityId, ids, false); renderEntity(); highlightList(); },
      }, h('span', e.source === 'pack' ? '🧱' : e.source === 'gta' ? '🪑' : '⚠'),
      h('div.grow', h('div.name', e.name), h('div.muted.small', `${S.scene.rooms && e.room >= 0 ? S.scene.rooms[e.room].name : '–'}${e.set ? ' · ' + e.set : ''} · ${e.position.map((v) => v.toFixed(2)).join(' / ')}`))));
    }
    if (!list.length) box.append(h('p.muted', { style: { padding: '10px' } }, 'Keine Objekte.'));
  }

  function highlightList() {
    document.querySelectorAll('#ms-list .list-row').forEach((r) => r.classList.toggle('active', r.dataset.id === S.entityId || S.picked.includes(r.dataset.id)));
    // nur die Liste scrollen, nicht die ganze Seite
    const list = document.getElementById('ms-list');
    const a = document.querySelector('#ms-list .list-row.active');
    if (a && list) {
      const top = a.offsetTop;
      if (top < list.scrollTop || top + a.offsetHeight > list.scrollTop + list.clientHeight) list.scrollTop = top - list.clientHeight / 2;
    }
  }

  function placementPanel(m) {
    if (!m.instance) {
      return h('div.notice.warn', 'Für dieses Interior gibt es keine YMAP mit Platzierung. Ohne sie erscheint es nicht im Spiel – bitte die passende .ymap mit „+ Hinzufügen“ dazuladen.');
    }
    if (walkOf(m)) return h('p.muted.small', '🗺 Dieses Interior sitzt fest in seinem Gebäude. Tür und Raum verschiebst du oben mit „Tür & Raum anpassen“.');
    const num = (v) => h('input.num', { type: 'number', step: '0.01', value: Number(v).toFixed(3) });
    const px = num(m.instance.position[0]), py = num(m.instance.position[1]), pz = num(m.instance.position[2]);
    const heading = num(toEuler(m.instance.rotation)[2]);
    return h('details.mount-panel', { open: S.placeOpen || null, ontoggle: (e) => { S.placeOpen = e.target.open; } },
      h('summary', `🗺 Platzierung in der Welt (${base(m.instance.ymap)})`),
      h('p.muted.small', 'Wo das Interior in der GTA-Welt liegt. Räume, Möbel und die Kollision des Interiors wandern beim Verschieben mit.'),
      h('div.entity-grid', h('label', 'X', px), h('label', 'Y', py), h('label', 'Z', pz), h('label', 'Drehung Z°', heading)),
      h('button.btn.primary', {
        onclick: async () => {
          const r = await call('mlo:setPlacement', { ymap: m.instance.ymap, index: m.instance.index, pos: [px, py, pz].map((i) => Number(i.value)), rot: fromEuler(0, 0, Number(heading.value)) }, { busyText: 'YMAP wird gespeichert …' });
          if (r) { S.dirty = true; await reanalyze(); toast(`✓ Platzierung gespeichert. ${r.note}`, 'ok', 9000); render(true); }
        },
      }, 'Platzierung übernehmen'),
      h('button.btn', {
        style: { marginLeft: '8px' },
        onclick: async () => {
          const r = await WorldPlace.open({ pos: m.instance.position.slice(), heading: headingOf(m.instance.rotation), fromScene: true, title: `🎯 „${m.name}“ in der GTA-Welt platzieren` });
          if (!r) { render(true); return; }
          const hd = (r.heading * Math.PI) / 180;
          const res = await call('mlo:setPlacement', { ymap: m.instance.ymap, index: m.instance.index, pos: r.pos, rot: [0, 0, Math.sin(hd / 2), Math.cos(hd / 2)] }, { busyText: 'YMAP wird gespeichert …' });
          if (res) {
            S.dirty = true; await reanalyze();
            toast(`✓ Neue Position gespeichert. ${res.note}`, 'ok', 12000);
          }
          render(true);
        },
      }, '🎯 In der Welt platzieren (3D)'));
  }

  // ---------------------------------------------------------------- Standardeinrichtung

  async function toggleFurnish() {
    const f = S.furn;
    f.open = !f.open;
    if (f.open) {
      const e = entity(S.entityId);
      f.room = S.room > 0 ? S.room : e && e.room > 0 ? e.room : -1;
    }
    await renderFurnish();
  }

  async function renderFurnish() {
    const box = $('ms-furnish'), f = S.furn;
    if (!box) return;
    if (!f.open) { box.replaceChildren(); return; }
    const key = S.mloKey;
    const info = await call('mlo:furnishInfo', { key }, { quiet: true });
    if (!info || !f.open || key !== S.mloKey || !document.contains(box)) return;
    if (!info.rooms.length) { box.replaceChildren(h('div.notice.warn', 'Dieses Interior hat keinen Raum, der eingerichtet werden kann.')); return; }
    if (!info.rooms.some((r) => r.index === f.room)) f.room = info.rooms[0].index;
    const cur = info.rooms.find((r) => r.index === f.room);
    const pick = (label, key2, list, num) => h('label.furnish-field', h('span', label), h('select', { onchange: (e) => { f[key2] = num ? Number(e.target.value) : e.target.value; if (key2 !== 'level') f.seed = 1; if (key2 === 'room') renderFurnish(); } },
      list.map(([v, t]) => h('option', { value: v, selected: f[key2] === v || null }, t))));
    box.replaceChildren(h('div.furnish',
      h('div.furnish-row',
        pick('Raum', 'room', info.rooms.map((r) => [r.index, `${r.name} (${r.width.toFixed(1).replace('.', ',')} × ${r.depth.toFixed(1).replace('.', ',')} m)`]), true),
        pick('Einrichtung', 'preset', info.presets.map((p) => [p.id, `${p.icon} ${p.name}`])),
        pick('Menge', 'level', [[1, 'Wenig'], [2, 'Normal'], [3, 'Viel']], true),
        h('button.btn.primary', { onclick: () => furnish(f.preset) }, '🛋 Einrichten'),
        cur.pieces ? h('button.btn', { onclick: () => { f.seed++; furnish(f.preset); }, title: 'Gleiche Einrichtung, andere Plätze und Modelle' }, '🎲 Andere Aufstellung') : null,
        cur.pieces ? h('button.btn', { onclick: () => furnish('') }, '🗑 Einrichtung entfernen') : null),
      h('p.muted.small', cur.pieces
        ? `In diesem Raum stehen ${cur.pieces} Teile vom Tool. Beim Neu-Einrichten werden nur diese ersetzt – selbst eingefügte Objekte bleiben stehen.`
        : 'Das Tool misst den Raum aus und stellt Original-Möbel von GTA auf. Türen, Treppen und Wege bleiben frei. Jedes Teil lässt sich danach einzeln verschieben oder löschen.')));
  }

  async function furnish(preset) {
    const f = S.furn;
    if (preset) await ensureCatalog();
    const r = await call('mlo:furnish', { key: S.mloKey, room: f.room, preset, level: f.level, seed: f.seed }, { busyText: preset ? 'Raum wird eingerichtet …' : 'Wird ausgeräumt …' });
    if (!r) return;
    S.entityId = null; S.dirty = true;
    await afterStructureChange();
    await renderFurnish();
    if (!preset) { toast(`${r.removed} Teile entfernt.`); return; }
    toast(`✓ ${r.added} Teile aufgestellt.${r.missing.length ? ' Für einen Teil der Einrichtung war kein Platz.' : ''}`);
    for (const w of r.warnings) toast(w, 'warn');
  }

  // ---------------------------------------------------------------- Objekt einfügen

  function addDialog(opts = {}) {
    const m = curMlo();
    const swap = opts.swap || null;
    const e = swap || entity(S.entityId);
    const roomIdx = S.room >= 0 ? S.room : e ? e.room : (m.rooms && m.rooms.length > 1 ? 1 : 0);
    const room = S.scene && S.scene.rooms && S.scene.rooms[roomIdx];
    const pos = e ? [e.position[0] + 0.5, e.position[1], e.position[2]]
      : room ? [(room.bbMin[0] + room.bbMax[0]) / 2, (room.bbMin[1] + room.bbMax[1]) / 2, room.bbMin[2] + 0.1] : [0, 0, 0];
    const search = h('input', { type: 'text', placeholder: swap ? 'GTA-Objekt suchen, z. B. door, v_ilev, gate …' : 'GTA-Objekt suchen, z. B. chair, plant, desk, lamp …' });
    const allSame = h('input', { type: 'checkbox', checked: true });
    const list = h('div.gta-list');
    let chosen = null;
    const packNames = [...new Set((S.scene ? S.scene.archetypes.filter((a) => a.source === 'pack').map((a) => a.name) : []))];
    const fill = (names, note) => {
      list.innerHTML = '';
      if (note) list.append(h('p.muted.small', { style: { padding: '8px' } }, note));
      for (const n of names) {
        list.append(h('div.list-row.clickable', {
          onclick: (ev) => { chosen = n; list.querySelectorAll('.list-row').forEach((r) => r.classList.remove('active')); ev.currentTarget.classList.add('active'); },
        }, h('span', packNames.includes(n) ? '🧱' : '🪑'), h('div.grow', h('div.name', n))));
      }
    };
    let timer = null;
    search.addEventListener('input', () => {
      clearTimeout(timer);
      timer = setTimeout(async () => {
        const r = await call('props:search', { term: search.value }, { quiet: true });
        if (r) fill(r.items, r.items.length >= 300 ? 'Die ersten 300 Treffer – Suche genauer eingeben.' : null);
      }, 250);
    });
    fill(packNames, packNames.length ? 'Modelle aus dem Paket – oder oben nach GTA-Objekten suchen.' : 'Oben nach GTA-Objekten suchen.');
    if (swap) { search.value = 'door'; search.dispatchEvent(new Event('input')); }
    modal({
      title: swap ? 'Modell ersetzen' : 'Objekt einfügen',
      body: h('div',
        swap
          ? h('p.muted', `Neues Modell für „${swap.name}“ wählen. Position und Drehung bleiben erhalten – ggf. danach nachjustieren (GTA-Türen haben den Drehpunkt meist am Scharnier).`)
          : h('p.muted', `Das Objekt wird in den Raum „${room ? room.name : '–'}“ gesetzt${e ? ' (neben das ausgewählte Objekt)' : ''}. Danach mit dem Griff im 3D-Fenster an die richtige Stelle schieben.`),
        search, list,
        swap && opts.same > 1 ? h('label.check', { style: { marginTop: '8px' } }, allSame, ` Alle ${opts.same} Objekte „${swap.name}“ ersetzen`) : null,
        h('div.row.gap-s', { style: { marginTop: '10px' } },
          h('button.btn', {
            onclick: async () => {
              const r = await call('mlo:importModel', { key: S.mloKey }, { busyText: 'Modell wird ins Paket übernommen …' });
              if (r) { packNames.push(r.name); fill(packNames, `Eigenes Modell „${r.name}“ übernommen – auswählen und „Einfügen“ klicken.`); chosen = r.name; await reanalyze(); renderTree(); }
            },
          }, '⬆ Eigenes Modell (.ydr) importieren'))),
      buttons: [
        { label: 'Abbrechen' },
        {
          label: swap ? 'Ersetzen' : 'Einfügen', primary: true,
          onClick: async () => {
            if (!chosen) { toast('Bitte ein Objekt auswählen.', 'warn'); return true; }
            if (swap) {
              const all = opts.same > 1 && allSame.checked;
              const r = await call('mlo:swapArchetype', { key: S.mloKey, id: all ? '' : swap.id, from: swap.name, to: chosen }, { busyText: 'Modell wird ersetzt …' });
              if (!r) return true;
              S.entityId = swap.id; S.dirty = true;
              await afterStructureChange();
              window.Viewer3D.sceneFocus(swap.id);
              toast(`✓ ${r.changed} Objekt${r.changed > 1 ? 'e' : ''} jetzt „${r.name}“.`);
              return false;
            }
            const r = await call('mlo:addEntity', { key: S.mloKey, name: chosen, pos, rot: [0, 0, 0, 1], room: roomIdx }, { busyText: 'Wird eingefügt …' });
            if (!r) return true;
            S.entityId = r.id; S.picked = [r.id]; S.dirty = true;
            await afterStructureChange();
            window.Viewer3D.sceneFocus(r.id);
            toast(`„${chosen}“ eingefügt – jetzt mit dem Griff platzieren.`);
            return false;
          },
        },
      ],
    });
  }

  // ---------------------------------------------------------------- Modell / Texturen / Kollision

  /** Wo liegt diese Datei in der GTA-Welt? → für „umliegende Gebäude in Blender“. null = unbekannt. */
  /** Wo liegt diese Datei in der GTA-Welt + Rest des Interiors als Referenz (Modelle, GTA-Objekte, Kollisionen). */
  async function surroundingsFor(file, kind) {
    const mlos = (S.model && S.model.mlos) || [];
    const order = [curMlo(), ...mlos].filter((m, i, a) => m && a.indexOf(m) === i);
    const tf = (e) => ({ position: e.position, rotation: e.rotation, scale: e.scale });
    for (const m of order) {
      const inst = m.instance ? { pos: m.instance.position, rot: m.instance.rotation } : { pos: [0, 0, 0], rot: [0, 0, 0, 1] };
      const center = m.instance ? m.instance.position : null;
      const scene = m.key === S.mloKey && S.scene ? S.scene : await call('mlo:scene', { key: m.key }, { quiet: true });
      if (!scene) continue;
      const byName = new Map(scene.archetypes.map((a) => [a.name, a]));
      const ent = kind === 'model' ? scene.entities.find((x) => (byName.get(x.name) || {}).model === file) : null;
      if (kind === 'model' && !ent) continue;
      // übrige Objekte des Interiors (eigene Modelle aus dem Paket und eingesetzte GTA-Objekte)
      const models = new Map(), gta = new Map();
      for (const x of scene.entities) {
        if (x === ent) continue;
        const a = byName.get(x.name);
        if (a && a.model) {
          if (!models.has(a.model)) models.set(a.model, { file: a.model, ytds: a.ytds || [], entities: [] });
          models.get(a.model).entities.push(tf(x));
        } else if (x.source === 'gta') {
          if (!gta.has(x.name)) gta.set(x.name, { name: x.name, entities: [] });
          gta.get(x.name).entities.push(tf(x));
        }
      }
      const collisions = (S.model.collisions || []).filter((c) => c !== file);
      const place = kind === 'collision' ? { world: true, inst } : { inst, ent: tf(ent) };
      return { center, place, mlo: { models: [...models.values()], gta: [...gta.values()], collisions } };
    }
    return null;
  }

  // Was beim Öffnen in Blender zusätzlich (nur als Vorlage) mitgeladen wird – wird pro Nutzer gemerkt.
  const BL_OPTS_KEY = 'gtatool.mloBlenderOptions';
  function loadBlenderOpts() {
    try { const o = JSON.parse(localStorage.getItem(BL_OPTS_KEY) || 'null'); if (o) return { gta: o.gta !== false, models: o.models !== false, collisions: o.collisions !== false }; } catch {}
    return { gta: true, models: true, collisions: true };
  }
  function saveBlenderOpts(o) { try { localStorage.setItem(BL_OPTS_KEY, JSON.stringify(o)); } catch {} }

  /** Fragt, was mit in Blender soll. Ergebnis: { gta, models, collisions } oder null (abgebrochen). */
  function askBlenderContent(file, kind) {
    return new Promise((resolve) => {
      const o = loadBlenderOpts();
      let done = false;
      const finish = (v) => { if (!done) { done = true; if (v) saveBlenderOpts(v); resolve(v); } };
      const cb = (val) => h('input', { type: 'checkbox', checked: val });
      const gta = cb(o.gta), models = cb(o.models), cols = cb(o.collisions);
      const opt = (box, title, text) => h('label.check', { style: { marginTop: '8px' } }, box, h('span', h('b', title), h('br'), h('span.muted.small', text)));
      const pick = () => ({ gta: gta.checked, models: models.checked, collisions: cols.checked });
      modal({
        title: '🧊 In Blender öffnen',
        body: h('div',
          h('p', `Bearbeitet wird nur ${kind === 'collision' ? 'die Kollision' : 'das Modell'} „${base(file)}“. Was soll zur Orientierung mitgeladen werden?`),
          opt(gta, 'Umliegende GTA-Gebäude', 'Die echte GTA-Welt rund um das Interior.'),
          opt(models, 'Restliche Modelle des Interiors', 'Alle anderen Objekte und Möbel in diesem Interior.'),
          opt(cols, 'Restliche Kollisionen des Interiors', 'Die anderen Kollisionsdateien, als Drahtgitter.'),
          h('p.muted.small', { style: { marginTop: '10px' } }, 'Alles Mitgeladene ist nur Vorlage: Es wird nicht exportiert und kann in Blender rechts (Taste N) → „GTA Tool“ ausgeblendet werden. Deine Auswahl wird gemerkt.')),
        buttons: [
          { label: 'Abbrechen' },
          { label: 'Nur diese Datei', onClick: () => finish({ gta: false, models: false, collisions: false }) },
          { label: 'Öffnen', primary: true, onClick: () => finish(pick()) },
        ],
        onClose: () => finish(null),
      });
    });
  }

  async function openInBlender(file, ytds, kind) {
    const want = await askBlenderContent(file, kind);
    if (!want) return false;
    let env = (want.gta || want.models || want.collisions) ? await surroundingsFor(file, kind) : null;
    const noPos = (want.gta || want.models || want.collisions) && !env;
    if (env) {
      env = {
        ...env,
        center: want.gta ? env.center : null,
        mlo: {
          models: want.models ? env.mlo.models : [],
          gta: want.models ? env.mlo.gta : [],
          collisions: want.collisions ? env.mlo.collisions : [],
        },
      };
      if (!env.center && !env.mlo.models.length && !env.mlo.gta.length && !env.mlo.collisions.length) env = null;
    }
    const r = await call('mlo:blender', { file, ytds, surroundings: env }, { busyText: env ? 'Umgebung und Interior werden vorbereitet …' : 'Blender wird vorbereitet …' });
    if (!r) return false;
    if (r.surroundings && r.surroundings.error) toast(`Umliegende Gebäude konnten nicht geladen werden: ${r.surroundings.error}`, 'warn', 9000);
    else if (noPos) toast('Position in der GTA-Welt unbekannt – Blender öffnet nur diese Datei.', 'info', 7000);
    else if (env && want.gta && !env.center) toast('Interior ist noch nicht in der Welt platziert – Blender lädt nur das restliche Interior als Referenz, ohne GTA-Gebäude.', 'info', 9000);
    S.blender[file] = 'open';
    return true;
  }

  /** Live-Editor für ein Modell des Interiors. inScene: danach die ganze Szene neu laden. */
  function liveModel(file, ytds, inScene) {
    const users = S.scene ? S.scene.archetypes.filter((a) => a.ytds.some((y) => ytds.includes(y))).length : 0;
    return window.LiveEdit.open({
      title: base(file), main: { file, ytds }, decals: /\.ydd$/i.test(file) ? null : { models: [file], ytd: null, vehicle: false }, prefer: 'sticker', keys: [file],
      collision: window.LiveEdit.collision(file),
      note: `Bilder werden hier zuerst als „Aufkleber“ gesetzt, weil sich Wand- und Bodentexturen wiederholen.${users > 1 ? ' Mit „In die Textur“ ändern sich auch andere Teile mit derselben Textur.' : ''}`,
      onApplied: (files) => { for (const f of files) if (f) changedFile(f); },
      onClose: async (did) => { if (App.view !== 'mlo') return; if (inScene) { if (did) await afterStructureChange(); else { await loadScene(true); renderEntity(); } } else render(true); },
    });
  }

  /** Kollision im ganzen Interior einfügen. In der Sitzung eine eigene Datei, der Export baut sie in <interior>.ybn ein. */
  function liveCollision() {
    const m = curMlo();
    if (!m || !S.scene || !S.sceneReady) { toast('Das Interior lädt noch – bitte gleich nochmal.', 'info'); return; }
    const own = `stream/${m.name}_tool_extra.ybn`, V = window.Viewer3D;
    V.sceneFilter(() => true);
    window.LiveEdit.open({
      title: `Kollision · ${m.name}`,
      scene: {
        file: own,
        rooms: (S.scene.rooms || []).map((r) => ({ index: r.index, min: r.bbMin, max: r.bbMax })),
        refs: () => collisionGlbs((c) => c.toLowerCase() !== own.toLowerCase()),
      },
      onApplied: () => { S.dirty = true; },
      onClose: async (did) => { if (App.view !== 'mlo') return; if (did) { S.showCollision = true; await afterStructureChange(); } render(true); },
    });
  }

  /** Original-GTA-Objekt: eigene Kopie ins Paket legen, damit sie gestaltet werden kann. */
  function ownCopyDialog(e, same) {
    const nameIn = h('input', { type: 'text', value: `${e.name.replace(/^0x.*/, 'objekt').slice(0, 40)}_eigen` });
    const all = h('input', { type: 'checkbox' });
    UI.modal({
      title: 'Eigene Kopie gestalten',
      body: h('div',
        h('p.muted', `„${e.name}“ gehört zu GTA und kann nicht direkt geändert werden. Das Tool legt eine Kopie mit eigenem Namen in dein Paket – die kannst du frei gestalten. Das Original im Spiel bleibt, wie es ist.`),
        h('div.field', h('label', 'Name der Kopie'), nameIn),
        same > 1 ? h('label.check', all, ` Für alle ${same} gleichen Objekte in diesem Interior (sonst nur für das ausgewählte)`) : null),
      buttons: [{ label: 'Abbrechen' }, {
        label: 'Kopie anlegen & gestalten', primary: true,
        onClick: async (close) => {
          const r = await call('mlo:ownCopy', { key: S.mloKey, id: e.id, all: all.checked, from: e.name, name: nameIn.value.trim() }, { busyText: 'Kopie wird angelegt …' });
          if (!r) return true;
          close();
          S.dirty = true; await afterStructureChange();
          liveModel(r.file, r.ytds, true);
          return false;
        },
      }],
    });
  }

  async function viewModel(file) {
    const info = S.model.models.find((x) => x.file === file) || { file, name: base(file) };
    const ytds = S.scene ? (S.scene.archetypes.find((a) => a.model === file) || { ytds: [] }).ytds : [];
    const bState = S.blender[file];
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', info.name), h('div.subtitle', `${base(file)} · ${kb(info.size)}${info.archetype ? '' : ' · kein Archetyp im Paket (z. B. Außenbereich/Map)'}`))));
    if (info.encrypted) { wrap.append(h('div.notice.warn', 'Verschlüsselt (Escrow) – nicht bearbeitbar.')); return wrap; }
    if (bState === 'open') wrap.append(h('div.notice.info', 'In Blender geöffnet – „Speichern & zurück zum GTA Tool“ übernimmt Modell und geänderte Texturen automatisch.'));
    const viewer = h('div.viewer', h('div.viewer-status', '3D wird erstellt …'), h('div.viewer-bar', h('span.viewer-hint', 'Drehen: linke Maustaste · Zoomen: Mausrad')));
    wrap.append(viewer);
    wrap.append(h('div.actions',
      action('🎨', 'Live-Editor', 'Bilder, Logos, Texte und Kollision direkt auf dem 3D-Modell', () => liveModel(file, ytds, false)),
      action('🧊', 'In Blender bearbeiten', 'Bearbeiten und direkt zurück übernehmen', async () => {
        if (await openInBlender(file, ytds, 'model')) { toast('Blender startet. Zum Übernehmen: Seitenleiste (N) → „GTA Tool“ → „Speichern & zurück“.', 'info', 9000); render(true); }
      }, bState === 'open'),
      action('🪜', 'Detailstufen', 'Einfachere Fassungen für die Entfernung erzeugen', () => {
        const all = S.model.models.filter((x) => !x.encrypted && /\.(ydr|yft)$/i.test(x.file)), tex = (f) => (S.scene ? (S.scene.archetypes.find((a) => a.model === f) || { ytds: [] }).ytds : []);
        Lods.open({ items: all.map((x) => ({ label: x.name, file: x.file, ytds: tex(x.file), kind: 'prop' })), index: all.indexOf(info), onClose: (did) => { if (did) changedFile(file); render(true); } });
      }, !/\.(ydr|yft)$/i.test(file)),
      action('💾', 'Datei exportieren', `${base(file)} speichern`, async () => { const r = await call('file:export', { file }); if (r) toast(`Gespeichert: ${r.file}`); }),
      action('♻', 'Datei ersetzen', 'Durch eine andere Datei ersetzen', async () => {
        const p = await call('dialog:open', { kind: 'files' });
        if (!p || !p[0]) return;
        const r = await call('file:replace', { file, source: p[0] }, { busyText: 'Wird ersetzt …' });
        if (r) { changedFile(file); toast('Ersetzt.'); render(true); }
      })));
    wrap.append(await textureSection(file, 'Eingebettete Texturen'));
    for (const y of ytds) wrap.append(await textureSection(y, `Texturen aus ${base(y)}`));
    setTimeout(async () => {
      const V = window.Viewer3D;
      if (S.viewerBusy || !viewer.isConnected) return;
      V.mount(viewer); V.setGround('main'); V.setMainOffset(0, 0, 0, 1);
      const gta = await call('mlo:gtaYtds', { file }, { quiet: true });   // Original-Texturen aus GTA nur für die Vorschau
      const r = await window.api.invoke('model:preview', { file, ytds: [...ytds, ...(gta ? gta.ytds : [])] });
      if (S.viewerBusy || !viewer.isConnected) return;
      if (!r.ok) { viewer.querySelector('.viewer-status').textContent = r.error; return; }
      await V.load(r.data.glb, {});
      await V.setExtras([]);
      viewer.querySelector('.viewer-status').textContent = `${r.data.triangles.toLocaleString('de-DE')} Dreiecke`;
    }, 0);
    return wrap;
  }

  async function viewYtd(file) {
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', base(file)), h('div.subtitle', 'Texturdatei'))));
    wrap.append(await textureSection(file, 'Texturen'));
    return wrap;
  }

  async function textureSection(file, title) {
    let info = S.texCache[file];
    if (!info) { info = await call('tex:list', { file }, { quiet: true }); if (info) S.texCache[file] = info; }
    const sec = h('div.section', h('div.section-head', h('h3', `${title} (${info ? info.textures.length : 0})`)));
    if (!info) return sec;
    if (!info.textures.length) { sec.append(h('p.muted', 'Keine.')); return sec; }
    const refresh = () => { changedFile(file); render(true); };
    sec.append(h('div.tex-toolbar',
      h('button.btn', { onclick: async () => { const r = await call('tex:export', { file, names: [], format: 'png' }, { busyText: 'Wird exportiert …' }); if (r) { toast(`${r.files.length} exportiert.`); call('shell:open', { target: r.outDir }); } } }, '⬇ Alle exportieren (PNG)'),
      h('button.btn', { onclick: async () => { const r = await call('tex:export', { file, names: [], format: 'dds' }, { busyText: 'Wird exportiert …' }); if (r) toast(`${r.files.length} exportiert.`); } }, '⬇ Alle als DDS'),
      h('button.btn', {
        onclick: async () => {
          const imgs = await call('dialog:open', { kind: 'images' });
          if (!imgs || !imgs.length) return;
          const r = await call('tex:add', { file, images: imgs }, { busyText: 'Wird importiert …' });
          if (r) { toast(`${r.added.length} Textur(en) importiert (gleichnamige ersetzt).`); refresh(); }
        },
      }, '⬆ Textur importieren')));
    const grid = h('div.tex-grid');
    for (const t of info.textures) {
      grid.append(h('div.tex',
        h('div.tex-img', t.thumb ? h('img', { src: t.thumb }) : h('span.muted.small', 'keine Vorschau')),
        h('div.tex-info', h('div.tex-name', { title: t.name }, t.name), h('div.tex-meta', `${t.width}×${t.height} · ${t.format} · ${t.mips} Mips`)),
        h('div.tex-btns.wrap',
          h('button.btn', { title: 'In Paint.NET öffnen – speichern übernimmt automatisch', onclick: async () => { const r = await call('tex:edit', { file, name: t.name }, { busyText: 'Wird geöffnet …' }); if (r) toast('In Paint.NET geöffnet – Speichern übernimmt automatisch.', 'info', 7000); } }, 'Ersetzen'),
          h('button.btn', {
            onclick: async () => {
              const p = await call('dialog:open', { kind: 'image' });
              if (!p || !p[0]) return;
              const r = await call('tex:replace', { file, name: t.name, image: p[0] }, { busyText: 'Wird ersetzt …' });
              if (r) { toast('Ersetzt.'); refresh(); }
            },
          }, 'Datei …'),
          h('button.btn', { onclick: async () => { const r = await call('tex:export', { file, names: [t.name], format: 'png' }, { busyText: 'Wird exportiert …' }); if (r) toast(`Exportiert nach ${r.outDir}`); } }, 'Export'),
          UI.isMapName(t.name) ? null : h('button.btn', {
            title: 'Farbtextur, Normal-, Occlusion-, Specular-, Roughness-, Metallic-, Displacement- oder Opacity-Map einbauen',
            onclick: async () => {
              const r = await UI.mapsDialog({ file, name: t.name });
              if (r) { S.texCache = {}; for (const f of r.files || []) changedFile(f); refresh(); }
            },
          }, '🧱 Maps …'),
          h('button.btn.danger', {
            disabled: (!info.embedded && info.textures.length < 2) || null,
            title: !info.embedded && info.textures.length < 2 ? 'Die letzte Textur einer .ytd kann nicht gelöscht werden' : 'Textur löschen',
            onclick: async () => { if (await UI.deleteTextures(file, t.name)) refresh(); },
          }, 'Löschen'))));
    }
    sec.append(grid);
    return sec;
  }

  function viewCollision(file) {
    const m = curMlo();
    const bState = S.blender[file];
    const viewer = h('div.viewer', h('div.viewer-status', 'Kollision wird geladen …'));
    const wrap = h('div',
      h('div.content-head', h('div.title-block', h('h1', base(file)), h('div.subtitle', 'Kollision (wo man laufen kann und nicht hindurchkommt)'))),
      bState === 'open' ? h('div.notice.info', 'In Blender geöffnet – „Speichern & zurück zum GTA Tool“ übernimmt die Kollision automatisch.') : null,
      viewer,
      h('div.actions',
        action('🧊', 'In Blender bearbeiten', 'Kollision anpassen und zurück übernehmen', async () => {
          if (await openInBlender(file, [], 'collision')) { toast('Blender startet mit der Kollision.', 'info', 7000); render(true); }
        }, bState === 'open'),
        action('💾', 'Datei exportieren', base(file), async () => { const r = await call('file:export', { file }); if (r) toast(`Gespeichert: ${r.file}`); }),
        action('♻', 'Datei ersetzen', 'Andere .ybn verwenden', async () => {
          const p = await call('dialog:open', { kind: 'files' });
          if (!p || !p[0]) return;
          const r = await call('file:replace', { file, source: p[0] }, { busyText: 'Wird ersetzt …' });
          if (r) { S.dirty = true; toast('Ersetzt.'); render(true); }
        })),
      h('div.notice.info', 'Tipp: Im Interior lässt sich die Kollision über „Kollision anzeigen“ zusammen mit den Objekten einblenden.'));
    setTimeout(async () => {
      const V = window.Viewer3D;
      if (S.viewerBusy || !viewer.isConnected) return;
      V.mount(viewer); V.setGround('main'); V.setMainOffset(0, 0, 0, 1);
      const r = await window.api.invoke('mlo:collision', { ybn: file, pos: m && m.instance ? m.instance.position : null, rot: m && m.instance ? m.instance.rotation : null });
      if (S.viewerBusy || !viewer.isConnected) return;
      if (!r.ok) { viewer.querySelector('.viewer-status').textContent = r.error; return; }
      await V.load(r.data.glb, {});
      await V.setExtras([]);
      viewer.querySelector('.viewer-status').textContent = `${r.data.triangles.toLocaleString('de-DE')} Kollisionsflächen`;
    }, 0);
    return wrap;
  }

  // ---------------------------------------------------------------- Export

  // ---------------------------------------------------------------- Neues Interior

  const headingOf = (q) => (q ? ((2 * Math.atan2(q[2], q[3]) * 180) / Math.PI + 360) % 360 : 0);

  /** Neues Interior: Name, Position auf der Karte, Drehung, Größe → Blender startet mit einer fertigen Vorlage. */
  async function newMloDialog() {
    const st = { x: null, y: null, z: 0, heading: 0, w: 10, d: 8, h: 3.5 };
    const nameIn = h('input', { type: 'text', placeholder: 'z. B. mein_laden' });
    const num = (key, step, title) => {
      const i = h('input.num', { type: 'number', step, value: st[key] ?? '', title, style: { width: '110px' } });
      i.addEventListener('input', () => { const v = parseFloat(i.value); if (!Number.isNaN(v)) { st[key] = v; marker(); } });
      return i;
    };
    const xIn = num('x', '0.1', 'X (Osten)'), yIn = num('y', '0.1', 'Y (Norden)'), zIn = num('z', '0.1', 'Z (Höhe)');
    const wIn = num('w', '0.5', 'Breite'), dIn = num('d', '0.5', 'Tiefe'), hIn = num('h', '0.1', 'Raumhöhe');
    wIn.value = st.w; dIn.value = st.d; hIn.value = st.h;
    const headOut = h('span.mono', '0°');
    const headIn = h('input', { type: 'range', min: 0, max: 359, step: 1, value: 0, oninput: (e) => { st.heading = Number(e.target.value); headOut.textContent = `${st.heading}°`; marker(); } });
    const heightInfo = h('div.hint', 'Klicke auf die Karte, um die Position zu wählen.');
    const envCb = h('input', { type: 'checkbox', checked: true });
    const doubleCb = h('input', { type: 'checkbox' });
    const paste = h('input', { type: 'text', placeholder: 'Koordinaten einfügen, z. B. vector3(-1336.5, -3044.2, 13.9) oder -1336.5, -3044.2, 13.9' });
    const mapEl = h('div.viewer', { style: { height: '430px' } }, h('div.viewer-status', 'Karte wird geladen …'),
      h('div.viewer-bar', h('span.viewer-hint', 'Klick: Position wählen · Ziehen: Karte verschieben · Mausrad: zoomen')));
    const V = window.Viewer3D;
    const marker = () => { if (st.x != null && st.y != null && V && V.mapIsActive()) V.mapSetMarker(st.x, st.y, st.heading, st.w, st.d); };
    const setPos = async (x, y, z, focus) => {
      st.x = Math.round(x * 10) / 10; st.y = Math.round(y * 10) / 10;
      xIn.value = st.x; yIn.value = st.y;
      if (z != null) { st.z = z; zIn.value = z; } else {
        const r = await call('map:height', { x: st.x, y: st.y }, { quiet: true });
        if (r && r.inside) {
          st.z = Math.round(r.min * 10) / 10; zIn.value = st.z;
          heightInfo.textContent = `Boden hier ca. ${r.min.toFixed(1)} m · höchster Punkt (z. B. Dach) ${r.z.toFixed(1)} m. Für ein Interior im Untergrund Z einfach niedriger setzen.`;
        } else heightInfo.textContent = 'Keine Höhendaten für diese Stelle – bitte Z selbst eintragen.';
      }
      marker();
      if (focus && V) V.mapFocus(st.x, st.y, 900);
    };
    paste.addEventListener('change', () => {
      const n = (paste.value.replace(/vec(?:tor)?[234]/gi, ' ').match(/-?\d+(?:\.\d+)?/g) || []).map(Number);
      if (n.length >= 2) setPos(n[0], n[1], n.length >= 3 ? n[2] : null, true);
      else toast('Keine Koordinaten erkannt.', 'warn');
    });
    const field = (label, ...els) => h('label.pos-row', h('span', label), ...els);
    S.viewerBusy = true;
    modal({
      title: '✨ Neues Interior erstellen',
      wide: true,
      onClose: () => { S.viewerBusy = false; V && V.mapHide(); if (S.model && App.view === 'mlo') setTimeout(() => render(true), 0); },
      body: h('div',
        h('p.muted', 'Wähle, wo dein Interior auf der Karte liegen soll. Danach öffnet sich Blender mit einer fertigen Vorlage (Boden, Wände mit Türöffnung, Decke, ein Raum, ein Portal und eine Tür), die du frei umbauen kannst.'),
        h('div.field', h('label', 'Name des Interiors'), nameIn, h('div.hint', 'Nur Kleinbuchstaben, Zahlen, _ und - (keine Leerzeichen).')),
        mapEl,
        h('div.field', { style: { marginTop: '8px' } }, paste),
        h('div.pos-grid',
          field('X (Osten)', xIn), field('Y (Norden)', yIn), field('Z (Höhe Boden)', zIn),
          field('Drehung', headIn, headOut),
          field('Breite (m)', wIn), field('Tiefe (m)', dIn), field('Raumhöhe (m)', hIn)),
        heightInfo,
        h('label.check', { style: { marginTop: '8px' } }, doubleCb, h('span', 'Doppeltür am Eingang (zwei Flügel, die Öffnung in der Wand wird passend breit)')),
        h('label.check', { style: { marginTop: '8px' } }, envCb,
          h('span', 'Umliegende GTA-Gebäude in Blender mitladen (nur als Vorlage, um das Interior an das Original-Gebäude anzupassen – wird nicht exportiert)')),
        h('div.row.gap-s', { style: { marginTop: '8px' } },
          h('button.btn', {
            onclick: async () => {
              if (st.x == null || st.y == null) { toast('Bitte zuerst grob auf der Karte klicken.', 'warn'); return; }
              const r = await WorldPlace.open({ pos: [st.x, st.y, st.z], heading: st.heading, box: [st.w, st.d, st.h], title: '🎯 Interior in der GTA-Welt platzieren' });
              // Karte wieder anzeigen
              V.mount(mapEl);
              await V.mapShow(null, { center: [r ? r.pos[0] : st.x, r ? r.pos[1] : st.y], height: 900 });
              if (r) {
                st.x = Math.round(r.pos[0] * 100) / 100; st.y = Math.round(r.pos[1] * 100) / 100; st.z = Math.round(r.pos[2] * 100) / 100;
                st.heading = Math.round(r.heading); xIn.value = st.x; yIn.value = st.y; zIn.value = st.z;
                headIn.value = st.heading; headOut.textContent = `${st.heading}°`;
                heightInfo.textContent = 'Position aus der 3D-Platzierung übernommen.';
              }
              marker();
            },
          }, '🎯 In 3D genau platzieren (echte GTA-Umgebung)'))),
      buttons: [
        { label: 'Abbrechen' },
        {
          label: '🧊 In Blender erstellen', primary: true,
          onClick: async () => {
            const name = nameIn.value.trim().toLowerCase();
            if (!/^[a-z0-9_-]{1,50}$/.test(name)) { toast('Bitte einen gültigen Namen eingeben.', 'warn'); return true; }
            if (st.x == null || st.y == null) { toast('Bitte eine Position auf der Karte wählen oder Koordinaten eingeben.', 'warn'); return true; }
            if (S.model && S.model.mlos.some((m) => m.name === name)
              && !await UI.confirm('Name schon vorhanden', `Es gibt schon ein Interior „${name}“. Beim Zurückschicken aus Blender wird es ersetzt.`, 'Fortfahren', { danger: true })) return true;
            let reopen = false;
            const src = await call('mlo:blendSource', { name }, { quiet: true });
            if (src && src.exists) reopen = await UI.confirm('Gespeicherte Blender-Datei', `Für „${name}“ gibt es schon eine Blender-Datei von früher. Weiterbearbeiten? („Abbrechen“ = neu mit Vorlage beginnen)`, 'Weiterbearbeiten');
            const r = await call('mlo:newInBlender', { name, pos: [st.x, st.y, st.z], heading: st.heading, size: [st.w, st.d, st.h], reopen, surroundings: envCb.checked, doubleDoor: doubleCb.checked }, { busyText: envCb.checked ? 'Umliegende Gebäude werden vorbereitet …' : 'Blender wird gestartet …' });
            if (!r) return true;
            if (r.surroundings && r.surroundings.error) toast(`Umliegende Gebäude konnten nicht geladen werden: ${r.surroundings.error}`, 'warn', 9000);
            S.blender[r.key] = 'open';
            toast(`Blender startet mit „${name}“. Rechts (Taste N) → „GTA Tool“: Räume, Portale, Türen und „Speichern & zurück“.`, 'info', 12000);
            if (S.model) render(true);
            return false;
          },
        },
      ],
    });
    setTimeout(async () => {
      V.mount(mapEl);
      const r = await window.api.invoke('map:glb');
      if (!r.ok) { mapEl.querySelector('.viewer-status').textContent = `Karte nicht verfügbar: ${r.error} – Koordinaten bitte unten eintragen.`; return; }
      await V.mapShow(r.data.glb, { center: [-300, -800], height: 7000 });
      V.mapOn((x, y) => setPos(x, y, null, false));
      mapEl.querySelector('.viewer-status').textContent = 'GTA-Karte';
      nameIn.focus();
    }, 30);
  }

  // ---------------------------------------------------------------- Gebäude begehbar machen

  const walkOf = (m) => S.walk.find((p) => p.name === m.name);
  const walkButtons = (p) => [
    h('button.btn.small', { onclick: () => walkDialog(p) }, '🚪 Tür & Raum anpassen'),
    h('button.btn.small.ghost', { onclick: () => walkRemove(p) }, '🗑 Wieder zumachen')];

  const FAR_HINT = 'Ausgeblendet wird nur das nahe Modell. Aus der Ferne kann das alte Objekt als grobes LOD-Modell noch zu sehen sein.';

  function walkDialog(plan) {
    WalkIn.open({
      plan: plan || null,
      onOpen: () => { S.viewerBusy = true; },
      names: [...(S.model ? S.model.mlos.map((m) => m.name) : []), ...S.walk.map((p) => p.name)],
      onClose: () => { S.viewerBusy = false; S.lastMloShown = null; if (S.model && App.view === 'mlo') setTimeout(() => render(true), 0); },
      onDone: async (r) => {
        S.dirty = true; glbCache.clear(); S.texCache = {}; S.scene = null; S.entityId = null;
        await reanalyze();
        const m = S.model && S.model.mlos.find((x) => x.name === r.name);
        if (S.model) S.knownMlos = S.model.mlos.map((x) => x.key);
        if (m) { S.mloKey = m.key; S.sel = { type: 'mlo' }; }
        renderAll();
        modal({
          title: `✓ „${r.name}“ ist begehbar`,
          body: h('div',
            h('p', plan ? 'Tür und Raum wurden neu gebaut. Eingefügte Möbel sind noch da.' : 'Das Gebäude ist aufgeschnitten und hat jetzt Tür, Raum, Portal, Kollision und Licht. ' + (r.furniture ? 'Die Einrichtung steht schon drin. Mit „🛋 Einrichten“ bekommst du eine andere Aufstellung.' : 'Es ist leer – mit „🛋 Einrichten“ stellst du passende Möbel auf.')),
            r.warnings.length ? h('div.notice.warn', h('ul', r.warnings.map((w) => h('li', w)))) : null,
            r.hidden ? h('p.muted.small', 'Kleinteile, die in der Tür oder im Raum standen, wurden ausgeblendet.') : null,
            h('div.notice.info', 'Zum Testen: „Als FiveM-Resource exportieren“ und auf dem Server starten. Das alte Gebäude blendet dort ein kleines Skript aus, die Karten von GTA bleiben unverändert.'),
            h('p.muted.small', FAR_HINT)),
          buttons: [{ label: '🚪 Noch eins', onClick: () => walkDialog() }, { label: 'Ansehen', primary: true }],
        });
      },
    });
  }

  async function walkRemove(p) {
    if (!await UI.confirm('Wieder zumachen?', `„${p.name}“ wird entfernt: Innenraum, Tür und eingefügte Möbel. Das Gebäude steht danach wieder wie im Original da.`, 'Entfernen', { danger: true })) return;
    const r = await call('walkin:remove', { name: p.name }, { busyText: 'Wird wieder zugemacht …' });
    if (!r) return;
    S.dirty = true; S.scene = null; S.entityId = null; glbCache.clear();
    await reanalyze();
    S.mloKey = S.model && S.model.mlos.length ? S.model.mlos[0].key : null;
    if (S.model) { S.knownMlos = S.model.mlos.map((x) => x.key); if (!S.model.mlos.length && !S.model.models.length && !S.model.ymaps.length && !S.model.collisions.length) S.dirty = false; }
    S.sel = { type: 'overview' };
    renderAll();
    toast(`„${p.name}“ ist wieder zu.`);
    for (const w of r.warnings || []) toast(w, 'warn', 9000);
  }

  /** Für mit dem Tool erstellte Interiors: gespeicherte Blender-Datei wieder öffnen. */
  async function reopenInBlender(m) {
    const pos = m.instance ? m.instance.position : [0, 0, 0];
    const heading = Math.round(headingOf(m.instance && m.instance.rotation) * 10) / 10;
    const r = await call('mlo:newInBlender', { name: m.name, pos, heading, size: [10, 8, 3.5], reopen: true, surroundings: true }, { busyText: 'Umliegende Gebäude werden vorbereitet …' });
    if (!r) return;
    S.blender[r.key] = 'open';
    toast('Blender startet mit deiner gespeicherten Datei. „Speichern & zurück“ baut Gebäude, Räume, Portale und Türen neu – hier eingefügte Objekte bleiben erhalten.', 'info', 12000);
    render(true);
  }

  async function exportDialog() {
    if (!S.model) return;
    if (S.model.ymaps.length && !await convertOld(true)) return;
    const settings = await call('settings:get');
    const m = S.model.mlos[0];
    const orig = S.model.original || await Sftp.originalName();
    const nameIn = h('input', { type: 'text', value: orig || (m ? m.name.replace(/_collision$/, '') : 'interior') });
    const dirIn = h('input', { type: 'text', value: (settings && (settings.lastResourceDir || settings.lastExportDir)) || '', placeholder: 'Bitte Ordner wählen …' });
    const localField = h('div.field', h('label', 'Zielordner'), h('div.input-row', dirIn, h('button.btn', { onclick: async () => { const r = await call('dialog:open', { kind: 'outdir' }); if (r && r[0]) dirIn.value = r[0]; } }, 'Durchsuchen …')));
    const target = Sftp.targetField(localField, dirIn);
    modal({
      title: 'Interior als FiveM-Resource exportieren',
      body: h('div',
        orig
          ? Sftp.keepNotice(orig)
          : h('p.muted', 'Erstellt eine fertige Map-Resource: alle Dateien im stream-Ordner, fxmanifest.lua mit „this_is_a_map“.'),
        h('div.field', h('label', 'Name der Resource'), nameIn),
        target.el,
        localField),
      buttons: [
        { label: 'Abbrechen' },
        {
          label: '📦 Exportieren', primary: true,
          onClick: async () => {
            const resourceName = nameIn.value.trim();
            const r = await Sftp.runExport(target.get(), resourceName,
              (outDir) => call('mlo:export', { outDir, resourceName }, { busyText: 'Resource wird erstellt …' }));
            if (!r) return true;
            S.dirty = false; updateStatus();
            modal({
              title: '✓ Export fertig',
              body: h('div', Sftp.resultPath(r), h('p', `${r.files} Dateien`),
                r.hidden ? h('div.notice.info', `${r.hidden === 1 ? '1 Original-Objekt der Karte wird' : `${r.hidden} Original-Objekte der Karte werden`} im Spiel per Skript (`, h('code', r.script), `) ausgeblendet. ${FAR_HINT}`) : null,
                r.manifest ? h('div.notice.info', h('code', '_manifest.ymf'), r.manifest === 'neu' ? ' angelegt: Sie meldet das Interior beim Spiel an. Ohne sie stürzt GTA beim Laden ab, also bitte immer mit hochladen.' : ' ergänzt: Die vorhandenen Einträge sind geblieben, das Interior ist jetzt angemeldet.') : null,
                r.warnings.length ? h('div.notice.warn', h('ul', r.warnings.map((w) => h('li', w)))) : null,
                h('div.notice.info', r.remote ? 'server.cfg: ' : 'Ordner nach „resources“ kopieren → server.cfg: ', h('code', `ensure ${base(r.folder)}`))),
              buttons: Sftp.resultButtons(r),
            });
            return false;
          },
        },
      ],
    });
  }

  return { init, show, open, get dirty() { return S.dirty; } };
})();
