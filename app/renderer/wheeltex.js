'use strict';
// Texturen fürs Felgen Studio: Reifenflanke (Aufschrift, Logos, Ringe), Lauffläche und Farbtafel.
// Jede Textur besteht aus Farbe (d), Normal-Map (n, DirectX wie GTA) und Glanz (s).

const WheelTex = (() => {
  const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
  const canvas = (w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; };
  const FONTS = { Breit: '900 100px "Arial Black", Impact, sans-serif', Schmal: '700 100px Impact, "Arial Narrow", sans-serif', Rund: '700 100px "Trebuchet MS", sans-serif', Technik: '700 100px Consolas, monospace', Klassisch: '700 100px Georgia, serif', Kursiv: 'italic 900 100px "Arial Black", Impact, sans-serif' };

  /** Höhenbild (Graustufen) → Normal-Map. wrap: waagerecht nahtlos. */
  function normalFrom(height, strength, wrapY = false) {
    const w = height.width, h = height.height, src = height.getContext('2d', { willReadFrequently: true }).getImageData(0, 0, w, h).data;
    const out = canvas(w, h), ctx = out.getContext('2d'), img = ctx.createImageData(w, h), d = img.data;
    const at = (x, y) => src[((wrapY ? (y + h) % h : clamp(y, 0, h - 1)) * w + ((x + w) % w)) * 4];
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const nx = ((at(x - 1, y) - at(x + 1, y)) / 255) * strength, ny = ((at(x, y - 1) - at(x, y + 1)) / 255) * strength, l = Math.hypot(nx, ny, 1), o = (y * w + x) * 4;
      d[o] = 127.5 + (nx / l) * 127.5; d[o + 1] = 127.5 + (ny / l) * 127.5; d[o + 2] = 127.5 + (1 / l) * 127.5; d[o + 3] = 255;
    }
    ctx.putImageData(img, 0, 0);
    return out;
  }

  /** Leichte Körnung, damit Gummi nicht wie Plastik aussieht (immer gleich) */
  function grain(ctx, w, h, amount) {
    const img = ctx.getImageData(0, 0, w, h), d = img.data;
    let s = 12345;
    for (let k = 0; k < d.length; k += 4) { s = (s * 1103515245 + 12345) & 0x7fffffff; const r = ((s >> 16) & 255) / 255 - 0.5; for (let j = 0; j < 3; j++) d[k + j] = clamp(d[k + j] + r * amount, 0, 255); }
    ctx.putImageData(img, 0, 0);
  }

  /**
   * Flanke: Streifen, u = rund um den Reifen (ein Abschnitt von „repeat“), oben = Lauffläche, unten = Felge.
   * q.side = [{ type: 'text'|'image', text, img, at 0…1, y 0…1, size 0…1, color, look: 'farbig'|'erhaben'|'umriss', font, gap }]
   */
  function sidewall(q, R, images = {}) {
    const rep = clamp(Math.round(q.repeat || 2), 1, 4), W = rep === 1 ? 4096 : 2048, H = 256;
    const arc = (Math.PI * 2 * (0.5 + R) / 2) / rep, high = 0.5 - R, sx = (W / arc) / (H / high);   // Punkte sind quer anders gestreckt als hoch
    const d = canvas(W, H), n = canvas(W, H), s = canvas(W, H);
    const D = d.getContext('2d', { willReadFrequently: true }), N = n.getContext('2d', { willReadFrequently: true }), S = s.getContext('2d');
    D.fillStyle = q.rubber || '#17181a'; D.fillRect(0, 0, W, H);
    grain(D, W, H, 7);
    N.fillStyle = '#707070'; N.fillRect(0, 0, W, H);
    S.fillStyle = '#2f1c86'; S.fillRect(0, 0, W, H);
    // Ringe in der Form: Schulter, Scheuerleiste, Felgenschutz
    const ring = (y, h, v) => { N.fillStyle = v; N.fillRect(0, y * H, W, Math.max(2, h * H)); };
    ring(0.03, 0.02, '#a0a0a0'); ring(0.13, 0.012, '#909090'); ring(0.86, 0.05, '#a8a8a8'); ring(0.94, 0.015, '#505050');
    N.fillStyle = '#868686';
    for (let k = 0; k < W; k += W / (96 / rep) / 4) N.fillRect(k, 0.065 * H, Math.max(2, W / 1024), 0.045 * H);

    for (const t of q.stripes || []) {
      const y = (1 - clamp(t.y, 0, 1)) * H, h = clamp(t.width, 0.005, 1) * H;
      D.fillStyle = t.color; D.fillRect(0, y - h / 2, W, h);
      S.fillStyle = '#3c2686'; S.fillRect(0, y - h / 2, W, h);
      N.fillStyle = '#7c7c7c'; N.fillRect(0, y - h / 2, W, h);
    }
    const items = [...(q.side || [])];
    if (q.small !== false) items.push({ type: 'text', text: q.smallText || '245/35 R20  95Y  TUBELESS  RADIAL  ·  MAX. LOAD 690 KG  ·  M+S', at: 0.75, y: 0.24, size: 0.085, look: 'erhaben', font: 'Rund', color: '#2a2b2d', fine: true });
    for (const t of items) {
      const cx = ((t.at == null ? 0.25 : t.at) % 1) * W, cy = (1 - clamp(t.y == null ? 0.52 : t.y, 0, 1)) * H, px = clamp(t.size || 0.4, 0.04, 1) * H;
      // am linken und rechten Rand umlaufend zeichnen
      for (const off of [-W, 0, W]) {
        const put = (ctx, fn) => { ctx.save(); ctx.translate(cx + off, cy); ctx.scale(sx * (px / 100), px / 100); fn(ctx); ctx.restore(); };
        if (t.type === 'image') {
          const img = images[t.img];
          if (!img) continue;
          const ih = 100, iw = (100 * (img.naturalWidth || img.width)) / (img.naturalHeight || img.height || 1);
          put(D, (c) => c.drawImage(img, -iw / 2, -ih / 2, iw, ih));
          put(N, (c) => { c.globalAlpha = 0.35; c.filter = 'grayscale(1)'; c.drawImage(img, -iw / 2, -ih / 2, iw, ih); });
          continue;
        }
        const text = String(t.text || '');
        if (!text) continue;
        const paint = (c, color, w) => {
          c.font = FONTS[t.font] || FONTS.Breit; c.textAlign = 'center'; c.textBaseline = 'middle'; c.lineJoin = 'round';
          if ('letterSpacing' in c) c.letterSpacing = `${Math.round((t.gap || 0) * 100)}px`;
          if (w) { c.lineWidth = w; c.strokeStyle = color; c.strokeText(text, 0, 4); } else { c.fillStyle = color; c.fillText(text, 0, 4); }
        };
        const look = t.look || 'farbig';
        put(N, (c) => paint(c, look === 'umriss' ? '#e8e8e8' : '#dcdcdc', look === 'umriss' ? 9 : 0));
        if (look === 'farbig') put(D, (c) => paint(c, t.color || '#e8e8e6', 0));
        else if (look === 'umriss') put(D, (c) => paint(c, t.color || '#e8e8e6', 7));
        else put(D, (c) => paint(c, '#232426', 0));
        put(S, (c) => paint(c, '#4a3086', look === 'umriss' ? 7 : 0));
      }
    }
    return { d, n: normalFrom(n, 2.2), s };
  }

  /** Lauffläche: eine Kachel; aus denselben Blöcken wie das Modell. Unterster Streifen = Rillengrund. */
  function tread(q, images = {}) {
    const W = 512, H = 512, V = Math.round(H * WheelGen.TREAD_V), t = WheelGen.TREADS[q.tread] || WheelGen.TREADS.strasse;
    const d = canvas(W, H), n = canvas(W, H), s = canvas(W, H);
    const D = d.getContext('2d', { willReadFrequently: true }), N = n.getContext('2d', { willReadFrequently: true }), S = s.getContext('2d');
    const rubber = q.rubber || '#17181a', img = q.tread === 'eigen' ? images[q.image] : null;
    const X = (u) => u * W, Y = (v) => ((v + 1) / 2) * V, solid = !t.blocks.length;
    D.fillStyle = solid ? rubber : '#070708'; D.fillRect(0, 0, W, H);
    N.fillStyle = solid ? '#d0d0d0' : '#202020'; N.fillRect(0, 0, W, V);
    S.fillStyle = '#191434'; S.fillRect(0, 0, W, H);
    if (img) {
      const n2 = clamp(Math.round(q.imageScale || 1), 1, 4);
      const tmp = canvas(W, V), T = tmp.getContext('2d', { willReadFrequently: true });
      T.fillStyle = '#fff'; T.fillRect(0, 0, W, V); T.filter = 'grayscale(1)';
      T.translate(W, 0); T.scale(-1, 1);   // von außen gesehen seitenrichtig
      for (let k = 0; k < n2; k++) T.drawImage(img, (k * W) / n2, 0, W / n2, V);
      N.globalAlpha = 0.85; N.drawImage(tmp, 0, 0); N.globalAlpha = 1;
      D.globalCompositeOperation = 'multiply'; D.drawImage(tmp, 0, 0); D.globalCompositeOperation = 'source-over';
    }
    for (const b of WheelGen.treadBlocks(q)) {
      const path = (c) => { c.beginPath(); b.forEach(([u, v], k) => (k ? c.lineTo(X(u), Y(v)) : c.moveTo(X(u), Y(v)))); c.closePath(); };
      D.fillStyle = rubber; path(D); D.fill();
      N.fillStyle = '#d0d0d0'; path(N); N.fill();
    }
    const w = 6;
    for (const [u0, v0, u1, v1] of t.sipes || []) for (const o of [-1, 0, 1]) {
      const off = o + (t.offset && v0 < 0 ? t.offset : 0);
      for (const [c, col] of [[D, '#08080a'], [N, '#404040']]) { c.strokeStyle = col; c.lineWidth = w; c.beginPath(); c.moveTo(X(u0 + off), Y(v0)); c.lineTo(X(u1 + off), Y(v1)); c.stroke(); }
    }
    grain(D, W, H, 9);
    D.fillStyle = '#070708'; D.fillRect(0, V + 4, W, H - V - 4);
    N.fillStyle = '#808080'; N.fillRect(0, V + 1, W, H - V);
    return { d, n: normalFrom(n, 3), s };
  }

  /** Farbtafel 4×4 Felder: Farbe und Glanz je Bauteil */
  function atlas(colors, gloss) {
    const d = canvas(64, 64), s = canvas(64, 64), D = d.getContext('2d'), S = s.getContext('2d');
    for (let k = 0; k < 16; k++) {
      const x = (k % 4) * 16, y = Math.floor(k / 4) * 16, g = clamp(gloss[k] == null ? 0.7 : gloss[k], 0, 1);
      D.fillStyle = /^#/.test(colors[k] || '') ? colors[k] : '#888888'; D.fillRect(x, y, 16, 16);
      // wie bei GTA: matter Gummi 47/28/134, glänzende Felge 90/204/33
      S.fillStyle = `rgb(${Math.round(35 + g * 75)}, ${Math.round(20 + g * 230)}, ${Math.round(110 - g * 95)})`; S.fillRect(x, y, 16, 16);
    }
    return { d, s };
  }

  return { FONTS, sidewall, tread, atlas, canvas, normalFrom };
})();
