'use strict';
/* Vehicle Studio: Logos entfernen – Embleme und Schriftzüge finden, in 3D markieren, löschen; aufgemalte Logos glätten. */
window.VehicleLogos = (() => {
  const { h, call, toast } = UI;
  const V = () => window.Viewer3D;
  const ST = new Map();   // Fahrzeug -> { items, on:Set, parts, withParts, tool, radius, spot }
  const KEEP = new Map(); // Fahrzeug -> was nach dem Neuladen stehen bleibt (Werkzeug, Größe)
  const reset = () => { ST.clear(); KEEP.clear(); };
  const ON = '#ff4d3d', OFF = '#ffb93c';
  const floats = (b64) => { const s = atob(b64), u = new Uint8Array(s.length); for (let i = 0; i < s.length; i++) u[i] = s.charCodeAt(i); return new Float32Array(u.buffer); };
  const cm = (m) => `${Math.max(1, Math.round(m * 100))} cm`;
  const sizeOf = (i) => { const s = i.max.map((x, k) => x - i.min[k]).sort((a, b) => b - a); return `${cm(s[0])} × ${cm(s[1])}`; };
  const KIND = { auto: 'sicher erkannt', maybe: 'vielleicht ein Logo', manual: 'von dir angeklickt' };

  async function view(v, ctx) {
    if (!v) return h('p', 'Fahrzeug nicht gefunden.');
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', '🧽 Logos entfernen'), h('div.subtitle', `${v.displayName} · `, h('code', v.model)))));
    let st = ST.get(v.model);
    if (!st) {
      const r = await call('logos:find', { model: v.model }, { busyText: 'Logos werden gesucht …' });
      if (!r) return wrap;
      ST.set(v.model, st = { items: r.items, prints: r.prints || [], on: new Set(r.items.filter((i) => i.kind === 'auto').map((i) => i.id)), parts: null, withParts: true, tool: 'part', radius: 0.06, spot: null, ...KEEP.get(v.model) });
    }
    const undo = await call('live:undoInfo', {}, { quiet: true });
    wrap.append(h('div.notice.info', h('b', 'So geht’s: '), 'Das Tool sucht Embleme und Schriftzüge und markiert sie rot. Gelb = vielleicht ein Logo, bitte selbst prüfen. ',
      'Fehlt eins? Einfach im 3D-Bild draufklicken. Ist das Logo nur aufgemalt (Felge, Lenkrad, Grill), nimm „Aufgemaltes glätten“.'));
    const el = ctx.viewerPanel(ctx.carSpec(v));
    const panel = h('div.section');
    wrap.append(h('div.logo-work', el, panel));

    const marks = () => {
      if (!V()) return;
      V().setMarks(st.tool === 'part' ? st.items.map((i) => ({ mesh: i.points || (i.points = floats(i.mesh)), color: st.on.has(i.id) ? ON : OFF, faint: !st.on.has(i.id) })) : []);
      V().setPointMarkers(st.tool === 'paint' && st.spot ? [st.spot] : [], '#ff4d3d', st.radius);
    };
    const done = async (text) => { toast(text, 'ok', 7000); ST.delete(v.model); KEEP.set(v.model, { tool: st.tool, radius: st.radius }); await ctx.changed(); };

    const pick = async (p) => {
      if (st.tool === 'paint') { st.spot = p; marks(); draw(); return; }
      const r = await call('logos:pick', { model: v.model, point: p }, { quiet: true });
      if (!r) return;
      if (!r.item) {
        toast('Das ist kein eigenes kleines Teil, sondern gehört zu einer großen Fläche. Ist das Logo aufgemalt? Dann nimm „Aufgemaltes glätten“.', 'warn', 8000);
        return;
      }
      // Klick auf ein schon gefundenes Logo schaltet es um
      const near = st.items.find((i) => i.tag === r.item.tag && i.min.every((x, k) => r.item.center && Math.max(x, r.item.min[k]) <= Math.min(i.max[k], r.item.max[k]) + 0.002));
      const it = near || r.item;
      if (!near) st.items.push(it);
      if (st.on.has(it.id)) st.on.delete(it.id); else st.on.add(it.id);
      marks(); draw();
    };

    const remove = async () => {
      const items = st.items.filter((i) => st.on.has(i.id)).map(({ points, mesh, ...i }) => i);
      const parts = st.withParts && st.parts ? st.parts : [];
      if (!items.length && !parts.length) { toast('Bitte zuerst mindestens ein Logo auswählen.', 'warn'); return; }
      const r = await call('logos:remove', { model: v.model, items, parts }, { busyText: 'Logos werden entfernt …' });
      if (r) await done(`✓ ${items.length === 1 ? 'Ein Logo' : `${items.length} Logos`} entfernt${r.parts ? ` · dazu an ${r.parts} Tuningteil${r.parts === 1 ? '' : 'en'}` : ''}.`);
    };
    const clearPrint = async (name) => {
      const r = await call('logos:clearPrint', { model: v.model, name, ytds: v.ytds }, { busyText: 'Aufdruck wird entfernt …' });
      if (r) await done(`✓ Aufdruck „${name}“ entfernt.`);
    };
    const smooth = async () => {
      if (!st.spot) { toast('Klick zuerst im 3D-Bild auf das aufgemalte Logo.', 'warn'); return; }
      const r = await call('logos:smooth', { model: v.model, point: st.spot, radius: st.radius, ytds: v.ytds }, { busyText: 'Stelle wird geglättet …' });
      if (r) await done(`✓ Geglättet: ${r.textures.join(', ')}`);
    };

    function draw() {
      const tab = (id, text) => h(`button${st.tool === id ? '.on' : ''}`, { onclick: () => { st.tool = id; marks(); draw(); } }, text);
      const body = [h('div.live-seg.logo-tabs', tab('part', '🏷 Embleme & Schriftzüge'), tab('paint', '🖌 Aufgemaltes glätten'))];
      if (st.tool === 'part') {
        const n = st.on.size, sure = st.items.filter((i) => i.kind !== 'maybe'), maybe = st.items.filter((i) => i.kind === 'maybe');
        const row = (i) => h('div.list-row', h('input', { type: 'checkbox', checked: st.on.has(i.id) || null, onchange: (e) => { if (e.target.checked) st.on.add(i.id); else st.on.delete(i.id); marks(); draw(); } }),
          h('div.grow', h('div.name', `${i.where[0].toUpperCase()}${i.where.slice(1)} · ${sizeOf(i)}`), h('div.muted.small', `${KIND[i.kind]}${i.name ? ` · ${i.name}` : ''}`)),
          h('button.btn.small', { onclick: () => V() && V().lookAt(i.center), title: 'Kamera auf dieses Logo richten' }, '🔍 Zeigen'));
        body.push(st.items.length ? null : h('p.muted', 'Keine Logos gefunden. Klick im 3D-Bild auf ein Emblem, um es selbst auszuwählen.'),
          sure.length ? h('div.list', sure.map(row)) : null,
          maybe.length ? h('details', { open: !sure.length || maybe.some((i) => st.on.has(i.id)) || null }, h('summary', `Vielleicht auch Logos (${maybe.length}) – bitte prüfen`), h('div.list', maybe.map(row))) : null,
          st.parts && st.parts.length ? h('label.check', h('input', { type: 'checkbox', checked: st.withParts || null, onchange: (e) => { st.withParts = e.target.checked; draw(); } }), ` Auch an Tuningteilen entfernen (${st.parts.length} Teile mit Logos, z. B. Stoßstangen und Hauben)`) : null,
          st.prints.length ? h('div.logo-print', h('b', 'Fester Aufdruck auf dem Lack'), h('p.muted.small', 'Schriftzüge und Bilder, die fest auf dem Lack liegen (keine auswählbare Folie). Einzelne Stellen löschst du mit „Aufgemaltes glätten“.'),
            st.prints.map((p) => h('div.list-row', h('div.grow', h('div.name', p.name)), h('button.btn.small', { onclick: () => clearPrint(p.name) }, 'Ganz entfernen')))) : null,
          h('div.row.gap-s.wrap', { style: { marginTop: '12px' } },
            h('button.btn.primary', { disabled: !n && !(st.withParts && st.parts && st.parts.length) || null, onclick: remove }, `🧽 ${n === 1 ? 'Ein Logo' : `${n} Logos`} entfernen`), undoBtn()));
      } else {
        const val = h('span.mono', cm(st.radius));
        const inp = h('input', { type: 'range', min: 1, max: 100, step: 1, value: st.radius * 100, oninput: (e) => { st.radius = Number(e.target.value) / 100; val.textContent = cm(st.radius); marks(); } });
        body.push(h('p.muted', 'Klick im 3D-Bild auf das Logo und stell die Kugel so groß ein, dass sie es ganz abdeckt. Die Stelle wird dann mit den Farben vom Rand gefüllt. Bei Felgen ändert sich das an allen Rädern.'),
          h('div.row.gap-s', h('span', 'Größe'), inp, val),
          h('div.row.gap-s.wrap', { style: { marginTop: '12px' } }, h('button.btn.primary', { disabled: !st.spot || null, onclick: smooth }, '🖌 Stelle glätten'), undoBtn()));
      }
      panel.replaceChildren(...body.filter(Boolean));
    }
    const undoBtn = () => (undo && undo.count ? h('button.btn', { onclick: async () => {
      const r = await call('live:undo', { keys: [v.model] }, { busyText: 'Wird zurückgenommen …' });
      if (r) await done(`↩ Zurückgenommen: ${r.label || 'letzte Änderung'}`);
    }, title: 'Stellt den Stand vor der letzten Änderung wieder her' }, '↩ Letzten Schritt zurücknehmen') : null);
    draw();
    el._afterLoad = (viewer) => { marks(); viewer.pickPoint(pick); };

    if (st.parts === null) {
      const files = v.parts.filter((p) => !p.encrypted && p.file).map((p) => p.file);
      if (!files.length) st.parts = [];
      else call('logos:parts', { files }, { quiet: true }).then((r) => { st.parts = r ? r.files : []; if (panel.isConnected) draw(); });
    }
    return wrap;
  }
  return { view, reset };
})();
