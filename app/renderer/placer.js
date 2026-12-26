'use strict';
// Editor zum Platzieren: Leiste, Tasten, Vollbild und Rückgängig – gemeinsam für Teile am Auto und Objekte im Interior.
// Die Mathematik (Ziehen auf Flächen, Raster, Magnet …) steckt in viewer3d.js.

const Placer = (() => {
  const { h, toast } = UI;
  // Einstellungen gelten für alle Studios und bleiben erhalten
  const KEY = 'gta-tool-placer';
  const set = { mode: 'drag', grid: 0, angle: 15, magnet: true, step: 0.05, help: false };
  try { Object.assign(set, JSON.parse(localStorage.getItem(KEY) || '{}')); } catch { /* erste Benutzung */ }
  const save = () => { try { localStorage.setItem(KEY, JSON.stringify(set)); } catch { /* egal */ } };
  let full = null;        // Name des Editors, der gerade im Vollbild ist
  let cur = null;

  const V = () => window.Viewer3D;
  const HELP = [
    ['Klick', 'Objekt auswählen'], ['Umschalt + Klick', 'Mehrere auswählen'], ['Doppelklick', 'Objekt mit allem, was darauf steht'],
    ['Ausgewähltes ziehen', 'Verschieben – was darauf steht, kommt mit'], ['Mausrad beim Ziehen', 'Drehen'], ['Strg beim Ziehen', 'Ohne Raster und Magnet'],
    ['1 / 2 / 3', 'Ziehen / Pfeile / Drehen'], ['Pfeiltasten', 'Schrittweise schieben (Umschalt = 1 cm)'], ['Bild auf / ab', 'Höher / tiefer'],
    ['Q / E', 'Drehen'], ['B', 'Auf die Fläche darunter stellen'], ['W', 'An die Wand schieben'], ['F', 'Zum Objekt springen'],
    ['Strg + D', 'Duplizieren'], ['Entf', 'Löschen'], ['Strg + Z / Y', 'Rückgängig / Wiederholen'], ['Esc', 'Auswahl aufheben, dann Vollbild beenden'],
  ];

  /**
   * o: { id, viewer (Element), top (Element über der Leiste), side (Element für die rechte Spalte), sticks: [[id, Text]], stick, align: true = Haken „mitkippen“,
   *      commit(list), live(id, pos, rot), select(primary, ids), remove(ids), duplicate(ids), undo(redo), undoState(): {undo, redo},
   *      extra: [{ label, title, run(ids) }], cut: true = Regler „Decke weg“, tools: [Element] }
   */
  function create(o) {
    const st = { stick: o.stick || o.sticks[0][0], align: false, sel: [] };
    const bar = h('div.placer-bar'), top = o.top ? h('div.placer-top', o.top) : null, act = h('div.placer-act'), help = h('div.placer-help');
    const el = h(`div.placer${full === o.id ? '.full' : ''}`, top, bar, h('div.placer-main', o.viewer, act, help), h('div.placer-side', o.side || null));
    const btn = (label, title, onclick, opt = {}) => h(`button.btn.small${opt.on ? '.primary' : ''}`, { title, onclick, disabled: opt.off || null }, label);
    const pick = (label, list, val, onchange, title) => h('label.placer-pick', { title: title || null }, h('span', label), h('select', { onchange: (e) => { onchange(e.target.value); e.target.blur(); } },
      list.map(([v, t]) => h('option', { value: v, selected: String(v) === String(val) || null }, t))));
    const apply = () => { save(); if (V()) V().sceneEditSet({ stick: st.stick, grid: Number(set.grid), angle: Number(set.angle), magnet: set.magnet, align: st.align }); };
    const mode = (m) => { set.mode = m; save(); V().sceneMode(m); draw(); };

    async function draw() {
      const u = o.undoState ? await o.undoState() : { undo: 0, redo: 0 };
      bar.replaceChildren(...[
        h('span.placer-group', btn('✋ Ziehen', 'Ausgewähltes Objekt mit der Maus über Boden, Tisch, Wand oder Karosserie ziehen (1)', () => mode('drag'), { on: set.mode === 'drag' }),
          btn('✥ Pfeile', 'Genau an einer Achse entlang (2)', () => mode('translate'), { on: set.mode === 'translate' }),
          btn('⟳ Drehen', 'Um jede Achse drehen (3)', () => mode('rotate'), { on: set.mode === 'rotate' })),
        o.sticks.length > 1 ? pick('Haftet an', o.sticks, st.stick, (v) => { st.stick = v; apply(); }, 'Woran das Objekt beim Ziehen bleibt') : null,
        pick('Raster', [[0, 'aus'], [0.01, '1 cm'], [0.05, '5 cm'], [0.1, '10 cm'], [0.25, '25 cm'], [0.5, '50 cm'], [1, '1 m']], set.grid, (v) => { set.grid = Number(v); apply(); }),
        pick('Winkel', [[0, 'frei'], [5, '5°'], [15, '15°'], [45, '45°'], [90, '90°']], set.angle, (v) => { set.angle = Number(v); apply(); }),
        o.magnet === false ? null : h('label.check.small', { title: 'Rastet bündig an Wänden und Nachbar-Möbeln ein (Strg = kurz aus)' }, h('input', { type: 'checkbox', checked: set.magnet || null, onchange: (e) => { set.magnet = e.target.checked; apply(); } }), ' 🧲 Magnet'),
        o.align ? h('label.check.small', { title: 'Das Teil neigt sich mit der Karosserie' }, h('input', { type: 'checkbox', checked: st.align || null, onchange: (e) => { st.align = e.target.checked; apply(); } }), ' Mitkippen') : null,
        h('span.placer-group', btn('↶', 'Rückgängig (Strg+Z)', () => undo(false), { off: !u.undo }), btn('↷', 'Wiederholen (Strg+Y)', () => undo(true), { off: !u.redo })),
        ...(o.tools || []),
        h('span.spacer'),
        h('span.placer-group', ...[['oben', '⬒ Oben'], ['vorne', 'Vorne'], ['rechts', 'Seite']].map(([k, t]) => btn(t, 'Blick auf die Auswahl oder alles', () => V().sceneView(k))), btn('⟲', 'Alles zeigen', () => V().fitObject())),
        o.cut ? cutter() : null,
        btn('⌨', 'Maus und Tasten', () => { set.help = !set.help; save(); draw(); }, { on: set.help }),
        btn(full === o.id ? '✕ Vollbild' : '⛶ Vollbild', 'Editor groß über das ganze Fenster', () => toggleFull()),
      ].filter(Boolean));
      const n = st.sel.length;
      act.replaceChildren(...(n ? [
        h('span.muted.small', n > 1 ? `${n} ausgewählt` : 'Auswahl'),
        btn('⬇ Hinstellen', 'Auf die Fläche darunter (B)', () => run('drop')),
        o.wall === false ? null : btn('⇥ An die Wand', 'Mit der Rückseite an die Wand (W)', () => run('wall')),
        btn('↺', 'Nach links drehen (Q)', () => V().sceneTurn(turn())), btn('↻', 'Nach rechts drehen (E)', () => V().sceneTurn(-turn())),
        ...(o.extra || []).map((x) => btn(x.label, x.title, () => x.run([...st.sel]))),
        o.duplicate ? btn('⧉ Duplizieren', 'Strg+D', () => o.duplicate([...st.sel])) : null,
        btn('🎯', 'Hinspringen (F)', () => V().sceneFocus(st.sel[0])),
        o.remove ? btn('🗑', 'Löschen (Entf)', () => o.remove([...st.sel])) : null,
      ].filter(Boolean) : []));
      help.replaceChildren(...(set.help ? [h('table', HELP.map(([k, t]) => h('tr', h('td', h('b', k)), h('td', t))))] : []));
    }

    const turn = () => Number(set.angle) || 15;
    function cutter() {
      const [lo, hi] = V() ? V().sceneRange() : [0, 3];
      const i = h('input', { type: 'range', min: 0, max: 100, value: st.cut ?? 100, oninput: (e) => {
        st.cut = Number(e.target.value);
        const [a, b] = V().sceneRange();
        V().sceneCut(st.cut >= 100 ? null : a + ((b - a) * st.cut) / 100 + 0.01);
      } });
      return hi > lo ? h('label.placer-pick', { title: 'Alles darüber ausblenden – so siehst du von oben in den Raum' }, h('span', 'Decke weg'), i) : null;
    }
    function run(what) {
      const ok = what === 'drop' ? V().sceneDrop() : V().sceneToWall();
      if (!ok) toast(what === 'drop' ? 'Unter dem Objekt ist keine Fläche.' : 'In der Nähe ist keine Wand.', 'warn');
    }
    async function undo(redo) { if (o.undo) await o.undo(redo); draw(); }
    function toggleFull() { full = full === o.id ? null : o.id; el.classList.toggle('full', full === o.id); draw(); }

    const me = {
      el,
      /** Nach jedem Laden der Szene: Editor an die 3D-Ansicht hängen. */
      attach() {
        cur = me;
        V().sceneOn((id, ids) => me.selected(id, ids || (id == null ? [] : [id]), true), null);
        V().sceneEdit({ commit: async (l) => { await o.commit(l); draw(); }, live: o.live || null, stick: st.stick, align: st.align, grid: Number(set.grid), angle: Number(set.angle), magnet: set.magnet, carry: o.carry !== false });
        V().sceneMode(set.mode);
        st.cut = 100;
        me.selected(null, V().sceneSelection(), false);
      },
      selected(id, ids, tell) {
        st.sel = id == null ? ids : [id, ...ids.filter((x) => x !== id)];
        if (tell && o.select) o.select(id, st.sel);
        draw();
      },
      refresh: draw,
      key(e) {
        const k = e.key.toLowerCase(), has = st.sel.length > 0, ctrl = e.ctrlKey || e.metaKey;
        if (ctrl && k === 'z') { undo(e.shiftKey); return true; }
        if (ctrl && k === 'y') { undo(true); return true; }
        if (ctrl && k === 'd') { if (has && o.duplicate) o.duplicate([...st.sel]); return true; }
        if (ctrl || e.altKey) return false;
        if (k === '1' || k === '2' || k === '3') { mode({ 1: 'drag', 2: 'translate', 3: 'rotate' }[k]); return true; }
        if (k === 'escape') { if (has) { V().sceneSelect(null); me.selected(null, [], true); return true; } if (full === o.id) { toggleFull(); return true; } return false; }
        if (!has) return false;
        const step = e.shiftKey ? 0.01 : Number(set.grid) || set.step;
        const dir = { arrowleft: [-1, 0, 0], arrowright: [1, 0, 0], arrowup: [0, 1, 0], arrowdown: [0, -1, 0], pageup: [0, 0, 1], pagedown: [0, 0, -1] }[k];
        if (dir) { V().sceneNudge(...dir, step); return true; }
        if (k === 'q') { V().sceneTurn(turn()); return true; }
        if (k === 'e') { V().sceneTurn(-turn()); return true; }
        if (k === 'b') { run('drop'); return true; }
        if (k === 'w' && o.wall !== false) { run('wall'); return true; }
        if (k === 'f') { V().sceneFocus(st.sel[0]); return true; }
        if (k === 'delete' && o.remove) { o.remove([...st.sel]); return true; }
        return false;
      },
    };
    draw();
    return me;
  }

  document.addEventListener('keydown', (e) => {
    if (!cur || !cur.el.isConnected || cur.el.offsetParent === null && !cur.el.classList.contains('full')) return;
    if (document.querySelector('.modal-back, .live') || !document.getElementById('busy').classList.contains('hidden')) return;
    if (e.target.closest && e.target.closest('input:not([type=checkbox]):not([type=range]), textarea, select')) return;
    if (cur.key(e)) { e.preventDefault(); e.stopPropagation(); }
  }, true);

  return { create, leave: () => { full = null; } };
})();
