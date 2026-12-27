'use strict';
/* Vehicle Studio: Blaulicht – Muster bauen, Licht für Licht einstellen, blinkende Vorschau. */
window.VehicleSirens = (() => {
  const { h, call, toast } = UI;
  const V = () => window.Viewer3D;
  const clone = (o) => JSON.parse(JSON.stringify(o));
  const BLUE = '#0a0aff', RED = '#ff0a0a', WHITE = '#ffffff', AMBER = '#ff8c00', GREEN = '#00ff28';
  const COLORS = [
    ['blue', 'Blau', BLUE, BLUE], ['blue_white', 'Blau / Weiß', BLUE, WHITE], ['blue_red', 'Rot / Blau (USA)', RED, BLUE], ['red', 'Rot', RED, RED],
    ['red_white', 'Rot / Weiß', RED, WHITE], ['amber', 'Gelb (Warnlicht)', AMBER, AMBER], ['amber_white', 'Gelb / Weiß', AMBER, WHITE], ['green', 'Grün', GREEN, GREEN], ['white', 'Weiß', WHITE, WHITE],
  ];
  const x4 = (s) => s.repeat(4), x2 = (s) => s.repeat(2);
  const ON = '1'.repeat(32), OFF = '0'.repeat(32);
  // [Schlüssel, Name, Takte, Gegenstück]
  const SEQ = [
    ['alt1', 'Wechsel 1', x4('10101010'), 'alt2'], ['alt2', 'Wechsel 2', x4('01010101'), 'alt1'], ['dbl1', 'Doppelblitz 1', x4('10100000'), 'dbl2'], ['dbl2', 'Doppelblitz 2', x4('00001010'), 'dbl1'],
    ['tri1', 'Dreifachblitz 1', x2('1010100000000000'), 'tri2'], ['tri2', 'Dreifachblitz 2', x2('0000000010101000'), 'tri1'], ['qua1', 'Vierfachblitz 1', x2('1010101000000000'), 'qua2'], ['qua2', 'Vierfachblitz 2', x2('0000000010101010'), 'qua1'],
    ['slo1', 'Langsam 1', x4('11110000'), 'slo2'], ['slo2', 'Langsam 2', x4('00001111'), 'slo1'], ['on', 'Dauerlicht', ON, 'on'], ['off', 'Aus', OFF, 'off'],
  ];
  const seq = (k) => SEQ.find((s) => s[0] === k)[2];
  const other = (s) => { const e = SEQ.find((x) => x[2] === s); return e ? seq(e[3]) : s; };
  const PATTERNS = [
    ['double', 'Doppelblitz (wie LED-Balken)', 600], ['triple', 'Dreifachblitz', 600], ['quad', 'Vierfachblitz', 600], ['alternate', 'Wechselblinker (links / rechts)', 200], ['cross', 'Über Kreuz', 600],
    ['mix', 'Wilder Mix (jede Leuchte anders)', 600], ['chase', 'Lauflicht (links nach rechts)', 480], ['burst', 'Von der Mitte nach außen', 480], ['together', 'Alle gleichzeitig', 200],
    ['slow', 'Langsames Warnblinken', 240], ['steady', 'Dauerlicht', 200], ['rotate', 'Rundumlicht (drehend)', 200],
  ];
  const DIRS = [[0, 'nach vorne'], [90, 'nach links'], [180, 'nach hinten'], [270, 'nach rechts'], [45, 'vorne links'], [135, 'hinten links'], [225, 'hinten rechts'], [315, 'vorne rechts']];

  /** Wohin schaut ein Licht? Front, Heck und Seiten nach der Lage; Lichtbalken mit zwei Reihen vorne/hinten; einzelne Reihen rundum sichtbar. */
  function direction(p, all, box) {
    const [a, b] = box, mid = [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2], half = [(b[0] - a[0]) / 2 || 1, (b[1] - a[1]) / 2 || 1];
    const fy = (p[1] - mid[1]) / half[1], fx = (p[0] - mid[0]) / half[0];
    const roof = (q) => q[2] > a[2] + (b[2] - a[2]) * 0.8;
    if (!roof(p)) {
      if (fy > 0.55) return { dir: 0 };
      if (fy < -0.55) return { dir: 180 };
      if (Math.abs(fx) > 0.82) return { dir: fx < 0 ? 90 : 270 };
    }
    const row = all.filter((q) => roof(q) === roof(p) && Math.abs(q[1] - p[1]) < 0.6);
    const y0 = Math.min(...row.map((q) => q[1])), y1 = Math.max(...row.map((q) => q[1]));
    if (y1 - y0 < 0.06) return { dir: 0, round: true };
    return { dir: p[1] >= (y0 + y1) / 2 ? 0 : 180 };
  }

  /** Muster aus einer Vorlage für genau diese Punkte. points: [{number,pos}] */
  function build(points, box, colors, pattern, wigwag) {
    const c = COLORS.find((x) => x[0] === colors) || COLORS[0], p = PATTERNS.find((x) => x[0] === pattern) || PATTERNS[0];
    const all = points.map((q) => q.pos), byX = [...points].sort((a, b) => a.pos[0] - b.pos[0] || b.pos[1] - a.pos[1]), reach = Math.max(0.01, ...all.map((q) => Math.abs(q[0])));
    const ys = [...new Set(all.map((q) => q[1]))].sort((a, b) => a - b), midY = ys.length ? (ys[0] + ys[ys.length - 1]) / 2 : 0;
    const rank = (i, n, k) => Math.min(k - 1, Math.floor(i * k / Math.max(1, n)));
    const one = (k) => x4(Array.from({ length: 8 }, (_, i) => (i === k ? '1' : '0')).join(''));
    const lights = points.map((q) => {
      const left = Math.abs(q.pos[0]) > 0.02 ? q.pos[0] < 0 : q.number % 2 === 1, i = byX.indexOf(q);
      const pair = byX.filter((o) => (o.pos[0] < 0) === (q.pos[0] < 0)).sort((a, b) => Math.abs(a.pos[0]) - Math.abs(b.pos[0])).indexOf(q);
      const ab = (a, b) => seq(left ? a : b);
      const s = { double: () => ab('dbl1', 'dbl2'), triple: () => ab('tri1', 'tri2'), quad: () => ab('qua1', 'qua2'), alternate: () => ab('alt1', 'alt2'), together: () => seq('alt1'), slow: () => seq('slo1'), steady: () => ON, rotate: () => ON,
        cross: () => seq((q.pos[1] > midY || (ys.length < 2 && pair % 2 === 0)) === left ? 'dbl1' : 'dbl2'), chase: () => one(rank(i, byX.length, 8)), burst: () => one(rank(Math.abs(q.pos[0]), reach * 1.001, 6)),
        mix: () => { const k = ['dbl1', 'qua1', 'tri2', 'alt1'][pair % 4]; return left ? seq(k) : other(seq(k)); } }[p[0]]();
      return { n: q.number, color: left ? c[2] : c[3], seq: s, flashes: 1, round: false, ...direction(q.pos, all, box), rotate: p[0] === 'rotate', speed: p[0] === 'rotate' ? 3 : 0, size: 0.8, glow: 50, light: false, left };
    });
    // Umgebung beleuchten kostet Leistung: höchstens vier Lichter, je Seite das äußerste und innerste
    for (const side of [true, false]) { const l = lights.filter((x) => x.left === side).sort((a, b) => byX.findIndex((q) => q.number === a.n) - byX.findIndex((q) => q.number === b.n)); if (l.length) { const e = l[l.length - 1]; l[0].light = true; e.light = true; if (e !== l[0] && e.round) e.dir = 180; } }   // Balken: Schein nach vorne und hinten
    for (const l of lights) delete l.left;
    return { bpm: p[2], lights, ...wig(wigwag, p[2]) };
  }
  const wig = (on, bpm) => { const a = !on ? OFF : seq(bpm >= 400 ? 'slo1' : 'alt1'), b = !on ? OFF : seq(bpm >= 400 ? 'slo2' : 'alt2'); return { headL: a, headR: b, tailL: b, tailR: a }; };
  const hasWig = (s) => !!s && [s.headL, s.headR].some((x) => x && x.includes('1'));

  /** Formular aus dem, was in den Dateien steht. */
  function init(info, d0) {
    const known = info.sirenOurs && PATTERNS.some((p) => p[0] === info.pattern);
    const f = { colors: info.colors && info.colors !== '-' ? info.colors : d0.colors || 'blue', pattern: info.siren ? (known ? info.pattern : 'keep') : d0.pattern || 'double',
      table: info.siren ? clone(info.siren) : null, base: 'keep', touched: false, move: {}, sel: null, play: true, night: false, mirror: true };
    f.wigwag = info.siren ? hasWig(info.siren) : false;
    return f;
  }
  /** Hat sich das Modell geändert (Punkte neu, weg, verschoben)? Dann das Muster anpassen, Ungespeichertes behalten. */
  function sync(info, f, d0) {
    const key = JSON.stringify([(info.modelInfo ? info.modelInfo.sirens : []).map((p) => [p.name, p.pos]), info.sirenId, info.sirenName]);
    if (f.key === key) return;
    if (f.key !== undefined) { if (f.touched && isPreset(f)) { f.move = {}; rebuild(info, f); } else Object.assign(f, init(info, d0), { play: f.play, night: f.night, mirror: f.mirror, ...(info.siren ? {} : { colors: f.colors, pattern: f.pattern, wigwag: f.wigwag }) }); }
    f.key = key;
  }
  const isPreset = (f) => PATTERNS.some((p) => p[0] === f.pattern);
  const points = (info, f) => (info.modelInfo ? info.modelInfo.sirens : []).filter((p) => f.move[p.name] !== null).map((p) => ({ ...p, pos: f.move[p.name] || p.pos }));
  /** Muster passend zu den aktuellen Punkten; neu gebaut nur bei einer Vorlage. */
  function rebuild(info, f) {
    const box = (info.modelInfo || {}).box || [[-1, -2.4, 0], [1, 2.4, 1.5]];
    f.table = build(points(info, f), box, f.colors, f.pattern, f.wigwag); f.base = 'new'; f.touched = true;
  }
  const lightOf = (f, n) => f.table && f.table.lights.find((l) => l.n === n);

  /** Helligkeit eines Lichts zum Zeitpunkt t (Sekunden). */
  function shine(l, bpm, t) {
    if (!l) return 0;
    const at = (t * Math.max(1, bpm) / 60) % 32, k = Math.floor(at);
    if (l.seq[k] !== '1') return 0;
    if (l.rotate || l.flashes <= 1) return 1;
    return ((at - k) * l.flashes) % 1 < 0.6 ? 1 : 0;
  }

  /** Was an „Übernehmen“ geht. siren = null heißt: Muster bleibt genau so in der Datei. */
  function payload(info, f, on, sirenId) {
    if (!on) return { lights: false, siren: null };
    if (!f.table && (info.modelInfo || {}).sirens) rebuild(info, f);
    if (!f.touched && !(sirenId > 0 && sirenId !== info.sirenId)) return { lights: true, siren: null };
    const preset = PATTERNS.some((p) => p[0] === f.pattern) ? `${f.colors}|${f.pattern}|${f.wigwag ? 'wigwag' : '-'}` : f.pattern.startsWith('gta:') ? `-|${f.pattern}|-` : f.base === 'keep' ? '' : `-|eigen|-`;
    return { lights: true, siren: { ...f.table, base: f.base, preset } };
  }

  /** Neue Punkte bekommen automatisch das Muster der Vorlage; fremde Muster bleiben unberührt. */
  async function refit(v) {
    const info = await call('vehicle:equipInfo', { model: v.model }, { quiet: true });
    if (!info || !info.lights || !info.sirenOurs || !info.siren || !info.modelInfo) return;
    const f = init(info, {}), old = f.table, pts = info.modelInfo.sirens;
    const preset = PATTERNS.some((p) => p[0] === f.pattern);
    const keep = old.lights.find((l) => l.seq !== OFF) || {};
    if (!preset) { f.pattern = 'double'; }
    const fresh = build(pts, info.modelInfo.box, f.colors, f.pattern, f.wigwag);
    for (const l of fresh.lights) { if (keep.size) l.size = keep.size; if (keep.glow) l.glow = keep.glow; }
    let siren;
    if (preset) siren = { ...fresh, bpm: old.bpm, base: 'keep', preset: `${f.colors}|${f.pattern}|${f.wigwag ? 'wigwag' : '-'}` };
    else {
      const add = fresh.lights.filter((l) => { const o = old.lights.find((x) => x.n === l.n); return !o || o.seq === OFF; });
      if (!add.length) return;
      siren = { ...old, lights: [...old.lights.filter((l) => !add.some((x) => x.n === l.n)), ...add], base: 'keep', preset: '' };
    }
    await call('vehicle:equipApply', { model: v.model, settings: { kind: 'keep', extrasMode: 'keep', lights: true, siren } }, { quiet: true });
  }

  let library = null;
  async function gtaLibrary() { return library || (library = ((await call('vehicle:sirenLibrary', {}, { busyText: 'GTA-Muster werden gelesen …' })) || {}).patterns || null); }

  /** Werkzeuge in der 3D-Leiste + Zeichnen der Punkte. Gibt draw3d zurück. */
  function attach(vp, v, info, f, on, onSelect) {
    const play = h('button.btn.small', { onclick: () => { f.play = !f.play; draw(); } }), night = h('button.btn.small', { onclick: () => { f.night = !f.night; draw(); } });
    const look = (label, side) => h('button.btn.small', { onclick: () => V().lampView(side) }, label);
    const hint = vp.querySelector('.viewer-hint');
    if (hint) { hint.textContent = 'Licht anklicken oder verschieben'; hint.before(play, night, look('Vorne', 'front'), look('Hinten', 'rear'), look('Seite', 'side'), look('Oben', 'top')); }
    let ready = false;
    const mirrorOf = (n) => { const all = info.modelInfo.sirens, a = all.find((p) => p.name === n); return a && Math.abs(a.pos[0]) > 0.02 ? all.find((p) => p !== a && Math.abs(p.pos[0] + a.pos[0]) < 0.05 && Math.abs(p.pos[1] - a.pos[1]) < 0.05 && Math.abs(p.pos[2] - a.pos[2]) < 0.05) : null; };
    function draw() {
      play.textContent = f.play ? '⏸ Blinken anhalten' : '▶ Blinken'; night.textContent = f.night ? '☀ Tag' : '🌙 Nacht'; night.classList.toggle('primary', f.night);
      if (!ready || !vp.isConnected || !V()) return;
      const lit = on(), t = f.table || (lit ? build(points(info, f), info.modelInfo.box, f.colors, f.pattern, false) : null);
      V().lampShow({
        night: f.night, sel: f.sel ? `siren${f.sel}` : null,
        points: points(info, f).map((p) => { const l = t && t.lights.find((x) => x.n === p.number); return { name: p.name, pos: p.pos, hex: lit && l ? l.color : '#7c859c', siren: !!(lit && l), dir: l ? l.dir : 0, round: !!l && l.round && !l.rotate, spin: l && l.rotate ? Math.max(1, l.speed) : 0, size: l ? l.size : 0.8 }; }),
        tick: lit && t && f.play ? (name, s) => shine(t.lights.find((x) => `siren${x.n}` === name), t.bpm, s) : null,
        onSelect: (name) => onSelect(Number(name.replace(/\D/g, ''))),
        onDrag: (name, pos, done) => {
          f.move[name] = pos;
          const q = f.mirror && mirrorOf(name);
          if (q) { f.move[q.name] = [-pos[0], pos[1], pos[2]]; V().lampMove(q.name, f.move[q.name]); }
          if (done) { if (f.touched && f.base === 'new' && PATTERNS.some((p) => p[0] === f.pattern)) rebuild(info, f); onSelect(Number(name.replace(/\D/g, ''))); }
        },
      });
    }
    return { ready: () => { ready = true; draw(); }, draw, mirrorOf };
  }

  /** Einstellungen unter „Blaulicht einschalten“. */
  function panel(v, info, f, view) {
    const box = h('div.siren-box'), mi = info.modelInfo || { sirens: [] };
    const own = info.siren && !info.sirenOurs;
    const edit = (fn) => { if (!f.table) rebuild(info, f); fn(); f.touched = true; draw(); };
    /** Ein Licht ändern, auf Wunsch das gegenüber gleich mit. */
    const set = (n, patch, mirrored) => edit(() => {
      const apply = (k, p) => { let l = lightOf(f, k); if (!l) f.table.lights.push(l = { n: k, color: BLUE, seq: OFF, flashes: 1, dir: 0, round: false, rotate: false, speed: 0, size: 0.8, glow: 50, light: false }); Object.assign(l, p); };
      apply(n, patch);
      const q = f.mirror && mirrored !== false && view.mirrorOf(`siren${n}`);
      if (q) { const m = { ...patch }; if ('dir' in m) m.dir = (360 - m.dir) % 360; if ('seq' in m) m.seq = other(m.seq); if ('color' in m) delete m.color; if (Object.keys(m).length) apply(q.number, m); }
      if (PATTERNS.some((p) => p[0] === f.pattern) || f.pattern.startsWith('gta:')) f.pattern = f.base === 'keep' ? 'keep' : 'eigen';
    });
    const where = (p) => {
      const [a, b] = mi.box || [[-1, -2.4, 0], [1, 2.4, 1.5]], y = (p[1] - (a[1] + b[1]) / 2) / ((b[1] - a[1]) / 2);
      return [y > 0.6 ? 'vorne' : y < -0.6 ? 'hinten' : p[2] > a[2] + (b[2] - a[2]) * 0.75 ? 'Dach' : 'Mitte', Math.abs(p[0]) < 0.05 ? '' : p[0] < 0 ? 'links' : 'rechts'].filter(Boolean).join(' ');
    };
    const mid = (k) => { const l = (f.table ? f.table.lights : []).filter((x) => x.seq !== OFF).map((x) => x[k]).sort((a, b) => a - b); return l.length ? l[l.length >> 1] : { size: 0.8, glow: 50 }[k]; };

    function choose(k) {
      if (k === 'eigen') return;
      if (k === 'gta') { gtaLibrary().then((l) => { if (l) draw(); }); return; }
      if (k === 'keep') { f.table = clone(info.siren); f.base = 'keep'; f.touched = false; f.pattern = 'keep'; f.wigwag = hasWig(info.siren); }
      else if (k.startsWith('gta:')) { const p = library.find((x) => `gta:${x.id}` === k); f.table = clone(p.siren); f.base = k; f.touched = true; f.pattern = k; f.wigwag = hasWig(p.siren); }
      else { f.pattern = k; rebuild(info, f); }
      draw();
    }
    function draw() {
      const isPreset = PATTERNS.some((p) => p[0] === f.pattern), keepName = info.sirenGta ? `GTA-Muster „${info.sirenGta}“` : info.sirenOurs ? 'Eigenes Muster (wie gespeichert)' : `Vorhandenes Muster „${info.sirenName || 'ohne Namen'}“`;
      const opt = (k, label) => h('option', { value: k, selected: k === f.pattern || null }, label);
      const sel = h('select', { onchange: (e) => choose(e.target.value) },
        info.siren && (own || !PATTERNS.some((p) => p[0] === info.pattern)) ? opt('keep', keepName) : null, f.pattern === 'eigen' ? opt('eigen', 'Eigenes Muster (wie unten)') : null,
        h('optgroup', { label: 'Vorlagen' }, PATTERNS.map(([k, t]) => opt(k, t))),
        library ? h('optgroup', { label: 'Muster aus GTA' }, library.map((p) => opt(`gta:${p.id}`, p.name))) : opt('gta', '➕ Muster aus GTA laden …'));
      const t = f.table, bpm = t ? t.bpm : (PATTERNS.find((p) => p[0] === f.pattern) || PATTERNS[0])[2];
      const slider = (label, min, max, step, value, text, fn) => { const out = h('span.mono', text(value)); return h('label.mount-item', h('span.muted.small', label, ' ', out), h('input', { type: 'range', min, max, step, value: Math.min(max, Math.max(min, value)), oninput: (e) => { out.textContent = text(Number(e.target.value)); }, onchange: (e) => edit(() => fn(Number(e.target.value))) })); };
      const scale = (k, x) => { const was = mid(k); for (const l of f.table.lights) l[k] = was > 0 ? +(l[k] * x / was).toFixed(3) : x; };
      box.replaceChildren(...[
        own ? h('div.notice.info', f.touched && f.base === 'new' ? `Du hast eine Vorlage gewählt. „Übernehmen“ ersetzt das bisherige Muster (${keepName}). Zurück geht es über die Auswahl „Muster“.` : `${keepName} bleibt erhalten. Du kannst einzelne Lichter ändern oder eine Vorlage wählen.`) : null,
        h('div.mount-grid',
          h('label.mount-item.wide', h('span.muted.small', 'Muster'), sel),
          isPreset ? h('label.mount-item', h('span.muted.small', 'Farbe (links / rechts)'), h('select', { onchange: (e) => { f.colors = e.target.value; rebuild(info, f); draw(); } }, COLORS.map(([k, x]) => h('option', { value: k, selected: k === f.colors || null }, x)))) : null,
          slider('Tempo', 60, 1200, 10, bpm, (x) => `${Math.round(x)} Takte/min`, (x) => { f.table.bpm = x; }),
          slider('Größe der Lichter', 0.1, 3, 0.05, mid('size'), (x) => x.toFixed(2).replace('.', ','), (x) => scale('size', x)),
          slider('Helligkeit', 0, 150, 1, mid('glow'), (x) => `${Math.round(x)}`, (x) => scale('glow', x))),
        h('label.check', h('input', { type: 'checkbox', checked: f.wigwag || null, onchange: (e) => edit(() => { f.wigwag = e.target.checked; Object.assign(f.table, wig(f.wigwag, f.table.bpm)); }) }), ' Scheinwerfer und Rückleuchten blinken im Wechsel mit'),
        mi.sirens.length ? lights() : null].filter(Boolean));
      view.draw();
    }
    function lights() {
      const t = f.table || build(points(info, f), mi.box, f.colors, f.pattern, false);
      const rows = mi.sirens.flatMap((p) => {
        const gone = f.move[p.name] === null, l = t.lights.find((x) => x.n === p.number), pos = f.move[p.name] || p.pos, open = f.sel === p.number;
        if (gone) return [h('div.siren-row.gone', h('span.siren-dot'), h('b', `Licht ${p.number}`), h('span.muted.small', 'wird entfernt'), h('button.btn.small', { onclick: () => { delete f.move[p.name]; draw(); } }, '↩ Behalten'))];
        const s = l ? l.seq : OFF, known = SEQ.find((x) => x[2] === s), dirKnown = l && DIRS.some((d) => d[0] === l.dir);
        const row = h(`div.siren-row${open ? '.active' : ''}`, { 'data-n': p.number, onclick: (e) => { if (!e.target.closest('button,select,input')) { f.sel = open ? null : p.number; draw(); } } },
          h('input.siren-color', { type: 'color', value: l ? l.color : BLUE, title: 'Farbe', 'aria-label': `Farbe von Licht ${p.number}`, onchange: (e) => set(p.number, { color: e.target.value }) }),
          h('div', h('b', `Licht ${p.number}`), h('div.muted.small', `${where(pos)}${f.move[p.name] ? ' · verschoben' : ''}`)),
          h('select', { title: 'Blinken', onchange: (e) => { if (e.target.value !== 'own') set(p.number, { seq: seq(e.target.value) }); else { f.sel = p.number; draw(); } } }, SEQ.map((x) => h('option', { value: x[0], selected: x === known || null }, x[1])), h('option', { value: 'own', selected: !known || null }, 'Eigenes …')),
          h('select', { title: 'Richtung', onchange: (e) => { const d = e.target.value; set(p.number, d === 'round' ? { round: true } : { round: false, dir: Number(d) }); } },
            h('option', { value: 'round', selected: (l && l.round) || null }, 'rundum sichtbar'), DIRS.map(([d, n]) => h('option', { value: d, selected: (l && !l.round && l.dir === d) || null }, n)), l && !l.round && !dirKnown ? h('option', { value: l.dir, selected: true }, `${l.dir}°`) : null),
          h('button.btn.small', { title: 'Dieses Licht zeigen', 'aria-label': `Licht ${p.number} zeigen`, onclick: () => { f.sel = p.number; draw(); V().lookAt(pos, 2.4); } }, '🔍'),
          h('button.btn.small', { title: 'Dieses Licht entfernen', 'aria-label': `Licht ${p.number} entfernen`, onclick: () => { f.move[p.name] = null; if (f.sel === p.number) f.sel = null; draw(); } }, '🗑'));
        return open && l ? [row, detail(p, l, pos)] : [row];
      });
      const changed = Object.keys(f.move).length;
      return h('div', h('div.row.gap-s.wrap.siren-head', h('h4', `Lichter einzeln einstellen (${mi.sirens.length})`), h('label.check', h('input', { type: 'checkbox', checked: f.mirror || null, onchange: (e) => { f.mirror = e.target.checked; } }), ' gegenüberliegendes Licht mit ändern')),
        changed ? h('div.row.gap-s', h('span.muted.small', `${changed} Punkt${changed === 1 ? '' : 'e'} verschoben oder entfernt – wird mit „Übernehmen“ gespeichert.`), h('button.btn.small', { onclick: () => { f.move = {}; draw(); } }, 'Zurücksetzen')) : null,
        h('div.siren-list', rows));
    }
    function detail(p, l, pos) {
      const cells = h('div.siren-seq', [...l.seq].map((c, i) => h(`button${c === '1' ? '.on' : ''}`, { title: `Takt ${i + 1}`, 'aria-label': `Takt ${i + 1} ${c === '1' ? 'an' : 'aus'}`, onclick: () => set(p.number, { seq: l.seq.slice(0, i) + (c === '1' ? '0' : '1') + l.seq.slice(i + 1) }, false) })));
      const num = (label, k, step, min, max) => h('label', label, h('input.num', { type: 'number', step, min, max, value: l[k], onchange: (e) => set(p.number, { [k]: Math.min(max, Math.max(min, Number(e.target.value) || 0)) }) }));
      const nudge = (k, d, t) => h('button.btn.small', { title: `${t} um 1 cm (Umschalt: 5 cm)`, onclick: (e) => { const q = [...pos]; q[k] = +(q[k] + d * (e.shiftKey ? 0.05 : 0.01)).toFixed(3); f.move[p.name] = q; const m = f.mirror && view.mirrorOf(p.name); if (m) f.move[m.name] = [-q[0], q[1], q[2]]; draw(); } }, t);
      return h('div.entity-panel.siren-detail', h('div.muted.small', 'Eigenes Blinken: jedes Feld ist ein Takt, helle Felder leuchten.'), cells,
        h('div.entity-grid', num('Blitze je Takt', 'flashes', 1, 1, 8), num('Richtung (Grad)', 'dir', 5, 0, 359), num('Größe', 'size', 0.05, 0, 5), num('Helligkeit', 'glow', 1, 0, 300)),
        h('label.check', h('input', { type: 'checkbox', checked: l.rotate || null, onchange: (e) => set(p.number, { rotate: e.target.checked, speed: e.target.checked ? l.speed || 3 : l.speed }) }), ' dreht sich (Rundumlicht)'),
        h('label.check', h('input', { type: 'checkbox', checked: l.light || null, onchange: (e) => set(p.number, { light: e.target.checked }, false) }), ' beleuchtet die Umgebung (nur bei wenigen Lichtern einschalten, sonst ruckelt es)'),
        h('div.row.gap-s.wrap', { style: { marginTop: '8px' } }, nudge(0, -1, '← links'), nudge(0, 1, 'rechts →'), nudge(1, 1, 'nach vorne'), nudge(1, -1, 'nach hinten'), nudge(2, 1, '↑ höher'), nudge(2, -1, '↓ tiefer')));
    }
    draw();
    box.redraw = draw;
    return box;
  }
  return { COLORS, PATTERNS, init, sync, build, rebuild, payload, refit, attach, panel, shine };
})();
