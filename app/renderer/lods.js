'use strict';
// Detailstufen (LODs): zeigt, welche Fassungen ein Modell für die Entfernung hat, und erzeugt fehlende automatisch.
// Ein Eintrag: { label, file, ytds, kind? } – kind: 'car' | 'cloth' | 'prop' (sonst nach Dateityp)

const Lods = (() => {
  const { h, call, toast, modal } = UI;
  const NAMES = ['Nah', 'Mittel', 'Weit', 'Sehr weit'];
  const num = (n) => Number(n || 0).toLocaleString('de-DE');
  let strength = 1;

  /** Kurzer Zustand eines Modells für Listen und Hinweise */
  function state(x) {
    if (!x) return { cls: '', text: '…' };
    if (x.error) return { cls: 'warn', text: x.error };
    if (x.wanted === 1) return { cls: 'ok', text: 'klein genug, braucht keine' };
    if (x.idle) return { cls: 'warn', text: `${x.levels} Stufen, schalten aber nie um` };
    if (x.levels > 1 && x.triangles[1] > x.triangles[0] * 0.85) return { cls: 'warn', text: 'zweite Stufe ist kaum leichter' };
    if (x.levels < x.wanted) return { cls: 'warn', text: x.levels === 1 ? 'nur volle Auflösung' : `${x.levels} von ${x.wanted} Stufen` };
    return { cls: 'ok', text: `${x.levels} Stufen` };
  }
  const lacks = (x) => x && !x.error && x.wanted > 1 && state(x).cls === 'warn';

  /**
   * items: alle Modelle des Bereichs, index: das gerade gezeigte, lighten: Schalter „Grundstufe erleichtern“ anbieten (Autos mit _hi),
   * onClose(geändert): Bereich neu zeichnen.
   */
  async function open({ items, index = 0, lighten = null, dir = [0.75, 0.35, -0.85], onClose }) {
    if (!window.Viewer3D) await new Promise((r) => window.addEventListener('viewer3d-ready', r, { once: true }));
    const V = window.Viewer3D, info = new Map();
    let cur = Math.max(0, index), level = 0, my = 0, alive = true, did = false, light = false;
    const status = h('div.viewer-status', '3D wird erstellt …'), bar = h('div.viewer-bar'), box = h('div.viewer.icon-view', status, bar);
    const list = h('div.list.lod-list'), table = h('div.lod-table'), foot = h('div.row.gap-s.wrap');

    async function show(keepCamera) {
      const t = ++my, it = items[cur], x = info.get(it.file);
      status.textContent = '3D wird erstellt …'; status.classList.remove('err');
      try {
        const r = await window.api.invoke('lod:view', { file: it.file, ytds: it.ytds || [], level });
        if (!r.ok) throw new Error(r.error);
        if (t !== my || !alive) return;
        await V.load(r.data.glb, { keepCamera }); V.clearOverlay(); await V.setExtras([]);
        if (!keepCamera) V.view(...dir);
        status.textContent = `${NAMES[level]}: ${num(x && x.triangles ? x.triangles[level] : r.data.triangles)} Dreiecke`;
      } catch (e) { if (t === my && alive) { status.textContent = `3D-Ansicht nicht möglich: ${e.message}`; status.classList.add('err'); } }
    }

    function range(x, i) {
      if (x.kind !== 'prop') return i === 0 ? 'direkt davor' : 'bestimmt das Spiel';
      const from = i === 0 ? 0 : x.dist[i - 1], to = i < 3 ? x.dist[i] : 9998;
      if (from >= 9000) return 'wird nie gezeigt';
      return to >= 9000 || i === x.levels - 1 ? `ab ${Math.round(from)} m` : `${Math.round(from)} bis ${Math.round(to)} m`;
    }
    function draw() {
      const it = items[cur], x = info.get(it.file);
      list.replaceChildren(...(items.length > 1 ? items.map((o, i) => { const s = state(info.get(o.file)); return h(`div.list-row.clickable${i === cur ? '.on' : ''}`, { onclick: () => { cur = i; level = 0; draw(); show(false); } }, h('div.grow', h('div.name', o.label), h(`div.small${s.cls === 'warn' ? '.lod-warn' : '.muted'}`, s.text))); }) : []));
      const have = x && x.triangles ? x.triangles : [0, 0, 0, 0];
      if (level && !have[level]) level = 0;
      bar.replaceChildren(...NAMES.map((n, i) => (have[i] ? h(`button.btn.small${i === level ? '.primary' : ''}`, { onclick: () => { level = i; draw(); show(true); } }, n) : null)).filter(Boolean));
      table.replaceChildren(...(x && x.triangles ? NAMES.map((n, i) => (have[i] ? h('div.lod-row', h('b', n), h('span', `${num(have[i])} Dreiecke`), h('span.muted.small', `${i ? `${Math.max(1, Math.round((have[i] / have[0]) * 100))} % · ` : ''}${range(x, i)}`)) : null)).filter(Boolean) : []),
        h(`p.small${state(x).cls === 'warn' ? '.lod-warn' : '.muted'}`, x ? `${state(x).text[0].toUpperCase()}${state(x).text.slice(1)}.` : 'Wird gelesen …'));
      const open_ = items.filter((o) => lacks(info.get(o.file)));
      foot.replaceChildren(...[
        h('button.btn.primary', { disabled: !x || x.error || x.wanted === 1 || null, onclick: () => make([it]) }, x && x.levels > 1 ? 'Neu erzeugen' : 'Erzeugen'),
        items.length > 1 && open_.length ? h('button.btn', { onclick: () => make(open_) }, `Für alle ${open_.length} ohne Stufen erzeugen`) : null,
        x && x.levels > 1 ? h('button.btn', { title: 'GTA zeigt dann immer das volle Modell', onclick: clear }, 'Stufen entfernen') : null].filter(Boolean));
    }
    async function read(some) { for (const x of (await call('lod:info', { files: some.map((o) => o.file), kind: items[0].kind || null }, { quiet: some.length < 3, busyText: 'Modelle werden gelesen …' })) || []) info.set(x.file, x); }
    async function make(some) {
      const n = some.filter((o) => (info.get(o.file) || {}).levels > 1 && !lacks(info.get(o.file)));
      if (n.length && !did && !await UI.confirm('Vorhandene Stufen ersetzen?', 'Dieses Modell hat schon Detailstufen, vielleicht von Hand gebaut. Sie werden durch automatisch erzeugte ersetzt.', 'Ersetzen')) return;
      const r = await call('lod:make', { files: some.map((o) => o.file), kind: items[0].kind || null, strength, lighten: light }, { busyText: 'Detailstufen werden berechnet …' });
      if (!r || !alive) return;
      const good = r.filter((x) => x.triangles), bad = r.filter((x) => x.error);
      if (good.length) did = true;
      await read(some);
      for (const x of bad) toast(`${items.find((o) => o.file === x.file).label}: ${x.error}`, 'error', 8000);
      if (good.length) toast(good.length === 1 ? 'Detailstufen erzeugt. Mit „Nah / Mittel / Weit“ kannst du sie ansehen.' : `Detailstufen für ${good.length} Modelle erzeugt.`);
      draw(); show(true);
    }
    async function clear() {
      const r = await call('lod:clear', { file: items[cur].file, kind: items[cur].kind || null }, { busyText: 'Wird entfernt …' });
      if (!r) return;
      did = true; info.set(r.file, r); level = 0; draw(); show(true);
    }

    const power = h('div.row.gap-s'); const drawPower = () => power.replaceChildren(...[['Vorsichtig', 0], ['Normal', 1], ['Stark', 2]].map(([l, v]) => h(`button.btn.small${strength === v ? '.primary' : ''}`, { onclick: () => { strength = v; drawPower(); } }, l)));
    drawPower();
    modal({
      title: 'Detailstufen', wide: true,
      body: h('div',
        h('p.muted', 'Aus der Ferne reicht ein einfacheres Modell. GTA schaltet dann von selbst um, und der Server läuft flüssiger. Fehlen die Stufen, rechnet jeder Spieler immer das volle Modell.'),
        h('div.icon-shot', box, h('div.icon-side', list, table, h('div.field', h('label', 'Wie stark vereinfachen'), power),
          lighten ? h('label.check', h('input', { type: 'checkbox', onchange: (e) => { light = e.target.checked; } }), h('span', lighten)) : null, foot))),
      buttons: [{ label: 'Fertig', primary: true }],
      onClose: () => { alive = false; if (onClose) onClose(did); },
    });
    V.mount(box); V.setGround('main'); V.setMainOffset(0, 0, 0, 1);
    draw(); show(false);
    await read(items); if (alive) { draw(); show(true); }
  }

  return { open, state, lacks };
})();
