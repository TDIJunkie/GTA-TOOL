'use strict';
// Kleine UI-Helfer: Elemente bauen, Toasts, Modals, Busy-Anzeige, IPC-Aufrufe

const UI = (() => {
  /** h('div.class#id', {attrs}, ...kinder) */
  function h(tag, attrs, ...children) {
    const m = tag.match(/^([a-z0-9]+)?((?:[.#][\w-]+)*)$/i);
    const el = document.createElement(m[1] || 'div');
    (m[2].match(/[.#][\w-]+/g) || []).forEach((p) => {
      if (p[0] === '.') el.classList.add(p.slice(1)); else el.id = p.slice(1);
    });
    if (attrs && (typeof attrs !== 'object' || attrs instanceof Node || Array.isArray(attrs))) {
      children.unshift(attrs);
      attrs = null;
    }
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === null || v === undefined || v === false) continue;
      if (k.startsWith('on')) el.addEventListener(k.slice(2).toLowerCase(), v);
      else if (k === 'html') el.innerHTML = v;
      else if (k === 'style' && typeof v === 'object') Object.assign(el.style, v);
      else el.setAttribute(k, v === true ? '' : v);
    }
    for (const c of children.flat(Infinity)) {
      if (c === null || c === undefined || c === false) continue;
      el.append(c instanceof Node ? c : document.createTextNode(String(c)));
    }
    return el;
  }

  function toast(text, type = 'ok', ms = 4500) {
    const t = h('div.toast', { title: 'Anklicken zum Schließen', onclick: () => { if (!String(getSelection())) t.remove(); } }, text);
    if (type !== 'ok') t.classList.add(type);
    document.getElementById('toasts').append(t);
    setTimeout(() => t.remove(), type === 'error' ? Math.max(ms, 8000) : ms);
  }

  let busyCount = 0;
  function busy(text) {
    busyCount++;
    document.getElementById('busy-text').textContent = text || 'Bitte warten …';
    document.getElementById('busy-bar').style.width = '0%';
    document.getElementById('busy').classList.remove('hidden');
  }
  function done() {
    busyCount = Math.max(0, busyCount - 1);
    if (!busyCount) document.getElementById('busy').classList.add('hidden');
  }
  function progress(data) {
    if (!busyCount) return;
    if (data.text) document.getElementById('busy-text').textContent = data.text;
    if (data.percent >= 0) document.getElementById('busy-bar').style.width = `${data.percent}%`;
  }

  /** Ruft den Hauptprozess auf. Fehler werden als Toast gezeigt und als null zurückgegeben. */
  async function call(channel, args, { busyText, quiet } = {}) {
    if (busyText) busy(busyText);
    try {
      const r = await window.api.invoke(channel, args);
      if (!r.ok) {
        if (!quiet) { if (String(r.error).includes('\n')) problem(r.error); else toast(r.error, 'error'); }
        return null;
      }
      return r.data;
    } finally {
      if (busyText) done();
    }
  }

  function modal({ title, body, buttons = [], wide = false, onClose }) {
    const root = document.getElementById('modal-root');
    let closed = false;
    const close = () => { if (closed) return; closed = true; back.remove(); document.removeEventListener('keydown', onKey); onClose && onClose(); };
    // Esc schließt nur den obersten Dialog (nicht alle, die übereinander liegen) und nicht, während gerade gearbeitet wird
    const onKey = (e) => { if (e.key === 'Escape' && root.lastElementChild === back && !running && !busyCount) { e.stopImmediatePropagation(); close(); } };
    let running = false;
    const foot = buttons.length
      ? h('div.modal-foot', buttons.map((b) => h(`button.btn${b.primary ? '.primary' : ''}${b.danger ? '.danger' : ''}`, {
        onclick: async () => {
          if (running) return;   // Doppelklick: Aktion nicht zweimal ausführen
          running = true;
          try { const keep = b.onClick ? await b.onClick(close) : false; if (keep !== true) close(); } finally { running = false; }
        },
      }, b.label)))
      : null;
    const box = h(`div.modal${wide ? '.wide' : ''}`,
      h('div.modal-head', h('h2', title), h('button.btn.ghost.small', { onclick: close, title: 'Schließen' }, '✕')),
      h('div.modal-body', body),
      foot);
    const back = h('div.modal-back', { onmousedown: (e) => { if (e.target === back) close(); } }, box);
    root.append(back);
    document.addEventListener('keydown', onKey);
    return { close, box };
  }

  /** Fehler mit mehreren Punkten („Überschrift\n• …\n• …“) in Ruhe lesbar anzeigen. */
  function problem(text) {
    const [head, ...rest] = String(text).split('\n').filter(Boolean);
    const [title, more] = head.split(' – ');
    modal({
      title: `⚠ ${title}`,
      body: h('div', more ? h('p', more[0].toUpperCase() + more.slice(1)) : null, h('div.notice.warn', h('ul', rest.map((x) => h('li', x.replace(/^• /, '')))))),
      buttons: [{ label: 'Schließen', primary: true }],
    });
  }

  function confirm(title, text, okLabel = 'OK', { danger = false } = {}) {
    return new Promise((resolve) => {
      let answered = false;
      modal({
        title,
        body: h('p', text),
        buttons: [
          { label: 'Abbrechen', onClick: () => { answered = true; resolve(false); } },
          { label: okLabel, primary: !danger, danger, onClick: () => { answered = true; resolve(true); } },
        ],
        onClose: () => { if (!answered) resolve(false); },
      });
    });
  }

  /** Sieht der Name nach einer Material-Map aus (nicht nach einer Farbtextur)? */
  const isMapName = (n) => /_(n|s|h|nm|nrm|am|dpal|pal)$|_(normal|spec|bump|height)(_|$)/i.test(String(n || ''));

  /**
   * Dialog: Farbtextur und Material-Maps (Normal, Occlusion, Specular, Roughness, Metallic, Displacement, Opacity) einbauen.
   * also: weitere Dateien, die dieselben Bilder bekommen ([{ file, maxSize, detailFile }], z. B. die +hi-Texturdatei einer Waffe).
   * scope: Modelle, die diese Texturdatei benutzen (nur deren Materialien werden angepasst; leer = selbst suchen).
   * detailFile: unbearbeitete Texturdatei, aus der bei kachelbaren Materialien Kanten und Gravuren übernommen werden.
   * models: Modelldateien, deren Materialien angepasst werden sollen (leer = Ordner der Texturdatei durchsuchen).
   * mapsInModel: Maps ins Modell einbetten (Kleidung: gilt dann für alle Farbvarianten).
   * Liefert das Ergebnis des Backends oder null.
   */
  function mapsDialog({ file, name, models = [], mapsInModel = false, scope = [], also = [], maxSize = 0, detailFile = null, title, hint }) {
    const kinds = [
      { key: 'color', label: 'Farbtextur (Base Color)', icon: '🎨', info: 'Ersetzt die Farbe. Leer lassen = Farbe bleibt, wie sie ist.' },
      { key: 'normal', label: 'Normal-Map', icon: '🟪', info: 'Feine Oberflächen-Details (Beulen, Nähte, Fugen).' },
      { key: 'occlusion', label: 'Occlusion-Map (AO)', icon: '🌑', info: 'Schatten in Fugen und Ecken. Hell = frei, dunkel = verdeckt.' },
      { key: 'specular', label: 'Specular-Map', icon: '✨', info: 'Wie stark die Fläche glänzt.' },
      { key: 'roughness', label: 'Roughness-Map', icon: '🪨', info: 'Hell = rau/matt, dunkel = glatt.' },
      { key: 'metallic', label: 'Metallic-Map', icon: '🔩', info: 'Hell = Metall.' },
      { key: 'height', label: 'Displacement-Map', icon: '⛰', info: 'Höhe/Tiefe – wirkt bei Parallax-Materialien.' },
      { key: 'opacity', label: 'Opacity-Map', icon: '🔳', info: 'Weiß = sichtbar, schwarz = durchsichtig.' },
    ];
    const maps = {};
    let flip = false;
    let ao = 80;
    // Dateinamen aus Texturprogrammen (Substance, Poly Haven, Blender …) der passenden Map zuordnen
    const guess = (p) => {
      const n = base(p).toLowerCase().replace(/\.[^.]+$/, '');
      const has = (re) => new RegExp(`(^|[^a-z])(${re})([^a-z]|$)`).test(n);
      if (has('normal(gl|dx|opengl|directx)?|nor|nrm|norm|n')) return 'normal';
      if (has('ao|occlusion|ambientocclusion|occ')) return 'occlusion';
      if (has('roughness|rough|r')) return 'roughness';
      if (has('metallic|metalness|metal|m')) return 'metallic';
      if (has('specular|spec|s')) return 'specular';
      if (has('height|displacement|disp|h')) return 'height';
      if (has('opacity|alpha|mask')) return 'opacity';
      if (has('basecolor|base|color|colour|albedo|diffuse|diff|col|d|farbe')) return 'color';
      return null;
    };
    return new Promise((resolve) => {
      let result = null;
      const rows = h('div.list');
      const aoVal = h('span.mono', `${ao} %`);
      const aoRow = h('label.row.gap-s', { style: { marginTop: '8px', alignItems: 'center' } }, 'Stärke der Occlusion',
        h('input', { type: 'range', min: 10, max: 100, step: 5, value: ao, style: { flex: '1', maxWidth: '260px' }, oninput: (e) => { ao = Number(e.target.value); aoVal.textContent = `${ao} %`; } }), aoVal);
      // Kachelbares Material (Gold, Holz, Carbon …) oder fertige, zur UV-Aufteilung passende Textur
      const tileBox = h('input', { type: 'radio', name: 'mapsart', onchange: () => draw() });
      const uvBox = h('input', { type: 'radio', name: 'mapsart', checked: true, onchange: () => draw() });
      const tileSel = h('select', { style: { minWidth: '0' } }, [1, 2, 3, 4, 6, 8, 12].map((n) => h('option', { value: n, selected: n === 3 || null }, `${n}×`)));
      const keepBox = h('input', { type: 'checkbox', checked: true });
      const tileRow = h('div.row.gap-s.wrap', { style: { alignItems: 'center', margin: '4px 0 0 24px' } }, h('span.small', 'Muster wiederholen'), tileSel,
        h('label.check.small', { style: { marginTop: '0' } }, keepBox, 'Details behalten (Kanten, Gravuren, vorhandene Normal-Map)'));
      const kindBox = h('div', { style: { marginBottom: '8px' } },
        h('label.check', uvBox, h('span', 'Fertige Textur ', h('span.muted.small', '– passt genau zur Aufteilung dieser Textur'))),
        h('label.check', tileBox, h('span', 'Kachelbares Material ', h('span.muted.small', '– z. B. Gold, Holz, Carbon von Poliigon, Poly Haven, ambientCG'))),
        tileRow);
      const flipBox = h('input', { type: 'checkbox', onchange: (e) => { flip = e.target.checked; } });
      const several = async () => {
        const list = await call('dialog:open', { kind: 'images' });
        if (!list || !list.length) return;
        const left = [];
        for (const p of list) {
          const k = guess(p);
          if (!k || maps[k]) { left.push(base(p)); continue; }
          maps[k] = p;
          if (/poliigon|polyhaven|poly_haven|ambientcg|seamless|tileable|kachel|[_-][124816]+k([_.-]|$)/i.test(base(p))) tileBox.checked = true;
          if (k === 'normal' && /gl|opengl/i.test(base(p).replace(/^.*nor/i, ''))) { flip = true; flipBox.checked = true; }
        }
        draw();
        if (left.length) toast(`Nicht zugeordnet: ${left.join(', ')} – bitte unten von Hand wählen.`, 'warn', 9000);
      };
      const draw = () => {
        tileRow.style.display = tileBox.checked ? '' : 'none';
        aoRow.style.display = maps.occlusion ? '' : 'none';
        rows.replaceChildren(...kinds.map((k) => h('div.list-row',
          h('span', k.icon),
          h('div.grow', h('div.name', k.label), h('div.muted.small', maps[k.key] ? base(maps[k.key]) : k.info)),
          maps[k.key] ? h('button.btn.small', { title: 'Wieder entfernen', onclick: () => { delete maps[k.key]; draw(); } }, '✕') : null,
          h('button.btn.small', {
            onclick: async () => {
              const r = await call('dialog:open', { kind: 'image' });
              if (r && r[0]) { maps[k.key] = r[0]; draw(); }
            },
          }, maps[k.key] ? 'Ändern …' : 'Bild wählen …'))));
      };
      draw();
      const body = h('div',
        h('p.muted.small', `Für die Textur „${name}“. Alles ist optional – wähle nur, was du hast. GTA kennt nur Normal-, Glanz- und Höhen-Maps: Specular, Roughness und Metallic werden zu einer Glanz-Map zusammengerechnet, Occlusion wird in Farbe und Glanz eingerechnet, Opacity kommt in den Alpha-Kanal. Die Materialien passt das Tool selbst an.`),
        hint ? h('p.muted.small', hint) : null,
        h('div.row.gap-s', { style: { marginBottom: '8px' } }, h('button.btn.small', { onclick: several, title: 'z. B. pistole_basecolor.png, pistole_normal.png, pistole_ao.png …' }, '📂 Alle Bilder auf einmal wählen (Zuordnung nach Dateinamen)')),
        kindBox,
        rows,
        aoRow,
        h('label.row.gap-s', { style: { marginTop: '8px' } },
          flipBox,
          'Normal-Map ist im OpenGL-Format (Grün umdrehen – z. B. von Blender/Substance „OpenGL“)'),
        h('p.muted.small', 'Vorher wird eine Sicherung angelegt. Tipp: Occlusion nur einmal einbauen – jedes weitere Mal wird die Farbe dunkler (oder die Farbtextur gleich mit auswählen).'));
      modal({
        title: title || '🧱 Farbe & Material-Maps',
        body,
        wide: true,
        buttons: [
          { label: 'Abbrechen' },
          {
            label: 'Maps einbauen',
            primary: true,
            onClick: async () => {
              if (!Object.keys(maps).length) { toast('Bitte mindestens ein Bild wählen.', 'error'); return true; }
              const args = { name, maps, flipGreen: flip, aoStrength: ao / 100, models, mapsInModel, scope, tile: tileBox.checked ? Number(tileSel.value) : 0, keepDetail: keepBox.checked };
              const r = await call('tex:addMaps', { ...args, file, maxSize, detailFile }, { busyText: 'Maps werden eingebaut …' });
              if (!r) return true;
              for (const x of also) {
                const r2 = await call('tex:addMaps', { ...args, file: x.file, maxSize: x.maxSize || 0, detailFile: x.detailFile || null }, { busyText: `Maps werden auch in ${base(x.file)} eingebaut …` });
                if (r2) r.files = [...new Set([...(r.files || []), ...(r2.files || [])])];
                else r.warnings = [...(r.warnings || []), `In ${base(x.file)} konnten die Maps nicht eingebaut werden.`];
              }
              result = r;
              const w = (r.warnings || []);
              toast(`✓ ${r.created.length ? r.created.join(', ') : 'Maps'} eingebaut${r.materials ? ` · ${r.materials} Material(ien) angepasst` : ''}.`, 'ok', 8000);
              for (const x of w) toast(x, 'info', 14000);
              if (r.shaders && r.shaders.length) toast(`Material umgestellt: ${r.shaders.join(' · ')}`, 'info', 12000);
              return false;
            },
          },
        ],
        onClose: () => resolve(result),
      });
    });
  }

  /** Nachfrage + Löschen einer oder mehrerer Texturen. Liefert true, wenn gelöscht. */
  async function deleteTextures(file, names, { extra } = {}) {
    const list = [].concat(names);
    const ok = await confirm(list.length === 1 ? `„${list[0]}“ löschen?` : `${list.length} Texturen löschen?`,
      `Die Textur${list.length === 1 ? '' : 'en'} wird aus der Datei entfernt. Materialien, die sie benutzen, sehen danach im Spiel ggf. weiß/grau aus. Vorher wird eine Sicherung angelegt.${extra ? ' ' + extra : ''}`,
      'Löschen', { danger: true });
    if (!ok) return false;
    const r = await call('tex:remove', { file, names: list }, { busyText: 'Wird gelöscht …' });
    if (!r) return false;
    toast(`${r.removed} Textur${r.removed === 1 ? '' : 'en'} gelöscht.`);
    return true;
  }

  const kb = (bytes) => {
    if (!bytes) return '–';
    if (bytes > 1024 * 1024) return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
    return `${Math.round(bytes / 1024)} KB`;
  };
  const base = (p) => String(p || '').split(/[\\/]/).pop();

  /** Meldung nach „Speichern & zurück“ in Blender – nennt auch die mitgekommenen Texturen. */
  function blenderDone({ textures, warnings }, what) {
    const t = textures || [];
    const names = t.slice(0, 4).join(', ') + (t.length > 4 ? ` und ${t.length - 4} weitere` : '');
    toast(`✓ ${what || 'Aus Blender übernommen'}${t.length ? ` – mit ${t.length === 1 ? 'geänderter Textur' : `${t.length} geänderten Texturen`}: ${names}` : ''}.`, 'ok', t.length ? 8000 : 4500);
    for (const w of warnings || []) toast(w, 'warn', 12000);
  }

  return { h, blenderDone, toast, busy, done, progress, call, modal, confirm, kb, base, mapsDialog, deleteTextures, isMapName };
})();
