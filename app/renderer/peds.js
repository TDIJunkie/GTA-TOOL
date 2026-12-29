'use strict';
// Ped Studio: eigene Figuren (NPCs und Spieler-Modelle) aus GTA-Figuren erstellen, Aussehen und Texturen ändern, feste NPCs aufstellen, exportieren.

const PedStudio = (() => {
  const { h, call, toast, modal, base } = UI;
  const $ = (id) => document.getElementById(id), V = () => window.Viewer3D;
  const fresh = () => ({ model: null, sel: null, dirty: false, texCache: {}, clip: 'Stehen', rig: null, rigName: null, version: 0, looks: {} });
  const S = fresh();
  let catalog = null, token = 0;

  const FRONT = [0.45, 0.12, -1];
  const PARTS = { head: 'Kopf', berd: 'Bart / Maske', hair: 'Haare', uppr: 'Oberkörper', lowr: 'Beine', hand: 'Hände / Rucksack', feet: 'Schuhe', teef: 'Kette / Zähne', accs: 'Zubehör', task: 'Weste / Ausrüstung', decl: 'Abzeichen', jbib: 'Jacke' };
  const EXTRAS = { head: 'Hut / Helm', eyes: 'Brille', ears: 'Ohren', mouth: 'Mund', lhand: 'Linke Hand', rhand: 'Rechte Hand', lwrist: 'Uhr', rwrist: 'Armband', hip: 'Hüfte' };
  const SCENES = [['', 'Einfach stehen'], ['WORLD_HUMAN_GUARD_STAND', 'Wache stehen'], ['WORLD_HUMAN_COP_IDLES', 'Polizist, Hände am Gürtel'], ['WORLD_HUMAN_CLIPBOARD', 'Klemmbrett halten'], ['WORLD_HUMAN_STAND_MOBILE', 'Aufs Handy schauen'],
    ['WORLD_HUMAN_SMOKING', 'Rauchen'], ['WORLD_HUMAN_AA_COFFEE', 'Kaffee trinken'], ['WORLD_HUMAN_DRINKING', 'Etwas trinken'], ['WORLD_HUMAN_LEANING', 'Anlehnen'], ['WORLD_HUMAN_HANG_OUT_STREET', 'Herumstehen'], ['WORLD_HUMAN_PARTYING', 'Feiern'],
    ['WORLD_HUMAN_MUSICIAN', 'Musik machen'], ['WORLD_HUMAN_JANITOR', 'Fegen'], ['WORLD_HUMAN_GARDENER_PLANT', 'Gärtnern'], ['WORLD_HUMAN_HAMMERING', 'Hämmern'], ['WORLD_HUMAN_WELDING', 'Schweißen'], ['WORLD_HUMAN_CAR_PARK_ATTENDANT', 'Parkplatz einweisen'],
    ['WORLD_HUMAN_TOURIST_MAP', 'Stadtplan lesen'], ['WORLD_HUMAN_BINOCULARS', 'Fernglas'], ['WORLD_HUMAN_PICNIC', 'Auf dem Boden sitzen'], ['WORLD_HUMAN_YOGA', 'Yoga'], ['WORLD_HUMAN_PUSH_UPS', 'Liegestütze']];
  const SLUG = (s) => s.toLowerCase().replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss').replace(/[^a-z0-9]+/g, '_').replace(/^[^a-z]+|_+$/g, '').slice(0, 40);
  const find = (n) => S.model && S.model.peds.find((p) => p.name === n);
  const lookOf = (p) => S.looks[p.name] || p.look;

  // ================================================================ Start

  function init() {
    document.querySelectorAll('[data-popen]').forEach((b) => b.addEventListener('click', () => pickAndOpen(b.dataset.popen, false)));
    $('es-new').addEventListener('click', () => newDialog(false)); $('es-orig').addEventListener('click', () => newDialog(true));
    $('es-add').addEventListener('click', addDialog); $('es-close').addEventListener('click', closeAll); $('es-export').addEventListener('click', exportDialog);
    const view = $('view-ped'), dz = $('es-drop');
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); });
    view.addEventListener('dragleave', (e) => { if (!view.contains(e.relatedTarget)) dz.classList.remove('over'); });
    view.addEventListener('drop', (e) => {
      e.preventDefault(); dz.classList.remove('over');
      const paths = [...e.dataTransfer.files].map((f) => window.api.pathForFile(f)).filter(Boolean);
      if (paths.length) open(paths, !!S.model);
    });
    window.api.on('tex:updated', ({ file, name }) => {
      if (App.view !== 'ped' || !S.model || !S.model.peds.some((p) => files(p).includes(file))) return;
      touched(); toast(`Textur „${name}“ wurde übernommen.`); render(true);
    });
  }
  const files = (p) => [...new Set([...p.parts, ...p.props].flatMap((x) => x.textures.map((t) => t.file)))];
  function touched() { S.dirty = true; S.version++; S.rig = null; S.texCache = {}; status(); }
  async function show() { await call('studio:set', { studio: 'ped' }, { quiet: true }); S.rig = null; renderAll(); }
  async function ready() {
    if (App.keys.loaded) return true;
    toast('Dafür wird GTA V gebraucht. Bitte in den Einstellungen den GTA-V-Ordner angeben.', 'warn', 8000); App.openSettings(); return false;
  }
  async function pickAndOpen(kind, add) { const p = await call('dialog:open', { kind }); if (p && p.length) await open(p, add); }

  function addDialog() {
    modal({
      title: 'Weitere Figur hinzufügen', body: h('p.muted', 'Die Figur kommt zu den bereits geöffneten dazu und wird zusammen exportiert.'),
      buttons: [{ label: '🌐 Vom Server (SFTP/FTP)', onClick: () => Sftp.importTo(PedStudio, true) }, { label: '📁 Ordner', onClick: () => pickAndOpen('folder', true) }, { label: '🗜 ZIP / RAR', onClick: () => pickAndOpen('archive', true) },
        { label: '📄 Dateien', onClick: () => pickAndOpen('pedfiles', true) }, { label: '✨ Neue Figur', primary: true, onClick: () => { newDialog(false); } }],
    });
  }

  async function open(paths, add) {
    if (!add && S.model && S.dirty && !await UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true })) return;
    if (App.keys.loaded) await list();   // GTA-Figuren kennen, damit ersetzte Figuren erkannt werden
    const m = await call('ped:open', { paths, add }, { busyText: 'Figuren werden gelesen …' }); if (!m) return;
    if (!m.peds.length) { toast('Darin wurde keine Figur gefunden. Gebraucht werden mindestens .yft und .ydd. Kleidung für Freemode-Figuren gehört ins Clothing Studio.', 'warn', 11000); if (!add) return; }
    if (add) S.model = m; else Object.assign(S, fresh(), { model: m });
    touched(); if (!add) { S.dirty = false; S.sel = null; }
    if (!find(S.sel)) S.sel = m.peds.length ? m.peds[0].name : null;
    for (const w of m.warnings.slice(0, 4)) toast(w, 'warn', 9000);
    renderAll();
  }
  async function closeAll() {
    if (S.dirty && !await UI.confirm('Schließen?', 'Nicht exportierte Änderungen gehen verloren. Wirklich schließen?', 'Schließen', { danger: true })) return;
    await call('session:close'); Object.assign(S, fresh()); renderAll();
  }
  async function changed(sel) {
    touched(); const m = await call('ped:analyze'); if (m) S.model = m;
    if (sel !== undefined) S.sel = sel;
    if (S.sel && !find(S.sel)) S.sel = S.model.peds.length ? S.model.peds[0].name : null;
    renderAll(true);
  }

  // ================================================================ Auswahl einer GTA-Figur

  async function list() {
    if (catalog) return catalog;
    let r = await call('ped:list', { build: false }, { quiet: true });
    if (!r || !r.built) r = await call('ped:list', { build: true }, { busyText: 'Figuren von GTA werden gesucht (nur beim ersten Mal) …' });
    return (catalog = r && r.built ? r.peds : null);
  }

  // Bilder: einmal gerendert, dann von der Platte
  const pics = new Map(); let queue = [], busy = false;
  function picture(name) {
    const el = h('div.map-pic.ped-pic'), have = pics.get(name); if (have) { el.style.backgroundImage = `url(${have})`; return el; }
    queue.push([name, el]); if (!busy) setTimeout(work, 0); return el;
  }
  async function work() {
    if (busy) return; busy = true;
    try {
      while (queue.length) {
        const [name, el] = queue.shift(); if (!el.isConnected) continue;
        try {
          if (!pics.has(name)) {
            const r = await window.api.invoke('ped:picture', { name }); if (!r.ok) throw new Error(r.error);
            let blob = r.data.png && new Blob([r.data.png], { type: 'image/png' });
            if (!blob) {
              const c = await (await viewer()).thumb(r.data.glb, 220, [0.35, 0.1, 1]); blob = c && await new Promise((ok) => c.toBlob(ok, 'image/png'));
              if (blob) window.api.invoke('ped:keepPicture', { name, data: new Uint8Array(await blob.arrayBuffer()) });
            }
            if (blob) pics.set(name, URL.createObjectURL(blob));
          }
          if (pics.has(name)) el.style.backgroundImage = `url(${pics.get(name)})`; else el.classList.add('none');
        } catch { el.classList.add('none'); }
      }
    } finally { busy = false; }
  }
  async function viewer() { if (!window.Viewer3D) await new Promise((r) => window.addEventListener('viewer3d-ready', r, { once: true })); return window.Viewer3D; }

  /** Auswahlfeld mit Bildern. onPick(ped) bei jeder Wahl. */
  function picker(peds, start, onPick) {
    let term = '', group = '', sex = '', pick = start || null, shown = 40;
    const groups = [...new Set(peds.map((p) => p.group))].sort((a, b) => (a === 'Zwischenszenen') - (b === 'Zwischenszenen') || a.localeCompare(b));
    const grid = h('div.ped-grid'), count = h('span.muted.small'), cats = h('div.map-cats');
    const search = h('input', { type: 'text', placeholder: 'Suchen, z. B. Polizist, Business, ballas …' }); let timer = 0;
    search.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(() => { term = search.value.trim().toLowerCase(); shown = 40; draw(); }, 200); });
    const sexSel = h('select', { onchange: (e) => { sex = e.target.value; shown = 40; draw(); } }, h('option', { value: '' }, 'Alle'), h('option', { value: 'm' }, 'Männlich'), h('option', { value: 'f' }, 'Weiblich'));
    const chips = () => { cats.innerHTML = ''; for (const g of ['', ...groups]) cats.append(h(`button.btn.small${g === group ? '.primary' : ''}`, { onclick: () => { group = g; shown = 40; chips(); draw(); } }, g || 'Alle')); };
    const draw = () => {
      queue = [];
      const words = term.split(/\s+/).filter(Boolean), hit = peds.filter((p) => (!group || p.group === group) && (!sex || p.sex === sex) && words.every((w) => `${p.label} ${p.name} ${p.group}`.toLowerCase().includes(w)));
      count.textContent = `${hit.length} ${hit.length === 1 ? 'Figur' : 'Figuren'}`; grid.innerHTML = '';
      for (const p of hit.slice(0, shown)) grid.append(h(`button.map-card.ped-card${pick === p.name ? '.on' : ''}`, { title: p.name, 'data-ped': p.name, onclick: (e) => { pick = p.name; grid.querySelectorAll('.on').forEach((x) => x.classList.remove('on')); e.currentTarget.classList.add('on'); onPick(p); } },
        picture(p.name), h('span', p.label), h('span.muted.ped-id', p.name)));
      if (hit.length > shown) grid.append(h('button.btn', { onclick: () => { const top = grid.scrollTop; shown += 60; draw(); grid.scrollTop = top; } }, `Weitere zeigen (${hit.length - shown})`));
      if (!hit.length) grid.append(h('p.muted', 'Nichts gefunden.'));
    };
    chips(); setTimeout(draw, 0);
    return h('div.ped-picker', h('div.row.gap-s', search, sexSel, count), cats, grid);
  }

  async function newDialog(replace) {
    if (!await ready()) return;
    const peds = await list(); if (!peds) return;
    let pick = null, touchedName = false;
    const label = h('input', { type: 'text', placeholder: 'z. B. Mein Türsteher', maxlength: 60 }), name = h('input', { type: 'text', placeholder: 'z. B. mein_tuersteher', maxlength: 40 });
    label.addEventListener('input', () => { if (!touchedName) name.value = SLUG(label.value); }); name.addEventListener('input', () => { touchedName = true; });
    modal({
      title: replace ? 'GTA-Figur bearbeiten (ersetzt das Original)' : 'Neue Figur erstellen', wide: true,
      body: h('div', h('p.muted', replace ? 'Diese Figur sieht danach überall im Spiel so aus wie deine Fassung, auch bei zufälligen Passanten.' : 'Wähle eine GTA-Figur als Grundlage. Du bekommst eine eigene Kopie, das Original bleibt im Spiel unverändert.'),
        picker(peds, null, (p) => { pick = p; if (!replace && !label.value.trim() && !touchedName) label.placeholder = `z. B. Mein ${p.label}`; }),
        replace ? null : h('div.row.gap', h('div.field.grow', h('label', 'Name'), label), h('div.field.grow', h('label', 'Modellname (für Scripts)'), name))),
      buttons: [{ label: 'Abbrechen' }, { label: replace ? 'Bearbeiten' : 'Erstellen', primary: true, onClick: async () => {
        if (!pick) { toast('Bitte zuerst eine Figur anklicken.', 'warn'); return true; }
        if (!replace && !name.value.trim()) { toast('Bitte einen Namen eingeben.', 'warn'); label.focus(); return true; }
        const r = await call('ped:new', { template: pick.name, name: replace ? '' : name.value, label: label.value }, { busyText: 'Figur wird aus GTA geholt …' }); if (!r) return true;
        await changed(r.name); toast(replace ? 'Figur geöffnet.' : 'Figur erstellt.'); if (r.hint) toast(r.hint, 'info', 11000);
        return false;
      } }],
    });
  }

  /** Andere GTA-Figur wählen (Verhalten, Gangart, fehlende Einstellungen) */
  async function templateDialog(title, text, extra, onPick) {
    if (!await ready()) return; const peds = await list(); if (!peds) return; let pick = null;
    modal({ title, wide: true, body: h('div', h('p.muted', text), extra, picker(peds, null, (p) => { pick = p; })), buttons: [{ label: 'Abbrechen' }, { label: 'Übernehmen', primary: true, onClick: async () => {
      if (!pick) { toast('Bitte zuerst eine Figur anklicken.', 'warn'); return true; }
      return await onPick(pick) === false;
    } }] });
  }

  // ================================================================ Anzeige

  function renderAll(keep) {
    const on = !!S.model; $('es-empty').classList.toggle('hidden', on); $('es-main').classList.toggle('hidden', !on);
    $('es-export').disabled = !on || !S.model.peds.length; status(); if (!on) return; tree(); render(keep);
  }
  function status() {
    const t = $('es-status'); if (!S.model) { t.textContent = 'Erstelle eine neue Figur oder öffne eine vorhandene.'; return; }
    const n = S.model.peds.length, bad = S.model.peds.filter((p) => p.problems.length).length, k = S.model.npcs.length;
    t.textContent = `${n} ${n === 1 ? 'Figur' : 'Figuren'}${k ? ` · ${k} ${k === 1 ? 'fester NPC' : 'feste NPCs'}` : ''}${bad ? ` · ⚠ ${bad} mit Hinweisen` : ''}${S.dirty ? ' · ● Änderungen nicht exportiert' : ''}`;
  }
  function select(n) { S.sel = n; tree(); render(); }
  function tree() {
    const t = $('es-tree'); t.innerHTML = '';
    t.append(h(`div.tree-item${S.sel ? '' : '.active'}`, { onclick: () => select(null) }, h('span.ico', '📋'), h('span.name', 'Übersicht')), h('div.tree-label', `🧍 Figuren (${S.model.peds.length})`));
    for (const p of S.model.peds) t.append(h(`div.tree-item${S.sel === p.name ? '.active' : ''}`, { onclick: () => select(p.name), title: p.name }, h('span.ico', '🧍'), h('span.name', p.label), p.encrypted ? h('span.lock', '🔒') : p.problems.length ? h('span.lock', { title: p.problems.join('\n') }, '⚠') : null));
  }
  const action = (icon, title, text, onClick, off) => h('button.action', { onclick: onClick, disabled: off || null }, h('span.a-ico', icon), h('span', h('div.a-title', title), h('div.a-text', text)));

  function render(keep) {
    const c = $('es-content'), scroll = c.scrollTop, p = find(S.sel), node = p ? viewPed(p) : overview();
    c.innerHTML = ''; c.append(node); c.scrollTop = keep ? scroll : 0;
    if (c.querySelector('.viewer')) draw(p);
  }

  function overview() {
    const m = S.model;
    return h('div', h('div.content-head', h('div.title-block', h('h1', 'Übersicht'), h('div.subtitle', `${m.peds.length} ${m.peds.length === 1 ? 'Figur' : 'Figuren'} in diesem Paket`))),
      m.warnings.length ? h('div.notice.warn', h('b', 'Hinweise'), h('ul', m.warnings.slice(0, 12).map((w) => h('li', w)))) : null,
      h('div.actions', action('✨', 'Neue Figur erstellen', 'Eigene Kopie einer GTA-Figur', () => newDialog(false)), action('✏', 'GTA-Figur bearbeiten', 'Ersetzt das Original im Spiel', () => newDialog(true)),
        action('➕', 'Figur öffnen', 'Heruntergeladen oder vom Server', addDialog), action('📍', 'Festen NPC aufstellen', 'Steht immer an seinem Platz', () => npcDialog(null), !m.peds.length), action('📦', 'Als FiveM-Resource exportieren', 'Mit Test-Befehl /figur', exportDialog, !m.peds.length)),
      h('div.section', h('div.section-head', h('h3', 'Alle Figuren')), h('div.list', m.peds.map((p) => h('div.list-row.clickable', { onclick: () => select(p.name) }, h('span', '🧍'),
        h('div.grow', h('div.name', p.label), h('div.muted.small', `${p.name} · ${p.mode === 'replace' ? 'ersetzt die GTA-Figur' : 'eigene Figur'}`)), h('span', { title: p.problems.join('\n') }, p.problems.length ? '⚠' : '✅'))))),
      npcSection(null));
  }

  function viewPed(p) {
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', p.label), h('div.subtitle', `${p.mode === 'replace' ? 'Ersetzt die GTA-Figur' : 'Eigene Figur'} · Modellname: ${p.name}`))));
    if (p.encrypted) { wrap.append(h('div.notice.warn', 'Diese Figur ist verschlüsselt (FiveM-Escrow) und kann weder angezeigt noch bearbeitet werden.')); return wrap; }
    if (p.problems.length) wrap.append(h('div.notice.warn', h('ul', p.problems.map((x) => h('li', x))), p.mode === 'replace' ? null : h('button.btn.small.primary', { onclick: () => complete(p) }, '🔧 Einstellungen ergänzen')));
    const own = p.mode === 'addon';
    wrap.append(h('div.ped-stage',
      h('div.ped-view', h('div.viewer.tall', h('div.viewer-status', '3D wird vorbereitet …'), h('div.viewer-bar', h('button.btn.small', { onclick: () => V() && V().view(...FRONT) }, '⟲ Ansicht'), h('span.viewer-hint', 'Linke Maustaste: drehen · Rechte: verschieben · Mausrad: zoomen'))),
        h('div.row.gap-s.wrap', p.clips.map((c) => h(`button.btn.small${S.clip === c.name ? '.primary' : ''}`, { onclick: () => { S.clip = c.name; render(true); } }, `${{ Stehen: '🧍', Laufen: '🚶', Rennen: '🏃' }[c.name] || '▶'} ${c.name}`)))),
      wardrobe(p)));
    wrap.append(h('div.actions',
      action('📍', 'Als festen NPC aufstellen', 'Steht immer an seinem Platz', () => npcDialog(null, p.name)),
      action('🧠', 'Verhalten', own ? 'Zivilist, Polizist, Gang …' : 'Nur bei eigenen Figuren', () => behaviour(p, true), !own),
      action('🚶', 'Gangart', own ? 'Läuft wie eine andere Figur' : 'Nur bei eigenen Figuren', () => behaviour(p, false), !own),
      action('✏', 'Umbenennen', own ? 'Name und Modellname' : 'Nur der angezeigte Name', () => renameDialog(p)),
      action('🗑', 'Löschen', 'Figur aus dem Paket entfernen', async () => {
        if (!await UI.confirm('Figur löschen?', `„${p.label}“ mit Texturen, Einstellungen und festen NPCs entfernen?`, 'Löschen', { danger: true })) return;
        if (await call('ped:delete', { name: p.name }, { busyText: 'Wird gelöscht …' })) { delete S.looks[p.name]; toast('Gelöscht.'); await changed(null); }
      })));
    if (S.model.npcs.some((n) => n.ped === p.name)) wrap.append(npcSection(p.name));
    const code = `-- Als NPC\nlocal model = joaat('${p.name}')\nRequestModel(model)\nwhile not HasModelLoaded(model) do Wait(0) end\nlocal ped = CreatePed(4, model, x, y, z, heading, true, false)\nSetModelAsNoLongerNeeded(model)\n\n-- Als Spieler-Modell\nSetPlayerModel(PlayerId(), model)`;
    wrap.append(h('details.mount-panel', h('summary', '🧾 Im eigenen Script benutzen (Lua)'), h('pre.code', code), h('button.btn.small', { onclick: async () => { try { await navigator.clipboard.writeText(code); toast('Code kopiert.'); } catch { toast('Kopieren nicht möglich.', 'error'); } } }, '📋 Code kopieren')));
    // Texturen nachreichen, damit die Figur sofort zu sehen ist
    const later = h('div.section', h('p.muted.small', 'Texturen werden geladen …')); wrap.append(later);
    textures(p).then((n) => { later.replaceWith(n); }).catch((e) => { later.textContent = `Texturen: ${e.message}`; });
    return wrap;
  }

  // ---------------------------------------------------------------- Aussehen

  /** Je Körperstelle Teil und Farbe durchblättern. Fest eingestellt gilt es für NPCs und die Test-Befehle. */
  function wardrobe(p) {
    const look = lookOf(p), rows = [];
    const set = (kind, comp, idx, tex) => {
      const l = JSON.parse(JSON.stringify(look)); l[kind] = l[kind] || {}; if (idx < 0) delete l[kind][comp]; else l[kind][comp] = [idx, tex];
      S.looks[p.name] = l; p.look = l; p.fixedLook = true; S.dirty = true; status(); render(true); call('ped:save', { name: p.name, look: l }, { quiet: true });
    };
    const spin = (text, i, n, go) => h('div.ped-spin', h('button.btn.small', { title: 'Zurück', disabled: n < 2 || null, onclick: () => go((i - 1 + n) % n) }, '‹'), h('span', text), h('button.btn.small', { title: 'Weiter', disabled: n < 2 || null, onclick: () => go((i + 1) % n) }, '›'));
    for (const [kind, list, names] of [['comps', p.parts, PARTS], ['props', p.props, EXTRAS]]) for (const comp of [...new Set(list.map((x) => x.comp))]) {
      const all = list.filter((x) => x.comp === comp), cur = (look[kind] || {})[comp], opts = kind === 'props' ? [null, ...all] : all;
      if (opts.length < 2 && all[0].textures.length < 2) continue;
      const at = Math.max(0, opts.findIndex((x) => (x ? cur && cur[0] === x.index : !cur))), item = opts[at], tex = item ? item.textures : [], ti = Math.max(0, tex.findIndex((t) => cur && t.index === cur[1]));
      rows.push(h('div.ped-row', { 'data-comp': `${kind}-${comp}` }, h('span.ped-comp', names[comp] || comp),
        spin(item ? `${kind === 'props' ? at : at + 1} / ${all.length}` : 'ohne', at, opts.length, (i) => set(kind, comp, opts[i] ? opts[i].index : -1, opts[i] && opts[i].textures[0] ? opts[i].textures[0].index : 0)),
        item && tex.length > 1 ? spin(`Farbe ${ti + 1} / ${tex.length}`, ti, tex.length, (i) => set(kind, comp, item.index, tex[i].index)) : h('span.muted.small', '')));
    }
    return h('div.ped-look', h('h3', 'Aussehen'), rows.length ? rows : h('p.muted', 'Diese Figur hat nur ein Aussehen.'),
      h('p.muted.small', p.fixedLook ? 'Dieses Aussehen ist fest eingestellt. Es gilt für deine festen NPCs und die Test-Befehle.' : 'Ohne feste Einstellung würfelt das Spiel das Aussehen jedes Mal neu aus.'),
      p.fixedLook ? h('button.btn.small', { onclick: async () => { delete S.looks[p.name]; if (await call('ped:save', { name: p.name, look: null, clearLook: true })) await changed(); } }, '🎲 Wieder zufällig') : null);
  }

  async function draw(p) {
    const my = ++token, el = $('es-content').querySelector('.viewer'), st = el.querySelector('.viewer-status'), View = await viewer(); if (my !== token || !el.isConnected) return;
    View.mount(el);
    try {
      const look = lookOf(p), key = `${p.name}|${S.version}|${JSON.stringify(look)}`;
      if (!View.animHasRig() || S.rig !== key) {
        st.textContent = 'Figur wird geladen …';
        const r = await window.api.invoke('ped:rig', { name: p.name, look }); if (my !== token) return; if (!r.ok) throw new Error(r.error);
        const keep = S.rigName === p.name && S.rig && View.animHasRig(); await View.animLoadRig(r.data.glb, { keepCamera: keep }); if (my !== token) return;
        if (!keep) View.view(...FRONT); S.rigName = p.name; S.rig = key;
      }
      const c = p.clips.find((x) => x.name === S.clip) || p.clips[0]; if (!c || !p.anim) { st.textContent = 'Keine Bewegung vorhanden.'; return; }
      const smp = await window.api.invoke('anim:sample', { file: p.anim, clip: c.id }); if (my !== token) return; if (!smp.ok) throw new Error(smp.error);
      View.animSetLoop(true); View.animSpeed(1); View.animSetFollow(true); View.animOn(null); View.animSetClip(smp.data, { mover: false, play: true });
      st.textContent = `${p.label} · ${c.name}`; st.classList.remove('err');
    } catch (e) { if (my === token) { st.textContent = `3D-Vorschau nicht möglich: ${e.message}`; st.classList.add('err'); } }
  }

  // ---------------------------------------------------------------- Texturen der sichtbaren Teile

  async function textures(p) {
    const look = lookOf(p), box = h('div.section', h('div.section-head', h('h3', 'Texturen dieses Aussehens')), h('p.muted.small', 'Zeigt die Texturen der gerade gewählten Teile. „Bemalen“ öffnet den Live-Editor für Bilder, Logos und Schrift.')), grid = h('div.tex-grid');
    for (const [kind, list, names] of [['comps', p.parts, PARTS], ['props', p.props, EXTRAS]]) for (const x of list) {
      const cur = (look[kind] || {})[x.comp]; if (!cur || cur[0] !== x.index) continue;
      const t = x.textures.find((y) => y.index === cur[1]) || x.textures[0]; if (!t) continue;
      if (!S.texCache[t.file]) S.texCache[t.file] = await call('tex:list', { file: t.file }, { quiet: true });
      const info = ((S.texCache[t.file] || {}).textures || []).find((y) => y.name.toLowerCase() === t.name.toLowerCase() || /\^/.test(t.file) && /_diff_/i.test(y.name)); if (!info) continue;
      const again = () => { touched(); render(true); };
      grid.append(h('div.tex', h('div.tex-img', info.thumb ? h('img', { src: info.thumb }) : h('span.muted.small', 'keine Vorschau')), h('div.tex-info', h('div.tex-name', names[x.comp] || x.comp), h('div.tex-meta', `${info.name} · ${info.width}×${info.height}`)),
        h('div.tex-btns.wrap', h('button.btn.primary', { 'data-paint': x.name, onclick: () => paint(p, x, t, info.name) }, '🎨 Bemalen'),
          h('button.btn', { title: 'In Paint.NET öffnen – speichern übernimmt automatisch', onclick: async () => { if (await call('tex:edit', { file: t.file, name: info.name }, { busyText: 'Wird geöffnet …' })) toast('In Paint.NET geöffnet. Speichern übernimmt die Änderung.', 'info', 8000); } }, 'Paint.NET'),
          h('button.btn', { title: 'Durch eine Bilddatei ersetzen', onclick: async () => { const f = await call('dialog:open', { kind: 'image' }); if (f && f[0] && await call('tex:replace', { file: t.file, name: info.name, image: f[0] }, { busyText: 'Wird ersetzt …' })) { toast('Ersetzt.'); again(); } } }, 'Datei …'),
          h('button.btn', { onclick: async () => { const r = await call('tex:export', { file: t.file, names: [info.name], format: 'png' }, { busyText: 'Wird exportiert …' }); if (r) toast(`Exportiert nach ${r.outDir}`); } }, 'Export'))));
    }
    box.append(grid.childElementCount ? grid : h('p.muted', 'Keine Texturen gefunden.')); return box;
  }

  async function paint(p, piece, tex, name) {
    const r = await call('ped:piece', { name: p.name, piece: piece.name }, { busyText: 'Teil wird vorbereitet …' }); if (!r) return;
    window.LiveEdit.open({
      title: `${p.label} – ${PARTS[piece.comp] || EXTRAS[piece.comp] || piece.comp}`, main: { file: r.file, ytds: [tex.file, ...r.ytds.filter((y) => y !== tex.file)] }, decals: null, prefer: 'paint', spread: true, ground: 'all', view: [0.28, 0.1, 1], keys: [`ped:${p.name}`],
      variants: () => piece.textures.filter((t) => t.name !== name && !/\^/.test(t.file)).map((t) => ({ file: t.file, name: t.name })), variantsLabel: `Auch auf die anderen Farben (${piece.textures.length - 1})`, note: null,
      onApplied: () => touched(), onClose: async (did) => { S.rig = null; if (App.view !== 'ped') return; if (did) await changed(); else render(true); },
    });
  }

  // ---------------------------------------------------------------- Einstellungen

  function complete(p) {
    templateDialog('Einstellungen ergänzen', 'Wie soll sich diese Figur bewegen und verhalten? Wähle eine GTA-Figur, die ihr ähnlich ist.', null, async (t) => {
      const r = await call('ped:complete', { name: p.name, template: t.name }, { busyText: 'Wird ergänzt …' }); if (!r) return false;
      await changed(p.name); toast('Einstellungen ergänzt.'); if (r.hint) toast(r.hint, 'warn', 11000); return true;
    });
  }
  function behaviour(p, like) {
    templateDialog(like ? 'Verhalten ändern' : 'Gangart ändern', like ? 'Die Figur verhält sich danach wie die gewählte: Freund und Feind, Mut, Kampf und Reaktionen. Ihr Aussehen bleibt gleich.' : 'Die Figur steht, läuft und rennt danach wie die gewählte.', null, async (t) => {
      if (!await call('ped:behaviour', { name: p.name, like: like ? t.name : '', walk: like ? '' : t.name }, { busyText: 'Wird übernommen …' })) return false;
      await changed(p.name); toast(like ? `Verhält sich jetzt wie „${t.label}“.` : `Läuft jetzt wie „${t.label}“.`); return true;
    });
  }
  function renameDialog(p) {
    const label = h('input', { type: 'text', value: p.label, maxlength: 60 }), name = h('input', { type: 'text', value: p.name, disabled: p.mode !== 'addon' || null, maxlength: 40 });
    modal({
      title: 'Umbenennen', body: h('div', h('div.field', h('label', 'Name'), label), h('div.field', h('label', 'Modellname (für Scripts)'), name)),
      buttons: [{ label: 'Abbrechen' }, { label: 'Speichern', primary: true, onClick: async () => {
        const to = name.value.trim().toLowerCase(); let n = p.name;
        if (p.mode === 'addon' && to !== p.name) { const r = await call('ped:rename', { name: p.name, newName: to }, { busyText: 'Wird umbenannt …' }); if (!r) return true; n = r.name; if (S.looks[p.name]) { S.looks[n] = S.looks[p.name]; delete S.looks[p.name]; } }
        if (label.value.trim()) await call('ped:save', { name: n, label: label.value });
        await changed(n); return false;
      } }],
    });
  }

  // ================================================================ Feste NPCs

  const num = (v, d = 2) => Number(v || 0).toFixed(d).replace('.', ',');
  function npcSection(only) {
    const all = S.model.npcs, list = all.map((n, i) => ({ n, i })).filter((x) => !only || x.n.ped === only);
    return h('div.section', h('div.section-head', h('h3', `Feste NPCs (${list.length})`)), list.length ? h('div.list', list.map(({ n, i }) => h('div.list-row', h('span', '📍'),
      h('div.grow', h('div.name', (find(n.ped) || { label: n.ped }).label), h('div.muted.small', `${n.pos.slice(0, 3).map((v) => num(v, 1)).join(' / ')} · ${(SCENES.find((s) => s[0] === (n.scene || '')) || ['', n.scene])[1]}${n.safe ? ' · unverwundbar' : ''}`)),
      h('button.btn.small', { onclick: () => npcDialog(i) }, 'Ändern'), h('button.btn.small', { title: 'Entfernen', onclick: () => saveNpcs(all.filter((_, k) => k !== i)) }, '🗑')))) : h('p.muted.small', 'Noch keine. Ein fester NPC steht nach dem Export immer an seinem Platz, zum Beispiel als Verkäufer oder Wache.'));
  }
  async function saveNpcs(npcs) { if (await call('ped:save', { npcs })) { S.model.npcs = npcs; S.dirty = true; status(); render(true); } }

  /** „vector4(1.0, 2.0, 3.0, 90.0)“, „1.0 2.0 3.0“ oder „x = 1.0, y = …“ */
  const parsePos = (t) => { const v = (String(t).replace(/vector[34]/gi, '').match(/-?\d+(?:\.\d+)?/g) || []).map(Number); return v.length >= 3 ? [v[0], v[1], v[2], v[3] || 0] : null; };

  function npcDialog(i, ped) {
    const n = i === null ? { ped: ped || S.sel || S.model.peds[0].name, pos: null, scene: '', safe: true } : S.model.npcs[i];
    const who = h('select', S.model.peds.map((p) => h('option', { value: p.name, selected: p.name === n.ped || null }, p.label)));
    const paste = h('input', { type: 'text', placeholder: 'vector4(425.1, -979.5, 30.7, 90.0)', value: n.pos ? `vector4(${n.pos.map((v) => Number(v).toFixed(2)).join(', ')})` : '' });
    const scene = h('select', SCENES.map(([v, t]) => h('option', { value: v, selected: v === (n.scene || '') || null }, t))), safe = h('input', { type: 'checkbox', checked: n.safe !== false || null });
    modal({
      title: i === null ? 'Festen NPC aufstellen' : 'Festen NPC ändern',
      body: h('div', h('div.field', h('label', 'Figur'), who),
        h('div.field', h('label', 'Platz und Blickrichtung'), paste, h('p.muted.small', 'Stell dich im Spiel an die Stelle und tippe ', h('code', '/figurhier'), ' in den Chat (kommt mit den Test-Befehlen). Den Text aus dem Chat oder der F8-Konsole hier einfügen. Die Höhe ist die des Bodens.')),
        h('div.field', h('label', 'Was macht die Figur?'), scene), h('label.check', safe, ' Unverwundbar und lässt sich nicht erschrecken')),
      buttons: [{ label: 'Abbrechen' }, { label: 'Übernehmen', primary: true, onClick: async () => {
        const pos = parsePos(paste.value); if (!pos || Math.abs(pos[0]) > 16000 || Math.abs(pos[1]) > 16000) { toast('Bitte einen Platz mit drei oder vier Zahlen eingeben.', 'warn'); paste.focus(); return true; }
        const neu = { ped: who.value, pos, scene: scene.value, safe: safe.checked }; await saveNpcs(i === null ? [...S.model.npcs, neu] : S.model.npcs.map((x, k) => (k === i ? neu : x))); return false;
      } }],
    });
  }

  // ================================================================ Export

  async function exportDialog() {
    if (!S.model || !S.model.peds.length) return;
    const settings = await call('settings:get'), orig = await Sftp.originalName();
    const nameIn = h('input', { type: 'text', value: orig || (S.model.peds.length === 1 ? S.model.peds[0].name : 'figuren') }), dirIn = h('input', { type: 'text', value: (settings && (settings.lastResourceDir || settings.lastExportDir)) || '', placeholder: 'Bitte Ordner wählen …' });
    const test = h('input', { type: 'checkbox', checked: true });
    const localField = h('div.field', h('label', 'Zielordner'), h('div.input-row', dirIn, h('button.btn', { onclick: async () => { const r = await call('dialog:open', { kind: 'outdir' }); if (r && r[0]) dirIn.value = r[0]; } }, 'Durchsuchen …')));
    const target = Sftp.targetField(localField, dirIn);
    modal({
      title: 'Figuren als FiveM-Resource exportieren',
      body: h('div', h('p.muted', 'Erstellt eine fertige Resource mit Modellen, Texturen, Einstellungen und deinen festen NPCs.'), Sftp.keepNotice(orig), h('div.field', h('label', 'Name der Resource'), nameIn), target.el, localField,
        h('label.check', test, ' Test-Befehle einbauen (', h('code', '/figur name'), ', ', h('code', '/ichbin name'), ', ', h('code', '/figurhier'), ')'), h('p.muted.small', 'Die Test-Befehle kann jeder Spieler benutzen. Für den Live-Betrieb ohne sie exportieren.')),
      buttons: [{ label: 'Abbrechen' }, { label: '📦 Exportieren', primary: true, onClick: async () => {
        const resourceName = nameIn.value.trim(), r = await Sftp.runExport(target.get(), resourceName, (outDir) => call('ped:export', { outDir, resourceName, testCommand: test.checked }, { busyText: 'Resource wird erstellt …' }));
        if (!r) return true; S.dirty = false; status();
        modal({
          title: '✓ Export fertig', body: h('div', Sftp.resultPath(r), h('p', `${r.names.length} ${r.names.length === 1 ? 'Figur' : 'Figuren'}: ${r.names.join(', ')}${r.npcs ? ` · ${r.npcs} ${r.npcs === 1 ? 'fester NPC' : 'feste NPCs'}` : ''}`),
            r.warnings.length ? h('div.notice.warn', h('ul', r.warnings.map((w) => h('li', w)))) : null,
            h('div.notice.info', r.remote ? 'server.cfg: ' : 'Ordner nach „resources“ kopieren → server.cfg: ', h('code', `ensure ${base(r.folder)}`), test.checked ? h('span', ' · Im Spiel testen: ', h('code', `/figur ${r.names[0]}`), ' oder ', h('code', `/ichbin ${r.names[0]}`)) : null)),
          buttons: Sftp.resultButtons(r),
        });
        return false;
      } }],
    });
  }

  return { init, show, open, get dirty() { return S.dirty; }, _state: S };
})();
