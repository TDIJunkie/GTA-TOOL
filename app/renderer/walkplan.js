'use strict';
// Grundriss zum Anfassen für „Gebäude begehbar machen“: Räume ziehen, verschieben, neu aufziehen, Verbindungen anklicken.
// Gerechnet wird im Tür-Raum des Backends: x entlang der Haustürwand, y ins Haus hinein (im Bild nach oben), Nullpunkt = Haustür.

const WalkPlan = (() => {
  const { h } = UI;
  const NS = 'http://www.w3.org/2000/svg';
  const el = (tag, attrs = {}, ...kids) => { const e = document.createElementNS(NS, tag); for (const [k, v] of Object.entries(attrs)) if (v != null) e.setAttribute(k, v); e.append(...kids.filter(Boolean)); return e; };
  const spin = (x, y, deg) => { const a = ((deg || 0) * Math.PI) / 180; return [x * Math.cos(a) - y * Math.sin(a), x * Math.sin(a) + y * Math.cos(a)]; };
  const n1 = (v) => v.toFixed(1).replace('.', ',');
  const corners = (r) => [[-r.left, r.front], [r.right, r.front], [r.right, r.back], [-r.left, r.back]].map(([x, y]) => spin(x, y, r.turn));
  const area = (r) => (r.left + r.right) * (r.back - r.front);
  const SIDES = ['left', 'right', 'front', 'back'];

  /**
   * on: { select(id | 'l:a|b' | null), change(id, seiten), draw(rechteck) }
   * draw(state): { grid, rooms: [{ id, name, box, main }], links, stairs, door, windows, sel }
   */
  function create(on) {
    const svg = el('svg', { class: 'walk-plan' });
    let st = null, view = null, drag = null, fitKey = null;

    const W = () => svg.clientWidth || 800, H = () => svg.clientHeight || 500;
    const X = (x) => (x - view.x) * view.s + W() / 2, Y = (y) => H() / 2 - (y - view.y) * view.s;
    const at = (e) => { const r = svg.getBoundingClientRect(); return [(e.clientX - r.left - W() / 2) / view.s + view.x, (H() / 2 - (e.clientY - r.top)) / view.s + view.y]; };

    /** Ausschnitt so wählen, dass alle Räume und das Haus darum herum zu sehen sind. */
    function fit() {
      const pts = st.rooms.flatMap((r) => corners(r.box)).concat([[0, -1.5]]);
      const g = st.grid;
      if (g) {
        // Nur Hausteile in der Nähe der Räume, keine Gartenhäuser am anderen Ende
        const x0 = Math.min(...pts.map((p) => p[0])) - 6, x1 = Math.max(...pts.map((p) => p[0])) + 6, y0 = Math.min(...pts.map((p) => p[1])) - 6, y1 = Math.max(...pts.map((p) => p[1])) + 6;
        g.rows.forEach((row, j) => { const y = g.y0 + j * g.step; if (y < y0 || y > y1) return; for (let i = 0; i < row.length; i++) { const x = g.x0 + i * g.step; if (row[i] === '1' && x > x0 && x < x1) pts.push([x, y]); } });
      }
      const xs = pts.map((p) => p[0]), ys = pts.map((p) => p[1]);
      const a = Math.min(...xs), b = Math.max(...xs), c = Math.min(...ys), d = Math.max(...ys);
      view = { x: (a + b) / 2, y: (c + d) / 2, s: Math.min((W() - 60) / (b - a + 1), (H() - 70) / (d - c + 1), 60) };
    }

    function cells(g) {
      let p = '';
      const s = g.step * view.s;
      g.rows.forEach((row, j) => {
        for (let i = 0; i < row.length;) {
          if (row[i] !== '1') { i++; continue; }
          let k = i; while (row[k] === '1') k++;
          p += `M${(X(g.x0 + i * g.step) - s / 2).toFixed(1)} ${(Y(g.y0 + j * g.step) - s / 2).toFixed(1)}h${((k - i) * s).toFixed(1)}v${(s + 0.4).toFixed(1)}h${(-(k - i) * s).toFixed(1)}z`;
          i = k;
        }
      });
      return el('path', { d: p, class: 'house' });
    }

    function room(r) {
      const b = r.box, w = (b.left + b.right) * view.s, d = (b.back - b.front) * view.s, x = X(0) - b.left * view.s, y = Y(0) - b.back * view.s;
      const sel = st.sel === r.id;
      const g = el('g', { transform: `rotate(${-(b.turn || 0)} ${X(0)} ${Y(0)})`, class: `room${r.main ? ' main' : ''}${sel ? ' sel' : ''}`, 'data-id': r.id });
      g.append(el('rect', { x, y, width: w, height: d, class: 'body', 'data-room': r.id }));
      // Beschriftung: bei schmalen Räumen hochkant
      const upright = w < 74 && d > w, size = Math.min(13, Math.max(9, Math.min(w, d) / 4)), cx = x + w / 2, cy = y + d / 2;
      if (Math.min(w, d) > 20) g.append(el('g', { class: 'label', transform: upright ? `rotate(-90 ${cx} ${cy})` : null },
        el('text', { x: cx, y: cy - 1, 'font-size': size }, document.createTextNode(r.name)),
        Math.min(w, d) > 40 ? el('text', { x: cx, y: cy + size, 'font-size': size * 0.85, class: 'sub' }, document.createTextNode(`${n1(b.left + b.right)} × ${n1(b.back - b.front)} m`)) : null));
      // Kanten zum Ziehen
      const lines = { left: [x, y, x, y + d], right: [x + w, y, x + w, y + d], front: [x, y + d, x + w, y + d], back: [x, y, x + w, y] };
      for (const [i, side] of SIDES.entries()) {
        if (r.fixed && r.fixed.includes(side)) continue;
        const [x0, y0, x1, y1] = lines[side];
        g.append(el('line', { x1: x0, y1: y0, x2: x1, y2: y1, class: `edge ${i < 2 ? 'ew' : 'ns'}`, 'data-room': r.id, 'data-side': i }));
        if (sel) g.append(el('rect', { x: (x0 + x1) / 2 - 5, y: (y0 + y1) / 2 - 5, width: 10, height: 10, rx: 3, class: `grip ${i < 2 ? 'ew' : 'ns'}`, 'data-room': r.id, 'data-side': i }));
      }
      return g;
    }

    function link(l) {
      const key = `l:${l.a}|${l.b}`, p = l.pts;
      if (!p || (drag && drag.id && (l.a === drag.id || l.b === drag.id))) return null;
      const pt = [0, 2, 4, 6].map((i) => [X(p[i]), Y(p[i + 1])]);
      const g = el('g', { class: `link ${l.kind}${st.sel === key ? ' sel' : ''}`, 'data-link': key });
      // Etwas dicker als die Wand, sonst trifft man sie nicht
      const mid = [(pt[0][0] + pt[1][0] + pt[2][0] + pt[3][0]) / 4, (pt[0][1] + pt[1][1] + pt[2][1] + pt[3][1]) / 4];
      const a = [(pt[0][0] + pt[3][0]) / 2, (pt[0][1] + pt[3][1]) / 2], b = [(pt[1][0] + pt[2][0]) / 2, (pt[1][1] + pt[2][1]) / 2];
      g.append(el('polygon', { points: pt.map((q) => q.join()).join(' '), class: 'gap' }), el('line', { x1: a[0], y1: a[1], x2: b[0], y2: b[1], class: 'bar' }), el('line', { x1: a[0], y1: a[1], x2: b[0], y2: b[1], class: 'hit' }));
      if (l.kind === 'tuer') {
        // Türblatt, angelehnt
        const [h0, h1] = l.hingeRight ? [b, a] : [a, b], dx = h1[0] - h0[0], dy = h1[1] - h0[1], c = Math.cos(-0.9), s = Math.sin(-0.9);
        g.append(el('line', { x1: h0[0], y1: h0[1], x2: h0[0] + dx * c - dy * s, y2: h0[1] + dx * s + dy * c, class: 'leaf' }));
      }
      g.append(el('circle', { cx: mid[0], cy: mid[1], r: 5, class: 'dot' }));
      return g;
    }

    function render() {
      if (!st || !view) return;
      const kids = [];
      if (st.grid) kids.push(cells(st.grid));
      for (const r of [...st.rooms].sort((a, b) => (a.id === st.sel) - (b.id === st.sel))) kids.push(room(r));
      if (st.stairs) { const [x0, x1, y0, y1] = st.stairs; kids.push(el('g', { class: 'stairs' }, el('rect', { x: X(x0), y: Y(y1), width: (x1 - x0) * view.s, height: (y1 - y0) * view.s }), (x1 - x0) * view.s > 42 ? el('text', { x: X((x0 + x1) / 2), y: Y((y0 + y1) / 2) + 4 }, document.createTextNode('Treppe')) : null)); }
      for (const w of st.windows || []) kids.push(el('line', { x1: X(w[0]), y1: Y(w[1]), x2: X(w[2]), y2: Y(w[3]), class: 'window' }));
      for (const l of st.links || []) { const g = link(l); if (g) kids.push(g); }
      if (st.door) kids.push(el('g', { class: 'front' }, el('line', { x1: X(-st.door / 2), y1: Y(0), x2: X(st.door / 2), y2: Y(0) }), el('text', { x: X(0), y: Y(0) + 18 }, document.createTextNode('Haustür'))));
      if (drag && drag.box) { const b = drag.box, q = corners(b).map(([x, y]) => `${X(x)},${Y(y)}`).join(' '); kids.push(el('polygon', { points: q, class: 'new' })); }
      // Maßstab
      kids.push(el('g', { class: 'scale' }, el('line', { x1: 16, y1: H() - 14, x2: 16 + 5 * view.s, y2: H() - 14 }), el('text', { x: 20 + 5 * view.s, y: H() - 10 }, document.createTextNode('5 m'))));
      svg.replaceChildren(...kids);
    }

    function draw(state, key) {
      st = state;
      if (!view || key !== fitKey) { fitKey = key; if (W() > 50) fit(); }
      if (!drag) render();
    }

    // ---------------------------------------------------------------- Maus

    svg.addEventListener('contextmenu', (e) => e.preventDefault());
    svg.addEventListener('wheel', (e) => {
      e.preventDefault(); if (!view) return;
      const p = at(e), f = Math.exp(-e.deltaY * 0.0012);
      const s = Math.min(160, Math.max(4, view.s * f));
      view.x = p[0] - ((p[0] - view.x) * view.s) / s; view.y = p[1] - ((p[1] - view.y) * view.s) / s; view.s = s;
      render();
    }, { passive: false });

    svg.addEventListener('pointerdown', (e) => {
      if (!st || !view || drag) return;
      const p = at(e), t = e.target;
      if (e.button !== 0) drag = { pan: true, from: [e.clientX, e.clientY], x: view.x, y: view.y };
      else {
        const lk = t.closest('[data-link]');
        if (lk) { on.select(lk.getAttribute('data-link')); return; }
        const id = t.getAttribute('data-room'), r = id && st.rooms.find((q) => q.id === id);
        if (r) {
          const side = t.hasAttribute('data-side') ? Number(t.getAttribute('data-side')) : null;
          drag = { id, side, box: null, r, start: spin(p[0], p[1], -(r.box.turn || 0)), was: { ...r.box }, moved: false };
        } else drag = { fresh: true, p, turn: nearestTurn(p), box: null };
      }
      svg.setPointerCapture(e.pointerId);
    });

    /** Neue Räume bekommen die Richtung des Raums, neben dem sie aufgezogen werden. */
    function nearestTurn(p) {
      let best = 0, d = Infinity;
      for (const r of st.rooms) {
        const q = spin(p[0], p[1], -(r.box.turn || 0)), b = r.box;
        const k = Math.hypot(Math.max(-b.left - q[0], q[0] - b.right, 0), Math.max(b.front - q[1], q[1] - b.back, 0));
        if (k < d) { d = k; best = b.turn || 0; }
      }
      return best;
    }

    const round = (v) => Math.round(v * 20) / 20;
    svg.addEventListener('pointermove', (e) => {
      if (!drag) return;
      if (drag.pan) { view.x = drag.x - (e.clientX - drag.from[0]) / view.s; view.y = drag.y + (e.clientY - drag.from[1]) / view.s; render(); return; }
      const p = at(e);
      if (drag.fresh) {
        const a = spin(drag.p[0], drag.p[1], -drag.turn), b = spin(p[0], p[1], -drag.turn);
        drag.box = { left: -round(Math.min(a[0], b[0])), right: round(Math.max(a[0], b[0])), front: round(Math.min(a[1], b[1])), back: round(Math.max(a[1], b[1])), turn: drag.turn };
        render(); return;
      }
      const q = spin(p[0], p[1], -(drag.was.turn || 0)), dx = q[0] - drag.start[0], dy = q[1] - drag.start[1], b = drag.r.box, w = drag.was;
      if (!drag.moved && Math.hypot(dx, dy) * view.s < 4) return;
      drag.moved = true;
      const limit = drag.r.limit || {};      // so weit muss der Raum mindestens reichen (Haustür, Treppe)
      if (drag.side === 0) b.left = Math.max(limit.left ?? -Infinity, 1 - b.right, round(w.left - dx));
      else if (drag.side === 1) b.right = Math.max(limit.right ?? -Infinity, 1 - b.left, round(w.right + dx));
      else if (drag.side === 2) b.front = Math.min(limit.front ?? Infinity, b.back - 1, round(w.front + dy));
      else if (drag.side === 3) b.back = Math.max(limit.back ?? -Infinity, b.front + 1, round(w.back + dy));
      else if (!drag.r.main) { const mx = round(dx), my = round(dy); b.left = w.left - mx; b.right = w.right + mx; b.front = w.front + my; b.back = w.back + my; }
      render();
    });

    const end = (e) => {
      if (!drag) return;
      const d = drag; drag = null;
      if (svg.hasPointerCapture(e.pointerId)) svg.releasePointerCapture(e.pointerId);
      if (d.pan) return;
      if (d.fresh) {
        if (d.box && area(d.box) > 1.5 && d.box.left + d.box.right >= 0.9 && d.box.back - d.box.front >= 0.9) on.draw(d.box); else on.select(null);
      } else if (d.moved && !(d.r.main && d.side === null)) on.change(d.id, d.side === null ? [] : [d.side], d.was);
      else on.select(d.id);
      render();
    };
    svg.addEventListener('pointerup', end);
    svg.addEventListener('pointercancel', (e) => { if (drag && drag.was) Object.assign(drag.r.box, drag.was); drag = null; render(); });
    new ResizeObserver(() => { if (st && W() > 50) { fit(); render(); } }).observe(svg);

    return { el: svg, draw, refit: () => { fitKey = null; } };
  }

  return { create, area, spin };
})();
