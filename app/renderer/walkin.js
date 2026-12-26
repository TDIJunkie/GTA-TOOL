'use strict';
// Häuser, Wohnwagen, Hütten oder Container aus der GTA-Karte begehbar machen:
// Stelle auf der Karte wählen → Tür in 3D festlegen → das Backend schneidet auf und baut Raum, Tür, Portal, Kollision und Licht.

const WalkIn = (() => {
  const { h, call, toast, modal } = UI;

  const KINDS = {
    haus: { icon: '🏠', label: 'Häuser', color: '#ff7a5c', name: 'haus' },
    hochhaus: { icon: '🏢', label: 'Hochhäuser & große Gebäude', color: '#c77dff', name: 'haus' },
    wohnwagen: { icon: '🚐', label: 'Wohnwagen', color: '#ffb02e', name: 'wohnwagen' },
    huette: { icon: '🏚', label: 'Hütten & Baucontainer', color: '#59b7ff', name: 'huette' },
    container: { icon: '📦', label: 'Container', color: '#7ad67a', name: 'container' },
  };
  const WALLS = [['tapete', 'Tapete (alt)'], ['holz', 'Holzverkleidung'], ['putz', 'Putz']];
  const FLOORS = [['lino', 'Linoleum'], ['holz', 'Holzdielen'], ['fliesen', 'Fliesen'], ['teppich', 'Teppich']];
  const CEILINGS = [['putz', 'Putz'], ['holz', 'Holz']];
  const RADIUS = 45;
  const n2 = (v) => Number(v).toFixed(2).replace('.', ',');

  async function ensureProps() {
    const st = await call('props:status', {}, { quiet: true });
    if (st && st.built) return true;
    return !!await call('props:build', {}, { busyText: 'GTA-Objekte werden gelesen …' });
  }

  /**
   * opts: { plan: vorhandener Plan zum Anpassen (oder null), names: schon vergebene Namen, onOpen(), onDone(ergebnis, plan), onClose() }
   */
  async function open(opts = {}) {
    if (!await ensureProps() || !await WorldPlace.ensureIndex()) return;
    const V = window.Viewer3D;
    if (opts.onOpen) opts.onOpen();
    const edit = opts.plan || null;
    const st = {
      step: 'map', kinds: { haus: true, hochhaus: true, wohnwagen: true, huette: false, container: false }, spots: [], view: { x: 900, y: 1800, height: 8500 },
      arch: null, center: null, reach: 14, kind: 'haus', doors: [], windows: [], door: null, room: null, touched: false, steps: [], warnings: [], measuring: false,
      floors: 0, maxFloors: 1, levels: [], stairs: null, furniture: [], presets: [],      // floors 0 = Vorschlag des Tools
      type: 'original', gtaDoor: 'v_ilev_ra_door1_l', gtaDoors: [], hingeRight: false, light: true, stepsOn: true, win: false, walls: 'tapete', floor: 'lino', ceiling: 'putz',
    };
    let tok = 0, fitTok = 0, fitTimer = null, closed = false;
    const freeName = (kind) => { const n = KINDS[kind].name; let i = 1; while ((opts.names || []).includes(`${n}_${i}`)) i++; return `${n}_${i}`; };
    let named = false, styled = false;      // Name bzw. Innen-Stil von Hand geändert
    const nameIn = h('input', { type: 'text', value: edit ? edit.name : freeName('haus'), disabled: edit ? true : null, oninput: () => { named = true; } });

    /** Name und Innen-Stil passend zur Gebäudeart vorschlagen. */
    function setKind(kind) {
      st.kind = KINDS[kind] ? kind : 'haus';
      if (edit) return;
      if (!named) nameIn.value = freeName(st.kind);
      if (!styled) Object.assign(st, st.kind === 'haus' ? { walls: 'putz', floor: 'holz', ceiling: 'putz' } : { walls: 'tapete', floor: 'lino', ceiling: 'putz' });
    }

    const status = h('div.viewer-status', 'Karte wird geladen …');
    const hint = h('span.viewer-hint');
    const viewEl = h('div.viewer', { style: { height: '500px' } }, status, h('div.viewer-bar', hint));
    const top = h('div.mlo-toolbar');
    const panel = h('div.walk-panel');
    const grid = h('div.walk-grid', viewEl, panel);

    const dlg = modal({
      title: edit ? `🚪 „${edit.name}“ anpassen` : '🚪 Gebäude begehbar machen',
      wide: true,
      onClose: () => { closed = true; tok++; clearTimeout(fitTimer); V.mapHide(); V.worldHide(); if (opts.onClose) opts.onClose(); },
      body: h('div', top, grid),
      buttons: [{ label: 'Abbrechen' }, { label: edit ? '🚪 Neu bauen' : '🚪 Begehbar machen', primary: true, onClick: build }],
    });
    dlg.box.classList.add('walk');
    const goBtn = dlg.box.querySelector('.modal-foot .btn.primary');

    // ---------------------------------------------------------------- Schritt 1: Karte

    const drawPins = () => {
      const list = st.spots.filter((s) => st.kinds[s.kind]).map((s) => ({ ...s, color: KINDS[s.kind].color }));
      V.mapPins(list, {
        onPick: (s) => showWorld(s),
        onHover: (s) => { status.textContent = s ? `${KINDS[s.kind].icon} ${s.name} – anklicken zum Auswählen` : mapText(list.length); },
      });
      status.textContent = mapText(list.length);
    };
    const mapText = (n) => `${n.toLocaleString('de-DE')} Stellen auf der Karte`;

    async function showMap() {
      const my = ++tok;
      st.step = 'map'; st.door = null; st.room = null;
      goBtn.style.display = 'none';
      grid.classList.remove('split');
      panel.replaceChildren();
      V.worldHide();
      const paste = h('input', { type: 'text', placeholder: 'Koordinaten einfügen, z. B. 2334.2, 2589.5', style: { width: '270px' } });
      paste.addEventListener('change', () => {
        const n = (paste.value.replace(/vec(?:tor)?[234]/gi, ' ').match(/-?\d+(?:\.\d+)?/g) || []).map(Number);
        if (n.length >= 2) V.mapFocus(n[0], n[1], 350); else toast('Keine Koordinaten erkannt.', 'warn');
      });
      top.replaceChildren(
        h('b', '1. Auf der Karte anklicken:'),
        ...Object.entries(KINDS).map(([k, d]) => h('label.check.small', { style: { marginTop: '0' } },
          h('input', { type: 'checkbox', checked: st.kinds[k] || null, onchange: (e) => { st.kinds[k] = e.target.checked; drawPins(); } }),
          h('span', h('span.walk-dot', { style: { background: d.color } }), `${d.label} (${st.spots.filter((s) => s.kind === k).length.toLocaleString('de-DE')})`))),
        h('span.spacer'), paste);
      hint.textContent = 'Punkt anklicken: auswählen · Ziehen: Karte verschieben · Mausrad: zoomen';
      status.textContent = 'Karte wird geladen …';
      V.mount(viewEl);
      const r = await window.api.invoke('map:glb');
      if (my !== tok) return;
      if (!r.ok) { status.textContent = `Karte nicht verfügbar: ${r.error}`; return; }
      await V.mapShow(r.data.glb, { center: [st.view.x, st.view.y], height: st.view.height });
      if (my !== tok) return;
      V.mapOn((x, y) => showFree(x, y));
      drawPins();
    }

    /** Leere Stelle angeklickt: dort in 3D umsehen und das Objekt selbst anklicken. */
    async function showFree(x, y) {
      const r = await call('map:height', { x, y }, { quiet: true });
      if (closed || st.step !== 'map') return;
      const go = await UI.confirm('Hier in 3D umsehen?', 'An dieser Stelle ist kein Punkt. Du kannst dir die Umgebung in 3D laden und dort selbst auf die Wand eines Gebäudes klicken.', 'In 3D ansehen');
      if (go && !closed) showWorld({ name: null, pos: [x, y, r && r.inside ? r.min : 30] });
    }

    // ---------------------------------------------------------------- Schritt 2: Tür in 3D

    async function showWorld(spot) {
      const my = ++tok;
      st.step = 'world';
      st.view = { x: spot.pos[0], y: spot.pos[1], height: 900 };
      Object.assign(st, { arch: spot.name, center: spot.pos.slice(), doors: [], windows: [], door: null, room: null, touched: false, warnings: [], steps: [], floors: 0, maxFloors: 1, levels: [], stairs: null });
      grid.classList.add('split');
      top.replaceChildren(
        edit ? null : h('button.btn.small', { onclick: () => showMap() }, '← Andere Stelle wählen'),
        h('b', edit ? 'Tür und Raum anpassen' : '2. Tür festlegen'),
        h('span.spacer'),
        h('button.btn.small', { onclick: () => { if (st.door) V.worldView(st.door.pos, st.door.dir); } }, '🎯 Zur Tür'),
      );
      hint.textContent = 'Auf eine Wand klicken: Tür dorthin setzen · Linke Maustaste ziehen: drehen · Rechte: verschieben · Mausrad: zoomen';
      V.mount(viewEl);
      V.worldShow(spot.pos, {});
      V.worldPick(onWall);
      drawPanel();
      const area = WorldPlace.loadArea({ V, pos: spot.pos, radius: RADIUS, status, alive: () => my === tok, first: spot.name });
      if (edit) {
        st.door = JSON.parse(JSON.stringify(edit.door)); st.room = { ...edit.room }; st.touched = true;
        Object.assign(st, { hingeRight: edit.hingeRight, light: edit.light, stepsOn: edit.steps, walls: edit.walls, floor: edit.floor, ceiling: edit.ceiling, win: (edit.windows || []).length > 0, floors: edit.floors || 1, levels: edit.levels || [], stairs: null, furniture: (edit.furniture || []).slice() });
        if (edit.doorType === 'original' || edit.doorType === 'keine') st.type = edit.doorType; else { st.type = 'gta'; st.gtaDoor = edit.doorType; }
        V.worldView(st.door.pos, st.door.dir); marks(); drawPanel();
      }
      if (spot.name) {
        const r = await call('walkin:look', { name: spot.name, pos: spot.pos });
        if (my !== tok) return;
        if (r) {
          take(r);
          if (edit) measure();
          else if (r.doors.length) chooseDoor(r.doors[0], true);
          else {
            const s = Math.max(r.size[0], r.size[1]);
            V.worldView([r.center[0], r.center[1], r.center[2] - r.size[2] / 2], [0.6, -0.8], s * 0.9 + 4);
            marks(); drawPanel();
          }
        }
      }
      await area;
    }

    const take = (r) => {
      Object.assign(st, { arch: r.name, center: r.center, doors: r.doors, windows: r.windows, reach: Math.max(14, Math.hypot(r.size[0], r.size[1]) / 2 + 1) });
      setKind(r.kind);
    };

    async function onWall(hit) {
      const my = tok;
      const before = status.textContent;
      status.textContent = 'Wand wird geprüft …';
      // Klick auf das gewählte Gebäude (oder ein Anbauteil daran) – sonst wird das angeklickte Objekt zur neuen Auswahl
      const near = st.arch && Math.hypot(hit.pos[0] - st.center[0], hit.pos[1] - st.center[1]) < st.reach;
      let r = near ? await call('walkin:look', { name: st.arch, pos: hit.pos, dir: hit.dir, doors: st.doors }, { quiet: hit.name !== st.arch }) : null;
      if (!r && my === tok && hit.name !== st.arch) r = await call('walkin:look', { name: hit.name, pos: hit.pos, dir: hit.dir });
      if (my !== tok) return;
      if (status.textContent === 'Wand wird geprüft …') status.textContent = before;
      if (!r || !r.pick) return;
      take(r);
      chooseDoor(r.pick, false);
    }

    function chooseDoor(d, look) {
      st.door = JSON.parse(JSON.stringify(d)); st.touched = false; st.noLeaf = false; st.whole = null; st.floors = 0;
      // Freie Wand: das ausgeschnittene Wandstück wäre eine seltsame Tür, darum eine GTA-Tür vorschlagen
      if (d.open) st.type = 'keine'; else if (d.auto) st.type = 'gta'; else if (look && (st.type === 'keine' || st.wasAuto)) st.type = 'original';
      st.wasAuto = !!d.auto && !d.open;
      if (look) V.worldView(d.pos, d.dir);
      measure();
    }

    const doorType = () => (st.type === 'gta' ? st.gtaDoor : st.type);

    /** Raum neu einmessen. Von Hand geänderte Raummaße bleiben. */
    async function measure() {
      const my = ++fitTok, t = tok;
      clearTimeout(fitTimer);
      st.measuring = true; marks(); drawPanel();
      const r = await call('walkin:fit', { door: st.door, doorType: doorType(), arch: st.arch, floors: st.floors, room: st.touched ? st.room : null, windows: st.win ? st.windows : [] });
      if (my !== fitTok || t !== tok) return;
      st.measuring = false;
      // Kein Türblatt zum Ausschneiden (lose oder fehlende Tür): gleich eine GTA-Tür nehmen
      if (r && r.noLeaf && st.type === 'original') { st.type = 'gta'; st.wasAuto = true; st.noLeaf = true; return measure(); }
      if (r) { st.door = r.door; st.room = r.room; st.levels = r.levels || []; st.stairs = r.stairs || null; st.maxFloors = r.maxFloors || 1; st.steps = r.steps || []; st.warnings = r.warnings || []; } else if (!st.touched) st.room = null;
      marks(); drawPanel();
    }

    const marks = () => {
      const same = (d) => st.door && Math.hypot(...d.pos.map((v, i) => v - st.door.pos[i])) < 0.4;
      V.worldMark({
        doors: [...st.doors.filter((d) => !same(d)), ...(st.door ? [{ ...st.door, active: true }] : [])],
        windows: st.win ? st.windows : [], room: st.room, door: st.door, levels: st.levels, stairs: st.stairs,
      });
    };

    /** Zurück zur Originaltür: ihre eigene Größe nehmen, nicht die der GTA-Tür. */
    function ownSize() {
      const d = st.door, own = d && st.doors.find((x) => !x.auto && !!x.double === !!d.double && Math.hypot(...x.pos.map((v, i) => v - d.pos[i])) < 0.4);
      if (own) { d.w = own.w; d.h = own.h; }
    }

    /** Ein oder zwei Flügel. Wird aus einer breiten Doppeltür eine einzelne, bleibt der linke Flügel; beim Zurückschalten kommt die ganze Tür wieder. */
    function setDouble(on) {
      const d = st.door; if (!d) return;
      const shift = (dx) => { d.pos = [d.pos[0] - d.dir[1] * dx, d.pos[1] + d.dir[0] * dx, d.pos[2]]; if (st.room) { st.room.left += dx; st.room.right -= dx; } };
      if (!on && d.w > 1.5) { st.whole = { w: d.w, dx: d.w / 4 }; shift(-d.w / 4); d.w /= 2; }
      else if (on && st.whole) { shift(st.whole.dx); d.w = st.whole.w; st.whole = null; }
      d.double = on;
      measure();
    }

    /** Tür entlang der Wand (dx, nach rechts von außen gesehen) oder in der Höhe (dz) verschieben – die Raumwände bleiben stehen. */
    function nudge(dx, dz) {
      const d = st.door; if (!d) return;
      d.pos = [d.pos[0] - d.dir[1] * dx, d.pos[1] + d.dir[0] * dx, d.pos[2] + dz];
      if (st.room) { st.room.left += dx; st.room.right -= dx; st.room.height -= dz; }
      marks(); later();
    }
    const later = () => { clearTimeout(fitTimer); fitTok++; st.measuring = true; fitTimer = setTimeout(measure, 450); };

    // ---------------------------------------------------------------- Einstellungen

    function drawPanel() {
      if (st.step !== 'world') return;
      goBtn.style.display = st.door && st.room ? '' : 'none';
      const scroll = panel.scrollTop;
      const slide = (label, get, set, min, max, step) => {
        const out = h('span.mono', `${n2(get())} m`);
        return h('label.pos-row', h('span', label, ' ', out), h('input', { type: 'range', min, max: Math.max(max, get()), step, value: get(), oninput: (e) => { set(Number(e.target.value)); out.textContent = `${n2(get())} m`; marks(); } }));
      };
      const select = (label, list, key) => h('label.pos-row', h('span', label),
        h('select', { onchange: (e) => { st[key] = e.target.value; styled = true; } }, list.map(([v, t]) => h('option', { value: v, selected: st[key] === v || null }, t))));
      const check = (label, key, after) => h('label.check', h('input', { type: 'checkbox', checked: st[key] || null, onchange: (e) => { st[key] = e.target.checked; if (after) after(); } }), h('span', label));
      const out = [];
      if (!st.door) {
        out.push(h('div.notice.info', st.arch
          ? 'Hier war keine passende Stelle für eine Tür zu finden. Klicke im 3D-Bild auf die Wand, in die die Tür soll.'
          : 'Klicke im 3D-Bild auf die Wand des Gebäudes, in die die Tür soll.'));
        panel.replaceChildren(...out);
        return;
      }
      const room = st.room;
      const roomSet = (key) => (v) => { st.touched = true; room[key] = v; if (st.kind === 'haus') later(); };      // Etagen und Treppe hängen vom Raum ab
      out.push(
        h('div.field', h('label', 'Name'), nameIn),
        st.doors.length ? h('div.field', h('label', st.doors.every((d) => d.auto) ? 'Mögliche Stellen' : 'Gefundene Türen'), h('div.row.gap-s.wrap', st.doors.map((d, i) => h(`button.btn.small${Math.hypot(...d.pos.map((v, k) => v - st.door.pos[k])) < 0.4 ? '.primary' : ''}`, { onclick: () => chooseDoor(d, true) }, `Tür ${i + 1}${d.double ? ' (doppelt)' : ''}`)))) : null,
        h('p.muted.small', (!st.door.auto ? '' : st.doors.some((d) => Math.hypot(...d.pos.map((v, k) => v - st.door.pos[k])) < 0.4) ? 'Hier ist keine Tür zu erkennen, darum hat das Tool eine passende freie Wand gesucht. ' : 'Hier kommt eine neue Tür in die Wand. ')
          + 'Andere Stelle? Einfach im 3D-Bild auf die Wand klicken.'),
        st.measuring ? h('p.muted.small', '⏳ Innenraum wird eingemessen …') : null,
        st.warnings.length ? h('div.notice.warn', st.warnings.map((w) => h('div', w))) : null,
        h('h4', '🚪 Tür'),
        h('label.pos-row', h('span', 'Welche Tür?'), h('select', { onchange: (e) => { st.type = e.target.value; if (st.type === 'original') ownSize(); measure(); } },
          [['original', 'Originaltür – wird ausgeschnitten und geht auf'], ['gta', 'Andere Tür aus GTA …'], ['keine', 'Offen – keine Tür']].map(([v, t]) => h('option', { value: v, selected: st.type === v || null }, t)))),
        st.noLeaf && st.type === 'gta' ? h('p.muted.small', 'Die alte Tür hängt hier nur lose davor und lässt sich nicht ausschneiden – darum kommt eine GTA-Tür hinein.') : null,
        st.type === 'gta' ? h('label.pos-row', h('span', 'GTA-Tür'), h('select', { onchange: (e) => { st.gtaDoor = e.target.value; measure(); } },
          (st.gtaDoors.some((d) => d.name === st.gtaDoor) ? st.gtaDoors : [{ name: st.gtaDoor }, ...st.gtaDoors]).map((d) => h('option', { value: d.name, selected: d.name === st.gtaDoor || null }, d.bbMax ? `${d.name} (${n2(d.bbMax[0] - d.bbMin[0])} × ${n2(d.bbMax[2] - d.bbMin[2])} m)` : d.name)))) : null,
        st.type === 'keine' ? null : h('label.check', { title: 'Zwei Flügel, die in der Mitte zusammenstoßen und beide aufgehen' }, h('input', { type: 'checkbox', checked: st.door.double || null, onchange: (e) => setDouble(e.target.checked) }), h('span', 'Doppeltür (zwei Flügel)')),
        h('div.row.gap-s', { style: { alignItems: 'center', margin: '8px 0' } }, h('span.small', 'Verschieben'),
          [['◀', -0.05, 0, 'nach links'], ['▶', 0.05, 0, 'nach rechts'], ['▲', 0, 0.05, 'höher'], ['▼', 0, -0.05, 'tiefer']].map(([t, x, z, title]) => h('button.btn.small', { title: `5 cm ${title}`, onclick: () => nudge(x, z) }, t))),
        st.type === 'gta' ? null : slide('Breite', () => st.door.w, (v) => { st.door.w = v; later(); }, 0.6, st.door.double ? 3.2 : 2.4, 0.01),
        st.type === 'gta' ? null : slide('Höhe', () => st.door.h, (v) => { st.door.h = v; later(); }, 1.6, 2.6, 0.01),
        st.type === 'keine' || st.door.double ? null : h('label.pos-row', h('span', 'Türangel (von außen gesehen)'), h('select', { onchange: (e) => { st.hingeRight = e.target.value === 'r'; } },
          h('option', { value: 'l', selected: !st.hingeRight || null }, 'links'), h('option', { value: 'r', selected: st.hingeRight || null }, 'rechts'))));
      if (room && st.kind === 'haus') {
        const n = st.levels.length + 1;
        out.push(h('h4', '🏢 Etagen'), st.maxFloors > 1 || n > 1
          ? h('label.pos-row', h('span', 'Wie viele Etagen?'), h('select', { onchange: (e) => { st.floors = Number(e.target.value); measure(); } },
            Array.from({ length: Math.max(st.maxFloors, n) }, (_, i) => h('option', { value: i + 1, selected: i + 1 === n || null }, i ? `${i + 1} Etagen mit Treppe` : 'Nur Erdgeschoss'))))
          : h('p.muted.small', st.measuring ? '⏳ Etagen werden gezählt …' : 'Hier passt nur eine Etage hinein.'),
          n > 1 ? h('p.muted.small', `Gelb im Bild: das Treppenhaus. ${n > 4 ? 'Jede Etage kostet im Spiel etwas Leistung.' : 'Jede Etage ist ein eigener Raum.'}`) : null);
      }
      if (room) {
        out.push(h('h4', '📐 Raum ', h('span.muted.small', `${n2(room.left + room.right)} × ${n2(room.back - room.front)} m, ${n2(room.height)} m hoch`)),
          h('p.muted.small', 'Automatisch eingemessen (lila Kasten). Nur ändern, wenn er nicht passt.'),
          slide('Nach links', () => room.left, roomSet('left'), 0.4, 16, 0.05),
          slide('Nach rechts', () => room.right, roomSet('right'), 0.4, 16, 0.05),
          slide('Tiefe', () => room.back, roomSet('back'), 1, 18, 0.05),
          slide('Raumhöhe', () => room.height, roomSet('height'), 1.8, 3.5, 0.01),
          st.touched ? h('button.btn.small', { onclick: () => { st.touched = false; measure(); } }, '↺ Wieder automatisch') : null);
      }
      out.push(h('h4', '🎨 Innen'),
        select('Wände', WALLS, 'walls'), select('Boden', FLOORS, 'floor'), select('Decke', CEILINGS, 'ceiling'),
        check('Licht an der Decke', 'light'),
        check(st.steps.length ? `Stufen vor der Tür (${st.steps.length})` : 'Stufen vor der Tür (hier nicht nötig)', 'stepsOn'),
        st.windows.length ? check(`Fenster durchsichtig machen (${st.windows.length} gefunden)`, 'win', () => { if (st.levels.length) measure(); else marks(); }) : null);
      if (room && st.presets.length) {
        const all = st.levels.length + 1;
        out.push(h('h4', '🛋 Einrichtung'), ...Array.from({ length: all }, (_, i) => h('label.pos-row', h('span', all > 1 ? (i ? `Etage ${i + 1}` : 'Erdgeschoss') : 'Möbel'),
          h('select', { onchange: (e) => { st.furniture[i] = e.target.value; } }, h('option', { value: '' }, 'Leer lassen'),
            st.presets.map((p) => h('option', { value: p.id, selected: st.furniture[i] === p.id || null }, `${p.icon} ${p.name}`))))),
        h('p.muted.small', edit ? 'Ändern sich Raum oder Tür, wird neu aufgestellt. Sonst bleiben die Möbel stehen.' : 'Lässt sich später im MLO Studio unter „🛋 Einrichten“ ändern.'));
      }
      panel.replaceChildren(...out.filter(Boolean));
      panel.scrollTop = scroll;
    }

    async function build() {
      const name = nameIn.value.trim().toLowerCase();
      if (!/^[a-z0-9_-]{1,40}$/.test(name)) { toast('Bitte einen gültigen Namen eingeben (a–z, 0–9, _ und -).', 'warn'); return true; }
      if (!edit && (opts.names || []).includes(name)) { toast(`Den Namen „${name}“ gibt es in diesem Paket schon.`, 'warn'); return true; }
      while (st.measuring && !closed) await new Promise((r) => setTimeout(r, 80));   // läuft gerade eine Messung, kurz warten
      if (closed) return false;
      if (!st.door || !st.room) { toast('Bitte zuerst eine Tür festlegen.', 'warn'); return true; }
      const plan = {
        name, arch: st.arch, center: st.center, door: st.door, room: st.room, floors: st.levels.length + 1, levels: st.levels, stairs: st.stairs, windows: st.win ? st.windows : [], doorType: doorType(),
        hingeRight: st.hingeRight, light: st.light, steps: st.stepsOn, walls: st.walls, floor: st.floor, ceiling: st.ceiling,
        furniture: Array.from({ length: st.levels.length + 1 }, (_, i) => st.furniture[i] || ''),
      };
      const r = await call('walkin:build', { plan }, { busyText: 'Wird begehbar gemacht …' });
      if (!r) return true;
      dlg.close();
      if (opts.onDone) await opts.onDone(r, plan);
      return false;
    }

    // ---------------------------------------------------------------- Start

    goBtn.style.display = 'none';
    call('mlo:furnishInfo', {}, { quiet: true }).then((d) => { st.presets = (d && d.presets) || []; if (st.door) drawPanel(); });
    call('walkin:doors', null, { quiet: true }).then((d) => { st.gtaDoors = d || []; if (st.type === 'gta') drawPanel(); });
    setTimeout(async () => {
      if (closed) return;
      if (edit) { showWorld({ name: edit.arch, pos: edit.center.slice() }); return; }
      const r = await call('walkin:spots');
      if (closed) return;
      st.spots = r ? r.spots : [];
      showMap();
    }, 30);
  }

  return { open };
})();
