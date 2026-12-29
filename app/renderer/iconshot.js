'use strict';
// Bilder aus der 3D-Ansicht: freigestellte PNGs für Inventar, Kleiderladen, Autohaus usw. – einzeln oder alle auf einmal.
// Ein Eintrag: { name (Dateiname), label, main, overlay?, extras? } – dieselben Beschreibungen wie für die 3D-Vorschau.

const IconShot = (() => {
  const { h, call, toast, modal } = UI;
  const FORMATS = { square: ['Quadrat', 1], wide: ['Breit (16:9)', 16 / 9], tall: ['Hoch (3:4)', 3 / 4] };
  const opt = { size: 512, format: 'square', bg: '', color: '#1c2131', effect: 'none', margin: 6 };

  async function viewer() {
    if (!window.Viewer3D) await new Promise((r) => window.addEventListener('viewer3d-ready', r, { once: true }));
    return window.Viewer3D;
  }

  /** Aufnahme (nur das Objekt, ringsum durchsichtig) in das fertige Bild setzen: Rand, Hintergrund, Schatten oder Umriss. */
  function compose(shot, o, long = o.size) {
    const ratio = FORMATS[o.format][1];
    const w = Math.round(ratio >= 1 ? long : long * ratio), hh = Math.round(ratio >= 1 ? long / ratio : long);
    const c = document.createElement('canvas'); c.width = w; c.height = hh;
    const g = c.getContext('2d'); g.imageSmoothingQuality = 'high';
    if (o.bg) { g.fillStyle = o.color; g.fillRect(0, 0, w, hh); }
    const line = o.effect === 'outline' ? Math.max(2, Math.round(long / 90)) : 0, pad = Math.round((Math.min(w, hh) * o.margin) / 100) + line;
    const k = Math.min((w - 2 * pad) / shot.width, (hh - 2 * pad) / shot.height);
    const dw = shot.width * k, dh = shot.height * k, x = (w - dw) / 2, y = (hh - dh) / 2;
    if (line) {
      const s = document.createElement('canvas'); s.width = w; s.height = hh;
      const q = s.getContext('2d'); q.imageSmoothingQuality = 'high';
      for (let i = 0; i < 24; i++) q.drawImage(shot, x + Math.cos((i / 12) * Math.PI) * line, y + Math.sin((i / 12) * Math.PI) * line, dw, dh);
      q.globalCompositeOperation = 'source-in'; q.fillStyle = '#fff'; q.fillRect(0, 0, w, hh);
      g.drawImage(s, 0, 0);
    }
    if (o.effect === 'shadow') { g.shadowColor = 'rgba(0,0,0,.55)'; g.shadowBlur = long / 26; g.shadowOffsetY = long / 60; }
    g.drawImage(shot, x, y, dw, dh);
    return c;
  }

  const bytes = (canvas) => new Promise((r) => canvas.toBlob(async (b) => r(new Uint8Array(await b.arrayBuffer())), 'image/png'));
  const safe = (n) => String(n || 'bild').trim().replace(/[<>:"/\\|?*\x00-\x1f]/g, '_').replace(/[. ]+$/, '') || 'bild';

  /**
   * items: alle Einträge des Bereichs, index: der gerade gezeigte, dir: übliche Blickrichtung,
   * body: Text für den Schalter „Körper mit zeigen“ (Kleidung; die Extras sind dann der Körper), onClose: Bereich neu zeichnen.
   */
  async function open({ items, index = 0, dir = [0.75, 0.3, -0.85], views, body = null, note = null, before = null, onClose }) {
    const V = await viewer();
    let cur = Math.max(0, index), alive = true, running = false, timer = 0, my = 0, withBody = false;
    const cache = new Map();
    const glb = (s) => {
      const key = JSON.stringify(s);
      if (!cache.has(key)) { if (cache.size > 24) cache.delete(cache.keys().next().value); cache.set(key, window.api.invoke('model:preview', s).then((r) => { if (!r.ok) { cache.delete(key); throw new Error(r.error); } return r.data.glb; })); }
      return cache.get(key);
    };
    const status = h('div.viewer-status', '3D wird erstellt …');
    const views3 = views || [['Schräg', dir], ['Von vorn', [0, 0.12, -1]], ['Seite', [1, 0.12, 0]], ['Von hinten', [0.75, 0.3, 0.85]]];
    const box = h('div.viewer.icon-view', status, h('div.viewer-bar', views3.map(([label, d]) => h('button.btn.small', { onclick: () => { V.view(...d); soon(); } }, label))));
    const out = h('canvas.icon-out'), info = h('div.muted.small');
    const nameIn = h('input', { type: 'text', value: items[cur].name });
    const pick = items.length > 1 ? h('select', { onchange: (e) => { cur = Number(e.target.value); nameIn.value = items[cur].name; show(true); } }, items.map((x, i) => h('option', { value: i, selected: i === cur || null }, x.label || x.name))) : null;
    const progress = h('div.icon-progress.hidden', h('span'), h('div.bar', h('div')));

    async function load(it) {
      if (before) before(V, it);
      const [m, o, ...ex] = await Promise.all([glb(it.main), it.overlay ? glb(it.overlay) : null, ...(it.extras || []).map(glb)]);
      if (!alive) return false;
      await V.load(m, { keepCamera: true });
      if (o) await V.loadOverlay(o, { keepCamera: true }); else V.clearOverlay();
      await V.setExtras(ex);
      return alive;
    }
    const shoot = (o, long) => V.snapshot({ size: Math.min(2048, Math.round((long || o.size) * 1.5)), extras: !body || withBody });
    const soon = () => { clearTimeout(timer); timer = setTimeout(preview, 140); };
    function preview() {
      if (!alive || running) return;
      const shot = shoot(opt, 420);
      if (!shot) return;
      const c = compose(shot, opt, 420);
      out.width = c.width; out.height = c.height; out.getContext('2d').drawImage(c, 0, 0);
      out.classList.toggle('clear', !opt.bg);
      const f = FORMATS[opt.format][1];
      info.textContent = `${Math.round(f >= 1 ? opt.size : opt.size * f)} × ${Math.round(f >= 1 ? opt.size / f : opt.size)} Pixel · PNG`;
    }
    async function show(keepCamera) {
      const t = ++my;
      status.textContent = '3D wird erstellt …'; status.classList.remove('err');
      try {
        if (!await load(items[cur]) || t !== my) return;
        if (!keepCamera) V.view(...dir);
        status.textContent = 'Drehe das Objekt mit der Maus, wie es auf dem Bild sein soll.';
        soon();
      } catch (e) { if (t !== my || !alive) return; status.textContent = `Das geht mit dieser Datei nicht: ${e.message}`; status.classList.add('err'); }
    }

    async function saveOne() {
      const shot = shoot(opt);
      if (!shot) { toast('Es ist noch nichts zu sehen.', 'warn'); return; }
      const f = await call('icon:save', { name: `${safe(nameIn.value)}.png`, data: await bytes(compose(shot, opt)) });
      if (f) toast(`Gespeichert: ${f}`);
    }
    async function saveAll() {
      const folder = await call('icon:folder');
      if (!folder) return;
      running = true;
      const failed = [], used = new Set(); let done = 0;
      const [text, bar] = [progress.firstChild, progress.querySelector('.bar div')];
      progress.classList.remove('hidden');
      buttons(true);
      for (const it of items) {
        if (!alive || !running) break;
        text.textContent = `${done + failed.length + 1} von ${items.length}: ${it.label || it.name}`;
        bar.style.width = `${((done + failed.length) / items.length) * 100}%`;
        try {
          if (!await load(it)) break;
          const shot = shoot(opt);
          if (!shot) throw new Error('nichts zu sehen');
          let n = safe(it.name); for (let i = 2; used.has(n.toLowerCase()); i++) n = `${safe(it.name)}_${i}`;
          used.add(n.toLowerCase());
          const r = await window.api.invoke('icon:save', { folder, name: `${n}.png`, data: await bytes(compose(shot, opt)) });
          if (!r.ok) throw new Error(r.error);
          done++;
        } catch (e) { failed.push(`${it.label || it.name}: ${e.message}`); }
      }
      const stopped = !running;
      running = false;
      if (!alive) return;
      progress.classList.add('hidden'); buttons(false);
      show(true);
      modal({
        title: stopped ? 'Angehalten' : '✓ Bilder fertig',
        body: h('div', h('p', `${done} ${done === 1 ? 'Bild' : 'Bilder'} gespeichert in `, h('code', folder)), failed.length ? h('div.notice.warn', h('b', 'Nicht möglich:'), h('ul', failed.slice(0, 15).map((x) => h('li', x))), failed.length > 15 ? `… und ${failed.length - 15} weitere` : null) : null),
        buttons: [{ label: '📂 Ordner öffnen', onClick: () => call('shell:open', { target: folder }) }, { label: 'OK', primary: true }],
      });
    }

    const seg = (key, list) => {
      const row = h('div.row.gap-s.wrap');
      const draw = () => { row.innerHTML = ''; row.append(...list.map(([v, label]) => h(`button.btn.small${opt[key] === v ? '.primary' : ''}`, { onclick: () => { opt[key] = v; draw(); soon(); } }, label))); };
      draw(); return row;
    };
    const colorIn = h('input', { type: 'color', value: opt.color, oninput: (e) => { opt.color = e.target.value; soon(); } });
    const bgBox = h('input', { type: 'checkbox', checked: !!opt.bg || null, onchange: (e) => { opt.bg = e.target.checked ? 'color' : ''; soon(); } });
    const side = h('div.icon-side',
      h('div.icon-frame', out), info,
      pick ? h('div.field', h('label', 'Was'), pick) : null,
      h('div.field', h('label', 'Größe'), seg('size', [[128, '128'], [256, '256'], [512, '512'], [1024, '1024']])),
      h('div.field', h('label', 'Form'), seg('format', Object.entries(FORMATS).map(([k, [l]]) => [k, l]))),
      h('div.field', h('label', 'Umrandung'), seg('effect', [['none', 'Keine'], ['shadow', 'Schatten'], ['outline', 'Weißer Rand']])),
      h('label.check', bgBox, h('span', 'Farbiger Hintergrund '), colorIn),
      body ? h('label.check', h('input', { type: 'checkbox', onchange: (e) => { withBody = e.target.checked; soon(); } }), h('span', body)) : null,
      note ? h('p.muted.small', note) : null,
      h('div.field', h('label', 'Dateiname'), nameIn), progress);
    box.addEventListener('pointerup', soon); box.addEventListener('wheel', soon); box.addEventListener('pointermove', (e) => { if (e.buttons) soon(); });

    const m = modal({
      title: '📷 Bild aus der 3D-Ansicht', wide: true, body: h('div.icon-shot', box, side),
      buttons: [
        { label: 'Schließen' },
        ...(items.length > 1 ? [{ label: `🖼 Alle ${items.length} speichern …`, onClick: async () => { if (running) { running = false; return true; } await saveAll(); return true; } }] : []),
        { label: '💾 Dieses Bild speichern', primary: true, onClick: async () => { if (!running) await saveOne(); return true; } },
      ],
      onClose: () => { alive = false; running = false; clearTimeout(timer); if (onClose) onClose(); },
    });
    const foot = [...m.box.querySelectorAll('.modal-foot button')];
    function buttons(on) {
      foot[foot.length - 1].disabled = on;
      if (pick) pick.disabled = on;
    }
    // Während „Alle speichern“ läuft, ist der Dialog gesperrt – deshalb ein eigener Knopf zum Anhalten
    progress.append(h('button.btn.small', { onclick: () => { running = false; } }, 'Anhalten'));
    V.mount(box); V.setGround('main'); V.setMainOffset(0, 0, 0, 1);
    await show(false);
  }

  /** Knopf für die Leiste unter der 3D-Ansicht */
  const button = (cfg) => h('button.btn.small', { title: 'Freigestelltes Bild speichern, z. B. für Inventar, Laden oder Autohaus', onclick: () => open(cfg()) }, '📷 Bild');

  return { open, button, compose, _opt: opt };
})();
