'use strict';
/* Vehicle Studio: Tuning-Menü – Teile benennen, sortieren, entfernen und eigene Teile einbauen. */
window.VehicleTuning = (() => {
  const { h, call, toast, modal } = UI;
  const shown = new Map();   // Fahrzeug -> Name des Teils, das am Auto gezeigt wird
  const BONES = { chassis: 'Karosserie', boot: 'Kofferraumklappe', bonnet: 'Motorhaube', bumper_f: 'Stoßstange vorne', bumper_r: 'Stoßstange hinten', door_dside_f: 'Fahrertür', door_pside_f: 'Beifahrertür', steeringwheel: 'Lenkrad' };
  const HIDE = [['bumper_f', 'Stoßstange vorne'], ['bumper_r', 'Stoßstange hinten'], ['bonnet', 'Motorhaube'], ['boot', 'Kofferraumklappe'], ['exhaust', 'Auspuff'], ['wing_lf', 'Kotflügel links'], ['wing_rf', 'Kotflügel rechts'], ['windscreen', 'Frontscheibe'],
    ...'abcdefghijklmnopqrstuvwxyz'.split('').map((c) => [`misc_${c}`, `Anbauteil ${c.toUpperCase()}`])];
  const title = (i) => i.label || (i.key && !/^(GT_|MNU_|null)/i.test(i.key) ? i.key : i.name);

  /** Auswahl der Originalteile, die verschwinden, wenn das neue Teil dran ist */
  function hideBox(bones, on, changed) {
    const have = HIDE.filter(([b]) => bones.some((x) => x.name.toLowerCase() === b));
    if (!have.length) return null;
    return h('details', { open: on.size > 0 || null }, h('summary', 'Originalteile dabei ausblenden'), h('p.muted.small', 'Zum Beispiel die alte Stoßstange, wenn deine eigene sie ersetzt.'),
      h('div.row.gap-s.wrap', have.map(([b, l]) => h('label.check.small', h('input', { type: 'checkbox', checked: on.has(b) || null, onchange: (e) => { if (e.target.checked) on.add(b); else on.delete(b); changed && changed(); } }), ` ${l}`))));
  }
  const kindSelect = (kinds, value, onchange) => h('select', { onchange: (e) => onchange(e.target.value) }, kinds.map((k) => h('option', { value: k.type, selected: k.type === value || null }, k.label)));

  async function view(v, ctx) {
    if (!v) return h('p', 'Fahrzeug nicht gefunden.');
    const wrap = h('div', h('div.content-head', h('div.title-block', h('h1', '🔧 Tuning-Menü'), h('div.subtitle', `${v.displayName} · `, h('code', v.model)))));
    if (!v.hasMeta) {
      wrap.append(h('div.notice.warn', h('b', 'Replace-Fahrzeug: '), 'Das Tuning-Menü steht in den Meta-Dateien, und die kommen bei einem Replace von GTA. Wandle das Auto zuerst in ein Addon um. ',
        h('button.btn.small', { onclick: () => ctx.convert(v) }, '🔁 In Addon umwandeln')));
      return wrap;
    }
    const [info, undo] = await Promise.all([call('tuning:list', { model: v.model }, { quiet: true }), call('live:undoInfo', {}, { quiet: true })]);
    if (!info) { wrap.append(h('div.notice.warn', 'Das Tuning-Menü konnte nicht gelesen werden.')); return wrap; }
    const all = info.groups.flatMap((g) => g.items), place = ctx.place(v), bones = info.modelInfo.bones;
    place.info = info;
    let sel = all.find((i) => i.name === shown.get(v.model)) || all.find((i) => i.file) || null;
    const done = async (text) => { if (text) toast(text, 'ok', 6000); await ctx.changed(); };

    // ---- 3D: Auto mit dem gewählten Teil, oder der Platzier-Editor für neue Teile
    const spec = ctx.carSpec(v);
    if (place.parts.length) {
      const hide = [...new Set(place.parts.flatMap((p) => p.off || []))];
      wrap.append(ctx.placeViewer(v, { ...spec, main: { ...spec.main, hide } }, place));
    } else if (sel && sel.file) {
      spec.main = { ...spec.main, hide: sel.off.map((b) => b.toLowerCase()) };
      spec.overlay = { file: sel.hiFile || sel.file, ytds: [...v.ytds, ...(sel.ytd ? [sel.ytd] : [])], attach: v.file, bone: sel.bone || 'chassis' };
      wrap.append(ctx.viewerPanel(spec));
    } else wrap.append(ctx.viewerPanel(spec));

    // ---- Eigene Teile
    const box = h('div.section', h('div.section-head', h('h3', 'Eigenes Teil einbauen'), h('span.spacer'), h('button.btn.small', { onclick: () => ctx.pick(v, info, place) }, '➕ Teil hinzufügen')));
    if (!place.parts.length) box.append(h('p.muted', 'Nimm eine .yft oder .ydr, ein Teil aus dem Paket oder ein GTA-Objekt, setz es im 3D-Bild an die richtige Stelle und gib ihm einen Namen. Danach kann man es in jeder Tuning-Werkstatt kaufen.'));
    else {
      for (const p of place.parts) {
        if (p.type) continue;
        const from = all.find((i) => i.name === p.name);   // Teil aus dem Paket: dieselbe Art vorschlagen
        p.type = from && info.kinds.some((k) => k.type === from.type) ? from.type : guess(p.name); p.label = from && from.label ? from.label : ''; p.off = from ? [...from.off] : [];
        p.bone = bestBone(info, p.type);
      }
      place.rowExtra = () => null;
      place.rowForm = (p) => {
        const off = new Set(p.off), have = Object.keys(BONES).filter((b) => bones.some((x) => x.name.toLowerCase() === b));
        const boneSel = h('select', { onchange: (e) => { p.bone = e.target.value; } }, have.map((b) => h('option', { value: b, selected: b === p.bone || null }, BONES[b])));
        return h('div.tuning-form',
          h('label', 'Name im Menü', h('input', { type: 'text', maxlength: 60, value: p.label || '', placeholder: 'z. B. Großer Heckflügel', oninput: (e) => { p.label = e.target.value; } })),
          h('label', 'Wo im Menü', kindSelect(info.kinds, p.type, (t) => { p.type = t; p.bone = bestBone(info, t); boneSel.value = p.bone; })),
          h('label', 'Bewegt sich mit', boneSel),
          hideBox(bones, off, () => { p.off = [...off]; ctx.render(); }));
      };
      box.append(h('div.row.gap-s.wrap', { style: { marginTop: '8px' } }, h('button.btn.primary', { onclick: add }, `🔧 ${place.parts.length === 1 ? 'Teil' : `${place.parts.length} Teile`} ins Tuning-Menü einbauen`),
        h('button.btn', { onclick: () => { place.parts = []; place.sel = null; ctx.render(); } }, 'Verwerfen')));
      if (!info.kit) box.append(h('p.muted.small', 'Dieses Auto hat noch kein eigenes Tuning-Menü. Es wird jetzt angelegt, Motor, Bremsen, Getriebe, Panzerung und Fahrwerk bleiben dabei kaufbar.'));
      setTimeout(() => ctx.renderList(v, place), 0);
    }
    wrap.append(box);

    async function add() {
      const bad = place.parts.find((p) => !(p.label || '').trim());
      if (bad) { place.sel = bad.id; ctx.renderList(v, place); toast(`Gib „${bad.name}“ noch einen Namen fürs Menü.`, 'warn'); const f = document.querySelector('.tuning-form input[type=text]'); if (f) f.focus(); return; }
      const r = await call('tuning:add', { model: v.model, parts: place.parts.map((p) => ({ file: p.file, ytds: (p.ytds || []).filter((y) => !v.ytds.includes(y)), pos: p.pos, rot: p.rot, type: p.type, label: p.label.trim(), bone: p.bone, off: p.off })) }, { busyText: 'Teile werden gebaut …' });
      if (!r) return;
      place.parts = []; place.undo = []; place.redo = []; place.sel = null;
      for (const w of r.warnings) toast(w, 'warn', 9000);
      shown.set(v.model, r.added[0]);
      await done(`✓ ${r.added.length === 1 ? 'Das Teil steht' : `${r.added.length} Teile stehen`} jetzt im Tuning-Menü.`);
    }

    // ---- Vorhandene Einträge
    if (info.shared.length) wrap.append(h('div.notice.info', `Dieses Tuning-Menü teilen sich mehrere Autos. Änderungen gelten auch für: ${info.shared.join(', ')}`));
    const undoBtn = undo && undo.count ? h('button.btn.small', { title: 'Stellt den Stand vor der letzten Änderung wieder her', onclick: async () => { const r = await call('live:undo', { keys: [v.model] }, { busyText: 'Wird zurückgenommen …' }); if (r) await done(`↩ Zurückgenommen: ${r.label || 'letzte Änderung'}`); } }, '↩ Letzten Schritt zurücknehmen') : null;
    const list = h('div.section', h('div.section-head', h('h3', `Im Menü (${all.length})`), h('span.spacer'), undoBtn));
    if (!all.length) list.append(h('p.muted', info.kit ? 'Im Tuning-Menü stehen noch keine Teile.' : 'Dieses Auto hat nur die normalen Werkstatt-Teile (Motor, Bremsen …).'));
    else list.append(h('p.muted.small', 'Klick auf ein Teil zeigt es am Auto. Mit den Pfeilen änderst du die Reihenfolge im Spiel. Schon gespeicherte Autos merken sich die Nummer des Teils: Nach dem Sortieren oder Löschen können sie ein anderes Teil tragen.'));
    for (const g of info.groups) {
      list.append(h('div.tuning-group', h('h4', `${g.label} (${g.items.length})`), h('div.list', g.items.map((i, n) => {
        const stop = (fn) => (e) => { e.stopPropagation(); fn(); };
        return h(`div.list-row.clickable${sel && sel.name === i.name && !place.parts.length ? '.active' : ''}`, { onclick: () => { shown.set(v.model, i.name); ctx.render(); } },
          h('span.muted.tuning-no', String(n + 1)),
          h('div.grow', h('div.name', title(i)), h('div.muted.small', `${i.name}${i.file ? '' : ' · Modell fehlt im Paket'}${i.off.length ? ` · blendet aus: ${i.off.join(', ')}` : ''}`)),
          h('button.btn.small', { title: 'Weiter nach oben', disabled: n === 0 || null, onclick: stop(() => move(i, -1)) }, '↑'), h('button.btn.small', { title: 'Weiter nach unten', disabled: n === g.items.length - 1 || null, onclick: stop(() => move(i, 1)) }, '↓'),
          h('button.btn.small', { onclick: stop(() => edit(i)) }, '✏ Ändern'), h('button.btn.small.danger', { title: 'Aus dem Menü entfernen', onclick: stop(() => remove(i)) }, '🗑'));
      }))));
    }
    wrap.append(list);

    async function move(i, dir) { if (await call('tuning:move', { model: v.model, index: i.index, name: i.name, dir }, { quiet: true })) { shown.set(v.model, i.name); await done(); } }
    async function remove(i) {
      if (!await UI.confirm('Teil entfernen?', `„${title(i)}“ verschwindet aus dem Tuning-Menü, das Modell ${i.name}.yft wird gelöscht. Vorher wird eine Sicherung angelegt.`, 'Entfernen', { danger: true })) return;
      if (await call('tuning:remove', { model: v.model, index: i.index, name: i.name, linked: i.linked }, { busyText: 'Wird entfernt …' })) await done('Teil entfernt.');
    }
    function edit(i) {
      let type = i.type; const off = new Set(i.off.map((b) => b.toLowerCase())), before = [...off].sort().join();
      const name = h('input', { type: 'text', maxlength: 60, value: i.label || '', placeholder: 'Name, wie er im Spiel steht' }), known = info.kinds.some((k) => k.type === type);
      modal({
        title: `${title(i)} ändern`,
        body: h('div', h('div.field', h('label', 'Name im Menü'), name), known ? h('div.field', h('label', 'Wo im Menü'), kindSelect(info.kinds, type, (t) => { type = t; })) : null, hideBox(bones, off)),
        buttons: [{ label: 'Abbrechen' }, { label: 'Speichern', primary: true, onClick: async () => {
          const label = name.value.trim();
          if (!label && i.label) { toast('Bitte einen Namen eingeben.', 'warn'); return true; }
          const r = await call('tuning:set', { model: v.model, index: i.index, name: i.name, label: label && label !== i.label ? label : null, type: type !== i.type ? type : null, off: [...off].sort().join() !== before ? [...off, ...i.off.filter((b) => !HIDE.some(([x]) => x === b.toLowerCase()))].filter((b, k, a) => a.indexOf(b) === k) : null });
          if (!r) return true;
          shown.set(v.model, i.name); await done('Gespeichert.'); return false;
        } }],
      });
      name.focus();
    }
    return wrap;
  }

  const guess = (n) => { const m = [[/spoil|wing/i, 'VMT_SPOILER'], [/bumf|fbump|splitter|bumper_f/i, 'VMT_BUMPER_F'], [/bumr|rbump|diffus|bumper_r|bum_r/i, 'VMT_BUMPER_R'], [/skirt/i, 'VMT_SKIRT'], [/exh/i, 'VMT_EXHAUST'], [/grill/i, 'VMT_GRILL'], [/bonnet|hood/i, 'VMT_BONNET'], [/cage/i, 'VMT_CHASSIS'], [/trunk|boot/i, 'VMT_TRUNK']].find(([r]) => r.test(n)); return m ? m[1] : 'VMT_ROOF'; };
  const bestBone = (info, type) => { const k = info.kinds.find((x) => x.type === type); return (k && k.bones.find((b) => info.modelInfo.bones.some((x) => x.name.toLowerCase() === b))) || 'chassis'; };

  return { view };
})();
