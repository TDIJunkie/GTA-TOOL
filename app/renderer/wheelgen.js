'use strict';
// Felgen-Baukasten: rechnet aus Reglern eine Felge und einen Reifen (reine Mathematik, ohne 3D-Bibliothek – läuft auch in Node).
// Maße wie bei GTA: Achse = X, Außenseite = −X, Durchmesser 1 m, Breite rund 0,5 m. Das Spiel skaliert die Felge aufs Auto.
// Ergebnis je Detailstufe: { paint|fix|side|tread: { v: [18 Werte je Punkt], i: [...] } }

const WheelGen = (() => {
  const FLOATS = 18;            // Position 3, Normale 3, UV0 2, UV1 2, Farbe 4, Tangente 4
  const TAU = Math.PI * 2;
  const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
  const lerp = (a, b, t) => a + (b - a) * t;
  const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
  const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
  const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
  const norm = (a) => { const l = Math.hypot(a[0], a[1], a[2]) || 1; return [a[0] / l, a[1] / l, a[2] / l]; };
  const polar = (x, r, a) => [x, r * Math.cos(a), r * Math.sin(a)];

  // Feste Farben liegen in einer kleinen Farbtafel (4×4 Felder); jedes Bauteil zeigt mit seiner UV auf ein Feld.
  const SLOTS = ['felge', 'rand', 'kappe', 'schrauben', 'innen', 'bremse', 'nieten', 'nabe'];
  const slotUv = (s) => { const k = typeof s === 'number' ? s : Math.max(0, SLOTS.indexOf(s)); return [((k % 4) + 0.5) / 4, (Math.floor(k / 4) + 0.5) / 4]; };

  const PAINT_UV = [0.925, 0.95];   // glatte Stelle der gemeinsamen GTA-Texturen (wie bei den Original-Felgen)

  class Mesh {
    constructor() { this.v = []; this.i = []; }
    get count() { return this.v.length / FLOATS; }
    add(p, n, uv, uv1) {
      // UV1 = Kreisbild der Felge (Schmutz-Textur des Spiels)
      const d = uv1 || [clamp(0.5 - p[1] * 0.94, 0, 1), clamp(0.5 - p[2] * 0.94, 0, 1)];
      this.v.push(p[0], p[1], p[2], n[0], n[1], n[2], uv[0], uv[1], d[0], d[1], 255, 255, 255, 255, 0, 0, 0, 1);
      return this.count - 1;
    }
    pos(k) { return this.v.slice(k * FLOATS, k * FLOATS + 3); }
    /** Dreieck so drehen, dass seine Vorderseite zur Normalen zeigt */
    tri(a, b, c) {
      const A = this.pos(a), B = this.pos(b), C = this.pos(c), f = cross(sub(B, A), sub(C, A));
      if (Math.hypot(...f) < 1e-10) return;
      const n = [0, 1, 2].map((j) => this.v[a * FLOATS + 3 + j] + this.v[b * FLOATS + 3 + j] + this.v[c * FLOATS + 3 + j]);
      if (dot(f, n) >= 0) this.i.push(a, b, c); else this.i.push(a, c, b);
    }
    quad(a, b, c, d) { this.tri(a, b, c); this.tri(a, c, d); }
    /** Ebene Fläche mit eigener Normalen (Vieleck, konvex) */
    face(pts, uvs, hint) {
      let n = [0, 0, 0];
      for (let k = 1; k + 1 < pts.length; k++) { const c = cross(sub(pts[k], pts[0]), sub(pts[k + 1], pts[0])); n = [n[0] + c[0], n[1] + c[1], n[2] + c[2]]; }
      if (Math.hypot(...n) < 1e-12) return;
      n = norm(n);
      if (hint && dot(n, hint) < 0) n = n.map((x) => -x);
      const s = pts.map((p, k) => this.add(p, n, uvs[k] || uvs[0]));
      for (let k = 1; k + 1 < s.length; k++) this.tri(s[0], s[k], s[k + 1]);
    }
  }

  /**
   * Drehkörper. pts = [[x, r, scharf?]], out(x,r) → Richtung [nx, nr], in die die Fläche zeigen soll.
   * uvAt(k, u) liefert die UV; ohne uvAt gilt die feste uv.
   */
  function lathe(m, pts, seg, uv, { flip = 1, uvAt = null, from = 0, to = TAU, split = 1 } = {}) {
    // Normale je Teilstück, an weichen Punkten gemittelt
    const seg2 = [];
    for (let k = 0; k + 1 < pts.length; k++) {
      const dx = pts[k + 1][0] - pts[k][0], dr = pts[k + 1][1] - pts[k][1], l = Math.hypot(dx, dr) || 1;
      seg2.push([(-dr / l) * flip, (dx / l) * flip]);
    }
    const rows = [];
    for (let k = 0; k + 1 < pts.length; k++) {
      const n0 = k > 0 && !pts[k][2] ? [seg2[k - 1][0] + seg2[k][0], seg2[k - 1][1] + seg2[k][1]] : seg2[k];
      const n1 = k + 2 < pts.length && !pts[k + 1][2] ? [seg2[k][0] + seg2[k + 1][0], seg2[k][1] + seg2[k + 1][1]] : seg2[k];
      rows.push([k, n0], [k + 1, n1]);
    }
    const per = seg / split;
    for (let q = 0; q < rows.length; q += 2) {
      for (let s = 0; s < split; s++) {
        const ids = [[], []];
        for (let e = 0; e < 2; e++) {
          const [k, nn] = rows[q + e], l = Math.hypot(nn[0], nn[1]) || 1, [x, r] = pts[k];
          for (let j = 0; j <= per; j++) {
            const a = from + (to - from) * ((s * per + j) / seg);
            ids[e].push(m.add(polar(x, r, a), [nn[0] / l, (nn[1] / l) * Math.cos(a), (nn[1] / l) * Math.sin(a)], uvAt ? uvAt(k, j / per) : uv));
          }
        }
        for (let j = 0; j < per; j++) m.quad(ids[0][j], ids[0][j + 1], ids[1][j + 1], ids[1][j]);
      }
    }
  }

  // ================================================================ Felge

  const RIM = {
    style: 'gerade', spokes: 5, size: 0.37, inner: 0.05, outer: 0.05, thick: 0.05, twist: 0, concave: 0.05, curve: 1.6, split: 0.5, edge: 0.35,
    lip: 0.018, lipDepth: 0.03, hub: 0.075, cap: 0.032, capShape: 'flach', nuts: 5, rivets: 0, brake: true,
    colors: { felge: 'lack', rand: 'lack', kappe: '#15171a', schrauben: '#8d9299', innen: '#1b1d20', bremse: '#7a7d80', nieten: '#c9ccd1', nabe: 'lack' },
    gloss: { felge: 0.8, rand: 0.9, kappe: 0.6, schrauben: 0.8, innen: 0.35, bremse: 0.7, nieten: 0.9, nabe: 0.8 },
  };
  const STYLES = {
    gerade: { name: 'Gerade Speichen', icon: '✳', set: { spokes: 5, inner: 0.05, outer: 0.05, twist: 0 } },
    stern: { name: 'Breiter Stern', icon: '⭐', set: { spokes: 5, inner: 0.075, outer: 0.045, twist: 0 } },
    doppel: { name: 'Doppelspeichen', icon: '⏸', set: { spokes: 5, inner: 0.022, outer: 0.024, twist: 0, split: 0.5 } },
    y: { name: 'Y-Speichen', icon: '🇾', set: { spokes: 7, inner: 0.03, outer: 0.022, twist: 0, split: 0.5 } },
    v: { name: 'V-Speichen', icon: '✌', set: { spokes: 6, inner: 0.024, outer: 0.022, twist: 0, split: 0.55 } },
    kreuz: { name: 'Kreuzspeichen', icon: '🕸', set: { spokes: 10, inner: 0.016, outer: 0.016, twist: 0, split: 1 } },
    turbine: { name: 'Turbine', icon: '🌀', set: { spokes: 12, inner: 0.024, outer: 0.05, twist: 28 } },
    draht: { name: 'Drahtspeichen', icon: '🚲', set: { spokes: 24, inner: 0.0045, outer: 0.0045, twist: 0, thick: 0.009, split: 1, concave: -0.03, hub: 0.06 } },
    loch: { name: 'Lochscheibe', icon: '🔘', set: { spokes: 8, split: 0.55, thick: 0.03, concave: 0.03, twist: 0 } },
    scheibe: { name: 'Geschlossen', icon: '⚪', set: { spokes: 12, inner: 0.02, outer: 0.03, thick: 0.03, concave: 0.0, twist: 0 } },
  };

  function rim(q, lod, out) {
    const d = { ...RIM, ...q, colors: { ...RIM.colors, ...(q.colors || {}) } };
    const hi = lod === 0, seg = [64, 32, 18][lod], steps = [9, 4, 2][lod];
    const mesh = (slot) => (d.colors[slot] === 'lack' ? (out.paint = out.paint || new Mesh()) : (out.fix = out.fix || new Mesh()));
    const uvOf = (slot) => (d.colors[slot] === 'lack' ? PAINT_UV : slotUv(slot));
    const R = d.size - 0.014, X0 = -0.232, X1 = 0.215;
    const lipIn = R - 0.012 - d.lip;                 // hier beginnen die Speichen
    const xFace = X0 + 0.012 + d.lipDepth;           // Tiefe der Speichen am Rand
    const xHub = clamp(xFace + d.concave, X0 + 0.004, 0.09);
    const front = (r) => lerp(xHub, xFace, Math.pow(clamp((r - d.hub * 0.6) / (lipIn - d.hub * 0.6), 0, 1), d.curve));

    // Rand (Horn) außen und Stufe bis zu den Speichen
    lathe(mesh('rand'), [[X0 + 0.02, R + 0.014, 1], [X0 + 0.004, R + 0.013], [X0, R + 0.005], [X0 + 0.004, R - 0.008], [X0 + 0.012, R - 0.012, 1], [xFace + 0.004, lipIn + 0.002, 1], [xFace + 0.006, lipIn - 0.006, 1]]
      .filter((p, k) => hi || k !== 1), seg, uvOf('rand'), { flip: -1 });
    // Innenbett bis nach hinten, von beiden Seiten geschlossen
    lathe(mesh('innen'), [[xFace + 0.006, lipIn - 0.006, 1], [xFace + 0.05, lipIn - 0.016], [X1 - 0.03, lipIn - 0.01], [X1, R - 0.01, 1], [X1 + 0.004, R + 0.012, 1], [X1 - 0.018, R + 0.014, 1]].filter((p, k) => hi || k !== 1), seg, uvOf('innen'), { flip: -1 });

    // Speichen
    const N = Math.round(clamp(d.spokes, 1, 40)), pitch = TAU / N, tw = (d.twist * Math.PI) / 180;
    const r0 = d.hub * 0.75, r1 = lipIn + 0.004;
    const jobs = [];                                 // je Speiche: ab → bis, Winkel und halbe Breite über t
    const w = (t) => lerp(d.inner, d.outer, t);
    const sp = d.split;
    for (let k = 0; k < N; k++) {
      const a = Math.PI / 2 + k * pitch, tws = (t) => tw * t * t;
      if (d.style === 'doppel') for (const s of [-1, 1]) jobs.push({ r0, r1, a: (t) => a + tws(t) + s * lerp(d.inner * 1.4 / d.hub, pitch * 0.5 * sp, Math.pow(t, 0.75)) * (t < 0 ? 0 : 1), h: w });
      else if (d.style === 'v') for (const s of [-1, 1]) jobs.push({ r0, r1, a: (t) => a + tws(t) + s * pitch * 0.5 * sp * t, h: w });
      else if (d.style === 'y') {
        const rm = lerp(r0, r1, 0.45);
        jobs.push({ r0, r1: rm + 0.012, a: (t) => a + tws(t * 0.45), h: (t) => lerp(d.inner, d.inner * 0.9, t) });
        for (const s of [-1, 1]) jobs.push({ r0: rm - 0.012, r1, a: (t) => a + tws(0.45 + 0.55 * t) + s * (pitch * 0.5 * sp * t + 0.35 * d.inner / rm * (1 - t)), h: (t) => lerp(d.inner * 0.62, d.outer, t) });
      } else if (d.style === 'kreuz') for (const s of [-1, 1]) jobs.push({ r0, r1, a: (t) => a + tws(t) + s * pitch * sp * t, h: w, lift: s * 0.0015 });
      else if (d.style === 'draht') for (const s of [-1, 1]) jobs.push({ r0, r1, a: (t) => a + s * pitch * sp * 1.5 * t, h: w, lift: s * 0.012 * 1, wire: true });
      else if (d.style === 'loch') {
        const rc = lerp(d.hub * 1.1, r1, 0.62), hr = Math.min(pitch * rc * 0.46, (r1 - d.hub) * 0.42) * clamp(sp * 1.6, 0.2, 1);
        // Steg zwischen zwei runden Löchern; ober- und unterhalb der Löcher schließen sich die Stege zur Scheibe
        jobs.push({ r0, r1, fine: true, a: () => a, h: (t) => { const r = lerp(r0, r1, t), dr = r - rc, cut = Math.abs(dr) < hr ? Math.sqrt(hr * hr - dr * dr) : 0; return Math.max(0.002, Math.tan(pitch / 2) * r - cut); }, open: true });
      } else jobs.push({ r0, r1, a: (t) => a + tws(t), h: w });
    }
    if (d.style === 'scheibe') lathe(mesh('felge'), [[front(d.hub * 0.7) + 0.012, d.hub * 0.7], ...[0.25, 0.5, 0.75].map((t) => { const r = lerp(d.hub * 0.7, lipIn, t); return [front(r) + 0.012, r]; }), [front(lipIn) + 0.012, lipIn + 0.004]], seg, uvOf('felge'));

    const M = mesh('felge'), uv = uvOf('felge');
    for (const j of jobs) {
      const n = (j.fine ? [16, 9, 6] : [steps, steps, steps])[lod], rows = [];
      for (let k = 0; k <= n; k++) {
        const t = k / n, r = lerp(j.r0, j.r1, t), a = j.a(t);
        const max = Math.tan(Math.min(pitch, 1.4) / 2) * r * (j.wire ? 1 : j.open ? 1 : 1.02);
        const h = Math.min(j.h(t), max), bev = Math.min(h * d.edge, d.thick * 0.6, 0.02), x = front(r) + (j.lift || 0);
        // Querschnitt: Rücken links → Kante links → Vorderseite → Kante rechts → Rücken rechts
        const sec = lod === 2 ? [[x + d.thick, -h], [x + bev * 0.6, -h], [x, -(h - bev)], [x, h - bev], [x + bev * 0.6, h], [x + d.thick, h]]
          : [[x + d.thick, -h * 0.8], [x + bev * 0.8, -h], [x, -(h - bev)], [x, h - bev], [x + bev * 0.8, h], [x + d.thick, h * 0.8]];
        rows.push(sec.map(([px, s]) => { const c = Math.cos(a), si = Math.sin(a); return [px, r * c - s * si, r * si + s * c]; }));
      }
      // Fünf Streifen mit eigenen Normalen (scharfe Kanten wie gefräst), entlang der Speiche weich; Rückseite nur in der höchsten Stufe
      const strips = [[0, 1], [1, 2], [2, 3], [3, 4], [4, 5], ...(hi ? [[5, 0]] : [])];
      for (const [s0, s1] of strips) {
        const nrm = rows.map((_, k) => {
          const A = rows[Math.max(0, k - 1)], B = rows[Math.min(n, k + 1)];
          const al = sub([0, 1, 2].map((q2) => (B[s0][q2] + B[s1][q2]) / 2), [0, 1, 2].map((q2) => (A[s0][q2] + A[s1][q2]) / 2));
          return norm(cross(sub(rows[k][s1], rows[k][s0]), al));
        });
        // nach außen zeigen lassen: weg von der Mitte des Querschnitts
        const mid = Math.floor(n / 2), cen = [0, 1, 2].map((q2) => rows[mid].reduce((s, p) => s + p[q2], 0) / 6);
        const sign = dot(nrm[mid], sub([0, 1, 2].map((q2) => (rows[mid][s0][q2] + rows[mid][s1][q2]) / 2), cen)) < 0 ? -1 : 1;
        const ids = rows.map((row, k) => [s0, s1].map((s) => M.add(row[s], nrm[k].map((x) => x * sign), uv)));
        for (let k = 0; k < n; k++) M.quad(ids[k][0], ids[k][1], ids[k + 1][1], ids[k + 1][0]);
      }
    }

    // Nabe, Schrauben, Kappe
    const xn = xHub - 0.004;
    lathe(mesh('nabe'), [[xn + 0.05, d.hub, 1], [xn + 0.006, d.hub], [xn, d.hub - 0.006, 1], [xn, d.cap, 1]], seg / (hi ? 2 : 1) | 0 || 12, uvOf('nabe'), { flip: -1 });
    const cs = hi ? 24 : 12, cap = { flach: [[0, 1], [0.004, 0.93], [0.004, 0]], rund: [[0, 1], [0.007, 0.8], [0.012, 0.45], [0.013, 0]], spitz: [[0, 1], [0.012, 0.75], [0.03, 0.35], [0.04, 0]], tief: [[0, 1], [0.003, 0.95], [-0.012, 0.8], [-0.012, 0]] }[d.capShape] || [];
    lathe(mesh('kappe'), cap.map(([x, r]) => [xn - x, r * d.cap]), cs, uvOf('kappe'), { flip: -1 });
    if (d.nuts > 0 && lod < 2) {
      const rn = (d.hub + d.cap) / 2, nr = Math.min(0.0095, (d.hub - d.cap) * 0.36), S = mesh('schrauben'), su = uvOf('schrauben');
      for (let k = 0; k < d.nuts; k++) knob(S, xn, rn, Math.PI / 2 + (k * TAU) / d.nuts, nr, 0.012, 6, su);
    }
    if (d.rivets > 0 && lod < 2) {
      const S = mesh('nieten'), su = uvOf('nieten'), rr = lipIn + Math.max(0.004, d.lip * 0.5), slope = (rr - lipIn) / (R - 0.012 - lipIn || 1);
      for (let k = 0; k < d.rivets; k++) knob(S, lerp(xFace + 0.004, X0 + 0.012, slope), rr, (k * TAU) / d.rivets, Math.min(0.006, d.lip * 0.4 + 0.002), 0.005, hi ? 6 : 4, su);
    }
    if (d.brake) {
      const x = Math.max(0.03, xHub + d.thick + 0.02), rb = Math.min(R - 0.08, 0.27);
      lathe(mesh('bremse'), [[x + 0.02, rb, 1], [x, rb, 1], [x, rb * 0.55, 1], [x - 0.012, rb * 0.5, 1], [x - 0.012, 0.012]], hi ? 40 : 18, uvOf('bremse'), { flip: -1 });
      lathe(mesh('bremse'), [[x + 0.02, rb, 1], [x + 0.02, 0.012]], hi ? 24 : 12, uvOf('bremse'));
    } else lathe(mesh('innen'), [[0.1, lipIn, 1], [0.1, 0.01]], seg, uvOf('innen'), { flip: -1 });
    return { rimRadius: d.size };
  }

  /** Kleiner Kopf (Radmutter, Niete) auf der Außenseite */
  function knob(m, x, r, a, rad, high, n, uv) {
    const c = polar(x, r, a), ring = (k, s) => [Math.cos((k * TAU) / n) * s, Math.sin((k * TAU) / n) * s];
    const top = [], P = (k, s, dx) => { const [y, z] = ring(k, s); return [c[0] - dx, c[1] + y, c[2] + z]; };
    for (let k = 0; k < n; k++) {
      m.face([P(k, rad, 0), P(k + 1, rad, 0), P(k + 1, rad * 0.85, high), P(k, rad * 0.85, high)], [uv], [0, ...ring(k + 0.5, 1)]);
      top.push(P(k, rad * 0.85, high));
    }
    m.face(top, [uv], [-1, 0, 0]);
  }

  // ================================================================ Reifenprofil

  // Ein Muster = Blöcke auf einer Kachel: u 0…1 rund um den Reifen, v −1…1 quer (−1 = Außenseite). Zwischen den Blöcken liegen Rillen.
  const box = (u0, v0, u1, v1, slant = 0) => [[u0, v0], [u1, v0], [u1 + slant, v1], [u0 + slant, v1]];
  const mirror = (p) => p.map(([u, v]) => [u, -v]);
  const both = (l) => [...l, ...l.map(mirror)];
  const cuts = (l) => [...l, ...l.map(([a, b, c, e]) => [a, -b, c, -e])];         // feine Einschnitte (nur in der Textur)
  const TREADS = {
    slick: { name: 'Slick (glatt)', tiles: 16, depth: 0, blocks: [] },
    semi: { name: 'Semi-Slick', tiles: 14, depth: 0.007, blocks: [...both([box(0, 0.06, 1, 0.46), [[0.06, 0.5], [0.92, 0.5], [0.70, 1], [-0.16, 1]]]), box(0, -0.06, 1, 0.06)], sipes: cuts([[0.2, 0.12, 0.55, 0.4]]) },
    strasse: { name: 'Straße', tiles: 26, depth: 0.009, blocks: [box(0, -0.12, 1, 0.12), ...both([box(0.04, 0.18, 0.94, 0.5, 0.18), box(0.05, 0.57, 0.93, 1, 0.1)])], sipes: cuts([[0.5, 0.22, 0.62, 0.46], [0.5, 0.62, 0.55, 0.9]]) },
    sport: { name: 'Sport (V-Form)', tiles: 20, depth: 0.01, blocks: both([[[0.02, 0.05], [0.86, 0.05], [1.26, 0.5], [0.42, 0.5]], [[0.46, 0.56], [1.3, 0.56], [1.55, 1], [0.71, 1]]]), directional: true },
    regen: { name: 'Regen', tiles: 22, depth: 0.012, blocks: both([[[0.05, 0.09], [0.72, 0.09], [1.05, 0.42], [0.38, 0.42]], [[0.43, 0.48], [1.1, 0.48], [1.3, 0.72], [0.63, 0.72]], [[0.68, 0.78], [1.35, 0.78], [1.5, 1], [0.83, 1]]]), directional: true },
    winter: { name: 'Winter', tiles: 26, depth: 0.013, blocks: both([[[0.06, 0.04], [0.82, 0.04], [1.0, 0.32], [0.24, 0.32]], [[0.3, 0.4], [1.06, 0.4], [1.2, 0.64], [0.44, 0.64]], [[0.5, 0.72], [1.26, 0.72], [1.34, 1], [0.58, 1]]]), sipes: cuts([0.25, 0.42, 0.59].flatMap((u) => [[u, 0.07, u + 0.17, 0.29], [u + 0.24, 0.43, u + 0.36, 0.61], [u + 0.43, 0.75, u + 0.5, 0.97]])), directional: true },
    gelaende: { name: 'Gelände (AT)', tiles: 20, depth: 0.02, blocks: [...both([[[0.05, 0.05], [0.62, 0.05], [0.8, 0.22], [0.66, 0.42], [0.1, 0.42], [0.22, 0.22]]]), ...both([[[0.12, 0.52], [0.78, 0.52], [0.7, 1], [0.04, 1]]])], sipes: cuts([[0.3, 0.1, 0.45, 0.36], [0.4, 0.58, 0.36, 0.8]]), offset: 0.5 },
    matsch: { name: 'Matsch (grob)', tiles: 15, depth: 0.034, blocks: [...both([[[0.02, 0.06], [0.42, 0.06], [0.62, 0.5], [0.22, 0.5]], [[0.1, 0.62], [0.58, 0.62], [0.58, 1], [0.1, 1]]])], offset: 0.5 },
    drag: { name: 'Drag', tiles: 16, depth: 0.006, blocks: [box(0, -0.42, 1, 0.42), ...both([box(0, 0.47, 1, 1)])] },
    oldtimer: { name: 'Oldtimer (Zickzack)', tiles: 34, depth: 0.01, blocks: [-0.8, -0.4, 0, 0.4, 0.8].flatMap((v) => [[[0, v - 0.15], [0.5, v - 0.11], [0.5, v + 0.19], [0, v + 0.15]], [[0.5, v - 0.11], [1, v - 0.15], [1, v + 0.15], [0.5, v + 0.19]]]), flush: 0.5 },
    motorrad: { name: 'Motorrad', tiles: 12, depth: 0.007, blocks: both([[[0.0, 0], [0.55, 0], [0.95, 0.75], [0.4, 0.75]], [[0.6, 0.0], [0.96, 0], [1.36, 0.75], [1.0, 0.75]], box(0, 0.8, 1, 1)]), directional: true },
    eigen: { name: 'Eigenes Bild', tiles: 16, depth: 0, blocks: [] },
  };

  /** Konvexes Vieleck an einer Geraden abschneiden (axis 0 = u, 1 = v). */
  function clip(poly, axis, at, keepLess) {
    const res = [], inside = (p) => (keepLess ? p[axis] <= at + 1e-9 : p[axis] >= at - 1e-9);
    for (let k = 0; k < poly.length; k++) {
      const a = poly[k], b = poly[(k + 1) % poly.length], ia = inside(a), ib = inside(b);
      if (ia) res.push(a);
      if (ia !== ib) { const t = (at - a[axis]) / (b[axis] - a[axis]); res.push([lerp(a[0], b[0], t), lerp(a[1], b[1], t)]); }
    }
    return res.length > 2 ? res : [];
  }
  /** Wie oft sich das Muster um den Reifen wiederholt */
  const tileCount = (q) => Math.max(6, Math.round((TREADS[q.tread] || TREADS.strasse).tiles / clamp(q.blocks || 1, 0.5, 2)));
  /** Alle Blöcke einer Kachel, am Rand umgebrochen – für Modell und Textur gleich. */
  function treadBlocks(q) {
    const t = TREADS[q.tread] || TREADS.strasse, gap = clamp(q.gap == null ? 1 : q.gap, 0.3, 2);
    const list = [];
    for (const b of t.blocks) {
      const off = t.offset && b[0][1] < 0 ? t.offset : 0, cu = b.reduce((s, p) => s + p[0], 0) / b.length, cv = b.reduce((s, p) => s + p[1], 0) / b.length;
      const full = b.some((p) => p[0] <= 0) && b.some((p) => p[0] >= 1);           // durchlaufende Rippe: längs nicht schrumpfen
      const k = 1 - (gap - 1) * 0.12;
      const g = b.map(([u, v]) => [(full || t.flush ? u : cu + (u - cu) * k) + off, clamp(Math.abs(v) >= 1 ? v : cv + (v - cv) * k, -1, 1)]);
      for (const s of [-2, -1, 0, 1, 2]) {
        const c = clip(clip(g.map(([u, v]) => [u + s, v]), 0, 0, false), 0, 1, true);
        if (c.length) list.push(c);
      }
    }
    return list;
  }

  // ================================================================ Reifen

  const TIRE = {
    tread: 'strasse', width: 1, blocks: 1, depth: 1, gap: 1, shoulder: 0.5, bulge: 0.5, repeat: 2, stretch: 0,
    rubber: '#17181a', side: [], stripes: [], small: true, image: null, imageScale: 1,
  };

  /** Umriss des Reifens (halb): Felge → Flanke → Schulter → Lauffläche; x ist die halbe Breite. */
  function outline(q, R) {
    const d = { ...TIRE, ...q }, t = TREADS[d.tread] || TREADS.strasse;
    const W = 0.25 * d.width, half = W * 0.9, H = 0.5 - R, sh = lerp(0.012, 0.05, d.shoulder) * clamp(H / 0.13, 0.5, 1.6);
    const bead = 0.212, bul = lerp(0, 0.016, d.bulge) * clamp(H / 0.13, 0.4, 1.8), wall = lerp(W, W * 0.93, clamp(d.stretch, 0, 1));
    const side = [
      [bead, R], [lerp(bead, wall, 0.75), R + H * 0.12], [wall + bul * 0.6, R + H * 0.3], [wall + bul, R + H * 0.48],
      [wall + bul * 0.7, R + H * 0.68], [lerp(wall, half, 0.25), 0.5 - sh * 0.95],
    ];
    const depth = t.depth * clamp(d.depth, 0.2, 2);
    const crown = (v) => { const a = Math.abs(v), k = clamp((a - 0.62) / 0.38, 0, 1); return 0.5 - sh * 0.62 * k * k - 0.004 * a * a; };
    return { d, t, side, half, depth, crown, H };
  }

  const TREAD_V = 0.92;    // darunter liegt in der Textur ein Streifen für den Rillengrund
  function tire(q, R, lod, out) {
    const o = outline(q, R), { d, t, side, half, crown } = o;
    const seg = [72, 36, 24][lod], S = (out.side = out.side || new Mesh()), T = (out.tread = out.tread || new Mesh());
    const rep = clamp(Math.round(d.repeat), 1, 4), hi = lod === 0 && o.depth > 0;
    const depth = hi ? o.depth : 0;
    const wallPts = [...side, [half, crown(1), 1]];
    if (hi) wallPts.push([half * 0.985, crown(1) - depth, 1]);
    const len = [0]; for (let k = 1; k < side.length + 1; k++) len.push(len[k - 1] + Math.hypot(wallPts[k][0] - wallPts[k - 1][0], wallPts[k][1] - wallPts[k - 1][1]));
    const total = len[side.length];
    const pts = (hi ? wallPts.slice(0, side.length + 1) : wallPts).filter((p, k) => lod < 2 || [0, 2, 4, 5, 6].includes(k));
    const vOf = pts.map((p) => 1 - len[wallPts.indexOf(p)] / total);
    // Mit groben Blöcken endet die Flanke am Rillengrund; die Blöcke stehen darüber hinaus
    const cut = (l) => (hi ? l.map((p, k) => (k === l.length - 1 ? [p[0], p[1] - depth, 1] : p)) : l);
    for (const s of [-1, 1]) {
      const l = cut(pts).map(([x, r, e]) => [x * s, r, e]);
      lathe(S, l, seg, null, { flip: s > 0 ? -1 : 1, split: rep, uvAt: (k, u) => [s < 0 ? u : 1 - u, clamp(vOf[k], 0.002, 0.998)] });
    }
    // Innenseite am Wulst, damit zwischen Felge und Reifen kein Spalt offen ist
    const seat = [[-0.212, R, 1], [-0.2, R - 0.012, 1], [0.2, R - 0.012, 1], [0.212, R, 1]];
    if (lod < 2) lathe(S, seat, Math.max(24, seg / 2), [0.5, 0.995], { flip: 1 });

    const tiles = tileCount(d), vs = lod === 2 ? [-1, 0, 1] : lod === 1 ? [-1, -0.75, 0, 0.75, 1] : [-1, -0.86, -0.7, 0, 0.7, 0.86, 1];
    const P = (u, v, k, low) => polar(v * half, crown(v) - low, ((k + u) / tiles) * TAU);
    const tv = (v) => ((v + 1) / 2) * TREAD_V, groove = [0.5, (1 + TREAD_V) / 2];
    const crownN = (v) => { const e = 0.02, dr = (crown(v + e) - crown(v - e)) / (2 * e * half); const l = Math.hypot(1, dr); return [-dr / l, 1 / l]; };
    const N = (u, v, k) => { const a = ((k + u) / tiles) * TAU, [nx, nr] = crownN(v); return [nx, nr * Math.cos(a), nr * Math.sin(a)]; };
    const sub2 = Math.max(1, Math.round(seg / tiles));
    if (!hi) {
      for (let k = 0; k < tiles; k++) {
        const g = [];
        for (let j = 0; j <= sub2; j++) g.push(vs.map((v) => T.add(P(j / sub2, v, k, 0), N(j / sub2, v, k), [j / sub2, tv(v)])));
        for (let j = 0; j < sub2; j++) for (let i = 0; i + 1 < vs.length; i++) T.quad(g[j][i], g[j + 1][i], g[j + 1][i + 1], g[j][i + 1]);
      }
      return o;
    }
    // Rillengrund und darauf echte Blöcke
    const gs = Math.max(40, tiles * 2);
    lathe(T, vs.map((v) => [v * half, crown(v) - depth]), gs, groove, { flip: 1 });
    const blocks = treadBlocks(d), cells = [];
    for (const b of blocks) for (let j = 0; j < sub2; j++) for (let i = 0; i + 1 < vs.length; i++) {
      let c = clip(clip(b, 0, j / sub2, false), 0, (j + 1) / sub2, true);
      if (c.length) c = clip(clip(c, 1, vs[i], false), 1, vs[i + 1], true);
      if (c.length) cells.push({ c, u0: j / sub2, u1: (j + 1) / sub2, v0: vs[i], v1: vs[i + 1] });
    }
    const on = (a, b, ax, at) => Math.abs(a[ax] - at) < 1e-6 && Math.abs(b[ax] - at) < 1e-6;
    // Schnittkanten im Inneren eines Blocks bekommen keine Seitenwand
    const covered = (a, b, ax, cell) => {
      const m = [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2], side2 = ax === 0 ? (Math.abs(m[0] - cell.u0) < 1e-6 ? -1 : 1) : (Math.abs(m[1] - cell.v0) < 1e-6 ? -1 : 1);
      const p = ax === 0 ? [(m[0] + side2 * 1e-3 + 1) % 1, m[1]] : [m[0], m[1] + side2 * 1e-3];
      return blocks.some((bl) => inPoly(p, bl));
    };
    for (const cell of cells) {
      const { c } = cell;
      cell.wall = c.map((a, i) => {
        const b = c[(i + 1) % c.length];
        if (Math.hypot(a[0] - b[0], a[1] - b[1]) < 1e-6) return false;
        for (const [ax, at] of [[0, cell.u0], [0, cell.u1], [1, cell.v0], [1, cell.v1]]) if (on(a, b, ax, at) && !(ax === 1 && Math.abs(at) === 1) && covered(a, b, ax, cell)) return false;
        return true;
      });
      cell.mid = [c.reduce((s, p) => s + p[0], 0) / c.length, c.reduce((s, p) => s + p[1], 0) / c.length];
    }
    for (let k = 0; k < tiles; k++) for (const cell of cells) {
      const { c, wall, mid } = cell;
      const ids = c.map(([u, v]) => T.add(P(u, v, k, 0), N(u, v, k), [u, tv(v)]));
      for (let i = 1; i + 1 < ids.length; i++) T.tri(ids[0], ids[i], ids[i + 1]);
      const M = P(mid[0], mid[1], k, 0);
      c.forEach((a, i) => {
        if (!wall[i]) return;
        const b = c[(i + 1) % c.length], A = P(a[0], a[1], k, 0), B = P(b[0], b[1], k, 0);
        T.face([A, B, P(b[0], b[1], k, depth), P(a[0], a[1], k, depth)], [groove], sub([0, 1, 2].map((q2) => (A[q2] + B[q2]) / 2), M));
      });
    }
    return o;
  }
  function inPoly(p, poly) {
    let s = 0;
    for (let k = 0; k < poly.length; k++) {
      const a = poly[k], b = poly[(k + 1) % poly.length], c = (b[0] - a[0]) * (p[1] - a[1]) - (b[1] - a[1]) * (p[0] - a[0]);
      if (Math.abs(c) < 1e-12) continue;
      if (s && Math.sign(c) !== s) return false;
      s = Math.sign(c);
    }
    return true;
  }

  /** Auf eine andere Breite bringen (Motorrad schmal, Formel-Felgen versetzt): x 0,25 → half, Mitte → center */
  function fitX(out, half, center = 0) {
    const s = half / 0.25;
    if (Math.abs(s - 1) < 1e-4 && Math.abs(center) < 1e-4) return out;
    for (const m of Object.values(out)) for (let k = 0; k < m.v.length; k += FLOATS) {
      m.v[k] = m.v[k] * s + center;
      const n = norm([m.v[k + 3] / s, m.v[k + 4], m.v[k + 5]]);
      m.v[k + 3] = n[0]; m.v[k + 4] = n[1]; m.v[k + 5] = n[2];
    }
    return out;
  }

  // ================================================================ Vorhandene Felgen

  /** Reifen in fremden Felgen finden: zusammenhängende Teile, die bis zum äußeren Rand reichen. parts = [{ v, i, mat }] einer Detailstufe. */
  function findTire(parts, known = 0) {
    let rMax = 0;
    for (const p of parts) for (let k = 0; k < p.v.length; k += FLOATS) rMax = Math.max(rMax, Math.hypot(p.v[k + 1], p.v[k + 2]));
    const res = [];
    let bead = Infinity, xMin = Infinity, xMax = -Infinity;
    for (const p of parts) {
      const n = p.v.length / FLOATS, up = new Int32Array(n).map((_, k) => k), key = new Map();
      const find = (a) => { while (up[a] !== a) { up[a] = up[up[a]]; a = up[a]; } return a; };
      const join = (a, b) => { const x = find(a), y = find(b); if (x !== y) up[x] = y; };
      for (let k = 0; k < n; k++) {
        const s = [0, 1, 2].map((j) => Math.round(p.v[k * FLOATS + j] * 4000)).join();
        if (key.has(s)) join(k, key.get(s)); else key.set(s, k);
      }
      for (let k = 0; k < p.i.length; k += 3) { join(p.i[k], p.i[k + 1]); join(p.i[k], p.i[k + 2]); }
      const box2 = new Map();
      for (let k = 0; k < n; k++) {
        const f = find(k), r = Math.hypot(p.v[k * FLOATS + 1], p.v[k * FLOATS + 2]), x = p.v[k * FLOATS];
        const b = box2.get(f) || { lo: 9, hi: 0, x0: 9, x1: -9 };
        b.lo = Math.min(b.lo, r); b.hi = Math.max(b.hi, r); b.x0 = Math.min(b.x0, x); b.x1 = Math.max(b.x1, x); box2.set(f, b);
      }
      const isTire = (b) => b.hi > rMax * 0.93 || b.lo > (known ? known - 0.004 : rMax * 0.82);
      const flags = new Uint8Array(p.i.length / 3);
      for (let k = 0; k < flags.length; k++) if (isTire(box2.get(find(p.i[k * 3])))) flags[k] = 1;
      for (const b of box2.values()) if (b.hi > rMax * 0.93) { bead = Math.min(bead, b.lo); xMin = Math.min(xMin, b.x0); xMax = Math.max(xMax, b.x1); }
      res.push(flags);
    }
    return { flags: res, rMax, bead, xMin, xMax };
  }

  /** Teil ohne die markierten Dreiecke (keep = 0) bzw. nur die markierten (keep = 1). */
  function pick(p, flags, keep) {
    const map = new Map(), v = [], i = [];
    for (let k = 0; k < flags.length; k++) {
      if (!!flags[k] !== !!keep) continue;
      for (let j = 0; j < 3; j++) {
        const s = p.i[k * 3 + j];
        if (!map.has(s)) { map.set(s, map.size); for (let f = 0; f < FLOATS; f++) v.push(p.v[s * FLOATS + f]); }
        i.push(map.get(s));
      }
    }
    return { v, i };
  }

  /** Vereinfachen: Punkte in einem Raster zusammenlegen, bis höchstens max Punkte übrig sind. */
  function simplify(p, max) {
    const n = p.v.length / FLOATS;
    if (n <= max) return p;
    let best = null;
    for (let cell = 0.002; cell < 0.2; cell *= 1.25) {
      const map = new Map(), to = new Int32Array(n), sum = [];
      for (let k = 0; k < n; k++) {
        const o = k * FLOATS, nx = p.v[o + 3], ny = p.v[o + 4], nz = p.v[o + 5];
        // Seiten mit anderer Blickrichtung nicht zusammenlegen, sonst fallen dünne Speichen zusammen
        const dir = Math.abs(nx) > 0.6 ? (nx > 0 ? 1 : 2) : Math.abs(ny) > Math.abs(nz) ? (ny > 0 ? 3 : 4) : (nz > 0 ? 5 : 6);
        const s = `${Math.round(p.v[o] / cell)},${Math.round(p.v[o + 1] / cell)},${Math.round(p.v[o + 2] / cell)},${dir}`;
        let id = map.get(s);
        if (id === undefined) { id = map.size; map.set(s, id); sum.push(new Float64Array(FLOATS + 1)); }
        to[k] = id; const t = sum[id]; for (let f = 0; f < FLOATS; f++) t[f] += p.v[o + f]; t[FLOATS]++;
      }
      best = { map, to, sum };
      if (map.size <= max) break;
    }
    const v = [], i = [], seen = new Set();
    for (const t of best.sum) {
      const o = Array.from(t.slice(0, FLOATS), (x) => x / t[FLOATS]), nn = norm(o.slice(3, 6));
      o[3] = nn[0]; o[4] = nn[1]; o[5] = nn[2]; v.push(...o);
    }
    for (let k = 0; k < p.i.length; k += 3) {
      const [a, b, c] = [best.to[p.i[k]], best.to[p.i[k + 1]], best.to[p.i[k + 2]]];
      if (a === b || b === c || a === c) continue;
      const key = [a, b, c].sort((x, y) => x - y).join();
      if (seen.has(key)) continue;
      seen.add(key); i.push(a, b, c);
    }
    return { v, i };
  }

  /** Tangenten für die Normal-Maps */
  function tangents(p) {
    const n = p.v.length / FLOATS, t = new Float64Array(n * 3), b = new Float64Array(n * 3), v = p.v;
    for (let k = 0; k < p.i.length; k += 3) {
      const [a, c, d] = [p.i[k] * FLOATS, p.i[k + 1] * FLOATS, p.i[k + 2] * FLOATS];
      const e1 = [v[c] - v[a], v[c + 1] - v[a + 1], v[c + 2] - v[a + 2]], e2 = [v[d] - v[a], v[d + 1] - v[a + 1], v[d + 2] - v[a + 2]];
      const u1 = v[c + 6] - v[a + 6], w1 = v[c + 7] - v[a + 7], u2 = v[d + 6] - v[a + 6], w2 = v[d + 7] - v[a + 7], det = u1 * w2 - u2 * w1;
      if (Math.abs(det) < 1e-12) continue;
      for (let j = 0; j < 3; j++) {
        const T = (e1[j] * w2 - e2[j] * w1) / det, B = (e2[j] * u1 - e1[j] * u2) / det;
        for (const s of [a, c, d]) { t[(s / FLOATS) * 3 + j] += T; b[(s / FLOATS) * 3 + j] += B; }
      }
    }
    for (let k = 0; k < n; k++) {
      const o = k * FLOATS, N = [v[o + 3], v[o + 4], v[o + 5]];
      let T = [t[k * 3], t[k * 3 + 1], t[k * 3 + 2]];
      if (Math.hypot(...T) < 1e-9) T = Math.abs(N[0]) < 0.9 ? [1, 0, 0] : [0, 1, 0];
      const q = dot(N, T); T = norm([T[0] - N[0] * q, T[1] - N[1] * q, T[2] - N[2] * q]);
      const w = dot(cross(N, T), [b[k * 3], b[k * 3 + 1], b[k * 3 + 2]]) < 0 ? 1 : -1;   // Vorzeichen wie bei den GTA-Felgen
      v[o + 14] = T[0]; v[o + 15] = T[1]; v[o + 16] = T[2]; v[o + 17] = w;
    }
    return p;
  }

  return { FLOATS, RIM, TIRE, STYLES, TREADS, SLOTS, TREAD_V, PAINT_UV, slotUv, Mesh, rim, tire, outline, treadBlocks, tileCount, fitX, findTire, pick, simplify, tangents, lathe };
})();
if (typeof module !== 'undefined') module.exports = WheelGen;
