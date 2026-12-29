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
  // Aufteilung des Hauses: scope = ganzes Haus oder nur der Raum hinter der Tür, mode = wie die Räume verbunden sind
  const LAYOUTS = [['haus|offen', 'Ganzes Haus – Räume offen verbunden'], ['haus|tuer', 'Ganzes Haus – Räume mit Türen'], ['raum|offen', 'Nur der Raum hinter der Tür']];
  const LINKS = [['offen', 'Offen (ganze Breite)'], ['durchgang', 'Durchgang'], ['tuer', 'Tür'], ['wand', 'Zu (Wand)']];
  const INNER = 'v_ilev_ra_door3';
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
      step: 'map', kinds: { haus: true, hochhaus: true, wohnwagen: true, huette: false, container: false }, spots: [], place: { x: 900, y: 1800, height: 8500 },
      arch: null, center: null, reach: 14, kind: 'haus', doors: [], windows: [], door: null, room: null, touched: false, steps: [], warnings: [], measuring: false,
      floors: 0, maxFloors: 1, levels: [], stairs: null, furniture: [], presets: [],      // floors 0 = Vorschlag des Tools
      // Weitere Räume: extras null = Vorschlag des Tools; custom = von Hand verändert, dann bleibt alles beim Messen stehen
      scope: 'haus', mode: 'offen', extras: null, links: [], grids: [], shapeWarn: [], custom: false, closedWalls: new Set(), view: '3d', level: 0, sel: null, undo: [],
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
    const plan = WalkPlan.create({
      select: (id) => { st.sel = id; drawPlan(); drawPanel(); },
      change: (id, sides, was) => planChanged(id, sides, was),
      draw: (box) => addRoom(box),
    });
    const planBar = h('div.walk-planbar'), planBox = h('div.walk-planbox', planBar, plan.el);
    planBox.style.display = 'none';
    const grid = h('div.walk-grid', h('div.walk-stage', viewEl, planBox), panel);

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
      st.step = 'map'; st.door = null; st.room = null; setView('3d');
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
      await V.mapShow(r.data.glb, { center: [st.place.x, st.place.y], height: st.place.height });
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
      st.place = { x: spot.pos[0], y: spot.pos[1], height: 900 };
      Object.assign(st, { looking: false, arch: spot.name, center: spot.pos.slice(), doors: [], windows: [], door: null, room: null, touched: false, warnings: [], steps: [], floors: 0, maxFloors: 1, levels: [], stairs: null, extras: null, links: [], grids: [], shapeWarn: [], custom: false, undo: [], sel: null, level: 0 });
      setView('3d');
      grid.classList.add('split');
      top.replaceChildren(
        edit ? '' : h('button.btn.small', { onclick: () => showMap() }, '← Andere Stelle wählen'),
        h('b', edit ? 'Tür und Raum anpassen' : '2. Tür festlegen'),
        h('span.spacer'), viewSeg,
        h('button.btn.small', { onclick: () => { setView('3d'); if (st.door) V.worldView(st.door.pos, st.door.dir); } }, '🎯 Zur Tür'),
      );
      hint.textContent = 'Auf eine Wand klicken: Tür dorthin setzen · Linke Maustaste ziehen: drehen · Rechte: verschieben · Mausrad: zoomen';
      V.mount(viewEl);
      V.worldShow(spot.pos, {});
      V.worldPick(onWall);
      drawPanel();
      const area = WorldPlace.loadArea({ V, pos: spot.pos, radius: RADIUS, status, alive: () => my === tok, first: spot.name });
      if (edit) {
        st.door = JSON.parse(JSON.stringify(edit.door)); st.room = { ...edit.room }; st.touched = true;
        Object.assign(st, { hingeRight: edit.hingeRight, light: edit.light, stepsOn: edit.steps, walls: edit.walls, floor: edit.floor, ceiling: edit.ceiling, win: (edit.windows || []).length > 0, floors: edit.floors || 1, levels: edit.levels || [], stairs: edit.stairs || null, furniture: (edit.furniture || []).slice() });
        // Ältere Gebäude haben nur den einen Raum – der bleibt, bis man die Aufteilung ändert
        const more = JSON.parse(JSON.stringify(edit.extras || []));
        Object.assign(st, { scope: more.length ? 'haus' : 'raum', extras: more, links: JSON.parse(JSON.stringify(edit.links || [])), custom: more.length > 0, maxFloors: 0 });
        for (const l of st.links) if (l.kind === 'wand') st.closedWalls.add(pairKey(l.a, l.b));
        if (edit.doorType === 'original' || edit.doorType === 'keine') st.type = edit.doorType; else { st.type = 'gta'; st.gtaDoor = edit.doorType; }
        V.worldView(st.door.pos, st.door.dir); marks(); drawPanel();
      }
      if (spot.name) {
        st.looking = true; drawPanel();
        const r = await call('walkin:look', { name: spot.name, pos: spot.pos });
        if (my !== tok) return;
        st.looking = false;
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
      Object.assign(st, { custom: false, extras: null, links: [], undo: [], sel: null, level: 0 }); st.closedWalls.clear();
      // Freie Wand: das ausgeschnittene Wandstück wäre eine seltsame Tür, darum eine GTA-Tür vorschlagen
      if (d.open) st.type = 'keine'; else if (d.auto) st.type = 'gta'; else if (look && (st.type === 'keine' || st.wasAuto)) st.type = 'original';
      st.wasAuto = !!d.auto && !d.open;
      if (look) V.worldView(d.pos, d.dir);
      measure();
    }

    const doorType = () => (st.type === 'gta' ? st.gtaDoor : st.type);

    /** Raum neu einmessen. Von Hand geänderte Raummaße bleiben. */
    async function measure(restack) {
      const my = ++fitTok, t = tok;
      clearTimeout(fitTimer);
      st.measuring = true; marks(); drawPanel();
      const keep = st.custom && restack !== true ? { levels: st.levels, stairs: st.stairs, max: st.maxFloors } : null;
      const r = await call('walkin:fit', { door: st.door, doorType: doorType(), arch: st.arch, floors: st.floors, room: st.touched ? st.room : null, windows: st.win ? st.windows : [], keep });
      if (my !== fitTok || t !== tok) return;
      // Kein Türblatt zum Ausschneiden (lose oder fehlende Tür): gleich eine GTA-Tür nehmen
      if (r && r.noLeaf && st.type === 'original') { st.type = 'gta'; st.wasAuto = true; st.noLeaf = true; return measure(restack); }
      if (r) { st.door = r.door; st.room = r.room; st.levels = r.levels || []; st.stairs = r.stairs || null; st.maxFloors = r.maxFloors || 1; st.steps = r.steps || []; st.warnings = r.warnings || []; } else if (!st.touched) st.room = null;
      if (r && st.kind === 'haus') { if (!st.custom) st.extras = st.scope === 'haus' ? null : []; await shape({}, my); if (my !== fitTok || t !== tok) return; }
      st.measuring = false;
      marks(); drawPanel();
    }

    // ---------------------------------------------------------------- Räume

    const pairKey = (a, b) => (a < b ? `${a}|${b}` : `${b}|${a}`);
    const isMain = (id) => /^e\d+$/.test(id);
    const extrasOf = () => st.extras || [];
    const boxOf = (id) => (isMain(id) ? (id === 'e0' ? st.room : st.levels[Number(id.slice(1)) - 1]) : extrasOf().find((x) => x.id === id));
    const nameOf = (id) => {
      if (isMain(id)) return id === 'e0' ? 'Eingangsraum' : `Hauptraum Etage ${Number(id.slice(1)) + 1}`;
      const i = extrasOf().findIndex((x) => x.id === id);
      return (i >= 0 && extrasOf()[i].name) || `Zimmer ${i + 1}`;
    };
    const planData = () => ({
      name: 'plan', arch: st.arch, center: st.center, door: st.door, room: st.room, floors: st.levels.length + 1, levels: st.levels, stairs: st.stairs, extras: extrasOf(), links: st.links, doorType: doorType(),
    });

    /** Räume und Verbindungen vom Backend prüfen oder vorschlagen lassen. o: { add, snap, sides } */
    async function shape(o, my) {
      if (!st.room) return null;
      // Geschlossene Wände nur behalten, wenn sie so gewollt sind – sonst wäre nach dem Löschen eines Raums der nächste abgeschnitten
      st.links = st.links.filter((l) => l.kind !== 'wand' || st.closedWalls.has(pairKey(l.a, l.b)));
      const auto = st.extras === null;
      const r = await call('walkin:shape', { plan: planData(), mode: st.mode, auto, ...o });
      if (my !== fitTok) return null;
      if (!r) { st.extras = extrasOf(); st.shapeWarn = []; return null; }
      Object.assign(st, { extras: r.extras, links: r.links, grids: r.grids, shapeWarn: r.warnings, room: r.room, levels: r.levels });
      if (st.level > st.levels.length) st.level = 0;
      if (st.sel && !st.sel.startsWith('l:') && !boxOf(st.sel)) st.sel = null;
      return r;
    }

    const snapshot = () => JSON.stringify({ room: st.room, levels: st.levels, stairs: st.stairs, extras: st.extras, links: st.links, custom: st.custom, touched: st.touched, scope: st.scope, mode: st.mode, floors: st.floors, walls: [...st.closedWalls] });
    const remember = (snap) => { st.undo.push(snap || snapshot()); if (st.undo.length > 40) st.undo.shift(); };
    function undo() {
      const s = st.undo.pop(); if (!s) return;
      const d = JSON.parse(s); st.closedWalls = new Set(d.walls); delete d.walls;
      Object.assign(st, d);
      reshape({}, true);
    }

    /** Nach einer Änderung von Hand: Räume prüfen, neu zeichnen. */
    async function reshape(o = {}, asIs) {
      const my = ++fitTok; clearTimeout(fitTimer);
      if (!asIs) { st.custom = true; st.touched = true; }
      st.measuring = true; drawPlan(); drawPanel();
      const r = await shape(o, my);
      if (my !== fitTok) return null;
      st.measuring = false;
      marks(); drawPlan(); drawPanel();
      return r;
    }

    function planChanged(id, sides, was) {
      const now = { ...boxOf(id) }, b = boxOf(id);
      Object.assign(b, was); remember(); Object.assign(b, now);
      st.sel = id;
      reshape({ snap: id, sides });
    }

    const freeId = () => { let i = 1; while (extrasOf().some((x) => x.id === `r${i}`)) i++; return `r${i}`; };
    const MAX_ROOMS = 12;
    const full = () => { if (extrasOf().length < MAX_ROOMS) return false; toast(`Mehr als ${MAX_ROOMS} zusätzliche Räume gehen nicht.`, 'warn'); return true; };

    /** Im Grundriss aufgezogener Raum. */
    async function addRoom(box) {
      if (full()) { drawPlan(); return; }
      remember();
      const id = freeId();
      st.extras = [...extrasOf(), { id, level: st.level, ...box, height: 0 }];
      st.sel = id;
      await reshape({ snap: id, sides: [0, 1, 2, 3] });
    }

    /** Das Tool sucht den nächsten freien Platz im Haus. */
    async function findRoom() {
      if (full()) return;
      remember();
      const r = await reshape({ add: st.level });
      if (!r) return;
      if (r.added) { st.sel = r.extras[r.extras.length - 1].id; drawPlan(); drawPanel(); } else { st.undo.pop(); toast('Hier ist kein Platz mehr für einen weiteren Raum. Du kannst einen vorhandenen Raum teilen.', 'warn'); }
    }

    function removeRoom(id) {
      remember();
      st.extras = extrasOf().filter((x) => x.id !== id); st.links = st.links.filter((l) => l.a !== id && l.b !== id); st.sel = null;
      reshape();
    }

    /** So weit muss ein Hauptraum mindestens reichen: Haustür und Treppenhaus liegen darin. */
    function limitOf(id) {
      if (!isMain(id)) return {};
      const l = id === 'e0' ? { left: st.door.w / 2 + 0.05, right: st.door.w / 2 + 0.05, front: st.room.front, back: st.room.front + 1 } : {};
      const s = st.stairs && st.stairs.rect;
      if (s && st.levels.length) return { left: Math.max(l.left ?? -Infinity, -s[0]), right: Math.max(l.right ?? -Infinity, s[1]), front: Math.min(l.front ?? Infinity, s[2]), back: Math.max(l.back ?? -Infinity, s[3]) };
      return l;
    }

    /** Raum durch eine neue Wand teilen. across = Wand läuft quer (vorn/hinten getrennt), sonst links/rechts. */
    function split(id, across) {
      if (full()) return;
      const b = boxOf(id), lim = limitOf(id), gap = 0.12, min = 1.2;
      const lo = across ? b.front : -b.left, hi = across ? b.back : b.right;
      // Der Teil mit Haustür und Treppe bleibt der bisherige Raum
      const needLo = across ? (lim.front ?? Infinity) : -(lim.left ?? -Infinity), needHi = across ? (lim.back ?? -Infinity) : (lim.right ?? -Infinity);
      const mid = (lo + hi) / 2;
      let at, keepLow;
      if (needHi === -Infinity) { at = mid; keepLow = true; }
      else if (hi - needHi >= needLo - lo) { at = Math.max(mid, needHi + 0.05); keepLow = true; } else { at = Math.min(mid, needLo - 0.05); keepLow = false; }
      if (at - lo < min || hi - at < min) { toast('Dieser Raum lässt sich so nicht teilen – es bliebe zu wenig Platz übrig.', 'warn'); return; }
      remember();
      const r2 = (v) => Math.round(v * 100) / 100, n = freeId();
      const x = { id: n, level: isMain(id) ? Number(id.slice(1)) : b.level, left: b.left, right: b.right, front: b.front, back: b.back, turn: b.turn || 0, height: 0, walls: b.walls || '', floor: b.floor || '' };
      const cutLow = (o) => { if (across) o.back = r2(at - gap / 2); else o.right = r2(at - gap / 2); }, cutHigh = (o) => { if (across) o.front = r2(at + gap / 2); else o.left = -r2(at + gap / 2); };
      if (keepLow) { cutLow(b); cutHigh(x); } else { cutHigh(b); cutLow(x); }
      st.extras = [...extrasOf(), x];
      // Alte Verbindungen des Raums neu bestimmen lassen, die neue Wand bekommt gleich einen Durchgang
      st.links = [...st.links, { a: id, b: n, kind: st.mode === 'tuer' ? 'tuer' : 'durchgang' }];
      st.sel = n;
      reshape();
    }

    /** Alles, was in Tür-Koordinaten steht, mitverschieben, wenn die Haustür um dx zur Seite rückt – das Haus bleibt stehen. */
    function shiftRooms(dx) {
      if (!st.room) return;
      const move = (b) => {
        const [x, y] = WalkPlan.spin(-dx, 0, -(b.turn || 0));
        b.left -= x; b.right += x; b.front += y; b.back += y;
      };
      const axis = [[1, 0], [0, 1], [-1, 0], [0, -1]];      // Richtung entlang der Wände 0–3
      for (const l of st.links) if (l.at != null && boxOf(l.a)) { const [x, y] = WalkPlan.spin(-dx, 0, -(boxOf(l.a).turn || 0)), a = axis[l.sa] || [0, 0]; l.at += x * a[0] + y * a[1]; }
      [st.room, ...(st.custom ? [...st.levels, ...extrasOf()] : [])].forEach(move);
      if (st.custom && st.stairs) { st.stairs.x -= dx; if (st.stairs.rect) { st.stairs.rect[0] -= dx; st.stairs.rect[1] -= dx; } }
    }

    // ---------------------------------------------------------------- Grundriss

    const viewSeg = h('div.live-seg.walk-seg');
    function setView(v) {
      st.view = v;
      planBox.style.display = v === 'plan' ? '' : 'none';
      viewSeg.replaceChildren(...[['3d', '🧊 3D-Ansicht'], ['plan', '📐 Grundriss & Räume']].map(([k, t]) => h(`button${k === v ? '.on' : ''}`, { onclick: () => { if (st.view === k) return; setView(k); if (k === 'plan') openPlan(); else drawPanel(); } }, t)));
      viewSeg.style.display = st.step === 'world' && st.kind === 'haus' && st.door && st.room ? '' : 'none';
    }

    async function openPlan() {
      drawPlan(); drawPanel();
      if (!st.grids.length && !st.measuring) await reshape({}, true);
    }

    /** Fenster dieser Etage im Grundriss. */
    function windowTicks() {
      if (!st.win) return [];
      const d = st.door, pitch = st.room.height + 0.3;
      return st.windows.map((w) => {
        const v = w.pos.map((p, i) => p - d.pos[i]), to = (a, b) => [-d.dir[1] * a + d.dir[0] * b, -(d.dir[0] * a + d.dir[1] * b)];
        const [x, y] = to(v[0], v[1]), [nx, ny] = to(w.dir[0], w.dir[1]), z = v[2] + w.h / 2;
        if (Math.floor(z / pitch) !== st.level) return null;
        return [x - (ny * w.w) / 2, y + (nx * w.w) / 2, x + (ny * w.w) / 2, y - (nx * w.w) / 2];
      }).filter(Boolean);
    }

    function drawPlan() {
      if (st.view !== 'plan' || !st.room || !st.door) return;
      const k = st.level, main = `e${k}`;
      const rooms = [{ id: main, name: nameOf(main), box: boxOf(main), main: true, fixed: k ? [] : ['front'], limit: limitOf(main) }, ...extrasOf().filter((x) => x.level === k).map((x) => ({ id: x.id, name: nameOf(x.id), box: x }))].filter((r) => r.box);
      planBar.replaceChildren(...[
        st.levels.length ? h('div.live-seg', Array.from({ length: st.levels.length + 1 }, (_, i) => h(`button${i === k ? '.on' : ''}`, { onclick: () => { st.level = i; st.sel = null; drawPlan(); drawPanel(); } }, i ? `Etage ${i + 1}` : 'Erdgeschoss'))) : null,
        h('button.btn.small', { onclick: findRoom, disabled: st.measuring || null, title: 'Sucht den größten freien Platz im Haus' }, '+ Raum suchen'),
        h('button.btn.small', { onclick: undo, disabled: !st.undo.length || st.measuring || null, title: 'Letzte Änderung zurücknehmen' }, '↶ Rückgängig'),
        st.measuring ? h('span.muted.small', '⏳ Wird berechnet …') : null,
      ].filter(Boolean));
      plan.draw({ grid: st.grids[k], rooms, links: st.links.filter((l) => l.level === k), stairs: st.levels.length && st.stairs ? st.stairs.rect : null, door: k ? 0 : st.door.w, windows: windowTicks(), sel: st.sel },
        `${k}|${st.door.pos.map((v) => v.toFixed(1)).join()}|${st.door.dir.map((v) => v.toFixed(2)).join()}|${st.grids.length}`);
    }

    function planPanel() {
      const out = [], num = (label, get, set, step = 0.05, unit = 'm') => h('label.pos-row', h('span', label), h('input.num', { type: 'number', step, value: Number(get()).toFixed(unit === 'm' ? 2 : 1), onchange: (e) => { const v = Number(e.target.value); if (Number.isFinite(v)) set(v); } }));
      const pick = (label, list, value, set, empty) => h('label.pos-row', h('span', label), h('select', { onchange: (e) => set(e.target.value) }, empty ? h('option', { value: '' }, empty) : null, list.map(([v, t]) => h('option', { value: v, selected: v === value || null }, t))));
      const area = [st.room, ...st.levels, ...extrasOf()].filter(Boolean).reduce((a, b) => a + WalkPlan.area(b), 0), count = 1 + st.levels.length + extrasOf().length;
      const layout = `${st.scope}|${st.scope === 'raum' ? 'offen' : st.mode}`;
      out.push(h('h4', { style: { marginTop: '0' } }, '🧩 Aufteilung ', h('span.muted.small', `${count} ${count === 1 ? 'Raum' : 'Räume'}, ${Math.round(area)} m²`)),
        h('select', { style: { width: '100%' }, onchange: (e) => setLayout(e.target.value) }, st.custom ? h('option', { value: '', selected: true }, 'Eigene Aufteilung') : null, LAYOUTS.map(([v, t]) => h('option', { value: v, selected: (!st.custom && v === layout) || null }, t))));
      if (st.custom) out.push(h('button.btn.small', { style: { marginTop: '8px' }, onclick: () => setLayout(layout) }, '↺ Wieder automatisch'));
      const warn = [...st.warnings, ...st.shapeWarn];
      if (warn.length) out.push(h('div.notice.warn', { style: { marginTop: '10px' } }, warn.map((w) => h('div', w))));

      if (st.sel && st.sel.startsWith('l:')) {
        const [a, b] = st.sel.slice(2).split('|'), l = st.links.find((x) => x.a === a && x.b === b);
        if (l) {
          const set = (o) => { remember(); Object.assign(l, o); if (o.kind) { if (o.kind === 'wand') st.closedWalls.add(pairKey(a, b)); else st.closedWalls.delete(pairKey(a, b)); } reshape(); };
          out.push(h('h4', '🚪 Verbindung'), h('p.muted.small', `${nameOf(a)} ↔ ${nameOf(b)}`), pick('Art', LINKS, l.kind, (v) => set({ kind: v })));
          if (l.kind === 'tuer') {
            const list = (st.gtaDoors.length ? st.gtaDoors : [{ name: INNER }]).map((d) => [d.name, d.bbMax ? `${d.name} (${n2(d.bbMax[0] - d.bbMin[0])} × ${n2(d.bbMax[2] - d.bbMin[2])} m)` : d.name]);
            if (!list.some(([v]) => v === (l.door || INNER))) list.unshift([l.door || INNER, l.door || INNER]);
            out.push(pick('GTA-Tür', list, l.door || INNER, (v) => set({ door: v })), pick('Türangel', [['l', 'links'], ['r', 'rechts']], l.hingeRight ? 'r' : 'l', (v) => set({ hingeRight: v === 'r' })));
          }
          if (l.kind === 'durchgang' || l.kind === 'tuer') {
            const w = l.u1 - l.u0, lo = l.lo + w / 2, hi = l.hi - w / 2;
            const slider = (label, value, min, max, key) => { const v = h('span.mono', key === 'w' ? `${n2(value)} m` : ''); let was = null; return h('label.pos-row', h('span', label, ' ', v), h('input', { type: 'range', min, max, step: 0.05, value, oninput: (e) => { was = was || snapshot(); if (key === 'w') v.textContent = `${n2(Number(e.target.value))} m`; }, onchange: (e) => { remember(was); l[key] = Number(e.target.value); reshape(); } })); };
            if (hi - lo > 0.1) out.push(slider('Verschieben', (l.u0 + l.u1) / 2, lo, hi, 'at'));
            if (l.kind === 'durchgang' && l.hi - l.lo > 0.8) out.push(slider('Breite', w, 0.7, l.hi - l.lo, 'w'));
          }
          return out;
        }
      }
      const b = st.sel && boxOf(st.sel);
      if (b) {
        const id = st.sel, main = isMain(id), x = main ? null : b;
        const upd = (f, o) => { remember(); f(); reshape(o || { snap: id, sides: [] }); };
        const wide = b.left + b.right, deep = b.back - b.front;
        out.push(h('h4', '▢ ', nameOf(id)));
        if (x) out.push(h('div.field', h('label', 'Name'), h('input', { type: 'text', value: x.name || '', placeholder: nameOf(id), maxlength: 24, onchange: (e) => { x.name = e.target.value.trim(); st.custom = true; st.touched = true; drawPlan(); drawPanel(); } })));
        out.push(num('Breite (m)', () => wide, (v) => upd(() => { b.right = Math.max(1, v) - b.left; })), num('Tiefe (m)', () => deep, (v) => upd(() => { b.back = b.front + Math.max(1, v); })));
        if (x) {
          out.push(num('Höhe (m)', () => x.height, (v) => upd(() => { x.height = v; x.fixed = true; })),
            num('Drehung (Grad)', () => x.turn || 0, (v) => upd(() => {
              // Um die Raummitte drehen
              const [cx, cy] = WalkPlan.spin((x.right - x.left) / 2, (x.front + x.back) / 2, x.turn || 0), [nx, ny] = WalkPlan.spin(cx, cy, -v);
              Object.assign(x, { turn: v, left: wide / 2 - nx, right: wide / 2 + nx, front: ny - deep / 2, back: ny + deep / 2 });
            }), 1, 'grad'),
            pick('Boden', FLOORS, x.floor || '', (v) => { x.floor = v; }, 'wie im ganzen Haus'), pick('Wände', WALLS, x.walls || '', (v) => { x.walls = v; }, 'wie im ganzen Haus'));
          if (st.presets.length) out.push(pick('Möbel', st.presets.map((p) => [p.id, `${p.icon} ${p.name}`]), x.furniture || '', (v) => { x.furniture = v; }, 'Leer lassen'));
        } else if (st.presets.length) out.push(pick('Möbel', st.presets.map((p) => [p.id, `${p.icon} ${p.name}`]), st.furniture[Number(id.slice(1))] || '', (v) => { st.furniture[Number(id.slice(1))] = v; }, 'Leer lassen'));
        out.push(h('div.row.gap-s.wrap', { style: { marginTop: '10px' } },
          h('button.btn.small', { onclick: () => split(id, false), title: 'Neue Wand von vorn nach hinten' }, '⬌ Links/rechts teilen'), h('button.btn.small', { onclick: () => split(id, true), title: 'Neue Wand von links nach rechts' }, '⬍ Vorn/hinten teilen'),
          x ? h('button.btn.small.danger', { onclick: () => removeRoom(id) }, '🗑 Raum löschen') : null));
        if (main) out.push(h('p.muted.small', id === 'e0' ? 'Dieser Raum liegt hinter der Haustür und bleibt immer da. Höhe, Boden und Wände stellst du in der 3D-Ansicht ein.' : 'Hier kommt die Treppe an, darum bleibt dieser Raum immer da.'));
        return out;
      }
      out.push(h('h4', 'So geht’s'), h('ul.walk-help.small',
        h('li', 'Raum anklicken: einstellen, teilen oder löschen'), h('li', 'Kante ziehen: Raum größer oder kleiner machen – rastet an der Hauswand ein'), h('li', 'Raum ziehen: verschieben'),
        h('li', 'Auf freier Fläche aufziehen: neuer Raum'), h('li', 'Punkt zwischen zwei Räumen anklicken: offen, Durchgang, Tür oder Wand'), h('li', 'Mausrad: zoomen · Rechte Maustaste: verschieben')),
      h('p.muted.small', 'Die graue Fläche ist das Haus von oben: Nur dort ist genug Platz unter dem Dach.'));
      return out;
    }

    function setLayout(v) {
      if (!v) return;
      const [scope, mode] = v.split('|');
      remember();
      Object.assign(st, { scope, mode, custom: false, touched: false, sel: null, links: [], extras: null }); st.closedWalls.clear();
      measure(true);
    }

    const marks = () => {
      const same = (d) => st.door && Math.hypot(...d.pos.map((v, i) => v - st.door.pos[i])) < 0.4;
      V.worldMark({
        doors: [...st.doors.filter((d) => !same(d)), ...(st.door ? [{ ...st.door, active: true }] : [])],
        windows: st.win ? st.windows : [], room: st.room, door: st.door, levels: st.levels, stairs: st.stairs, extras: extrasOf(),
      });
      drawPlan();
    };

    /** Zurück zur Originaltür: ihre eigene Größe nehmen, nicht die der GTA-Tür. */
    function ownSize() {
      const d = st.door, own = d && st.doors.find((x) => !x.auto && !!x.double === !!d.double && Math.hypot(...x.pos.map((v, i) => v - d.pos[i])) < 0.4);
      if (own) { d.w = own.w; d.h = own.h; }
    }

    /** Ein oder zwei Flügel. Wird aus einer breiten Doppeltür eine einzelne, bleibt der linke Flügel; beim Zurückschalten kommt die ganze Tür wieder. */
    function setDouble(on) {
      const d = st.door; if (!d) return;
      const shift = (dx) => { d.pos = [d.pos[0] - d.dir[1] * dx, d.pos[1] + d.dir[0] * dx, d.pos[2]]; shiftRooms(dx); };
      if (!on && d.w > 1.5) { st.whole = { w: d.w, dx: d.w / 4 }; shift(-d.w / 4); d.w /= 2; }
      else if (on && st.whole) { shift(st.whole.dx); d.w = st.whole.w; st.whole = null; }
      d.double = on;
      measure();
    }

    /** Tür entlang der Wand (dx, nach rechts von außen gesehen) oder in der Höhe (dz) verschieben – die Raumwände bleiben stehen. */
    function nudge(dx, dz) {
      const d = st.door; if (!d) return;
      d.pos = [d.pos[0] - d.dir[1] * dx, d.pos[1] + d.dir[0] * dx, d.pos[2] + dz];
      shiftRooms(dx); if (st.room) st.room.height -= dz;
      marks(); later();
    }
    const later = () => { clearTimeout(fitTimer); fitTok++; st.measuring = true; fitTimer = setTimeout(measure, 450); };

    // ---------------------------------------------------------------- Einstellungen

    function drawPanel() {
      if (st.step !== 'world') return;
      setView(st.door && st.room && st.kind === 'haus' ? st.view : '3d');
      if (st.view === 'plan') { const y = panel.scrollTop; goBtn.style.display = ''; panel.replaceChildren(...planPanel().filter(Boolean)); panel.scrollTop = y; return; }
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
        out.push(h('div.notice.info', st.looking ? '⏳ Türen werden gesucht …' : st.arch
          ? 'Hier war keine passende Stelle für eine Tür zu finden. Klicke im 3D-Bild auf die Wand, in die die Tür soll.'
          : 'Klicke im 3D-Bild auf die Wand des Gebäudes, in die die Tür soll.'));
        panel.replaceChildren(...out);
        return;
      }
      const room = st.room;
      const roomSet = (key) => (v) => { st.touched = true; room[key] = v; if (st.kind !== 'haus') return; if (extrasOf().length) { st.custom = true; clearTimeout(fitTimer); fitTok++; st.measuring = true; fitTimer = setTimeout(() => reshape({ snap: 'e0', sides: [] }), 450); } else later(); };      // Etagen und Treppe hängen vom Raum ab
      out.push(
        h('div.field', h('label', 'Name'), nameIn),
        st.doors.length ? h('div.field', h('label', st.doors.every((d) => d.auto) ? 'Mögliche Stellen' : 'Gefundene Türen'), h('div.row.gap-s.wrap', st.doors.map((d, i) => h(`button.btn.small${Math.hypot(...d.pos.map((v, k) => v - st.door.pos[k])) < 0.4 ? '.primary' : ''}`, { onclick: () => chooseDoor(d, true) }, `Tür ${i + 1}${d.double ? ' (doppelt)' : ''}`)))) : null,
        h('p.muted.small', (!st.door.auto ? '' : st.doors.some((d) => Math.hypot(...d.pos.map((v, k) => v - st.door.pos[k])) < 0.4) ? 'Hier ist keine Tür zu erkennen, darum hat das Tool eine passende freie Wand gesucht. ' : 'Hier kommt eine neue Tür in die Wand. ')
          + 'Andere Stelle? Einfach im 3D-Bild auf die Wand klicken.'),
        st.measuring ? h('p.muted.small', '⏳ Innenraum wird eingemessen …') : null,
        st.warnings.length || st.shapeWarn.length ? h('div.notice.warn', [...st.warnings, ...st.shapeWarn].map((w) => h('div', w))) : null,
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
          ? h('label.pos-row', h('span', 'Wie viele Etagen?'), h('select', { onchange: (e) => { st.floors = Number(e.target.value); if (extrasOf().length) { st.custom = false; st.touched = false; } measure(true); } },
            Array.from({ length: Math.max(st.maxFloors, n) }, (_, i) => h('option', { value: i + 1, selected: i + 1 === n || null }, i ? `${i + 1} Etagen mit Treppe` : 'Nur Erdgeschoss'))))
          : h('p.muted.small', st.measuring ? '⏳ Etagen werden gezählt …' : 'Hier passt nur eine Etage hinein.'),
          n > 1 ? h('p.muted.small', `Gelb im Bild: das Treppenhaus. ${n > 4 ? 'Jede Etage kostet im Spiel etwas Leistung.' : 'Jede Etage ist ein eigener Raum.'}`) : null);
      }
      if (room) {
        if (st.kind === 'haus') {
          const n = extrasOf().length, all = [room, ...st.levels, ...extrasOf()].reduce((a, b) => a + WalkPlan.area(b), 0);
          out.push(h('h4', '🧩 Räume ', h('span.muted.small', st.extras === null ? '' : `${1 + st.levels.length + n} ${n + st.levels.length ? 'Räume' : 'Raum'}, ${Math.round(all)} m²`)),
            h('select', { style: { width: '100%' }, onchange: (e) => setLayout(e.target.value) }, st.custom ? h('option', { value: '', selected: true }, 'Eigene Aufteilung') : null,
              LAYOUTS.map(([v, t]) => h('option', { value: v, selected: (!st.custom && v === `${st.scope}|${st.scope === 'raum' ? 'offen' : st.mode}`) || null }, t))),
            h('button.btn.small', { style: { marginTop: '8px' }, onclick: () => { setView('plan'); openPlan(); } }, '📐 Grundriss öffnen: Räume ändern, teilen, verbinden'),
            n ? h('p.muted.small', 'Lila = Raum hinter der Haustür, blau = weitere Räume.') : null);
        }
        out.push(h('h4', st.kind === 'haus' && extrasOf().length ? '📐 Eingangsraum ' : '📐 Raum ', h('span.muted.small', `${n2(room.left + room.right)} × ${n2(room.back - room.front)} m, ${n2(room.height)} m hoch`)),
          h('p.muted.small', 'Automatisch eingemessen (lila Kasten). Nur ändern, wenn er nicht passt.'),
          slide('Nach links', () => room.left, roomSet('left'), 0.4, 16, 0.05),
          slide('Nach rechts', () => room.right, roomSet('right'), 0.4, 16, 0.05),
          slide('Tiefe', () => room.back, roomSet('back'), 1, 18, 0.05),
          slide('Raumhöhe', () => room.height, roomSet('height'), 1.8, 3.5, 0.01),
          st.touched ? h('button.btn.small', { onclick: () => { st.touched = false; st.custom = false; measure(true); } }, '↺ Wieder automatisch') : null);
      }
      out.push(h('h4', '🎨 Innen'),
        select('Wände', WALLS, 'walls'), select('Boden', FLOORS, 'floor'), select('Decke', CEILINGS, 'ceiling'),
        check('Licht an der Decke', 'light'),
        check(st.steps.length ? `Stufen vor der Tür (${st.steps.length})` : 'Stufen vor der Tür (hier nicht nötig)', 'stepsOn'),
        st.windows.length ? check(`Fenster durchsichtig machen (${st.windows.length} gefunden)`, 'win', () => { if (st.levels.length) measure(); else marks(); }) : null);
      if (room && st.presets.length) {
        const all = st.levels.length + 1;
        out.push(h('h4', '🛋 Einrichtung'), ...Array.from({ length: all }, (_, i) => h('label.pos-row', h('span', all > 1 ? (extrasOf().length ? nameOf(`e${i}`) : i ? `Etage ${i + 1}` : 'Erdgeschoss') : 'Möbel'),
          h('select', { onchange: (e) => { st.furniture[i] = e.target.value; } }, h('option', { value: '' }, 'Leer lassen'),
            st.presets.map((p) => h('option', { value: p.id, selected: st.furniture[i] === p.id || null }, `${p.icon} ${p.name}`))))),
        extrasOf().length ? h('p.muted.small', 'Möbel für die anderen Räume: im Grundriss den Raum anklicken.') : null,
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
        extras: st.kind === 'haus' ? extrasOf() : [], links: st.kind === 'haus' ? st.links : [],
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
