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
    const t = h('div.toast', text);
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
        if (!quiet) toast(r.error, 'error');
        return null;
      }
      return r.data;
    } finally {
      if (busyText) done();
    }
  }

  function modal({ title, body, buttons = [], wide = false, onClose }) {
    const root = document.getElementById('modal-root');
    const close = () => { back.remove(); document.removeEventListener('keydown', onKey); onClose && onClose(); };
    const onKey = (e) => { if (e.key === 'Escape') close(); };
    const foot = buttons.length
      ? h('div.modal-foot', buttons.map((b) => h(`button.btn${b.primary ? '.primary' : ''}${b.danger ? '.danger' : ''}`, {
        onclick: async () => { const keep = b.onClick ? await b.onClick(close) : false; if (keep !== true) close(); },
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
  const isMapName = (n) => /_(n|s|h|nrm)$|_(normal|spec|bump|height)(_|$)/i.test(String(n || ''));

  /**
   * Dialog: Material-Maps (Normal, Specular, Roughness, Metallic, Displacement, Opacity) zu einer Farbtextur hinzufügen.
   * models: Modelldateien, deren Materialien angepasst werden sollen (leer = Ordner der Texturdatei durchsuchen).
   * mapsInModel: Maps ins Modell einbetten (Kleidung: gilt dann für alle Farbvarianten).
   * Liefert das Ergebnis des Backends oder null.
   */
  function mapsDialog({ file, name, models = [], mapsInModel = false, hint }) {
    const kinds = [
      { key: 'normal', label: 'Normal-Map', icon: '🟪', info: 'Feine Oberflächen-Details (Beulen, Nähte, Fugen).' },
      { key: 'specular', label: 'Specular-Map', icon: '✨', info: 'Wie stark die Fläche glänzt.' },
      { key: 'roughness', label: 'Roughness-Map', icon: '🪨', info: 'Hell = rau/matt, dunkel = glatt.' },
      { key: 'metallic', label: 'Metallic-Map', icon: '🔩', info: 'Hell = Metall.' },
      { key: 'height', label: 'Displacement-Map', icon: '⛰', info: 'Höhe/Tiefe – wirkt bei Parallax-Materialien.' },
      { key: 'opacity', label: 'Opacity-Map', icon: '🔳', info: 'Weiß = sichtbar, schwarz = durchsichtig.' },
    ];
    const maps = {};
    let flip = false;
    return new Promise((resolve) => {
      let result = null;
      const rows = h('div.list');
      const draw = () => {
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
        h('p.muted.small', `Für die Farbtextur „${name}“. GTA kennt nur Normal-, Glanz- und Höhen-Maps: Specular, Roughness und Metallic werden zu einer GTA-Glanz-Map zusammengerechnet, Opacity kommt in den Alpha-Kanal der Farbtextur. Die Maps werden automatisch in den Materialien eingetragen, die diese Textur benutzen.`),
        hint ? h('p.muted.small', hint) : null,
        rows,
        h('label.row.gap-s', { style: { marginTop: '8px' } },
          h('input', { type: 'checkbox', onchange: (e) => { flip = e.target.checked; } }),
          'Normal-Map ist im OpenGL-Format (Grün umdrehen – z. B. von Blender/Substance „OpenGL“)'),
        h('p.muted.small', 'Vorher wird eine Sicherung angelegt.'));
      modal({
        title: '🧱 Material-Maps hinzufügen',
        body,
        wide: true,
        buttons: [
          { label: 'Abbrechen' },
          {
            label: 'Maps einbauen',
            primary: true,
            onClick: async () => {
              if (!Object.keys(maps).length) { toast('Bitte mindestens ein Bild wählen.', 'error'); return true; }
              const r = await call('tex:addMaps', { file, name, maps, flipGreen: flip, models, mapsInModel }, { busyText: 'Maps werden eingebaut …' });
              if (!r) return true;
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

  return { h, toast, busy, done, progress, call, modal, confirm, kb, base, mapsDialog, deleteTextures, isMapName };
})();
