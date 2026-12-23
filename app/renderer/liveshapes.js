// Live-Editor – fertige Formen & Muster (Streifen, Wellen, Sterne, Tarnmuster …)
//
// Jede Vorlage wird bei Bedarf gezeichnet: Farben, Anzahl, Dicke usw. bleiben dadurch jederzeit änderbar und die Kanten scharf.
//   band: true  – passt sich der Länge an (ein längerer Streifen bekommt mehr Wellen statt verzerrter Wellen); Höhe = Maßeinheit
//   tile: true  – nahtlos kachelbares Muster (für „Ganze Fläche“), als einzelnes Stück wie ein Band
//   sonst       – Figur mit festem Seitenverhältnis
const TAU = Math.PI * 2, TILE = 1024;

const canvas = (w, h) => { const c = document.createElement('canvas'); c.width = Math.max(2, Math.round(w)); c.height = Math.max(2, Math.round(h)); return c; };
const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
const rgb = (hex) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
const alpha = (hex, a) => `rgba(${rgb(hex).join(',')},${a})`;
const mix = (a, b, t) => { const x = rgb(a), y = rgb(b); return `rgb(${x.map((v, i) => Math.round(v + (y[i] - v) * t)).join(',')})`; };

/** Zufall, der bei gleicher Nummer immer gleich ausfällt. */
function random(seed) {
  let s = (Math.imul((seed || 0) + 11, 2654435761) >>> 0) || 1;
  const f = () => { s ^= s << 13; s >>>= 0; s ^= s >>> 17; s ^= s << 5; s >>>= 0; return s / 4294967296; };
  for (let i = 0; i < 8; i++) f();
  return f;
}

function path(g, pts) { g.beginPath(); pts.forEach(([x, y], i) => (i ? g.lineTo(x, y) : g.moveTo(x, y))); g.closePath(); }
function poly(g, pts, col) { if (!col) return; path(g, pts); g.fillStyle = col; g.fill(); }
function dot(g, x, y, r, col) { if (!col || r <= 0) return; g.beginPath(); g.arc(x, y, r, 0, TAU); g.fillStyle = col; g.fill(); }

/** Band entlang einer Kurve: at(t) → [x, y], half(t) → halbe Dicke. */
function ribbon(g, at, half, col, steps = 240) {
  const a = [], b = [];
  for (let i = 0; i <= steps; i++) {
    const t = i / steps, [x, y] = at(t), p = at(t - 1e-3), q = at(t + 1e-3), dx = q[0] - p[0], dy = q[1] - p[1], l = Math.hypot(dx, dy) || 1, w = half(t);
    a.push([x - (dy / l) * w, y + (dx / l) * w]); b.push([x + (dy / l) * w, y - (dx / l) * w]);
  }
  poly(g, [...a, ...b.reverse()], col);
}

const pick = (p, i) => (i % 2 && p.c2 ? p.c2 : p.c1);
/** So viele gleich breite Stücke, dass es genau aufgeht. */
const fit = (len, piece, min = 1) => Math.max(min, Math.round(len / Math.max(1, piece)));

// ================================================================== Bänder

function stripes(g, W, H, p) {
  const n = p.n, u = H / (n - (1 - p.s)), b = u * p.s, k = 1 - (p.t || 0), y = (v, end) => (end ? H / 2 + (v - H / 2) * k : v), d = (p.a || 0) * H;
  if (d) { path(g, [[d, 0], [W, 0], [W - d, H], [0, H]]); g.clip(); }
  for (let i = 0; i < n; i++) poly(g, [[0, i * u], [W, y(i * u, 1)], [W, y(i * u + b, 1)], [0, i * u + b]], p.c3 && i === 2 ? p.c3 : pick(p, i));
}
function racing(g, W, H, p) {
  const line = (a, b, c) => { g.fillStyle = c; g.fillRect(0, a * H, W, (b - a) * H); };
  const thin = 0.07 * p.s, gap = 0.06, mid = 0.1;
  if (p.c2) { line(0, thin, p.c2); line(1 - thin, 1, p.c2); }
  line(thin + gap, 0.5 - mid / 2, p.c1); line(0.5 + mid / 2, 1 - thin - gap, p.c1);
}
function graded(g, W, H, p) {
  const n = p.n, gap = 0.9, sum = (n * (n + 1)) / 2 + gap * (n - 1), e = H / sum;
  let y = 0;
  for (let i = 0; i < n; i++) { const b = (n - i) * e; g.fillStyle = pick(p, i); g.fillRect(0, y, W, b); y += b + gap * e; }
}
function slashes(g, W, H, p) {
  const d = Math.min(H * p.a, W * 0.8), k = fit(W - d, H * p.l), q = (W - d) / (k - 1 + p.s), b = q * p.s;
  for (let i = 0; i < k; i++) poly(g, [[i * q + d, 0], [i * q + d + b, 0], [i * q + b, H], [i * q, H]], pick(p, i));
}
function hazard(g, W, H, p) {
  if (p.c2) { g.fillStyle = p.c2; g.fillRect(0, 0, W, H); }
  const k = fit(W, H * p.l), q = W / k;
  for (let i = -Math.ceil(H / q) - 1; i <= k; i++) poly(g, [[i * q + H, 0], [i * q + H + q / 2, 0], [i * q + q / 2, H], [i * q, H]], p.c1);
}
function checker(g, W, H, p) {
  const ch = H / p.n, k = fit(W, ch * p.l), cw = W / k;
  for (let y = 0; y < p.n; y++) for (let x = 0; x < k; x++) {
    const c = (x + y) % 2 ? p.c2 : p.c1;
    if (c) { g.fillStyle = c; g.fillRect(Math.round(x * cw), Math.round(y * ch), Math.ceil(cw), Math.ceil(ch)); }
  }
}
function chevrons(g, W, H, p) {
  const d = Math.min(H * 0.5 * p.a, W * 0.7), k = fit(W - d, H * p.l), q = (W - d) / (k - 1 + p.s), b = q * p.s;
  for (let i = 0; i < k; i++) {
    const x = i * q;
    g.globalAlpha = 1 - (p.f || 0) * (1 - (i + 1) / k);
    poly(g, [[x, 0], [x + b, 0], [x + b + d, H / 2], [x + b, H], [x, H], [x + d, H / 2]], pick(p, i));
  }
  g.globalAlpha = 1;
}

function waves(g, W, H, p) {
  const k = Math.max(0.5, Math.round((W / (H * p.l)) * 2) / 2), amp = (H * p.a) / 2, pitch = (H - 2 * amp) / p.n, half = (pitch * p.s) / 2;
  for (let i = 0; i < p.n; i++) {
    const cy = amp + pitch * (i + 0.5);
    ribbon(g, (t) => [t * W, cy + amp * Math.sin(t * k * TAU)], (t) => half * (1 - (p.t || 0) + (p.t || 0) * Math.sin(Math.PI * clamp(t, 0, 1)) ** 0.7), pick(p, i), Math.ceil(80 + k * 48));
  }
}
function waveEdge(g, W, H, p) {
  const k = Math.max(1, Math.round(W / (H * p.l))), amp = H * 0.17 * p.a * 2, cols = [p.c3, p.c2, p.c1].filter(Boolean);
  cols.forEach((c, i) => {
    const y0 = amp + (H * 0.42 * i) / Math.max(1, cols.length - 1 || 1), pts = [[0, H]];
    for (let j = 0; j <= 400; j++) { const t = j / 400; pts.push([t * W, y0 + amp * Math.sin(t * k * TAU + i * 2.1) * (1 - 0.15 * i)]); }
    poly(g, [...pts, [W, H]], c);
  });
}
function zigzag(g, W, H, p) {
  const k = Math.max(1, Math.round(W / (H * p.l))) * 2, step = W / k, amp = (H * p.a) / 2, pitch = (H - 2 * amp) / p.n, v = pitch * p.s;
  for (let i = 0; i < p.n; i++) {
    const cy = amp + pitch * (i + 0.5), a = [], b = [];
    for (let j = 0; j <= k; j++) { const y = cy + (j % 2 ? -amp : amp); a.push([j * step, y - v / 2]); b.push([j * step, y + v / 2]); }
    poly(g, [...a, ...b.reverse()], pick(p, i));
  }
}
function heartbeat(g, W, H, p) {
  const k = fit(W, H * p.l), w = W / k, th = H * 0.16 * p.s * 2, y = (v) => th + (H - 2 * th) * v;
  const beat = [[0, 0.55], [0.3, 0.55], [0.35, 0.44], [0.4, 0.55], [0.45, 0.62], [0.51, 0], [0.57, 1], [0.62, 0.55], [0.7, 0.55], [0.76, 0.4], [0.82, 0.55], [1, 0.55]];
  g.beginPath();
  for (let i = 0; i < k; i++) beat.forEach(([x, v], j) => { if (!i && !j) g.moveTo(0, y(v)); else g.lineTo((i + x) * w, y(v)); });
  g.lineWidth = th; g.lineJoin = 'round'; g.strokeStyle = p.c1; g.stroke();
}
function swoosh(g, W, H, p) {
  for (let i = p.n - 1; i >= 0; i--) {
    const h = H * 0.3 * p.s * (1 - 0.28 * i), sh = i * H * 0.17;
    ribbon(g, (t) => [t * W, H * 0.2 + sh + (H * 0.62 - (p.n - 1) * H * 0.17) * (0.5 + 0.5 * Math.cos(Math.PI * clamp(t, 0, 1) ** 1.15))],
      (t) => h * Math.sin(Math.PI * clamp(t, 0, 1) ** 1.6) ** 0.9 * 0.5, pick(p, i));
  }
}
function speedLines(g, W, H, p, rnd) {
  const u = H / p.n;
  for (let i = 0; i < p.n; i++) {
    const x0 = rnd() * 0.3 * W, x1 = W * (0.55 + 0.45 * rnd()), h = u * p.s * (0.35 + 0.65 * rnd()), y = u * (i + 0.5);
    poly(g, [[x0, y - h / 2], [x1, y - h * 0.06], [x1, y + h * 0.06], [x0, y + h / 2], [x0 + h * 0.6, y]], pick(p, i));
  }
}
function flames(g, W, H, p, rnd) {
  const n = p.n, h = H / n, tips = [], gaps = [];
  // Zungen abwechselnd lang und kurz, ihre Spitzen schwingen nach oben oder unten aus
  for (let i = 0; i < n; i++) { const up = (i % 2 ? 1 : -1) * (0.22 + 0.16 * rnd()); tips.push([W * (1 - p.a * (i % 2 ? 0.3 + 0.35 * rnd() : 0.22 * rnd())) - 2, clamp(h * (i + 0.5 + up), 2, H - 2), up * h]); }
  for (let i = 1; i < n; i++) gaps.push([W * (0.14 + 0.24 * rnd()), h * (i + 0.14 * (rnd() - 0.5)), h * (0.15 + 0.06 * rnd())]);   // Mitte und Radius der runden Lücke
  g.beginPath(); g.moveTo(0, 0);
  for (let i = 0; i < n; i++) {
    const [tx, ty, up] = tips[i], a = gaps[i - 1], b = gaps[i], x0 = a ? a[0] : W * 0.08, y0 = a ? a[1] + a[2] : 0, x1 = b ? b[0] : W * 0.08, y1 = b ? b[1] - b[2] : H;
    if (!a) g.lineTo(x0, 0);
    g.bezierCurveTo(x0 + (tx - x0) * 0.38, y0 + h * 0.02, x0 + (tx - x0) * 0.52, ty - up * 1.9 - h * 0.1, tx, ty);
    g.bezierCurveTo(x1 + (tx - x1) * 0.62, ty - up * 1.5 + h * 0.16, x1 + (tx - x1) * 0.34, y1 - h * 0.02, x1, y1);
    if (b) g.bezierCurveTo(x1 - b[2] * 1.7, y1, x1 - b[2] * 1.7, b[1] + b[2], x1, b[1] + b[2]);
  }
  g.lineTo(0, H); g.closePath();
  const f = g.createLinearGradient(0, 0, W, 0);
  f.addColorStop(0, p.c1); f.addColorStop(0.3, p.c1); f.addColorStop(0.85, p.c2 || p.c1);
  g.fillStyle = f; g.fill();
  if (p.c3) { g.save(); g.clip(); g.lineWidth = Math.max(2, h * 0.14); g.lineJoin = 'round'; g.strokeStyle = p.c3; g.stroke(); g.restore(); }
}
function drips(g, W, H, p, rnd) {
  const k = fit(W, H * p.l), w = W / k, y0 = H * 0.24, f = w * 0.16;
  g.beginPath(); g.moveTo(0, 0); g.lineTo(0, y0);
  for (let i = 0; i < k; i++) {
    const r = w * (0.17 + 0.13 * rnd()), x = w * (i + 0.5) + (rnd() - 0.5) * w * 0.16, y1 = Math.max(y0 + f, y0 + (H - y0 - r - 1) * (rnd() < 0.25 ? 0.12 : 0.3 + 0.7 * rnd()));
    g.lineTo(x - r - f, y0); g.quadraticCurveTo(x - r, y0, x - r, y0 + f); g.lineTo(x - r, y1);
    g.arc(x, y1, r, Math.PI, 0, true); g.lineTo(x + r, y0 + f); g.quadraticCurveTo(x + r, y0, x + r + f, y0);
  }
  g.lineTo(W, y0); g.lineTo(W, 0); g.closePath(); g.fillStyle = p.c1; g.fill();
}
function brush(g, W, H, p, rnd) {
  const n = 56, th = (H * 0.88) / n;
  g.strokeStyle = p.c1; g.lineCap = 'round';
  for (let i = 0; i < n; i++) {
    const e = Math.abs((i / (n - 1)) * 2 - 1), y = H * 0.06 + th * (i + 0.5), x0 = W * (0.015 + 0.05 * rnd() + 0.05 * e ** 4), x1 = W * (0.985 - 0.16 * rnd() - 0.08 * e ** 3);
    const dry = W * clamp(0.95 - p.a * (0.35 + 0.6 * rnd()), 0.1, 1), bend = (x) => y + Math.sin((x / W) * 3.6) * H * 0.02;
    g.lineWidth = th * (1.1 + 0.7 * rnd());
    g.beginPath(); g.moveTo(x0, bend(x0));
    const s = Math.min(dry, x1);
    for (let j = 1; j <= 12; j++) { const x = x0 + ((s - x0) * j) / 12; g.lineTo(x, bend(x)); }
    for (let x = s + W * 0.01 * rnd(); x < x1;) { const l = W * (0.01 + 0.09 * rnd() * (1 - (x - s) / W)); g.moveTo(x, bend(x)); g.lineTo(Math.min(x1, x + l), bend(x + l)); x += l + W * (0.012 + 0.05 * rnd()); }
    g.stroke();
  }
}
function shards(g, W, H, p, rnd) {
  const n = Math.round(p.n * Math.max(1, W / H / 2));
  for (let i = 0; i < n; i++) {
    const f = rnd() ** 1.5, s = H * p.s * (0.55 * (1 - f) + 0.1) * (0.6 + 0.6 * rnd()), x = f * (W - s) + s * 0.4, y = s * 0.5 + rnd() * (H - s), a = rnd() * TAU;
    poly(g, [0, 1, 2].map((j) => { const w = a + (j * TAU) / 3 + (rnd() - 0.5) * 1.1, r = s * (0.45 + 0.55 * rnd()); return [x + Math.cos(w) * r, clamp(y + Math.sin(w) * r, 0, H)]; }), pick(p, i));
  }
}
function halftone(g, W, H, p) {
  const u = H / p.n, r = u * 0.74;
  for (let j = 0; j <= p.n * 2; j++) for (let x = (j % 2) * u * 0.5; x <= W + u; x += u) dot(g, x, (j * u) / 2, r * clamp(1 - (x / W) * 1.05, 0, 1) ** 0.8, p.c1);
}
function gradient(g, W, H, p) {
  const f = g.createLinearGradient(0, 0, W, 0);
  f.addColorStop(clamp(p.a - 0.5, 0, 0.49), p.c1); f.addColorStop(clamp(p.a + 0.5, 0.51, 1), p.c2 || alpha(p.c1, 0));
  g.fillStyle = f; g.fillRect(0, 0, W, H);
}
function box(g, W, H, p) {
  const o = (p.o * H) / 2, r = (p.r * Math.min(W, H)) / 2;
  g.beginPath(); g.roundRect(o / 2, o / 2, W - o, H - o, Math.max(0, r - o / 2));
  if (p.c1) { g.fillStyle = p.c1; g.fill(); }
  if (o && p.c2) { g.lineWidth = o; g.strokeStyle = p.c2; g.stroke(); }
}
function banner(g, W, H, p) {
  const o = (p.o * H) / 2, d = Math.min(H * 0.42, W * 0.3), a = o / 2;
  path(g, [[a * 2, a], [W - a * 2, a], [W - d - a, H / 2], [W - a * 2, H - a], [a * 2, H - a], [d + a, H / 2]]);
  if (p.c1) { g.fillStyle = p.c1; g.fill(); }
  if (o && p.c2) { g.lineWidth = o; g.lineJoin = 'round'; g.strokeStyle = p.c2; g.stroke(); }
}
function arrow(g, W, H, p) {
  const d = Math.min(H * 0.85, W * 0.7), t = (H * p.s) / 2, m = H / 2;
  poly(g, [[0, m - t], [W - d, m - t], [W - d, 0], [W, m], [W - d, H], [W - d, m + t], [0, m + t]], p.c1);
}

// ================================================================== Figuren (Zeichenfläche −1 … 1)

/** Füllung + Umriss; der Umriss bleibt innerhalb des Rahmens. */
const figure = (shape, rule) => (g, W, H, p, rnd) => {
  const S = Math.min(W, H) / 2, lw = (p.o || 0) * S * 0.5, k = (S - lw / 2 - 1) / S;
  g.translate(W / 2, H / 2); g.scale(S * k, S * k);
  g.beginPath(); shape(g, p, rnd);
  if (p.c1) { g.fillStyle = p.c1; g.fill(rule || 'nonzero'); }
  if (lw && p.c2) { g.lineWidth = lw / (S * k); g.lineJoin = 'round'; g.strokeStyle = p.c2; g.stroke(); }
};
const ring = (n, f) => Array.from({ length: n }, (_, i) => f(i));
const trace = (g, pts) => { pts.forEach(([x, y], i) => (i ? g.lineTo(x, y) : g.moveTo(x, y))); g.closePath(); };
const starPts = (n, inner, R = 1) => ring(n * 2, (i) => { const a = (i * Math.PI) / n - Math.PI / 2, r = i % 2 ? R * inner : R; return [Math.cos(a) * r, Math.sin(a) * r]; });
const regular = (g, p) => trace(g, ring(p.n, (i) => { const a = (i * TAU) / p.n - Math.PI / 2; return [Math.cos(a), Math.sin(a)]; }));
const heart = (g) => { g.moveTo(0, 0.95); g.bezierCurveTo(-0.25, 0.68, -1, 0.25, -1, -0.32); g.bezierCurveTo(-1, -0.7, -0.72, -0.92, -0.48, -0.92); g.bezierCurveTo(-0.25, -0.92, -0.08, -0.78, 0, -0.56); g.bezierCurveTo(0.08, -0.78, 0.25, -0.92, 0.48, -0.92); g.bezierCurveTo(0.72, -0.92, 1, -0.7, 1, -0.32); g.bezierCurveTo(1, 0.25, 0.25, 0.68, 0, 0.95); g.closePath(); };
const shield = (g) => { g.moveTo(0, -1); g.bezierCurveTo(0.28, -0.8, 0.6, -0.72, 0.88, -0.74); g.bezierCurveTo(0.95, -0.05, 0.82, 0.62, 0, 1); g.bezierCurveTo(-0.82, 0.62, -0.95, -0.05, -0.88, -0.74); g.bezierCurveTo(-0.6, -0.72, -0.28, -0.8, 0, -1); g.closePath(); };
const bolt = (g) => trace(g, [[0.18, -1], [-0.62, 0.14], [-0.08, 0.14], [-0.28, 1], [0.62, -0.26], [0.08, -0.26], [0.46, -1]]);
const cross = (g, p) => { const a = p.s, b = 1; trace(g, [[-a, -b], [a, -b], [a, -a], [b, -a], [b, a], [a, a], [a, b], [-a, b], [-a, a], [-b, a], [-b, -a], [-a, -a]]); };
const crown = (g) => {
  trace(g, [[-0.8, 0.5], [-0.92, -0.38], [-0.45, 0.02], [0, -0.68], [0.45, 0.02], [0.92, -0.38], [0.8, 0.5]]);
  g.rect(-0.8, 0.58, 1.6, 0.22);
  for (const [x, y] of [[-0.92, -0.46], [0, -0.78], [0.92, -0.46]]) { g.moveTo(x + 0.08, y); g.arc(x, y, 0.08, 0, TAU); }
};
const gear = (g, p) => {
  const n = p.n, R = 1, r = 0.78;
  trace(g, ring(n * 4, (i) => { const a = ((Math.floor(i / 4) + [-0.27, -0.17, 0.17, 0.27][i % 4]) * TAU) / n, q = i % 4 === 1 || i % 4 === 2 ? R : r; return [Math.cos(a) * q, Math.sin(a) * q]; }));
  g.moveTo(p.s, 0); g.arc(0, 0, p.s, 0, TAU);
};
function badge(g, W, H, p) {
  const S = Math.min(W, H) / 2, lw = p.o * S * 0.4, k = (S - lw - 1) / S;
  g.translate(W / 2, H / 2); g.scale(S * k, S * k);
  g.beginPath(); trace(g, starPts(p.n, 0.52, 0.9));
  for (let i = 0; i < p.n; i++) { const a = (i * TAU) / p.n - Math.PI / 2, x = Math.cos(a) * 0.89, y = Math.sin(a) * 0.89; g.moveTo(x + 0.11, y); g.arc(x, y, 0.11, 0, TAU); }
  if (lw && p.c2) { g.lineWidth = (lw * 2) / (S * k); g.lineJoin = 'round'; g.strokeStyle = p.c2; g.stroke(); }
  g.fillStyle = p.c1; g.fill();
}
function rays(g, W, H, p) {
  const c = [W / 2, H / 2], R = Math.min(W, H) / 2;
  if (p.c2) dot(g, c[0], c[1], R, p.c2);
  for (let i = 0; i < p.n; i++) {
    const a = ((i - p.s / 2) * TAU) / p.n - Math.PI / 2, b = ((i + p.s / 2) * TAU) / p.n - Math.PI / 2;
    g.beginPath(); g.moveTo(c[0], c[1]); g.arc(c[0], c[1], R, a, b); g.closePath(); g.fillStyle = p.c1; g.fill();
  }
}
function target(g, W, H, p) {
  const R = Math.min(W, H) / 2;
  for (let i = 0; i < p.n; i++) {
    const c = i % 2 ? p.c2 : p.c1, a = (R * (p.n - i)) / p.n, b = (R * (p.n - i - 1)) / p.n;
    if (!c) continue;
    g.beginPath(); g.arc(W / 2, H / 2, a, 0, TAU); if (i + 1 < p.n) g.arc(W / 2, H / 2, b, 0, TAU, true); g.fillStyle = c; g.fill();
  }
}
function claws(g, W, H, p) {
  const n = p.n, u = W / (n + 0.9);
  for (let i = 0; i < n; i++) {
    const e = 1 - Math.abs((i + 0.5) / n - 0.5) * 0.5, x0 = u * (i + 1.25), y0 = H * (0.5 - 0.49 * e), y1 = H * (0.5 + 0.49 * e);
    ribbon(g, (t) => [x0 - u * 0.75 * t + Math.sin(t * Math.PI) * u * 0.28, y0 + (y1 - y0) * t], (t) => u * 0.62 * p.s * Math.sin(Math.PI * clamp(t, 0, 1) ** 0.7) ** 1.1 * 0.5, pick(p, i));
  }
}
function splat(g, W, H, p, rnd) {
  const S = Math.min(W, H) / 2, n = 22;
  const r = ring(n, (i) => S * (i % 2 ? 0.36 + 0.1 * rnd() : 0.46 + 0.42 * p.a * 2 * rnd() ** 1.6)), pt = (i) => { const a = (i * TAU) / n; return [W / 2 + Math.cos(a) * Math.min(S * 0.94, r[i % n]), H / 2 + Math.sin(a) * Math.min(S * 0.94, r[i % n])]; };
  g.beginPath();
  for (let i = 0; i <= n; i++) { const a = pt(i % n), b = pt((i + 1) % n), m = [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2]; if (!i) g.moveTo(...m); else g.quadraticCurveTo(...a, ...m); }
  g.fillStyle = p.c1; g.fill();
  for (let i = 0; i < 16; i++) { const a = rnd() * TAU, d = S * (0.62 + 0.3 * rnd()), q = S * (0.012 + 0.055 * rnd() ** 2); dot(g, W / 2 + Math.cos(a) * d, H / 2 + Math.sin(a) * d, q, p.c1); }
}

// ================================================================== Muster (nahtlos kachelbar, quadratisch)

const back = (g, S, c) => { if (c) { g.fillStyle = c; g.fillRect(0, 0, S, S); } };
/** Über die Ränder hinaus gezeichnete Teile auf der Gegenseite wiederholen. */
const wrap = (S, x, y, r, f) => { for (const dx of [-S, 0, S]) for (const dy of [-S, 0, S]) if (x + dx > -r && x + dx < S + r && y + dy > -r && y + dy < S + r) f(x + dx, y + dy); };

function tileStripes(g, S, _, p) { back(g, S, p.c2); const u = S / p.n; g.fillStyle = p.c1; for (let i = 0; i < p.n; i++) g.fillRect(0, i * u, S, u * p.s); }
function tileDiagonal(g, S, _, p) { back(g, S, p.c2); const u = S / p.n; for (let i = 0; i < p.n * 2; i++) poly(g, [[i * u, 0], [i * u + u * p.s, 0], [i * u + u * p.s - S, S], [i * u - S, S]], p.c1); }
function tileChecker(g, S, _, p) { back(g, S, p.c2); const n = p.n * 2, u = S / n; g.fillStyle = p.c1; for (let y = 0; y < n; y++) for (let x = y % 2; x < n; x += 2) g.fillRect(x * u, y * u, u, u); }
function tileGrid(g, S, _, p) { back(g, S, p.c2); const u = S / p.n, b = u * p.s; g.fillStyle = p.c1; for (let i = 0; i < p.n; i++) { g.fillRect(i * u + (u - b) / 2, 0, b, S); g.fillRect(0, i * u + (u - b) / 2, S, b); } }
function tileTartan(g, S, _, p) {
  back(g, S, p.c1);
  const u = S / p.n, bars = [[0.08, 0.3, p.c2, 0.62], [0.42, 0.08, p.c2, 0.62], [0.56, 0.3, p.c2, 0.62], [0.215, 0.03, p.c3, 0.85], [0.695, 0.03, p.c3, 0.85]];
  for (const across of [false, true]) for (const [x, w, c, a] of bars) {
    if (!c) continue;
    g.fillStyle = alpha(c, a);
    for (let i = 0; i < p.n; i++) if (across) g.fillRect(0, (i + x) * u, S, w * u); else g.fillRect((i + x) * u, 0, w * u, S);
  }
  g.strokeStyle = 'rgba(0,0,0,.13)'; g.lineWidth = S / 256; g.beginPath();   // Webstruktur
  for (let i = 0; i < 128; i++) { g.moveTo((i * S) / 64, 0); g.lineTo((i * S) / 64 - S, S); }
  g.stroke();
}
function tileDots(g, S, _, p) { back(g, S, p.c2); const u = S / p.n, r = u * 0.35 * p.s * 1.4; for (let y = 0; y <= p.n * 2; y++) for (let x = 0; x <= p.n; x++) dot(g, (x + (y % 2) / 2) * u, (y * u) / 2, r, p.c1); }
function tileStars(g, S, _, p) {
  back(g, S, p.c2);
  const u = S / p.n, r = u * 0.35 * p.s * 1.4;
  for (let y = 0; y <= p.n * 2; y++) for (let x = 0; x <= p.n; x++) poly(g, starPts(5, 0.4, r).map(([a, b]) => [a + (x + (y % 2) / 2) * u, b + (y * u) / 2]), p.c1);
}
function tileWaves(g, S, _, p) {
  back(g, S, p.c2);
  const u = S / p.n, amp = u * 0.4 * p.a * 1.4;
  for (let i = -1; i <= p.n; i++) ribbon(g, (t) => [(t * 1.3 - 0.15) * S, u * (i + 0.5) + amp * Math.sin((t * 1.3 - 0.15) * TAU * Math.max(1, Math.round(p.n / 2)))], () => (u * p.s) / 2, p.c1, 520);
}
function tileZigzag(g, S, _, p) {
  back(g, S, p.c2);
  const u = S / p.n, k = p.n * 2, amp = u * 0.45 * p.a * 1.4, v = u * p.s;
  for (let i = -1; i <= p.n; i++) {
    const a = [], b = [];
    for (let j = 0; j <= k; j++) { const y = u * (i + 0.5) + (j % 2 ? -amp : amp); a.push([(j * S) / k, y - v / 2]); b.push([(j * S) / k, y + v / 2]); }
    poly(g, [...a, ...b.reverse()], p.c1);
  }
}
function tileHerringbone(g, S, _, p) {
  back(g, S, p.c2);
  const n = p.n * 2, w = S / n, q = S / (p.n * 3), b = q * p.s;
  for (let i = 0; i < n; i++) {
    g.save(); g.beginPath(); g.rect(i * w, 0, w, S); g.clip();
    const d = i % 2 ? w : -w;
    for (let j = -Math.ceil((w * 2) / q); j * q < S + w * 2; j++) { const y0 = j * q; poly(g, [[i * w, y0], [(i + 1) * w, y0 + d], [(i + 1) * w, y0 + d + b], [i * w, y0 + b]], p.c1); }
    g.restore();
  }
}
function tileHex(g, S, _, p) {
  back(g, S, p.c2);
  const w = S / p.n, rows = 2 * Math.max(1, Math.round(p.n / (0.866 * 2))), h = S / rows, R = (h / 1.5) * (1 - p.s * 0.6), kx = w / ((h / 1.5) * Math.sqrt(3));
  for (let y = 0; y <= rows; y++) for (let x = 0; x <= p.n; x++) poly(g, ring(6, (i) => { const a = (i * TAU) / 6 + Math.PI / 6; return [(x + (y % 2) / 2) * w + Math.cos(a) * R * kx, y * h + Math.sin(a) * R]; }), p.c1);
}
function tileBricks(g, S, _, p, rnd) {
  back(g, S, p.c2);
  const n = p.n, rows = n * 2, w = S / n, h = S / rows, f = h * p.s * 0.5;
  for (let y = 0; y < rows; y++) for (let x = 0; x < n; x++) {
    const c = rnd() < 0.5 ? mix(p.c1, '#000000', rnd() * 0.16) : mix(p.c1, '#ffffff', rnd() * 0.1), x0 = (x + (y % 2) / 2) * w;
    g.fillStyle = c;
    for (const d of [0, -S]) g.fillRect(x0 + d + f / 2, y * h + f / 2, w - f, h - f);
  }
}
function tileArgyle(g, S, _, p) {
  back(g, S, p.c1);
  const w = S / p.n, m = Math.max(1, Math.round(p.n * 0.67)), h = S / m;
  for (let y = 0; y <= m; y++) for (let x = 0; x <= p.n; x++) poly(g, [[x * w, y * h - h / 2], [x * w + w / 2, y * h], [x * w, y * h + h / 2], [x * w - w / 2, y * h]], p.c2);
  if (!p.c3) return;
  g.strokeStyle = p.c3; g.lineWidth = Math.max(1.5, w * 0.022); g.setLineDash([w * 0.05, w * 0.035]); g.beginPath();
  for (let y = -1; y <= m; y++) for (let x = -1; x <= p.n; x++) { const a = (x + 0.5) * w, b = y * h; g.moveTo(a, b); g.lineTo(a + w / 2, b + h / 2); g.lineTo(a, b + h); g.lineTo(a - w / 2, b + h / 2); g.lineTo(a, b); }
  g.stroke(); g.setLineDash([]);
}
function tileCarbon(g, S, _, p) {
  const n = p.n * 4, u = S / n;
  back(g, S, p.c1);
  const lay = (x, y, w, h, across) => {
    const f = across ? g.createLinearGradient(0, y, 0, y + h) : g.createLinearGradient(x, 0, x + w, 0);
    f.addColorStop(0, p.c1); f.addColorStop(0.5, across ? p.c2 : mix(p.c1, p.c2, 0.55)); f.addColorStop(1, p.c1);
    g.fillStyle = f; g.fillRect(x, y, w, h);
  };
  for (let y = 0; y < n; y++) for (let x = 0; x < n; x += 4) { const o = (x + y) % n; for (const d of [0, -S]) lay(o * u + d, y * u, 2 * u, u, true); }
  for (let x = 0; x < n; x++) for (let y = 0; y < n; y += 4) { const o = (x + y + 1) % n; for (const d of [0, -S]) lay(x * u, o * u + d, u, 2 * u, false); }
}
function tileLowpoly(g, S, _, p, rnd) {
  const n = p.n, u = S / n, jit = ring(n * n, () => [(rnd() - 0.5) * u * 0.7, (rnd() - 0.5) * u * 0.7]), col = ring(n * n * 2, () => mix(p.c1, p.c2, rnd()));
  const m = (v) => ((v % n) + n) % n, at = (x, y) => { const j = jit[m(y) * n + m(x)]; return [x * u + j[0], y * u + j[1]]; };
  g.lineWidth = S / 900; g.lineJoin = 'round';
  for (let y = -1; y <= n; y++) for (let x = -1; x <= n; x++) {
    const a = at(x, y), b = at(x + 1, y), c = at(x + 1, y + 1), d = at(x, y + 1), k = (m(y) * n + m(x)) * 2;
    for (const [t, i] of [[[a, b, c], 0], [[a, c, d], 1]]) { poly(g, t, col[k + i]); g.strokeStyle = col[k + i]; g.stroke(); }
  }
}
function tileLeopard(g, S, _, p, rnd) {
  back(g, S, p.c1);
  const n = p.n, u = S / n;
  g.lineCap = 'round';
  for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) {
    const cx = (x + 0.5 + (y % 2) * 0.5 + (rnd() - 0.5) * 0.35) * u, cy = (y + 0.5 + (rnd() - 0.5) * 0.35) * u, r = u * (0.24 + 0.1 * rnd()), sq = 0.72 + 0.4 * rnd(), rot = rnd() * TAU;
    const parts = ring(2 + Math.floor(rnd() * 2), (i) => [rot + i * 2.2 + rnd() * 0.5, 0.9 + rnd() * 0.8]);
    wrap(S, cx, cy, u, (a, b) => {
      g.save(); g.translate(a, b); g.rotate(rot); g.scale(1, sq);
      dot(g, 0, 0, r * 0.82, p.c2);
      g.strokeStyle = p.c3 || '#000000'; g.lineWidth = r * 0.5;
      for (const [q, l] of parts) { g.beginPath(); g.arc(0, 0, r, q, q + l); g.stroke(); }
      g.restore();
    });
  }
}
function tileSpeckles(g, S, _, p, rnd) {
  back(g, S, p.c3);
  for (let i = 0; i < p.n * 26; i++) { const r = S * (0.003 + 0.055 * p.s * rnd() ** 5), x = rnd() * S, y = rnd() * S, c = rnd() < 0.5 && p.c2 ? p.c2 : p.c1; wrap(S, x, y, r, (a, b) => dot(g, a, b, r, c)); }
}

// ---- Muster aus weichem Rauschen (Tarnung, Tiger, Höhenlinien)

/** Nahtloses Rauschfeld S×S (0 … 1), freq = Flecken je Kachel. */
function noise(S, freq, rnd, octaves = 3, rough = 0.5) {
  const out = new Float32Array(S * S);
  let amp = 1, sum = 0;
  for (let o = 0; o < octaves; o++) {
    const f = Math.max(1, Math.round(freq * 2 ** o)), lat = Float32Array.from({ length: f * f }, rnd), x0 = new Int32Array(S), x1 = new Int32Array(S), fx = new Float32Array(S);
    for (let x = 0; x < S; x++) { const v = (x / S) * f, i = Math.floor(v), t = v - i; x0[x] = i % f; x1[x] = (i + 1) % f; fx[x] = t * t * (3 - 2 * t); }
    for (let y = 0; y < S; y++) {
      const a = x0[y] * f, b = x1[y] * f, ty = fx[y];
      for (let x = 0, i = y * S; x < S; x++, i++) { const p = lat[a + x0[x]], q = lat[a + x1[x]], r = lat[b + x0[x]], s = lat[b + x1[x]], u = p + (q - p) * fx[x], w = r + (s - r) * fx[x]; out[i] += (u + (w - u) * ty) * amp; }
    }
    sum += amp; amp *= rough;
  }
  for (let i = 0; i < out.length; i++) out[i] /= sum;
  return out;
}
/** Wert, über dem der gewünschte Anteil der Fläche liegt. */
const level = (f, share) => { const s = Float32Array.from({ length: 4096 }, (_, i) => f[Math.floor((i / 4096) * f.length + (i * 37) % 97) % f.length]).sort(); return s[clamp(Math.floor((1 - share) * 4096), 0, 4095)]; };
/** Steilheit des Feldes je Pixel – damit werden die Kanten weich genug, aber nicht unscharf. */
const slope = (f, S, x, y) => { const i = y * S + x, r = y * S + ((x + 1) % S), d = ((y + 1) % S) * S + x; return Math.max(1e-5, Math.hypot(f[r] - f[i], f[d] - f[i])); };
function plot(g, S, base, layers) {   // layers: [{ color, cover(i, x, y) → 0…1 }]
  const im = g.createImageData(S, S), d = im.data, b = base ? rgb(base) : null, ls = layers.filter((l) => l.color).map((l) => ({ c: rgb(l.color), f: l.cover }));
  for (let y = 0, i = 0; y < S; y++) for (let x = 0; x < S; x++, i++) {
    let r = b ? b[0] : 0, gr = b ? b[1] : 0, bl = b ? b[2] : 0, a = b ? 1 : 0;
    for (const { c, f } of ls) { const k = f(i, x, y); if (k <= 0) continue; const n = k + a * (1 - k); r = (c[0] * k + r * a * (1 - k)) / n; gr = (c[1] * k + gr * a * (1 - k)) / n; bl = (c[2] * k + bl * a * (1 - k)) / n; a = n; }
    const o = i * 4; d[o] = r; d[o + 1] = gr; d[o + 2] = bl; d[o + 3] = a * 255;
  }
  g.putImageData(im, 0, 0);
}
function tileCamo(g, S, _, p, rnd) {
  plot(g, S, p.c1, [[p.c2, 0.42], [p.c3, 0.3], [p.c4, 0.16]].map(([color, share]) => {
    const f = noise(S, p.n, rnd, 3, 0.45), t = level(f, share);
    return { color, cover: (i, x, y) => clamp((f[i] - t) / slope(f, S, x, y) + 0.5, 0, 1) };
  }));
}
function tilePixelCamo(g, S, _, p, rnd) {
  const n = 16 * Math.round(p.n / 2 + 1), c = canvas(n, n);
  plot(c.getContext('2d'), n, p.c1, [[p.c2, 0.42], [p.c3, 0.3], [p.c4, 0.16]].map(([color, share]) => { const f = noise(n, p.n, rnd, 3, 0.75), t = level(f, share); return { color, cover: (i) => (f[i] > t ? 1 : 0) }; }));
  g.imageSmoothingEnabled = false; g.drawImage(c, 0, 0, S, S);
}
function tileTiger(g, S, _, p, rnd) {
  const a = noise(S, 3, rnd, 2), b = noise(S, 5, rnd, 2), f = new Float32Array(S * S);
  for (let y = 0, i = 0; y < S; y++) for (let x = 0; x < S; x++, i++) f[i] = Math.sin(TAU * ((p.n * y) / S + (a[i] - 0.5) * 3.2)) + (b[i] - 0.5) * 3.4;
  const t = level(f, p.s);
  plot(g, S, p.c2, [{ color: p.c1, cover: (i, x, y) => clamp((f[i] - t) / slope(f, S, x, y) + 0.5, 0, 1) }]);
}
function tileContours(g, S, _, p, rnd) {
  const f = noise(S, 3, rnd, 2, 0.35), lw = (S / 1024) * (1 + p.s * 7);
  plot(g, S, p.c2, [{ color: p.c1, cover: (i, x, y) => { const v = f[i] * p.n * 2.2, d = Math.abs(v - Math.round(v)) / (slope(f, S, x, y) * p.n * 2.2); return clamp(lw / 2 - d + 0.5, 0, 1); } }]);
}

// ================================================================== Verzeichnis

const N = (d, max = 8, min = 1, label = 'Anzahl') => ['n', label, min, max, 1, d], PCT = (k, label, d, min = 0.05, max = 1) => [k, label, min, max, 0.01, d, '%'], LEN = (d, label = 'Abstand') => ['l', label, 0.2, 4, 0.05, d, '×'];
const C = (c1, c2, c3, names = []) => [['c1', names[0] || 'Farbe', c1, names === FIG], c2 !== undefined && ['c2', names[1] || '2. Farbe', c2, true], c3 !== undefined && ['c3', names[2] || '3. Farbe', c3, true]].filter(Boolean);
const FIG = ['Füllung', 'Umriss'];
const RED = '#d32020', BLUE = '#1c62d1', WHITE = '#ffffff', BLACK = '#141414', YELLOW = '#ffc400', GREEN = '#2f9e44';
const OUT = PCT('o', 'Umrissdicke', 0, 0, 0.6), TWO = ['Farbe', 'Hintergrund'];

const GROUPS = [
  ['stripes', 'Streifen', { band: true, aspect: 7 }, [
    ['streifen', 'Streifen', stripes, C(RED), [N(1), PCT('s', 'Dicke', 0.6), PCT('t', 'Zuspitzen', 0, 0), PCT('a', 'Schräge Enden', 0, 0)]],
    ['doppel', 'Doppelstreifen', stripes, C(WHITE, null), [N(2), PCT('s', 'Dicke', 0.72), PCT('t', 'Zuspitzen', 0, 0), PCT('a', 'Schräge Enden', 0, 0)]],
    ['renn', 'Rennstreifen', racing, C(WHITE, RED, undefined, ['Farbe', 'Randlinien']), [PCT('s', 'Randlinien', 0.8, 0.2)]],
    ['drei', 'Drei Farben', stripes, C(BLACK, RED, YELLOW), [N(3, 3, 3), PCT('s', 'Dicke', 1, 0.3), PCT('t', 'Zuspitzen', 0, 0), PCT('a', 'Schräge Enden', 0, 0)]],
    ['stufen', 'Abgestuft', graded, C(BLUE, null), [N(5, 9, 2)]],
    ['spitz', 'Zuspitzend', stripes, C(RED, null), [N(3), PCT('s', 'Dicke', 0.6), PCT('t', 'Zuspitzen', 0.9, 0), PCT('a', 'Schräge Enden', 0, 0)]],
    ['schraeg', 'Schrägstriche', slashes, C(RED, null), [LEN(0.8), PCT('s', 'Dicke', 0.55), PCT('a', 'Neigung', 0.7, 0)], { aspect: 2.6 }],
    ['pfeile', 'Pfeilband', chevrons, C(YELLOW, null), [LEN(0.75), PCT('s', 'Dicke', 0.55), PCT('a', 'Spitze', 0.8, 0.1), PCT('f', 'Auslaufen', 0, 0)], { aspect: 4 }],
    ['warn', 'Warnstreifen', hazard, C('#ffd000', BLACK, undefined, TWO), [LEN(1.2)]],
    ['schach', 'Schachband', checker, C(BLACK, WHITE), [N(3, 8, 1, 'Reihen'), LEN(1, 'Feldlänge')]],
    ['einsatz', 'Einsatz-Karo', checker, C('#ffe100', '#0b4fae'), [N(2, 6, 1, 'Reihen'), LEN(2, 'Feldlänge')]],
    ['verlauf', 'Farbverlauf', gradient, C(BLUE, null), [PCT('a', 'Übergang', 0.5, 0)], { aspect: 3 }],
  ]],
  ['waves', 'Wellen & Effekte', { band: true, aspect: 5 }, [
    ['welle', 'Welle', waves, C(BLUE), [N(1), PCT('s', 'Dicke', 0.7), PCT('a', 'Wellenhöhe', 0.5, 0.05, 0.9), LEN(2.4, 'Wellenlänge'), PCT('t', 'Auslaufen', 0, 0)]],
    ['wellen', 'Wellenlinien', waves, C(BLUE, '#63b3ff'), [N(4), PCT('s', 'Dicke', 0.6), PCT('a', 'Wellenhöhe', 0.35, 0.05, 0.9), LEN(2, 'Wellenlänge'), PCT('t', 'Auslaufen', 0, 0)]],
    ['wasser', 'Wellenkante', waveEdge, C('#0d47a1', '#1976d2', '#64b5f6'), [PCT('a', 'Wellenhöhe', 0.5, 0.1), LEN(2, 'Wellenlänge')]],
    ['zickzack', 'Zickzack', zigzag, C(YELLOW, null), [N(1), PCT('s', 'Dicke', 0.7), PCT('a', 'Höhe', 0.55, 0.05, 0.9), LEN(1, 'Zackenlänge')]],
    ['schwung', 'Schwung', swoosh, C(RED, WHITE), [N(2, 3), PCT('s', 'Dicke', 0.8)], { aspect: 4 }],
    ['flammen', 'Flammen', flames, C('#ffd21f', '#e8230c', null, ['Farbe innen', 'Farbe außen', 'Randlinie']), [N(4, 8, 2), PCT('a', 'Unterschied', 0.6, 0)], { aspect: 3, seed: 3 }],
    ['pinsel', 'Pinselstrich', brush, C(WHITE), [PCT('a', 'Trocken', 0.4, 0)], { aspect: 4, seed: 1 }],
    ['tropfen', 'Farbtropfen', drips, C(RED), [LEN(0.4, 'Breite')], { aspect: 2.6, seed: 5 }],
    ['speed', 'Tempolinien', speedLines, C(WHITE, null), [N(7, 20, 2), PCT('s', 'Dicke', 0.7)], { aspect: 4, seed: 2 }],
    ['splitter', 'Splitter', shards, C(RED, '#ff8a00'), [N(26, 80, 6), PCT('s', 'Größe', 0.55, 0.15)], { aspect: 3, seed: 4 }],
    ['raster', 'Punktraster', halftone, C(BLACK), [N(9, 24, 3, 'Reihen')], { aspect: 2.6 }],
    ['herzschlag', 'Herzschlag', heartbeat, C(RED), [PCT('s', 'Dicke', 0.25, 0.05), LEN(2.4, 'Abstand')]],
  ]],
  ['figures', 'Formen', { aspect: 1 }, [
    ['kreis', 'Kreis', figure((g) => { g.arc(0, 0, 1, 0, TAU); g.closePath(); }), C(RED, WHITE, undefined, FIG), [OUT]],
    ['ring', 'Ring', figure((g, p) => { g.arc(0, 0, 1, 0, TAU); g.moveTo(1 - p.s, 0); g.arc(0, 0, 1 - p.s, 0, TAU, true); }), C(YELLOW), [PCT('s', 'Dicke', 0.22, 0.03, 0.95)]],
    ['rechteck', 'Rechteck', box, C(BLUE, WHITE, undefined, FIG), [PCT('r', 'Runde Ecken', 0.3, 0), OUT], { band: true, aspect: 1.7 }],
    ['banner', 'Banner', banner, C(RED, WHITE, undefined, FIG), [OUT], { band: true, aspect: 4 }],
    ['pfeil', 'Pfeil', arrow, C(GREEN), [PCT('s', 'Dicke', 0.45, 0.1)], { band: true, aspect: 2 }],
    ['dreieck', 'Dreieck', figure(regular), C(YELLOW, BLACK, undefined, FIG), [N(3, 12, 3, 'Ecken'), OUT]],
    ['sechseck', 'Sechseck', figure(regular), C('#5f6b7a', WHITE, undefined, FIG), [N(6, 12, 3, 'Ecken'), OUT]],
    ['stern', 'Stern', figure((g, p) => trace(g, starPts(p.n, p.s))), C(YELLOW, BLACK, undefined, FIG), [N(5, 16, 3, 'Zacken'), PCT('s', 'Innen', 0.42, 0.15, 0.95), OUT]],
    ['sheriff', 'Sheriffstern', badge, C('#e3b23c', '#5a3d0a', undefined, FIG), [N(6, 8, 5, 'Zacken'), PCT('o', 'Umrissdicke', 0.15, 0, 0.5)]],
    ['schild', 'Schild', figure(shield), C(BLUE, YELLOW, undefined, FIG), [PCT('o', 'Umrissdicke', 0.18, 0, 0.6)]],
    ['kreuz', 'Kreuz', figure(cross), C(GREEN, WHITE, undefined, FIG), [PCT('s', 'Dicke', 0.34, 0.08, 0.8), OUT]],
    ['blitz', 'Blitz', figure(bolt), C(YELLOW, BLACK, undefined, FIG), [OUT]],
    ['herz', 'Herz', figure(heart), C(RED, WHITE, undefined, FIG), [OUT]],
    ['krone', 'Krone', figure(crown), C('#f2c230', BLACK, undefined, FIG), [OUT]],
    ['strahlen', 'Strahlen', rays, C(YELLOW, null, undefined, TWO), [N(14, 40, 4), PCT('s', 'Dicke', 0.5)]],
    ['ziel', 'Zielscheibe', target, C(RED, WHITE), [N(4, 12, 2, 'Ringe')]],
    ['zahnrad', 'Zahnrad', figure(gear, 'evenodd'), C('#8b97a6'), [N(10, 24, 6, 'Zähne'), PCT('s', 'Loch', 0.35, 0.05, 0.7)]],
    ['krallen', 'Krallen', claws, C(RED, null), [N(4, 6, 2), PCT('s', 'Dicke', 0.7, 0.2)]],
    ['klecks', 'Farbklecks', splat, C(GREEN), [PCT('a', 'Spritzer', 0.6, 0.1)], { seed: 7 }],
  ]],
  ['patterns', 'Muster', { tile: true, aspect: 1.5 }, [
    ['camo', 'Tarnmuster', tileCamo, [['c1', 'Grundfarbe', '#8a8558'], ['c2', 'Fleck 1', '#4c5a32', true], ['c3', 'Fleck 2', '#5b4630', true], ['c4', 'Fleck 3', '#1f2119', true]], [N(5, 12, 2, 'Feinheit')], { seed: 1, size: 768 }],
    ['digital', 'Digital-Tarn', tilePixelCamo, [['c1', 'Grundfarbe', '#9aa1a8'], ['c2', 'Fleck 1', '#6a737c', true], ['c3', 'Fleck 2', '#444c55', true], ['c4', 'Fleck 3', '#23282e', true]], [N(6, 14, 2, 'Feinheit')], { seed: 2 }],
    ['m_streifen', 'Streifen', tileStripes, C('#27518f', WHITE, undefined, TWO), [N(6, 40), PCT('s', 'Dicke', 0.5)]],
    ['m_diagonal', 'Diagonal', tileDiagonal, C(BLACK, '#ffd000', undefined, TWO), [N(6, 40), PCT('s', 'Dicke', 0.5)]],
    ['m_karo', 'Schachbrett', tileChecker, C(BLACK, WHITE), [N(4, 16)]],
    ['m_schotten', 'Schottenkaro', tileTartan, C('#a31621', '#16321f', '#f2d16b'), [N(3, 10)]],
    ['m_rauten', 'Rauten', tileArgyle, C('#24344d', '#8a2432', '#e8e2d0', ['Grundfarbe', 'Rauten', 'Linien']), [N(4, 12)]],
    ['m_punkte', 'Punkte', tileDots, C(WHITE, RED, undefined, TWO), [N(6, 24), PCT('s', 'Größe', 0.45, 0.1)]],
    ['m_sterne', 'Sterne', tileStars, C(WHITE, '#1b2f5b', undefined, TWO), [N(5, 16), PCT('s', 'Größe', 0.6, 0.1)]],
    ['m_wellen', 'Wellen', tileWaves, C('#1976d2', '#0c2d5c', undefined, TWO), [N(6, 20, 2), PCT('s', 'Dicke', 0.45), PCT('a', 'Wellenhöhe', 0.6, 0.1)]],
    ['m_zickzack', 'Zickzack', tileZigzag, C(WHITE, '#263238', undefined, TWO), [N(5, 20), PCT('s', 'Dicke', 0.5), PCT('a', 'Höhe', 0.7, 0.1)]],
    ['m_fisch', 'Fischgrät', tileHerringbone, C('#6b7280', '#374151', undefined, TWO), [N(4, 12), PCT('s', 'Dicke', 0.5)]],
    ['m_waben', 'Waben', tileHex, C('#2b2f36', '#f0a202', undefined, ['Waben', 'Fugen']), [N(7, 20, 2), PCT('s', 'Fugen', 0.2, 0.03, 0.9)]],
    ['m_gitter', 'Gitter', tileGrid, C('#38bdf8', '#0b1220', undefined, TWO), [N(8, 40), PCT('s', 'Dicke', 0.08, 0.02, 0.9)]],
    ['m_ziegel', 'Ziegel', tileBricks, C('#9c4a35', '#cfc8bd', undefined, ['Steine', 'Fugen']), [N(4, 12), PCT('s', 'Fugen', 0.2, 0.04, 0.8)], { seed: 1 }],
    ['m_carbon', 'Carbon', tileCarbon, C('#111316', '#4a4f57'), [N(6, 16)]],
    ['m_lowpoly', 'Dreiecke', tileLowpoly, C('#0f766e', '#5eead4'), [N(7, 18, 3)], { seed: 1 }],
    ['m_leopard', 'Leopard', tileLeopard, C('#d9a95b', '#a8672a', '#22160c', ['Grundfarbe', 'Fleck innen', 'Fleck außen']), [N(8, 16, 3)], { seed: 1 }],
    ['m_tiger', 'Tiger', tileTiger, C(BLACK, '#e87a1d', undefined, ['Streifen', 'Hintergrund']), [N(8, 20, 3), PCT('s', 'Dicke', 0.42, 0.1, 0.85)], { seed: 1, size: 768 }],
    ['m_hoehen', 'Höhenlinien', tileContours, C('#d6dde6', '#1f2733', undefined, ['Linien', 'Hintergrund']), [N(6, 16, 2), PCT('s', 'Dicke', 0.25, 0.05)], { seed: 1, size: 768 }],
    ['m_spritzer', 'Farbspritzer', tileSpeckles, C(WHITE, '#ff3b7b', null, ['Farbe', '2. Farbe', 'Hintergrund']), [N(8, 30, 2, 'Menge'), PCT('s', 'Größe', 0.6, 0.1)], { seed: 1 }],
  ]],
];

const ALL = new Map();
export const SHAPE_GROUPS = GROUPS.map(([id, label, base, items]) => ({
  id, label,
  items: items.map(([key, name, draw, colors, opts, extra]) => { const d = { id: key, name, draw, colors, opts, group: id, ...base, ...extra }; ALL.set(key, d); return d; }),
}));
export const shapeOf = (id) => ALL.get(id);

/** Neue Form mit den Grundeinstellungen; keep = bisherige Form, deren selbst gewählte Farben übernommen werden. */
export function newShape(id, keep) {
  const d = ALL.get(id), s = { id };
  for (const [k, , v] of d.colors) s[k] = v;
  for (const [k, , , , , v] of d.opts) s[k] = v;
  if (d.seed !== undefined) s.seed = d.seed;
  if (d.tile) s.k = 2;   // Kacheln je Höhe, wenn das Muster nur an einer Stelle sitzt
  if (keep) for (const [k, , v] of ALL.get(keep.id).colors) if (keep[k] && keep[k] !== v && k in s) s[k] = keep[k];
  return s;
}

const tiles = new Map();
function tileOf(d, s, size) {
  const { k: _, ...rest } = s, key = `${size}${JSON.stringify(rest)}`;
  let c = tiles.get(key);
  if (!c) {
    c = canvas(size, size);
    d.draw(c.getContext('2d'), size, size, s, random(s.seed));
    tiles.set(key, c);
    if (tiles.size > 6) tiles.delete(tiles.keys().next().value);
  }
  return c;
}

/** Seitenverhältnis, mit dem gezeichnet wird (grob gerastert, damit beim Ziehen nicht jeder Pixel ein neues Bild ergibt). */
export function shapeAspect(s, w, h) {
  const d = ALL.get(s.id);
  if (!(d.band || d.tile) || !(w > 0) || !(h > 0)) return d.aspect;
  return 2 ** (Math.round(Math.log2(clamp(w / h, 1 / 40, 40)) * 24) / 24);
}

/** Form zeichnen. whole = nahtlose Kachel für „Ganze Fläche“. */
export function drawShape(s, { aspect, whole = false, size = 0 } = {}) {
  const d = ALL.get(s.id);
  if (d.tile && whole) return tileOf(d, s, size || d.size || TILE);
  const a = aspect || d.aspect, long = size || (d.band || d.tile ? clamp(256 * Math.max(a, 1 / a), 768, 2048) : 768);
  const c = canvas(a >= 1 ? long : long * a, a >= 1 ? long / a : long), g = c.getContext('2d');
  if (d.tile) {
    const t = tileOf(d, s, size ? 256 : d.size || TILE), p = g.createPattern(t, 'repeat'), k = c.height / ((s.k || 2) * t.height);
    p.setTransform(new DOMMatrix().scale(k, k));
    g.imageSmoothingQuality = 'high'; g.fillStyle = p; g.fillRect(0, 0, c.width, c.height);
  } else d.draw(g, c.width, c.height, s, random(s.seed));
  return c;
}

/** Kleines Bild für die Auswahl. */
export function shapeThumb(id) {
  const d = ALL.get(id), s = newShape(id);
  if (d.tile) s.k = 0.75;
  return drawShape(s, { aspect: d.tile ? 1.55 : d.band ? Math.min(d.aspect, 2.4) : d.aspect, size: d.band || d.tile ? 184 : 120 }).toDataURL('image/png');
}
