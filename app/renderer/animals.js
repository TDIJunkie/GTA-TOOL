'use strict';
// Animal Studio: Tiere erstellen (GTA-Vorlage oder eigenes 3D-Modell), ansehen, Größe, Animationen, Texturen, Blender, Export

const AnimalStudio = (() => {
  const { h, call, toast, modal, kb, base } = UI;

  const S = {
    model: null,       // Ergebnis von animal.analyze
    sel: null,         // { type: 'overview' } | { type: 'animal', name }
    dirty: false,
    blender: {},       // 'tier:name' | 'tieranim:name|clip' -> 'open'
    texCache: {},
    clip: {},          // name -> gewählter Clip (id)
    rig: null,         // Name des geladenen 3D-Modells
    version: 0,
    speed: 1,
    mover: false,
  };
  let templates = null;
  const $ = (id) => document.getElementById(id);
  const m1 = (v) => `${Number(v || 0).toFixed(2).replace('.', ',')} m`;
  const sec = (s) => `${Number(s || 0).toFixed(2).replace('.', ',')} s`;
  const pct = (v) => `${Math.round(v * 100)} %`;
  const FRONT = [0.9, 0.3, -0.75];   // schräg von vorn
  const ICON = { quad: '🐕', bird: '🐦', fish: '🐟', ape: '🐒' };
  const ROLES = {
    idle: { icon: '🧍', quad: 'Stehen', fish: 'Ruhen' },
    walk: { icon: '🚶', quad: 'Laufen', fish: 'Schwimmen' },
    run: { icon: '🏃', quad: 'Rennen', bird: 'Fliegen', fish: 'Schnell schwimmen' },
  };
  const roleName = (r, kind) => ROLES[r][kind] || ROLES[r].quad;

  // ================================================================ Start

  function init() {
    document.querySelectorAll('[data-topen]').forEach((b) => b.addEventListener('click', () => pickAndOpen(b.dataset.topen, false)));
    $('ts-new').addEventListener('click', () => newDialog('new'));
    $('ts-own').addEventListener('click', () => newDialog('own'));
    $('ts-orig').addEventListener('click', () => newDialog('original'));
    $('ts-add').addEventListener('click', addDialog);
    $('ts-close').addEventListener('click', closeAll);
    $('ts-export').addEventListener('click', exportDialog);
    const view = $('view-animal');
    const dz = $('tdropzone');
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); });
    view.addEventListener('dragleave', (e) => { if (!view.contains(e.relatedTarget)) dz.classList.remove('over'); });
    view.addEventListener('drop', (e) => {
      e.preventDefault(); dz.classList.remove('over');
      const paths = [...e.dataTransfer.files].map((f) => window.api.pathForFile(f)).filter(Boolean);
      if (!paths.length) return;
      if (paths.length === 1 && /\.(glb|gltf|fbx|obj|stl|blend)$/i.test(paths[0])) newDialog('own', paths[0]);
      else open(paths, !!S.model);
    });
    window.api.on('tex:updated', ({ file, name }) => {
      if (App.view !== 'animal' || !S.model || !S.model.animals.some((a) => a.ytds.includes(file) || a.models.includes(file))) return;
      touched();
      toast(`Textur „${name}“ wurde übernommen.`);
      render(true);
    });
    window.api.on('blender', async ({ model, state, error, studio, name, clip, textures, warnings }) => {
      if (studio !== 'animal') return;
      if (state === 'applied') {
        S.blender[model] = 'open';
        touched();
        UI.blenderDone({ textures, warnings }, clip ? `Animation „${clip}“ aus Blender übernommen` : `„${name}“ aus Blender übernommen`);
        await reanalyze();
        if (App.view === 'animal') renderAll(true);
      } else if (state === 'error') toast(`Blender: ${error}`, 'error', 12000);
      else if (state === 'closed') { delete S.blender[model]; if (App.view === 'animal' && S.model) render(true); }
    });
    document.addEventListener('keydown', (e) => {
      if (App.view !== 'animal' || e.code !== 'Space' || !S.sel || S.sel.type !== 'animal') return;
      if (e.target.closest('input, textarea, select, button') || document.querySelector('.modal-back')) return;
      e.preventDefault();
      const V = window.Viewer3D;
      if (V && V.animHasRig()) V.animPlay(!V.animState().playing);
    });
  }

  /** Dateien haben sich geändert: Vorschau und Texturen neu laden */
  function touched() { S.dirty = true; S.version++; S.rig = null; S.texCache = {}; updateStatus(); }

  async function show() {
    await call('studio:set', { studio: 'animal' }, { quiet: true });
    S.rig = null;   // die 3D-Ansicht teilen sich alle Studios
    renderAll();
  }

  async function pickAndOpen(kind, add) {
    const paths = await call('dialog:open', { kind });
    if (paths && paths.length) await open(paths, add);
  }

  function addDialog() {
    modal({
      title: 'Weiteres Tier hinzufügen',
      body: h('p.muted', 'Das Tier kommt zu den bereits geöffneten dazu und wird zusammen exportiert.'),
      buttons: [
        { label: '🌐 Vom Server (SFTP/FTP)', onClick: () => Sftp.importTo(AnimalStudio, true) },
        { label: '📁 Ordner', onClick: () => pickAndOpen('folder', true) },
        { label: '🗜 ZIP / RAR', onClick: () => pickAndOpen('archive', true) },
        { label: '📄 Dateien', onClick: () => pickAndOpen('animalfiles', true) },
        { label: '🧊 Eigenes 3D-Modell', onClick: () => { newDialog('own'); } },
        { label: '✨ Neues Tier', primary: true, onClick: () => { newDialog('new'); } },
      ],
    });
  }

  async function open(paths, add) {
    if (!add && S.model && S.dirty && !await UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true })) return;
    const m = await call('animal:open', { paths, add }, { busyText: 'Tiere werden gelesen …' });
    if (!m) return;
    if (!m.animals.length) { toast('In den Dateien wurde kein Tier gefunden. Gebraucht werden mindestens .yft und .ydd.', 'warn', 9000); if (!add) return; }
    S.model = m;
    if (!add) { S.dirty = false; S.sel = null; S.clip = {}; }
    S.version++; S.rig = null; S.texCache = {};
    if (!findSel()) S.sel = m.animals.length ? { type: 'animal', name: m.animals[0].name } : { type: 'overview' };
    toast(m.animals.length === 1 ? 'Tier geladen.' : `${m.animals.length} Tiere geladen.`);
    for (const w of m.warnings.slice(0, 4)) toast(w, 'warn', 9000);
    renderAll();
  }

  async function reanalyze() { const m = await call('animal:analyze'); if (m) S.model = m; }

  async function closeAll() {
    if (S.dirty && !await UI.confirm('Schließen?', 'Nicht exportierte Änderungen gehen verloren. Wirklich schließen?', 'Schließen', { danger: true })) return;
    await call('session:close');
    Object.assign(S, { model: null, sel: null, dirty: false, texCache: {}, clip: {}, rig: null });
    renderAll();
  }

  async function changed(sel) {
    touched();
    await reanalyze();
    if (sel) S.sel = sel;
    if (!findSel()) S.sel = S.model.animals.length ? { type: 'animal', name: S.model.animals[0].name } : { type: 'overview' };
    renderAll(true);
  }

  /** Aufruf mit Ladeanzeige; bei Erfolg neu einlesen. */
  async function run(op, args, busyText, done) {
    const r = await call(`animal:${op}`, args, { busyText });
    if (!r) return null;
    await changed(r.name ? { type: 'animal', name: r.name } : null);
    if (done) toast(typeof done === 'function' ? done(r) : done);
    return r;
  }

  let token = 0;   // laufende 3D-Ansicht; ältere Aufrufe brechen ab

  // ================================================================ Neues Tier

  const SLUG = (s) => s.toLowerCase().replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss').replace(/[^a-z0-9]+/g, '_').replace(/^[^a-z]+|_+$/g, '').slice(0, 40);

  /** kind: 'new' (Kopie eines GTA-Tieres), 'own' (eigenes 3D-Modell), 'original' (GTA-Tier ersetzen) */
  async function newDialog(kind, ownFile) {
    if (!App.keys.loaded) { toast('Dafür wird GTA V gebraucht. Bitte in den Einstellungen den GTA-V-Ordner angeben.', 'warn', 8000); App.openSettings(); return; }
    if (!templates) templates = await call('animal:templates');
    if (!templates) return;
    const st = { id: 'a_c_retriever', role: 'walk', file: ownFile || null, slugTouched: false, scale: 1, size: null };
    const list = h('div.animal-list');
    const label = h('input', { type: 'text', placeholder: 'z. B. Schattenwolf', oninput: () => { if (!st.slugTouched) slug.value = SLUG(label.value); } });
    const slug = h('input', { type: 'text', placeholder: 'z. B. schattenwolf', oninput: () => { st.slugTouched = true; } });
    const scaleOut = h('span.mono');
    const scale = h('input', { type: 'range', min: 30, max: 300, step: 5, value: 100, oninput: () => { st.scale = Number(scale.value) / 100; syncScale(); } });
    const syncScale = () => { scaleOut.textContent = `${pct(st.scale)}${st.size ? ` · ${m1(st.size.length * st.scale)} lang, ${m1(st.size.height * st.scale)} hoch` : ''}`; };
    const viewer = h('div.viewer.animal-preview', h('div.viewer-status', 'Vorschau wird geladen …'));
    const fileName = h('span.muted.small', st.file ? base(st.file) : 'Noch keine Datei gewählt');
    let my = 0;
    token++;   // die 3D-Ansicht gehört jetzt dem Dialog
    S.rigName = null;
    const preview = async () => {
      const mine = ++my;
      const status = viewer.querySelector('.viewer-status');
      status.classList.remove('err');
      status.textContent = 'Tier wird aus GTA gelesen …';
      const r = await window.api.invoke('animal:preview', { id: st.id });
      if (mine !== my || !viewer.isConnected) return;
      if (!r.ok) { status.textContent = r.error; status.classList.add('err'); return; }
      st.size = r.data; syncScale();
      try {
        const V = await viewer3d();
        V.mount(viewer);
        await V.animLoadRig(r.data.glb, {});
        S.rig = null;
        const t = templates.find((x) => x.id === st.id);
        const names = { fish: ['swim'], bird: ['walk'] }[t.kind] || ['walk'];
        const a = r.data.anim && await window.api.invoke('anim:clipByName', { file: r.data.anim, names });
        if (mine !== my || !viewer.isConnected) return;
        if (a && a.ok && a.data) { V.animSetLoop(true); V.animSpeed(1); V.animSetFollow(true); V.animSetClip(a.data, { mover: false, play: true }); }
        V.view(...FRONT);
        status.textContent = `${t.label} · ${m1(r.data.length)} lang · ${m1(r.data.height)} hoch`;
      } catch (e) { status.textContent = e.message; status.classList.add('err'); }
    };
    const fill = () => {
      list.innerHTML = '';
      for (const g of [...new Set(templates.map((t) => t.group))]) {
        list.append(h('div.tree-label', g));
        for (const t of templates.filter((x) => x.group === g)) {
          list.append(h(`div.tree-item${t.id === st.id ? '.active' : ''}`, { onclick: () => { st.id = t.id; fill(); preview(); } }, h('span.ico', ICON[t.kind]), h('span.name', t.label)));
        }
      }
    };
    const T = {
      new: { title: 'Neues Tier erstellen', text: 'Wähle das GTA-Tier, das deinem am ähnlichsten ist. Du bekommst eine eigene Kopie, die du komplett umbauen kannst. Stehen, Laufen und Rennen sind schon dabei.', ok: '✨ Tier erstellen' },
      own: { title: 'Tier aus eigenem 3D-Modell', text: 'Wähle deine 3D-Datei und das GTA-Tier mit dem ähnlichsten Körperbau. Dein Modell bekommt dessen Skelett und Animationen. Das Einpassen machst du in Blender mit drei Knöpfen.', ok: '🧊 In Blender öffnen' },
      original: { title: 'GTA-Tier bearbeiten', text: 'Das Tier behält seinen Originalnamen und wird im ganzen Spiel ersetzt. Alle Exemplare sehen dann so aus wie deins. Willst du ein zusätzliches Tier, nimm „Neues Tier“.', ok: '🦌 Bearbeiten' },
    }[kind];
    modal({
      title: T.title,
      wide: true,
      body: h('div',
        h('p.muted', T.text),
        kind === 'own' ? h('div.field', h('label', '3D-Modell (GLB, FBX, OBJ, STL, BLEND)'), h('div.row.gap-s', h('button.btn', {
          onclick: async () => { const f = await call('dialog:open', { kind: 'model3d' }); if (f && f[0]) { st.file = f[0]; fileName.textContent = base(f[0]); if (!label.value) { label.value = base(f[0]).replace(/\.\w+$/, ''); if (!st.slugTouched) slug.value = SLUG(label.value); } } },
        }, '📄 Datei wählen …'), fileName)) : null,
        h('div.animal-new', list, h('div', viewer,
          kind === 'original' ? null : h('div',
            h('div.animal-fields',
              h('div.field', h('label', 'Name'), label),
              h('div.field', h('label', 'Spawn-Name'), slug)),
            h('label.pos-row', h('span', 'Größe'), scale, scaleOut))))),
      buttons: [
        { label: 'Abbrechen' },
        { label: T.ok, primary: true, onClick: async () => {
          if (kind === 'original') {
            const r = await run('original', { template: st.id }, 'Tier wird aus GTA geholt …', 'GTA-Tier geöffnet. Es wird beim Export ersetzt.');
            return !r;
          }
          if (kind === 'own' && !st.file) { toast('Bitte zuerst deine 3D-Datei wählen.', 'warn'); return true; }
          const r = await run('new', { template: st.id, name: slug.value.trim(), label: label.value.trim(), scale: st.scale }, 'Tier wird erstellt …', kind === 'new' ? 'Tier erstellt – mit Stehen, Laufen und Rennen.' : null);
          if (!r) return true;
          if (kind === 'own') openBlender(find(r.name), st.file);
          return false;
        } },
      ],
      onClose: () => { my++; if (S.model) render(true); },
    });
    if (ownFile) { label.value = base(ownFile).replace(/\.\w+$/, ''); slug.value = SLUG(label.value); }
    fill(); syncScale();
    const act = list.querySelector('.active');
    if (act) act.scrollIntoView({ block: 'center' });
    preview();
  }

  // ================================================================ Rendering

  const find = (name) => S.model && S.model.animals.find((a) => a.name === name);
  function findSel() {
    if (!S.model || !S.sel) return null;
    if (S.sel.type === 'overview') return S.sel;
    return find(S.sel.name) ? S.sel : null;
  }
  function select(sel) { S.sel = sel; renderTree(); render(); }

  function renderAll(keepScroll) {
    const loaded = !!S.model;
    $('ts-empty').classList.toggle('hidden', loaded);
    $('ts-main').classList.toggle('hidden', !loaded);
    $('ts-export').disabled = !loaded || !S.model.animals.length;
    updateStatus();
    if (!loaded) return;
    renderTree();
    render(keepScroll);
  }

  function updateStatus() {
    const t = $('ts-status-text');
    if (!S.model) { t.textContent = 'Erstelle ein neues Tier oder öffne ein vorhandenes.'; return; }
    const n = S.model.animals.length;
    const bad = S.model.animals.filter((a) => a.problems.length).length;
    t.textContent = `${n} ${n === 1 ? 'Tier' : 'Tiere'}${bad ? ` · ⚠ ${bad} mit Hinweisen` : ''}${S.dirty ? ' · ● Änderungen nicht exportiert' : ''}`;
  }

  function renderTree() {
    const tree = $('ts-tree');
    tree.innerHTML = '';
    const sel = S.sel || {};
    tree.append(h(`div.tree-item${sel.type === 'overview' ? '.active' : ''}`, { onclick: () => select({ type: 'overview' }) }, h('span.ico', '📋'), h('span.name', 'Übersicht')));
    tree.append(h('div.tree-label', `🐕 Tiere (${S.model.animals.length})`));
    for (const a of S.model.animals) {
      tree.append(h(`div.tree-item${sel.type === 'animal' && sel.name === a.name ? '.active' : ''}`, { onclick: () => select({ type: 'animal', name: a.name }), title: a.name },
        h('span.ico', ICON[a.kind] || '🐕'), h('span.name', a.label),
        a.encrypted ? h('span.lock', '🔒') : a.problems.length ? h('span.lock', { title: a.problems.join('\n') }, '⚠') : null));
    }
  }

  let renderSeq = 0;
  async function render(keepScroll) {
    const my = ++renderSeq;
    const c = $('ts-content');
    const scroll = c.scrollTop;
    const s = findSel();
    const node = !s || s.type === 'overview' ? viewOverview() : await viewAnimal(find(s.name));
    if (my !== renderSeq) return;
    c.innerHTML = '';
    c.append(node);
    c.scrollTop = keepScroll ? scroll : 0;
    const v = c.querySelector('.viewer');
    if (v) attachViewer(v);
  }

  function action(icon, title, text, onClick, disabled) {
    return h('button.action', { onclick: onClick, disabled: disabled || null }, h('span.a-ico', icon), h('span', h('div.a-title', title), h('div.a-text', text)));
  }

  function viewOverview() {
    const m = S.model;
    return h('div',
      h('div.content-head', h('div.title-block', h('h1', 'Übersicht'), h('div.subtitle', `${m.animals.length} ${m.animals.length === 1 ? 'Tier' : 'Tiere'} in diesem Paket`))),
      m.warnings.length ? h('div.notice.warn', h('b', 'Hinweise'), h('ul', m.warnings.slice(0, 12).map((w) => h('li', w)))) : null,
      h('div.actions',
        action('✨', 'Neues Tier erstellen', 'Eigene Kopie eines GTA-Tieres', () => newDialog('new')),
        action('🧊', 'Aus eigenem 3D-Modell', 'GLB, FBX, OBJ, STL oder BLEND', () => newDialog('own')),
        action('🦌', 'GTA-Tier bearbeiten', 'Ersetzt das Original im Spiel', () => newDialog('original')),
        action('➕', 'Tier öffnen', 'Heruntergeladen oder vom Server', addDialog),
        action('📦', 'Als FiveM-Resource exportieren', 'Mit Test-Befehl /tier', exportDialog, !m.animals.length)),
      h('div.section', h('div.section-head', h('h3', 'Alle Tiere')),
        h('div.list', m.animals.map((a) => h('div.list-row.clickable', { onclick: () => select({ type: 'animal', name: a.name }) },
          h('span', ICON[a.kind] || '🐕'),
          h('div.grow', h('div.name', a.label), h('div.muted.small', `${a.name} · ${a.mode === 'replace' ? 'ersetzt das GTA-Tier' : 'eigenes Tier'} · ${m1(a.length)} lang`)),
          a.problems.length ? h('span', { title: a.problems.join('\n') }, '⚠') : h('span', '✅'))))),
      m.other.length ? h('div.section', h('div.section-head', h('h3', 'Weitere Dateien')), h('p.muted.small', 'Gehören zu keinem erkannten Tier und werden unverändert mit exportiert: ', m.other.map(base).join(', '))) : null);
  }

  // ---------------------------------------------------------------- Tier

  async function viewAnimal(a) {
    const bKey = `tier:${a.name}`;
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', a.label),
      h('div.subtitle', `${a.mode === 'replace' ? 'Ersetzt das GTA-Tier' : 'Eigenes Tier'} · Spawn-Name: ${a.name}${a.baseLabel && a.mode !== 'replace' ? ` · Grundlage: ${a.baseLabel}` : ''}`))));
    if (a.encrypted) { wrap.append(h('div.notice.warn', 'Dieses Tier ist verschlüsselt (FiveM-Escrow) und kann weder angezeigt noch bearbeitet werden.')); return wrap; }
    if (S.blender[bKey] === 'open') wrap.append(h('div.notice.info', 'In Blender geöffnet. Wenn du fertig bist: rechts (Taste N) → „GTA Tool“ → „Speichern & zurück zum GTA Tool“. Form und Texturen werden automatisch übernommen.'));
    const missing = Object.keys(ROLES).filter((r) => !a.roles[r]);
    if (a.problems.length) {
      wrap.append(h('div.notice.warn', h('ul', a.problems.map((p) => h('li', p))),
        h('div.row.gap-s',
          a.mode === 'nometa' ? h('button.btn.small.primary', { onclick: () => templateDialog(a, 'complete') }, '🔧 Einstellungen ergänzen') : null,
          a.mode !== 'nometa' && missing.length ? h('button.btn.small.primary', {
            onclick: () => run('fillAnims', { name: a.name }, 'Animationen werden ergänzt …', (r) => (r.added.length ? `Ergänzt von „${r.from}“: ${r.added.join(', ')}` : 'Es konnte nichts ergänzt werden.')),
          }, '🔧 Fehlende Animationen ergänzen') : null)));
    }

    // 3D mit den drei Pflicht-Animationen
    const clip = currentClip(a);
    const viewer = h('div.viewer.tall', h('div.viewer-status', '3D wird vorbereitet …'),
      h('div.viewer-bar', h('button.btn.small', { onclick: () => window.Viewer3D && window.Viewer3D.view(...FRONT) }, '⟲ Ansicht'),
        h('span.viewer-hint', 'Linke Maustaste: drehen · Rechte: verschieben · Mausrad: zoomen · Leertaste: Start/Pause')));
    viewer._animal = a; viewer._clip = clip;
    wrap.append(viewer, playerBar(clip));
    wrap.append(h('div.animal-roles', Object.keys(ROLES).map((r) => {
      const c = a.roles[r];
      const key = c && `tieranim:${a.name}|${c.id}`;
      return h(`div.card.animal-role${c && clip && clip.id === c.id ? '.active' : ''}`,
        h('div.name', `${ROLES[r].icon} ${roleName(r, a.kind)}`),
        h('div.muted.small', c ? `${c.name} · ${sec(c.duration)}` : 'fehlt'),
        c ? h('div.row.gap-s.wrap',
          h('button.btn.small.primary', { onclick: () => { S.clip[a.name] = c.id; render(true); } }, '▶ Ansehen'),
          h('button.btn.small', { title: 'Bewegung in Blender ändern', disabled: S.blender[key] === 'open' || null, onclick: () => animBlender(a, c) }, '🧊 Blender'),
          h('button.btn.small', { title: 'Schneller oder langsamer', onclick: () => tempoDialog(a, c) }, '⏱ Tempo')) : null);
    })));
    if (a.clips.length > 3) {
      wrap.append(h('details.mount-panel', { open: S.clipsOpen || null, ontoggle: (e) => { S.clipsOpen = e.target.open; } },
        h('summary', `🎞 Alle ${a.clips.length} Animationen dieses Tieres`),
        h('p.muted.small', 'Das Spiel findet die Bewegungen über ihren Namen, deshalb können sie nicht umbenannt werden.'),
        h('div.list', a.clips.map((c) => h(`div.list-row.clickable${clip && clip.id === c.id ? '.active' : ''}`, { onclick: () => { S.clip[a.name] = c.id; render(true); } },
          h('div.grow', h('div.name', c.name)), h('span.muted.small', sec(c.duration)),
          h('button.btn.small', { onclick: (e) => { e.stopPropagation(); animBlender(a, c); } }, '🧊 Blender'),
          h('button.btn.small', { onclick: (e) => { e.stopPropagation(); tempoDialog(a, c); } }, '⏱ Tempo'))))));
    }

    wrap.append(h('div.cards',
      h('div.card', h('div.k', 'Größe'), h('div.v', `${m1(a.length)} lang · ${m1(a.height)} hoch`)),
      h('div.card', h('div.k', 'Animationen'), h('div.v', a.ownAnims ? '✓ eigene Datei' : 'von GTA')),
      h('div.card', h('div.k', 'Fellfarben'), h('div.v', a.coats > 1 ? `${a.coats} (Spiel wählt zufällig)` : '1')),
      h('div.card', h('div.k', 'Dreiecke'), h('div.v', a.triangles.toLocaleString('de-DE')))));

    const own = a.mode === 'addon';
    wrap.append(h('div.actions',
      action('🧊', 'In Blender bearbeiten', 'Form, Muster und Texturen ändern', () => openBlender(a), S.blender[bKey] === 'open'),
      action('📥', 'Durch eigenes 3D-Modell ersetzen', 'GLB, FBX, OBJ … in Blender einpassen', async () => {
        const f = await call('dialog:open', { kind: 'model3d' });
        if (f && f[0]) openBlender(a, f[0]);
      }, S.blender[bKey] === 'open'),
      action('🎨', 'Live-Editor', 'Bilder, Logos und Muster direkt aufs Fell ziehen', () => liveEdit(a), !a.ytds.length),
      action('📏', 'Größe ändern', own ? 'Samt Skelett und Animationen' : 'Nur bei eigenen Tieren', () => scaleDialog(a), !own),
      action('🧠', 'Verhalten', own ? 'Friedlich, scheu, angriffslustig …' : 'Nur bei eigenen Tieren', () => templateDialog(a, 'behaviour'), !own),
      a.coats > 1 ? action('🖌', 'Alle Fellfarben angleichen', 'Die erste Fellfarbe auf alle übertragen', async () => {
        if (await UI.confirm('Fellfarben angleichen?', `Dieses Tier hat ${a.coats} Fellfarben und das Spiel wählt zufällig eine aus. Danach sehen alle wie die erste aus.`, 'Angleichen')) await run('sameCoat', { name: a.name }, 'Fellfarben werden angeglichen …', 'Alle Fellfarben sind jetzt gleich.');
      }) : null,
      action('✏', 'Umbenennen', 'Name und Spawn-Name', () => renameDialog(a)),
      action('🗑', 'Löschen', 'Tier aus dem Paket entfernen', async () => {
        if (await UI.confirm('Tier löschen?', `„${a.label}“ mit Texturen, Einstellungen und eigenen Animationen entfernen?`, 'Löschen', { danger: true })) {
          const r = await call('animal:delete', { name: a.name }, { busyText: 'Wird gelöscht …' });
          if (r) { toast('Gelöscht.'); await changed({ type: 'overview' }); }
        }
      })));

    const code = `local model = joaat('${a.name}')\nRequestModel(model)\nwhile not HasModelLoaded(model) do Wait(0) end\nlocal p = GetOffsetFromEntityInWorldCoords(PlayerPedId(), 0.0, 3.0, 0.0)\nlocal tier = CreatePed(28, model, p.x, p.y, p.z, 0.0, true, false)\nTaskWanderStandard(tier, 10.0, 10)`;
    wrap.append(h('details.mount-panel', { open: S.codeOpen || null, ontoggle: (e) => { S.codeOpen = e.target.open; } },
      h('summary', '🧾 Im eigenen Script benutzen (Lua)'), h('pre.code', code),
      h('button.btn.small', { onclick: async () => { try { await navigator.clipboard.writeText(code); toast('Code kopiert.'); } catch { toast('Kopieren nicht möglich.', 'error'); } } }, '📋 Code kopieren')));

    for (const f of a.models) wrap.append(await textureSection(f, a.models.length > 1 ? `Eingebettete Texturen (${base(f)})` : 'Eingebettete Texturen', true));
    for (const y of a.ytds) wrap.append(await textureSection(y, `Texturen aus ${base(y)}`));
    return wrap;
  }

  function currentClip(a) {
    const want = S.clip[a.name];
    const c = a.clips.find((x) => x.id === want);
    if (c) return c;
    const r = a.roles.walk || a.roles.idle || a.roles.run;
    return (r && a.clips.find((x) => x.id === r.id)) || a.clips[0] || null;
  }

  function playerBar(c) {
    if (!c) return h('span');
    const V = () => window.Viewer3D;
    const play = h('button.btn.primary.small', { title: 'Start / Pause (Leertaste)', onclick: () => V() && V().animPlay(!V().animState().playing) }, '⏸');
    const slider = h('input.grow', { type: 'range', min: 0, max: Math.max(c.duration, 0.01), step: 0.001, value: 0 });
    const label = h('span.muted.small.mono', `0,00 / ${sec(c.duration)}`);
    let dragging = false;
    slider.addEventListener('pointerdown', () => { dragging = true; if (V()) V().animPlay(false); });
    slider.addEventListener('pointerup', () => { dragging = false; });
    slider.addEventListener('input', () => { if (V()) V().animSeek(Number(slider.value)); });
    const speed = h('select', { title: 'Abspielgeschwindigkeit (nur Vorschau)', onchange: (e) => { S.speed = Number(e.target.value); if (V()) V().animSpeed(S.speed); } },
      [0.1, 0.25, 0.5, 1, 1.5, 2].map((v) => h('option', { value: v, selected: v === S.speed || null }, `${String(v).replace('.', ',')}×`)));
    const bar = h('div.player-bar', h('b', c.name), play, slider, label, speed,
      h('label.check.small', { title: 'Das Tier läuft wirklich vorwärts' }, h('input', { type: 'checkbox', checked: S.mover || null, onchange: (e) => { S.mover = e.target.checked; render(true); } }), ' Laufweg'));
    bar._update = (st) => {
      play.textContent = st.playing ? '⏸' : '▶';
      if (!dragging) slider.value = st.time;
      label.textContent = `${st.time.toFixed(2).replace('.', ',')} / ${sec(st.duration)}`;
    };
    return bar;
  }

  // ================================================================ 3D

  async function viewer3d() {
    if (!window.Viewer3D) await new Promise((r) => window.addEventListener('viewer3d-ready', r, { once: true }));
    return window.Viewer3D;
  }

  async function attachViewer(el) {
    const my = ++token;
    const a = el._animal, c = el._clip;
    const V = await viewer3d();
    if (my !== token || !el.isConnected) return;
    V.mount(el);
    const status = el.querySelector('.viewer-status');
    const bar = el.parentElement.querySelector('.player-bar');
    try {
      const key = `${a.name}|${S.version}`;
      if (!V.animHasRig() || S.rig !== key) {
        status.textContent = 'Tier wird geladen …';
        const r = await window.api.invoke('animal:rig', { name: a.name });
        if (my !== token) return;
        if (!r.ok) throw new Error(r.error);
        const keep = S.rigName === a.name && V.animHasRig();
        await V.animLoadRig(r.data.glb, { keepCamera: keep });
        if (!keep) V.view(...FRONT);
        S.rigName = a.name;
        if (my !== token) return;
        S.rig = key;
      }
      if (!c || !a.animFile) { status.textContent = 'Keine Animation vorhanden.'; return; }
      const smp = await window.api.invoke('anim:sample', { file: a.animFile, clip: c.id });
      if (my !== token) return;
      if (!smp.ok) throw new Error(smp.error);
      V.animSetLoop(true); V.animSpeed(S.speed); V.animSetFollow(true);
      V.animOn((st) => { if (bar && bar._update) bar._update(st); });
      const n = V.animSetClip(smp.data, { mover: S.mover, play: true });
      status.textContent = n ? `${a.label} · ${c.name}` : 'Diese Animation passt nicht zum Skelett des Tieres.';
      status.classList.toggle('err', !n);
    } catch (e) {
      if (my !== token) return;
      status.textContent = `3D-Vorschau nicht möglich: ${e.message}`;
      status.classList.add('err');
    }
  }

  // ================================================================ Aktionen

  async function openBlender(a, ownModel) {
    const r = await call('animal:blender', { name: a.name, ownModel: ownModel || '' }, { busyText: 'Blender wird vorbereitet …' });
    if (!r) return;
    S.blender[`tier:${a.name}`] = 'open';
    toast(ownModel
      ? 'Blender startet mit deinem Modell. Rechts (Taste N) → „GTA Tool“: „Einpassen“, dann „Zum Tier machen“, dann „Speichern & zurück“.'
      : 'Blender startet mit dem Tier. Zum Übernehmen: Seitenleiste (N) → „GTA Tool“ → „Speichern & zurück“.', 'info', 12000);
    render(true);
  }

  async function animBlender(a, c) {
    const r = await call('animal:animBlender', { name: a.name, clip: c.id, clipName: c.name }, { busyText: 'Blender wird vorbereitet …' });
    if (!r) return;
    S.blender[r.key] = 'open';
    toast('Blender startet mit Tier und Animation. Zum Übernehmen: Seitenleiste (N) → „GTA Tool“ → „Speichern & zurück“.', 'info', 10000);
    if (!a.ownAnims) await changed(); else render(true);
  }

  function liveEdit(a) {
    const letters = (t) => {
      // andere Fellfarben: head_diff_000_a_whi → _b_whi, _c_whi
      const m = /^(.+_diff_\d{3}_)a(_\w+)?$/i.exec(t.name || '');
      if (!m || a.coats < 2) return [];
      const rx = new RegExp(`^${m[1]}[b-z]${m[2] ? '_\\w+' : ''}$`, 'i');
      return a.ytds.flatMap((y) => ((S.texCache[y] && S.texCache[y].textures) || []).filter((x) => rx.test(x.name)).map((x) => ({ file: y, name: x.name })));
    };
    window.LiveEdit.open({
      title: a.label, main: { file: a.body, ytds: a.ytds }, decals: null, prefer: 'paint', spread: true, keys: [`tier:${a.name}`],
      variants: letters, variantsLabel: `Auch auf die anderen Fellfarben (${a.coats - 1})`,
      note: a.coats > 1 ? `Dieses Tier hat ${a.coats} Fellfarben, das Spiel wählt zufällig eine aus. Damit deine Änderung immer zu sehen ist, übernimm sie für alle.` : null,
      onApplied: () => touched(),
      onClose: async (did) => { S.rig = null; if (App.view !== 'animal') return; if (did) await changed(); else render(true); },
    });
  }

  function scaleDialog(a) {
    const st = { v: a.scale || 1 };
    const out = h('span.mono');
    const sync = () => { const k = st.v / (a.scale || 1); out.textContent = `${pct(st.v)} · ${m1(a.length * k)} lang · ${m1(a.height * k)} hoch`; };
    const slider = h('input', { type: 'range', min: 30, max: 300, step: 5, value: Math.round(st.v * 100), oninput: (e) => { st.v = Number(e.target.value) / 100; sync(); } });
    sync();
    modal({
      title: `Größe – ${a.label}`,
      body: h('div',
        h('p.muted', 'Modell, Skelett, Gewicht und Animationen werden zusammen angepasst, damit das Tier weiter sauber läuft.'),
        h('label.pos-row', h('span', 'Größe'), slider, out),
        h('div.notice.info', 'Womit das Tier an Wänden und Fahrzeugen anstößt, kommt weiter vom GTA-Tier. Bei sehr großen oder kleinen Tieren kannst du das unter „Verhalten“ → „Körpergröße“ auf ein passenderes Tier umstellen.')),
      buttons: [
        { label: 'Abbrechen' },
        { label: 'Übernehmen', primary: true, onClick: async () => {
          const factor = st.v / (a.scale || 1);
          if (Math.abs(factor - 1) < 0.001) return false;
          return !await run('scale', { name: a.name, factor }, 'Größe wird geändert …', 'Größe geändert.');
        } },
      ],
    });
  }

  async function templateDialog(a, op) {
    if (!templates) templates = await call('animal:templates');
    if (!templates) return;
    const options = (none) => [none ? h('option', { value: '' }, none) : null, ...[...new Set(templates.map((t) => t.group))].map((g) => h('optgroup', { label: g },
      templates.filter((t) => t.group === g).map((t) => h('option', { value: t.id, selected: (!none && t.id === a.base) || null }, t.label))))];
    const like = h('select', options(op === 'behaviour' ? '— unverändert —' : null));
    const size = h('select', options('— unverändert —'));
    const complete = op === 'complete';
    modal({
      title: complete ? `Einstellungen ergänzen – ${a.label}` : `Verhalten – ${a.label}`,
      body: h('div',
        h('p.muted', complete
          ? 'Wähle das GTA-Tier, das deinem am ähnlichsten ist. Skelett und Körperbau müssen passen, sonst sehen die Bewegungen falsch aus.'
          : 'Das Tier benimmt sich danach wie das gewählte GTA-Tier. Aussehen und Animationen bleiben.'),
        h('div.field', h('label', complete ? 'Wie welches GTA-Tier?' : 'Benimmt sich wie'), like,
          complete ? null : h('div.hint', 'Beispiele: Berglöwe greift an · Reh flieht · Retriever ist zutraulich.')),
        complete ? null : h('div.field', h('label', 'Körpergröße fürs Anstoßen wie'), size)),
      buttons: [
        { label: 'Abbrechen' },
        { label: 'Übernehmen', primary: true, onClick: async () => (complete
          ? !await run('complete', { name: a.name, template: like.value }, 'Einstellungen werden ergänzt …', (r) => r.hint || 'Einstellungen ergänzt.')
          : !like.value && !size.value ? false : !await run('behaviour', { name: a.name, template: like.value, capsule: size.value }, 'Wird gespeichert …', 'Verhalten geändert.')) },
      ],
    });
  }

  function renameDialog(a) {
    const label = h('input', { type: 'text', value: a.label });
    const slug = h('input', { type: 'text', value: a.name, disabled: a.mode === 'replace' || null });
    modal({
      title: 'Tier umbenennen',
      body: h('div', h('div.field', h('label', 'Name'), label), h('div.field', h('label', 'Spawn-Name'), slug,
        h('div.hint', a.mode === 'replace' ? 'Ein ersetztes GTA-Tier muss seinen Namen behalten.' : 'Nur Kleinbuchstaben, Zahlen und _. Unter diesem Namen erscheint es im Spiel.'))),
      buttons: [{ label: 'Abbrechen' }, { label: 'OK', primary: true, onClick: async () => {
        if (Object.keys(S.blender).some((k) => k === `tier:${a.name}` || k.startsWith(`tieranim:${a.name}|`)) && slug.value.trim() !== a.name) { toast('Das Tier ist noch in Blender geöffnet. Bitte Blender zuerst schließen.', 'warn'); return true; }
        return !await run('rename', { name: a.name, newName: slug.value.trim(), label: label.value.trim() }, 'Wird umbenannt …', 'Umbenannt.');
      } }],
    });
  }

  function tempoDialog(a, c) {
    const full = a.clips.find((x) => x.id === c.id) || c;
    const st = { rate: full.rate || 1 };
    const out = h('span.mono');
    const sync = () => { out.textContent = `${pct(st.rate)} · ${sec(full.duration * (full.rate || 1) / st.rate)}`; };
    const slider = h('input', { type: 'range', min: 25, max: 300, step: 5, value: Math.round(st.rate * 100), oninput: (e) => { st.rate = Number(e.target.value) / 100; sync(); } });
    sync();
    modal({
      title: `Tempo – ${full.name}`,
      body: h('div', h('p.muted', 'So schnell bewegt sich das Tier in dieser Animation. 100 % ist das jetzige Tempo. Beim Laufen und Rennen ändert sich damit auch, wie schnell es vorankommt.'),
        h('label.pos-row', h('span', 'Tempo'), slider, out)),
      buttons: [{ label: 'Abbrechen' }, { label: 'Übernehmen', primary: true, onClick: async () => {
        const o = await call('animal:ownAnims', { name: a.name }, { busyText: 'Eigene Animations-Datei wird angelegt …' });
        if (!o) return true;
        const r = await call('anim:setTiming', { file: o.file, clip: full.id, rate: st.rate, start: full.start || 0, end: full.end || full.animDuration || full.duration }, { busyText: 'Wird gespeichert …' });
        if (!r) return true;
        S.clip[a.name] = full.id;
        await changed();
        toast('Tempo geändert.');
        return false;
      } }],
    });
  }

  // ================================================================ Texturen

  async function textureSection(file, title, embedded) {
    let info = S.texCache[file];
    if (!info) { info = await call('tex:list', { file }, { quiet: true }); if (info) S.texCache[file] = info; }
    if (!info || !info.textures.length) return h('div');
    const refresh = () => { touched(); render(true); };
    const grid = h('div.tex-grid', info.textures.map((t) => h('div.tex',
      h('div.tex-img', t.thumb ? h('img', { src: t.thumb }) : h('span.muted.small', 'keine Vorschau')),
      h('div.tex-info', h('div.tex-name', { title: t.name }, t.name), h('div.tex-meta', `${t.width}×${t.height} · ${t.format}`)),
      h('div.tex-btns.wrap',
        h('button.btn', { title: 'In Paint.NET öffnen – speichern übernimmt automatisch', onclick: async () => { const r = await call('tex:edit', { file, name: t.name }, { busyText: 'Wird geöffnet …' }); if (r) toast('In Paint.NET geöffnet – Speichern übernimmt automatisch.', 'info', 7000); } }, 'Bearbeiten'),
        h('button.btn', {
          title: 'Durch eine Bilddatei ersetzen',
          onclick: async () => {
            const p = await call('dialog:open', { kind: 'image' });
            if (!p || !p[0]) return;
            const r = await call('tex:replace', { file, name: t.name, image: p[0] }, { busyText: 'Wird ersetzt …' });
            if (r) { toast('Ersetzt.'); refresh(); }
          },
        }, 'Datei …'),
        h('button.btn', { onclick: async () => { const r = await call('tex:export', { file, names: [t.name], format: 'png' }, { busyText: 'Wird exportiert …' }); if (r) toast(`Exportiert nach ${r.outDir}`); } }, 'Export')))));
    return h('div.section', h('div.section-head', h('h3', `${title} (${info.textures.length})`)),
      embedded ? null : h('p.muted.small', 'Die Namen bleiben fest: Darüber findet das Spiel die Texturen. „diff“ ist das Fell, a/b/c sind die Fellfarben.'),
      h('div.tex-toolbar', h('button.btn', { onclick: async () => { const r = await call('tex:export', { file, names: [], format: 'png' }, { busyText: 'Wird exportiert …' }); if (r) { toast(`${r.files.length} exportiert.`); call('shell:open', { target: r.outDir }); } } }, '⬇ Alle exportieren (PNG)')),
      grid);
  }

  // ================================================================ Export

  async function exportDialog() {
    if (!S.model) return;
    const settings = await call('settings:get');
    const orig = await Sftp.originalName();
    const nameIn = h('input', { type: 'text', value: orig || (S.model.animals.length === 1 ? S.model.animals[0].name : 'tiere') });
    const dirIn = h('input', { type: 'text', value: (settings && (settings.lastResourceDir || settings.lastExportDir)) || '', placeholder: 'Bitte Ordner wählen …' });
    const testCmd = h('input', { type: 'checkbox', checked: true });
    const localField = h('div.field', h('label', 'Zielordner'), h('div.input-row', dirIn, h('button.btn', {
      onclick: async () => { const r = await call('dialog:open', { kind: 'outdir' }); if (r && r[0]) dirIn.value = r[0]; },
    }, 'Durchsuchen …')));
    const target = Sftp.targetField(localField, dirIn);
    modal({
      title: 'Tiere als FiveM-Resource exportieren',
      body: h('div',
        h('p.muted', 'Erstellt eine fertige Resource mit Modellen, Texturen, Animationen und Einstellungen.'),
        Sftp.keepNotice(orig),
        h('div.field', h('label', 'Name der Resource'), nameIn),
        target.el, localField,
        h('label.check', testCmd, ' Test-Befehle einbauen (', h('code', '/tier name'), ', ', h('code', '/tierfolgen'), ', ', h('code', '/tieranim run'), ')')),
      buttons: [
        { label: 'Abbrechen' },
        { label: '📦 Exportieren', primary: true, onClick: async () => {
          const resourceName = nameIn.value.trim();
          const r = await Sftp.runExport(target.get(), resourceName,
            (outDir) => call('animal:export', { outDir, resourceName, testCommand: testCmd.checked }, { busyText: 'Resource wird erstellt …' }));
          if (!r) return true;
          S.dirty = false; updateStatus();
          modal({
            title: '✓ Export fertig',
            body: h('div', Sftp.resultPath(r),
              h('p', `${r.animals} ${r.animals === 1 ? 'Tier' : 'Tiere'}: ${r.names.join(', ')}`),
              r.warnings.length ? h('div.notice.warn', h('ul', r.warnings.map((w) => h('li', w)))) : null,
              h('div.notice.info', r.remote ? 'server.cfg: ' : 'Ordner nach „resources“ kopieren → server.cfg: ', h('code', `ensure ${base(r.folder)}`),
                testCmd.checked ? h('span', ' · Im Spiel testen: ', h('code', `/tier ${r.names[0]}`), ', dann ', h('code', '/tierfolgen')) : null)),
            buttons: Sftp.resultButtons(r),
          });
          return false;
        } },
      ],
    });
  }

  return {
    init, show, open,
    get dirty() { return S.dirty; },
    _state: S,
  };
})();
