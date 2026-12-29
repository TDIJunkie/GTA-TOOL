'use strict';
// Gegenstand in der Hand: ein Objekt an der Figur befestigen, passend zur Animation ausrichten und den Code dafür erzeugen.
// Gemerkt wird je Clip: { model, label, own (Datei aus dem Prop Studio), bone, pos [m], rot [Grad, Drehreihenfolge 2] }

const HandProp = (() => {
  const { h, call, toast, modal } = UI;
  const holds = new Map();      // `${Datei}|${Clip-Id}` → Befestigung
  const glbs = new Map();       // Modell → Promise<glb>
  let last = null, tool = 'translate', openState = false;

  const BONES = [[28422, 'Rechte Hand'], [60309, 'Linke Hand'], [57005, 'Rechtes Handgelenk'], [18905, 'Linkes Handgelenk'], [36029, 'Linke Hand (Griff)'], [31086, 'Kopf'], [24818, 'Rücken / Brust']];
  // Bewährte Plätze für häufige Gegenstände (Winkel in Drehreihenfolge 1, wie sie Emote-Scripts benutzen)
  const PRESETS = [
    ['Handy', 'prop_phone_ing', 57005, [0.138, 0.03, -0.043], [-111.0946, -117.8069, 11.7386]], ['Kaffee', 'p_amb_coffeecup_01', 28422, [0, 0, 0], [0, 0, 0]],
    ['Bierflasche', 'prop_amb_beer_bottle', 28422, [0, 0, 0.06], [0, 15, 0]], ['Burger', 'prop_cs_burger_01', 60309, [0, 0, -0.02], [30, 0, 0]],
    ['Klemmbrett', 'p_amb_clipboard_01', 36029, [0.16, 0.08, 0.1], [-130, -50, 0]], ['Tablet', 'prop_cs_tablet', 28422, [-0.05, 0, 0], [0, -90, 0]],
    ['Regenschirm', 'p_amb_brolly_01', 28422, [0.07, 0.01, 0.11], [2.3402, -150.9606, 57.3375]], ['Taschenlampe', 'prop_cs_police_torch_02', 28422, [0, -0.01, -0.01], [0, 0, 100]],
    ['Megafon', 'prop_megaphone_01', 28422, [0.05, 0.054, -0.006], [-71.8855, -13.0889, -16.0242]], ['Kamera', 'prop_pap_camera_01', 28422, [0, 0, 0], [0, 0, 0]],
    ['Sporttasche', 'bkr_prop_duffel_bag_01a', 28422, [0.26, 0.04, 0], [90, 0, -78.99]], ['Gitarre', 'prop_acc_guitar_01', 24818, [-0.1, 0.31, 0.1], [0, 20, 150]],
  ];

  const n4 = (v) => { const x = Math.round(v * 10000) / 10000; return Number.isInteger(x) ? x.toFixed(1) : String(x); };
  const n1 = (v) => { const x = Math.round(v * 100) / 100; return Number.isInteger(x) ? x.toFixed(1) : String(x); };
  const keyOf = (d, c) => `${d.file}|${c.id}`;
  const get = (d, c) => holds.get(keyOf(d, c)) || null;

  function glb(x) {
    const k = x.own ? `own:${x.own.file}` : x.model;
    if (!glbs.has(k)) {
      const p = x.own ? window.api.invoke('anim:propGlb', x.own) : window.api.invoke('prop:gtaPreview', { name: x.model });
      glbs.set(k, p.then((r) => { if (!r.ok) { glbs.delete(k); throw new Error(r.error); } return r.data.glb; }));
    }
    return glbs.get(k);
  }

  /** In der 3D-Ansicht zeigen (oder entfernen). onChange meldet das Ziehen mit der Maus. */
  async function show(d, c, onChange) {
    const V = window.Viewer3D, x = get(d, c);
    if (!V) return;
    if (!x) { V.animHold(null); return; }
    try {
      const g = await glb(x);
      if (get(d, c) !== x) return;
      if (!await V.animHold({ key: x.own ? x.own.file : x.model, glb: g, bone: x.bone, pos: x.pos, rot: x.rot, tool: onChange ? tool : null, onChange: (pos, rot) => { x.pos = pos; x.rot = rot; if (onChange) onChange(); } })) toast('Diese Figur hat an der Stelle keinen Knochen.', 'warn');
    } catch (e) { toast(`„${x.label}“ kann nicht gezeigt werden: ${e.message}`, 'error'); }
  }

  // ---------------------------------------------------------------- Code

  const attachLines = (x, ped, prop) => `AttachEntityToEntity(${prop}, ${ped}, GetPedBoneIndex(${ped}, ${x.bone}), ${x.pos.map(n4).join(', ')}, ${x.rot.map(n1).join(', ')}, true, true, false, true, 2, true)`;
  function lua(d, c) {
    const x = get(d, c), play = `TaskPlayAnim(${x ? 'ped' : 'PlayerPedId()'}, '${d.name}', '${c.name}', 8.0, -8.0, -1, 1, 0, false, false, false)`;
    const load = `RequestAnimDict('${d.name}')\nwhile not HasAnimDictLoaded('${d.name}') do Wait(0) end\n`;
    if (!x) return load + play;
    return `local ped = PlayerPedId()\nlocal model = joaat('${x.model}')\n${load}RequestModel(model)\nwhile not HasModelLoaded(model) do Wait(0) end\n\n`
      + `local prop = CreateObject(model, GetEntityCoords(ped), true, true, false)\n${attachLines(x, 'ped', 'prop')}\nSetModelAsNoLongerNeeded(model)\n${play}\n\n-- Beenden:\n-- ClearPedTasks(ped)\n-- DeleteEntity(prop)`;
  }
  /** Eintrag für rpemotes / dpemotes. Diese Scripts drehen in Reihenfolge 1, deshalb werden die Winkel umgerechnet. */
  function emote(d, c) {
    const x = get(d, c); if (!x || !window.Viewer3D) return null;
    const r = window.Viewer3D.turnOrder(x.rot, 'ZXY', 'YZX'), name = c.name.toLowerCase().replace(/[^a-z0-9]/g, '').slice(0, 20) || 'emote';
    return `CustomDP.PropEmotes['${name}'] = {\n    '${d.name}',\n    '${c.name}',\n    '${c.name}',\n    AnimationOptions = {\n        Prop = '${x.model}',\n        PropBone = ${x.bone},\n        PropPlacement = { ${[...x.pos.map(n4), ...r.map(n1)].join(', ')} },\n        onFootFlag = AnimFlag.LOOP\n    }\n}`;
  }

  // ---------------------------------------------------------------- Oberfläche

  function searchDialog(done) {
    const search = h('input', { type: 'text', placeholder: 'GTA-Objekt suchen, z. B. bottle, box, phone, bag …' }), list = h('div.list', { style: { maxHeight: '320px', overflow: 'auto' } }), view = h('div.viewer.small', h('div.viewer-status', 'Klicke links auf ein Objekt.'));
    let pick = null, my = 0, timer = 0, V = null, back = null;
    const own = (PropStudio._state.model ? PropStudio._state.model.props : []).filter((p) => !p.encrypted);
    const row = (x, sub) => h('div.list-row.clickable', { onclick: async (e) => {
      list.querySelectorAll('.on').forEach((r) => r.classList.remove('on')); e.currentTarget.classList.add('on'); pick = x;
      const t = ++my, st = view.querySelector('.viewer-status'); st.textContent = 'Wird geladen …';
      try {
        const g = await glb(x);
        if (t !== my || !view.isConnected) return;
        V.mount(view); V.setGround('main'); await V.load(g, {}); await V.setExtras([]); st.textContent = x.label;
      } catch (er) { if (t === my) st.textContent = er.message; }
    } }, h('div.grow', h('div.name', x.label), sub ? h('div.muted.small', sub) : null));
    const fill = async () => {
      const q = search.value.trim().toLowerCase(), mine = own.filter((p) => p.name.toLowerCase().includes(q)).map((p) => row({ model: p.name, label: p.name, own: { file: p.file, ytds: p.ytds } }, 'aus dem Prop Studio'));
      list.replaceChildren(...mine);
      if (q.length < 3) { if (!mine.length) list.append(h('p.muted', { style: { padding: '8px' } }, 'Mindestens 3 Buchstaben eingeben. Eigene Objekte erscheinen hier, wenn sie im Prop Studio geöffnet sind.')); return; }
      let r = await call('props:status', {}, { quiet: true });
      if (r && !r.built) r = await call('props:build', {}, { busyText: 'GTA-Objekte werden eingelesen (einmalig) …' });
      r = await call('props:search', { term: q }, { quiet: true });
      if (!r || search.value.trim().toLowerCase() !== q) return;
      list.append(...r.items.slice(0, 200).map((n) => row({ model: n, label: n })));
      if (!list.children.length) list.append(h('p.muted', { style: { padding: '8px' } }, 'Nichts gefunden. Die Namen sind englisch.'));
    };
    search.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(fill, 250); });
    let ok = false;
    modal({
      title: 'Gegenstand wählen', wide: true,
      body: h('div', search, h('div.hold-pick', list, view)),
      buttons: [{ label: 'Abbrechen' }, { label: 'Übernehmen', primary: true, onClick: () => { if (!pick) { toast('Bitte zuerst ein Objekt anklicken.', 'warn'); return true; } ok = true; return false; } }],
      onClose: () => { my++; done(ok ? pick : null); },
    });
    V = window.Viewer3D; void back;
    fill(); search.focus();
  }

  /**
   * Bereich unter der Abspielleiste. refresh: 3D-Ansicht neu aufbauen (nach dem Auswahl-Dialog, der sie sich leiht),
   * changed: Code auf der Seite erneuern.
   */
  function panel(d, c, { refresh, changed }) {
    const body = h('div'), el = h('details.mount-panel', { open: openState || !!get(d, c) || null, ontoggle: (e) => { openState = e.target.open; redraw(); } }, h('summary', ''), body);
    const key = keyOf(d, c);
    const set = (x) => { if (x) { holds.set(key, x); last = x; } else holds.delete(key); draw(); redraw(); changed(); };
    let inputs = [];
    const redraw = () => show(d, c, el.open ? () => { sync(); changed(); } : null);
    const sync = () => inputs.forEach((f) => f());
    const add = (x, bone, pos, rot) => set({ ...x, bone, pos: [...pos], rot: [...rot] });

    function draw() {
      const x = get(d, c); inputs = [];
      el.querySelector('summary').textContent = x ? `✋ Gegenstand in der Hand: ${x.label}` : '✋ Gegenstand in der Hand';
      if (!x) {
        body.replaceChildren(h('p.muted.small', 'Zeigt die Figur mit einem Objekt, zum Beispiel einem Handy oder einer Tasche. Der fertige Code dafür steht unten unter „Im eigenen Script benutzen“.'),
          h('div.row.gap-s.wrap',
            last ? h('button.btn.small.primary', { onclick: () => set({ ...last, pos: [...last.pos], rot: [...last.rot] }) }, `Wie zuletzt: ${last.label}`) : null,
            PRESETS.map(([label, model, bone, pos, r1]) => h('button.btn.small', { onclick: () => add({ model, label }, bone, pos, window.Viewer3D.turnOrder(r1, 'YZX', 'ZXY')) }, label)),
            h('button.btn.small', { onclick: search }, '🔍 Anderes Objekt …')));
        return;
      }
      const slide = (label, arr, i, min, max, step, unit, k) => {
        const r = h('input', { type: 'range', min, max, step }), t = h('input.num', { type: 'number', step });
        const up = () => { r.value = arr()[i] * k; t.value = String(Math.round(arr()[i] * k * 10) / 10); };
        const put = (v) => { if (!Number.isFinite(v)) return; arr()[i] = v / k; redraw(); changed(); };
        r.oninput = () => { put(Number(r.value)); up(); }; t.onchange = () => { put(Number(t.value)); up(); };
        inputs.push(up); up();
        return h('label.hold-row', h('span', label), r, t, h('span.muted.small', unit));
      };
      const tools = h('div.row.gap-s', [['translate', '✥ Schieben'], ['rotate', '⟳ Drehen']].map(([k, l]) => h(`button.btn.small${tool === k ? '.primary' : ''}`, { onclick: () => { tool = k; draw(); redraw(); } }, l)));
      body.replaceChildren(
        h('div.row.gap-s.wrap', { style: { alignItems: 'center', marginBottom: '8px' } },
          h('select', { onchange: (e) => { x.bone = Number(e.target.value); x.pos = [0, 0, 0]; x.rot = [0, 0, 0]; set(x); } }, BONES.map(([b, l]) => h('option', { value: b, selected: b === x.bone || null }, l))),
          tools, h('span.muted.small', 'oder die farbigen Pfeile am Gegenstand mit der Maus ziehen'), h('span.spacer'),
          h('button.btn.small', { onclick: search }, 'Anderes Objekt …'), h('button.btn.small', { title: 'Lage zurücksetzen', onclick: () => { x.pos = [0, 0, 0]; x.rot = [0, 0, 0]; set(x); } }, '⟲'), h('button.btn.small.danger', { onclick: () => set(null) }, '🗑 Entfernen')),
        h('div.hold-grid',
          ['X', 'Y', 'Z'].map((a, i) => slide(`Schieben ${a}`, () => x.pos, i, -50, 50, 0.5, 'cm', 100)), ['X', 'Y', 'Z'].map((a, i) => slide(`Drehen ${a}`, () => x.rot, i, -180, 180, 1, '°', 1))),
        x.own ? h('p.muted.small', 'Das ist dein eigenes Objekt. Exportiere es auch im Prop Studio, sonst kennt es dein Server nicht.') : null);
    }
    function search() {
      searchDialog((p) => {
        const x = get(d, c);
        if (p) { holds.set(key, { ...p, bone: x ? x.bone : 28422, pos: x ? [...x.pos] : [0, 0, 0], rot: x ? [...x.rot] : [0, 0, 0] }); last = holds.get(key); openState = true; }
        refresh();
      });
    }
    draw();
    el._show = redraw;
    return el;
  }

  /** Nach dem Umbenennen gehört der Gegenstand weiter zum selben Clip. */
  function move(from, to) { for (const [k, v] of [...holds]) if (k === from || k.startsWith(`${from}|`)) { holds.delete(k); holds.set(to + k.slice(from.length), v); } }
  /** Für den Export: alle Clips mit Gegenstand */
  const list = (dicts) => dicts.flatMap((d) => d.clips.map((c) => ({ c, x: get(d, c) })).filter((e) => e.x).map(({ c, x }) => ({ dict: d.name, clip: c.name, model: x.model, bone: x.bone, pos: x.pos, rot: x.rot, own: !!x.own })));

  return { panel, lua, emote, move, list, clear: () => holds.clear(), _holds: holds, _preset: PRESETS };
})();
