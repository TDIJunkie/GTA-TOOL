'use strict';
// Zeichentisch: Ein Bild aus Ebenen (eigene Bilder, Motive, Schrift, freie Zeichnung) zusammensetzen.
// compose() liefert das fertige Bild, table() die Zeichenfläche zum Bearbeiten.

const TattooDraw = (() => {
  const { h } = UI;
  const FONTS = [['Old English Text MT', 'Altdeutsch'], ['UnifrakturMaguntia', ''], ['Blackadder ITC', 'Blackadder'], ['Edwardian Script ITC', 'Edwardian'], ['Brush Script MT', 'Pinselschrift'], ['Segoe Script', 'Handschrift'], ['Ink Free', 'Filzstift'], ['Gabriola', 'Gabriola'], ['Monotype Corsiva', 'Corsiva'], ['Algerian', 'Algerian'], ['Castellar', 'Castellar'], ['Stencil', 'Schablone'], ['Impact', 'Impact'], ['Georgia', 'Georgia'], ['Times New Roman', 'Times'], ['Courier New', 'Schreibmaschine'], ['Arial', 'Arial']];
  let fonts = null;
  /** Nur Schriften anbieten, die auf diesem PC installiert sind */
  function fontList() {
    if (fonts) return fonts; const g = document.createElement('canvas').getContext('2d'), w = (f) => { g.font = `80px ${f}`; return g.measureText('AbgQRw&123').width; }, a = w('monospace'), b = w('serif');
    fonts = FONTS.filter(([f, n]) => n && (w(`"${f}", monospace`) !== a || w(`"${f}", serif`) !== b)); if (!fonts.length) fonts = [['Arial', 'Arial']]; return fonts;
  }
  const canvas = (n) => { const c = document.createElement('canvas'); c.width = c.height = n; return c; };

  // ================================================================ Bilder

  const store = new Map();     // Schlüssel → Bild (ImageBitmap oder Canvas)
  const motifs = new Map();
  async function motif(id) { if (!motifs.has(id)) motifs.set(id, UI.call('skin:motif', { id }, { quiet: true }).then((b) => (b ? SkinView.bitmap(b, 'image/webp') : null))); return motifs.get(id); }
  async function file(name) {
    if (!store.has(name)) { const b = await UI.call('skin:image', { file: name }, { quiet: true }); if (!b) return null; store.set(name, await SkinView.bitmap(b, name.endsWith('.webp') ? 'image/webp' : 'image/png')); }
    return store.get(name);
  }
  const forget = () => store.clear();

  /** Weißen (oder einfarbigen) Hintergrund entfernen: ink = Weiß wird überall durchsichtig, sonst nur der Rand-Hintergrund */
  function knock(img, how, strength) {
    const n = Math.min(1024, Math.max(img.width, img.height)), k = n / Math.max(img.width, img.height), c = document.createElement('canvas'); c.width = Math.max(1, Math.round(img.width * k)); c.height = Math.max(1, Math.round(img.height * k));
    const g = c.getContext('2d', { willReadFrequently: true }); g.drawImage(img, 0, 0, c.width, c.height); const im = g.getImageData(0, 0, c.width, c.height), d = im.data, W = c.width, H = c.height;
    if (how === 'ink') {
      const hi = 252 - strength * 110, lo = 24;
      for (let i = 0; i < d.length; i += 4) {
        const mn = Math.min(d[i], d[i + 1], d[i + 2]), a = Math.min(1, Math.max(0, (hi - mn) / (hi - lo))); if (a <= 0.01) { d[i + 3] = 0; continue; }
        for (let j = 0; j < 3; j++) d[i + j] = Math.max(0, Math.min(255, (d[i + j] - 255 * (1 - a)) / a));   // Weißanteil herausrechnen
        d[i + 3] = Math.round(d[i + 3] * a);
      }
    } else {
      const tol = 8 + strength * 90, seen = new Uint8Array(W * H), st = [], ref = [0, 1, 2].map((j) => (d[j] + d[(W - 1) * 4 + j] + d[(H - 1) * W * 4 + j] + d[(W * H - 1) * 4 + j]) / 4);
      const like = (p) => d[p * 4 + 3] < 8 || Math.abs(d[p * 4] - ref[0]) + Math.abs(d[p * 4 + 1] - ref[1]) + Math.abs(d[p * 4 + 2] - ref[2]) < tol * 2;
      const push = (p) => { if (!seen[p] && like(p)) { seen[p] = 1; st.push(p); } };
      for (let x = 0; x < W; x++) { push(x); push((H - 1) * W + x); } for (let y = 0; y < H; y++) { push(y * W); push(y * W + W - 1); }
      while (st.length) { const p = st.pop(), x = p % W; if (x) push(p - 1); if (x < W - 1) push(p + 1); if (p >= W) push(p - W); if (p < W * (H - 1)) push(p + W); }
      for (let p = 0; p < W * H; p++) if (seen[p]) d[p * 4 + 3] = 0; else { const x = p % W; let k2 = 0; if (x && seen[p - 1]) k2++; if (x < W - 1 && seen[p + 1]) k2++; if (p >= W && seen[p - W]) k2++; if (p < W * (H - 1) && seen[p + W]) k2++; if (k2) d[p * 4 + 3] = d[p * 4 + 3] * (1 - k2 * 0.22); }
    }
    g.putImageData(im, 0, 0); return c;
  }
  const knocked = new Map();
  async function source(l) {
    const img = l.t === 'motif' ? await motif(l.id) : l.file ? await file(l.file) : null; if (!img || !l.bg) return img;
    const key = `${l.file || l.id}|${l.bg}|${l.bgs ?? 0.3}`; if (!knocked.has(key)) { if (knocked.size > 12) knocked.delete(knocked.keys().next().value); knocked.set(key, knock(img, l.bg, l.bgs ?? 0.3)); } return knocked.get(key);
  }

  // ================================================================ Zusammensetzen

  function drawText(g, l, n) {
    const size = 100, f = `${l.bold ? 'bold ' : ''}${l.italic ? 'italic ' : ''}${size}px "${l.font || 'Georgia'}"`, lines = String(l.text || ' ').split('\n'); g.font = f; g.textBaseline = 'middle'; g.textAlign = 'center'; g.lineJoin = 'round';
    const w = Math.max(20, ...lines.map((x) => g.measureText(x).width)), k = 1 / Math.max(w, 60); g.scale(n * k, n * k); g.fillStyle = l.color || '#141416'; g.strokeStyle = l.edge || '#141416'; g.lineWidth = (l.line || 0) * 2;
    const put = (t, x, y) => { if (l.line) g.strokeText(t, x, y); if (!l.hollow) g.fillText(t, x, y); };
    lines.forEach((t, i) => {
      const y = (i - (lines.length - 1) / 2) * size * 1.05, c = l.curve || 0;
      if (Math.abs(c) < 0.02) { put(t, 0, y); return; }
      const total = g.measureText(t).width, arc = c * Math.PI * 1.2, R = total / arc; let at = -total / 2;
      for (const ch of t) { const cw = g.measureText(ch).width, a = ((at + cw / 2) / total) * arc; g.save(); g.translate(Math.sin(a) * R, y + (1 - Math.cos(a)) * R - (R * (1 - Math.cos(arc / 2))) / 2); g.rotate(a); put(ch, 0, 0); g.restore(); at += cw; }
    });
  }
  /** Halbe Breite und Höhe einer Ebene (Anteil der Zeichenfläche), für Auswahl und Rahmen */
  function extent(l, img) {
    if (l.t === 'text') { const g = canvas(4).getContext('2d'); g.font = `100px "${l.font || 'Georgia'}"`; const lines = String(l.text || ' ').split('\n'), w = Math.max(60, ...lines.map((x) => g.measureText(x).width)); return [l.s / 2, Math.max(0.03, (l.s / 2) * Math.min(1.2, (lines.length * 105) / w + Math.abs(l.curve || 0) * 0.35))]; }
    const a = img ? img.height / img.width : 1; return a <= 1 ? [l.s / 2, (l.s / 2) * a] : [l.s / 2 / a, l.s / 2];
  }
  async function layerTo(g, l, n) {
    if (l.off) return; const img = l.t === 'text' ? null : l._c || (await source(l)); if (l.t !== 'text' && !img) return;
    g.save(); g.globalAlpha = l.op ?? 1; g.translate(l.x * n, l.y * n); g.rotate(((l.r || 0) * Math.PI) / 180); if (l.flip) g.scale(-1, 1);
    if (l.t === 'text') { g.scale(l.s, l.s); drawText(g, l, n); } else { const [w, q] = extent(l, img); g.imageSmoothingQuality = 'high'; g.drawImage(img, -w * n, -q * n, w * 2 * n, q * 2 * n); }
    g.restore();
  }
  const hex = (c) => [1, 3, 5].map((i) => parseInt(c.slice(i, i + 2), 16));
  /** Aussehen auf das ganze Bild: Farbart, Deckkraft, Kontrast, Kontur, Alter */
  function look(c, k) {
    const n = c.width, L = { mode: 'farbe', op: 1, con: 0, sat: 1, light: 0, age: 0, edge: 0, edgeColor: '#141416', color: '#1c2b4a', ...k };
    if (L.edge > 0) { const o = canvas(n), g = o.getContext('2d'), r = L.edge * n * 0.02, s = canvas(n), sg = s.getContext('2d'); sg.drawImage(c, 0, 0); sg.globalCompositeOperation = 'source-in'; sg.fillStyle = L.edgeColor; sg.fillRect(0, 0, n, n); for (let i = 0; i < 24; i++) g.drawImage(s, Math.cos((i / 24) * 6.283) * r, Math.sin((i / 24) * 6.283) * r); g.drawImage(c, 0, 0); c = o; }
    if (L.age > 0) { const o = canvas(n), g = o.getContext('2d'); g.filter = `blur(${L.age * n * 0.0045}px)`; g.drawImage(c, 0, 0); g.filter = 'none'; c = o; }
    const plain = L.mode === 'farbe' && L.op === 1 && !L.con && L.sat === 1 && !L.light && !L.age; if (plain) return c;
    const g = c.getContext('2d', { willReadFrequently: true }), im = g.getImageData(0, 0, n, n), d = im.data, one = hex(L.color), con = 1 + L.con * 1.5, fade = L.age * 0.45;
    for (let i = 0; i < d.length; i += 4) {
      if (!d[i + 3]) continue; let r = d[i], q = d[i + 1], b = d[i + 2]; const y = r * 0.3 + q * 0.59 + b * 0.11;
      if (L.mode === 'eine') { const a = 1 - y / 255; r = one[0]; q = one[1]; b = one[2]; d[i + 3] *= Math.min(1, 0.15 + a * 1.1); }
      else { const s = L.mode === 'schwarz' ? 0 : L.sat; r = y + (r - y) * s; q = y + (q - y) * s; b = y + (b - y) * s; }
      r = (r - 128) * con + 128 + L.light * 120; q = (q - 128) * con + 128 + L.light * 120; b = (b - 128) * con + 128 + L.light * 120;
      if (fade) { r += (74 - r) * fade * 0.6; q += (88 - q) * fade * 0.6; b += (92 - b) * fade * 0.6; }   // alte Tinte wird grünlich grau
      d[i] = r; d[i + 1] = q; d[i + 2] = b; d[i + 3] *= L.op * (1 - fade * 0.55);
    }
    g.putImageData(im, 0, 0); return c;
  }
  async function compose(it, n = 512, { raw = false } = {}) {
    const c = canvas(n), g = c.getContext('2d', { willReadFrequently: true }); for (const l of it.layers) await layerTo(g, l, n);
    return raw ? c : look(c, it.look);
  }

  // ================================================================ Zeichenfläche

  const TOOLS = { tool: 'move', size: 0.012, color: '#141416', sym: 'aus', brush: true };
  /**
   * Zeichenfläche für einen Eintrag. on: { change(final) nach jeder Änderung, select(i), before() vor einer Änderung, keep(canvas) → Dateiname }
   */
  function table(it, on, st) {
    const view = h('canvas.tt-table', { width: 1024, height: 1024 }), g = view.getContext('2d'), box = h('div.tt-tablebox', view);
    let busy = false, again = false, stroke = null, drag = null, hover = null;
    const layer = () => it.layers[st.layer] || null;
    async function draw() {
      if (busy) { again = true; return; } busy = true;
      const c = await compose(it, 1024); g.clearRect(0, 0, 1024, 1024); g.drawImage(c, 0, 0); if (stroke) line(g, stroke, false);
      const l = layer(); if (l && T.tool === 'move') { const img = l.t === 'text' ? null : l._c || (await source(l)), [w, q] = extent(l, img); g.save(); g.translate(l.x * 1024, l.y * 1024); g.rotate(((l.r || 0) * Math.PI) / 180); g.strokeStyle = '#ffffff'; g.setLineDash([10, 8]); g.lineWidth = 2.5; g.strokeRect(-w * 1024, -q * 1024, w * 2048, q * 2048); g.strokeStyle = '#000000'; g.lineDashOffset = 9; g.strokeRect(-w * 1024, -q * 1024, w * 2048, q * 2048); g.restore(); }
      if (hover && T.tool !== 'move') { g.beginPath(); g.arc(hover[0] * 1024, hover[1] * 1024, Math.max(2, T.size * 512), 0, 7); g.strokeStyle = '#ffffff'; g.lineWidth = 3; g.stroke(); g.strokeStyle = '#000000'; g.lineWidth = 1; g.stroke(); }
      busy = false; if (again) { again = false; draw(); }
    }
    const T = TOOLS, at = (e) => { const r = view.getBoundingClientRect(); return [(e.clientX - r.left) / r.width, (e.clientY - r.top) / r.height, e.pressure && e.pointerType === 'pen' ? e.pressure : 0.5]; };
    /** Strich zeichnen, gespiegelt oder im Kreis wiederholt */
    function line(q, s, erase) {
      const n = q.canvas.width, each = s.sym === 'spiegel' ? [[0, 1], [0, -1]] : s.sym.startsWith('kreis') ? Array.from({ length: Number(s.sym.slice(5)) }, (_, i) => [(i / Number(s.sym.slice(5))) * Math.PI * 2, 1]) : [[0, 1]];
      for (const [a, m] of each) {
        q.save(); q.translate(n / 2, n / 2); q.rotate(a); q.scale(m, 1); q.translate(-n / 2, -n / 2); q.lineCap = q.lineJoin = 'round'; q.strokeStyle = q.fillStyle = s.color; if (erase) q.globalCompositeOperation = 'destination-out';
        const p = s.p, W = s.size * n;
        if (s.tool === 'linie' || s.tool === 'kreis' || s.tool === 'rechteck') { const [A, B] = [p[0], p[p.length - 1]]; q.lineWidth = W; q.beginPath(); if (s.tool === 'linie') { q.moveTo(A[0] * n, A[1] * n); q.lineTo(B[0] * n, B[1] * n); } else if (s.tool === 'kreis') q.arc(A[0] * n, A[1] * n, Math.hypot(B[0] - A[0], B[1] - A[1]) * n, 0, 7); else q.rect(A[0] * n, A[1] * n, (B[0] - A[0]) * n, (B[1] - A[1]) * n); q.stroke(); }
        else if (p.length < 2) { q.beginPath(); q.arc(p[0][0] * n, p[0][1] * n, W / 2, 0, 7); q.fill(); }
        else for (let i = 1; i < p.length; i++) {
          const a0 = p[Math.max(0, i - 2)], a1 = p[i - 1], a2 = p[i]; let w = W; if (s.brush && s.tool === 'stift') { const e = Math.min(1, i / 7, (p.length - i) / 7 + (s.done ? 0 : 1)); w = W * (0.25 + 0.75 * e) * (0.5 + a2[2]); }
          q.lineWidth = Math.max(0.6, w); q.beginPath(); q.moveTo(((a0[0] + a1[0]) / 2) * n, ((a0[1] + a1[1]) / 2) * n); q.quadraticCurveTo(a1[0] * n, a1[1] * n, ((a1[0] + a2[0]) / 2) * n, ((a1[1] + a2[1]) / 2) * n); if (i === p.length - 1) q.lineTo(a2[0] * n, a2[1] * n); q.stroke();
        }
        q.restore();
      }
    }
    async function finish() {
      const s = stroke; stroke = null; if (!s) return; s.done = true; const erase = s.tool === 'radierer'; if (erase) s.color = '#000000';
      let l = layer(); const free = (x) => x && x.t === 'draw' && x.s === 1 && x.x === 0.5 && x.y === 0.5 && !x.r && !x.flip;
      if (erase && (!l || l.t === 'text')) { UI.toast(l ? 'Schrift lässt sich nicht radieren. Wähle rechts eine Bild- oder Zeichen-Ebene.' : 'Wähle rechts zuerst eine Ebene zum Radieren.', 'warn'); draw(); return; }
      on.before();
      if (!erase && !free(l)) { l = { t: 'draw', name: 'Zeichnung', x: 0.5, y: 0.5, s: 1, r: 0, op: 1 }; it.layers.splice(st.layer + 1, 0, l); st.layer = it.layers.indexOf(l); }
      const old = l.t === 'draw' && !l.file ? null : await source(l);
      let c;
      if (free(l) || !erase) { c = canvas(1024); const q = c.getContext('2d'); if (old) q.drawImage(old, 0, 0, 1024, 1024); line(q, s, erase); }
      else {   // aus einem platzierten Bild radieren: Strich in dessen eigene Lage umrechnen
        c = document.createElement('canvas'); c.width = old.width; c.height = old.height; const q = c.getContext('2d'); q.drawImage(old, 0, 0); const m = canvas(1024); line(m.getContext('2d'), s, false);
        const [w, v] = extent(l, old); q.globalCompositeOperation = 'destination-out'; q.scale(c.width / (w * 2 * 1024), c.height / (v * 2 * 1024)); q.translate(w * 1024, v * 1024); if (l.flip) q.scale(-1, 1); q.rotate((-(l.r || 0) * Math.PI) / 180); q.translate(-l.x * 1024, -l.y * 1024); q.drawImage(m, 0, 0);
      }
      l._c = c; draw(); const f = await on.keep(c); store.set(f, c); l.file = f; if (l.t === 'motif') { l.t = 'img'; delete l.id; } delete l.bg; delete l._c; on.change(true); draw();
    }
    async function hit(p) {
      for (let i = it.layers.length - 1; i >= 0; i--) { const l = it.layers[i]; if (l.off || (l.t === 'draw' && i !== st.layer && it.layers.length > 1)) continue; const img = l.t === 'text' ? null : await source(l), [w, q] = extent(l, img), a = (-(l.r || 0) * Math.PI) / 180, x = p[0] - l.x, y = p[1] - l.y, u = x * Math.cos(a) - y * Math.sin(a), v = x * Math.sin(a) + y * Math.cos(a); if (Math.abs(u) <= w && Math.abs(v) <= q) return i; }
      return -1;
    }
    view.addEventListener('pointerdown', async (e) => {
      if (e.button) return; view.setPointerCapture(e.pointerId); const p = at(e);
      if (T.tool === 'move') { drag = { p, wait: true }; const cur = layer(), i = await hit(p); if (!drag) return; if (i >= 0 && it.layers[i] !== cur) { st.layer = i; on.select(); } const l = layer(); if (i < 0 || !l) { drag = null; return; } drag = { p, x: l.x, y: l.y, l, moved: false }; draw(); return; }
      stroke = { tool: T.tool, size: T.size, color: T.tool === 'radierer' ? '#ff5a5a88' : T.color, sym: T.sym, brush: T.brush, p: [p] }; draw();
    });
    view.addEventListener('pointermove', (e) => {
      const p = at(e); hover = p;
      if (stroke) { for (const x of e.getCoalescedEvents ? e.getCoalescedEvents() : [e]) { const q = at(x), b = stroke.p[stroke.p.length - 1]; if (Math.hypot(q[0] - b[0], q[1] - b[1]) > 0.002) stroke.p.push([b[0] + (q[0] - b[0]) * 0.75, b[1] + (q[1] - b[1]) * 0.75, q[2]]); } if (!stroke.p.length) stroke.p.push(p); draw(); }
      else if (drag && !drag.wait) { if (!drag.moved) { if (Math.hypot(p[0] - drag.p[0], p[1] - drag.p[1]) < 0.004) return; drag.moved = true; on.before(); } drag.l.x = drag.x + p[0] - drag.p[0]; drag.l.y = drag.y + p[1] - drag.p[1]; if (e.shiftKey) drag.l.x = 0.5; on.change(false); draw(); }
      else if (T.tool !== 'move') draw();
    });
    const up = () => { if (stroke) finish(); else if (drag && drag.moved) on.change(true); drag = null; };
    view.addEventListener('pointerup', up); view.addEventListener('pointercancel', () => { stroke = null; drag = null; draw(); }); view.addEventListener('pointerleave', () => { hover = null; if (!stroke) draw(); });
    view.addEventListener('wheel', (e) => {
      e.preventDefault(); const l = layer(); if (T.tool !== 'move') { T.size = Math.min(0.2, Math.max(0.002, T.size * (e.deltaY < 0 ? 1.12 : 0.89))); on.select(); draw(); return; } if (!l) return;
      on.before('rad'); if (e.shiftKey || e.altKey) l.r = Math.round((l.r || 0) + ((e.deltaY || e.deltaX) > 0 ? 3 : -3)); else l.s = Math.min(4, Math.max(0.03, l.s * (e.deltaY < 0 ? 1.05 : 0.95))); on.change(true); draw();
    }, { passive: false });
    draw(); return { el: box, draw, view };
  }

  return { compose, table, fontList, motif, source, file, forget, TOOLS, canvas, look };
})();
