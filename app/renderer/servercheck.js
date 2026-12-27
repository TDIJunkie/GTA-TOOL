'use strict';
// Server-Check: Ordner mit Resources prüfen, Probleme erklären und reparieren (Backend: ServerCheck.cs, ServerFix.cs)

const ServerCheck = (() => {
  const { h, call, toast, modal, confirm, kb } = UI;
  const $ = (id) => document.getElementById(id);
  const st = { root: null, res: null, group: 'all', running: false, remote: null, changed: new Set(), show: 100 };

  const GROUPS = [
    { id: 'size', icon: '🖼', label: 'Zu große Dateien', kinds: ['size'], text: 'Zu große Dateien führen zu Rucklern und zu Texturen oder Modellen, die spät oder gar nicht laden.' },
    { id: 'dup', icon: '📋', label: 'Doppelte Dateien', kinds: ['dup', 'same'], text: 'FiveM lädt jeden Dateinamen nur einmal. Gibt es ihn mehrfach, gewinnt eine Datei und die andere fehlt im Spiel.' },
    { id: 'broken', icon: '⚠', label: 'Kaputte Dateien', kinds: ['broken', 'gen9'], text: 'Diese Dateien kann das Spiel nicht laden. Besser ist es, sie neu herunterzuladen. Herausnehmen verhindert Fehler und Abstürze.' },
    { id: 'names', icon: '🚗', label: 'Doppelte Namen', kinds: ['resname', 'spawn', 'handling', 'model'], text: 'Fahrzeuge, Waffen und Resources brauchen einen eigenen Namen.' },
    { id: 'ids', icon: '🚨', label: 'Tuning & Blaulicht', kinds: ['kit', 'siren'], text: 'Jedes Tuning-Set und jedes Blaulicht braucht eine eigene Nummer.' },
    { id: 'setup', icon: '⚙', label: 'Einstellungen', kinds: ['manifest', 'missing', 'hidden', 'cfg', 'meta'], text: 'Fehler in fxmanifest.lua, server.cfg und den Meta-Dateien.' },
  ];
  const LEVEL = { err: ['Wichtig', 'red'], warn: ['Prüfen', 'yellow'], info: ['Hinweis', ''] };
  const groupOf = (f) => GROUPS.find((g) => g.kinds.includes(f.kind)) || GROUPS[5];
  const join = (rel) => `${st.res.root.replace(/[\\/]+$/, '')}\\${rel.replace(/\//g, '\\')}`;
  const status = (t) => { $('sc-status-text').textContent = t; };
  const inGroup = (id) => st.res.findings.filter((f) => id === 'all' || groupOf(f).id === id);

  // ---------------------------------------------------------------- Prüfen

  async function scan(root) {
    if (st.running) return;
    st.running = true;
    $('sc-empty').classList.add('hidden');
    $('sc-main').classList.add('hidden');
    $('sc-run').classList.remove('hidden');
    $('sc-run-text').textContent = 'Resources werden gesucht …';
    $('sc-run-bar').style.width = '0%';
    $('sc-cancel').disabled = false;
    buttons();
    const r = await call('check:scan', { root }, { quiet: false });
    st.running = false;
    $('sc-run').classList.add('hidden');
    if (r && r.choose) { $('sc-empty').classList.remove('hidden'); buttons(); return choose(r.choose); }
    if (r) { st.root = root; st.res = r; st.show = 100; if (!inGroup(st.group).length) st.group = 'all'; }
    if (!st.res) { $('sc-empty').classList.remove('hidden'); status('Bereit.'); } else { $('sc-main').classList.remove('hidden'); render(); }
    buttons();
  }

  function choose(list) {
    const m = modal({
      title: 'Welcher Server?',
      body: h('div', h('p', 'In diesem Ordner liegen mehrere Server. Welchen soll ich prüfen?'),
        h('div.list', list.map((p) => h('div.list-row.clickable', { onclick: () => { m.close(); scan(p); } }, h('span', '📁'), h('div.grow', p))))),
    });
  }

  async function open(paths) {
    if (!paths || !paths.length) return;
    if (!await leave()) return;
    st.remote = null; st.changed.clear(); st.res = null; st.group = 'all';
    await scan(paths[0]);
  }
  async function pick() { const r = await call('dialog:open', { kind: 'resources' }); if (r && r[0]) await open([r[0]]); }

  /** Vom Server laden: gemerkt wird, woher die Ordner kommen, damit Reparaturen dorthin zurück können. */
  async function fromServer() {
    if (!await leave()) return;
    const p = await Sftp.browse({ mode: 'import' });
    if (!p) return;
    const r = await call('sftp:download', p, { busyText: 'Wird vom Server geladen …' });
    if (!r) return;
    const first = String(p.paths[0]).replace(/\\/g, '/').replace(/\/+$/, '');
    st.changed.clear(); st.res = null; st.group = 'all';
    st.remote = { id: p.id, dir: first.slice(0, first.lastIndexOf('/')) || '/', local: r.localRoot };
    await scan(r.localRoot);
  }

  async function leave() {
    return !(st.remote && st.changed.size) || confirm('Noch nicht hochgeladen', 'Deine Reparaturen sind noch nicht auf dem Server. Trotzdem weiter? Sie gehen dann verloren.', 'Weiter', { danger: true });
  }

  // ---------------------------------------------------------------- Anzeige

  function buttons() {
    const on = !!st.res && !st.running;
    for (const id of ['sc-again', 'sc-undo', 'sc-report']) $(id).disabled = !on;
    $('sc-upload').classList.toggle('hidden', !st.remote);
    $('sc-upload').disabled = !on || !st.changed.size;
  }

  function render() {
    const r = st.res, all = r.findings;
    const count = (l) => all.filter((f) => f.level === l).length;
    status(`${r.resources} Resources · ${r.files} Dateien (${kb(r.bytes)})`);
    const item = (id, icon, label, n, level) => h(`div.tree-item${st.group === id ? '.active' : ''}`, { onclick: () => { st.group = id; st.show = 100; render(); $('sc-content').scrollTop = 0; } },
      h('span.ico', icon), h('span.name', label), h(`span.pill${level ? '.' + level : ''}`, n ? String(n) : '✓'));
    const worst = (list) => (list.some((f) => f.level === 'err') ? 'red' : list.some((f) => f.level === 'warn') ? 'yellow' : list.length ? '' : 'green');
    $('sc-tree').replaceChildren(item('all', '🔍', 'Alles', all.length, worst(all)), ...GROUPS.map((g) => { const l = inGroup(g.id); return item(g.id, g.icon, g.label, l.length, worst(l)); }));

    const g = GROUPS.find((x) => x.id === st.group), list = inGroup(st.group);
    const box = h('div');
    box.append(h('div.content-head', h('div.title-block', h('h1', g ? g.label : all.length ? 'Ergebnis' : 'Alles in Ordnung'),
      h('div.subtitle', g ? g.text : r.root))));
    if (!g) {
      const card = (n, k, cls) => h('div.card', h('div.k', k), h(`div.v${cls && n ? '.' + cls : ''}`, String(n)));
      box.append(h('div.cards.sc-cards', card(count('err'), 'Wichtig', 'sc-err'), card(count('warn'), 'Prüfen', 'sc-warn'), card(count('info'), 'Hinweise'),
        card(r.started === null || r.started === undefined ? r.resources : `${r.started} von ${r.resources}`, r.started === null || r.started === undefined ? 'Resources geprüft' : 'Resources werden gestartet')));
      if (r.cfg) box.append(h('p.muted.small', 'Was gestartet wird, steht in deiner server.cfg. Das Tool liest daraus nur die Start-Zeilen. Probleme in ausgeschalteten Resources sind immer nur Hinweise.'));
      if (r.locked) box.append(h('p.muted.small', `${r.locked} Dateien sind vom Verkäufer verschlüsselt (Escrow). Ihr Inhalt lässt sich nicht prüfen.`));
    }
    const shrink = list.filter((f) => f.fix === 'shrink'), same = list.filter((f) => f.kind === 'same');
    const bulk = h('div.row.gap-s.wrap', { style: { margin: '4px 0 14px' } });
    if (shrink.length > 1) bulk.append(h('button.btn.primary', { onclick: () => doShrink(shrink) }, `🔧 Alle ${shrink.length} großen Dateien verkleinern`));
    if (same.length > 1) bulk.append(h('button.btn', { onclick: () => cleanSame(same) }, `🧹 ${same.length} gleiche Dateien aufräumen`));
    if (bulk.children.length) box.append(bulk);
    box.append(list.length ? h('div.list', list.slice(0, st.show).map(row)) : h('div.notice.info', '✓ Hier wurde nichts gefunden.'));
    if (list.length > st.show) box.append(h('button.btn', { style: { marginTop: '12px' }, onclick: () => { st.show += 200; render(); } }, `Weitere ${Math.min(200, list.length - st.show)} anzeigen`));
    $('sc-content').replaceChildren(box);
    buttons();
  }

  const resLine = (x) => h('div.sc-file', { title: x.file },
    h('code', x.file), x.started ? null : h('span.pill', 'aus'), x.info ? h('span.muted', x.info) : null,
    h('button.btn.small.ghost', { title: 'Im Ordner zeigen', onclick: () => call('shell:show', { target: join(x.file) }) }, '📂'));

  function row(f) {
    const [label, color] = LEVEL[f.level];
    const act = {
      shrink: ['🔧 Verkleinern', () => doShrink([f])],
      pick: ['Auswählen …', () => doPick(f)],
      remove: ['🗑 Herausnehmen', () => doRemove(f)],
      manifest: ['🔧 Ergänzen', () => doManifest(f)],
      kit: ['🔧 Neue Nummer', () => doNumber(f)],
      siren: ['🔧 Neue Nummer', () => doNumber(f)],
    }[f.fix];
    const more = f.files.length > 4;
    const files = h('div.sc-files', f.files.slice(0, 4).map(resLine));
    if (more) files.append(h('button.btn.small.ghost', { onclick: (e) => { e.target.remove(); files.append(...f.files.slice(4).map(resLine)); } }, `${f.files.length - 4} weitere zeigen`));
    return h('div.list-row.sc-row', h(`span.pill${color ? '.' + color : ''}`, label), h('div.grow', h('div.name', f.title), h('div.muted.small', f.text), f.files.length ? files : null),
      act ? h('button.btn.small', { onclick: act[1] }, act[0]) : null);
  }

  // ---------------------------------------------------------------- Reparieren

  /** Resource merken, in der etwas geändert wurde (zum Hochladen) */
  function touched(files) {
    for (const x of files) {
      const p = x.replace(/\\/g, '/').toLowerCase();
      const r = st.res.names.filter((n) => p === n.dir.replace(/\\/g, '/').toLowerCase() || p.startsWith(`${n.dir.replace(/\\/g, '/').toLowerCase()}/`)).sort((a, b) => b.dir.length - a.dir.length)[0];
      if (r) st.changed.add(r.dir);
    }
  }
  function solved(findings, removed = []) {
    const gone = new Set(removed);
    st.res.findings = st.res.findings.filter((f) => !findings.includes(f)).filter((f) => {
      if (!gone.size || !f.files.length) return true;
      const had = f.files.length;
      f.files = f.files.filter((x) => !gone.has(x.file));
      return f.files.length === had || (f.files.length > (['dup', 'same'].includes(f.kind) ? 1 : 0));
    });
    render();
  }
  const saved = (text) => toast(`✓ ${text} Die alte Fassung ist gesichert, mit „Rückgängig“ holst du sie zurück.`, 'ok', 8000);

  function doShrink(list) {
    let target = 16;
    const opt = (v, name, text) => h('label.check', h('input', { type: 'radio', name: 'sc-target', checked: v === target || null, onchange: () => { target = v; } }), h('span', name, ' ', h('span.muted.small', text)));
    modal({
      title: list.length === 1 ? `${list[0].title} verkleinern` : `${list.length} Dateien verkleinern`,
      body: h('div',
        h('p', 'Die größten Texturen werden halbiert, bis die Datei klein genug ist. Form, Namen und Aufteilung bleiben gleich.'),
        opt(16, 'Bis 16 MB', '– empfohlen, läuft am flüssigsten'),
        opt(32, 'Bis 32 MB', '– schärfer, braucht aber mehr Grafikspeicher'),
        h('p.muted.small', 'Nahe betrachtet können die Texturen etwas weicher aussehen. Vorher wird alles gesichert.')),
      buttons: [{ label: 'Abbrechen' }, {
        label: 'Verkleinern', primary: true, onClick: async () => {
          const work = list.filter((f) => Number(f.data.mb) > target);
          if (!work.length) { toast('Diese Dateien sind schon kleiner als 32 MB.', 'info'); return true; }
          const files = work.map((f) => join(f.files[0].file));
          const r = await call('check:fix', { what: 'shrink', root: st.res.root, files, target: String(target) }, { busyText: 'Texturen werden verkleinert …' });
          if (!r) return true;
          const { ok, failed } = r.extra, done = new Set(ok.map((x) => x.file));
          touched([...done]);
          solved(work.filter((f) => done.has(join(f.files[0].file))));
          shrinkResult(ok, failed);
          return false;
        },
      }],
    });
  }

  function shrinkResult(ok, failed) {
    const n = (x) => x.toLocaleString('de-DE', { minimumFractionDigits: 1, maximumFractionDigits: 1 });
    modal({
      title: `✓ ${ok.length === 1 ? 'Eine Datei' : `${ok.length} Dateien`} verkleinert`, wide: true,
      body: h('div', h('div.list', ok.map((x) => h('div.list-row', h('div.grow', h('div.name', x.name),
        h('div.muted.small', x.changed.length ? x.changed.slice(0, 5).join(' · ') + (x.changed.length > 5 ? ` · ${x.changed.length - 5} weitere` : '') : 'Texturen gepackt, Auflösung bleibt gleich'),
        x.reached ? null : h('div.small', '⚠ Kleiner geht es nicht, ohne dass die Texturen zu unscharf werden.')), h('b', `${n(x.before)} → ${n(x.after)} MB`)))),
      failed.length ? h('div.notice.warn', { style: { marginTop: '12px' } }, 'Nicht möglich:', h('ul', failed.map((x) => h('li', `${x.name}: ${x.error}`)))) : null,
      h('p.muted.small', { style: { marginTop: '10px' } }, 'Gefällt dir das Ergebnis im Spiel nicht, holst du mit „Rückgängig“ die alten Dateien zurück.')),
      buttons: [{ label: 'Schließen', primary: true }],
    });
  }

  function doPick(f) {
    let keep = f.kind === 'same' ? 0 : -1;
    modal({
      title: `Welche Datei soll bleiben?`, wide: true,
      body: h('div', h('p', f.text), h('div.list', f.files.map((x, i) => h('label.list-row.clickable', h('input', { type: 'radio', name: 'sc-keep', checked: i === keep || null, onchange: () => { keep = i; } }),
        h('div.grow', h('div.name', x.file), h('div.muted.small', `${kb(x.size)} · geändert am ${x.modified}${x.started ? '' : ' · Resource ist ausgeschaltet'}`)),
        h('button.btn.small', { onclick: (e) => { e.preventDefault(); call('shell:show', { target: join(x.file) }); } }, '📂')))),
      h('p.muted.small', { style: { marginTop: '10px' } }, 'Die anderen werden aus ihren Ordnern genommen und gesichert. Schaltest du später die Resource mit der übrigen Datei aus, fehlt sie auch den anderen.')),
      buttons: [{ label: 'Abbrechen' }, {
        label: 'Nur diese behalten', primary: true, onClick: async () => {
          if (keep < 0) { toast('Bitte wähle zuerst eine Datei aus.', 'warn'); return true; }
          return !await remove([f], f.files.filter((_, i) => i !== keep));
        },
      }],
    });
  }

  async function remove(findings, hits) {
    const r = await call('check:fix', { what: 'remove', root: st.res.root, files: hits.map((x) => join(x.file)) }, { busyText: 'Wird gesichert und herausgenommen …' });
    if (!r) return false;
    touched(hits.map((x) => join(x.file)));
    solved(findings, hits.map((x) => x.file));
    saved(hits.length === 1 ? 'Eine Datei wurde herausgenommen.' : `${hits.length} Dateien wurden herausgenommen.`);
    return true;
  }
  async function doRemove(f) {
    if (await confirm(`${f.title} herausnehmen?`, 'Die Datei wird aus der Resource genommen und gesichert. Lade danach möglichst eine heile Fassung herunter.', 'Herausnehmen')) await remove([f], f.files);
  }
  async function cleanSame(list) {
    // Behalten wird jeweils die erste Datei; laufende Resources stehen vorn
    const hits = list.flatMap((f) => f.files.slice(1));
    if (await confirm('Gleiche Dateien aufräumen?', `Bei ${list.length} Dateinamen sind alle Fassungen gleich. Es bleibt immer eine, ${hits.length} überflüssige werden herausgenommen und gesichert.`, 'Aufräumen')) await remove(list, hits);
  }

  async function doManifest(f) {
    // Alles, was in derselben fxmanifest.lua fehlt, auf einmal ergänzen – aber nur auf Nachfrage sichtbar
    const line = { create: 'Eine fxmanifest.lua anlegen', fxversion: "fx_version 'cerulean' eintragen", map: "this_is_a_map 'yes' eintragen", ytyp: 'Objektlisten anmelden (DLC_ITYP_REQUEST)', files: 'Dateien unter files eintragen' };
    const same = st.res.findings.filter((x) => x.fix === 'manifest' && x.data.res === f.data.res);
    const boxes = same.map((x) => ({ x, el: h('input', { type: 'checkbox', checked: x === f || x.level !== 'info' || null }) }));
    modal({
      title: f.data.what === 'create' ? 'fxmanifest.lua anlegen' : 'fxmanifest.lua ergänzen',
      body: h('div', boxes.map(({ x, el }) => h('label.check', el, h('span', line[x.data.what], h('div.muted.small', x.data.list ? x.data.list.split('\n').join(', ') : '')))),
        h('p.muted.small', 'Deine vorhandenen Zeilen bleiben, wie sie sind. Vorher wird die Datei gesichert.')),
      buttons: [{ label: 'Abbrechen' }, {
        label: 'Eintragen', primary: true, onClick: async () => {
          const on = boxes.filter((b) => b.el.checked).map((b) => b.x);
          if (!on.length) return true;
          const r = await call('check:fix', { what: 'manifest', root: st.res.root, res: f.data.res, todo: on.map((x) => x.data.what + (x.data.list ? `\n${x.data.list}` : '')) }, { busyText: 'Wird eingetragen …' });
          if (!r) return true;
          touched([f.data.res]); solved(on); saved('Eingetragen.');
          return false;
        },
      }],
    });
  }

  async function doNumber(f) {
    const what = f.kind === 'kit' ? 'Tuning-Nummer' : 'Blaulicht-Nummer';
    if (!await confirm(`${what} ${f.data.id} neu vergeben?`, `„${f.files[0].res.split('/').pop()}“ behält die Nummer. ${f.files.length === 2 ? 'Das andere Fahrzeug bekommt' : `Die anderen ${f.files.length - 1} bekommen`} eine freie. Die Änderung wird in allen Meta-Dateien der Resource eingetragen.`, 'Neu vergeben')) return;
    const files = f.files.map((x) => join(x.file));
    const r = await call('check:fix', { what: 'renumber', root: st.res.root, kind: f.kind, id: f.data.id, files }, { busyText: 'Nummern werden vergeben …' });
    if (!r) return;
    touched(files.slice(1)); solved([f]);
    saved(r.extra.changed.map((x) => `${x.res} hat jetzt die Nummer ${x.number}.`).join(' '));
  }

  // ---------------------------------------------------------------- Rückgängig, Bericht, Hochladen

  async function undo() {
    const b = await call('check:backups', { root: st.res.root });
    if (!b) return;
    if (!b.list.length) { toast('Es gibt nichts zum Zurücknehmen.', 'info'); return; }
    const m = modal({
      title: 'Rückgängig machen', wide: true,
      body: h('div', h('p', 'Zurückgenommen wird immer die letzte Reparatur zuerst.'),
        h('div.list', b.list.slice(0, 30).map((x, i) => h('div.list-row', h('div.grow', h('div.name', x.title), h('div.muted.small', `${x.time} · ${x.files} ${x.files === 1 ? 'Datei' : 'Dateien'}`)),
          i === 0 ? h('button.btn.small.primary', { onclick: async () => {
            const r = await call('check:undo', { dir: x.dir }, { busyText: 'Wird zurückgeholt …' });
            if (!r) return;
            m.close(); toast('✓ Die alten Dateien sind wieder da.'); await scan(st.res.root);
          } }, '↩ Zurücknehmen') : null))),
        h('p.muted.small', { style: { marginTop: '10px' } }, 'Die Sicherungen liegen hier: ', h('code', b.folder))),
      buttons: [{ label: '📂 Ordner öffnen', onClick: () => { call('shell:open', { target: b.folder }); return true; } }, { label: 'Schließen', primary: true }],
    });
  }

  function reportText() {
    const r = st.res, out = [`Server-Check vom ${new Date().toLocaleString('de-DE')}`, `${r.resources} Resources, ${r.files} Dateien, ${r.findings.length} Meldungen`, ''];
    for (const g of GROUPS) {
      const l = inGroup(g.id);
      if (!l.length) continue;
      out.push(`=== ${g.label} (${l.length}) ===`, '');
      for (const f of l) out.push(`[${LEVEL[f.level][0]}] ${f.title}`, `  ${f.text}`, ...f.files.map((x) => `  - ${x.file}${x.info ? ` (${x.info})` : ''}${x.started ? '' : ' (aus)'}`), '');
    }
    return out.join('\r\n');
  }
  async function report() {
    const r = await call('check:report', { text: reportText() });
    if (r) toast('✓ Bericht gespeichert.');
  }

  async function upload() {
    const dirs = [...st.changed];
    if (!await confirm('Auf den Server hochladen?', `Hochgeladen werden nur geänderte Dateien aus: ${dirs.map((d) => d.split(/[\\/]/).pop()).join(', ')}. Herausgenommene Dateien werden auch auf dem Server gelöscht. Vorher wird die Server-Fassung auf deinem PC gesichert.`, 'Hochladen')) return;
    const names = [];
    for (const dir of dirs) {
      const r = await call('check:upload', { id: st.remote.id, dir, local: st.remote.local, remoteDir: st.remote.dir }, { busyText: 'Wird hochgeladen …' });
      if (!r) break;
      st.changed.delete(dir); names.push(r.name);
    }
    buttons();
    if (names.length) toast(`✓ Hochgeladen: ${names.join(', ')}. Starte sie jetzt in der Server-Konsole neu, zum Beispiel mit „restart ${names[0]}“.`, 'ok', 12000);
  }

  // ---------------------------------------------------------------- Start

  function init() {
    const view = $('view-check'), dz = $('sc-drop');
    $('sc-pick').onclick = pick;
    $('sc-open').onclick = pick;
    $('sc-sftp').onclick = fromServer;
    $('sc-again').onclick = () => scan(st.res.root);
    $('sc-undo').onclick = undo;
    $('sc-report').onclick = report;
    $('sc-upload').onclick = upload;
    $('sc-cancel').onclick = () => { $('sc-cancel').disabled = true; $('sc-run-text').textContent = 'Wird abgebrochen …'; call('check:cancel'); };
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); });
    view.addEventListener('dragleave', () => dz.classList.remove('over'));
    view.addEventListener('drop', (e) => { e.preventDefault(); dz.classList.remove('over'); if (!st.running) open([...e.dataTransfer.files].map((f) => window.api.pathForFile(f)).filter(Boolean)); });
    window.api.on('progress', (d) => {
      if (!st.running || $('sc-cancel').disabled) return;
      if (d.text) $('sc-run-text').textContent = d.text;
      if (d.percent >= 0) $('sc-run-bar').style.width = `${d.percent}%`;
    });
    buttons();
  }

  return { init, show() {}, open, get dirty() { return !!(st.remote && st.changed.size); }, _st: st, _scan: scan, _reportText: reportText };
})();
