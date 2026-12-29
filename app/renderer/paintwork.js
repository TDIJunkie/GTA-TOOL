'use strict';
/* Vehicle Studio: Lackierbar machen – Flächen ohne Lackfarbe finden, in 3D zeigen und auf echten GTA-Lack umstellen. */
window.VehiclePaint = (() => {
  const { h, call, toast } = UI;
  const V = () => window.Viewer3D;
  const ST = new Map();   // Fahrzeug -> { info, on: Map(Fläche -> Farbnummer), detail, keep, withParts }
  const reset = () => ST.clear();
  const layerOf = (a) => (a.layer === 2 ? 2 : 1);
  /** Muster, die auch ohne Folie auf dem Lack bleiben (Streifen, Schriften, Zweifarben-Lack). */
  const patterns = (info) => info.areas.filter((a) => (a.kind === 'print' || a.kind === 'covered') && a.share >= 0.05);
  const pct = (x) => `${Math.max(1, Math.round(x * 100))} %`;
  const KIND = {
    paint: ['✓ nimmt die Lackfarbe an', 'ok'], print: ['nimmt die Farbe an, hat aber ein festes Muster', 'warn'], covered: ['Farbe wird von der Textur verdeckt', 'warn'],
    fixed: ['feste Farbe, nicht umlackierbar', 'warn'], none: ['kein Lack', 'warn'],
  };

  async function view(v, ctx) {
    if (!v) return h('p', 'Fahrzeug nicht gefunden.');
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', '🎨 Lackierbar machen'), h('div.subtitle', `${v.displayName} · `, h('code', v.model)))));
    let st = ST.get(v.model);
    if (!st) {
      const info = await call('paintwork:info', { model: v.model, ytds: v.ytds }, { busyText: 'Lack wird geprüft …' });
      if (!info) return wrap;
      ST.set(v.model, st = { info, on: new Map(info.areas.filter((a) => a.suggest).map((a) => [a.key, layerOf(a)])), detail: info.detail, keep: info.canKeep, withParts: true });
    }
    const { info } = st, undo = await call('live:undoInfo', {}, { quiet: true });
    const share = info.painted < 0.01 ? 'nichts' : pct(info.painted);
    wrap.append(info.state === 'ok'
      ? h('div.notice.ok', h('b', '✓ Dieses Auto ist lackierbar. '), `${share} der Karosserie nehmen im Spiel die Lackfarbe an. Du musst hier nichts tun. `,
        patterns(info).length ? 'Auf dem Lack liegt aber ein festes Muster (Streifen, Schrift oder Zweifarben-Lack). Soll es weg, wähle die Fläche unten aus. ' : '',
        ['sign', 'tuning'].includes(info.livery) ? 'Ohne Folie fahren und die Start-Folie wählen kannst du unter „Folierungen“.' : '')
      : h('div.notice.info', h('b', info.state === 'none' ? 'Dieses Auto hat keinen richtigen Lack. ' : 'Dieses Auto ist nur zum Teil lackierbar. '),
        `Von der Karosserie ${info.painted < 0.01 ? 'nimmt nichts' : `nehmen nur ${share}`} im Spiel die Lackfarbe an. Das Tool stellt die ausgewählten Flächen auf echten GTA-Lack um. Danach kannst du das Auto in der Werkstatt oder per Script in jeder Farbe lackieren.`));

    // Lack ohne auswählbare Folie zeigen, sonst sieht man ihn nicht
    const spec = ctx.carSpec(v), el = ctx.viewerPanel({ ...spec, main: { ...spec.main, areas: true, ...(['sign', 'tuning'].includes(info.livery) ? { livery: '-' } : {}) } });
    const panel = h('div.section');
    wrap.append(h('div.logo-work', el, panel));
    const show = (flash) => V() && V().setAreas(new Set(st.on.keys()), flash || null);
    const toggle = (key) => { if (st.on.has(key)) st.on.delete(key); else st.on.set(key, layerOf(info.areas.find((a) => a.key === key))); show(); draw(); };
    const parts = v.parts.filter((p) => !p.encrypted && p.file).map((p) => p.file);

    const pick = (_p, gta) => {
      const a = gta && info.areas.find((x) => x.key === gta.area);
      if (!a) { toast('Diese Stelle gehört nicht zur Karosserie (Glas, Licht, Reifen, Innenraum) oder ist sehr klein.', 'info', 5000); return; }
      if (a.kind === 'paint') { toast('Diese Fläche nimmt die Lackfarbe schon an.', 'ok'); show(a.key); return; }
      toggle(a.key);
    };
    const canKeep = () => info.canKeep && info.areas.some((a) => st.on.has(a.key) && a.design);
    const apply = async () => {
      const design = st.keep && canKeep();
      if (design && !await ctx.ensure(v)) return;
      const r = await call('paintwork:apply', { model: v.model, ytds: ctx.ytds(v), areas: [...st.on].map(([key, layer]) => ({ key, layer })), detail: st.detail, keep: design, parts: st.withParts ? parts : [] },
        { busyText: 'Auto wird lackierbar gemacht …' });
      if (!r) return;
      ST.delete(v.model);
      toast(r.lifted ? `✓ Fertig. Das bisherige Aussehen liegt jetzt auf ${r.lifted === 1 ? 'der Folie' : `den ${r.lifted} Folien`}. Die leere Folie zeigt nur den Lack.` : r.blank ? '✓ Fertig. Folie 1 = Aussehen wie bisher, Folie 2 = ohne Folie (nur Lack).' : `✓ Fertig. Das Auto nimmt jetzt die Lackfarbe an${r.parts ? `, dazu ${r.parts} Tuningteil${r.parts === 1 ? '' : 'e'}` : ''}.`, 'ok', 9000);
      for (const w of r.warnings || []) toast(w, 'warn', 10000);
      await ctx.painted(v, r.blank);
    };

    function draw() {
      const open = info.areas.filter((a) => a.kind !== 'paint'), done = info.areas.filter((a) => a.kind === 'paint');
      const row = (a) => {
        const on = st.on.has(a.key), [text, cls] = KIND[a.kind];
        return h('div.list-row', a.kind === 'paint' ? h('span', '🎨') : h('input', { type: 'checkbox', checked: on || null, onchange: () => toggle(a.key) }),
          a.thumb ? h('img.paint-thumb', { src: a.thumb }) : h('span.paint-thumb', { style: { background: a.color || '#fff' } }),
          h('div.grow', h('div.name', `${a.where} · ${pct(a.share)}`), h('div.muted.small', h(`span.paint-${cls}`, text), a.tex ? ` · ${a.tex}` : '')),
          on ? h('select', { title: 'Welche der beiden Wagenfarben soll diese Fläche bekommen?', onchange: (e) => st.on.set(a.key, Number(e.target.value)) },
            h('option', { value: 1, selected: st.on.get(a.key) === 1 || null }, 'Hauptfarbe'), h('option', { value: 2, selected: st.on.get(a.key) === 2 || null }, 'Zweitfarbe')) : null,
          h('button.btn.small', { onclick: () => show(a.key), title: 'Diese Fläche am Auto kurz aufleuchten lassen' }, '🔍 Zeigen'));
      };
      const sug = open.filter((a) => a.suggest || st.on.has(a.key)), rest = open.filter((a) => !sug.includes(a));
      const check = (key, title, text) => h('label.check.paint-opt', h('input', { type: 'checkbox', checked: st[key] || null, onchange: (e) => { st[key] = e.target.checked; } }), h('span', h('b', ` ${title}`), h('div.muted.small', text)));
      panel.replaceChildren(...[
        h('p.muted', 'Ausgewählte Flächen siehst du im 3D-Bild schon im neuen Lack. Unten im Bild wechselst du die Farbe. Klick direkt auf das Auto, um eine Fläche an- oder abzuwählen.'),
        sug.length ? h('div.list', sug.map(row)) : info.state === 'ok' ? null : h('p.muted', 'Keine passende Fläche gefunden. Klick im 3D-Bild auf die Karosserie oder wähle unten selbst aus.'),
        rest.length ? h('details', { open: st.more || null, ontoggle: (e) => { st.more = e.target.open; } }, h('summary', `Weitere Flächen ohne Lack (${rest.length}) – meist Kunststoff und Kleinteile`), h('div.list', rest.map(row))) : null,
        done.length ? h('details', { open: st.fine || null, ontoggle: (e) => { st.fine = e.target.open; } }, h('summary', `Schon lackierbar (${done.length})`), h('div.list', done.map(row))) : null,
        !canKeep() ? null : info.livery !== 'sign' ? check('keep', 'Bisheriges Aussehen als Folie behalten', 'Folie 1 = Aussehen wie jetzt, Folie 2 = ohne Folie. Im Spiel wechselst du zwischen beiden.')
          : check('keep', 'Bisheriges Aussehen auf die vorhandenen Folien übertragen', 'Die Folien sehen aus wie bisher. Dazu kommt eine leere Folie, die nur den Lack zeigt.'),
        !info.canKeep && open.some((a) => st.on.has(a.key) && a.design) ? h('p.muted.small', 'Dieses Auto hat Folien als Tuningteile. Das bisherige Aussehen der Flächen geht beim Umstellen verloren. Du kannst den Schritt danach zurücknehmen.') : null,
        open.some((a) => st.on.has(a.key) && a.thumb) ? check('detail', 'Fugen und Schatten der Textur im Lack behalten', 'Aus, wenn Schriften oder Logos auf der Textur sind, sonst scheinen sie grau durch.') : null,
        parts.length && st.on.size ? check('withParts', 'Auch Tuningteile umstellen', 'Stoßstangen, Hauben und andere Teile mit derselben Fläche.') : null,
        h('div.row.gap-s.wrap', { style: { marginTop: '12px' } },
          open.length ? h('button.btn.primary', { disabled: !st.on.size || null, onclick: apply }, '🎨 Lackierbar machen') : null,
          undo && undo.count ? h('button.btn', { title: 'Stellt den Stand vor der letzten Änderung wieder her', onclick: async () => {
            const r = await call('live:undo', { keys: [v.model] }, { busyText: 'Wird zurückgenommen …' });
            if (r) { toast(`↩ Zurückgenommen: ${r.label || 'letzte Änderung'}`); ST.delete(v.model); await ctx.painted(v); }
          } }, '↩ Letzten Schritt zurücknehmen') : null),
      ].filter(Boolean));
    }
    draw();
    el._afterLoad = (viewer) => { show(); viewer.pickPoint(pick); };
    return wrap;
  }
  return { view, reset, patterns, layerOf };
})();
