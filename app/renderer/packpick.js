'use strict';
// Nach dem Öffnen eines Packs: alles laden oder nur einzelne Fahrzeuge / Kleidungsstücke auswählen

window.PackPick = (() => {
  const { h, modal, toast } = UI;

  /**
   * items: [{ id, name, sub, group, find, icon, pill, loaded, spec }]   spec = Angaben für die 3D-Vorschau (absolute Pfade) oder null
   * words: { title, one, many, search, intro, all }   – Texte je Studio
   * peek(item): Angaben für die Vorschau erst auf Knopfdruck holen (Pack liegt noch auf dem Server)
   * size(liste): Text zur Größe der Auswahl, z. B. „34 MB“
   * Liefert null (abgebrochen), 'all' oder die Liste der gewählten ids.
   */
  function choose({ items, words, groupLabel, add, peek, size }) {
    return new Promise((resolve) => {
      const picked = new Set();
      let shown = items, current = null, token = 0, result = null;
      const search = h('input', { type: 'text', placeholder: words.search, style: { width: '100%' } });
      const groups = [...new Set(items.map((x) => x.group).filter(Boolean))];
      const group = h('select', h('option', { value: '' }, groupLabel || 'Alle'), groups.map((g) => h('option', { value: g }, g)));
      const list = h('div.gta-list'), viewer = h('div.viewer.small', h('div.viewer-status', 'Klick links auf eine Zeile, um sie hier anzusehen.'));
      const count = h('span.muted.small');
      const rows = new Map();

      const box = modal({
        title: words.title, wide: true,
        body: h('div',
          h('p.muted', words.intro || `In diesem Pack sind ${items.length} ${words.many}. Lade das ganze Pack oder hake nur an, was du brauchst.`),
          h('div.row.gap-s', { style: { marginBottom: '10px' } }, h('div', { style: { flex: '1', minWidth: '0' } }, search), groups.length > 1 ? group : null,
            h('button.btn.small', { onclick: () => { const on = !shown.every((x) => picked.has(x.id)); for (const x of shown) on ? picked.add(x.id) : picked.delete(x.id); update(); } }, 'Alle angezeigten an/aus')),
          h('div.gta-pick.pack-pick', list, viewer),
          count,
          add && items.some((x) => x.loaded) ? h('div.notice.warn', '„schon geöffnet“ heißt: Lädst du dieses Teil noch einmal, ersetzt es das offene. Deine Änderungen daran gehen dann verloren.') : null),
        buttons: [
          { label: 'Abbrechen' },
          { label: words.all || `Ganzes Pack laden (${items.length})`, onClick: () => { result = 'all'; } },
          { label: 'Auswahl laden', primary: true, onClick: () => { if (!picked.size) { toast(`Bitte zuerst ${words.one} anhaken.`, 'warn'); return true; } result = picked.size === items.length ? 'all' : [...picked]; return false; } },
        ],
        onClose: () => { token++; resolve(result); },
      });
      const loadBtn = [...box.box.querySelectorAll('.modal-foot button')].pop();

      function update() {
        for (const [id, r] of rows) { r.box.checked = picked.has(id); r.row.classList.toggle('on', current === id); }
        loadBtn.textContent = picked.size ? `Auswahl laden (${picked.size})` : 'Auswahl laden';
        count.textContent = `${picked.size} von ${items.length} ausgewählt${size && picked.size ? ` · ${size(items.filter((x) => picked.has(x.id)))}` : ''}`;
      }
      function draw() {
        const q = search.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
        shown = items.filter((x) => (!group.value || x.group === group.value) && q.every((w) => `${x.name} ${x.sub} ${x.find || ''}`.toLowerCase().includes(w)));
        rows.clear();
        list.replaceChildren(...shown.map((x) => {
          const cb = h('input', { type: 'checkbox', title: 'Laden', onclick: (e) => e.stopPropagation(), onchange: () => { cb.checked ? picked.add(x.id) : picked.delete(x.id); view(x); update(); } });
          const row = h('div.gta-row', { onclick: () => { view(x); update(); }, ondblclick: () => { picked.has(x.id) ? picked.delete(x.id) : picked.add(x.id); update(); } },
            cb, h('span', x.icon), h('div.grow', h('div.name', x.name), h('div.muted.small', x.sub)), x.loaded ? h('span.pill.yellow', 'schon geöffnet') : null, x.pill ? h('span.pill', x.pill) : null);
          rows.set(x.id, { row, box: cb });
          return row;
        }));
        if (!shown.length) list.append(h('p.muted', 'Nichts gefunden.'));
        update();
      }
      async function view(x) {
        if (current === x.id) return;
        current = x.id;
        const my = ++token, status = () => viewer.querySelector('.viewer-status');
        if (!x.spec && peek && x.canPeek) {
          status().replaceChildren(h('button.btn', { onclick: async () => { const spec = await peek(x); if (!spec) return; x.spec = spec; if (my === token) { current = null; view(x); update(); } } }, `👁 ${x.name} ansehen`));
          return;
        }
        if (!x.spec) { status().textContent = `${x.name}: keine Vorschau möglich (verschlüsselt oder Modell fehlt).`; return; }
        status().textContent = `${x.name} wird geladen …`;
        try {
          if (!window.Viewer3D) await new Promise((r) => window.addEventListener('viewer3d-ready', r, { once: true }));
          const r = await window.api.invoke('model:preview', x.spec);
          if (my !== token) return;
          if (!r.ok) throw new Error(r.error);
          const V = window.Viewer3D;
          V.mount(viewer); V.setGround('all'); V.setMainOffset(0, 0, 0, 1);
          await V.load(r.data.glb, { keepCamera: true });
          await V.setExtras([]);
          if (my !== token) return;
          V.fitAll();
          status().textContent = x.name;
        } catch (e) { if (my === token) status().textContent = `Vorschau nicht möglich: ${e.message}`; }
      }
      search.addEventListener('input', draw); group.addEventListener('change', draw);
      draw();
      setTimeout(() => search.focus(), 50);
    });
  }

  return { choose };
})();
