'use strict';
/* Vehicle Studio: Scheinwerfer, Blinker, Rücklichter, Auspuff, Neon und Sitze – Punkte im Modell setzen, Lichtfarbe einstellen. */
window.VehicleLamps = (() => {
  const { h, call, toast } = UI;
  const V = () => window.Viewer3D;
  let ST = {};                       // Zustand je Fahrzeug, bleibt beim Wechseln der Ansicht erhalten
  const TABS = [['light', '💡 Lichter'], ['exhaust', '💨 Auspuff'], ['neon', '🌈 Neon'], ['seat', '💺 Sitze']];
  const TAB_TEXT = {
    light: 'Hier entstehen im Spiel die Lichtkegel und das Leuchten der Lampen.',
    exhaust: 'Hier kommen Rauch und Flammen heraus.',
    neon: 'Hier sitzt die Unterbodenbeleuchtung, wenn sie im Spiel eingebaut wird.',
    seat: 'Hier sitzen Fahrer und Mitfahrer. Praktisch, wenn der Kopf durchs Dach schaut oder die Figur im Sitz versinkt.',
  };
  const LOOKS = [
    ['Halogen', 'FFD859', 1, 35, 60, 2, 'VehicleLight_car_standard70s'], ['Modern', 'FFFFCC', 1, 35, 60, 2, 'VehicleLight_car_standardmodern'],
    ['Xenon', 'BFD9FF', 1.5, 40, 60, 3, 'VehicleLight_car_standardmodern'], ['LED', '7FA7E3', 1.5, 35, 60, 5, 'VehicleLight_car_LED1'],
    ['Fernlicht', 'F4F7FF', 2.5, 70, 50, 4, 'VehicleLight_car_LED2'],
  ];
  const PATTERNS = [['VehicleLight_car_standardmodern', 'Modern'], ['VehicleLight_car_LED1', 'LED 1'], ['VehicleLight_car_LED2', 'LED 2'], ['VehicleLight_car_standard70s', 'Klassisch'],
    ['VehicleLight_car_antique', 'Oldtimer'], ['VehicleLight_car_oldsquare', 'Alt, eckig'], ['VehicleLight_bike_round', 'Motorrad, rund'], ['', 'Ohne Muster (gleichmäßig)']];
  const MIRROR = (n) => ({ exhaust: 'exhaust_2', exhaust_2: 'exhaust', exhaust_3: 'exhaust_4', exhaust_4: 'exhaust_3', seat_dside_f: 'seat_pside_f', seat_pside_f: 'seat_dside_f', seat_dside_r: 'seat_pside_r', seat_pside_r: 'seat_dside_r' }[n] || null);
  const clone = (o) => JSON.parse(JSON.stringify(o));
  const same = (a, b) => (!a && !b) || (a && b && a.every((n, i) => Math.abs(n - b[i]) < 0.0006));

  function reset() { ST = {}; }

  async function view(v, ctx) {
    if (!v) return h('p', 'Fahrzeug nicht gefunden.');
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', '💡 Scheinwerfer & Lichter'), h('div.subtitle', `${v.displayName} · `, h('code', v.model)))));
    const data = await call('vehicle:points', { model: v.model }, { quiet: true });
    if (!data) { wrap.append(h('div.notice.warn', 'Die Punkte konnten nicht gelesen werden. Ist die Datei verschlüsselt?')); return wrap; }
    const st = ST[v.model] || (ST[v.model] = { edits: {}, sel: null, tab: 'light', mirror: true, night: false, undo: [], redo: [], look: null });
    const byName = new Map(data.points.map((p) => [p.name, p]));
    const pos = (n) => (n in st.edits ? st.edits[n] : byName.get(n) && byName.get(n).pos);
    const look = () => st.look || data.lamp.settings || { color: 'FFFFCC', intensity: 1, range: 35, cone: 60, glow: 2, pattern: 'VehicleLight_car_standardmodern' };
    const blocked = ctx.inBlender(v);
    const partnerOf = (n) => (byName.get(n) || {}).partner || MIRROR(n);

    const step = () => { st.undo.push(clone(st.edits)); if (st.undo.length > 60) st.undo.shift(); st.redo = []; };
    const put = (n, p) => { const o = byName.get(n).pos; if (same(o, p)) delete st.edits[n]; else st.edits[n] = p; };
    /** Setzt einen Punkt – bei „beide Seiten“ auch den gegenüber. */
    const setPos = (n, p) => {
      p = p.map((x) => +Number(x).toFixed(3));
      put(n, p);
      const q = st.mirror && partnerOf(n);
      if (q && byName.has(q) && Math.abs(p[0]) > 0.02 && (pos(q) || byName.get(q).group === 'light')) put(q, [-p[0], p[1], p[2]]);
    };
    const undo = (redo) => { const a = redo ? st.redo : st.undo, b = redo ? st.undo : st.redo; if (!a.length) return; b.push(clone(st.edits)); st.edits = a.pop(); draw(); };

    // ---- Hinweise
    const issueBox = h('div');
    wrap.append(issueBox);
    const autoFix = () => {
      step();
      const names = new Set(data.issues.map((i) => i.name));
      for (const i of data.issues) { const q = partnerOf(i.name); if (q && i.name.startsWith('headlight')) names.add(q); }
      for (const n of names) { const p = byName.get(n); if (p.hint) put(n, p.hint); }
      st.tab = 'light'; st.sel = [...names][0];
      draw(); if (V()) V().lampView('front');
      toast('Punkte an die Lampen gesetzt. Schau sie dir an und klicke dann auf „Ins Auto übernehmen“.', 'ok', 8000);
    };

    // ---- 3D
    const vp = ctx.viewer(v);
    vp.classList.add('tall');
    const tool = (label, title, fn) => h('button.btn.small', { title, onclick: fn }, label);
    const nightBtn = h('button.btn.small', { onclick: () => { st.night = !st.night; draw3d(); } });
    const bar = vp.querySelector('.viewer-bar');
    const hint = bar.querySelector('.viewer-hint');
    hint.textContent = 'Kugel anklicken und über das Auto ziehen · Umschalt: frei ziehen';
    hint.before(nightBtn, tool('Vorne', 'Von vorne ansehen', () => V().lampView('front')), tool('Hinten', 'Von hinten ansehen', () => V().lampView('rear')),
      tool('Seite', 'Von der Seite ansehen', () => V().lampView('side')), tool('Oben', 'Von oben ansehen', () => V().lampView('top')),
      tool('Fahrersicht', 'Von hinten über das Auto auf die Straße', () => V().lampView('drive')));
    let ready = false;
    vp._afterLoad = () => { ready = true; draw3d(); };
    wrap.append(vp);

    function draw3d() {
      nightBtn.textContent = st.night ? '☀ Tag' : '🌙 Nacht';
      nightBtn.classList.toggle('primary', st.night);
      if (!ready || !vp.isConnected) return;
      const l = look(), pts = [];
      for (const p of data.points) {
        const at = pos(p.name);
        if (!at) continue;
        const beam = p.name.startsWith('headlight');
        if (p.group !== st.tab && !(beam && st.night)) continue;
        pts.push({ name: p.name, pos: at, beam, free: p.group === 'seat' || p.group === 'neon' || p.name === 'interiorlight',
          color: p.group !== 'light' ? p.group : /tail|brake|_[lr]r$|reversing|extralight_[34]/.test(p.name) ? 'tail' : 'light' });
      }
      V().lampShow({ points: pts, sel: st.sel, night: st.night, beam: { color: '#' + l.color, range: l.range, cone: l.cone, intensity: l.intensity }, onSelect: select, onDrag: drag });
    }
    let dragStart = null;
    function drag(n, p, done) {
      if (!dragStart) { dragStart = true; step(); }
      setPos(n, p);
      const q = st.mirror && partnerOf(n);
      if (q && pos(q)) V().lampMove(q, pos(q));
      if (done) { dragStart = null; draw(); } else fields(n);
    }
    function select(n) { st.sel = n; const p = byName.get(n); if (p) st.tab = p.group; draw(); }

    // ---- Liste
    const tabs = h('div.row.gap-s.wrap', { style: { margin: '14px 0 6px' } }), tabText = h('p.muted.small'), list = h('div.list'), save = h('div.row.gap-s.wrap', { style: { margin: '14px 0 4px' } });
    const mirror = h('label.check', h('input', { type: 'checkbox', checked: st.mirror || null, onchange: (e) => { st.mirror = e.target.checked; } }), ' Links und rechts gemeinsam verschieben');
    const more = h('details', { style: { marginTop: '8px' } }, h('summary.muted.small', 'Weitere Punkte hinzufügen')), moreList = h('div.list', { style: { marginTop: '8px' } });
    more.append(moreList);
    wrap.append(save, tabs, tabText, mirror, list, more);
    let inputs = null;
    function fields(n) { const p = pos(n); if (inputs && inputs.n === n && p) inputs.el.forEach((i, k) => { i.value = p[k].toFixed(3); }); }

    function drawList() {
      tabs.replaceChildren(...TABS.map(([id, t]) => h(`button.btn.small${st.tab === id ? '.primary' : ''}`, { onclick: () => { st.tab = id; st.sel = null; draw(); } }, t)));
      tabText.textContent = TAB_TEXT[st.tab];
      inputs = null;
      const bad = new Map(data.issues.map((i) => [i.name, i]));
      const shown = data.points.filter((p) => p.group === st.tab && (p.group !== 'seat' || p.pos));
      const needed = (p) => pos(p.name) || p.name in st.edits || bad.has(p.name);   // fehlende, unwichtige Punkte stehen unter „Weitere“
      const rows = (ps) => ps.flatMap((p) => {
        const at = pos(p.name), changed = p.name in st.edits, sel = st.sel === p.name;
        const note = changed ? (at ? (p.pos ? 'geändert' : 'neu') : 'wird entfernt') : !at ? 'nicht vorhanden' : bad.has(p.name) ? '⚠ sitzt nicht richtig' : 'in Ordnung';
        const row = h(`div.list-row${sel ? '.active' : ''}`, { onclick: (e) => { if (!e.target.closest('button')) { if (at) select(p.name); } } },
          h('div.grow', h('div.name', p.label), h('div.muted.small', note)),
          !at ? h('button.btn.small', { disabled: blocked || null, onclick: () => { step(); put(p.name, p.hint || [0, 0, 0.3]); select(p.name); } }, '➕ Anlegen') : null,
          at && p.group === 'light' && p.glass && !same(at, p.hint) ? h('button.btn.small', { title: 'Punkt genau in die Mitte dieser Lampe setzen', onclick: () => { step(); put(p.name, p.hint); select(p.name); } }, '🎯 An die Lampe') : null,
          at && p.group !== 'seat' ? h('button.btn.small', { title: 'Punkt entfernen', 'aria-label': 'Punkt entfernen', onclick: () => { step(); if (p.pos) st.edits[p.name] = null; else delete st.edits[p.name]; if (sel) st.sel = null; draw(); } }, '🗑') : null);
        if (!sel || !at) return [row];
        const el = at.map((n) => h('input.num', { type: 'number', step: '0.01', value: n.toFixed(3) }));
        inputs = { n: p.name, el };
        for (const i of el) i.addEventListener('change', () => { step(); setPos(p.name, el.map((x) => Number(x.value) || 0)); draw(); });
        const nudge = (k, d, t) => h('button.btn.small', { title: `${t} um 1 cm (Umschalt: 5 cm)`, onclick: (e) => { step(); const q = [...pos(p.name)]; q[k] += d * (e.shiftKey ? 0.05 : 0.01); setPos(p.name, q); draw(); } }, t);
        return [row, h('div.entity-panel',
          h('div.row.gap-s.wrap', nudge(0, -1, '← links'), nudge(0, 1, 'rechts →'), nudge(1, 1, 'nach vorne'), nudge(1, -1, 'nach hinten'), nudge(2, 1, '↑ höher'), nudge(2, -1, '↓ tiefer')),
          h('div.entity-grid', { style: { marginTop: '8px' } }, h('label', 'Links/rechts (m)', el[0]), h('label', 'Vorne/hinten (m)', el[1]), h('label', 'Höhe (m)', el[2])))];
      });
      list.replaceChildren(...rows(shown.filter(needed)));
      const rest = shown.filter((p) => !needed(p));
      moreList.replaceChildren(...rows(rest));
      more.style.display = rest.length ? '' : 'none';
      list.style.display = rest.length === shown.length ? 'none' : '';
      if (rest.length === shown.length) more.open = true;
      const n = Object.keys(st.edits).length;
      save.replaceChildren(...[
        h('button.btn.primary', { disabled: !n || blocked || null, onclick: apply }, n ? `✓ Ins Auto übernehmen (${n})` : '✓ Ins Auto übernehmen'),
        h('button.btn', { disabled: !st.undo.length || null, title: 'Rückgängig', onclick: () => undo(false) }, '↶ Rückgängig'),
        h('button.btn', { disabled: !st.redo.length || null, title: 'Wiederholen', onclick: () => undo(true) }, '↷ Wiederholen'),
        n ? h('button.btn', { onclick: () => { step(); st.edits = {}; draw(); } }, 'Verwerfen') : null,
        blocked ? h('span.muted.small', 'Das Auto ist in Blender geöffnet. Bitte dort zuerst „Speichern & zurück“.') : null].filter(Boolean));
      const open = data.issues.filter((i) => !(i.name in st.edits));
      issueBox.replaceChildren(open.length
        ? h('div.notice.warn', h('b', open.some((i) => i.name.startsWith('headlight')) ? 'Mit den Scheinwerfern stimmt etwas nicht' : 'Einige Lichter sitzen nicht richtig'),
          h('ul', open.map((i) => h('li', i.text))),
          h('button.btn.primary.small', { disabled: blocked || null, onclick: autoFix }, '✨ Automatisch richtig setzen'))
        : n ? '' : h('div.notice.info', 'Alle Lichtpunkte sitzen an ihren Lampen.'));
    }
    async function apply() {
      const points = Object.entries(st.edits).map(([name, p]) => ({ name, pos: p }));
      const r = await call('vehicle:setPoints', { model: v.model, points }, { busyText: 'Punkte werden ins Auto übernommen …' });
      if (!r) return;
      st.edits = {}; st.undo = []; st.redo = [];
      await ctx.changed(v, `✓ ${r.count} Punkt${r.count === 1 ? '' : 'e'} übernommen. Beim Export ist alles dabei.`);
    }
    function draw() { drawList(); draw3d(); }

    // ---- Aussehen
    wrap.append(lookPanel());
    function lookPanel() {
      const box = h('div.section', h('div.section-head', h('h3', '🔦 Farbe und Reichweite der Scheinwerfer')));
      if (!data.lamp.hasMeta) {
        box.append(h('div.notice.info', 'Dieses Auto ist ein Replace-Fahrzeug ohne eigene Meta-Dateien. Lichtfarbe und Reichweite gehen erst, wenn du es in ein Addon umwandelst. Die Punkte oben gehen trotzdem. ',
          h('button.btn.small', { onclick: () => ctx.convert(v) }, '🔁 In Addon umwandeln')));
        return box;
      }
      const cur = { ...look() };
      const live = () => { st.look = { ...cur }; draw3d(); okBtn.disabled = false; };
      const slider = (label, key, min, max, stepBy, unit) => {
        const out = h('span.muted.small', { style: { minWidth: '56px', textAlign: 'right' } }), show = () => { out.textContent = `${String(+(+cur[key]).toFixed(1)).replace('.', ',')}${unit}`; };
        const i = h('input', { style: { width: '100%' }, type: 'range', min, max, step: stepBy, value: cur[key], 'aria-label': label, oninput: (e) => { cur[key] = Number(e.target.value); show(); live(); } });
        show();
        return h('div.row.gap-s', { style: { alignItems: 'center' } }, h('span', { style: { width: '150px' } }, label), h('div.grow', { style: { flex: '1' } }, i), out);
      };
      const body = h('div');
      const okBtn = h('button.btn.primary', { disabled: !st.look || null, onclick: async () => {
        const r = await call('vehicle:lampApply', { model: v.model, settings: cur }, { busyText: 'Lichteinstellung wird gespeichert …' });
        if (!r) return;
        st.look = null;
        ctx.metaChanged('✓ Lichtfarbe und Reichweite gespeichert.');
      } }, '✓ Licht speichern');
      const fill = () => body.replaceChildren(
        h('div.row.gap-s.wrap', { style: { marginBottom: '10px' } }, LOOKS.map(([name, color, intensity, range, cone, glow, pattern]) => h('button.btn.small', {
          onclick: () => { Object.assign(cur, { color, intensity, range, cone, glow, pattern }); fill(); live(); },
        }, h('span', { style: { display: 'inline-block', width: '10px', height: '10px', borderRadius: '50%', background: '#' + color, marginRight: '6px' } }), name))),
        h('div.row.gap-s', { style: { alignItems: 'center', margin: '6px 0' } }, h('span', { style: { width: '150px' } }, 'Lichtfarbe'),
          h('input', { type: 'color', value: '#' + cur.color.toLowerCase(), 'aria-label': 'Lichtfarbe', oninput: (e) => { cur.color = e.target.value.slice(1).toUpperCase(); live(); } })),
        slider('Helligkeit', 'intensity', 0.2, 6, 0.1, ''), slider('Reichweite', 'range', 5, 120, 1, ' m'), slider('Breite des Kegels', 'cone', 15, 85, 1, '°'), slider('Leuchten der Lampe', 'glow', 0, 15, 0.5, ''),
        h('div.row.gap-s', { style: { alignItems: 'center', margin: '6px 0' } }, h('span', { style: { width: '150px' } }, 'Muster auf der Straße'),
          h('select', { onchange: (e) => { cur.pattern = e.target.value; live(); } }, (PATTERNS.some((p) => p[0] === cur.pattern) ? PATTERNS : [[cur.pattern, cur.pattern], ...PATTERNS]).map(([id, t]) => h('option', { value: id, selected: id === cur.pattern || null }, t)))));
      fill();
      box.append(h('p.muted.small', 'Schalte oben auf „Nacht“, um die Wirkung zu sehen. Das ist eine Annäherung, im Spiel sieht das Licht etwas anders aus.'), body,
        !data.lamp.own ? h('p.muted.small', 'Das Auto nutzt bisher eine Lichteinstellung aus GTA. Beim Speichern bekommt es eine eigene. Blinker und Rücklichter leuchten dann mit den üblichen GTA-Werten.') : null,
        h('div.row.gap-s', { style: { marginTop: '10px' } }, okBtn));
      return box;
    }

    draw();
    return wrap;
  }
  return { view, reset };
})();
