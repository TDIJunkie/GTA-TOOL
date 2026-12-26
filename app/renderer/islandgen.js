'use strict';
// Insel Studio – Rechenteil: aus den Reglern werden Höhen, Bodenarten und Pflanzen. Läuft ohne Oberfläche (auch in Tests).
// Koordinaten: Meter, Mitte der Insel = 0/0, x nach Osten, y nach Norden, Höhe 0 = Meeresspiegel. Zeile 0 = Süden.

const IslandGen = (() => {
  const clamp = (v, a = 0, b = 1) => (v < a ? a : v > b ? b : v);
  const lerp = (a, b, t) => a + (b - a) * t;
  const smooth = (a, b, v) => { const t = clamp((v - a) / (b - a)); return t * t * (3 - 2 * t); };

  function rng(seed) {
    let a = (seed * 2654435761) >>> 0;
    return () => { a = (a + 0x6d2b79f5) >>> 0; let t = a; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  }
  /** Gradientenrauschen, etwa −1 … 1 */
  function noise2(seed) {
    const r = rng(seed), p = new Uint8Array(512), gx = new Float32Array(256), gy = new Float32Array(256);
    const q = Array.from({ length: 256 }, (_, i) => i);
    for (let i = 255; i > 0; i--) { const j = Math.floor(r() * (i + 1)); [q[i], q[j]] = [q[j], q[i]]; }
    for (let i = 0; i < 512; i++) p[i] = q[i & 255];
    for (let i = 0; i < 256; i++) { const a = r() * Math.PI * 2; gx[i] = Math.cos(a); gy[i] = Math.sin(a); }
    return (x, y) => {
      const xi = Math.floor(x), yi = Math.floor(y), fx = x - xi, fy = y - yi, X = xi & 255, Y = yi & 255;
      const u = fx * fx * fx * (fx * (fx * 6 - 15) + 10), v = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
      const a = p[p[X] + Y], b = p[p[X + 1] + Y], c = p[p[X] + Y + 1], d = p[p[X + 1] + Y + 1];
      const n0 = gx[a] * fx + gy[a] * fy, n1 = gx[b] * (fx - 1) + gy[b] * fy, n2 = gx[c] * fx + gy[c] * (fy - 1), n3 = gx[d] * (fx - 1) + gy[d] * (fy - 1);
      return (n0 + (n1 - n0) * u + (n2 + (n3 - n2) * u - n0 - (n1 - n0) * u) * v) * 1.5;
    };
  }
  const fbm = (n, x, y, o) => { let s = 0, a = 0.5, f = 1; for (let i = 0; i < o; i++) { s += a * n(x * f + i * 17.3, y * f - i * 9.1); a *= 0.5; f *= 2.03; } return s; };
  const ridge = (n, x, y, o) => { let s = 0, a = 0.55, f = 1; for (let i = 0; i < o; i++) { const v = 1 - Math.abs(n(x * f + i * 11.7, y * f + i * 5.3)); s += a * v * v; a *= 0.48; f *= 2.05; } return s; };

  // ================================================================ Auswahl

  const SHAPES = [
    ['rund', '⚪', 'Rund'], ['lang', '🥖', 'Länglich'], ['sichel', '🌙', 'Bucht'], ['atoll', '⭕', 'Atoll'], ['doppel', '♾', 'Doppelinsel'], ['gruppe', '🫧', 'Inselgruppe'],
  ];
  const RELIEF = [['flach', '🏖', 'Flach'], ['huegel', '🌄', 'Hügel'], ['berg', '⛰', 'Berg'], ['vulkan', '🌋', 'Vulkan'], ['tafel', '🧱', 'Hochebene']];
  const LAYERS = {
    sand_hell: 'Heller Sand', sand_schwarz: 'Schwarzer Sand', kies: 'Kies', gras_saftig: 'Saftiges Gras', gras_trocken: 'Trockenes Gras',
    waldboden: 'Waldboden', erde_trocken: 'Trockene Erde', fels_grau: 'Grauer Fels', fels_rot: 'Roter Fels', fels_basalt: 'Basalt', schnee: 'Schnee',
  };
  // Material aus materials.dat (Nummer) → Schritte, Reifenspuren, Staub im Spiel
  const MATERIAL = { sand_hell: 18, sand_schwarz: 18, kies: 31, gras_saftig: 47, gras_trocken: 47, waldboden: 43, erde_trocken: 35, fels_grau: 9, fels_rot: 16, fels_basalt: 9, schnee: 27 };
  const SLOTS = ['Strand', 'Wiese', 'Fels', 'Waldboden'];

  // Automatisches Gras: Nummern aus procTagTable (procedural.meta). [kurz, normal, wild] für Wiese, danach Dünen und Waldboden
  const THEMES = {
    tropen: {
      icon: '🌴', name: 'Tropen', layers: ['sand_hell', 'gras_saftig', 'fels_grau', 'waldboden'], grass: [148, 139, 17], dune: 142, ground: 158,
      trees: [['prop_palm_sm_01a', 3], ['prop_palm_fan_02_a', 3], ['prop_palm_fan_03_b', 3], ['prop_palm_fan_04_b', 3], ['prop_palm_sm_01d', 2], ['prop_palm_sm_01f', 2], ['prop_fan_palm_01a', 1], ['prop_tree_lficus_05', 1]],
      bushes: [['prop_plant_fern_02a', 3], ['prop_plant_fern_02b', 3], ['prop_plant_paradise', 2], ['prop_bush_med_03', 2], ['prop_bush_lrg_02', 1], ['prop_plant_group_05', 1]],
    },
    mediterran: {
      icon: '🫒', name: 'Mittelmeer', layers: ['sand_hell', 'gras_trocken', 'fels_grau', 'erde_trocken'], grass: [149, 140, 164], dune: 142, ground: 147,
      trees: [['prop_tree_olive_01', 2], ['prop_rus_olive', 3], ['prop_tree_cypress_01', 3], ['prop_tree_mquite_01', 2], ['prop_tree_eucalip_01', 0.4]],
      bushes: [['prop_bush_med_03', 3], ['prop_agave_01', 3], ['prop_agave_02', 2], ['prop_bush_lrg_02', 1], ['prop_grass_dry_02', 2]],
    },
    wald: {
      icon: '🌲', name: 'Nordwald', layers: ['kies', 'gras_saftig', 'fels_grau', 'waldboden'], grass: [148, 141, 157], dune: 0, ground: 158,
      trees: [['prop_tree_cedar_02', 3], ['prop_tree_cedar_03', 2], ['prop_tree_cedar_s_01', 3], ['prop_tree_pine_01', 1], ['prop_tree_birch_02', 1.5], ['prop_w_r_cedar_01', 2]],
      bushes: [['prop_plant_fern_02a', 3], ['prop_plant_fern_01a', 3], ['prop_bush_med_03', 2], ['prop_bush_lrg_02', 1], ['prop_tree_stump_01', 0.4]],
    },
    wueste: {
      icon: '🌵', name: 'Wüste', layers: ['sand_hell', 'erde_trocken', 'fels_rot', 'gras_trocken'], grass: [152, 151, 150], dune: 0, ground: 147,
      trees: [['prop_joshua_tree_01a', 2], ['prop_joshua_tree_01d', 2], ['prop_joshua_tree_02d', 2], ['prop_cactus_01a', 2], ['prop_cactus_01e', 2], ['prop_tree_mquite_01', 1.5]],
      bushes: [['prop_cactus_02', 2], ['prop_cactus_03', 2], ['prop_creosote_b_01', 3], ['prop_dryweed_001_a', 3], ['prop_agave_01', 1]],
    },
    vulkan: {
      icon: '🌋', name: 'Vulkan', layers: ['sand_schwarz', 'gras_saftig', 'fels_basalt', 'waldboden'], grass: [148, 139, 16], dune: 0, ground: 158,
      trees: [['prop_palm_sm_01a', 3], ['prop_palm_fan_02_a', 3], ['prop_palm_sm_01d', 2], ['prop_tree_lficus_05', 1]],
      bushes: [['prop_plant_fern_02a', 4], ['prop_plant_fern_02b', 3], ['prop_plant_paradise', 1], ['prop_bush_med_03', 2]],
    },
    schnee: {
      icon: '❄', name: 'Schnee', layers: ['kies', 'schnee', 'fels_grau', 'waldboden'], grass: [0, 0, 0], dune: 0, ground: 0,
      trees: [['prop_tree_cedar_02', 3], ['prop_tree_cedar_s_01', 3], ['prop_tree_pine_01', 1], ['prop_s_pine_dead_01', 1], ['prop_w_r_cedar_dead', 1]],
      bushes: [['prop_bush_dead_02', 1], ['prop_tree_stump_01', 1], ['prop_log_ae', 1]],
    },
  };
  const ROCKS = [['prop_rock_1_a', 1.5], ['prop_rock_1_b', 1.5], ['prop_rock_1_d', 2], ['prop_rock_2_a', 2], ['prop_rock_2_c', 2], ['prop_rock_3_a', 2], ['prop_rock_3_b', 2]];
  const BEACH = [['prop_log_ae', 1], ['prop_log_aa', 1.5], ['prop_beach_parasol_01', 2], ['prop_beach_parasol_02', 2], ['prop_beach_parasol_04', 2], ['prop_beach_sandcas_05', 0.5]];
  /** Alle Pflanzen eines Klimas für den Pinsel „Pflanze setzen“ */
  const palette = (theme) => { const t = THEMES[theme]; return { trees: t.trees, bushes: t.bushes, rocks: ROCKS, beach: BEACH }; };
  // Sichtweite in Metern nach Art
  const FAR = { trees: 350, bushes: 110, rocks: 160, beach: 100 };
  const FIXED = /cactus|joshua|parasol|sandcas/;     // Größe nicht ändern (bewegliche Teile)

  const DEFAULT = {
    seed: 1, size: 400, shape: 'rund', coast: 0.5, relief: 'huegel', height: 45, rough: 0.4, beach: 25, cliffs: 0.2, theme: 'tropen', layers: null, tile: 5,
    grass: 2, trees: 0.5, bushes: 0.5, rocks: 0.35, deko: 0.2, sites: [], extra: [], deep: -40, x: -2700, y: -2100, heading: 0, blip: true,
  };
  const PRESETS = [
    ['🌴', 'Tropeninsel', 'Palmen, Strand und sanfte Hügel', {}],
    ['⭕', 'Atoll', 'Ring aus Sand mit Lagune in der Mitte', { shape: 'atoll', relief: 'flach', height: 8, beach: 18, cliffs: 0, size: 500, trees: 0.6, rocks: 0.15 }],
    ['🌋', 'Vulkaninsel', 'Krater, Basalt und schwarzer Strand', { theme: 'vulkan', relief: 'vulkan', height: 130, size: 600, cliffs: 0.35, rough: 0.5, trees: 0.45 }],
    ['🌙', 'Traumbucht', 'Geschützte Bucht, gut für Boote', { shape: 'sichel', height: 40, beach: 30, size: 500, cliffs: 0.15 }],
    ['🫒', 'Klippeninsel', 'Steile Küste, oben flach – Platz für Villen', { theme: 'mediterran', relief: 'tafel', height: 35, cliffs: 0.75, beach: 14, rough: 0.25, trees: 0.35 }],
    ['🌲', 'Waldinsel', 'Dichter Nadelwald und Berge', { theme: 'wald', relief: 'berg', height: 90, size: 600, trees: 0.8, beach: 12, cliffs: 0.35, deko: 0 }],
    ['🌵', 'Wüsteninsel', 'Roter Fels, Kakteen und Sand', { theme: 'wueste', relief: 'tafel', height: 50, cliffs: 0.3, trees: 0.35, deko: 0 }],
    ['❄', 'Schneeinsel', 'Verschneite Berge im Norden', { theme: 'schnee', relief: 'berg', height: 110, size: 600, beach: 12, trees: 0.5, deko: 0 }],
    ['🏗', 'Flaches Bauland', 'Große ebene Fläche für eigene Gebäude', { relief: 'flach', height: 6, rough: 0.05, cliffs: 0, trees: 0.2, bushes: 0.25, rocks: 0.1, grass: 1, sites: [{ x: 0, y: 0, r: 70, h: null }] }],
    ['🫧', 'Inselgruppe', 'Mehrere kleine Inseln nebeneinander', { shape: 'gruppe', height: 18, size: 700, beach: 18, cliffs: 0.2 }],
  ];

  // ================================================================ Form

  const LAND = new Set(['seed', 'size', 'shape', 'coast', 'relief', 'height', 'rough', 'beach', 'cliffs', 'deep']);
  const landKey = (r) => JSON.stringify([...LAND].map((k) => r[k]));

  function gridOf(r) {
    const half = r.size * 0.66 + 45;
    const N = clamp(Math.ceil((2 * half) / 2.4 / 32) * 32, 96, 384);
    return { N, half, cell: (2 * half) / N };
  }

  /** Küstenform: positiv = Land. u/v in Inselradien. */
  function shapeOf(r) {
    const rd = rng(r.seed * 7 + 3), a = rd() * Math.PI * 2;
    if (r.shape === 'lang') return (u, v) => 1 - Math.hypot(u, v / 0.5);
    if (r.shape === 'sichel') return (u, v) => Math.min(1 - Math.hypot(u, v), (Math.hypot((u - 0.62) / 0.95, v / 0.8) - 0.62) * 1.1);
    if (r.shape === 'atoll') {
      const gaps = [a, a + 2.2 + rd()];
      return (u, v) => {
        const d = Math.hypot(u, v), w = Math.atan2(v, u); let g = 0;
        gaps.forEach((x, i) => { const k = Math.abs(((w - x + Math.PI * 5) % (Math.PI * 2)) - Math.PI); g = Math.max(g, 1 - smooth(0.05, i ? 0.16 : 0.24, k)); });
        return (0.17 - Math.abs(d - 0.76)) * 1.6 - g * 0.5;
      };
    }
    if (r.shape === 'doppel') return (u, v) => { const p = 0.52 - Math.hypot(u + 0.44, v + 0.12), q = 0.44 - Math.hypot(u - 0.5, v - 0.16), k = 0.18, h = clamp(0.5 + (0.5 * (p - q)) / k); return (lerp(q, p, h) + k * h * (1 - h)) * 1.5; };
    if (r.shape === 'gruppe') {
      const c = [[0.05, 0.1, 0.4]]; const n = 5;
      for (let i = 0; i < n; i++) { const w = a + (i / n) * Math.PI * 2 + rd() * 0.5, d = 0.68 + rd() * 0.12; c.push([Math.cos(w) * d, Math.sin(w) * d, 0.13 + rd() * 0.13]); }
      return (u, v) => { let m = -9; for (const [x, y, q] of c) m = Math.max(m, q - Math.hypot(u - x, v - y)); return m * 1.7; };
    }
    return (u, v) => 1 - Math.hypot(u, v);
  }

  /** Abstand zur nächsten Uferlinie (Meter) für jeden Punkt */
  function coastDistance(f, W, cell) {
    const INF = 1e12, d = new Float64Array(W * W).fill(INF);
    for (let j = 0; j < W; j++) for (let i = 0; i < W; i++) {
      const k = j * W + i, a = f[k]; let best = INF;
      const look = (n) => { const b = f[n]; if ((a > 0) !== (b > 0)) best = Math.min(best, Math.abs(a) / (Math.abs(a) + Math.abs(b) + 1e-9)); };
      if (i) look(k - 1); if (i < W - 1) look(k + 1); if (j) look(k - W); if (j < W - 1) look(k + W);
      if (best < INF) d[k] = best * best;
    }
    const g = new Float64Array(W), v = new Int32Array(W), z = new Float64Array(W + 1);
    const pass = (at, step) => {
      let k = -1;
      for (let q = 0; q < W; q++) g[q] = d[at + q * step];
      for (let q = 0; q < W; q++) {
        if (g[q] >= INF) continue;
        let s = -Infinity;
        while (k >= 0) { s = (g[q] + q * q - g[v[k]] - v[k] * v[k]) / (2 * (q - v[k])); if (s > z[k]) break; k--; s = -Infinity; }
        k++; v[k] = q; z[k] = s; z[k + 1] = Infinity;
      }
      if (k < 0) return;
      const last = k; k = 0;
      for (let q = 0; q < W; q++) { while (k < last && z[k + 1] < q) k++; d[at + q * step] = (q - v[k]) ** 2 + g[v[k]]; }
    };
    for (let j = 0; j < W; j++) pass(j * W, 1);
    for (let i = 0; i < W; i++) pass(i, W);
    const o = new Float32Array(W * W); for (let k = 0; k < o.length; k++) o[k] = Math.sqrt(Math.min(d[k], 1e8)) * cell;
    return o;
  }
  function blur(a, W, times = 1) {
    let s = a, t = new Float32Array(a.length);
    for (let n = 0; n < times * 2; n++) {
      const st = n % 2 ? W : 1;
      for (let j = 0; j < W; j++) for (let i = 0; i < W; i++) { const k = j * W + i, p = n % 2 ? j : i; t[k] = (s[p ? k - st : k] + 2 * s[k] + s[p < W - 1 ? k + st : k]) / 4; }
      [s, t] = [t, s === a ? new Float32Array(a.length) : s];
    }
    return s;
  }

  /** Grundform ohne Bauplätze und Pinsel */
  function land(r) {
    const g = gridOf(r), { N, cell, half } = g, W = N + 1, R = r.size / 2;
    const n1 = noise2(r.seed), n2 = noise2(r.seed + 101), n3 = noise2(r.seed + 202), sh = shapeOf(r);
    const small = r.shape === 'gruppe' || r.shape === 'atoll' ? 0.55 : 1;
    const f = new Float32Array(W * W);
    for (let j = 0; j < W; j++) for (let i = 0; i < W; i++) {
      const u = (i * cell - half) / R, v = (j * cell - half) / R;
      let s = sh(u + 0.12 * r.coast * n2(u * 1.3, v * 1.3), v + 0.12 * r.coast * n3(u * 1.3 + 5, v * 1.3));
      s += r.coast * small * (0.6 * fbm(n1, u * 1.9 + 3.1, v * 1.9 - 1.7, 5)) - 0.03 * r.coast;
      f[j * W + i] = Math.min(s, (half - cell * 6 - Math.max(Math.abs(u), Math.abs(v)) * R) / R * 3);
    }
    // winzige Pfützen und Krümel entfernen, danach Abstand zur Küste
    drops(f, W, Math.round(260 / (cell * cell)));
    let dist = blur(coastDistance(f, W, cell), W, 1);
    let D = 1, pk = 0; for (let k = 0; k < f.length; k++) if (f[k] > 0 && dist[k] > D) { D = dist[k]; pk = k; }
    // Vulkan und Berg: Mitte dort, wo am meisten Land drumherum ist
    const px = (pk % W) * cell - half, py = Math.floor(pk / W) * cell - half, rd = rng(r.seed + 9), tilt = rd() * 6.28;
    const h = new Float32Array(W * W), beachH = 1.9, H = r.height;
    const cliffH = clamp(H * 0.45, 4, 22), ramp = Math.max(16, D * 0.4), inv = 1 / R;
    for (let j = 0; j < W; j++) for (let i = 0; i < W; i++) {
      const k = j * W + i, x = i * cell - half, y = j * cell - half, u = x * inv, v = y * inv, d = dist[k];
      if (f[k] <= 0) {
        const edge = Math.max(0, half - Math.max(Math.abs(x), Math.abs(y))), t = d / (d + edge + 1e-6);
        const c = cliffAt(u, v);
        h[k] = Math.max(r.deep, r.deep * Math.pow(t, 1.35) - Math.min(d * 0.045, 2.2) - c * Math.min(d * 0.5, 4) + 0.5 * fbm(n3, x / 23, y / 23, 3) * smooth(4, 30, d));
        continue;
      }
      const c = cliffAt(u, v), bw = Math.min(r.beach, D * 0.55);
      const bt = clamp(d / bw), q = clamp((d - bw * 0.6) / Math.max(8, D - bw * 0.6)), up = smooth(0, 1, (d - bw * 0.75) / ramp);
      const nz = fbm(n2, u * 3 + 9, v * 3, 5), big = 0.5 + 0.9 * fbm(n1, u * 1.6 - 4, v * 1.6 + 8, 3);
      let p;
      if (r.relief === 'flach') p = 0.45 + 0.55 * big;
      else if (r.relief === 'huegel') p = 0.12 + 1.05 * clamp(big + 0.5 * nz, 0, 1.2) * smooth(0, 0.75, q);
      else if (r.relief === 'berg') p = 0.06 + Math.pow(q, 1.25) * (0.35 + 0.8 * ridge(n1, u * 1.7 + 2, v * 1.7, 5));
      else if (r.relief === 'tafel') p = 0.1 + 0.85 * smooth(0.16, 0.3, q + 0.22 * nz) + 0.12 * smooth(0.45, 0.6, q + 0.25 * big - 0.12);
      else {
        const a = Math.atan2(y - py, x - px), dd = Math.hypot(x - px, y - py) / (D * 1.02) * (1 + 0.12 * n3(Math.cos(a) * 1.7 + tilt, Math.sin(a) * 1.7));
        const gully = 0.09 * n2(Math.cos(a) * 5, Math.sin(a) * 5) * smooth(0.15, 0.5, dd), cr = 0.2;
        const cone = Math.pow(clamp(1 - dd), 1.55) / Math.pow(1 - cr, 1.55);
        p = 0.05 + (dd < cr ? lerp(0.66, 1, smooth(cr * 0.35, cr, dd)) : Math.min(1, cone) + gully * cone);
      }
      let hh = beachH * bt * (2 - bt) * 0.9 + up * (H * p + 1.2) + up * r.rough * (H * 0.16 + 1.5) * nz + 0.25 * up * r.rough * fbm(n3, x / 14, y / 14, 3) * Math.min(8, H * 0.2);
      if (r.shape === 'atoll' || r.relief === 'flach') hh += up * 0.6;
      const cl = cliffH * (0.75 + 0.5 * big) * smooth(0, 9 + 4 * nz, d) + Math.max(0, up * H * p - cliffH) + r.rough * nz * 2;
      hh = lerp(hh, Math.max(hh, cl), c);
      h[k] = Math.max(hh, 0.04 * d > 0.3 ? 0.3 : 0.04 * d);
    }
    function cliffAt(u, v) { return r.cliffs <= 0 ? 0 : smooth(0, 0.16, 0.62 * n2(u * 1.25 + 30, v * 1.25 - 12) - 0.62 + 1.24 * r.cliffs); }
    return { ...g, W, R, h: blur(h, W, 1), D };
  }

  /** Kleine Flecken (Land oder Wasser) in ihre Umgebung einebnen */
  function drops(f, W, min) {
    const seen = new Uint8Array(f.length), st = new Int32Array(f.length);
    for (let s = 0; s < f.length; s++) {
      if (seen[s]) continue;
      const on = f[s] > 0; let n = 0, e = 0; st[e++] = s; seen[s] = 1;
      while (n < e) { const k = st[n++], i = k % W; for (const m of [i ? k - 1 : -1, i < W - 1 ? k + 1 : -1, k - W, k + W]) if (m >= 0 && m < f.length && !seen[m] && (f[m] > 0) === on) { seen[m] = 1; st[e++] = m; } }
      if (e < min) for (let k = 0; k < e; k++) f[st[k]] = on ? -0.004 : 0.004;
    }
  }

  // ================================================================ Pinsel-Änderungen: h = Höhe in cm dazu, p = gemalte Bodenart (1–4), c = Pflanzen weg

  const editsFor = (g) => ({ n: g.N, half: g.half, h: new Float32Array(g.W * g.W), p: new Uint8Array(g.W * g.W), c: new Uint8Array(g.W * g.W) });
  /** Nach einer Größenänderung wandern die Pinselstriche mit */
  function fitEdits(e, g) {
    if (!e) return editsFor(g);
    if (e.n === g.N) { e.half = g.half; return e; }
    const o = editsFor(g), A = e.n + 1;
    for (let j = 0; j < g.W; j++) for (let i = 0; i < g.W; i++) {
      const x = (i / g.N) * e.n, y = (j / g.N) * e.n, a = Math.min(e.n - 1, Math.floor(x)), b = Math.min(e.n - 1, Math.floor(y)), fx = x - a, fy = y - b, k = b * A + a, t = j * g.W + i;
      o.h[t] = lerp(lerp(e.h[k], e.h[k + 1], fx), lerp(e.h[k + A], e.h[k + A + 1], fx), fy);
      const m = Math.round(y) * A + Math.round(x); o.p[t] = e.p[m]; o.c[t] = e.c[m];
    }
    return o;
  }

  // ================================================================ Alles zusammen

  let cache = { key: '', land: null };
  function base(r) { const key = landKey(r); if (cache.key !== key) cache = { key, land: land(r) }; return cache.land; }

  /** Vollständige Insel. edits: Pinsel-Änderungen oder null */
  function make(r, edits) {
    const b = base(r), e = fitEdits(edits, b);
    const isle = { r, N: b.N, W: b.W, cell: b.cell, half: b.half, R: b.R, base: b.h, edits: e, h: new Float32Array(b.h.length), b: new Uint8Array(b.h.length * 3), site: new Uint8Array(b.h.length), D: b.D };
    const at = (x, y) => sample(b.h, b, x, y);
    isle.sites = r.sites.map((s) => ({ ...s, z: s.h == null ? Math.max(2.4, at(s.x, s.y)) : s.h }));
    isle.n1 = noise2(r.seed + 303); isle.n2 = noise2(r.seed + 404);
    heights(isle, 0, 0, b.N, b.N); ground(isle, 0, 0, b.N, b.N);
    return isle;
  }
  function heights(o, i0, j0, i1, j1) {
    const { W, cell, half } = o;
    for (let j = j0; j <= j1; j++) for (let i = i0; i <= i1; i++) {
      const k = j * W + i, x = i * cell - half, y = j * cell - half; let h = o.base[k], s = 0;
      for (const p of o.sites) { const d = Math.hypot(x - p.x, y - p.y), w = 1 - smooth(p.r, p.r * 1.45 + 12, d); if (w > 0) { h = lerp(h, p.z, w); s = Math.max(s, w); } }
      o.site[k] = s > 0.97 ? 1 : 0;
      // am Rand bleibt der Meeresboden, damit die Insel dort nicht aufhört wie abgeschnitten
      o.h[k] = i === 0 || j === 0 || i === W - 1 || j === W - 1 ? o.r.deep : clamp(h + o.edits.h[k] / 100, o.r.deep, 400);
    }
  }
  /** Bodenarten: b[0] Grün, b[1] Blau (Mischung der vier Texturen im Shader), b[2] Material der Kollision */
  function ground(o, i0, j0, i1, j1) {
    const { W, cell, half, h } = o, N = o.N;
    for (let j = j0; j <= j1; j++) for (let i = i0; i <= i1; i++) {
      const k = j * W + i, z = h[k], x = i * cell - half, y = j * cell - half;
      const gx = (h[j * W + Math.min(N, i + 1)] - h[j * W + Math.max(0, i - 1)]) / (2 * cell), gy = (h[Math.min(N, j + 1) * W + i] - h[Math.max(0, j - 1) * W + i]) / (2 * cell);
      const sl = Math.hypot(gx, gy), nz = o.n1(x / 11, y / 11) * 0.5 + o.n1(x / 37, y / 37) * 0.5;
      const top = o.r.beach > 0 ? 2.1 + nz * 0.9 : 0.8;
      const sand = 1 - smooth(0, 1.1, z - top), rock = smooth(0.62, 1.05, sl + nz * 0.22), wood = 0.85 * smooth(0.12, 0.45, o.n2(x / 60, y / 60) + 0.25 * nz + (o.r.trees - 0.5) * 0.5) * (1 - o.site[k]);
      let bl = (1 - sand) * (1 - clamp(2 * rock - 1)), gr = lerp(Math.max(clamp(2 * rock), wood), rock, sand);
      const p = o.edits.p[k];
      if (p) { bl = p === 2 || p === 4 ? 1 : 0; gr = p === 3 || p === 4 ? 1 : 0; }
      // Reihenfolge der Texturen: 0 Strand (0/0), 1 Wiese (blau), 2 Fels (grün), 3 Waldboden (beides)
      o.b[k * 3] = Math.round(gr * 255); o.b[k * 3 + 1] = Math.round(bl * 255);
      const wv = o.n2(x / 19 + 50, y / 19);
      let m;
      if (gr > 0.5) m = bl > 0.5 ? 6 : 7;
      else if (bl > 0.5) m = o.site[k] ? 9 : wv > 0.25 ? 5 : 4;
      else if (z < -1.2) m = wv > 0.2 ? 3 : 2;
      else m = z < 0.5 ? 1 : z > top - 0.7 && wv > 0 ? 8 : 0;
      o.b[k * 3 + 2] = m;
    }
  }
  /** Materialliste passend zu b[2] */
  function materials(r) {
    const t = THEMES[r.theme], l = layersOf(r), M = (i) => MATERIAL[l[i]] || 18, g = clamp(Math.round(r.grass), 0, 3);
    const isSand = M(0) === 18, green = /gras|erde/.test(l[1]);
    const lawn = g && green ? t.grass[g - 1] : 0, mix = g && green ? t.grass[Math.min(2, g)] : 0;
    return [
      { type: M(0), proc: 0 }, { type: isSand ? 20 : M(0), proc: 0 }, { type: 22, proc: 31 }, { type: 22, proc: 46 },
      { type: M(1), proc: lawn }, { type: M(1), proc: mix }, { type: M(3), proc: g > 1 ? t.ground : 0 }, { type: M(2), proc: 0 }, { type: M(0), proc: g > 1 ? t.dune : 0 }, { type: M(1) === 47 ? 48 : M(1), proc: 0 },
    ];
  }
  const layersOf = (r) => (r.layers && r.layers.length === 4 ? r.layers.map((x, i) => x || THEMES[r.theme].layers[i]) : THEMES[r.theme].layers);

  function sample(h, g, x, y) {
    const u = clamp((x + g.half) / g.cell, 0, g.N - 1e-4), v = clamp((y + g.half) / g.cell, 0, g.N - 1e-4), i = Math.floor(u), j = Math.floor(v), a = u - i, b = v - j, k = j * g.W + i;
    // gleiche Dreiecke wie im Modell
    return a >= b ? h[k] + a * (h[k + 1] - h[k]) + b * (h[k + g.W + 1] - h[k + 1]) : h[k] + b * (h[k + g.W] - h[k]) + a * (h[k + g.W + 1] - h[k + g.W]);
  }
  const heightAt = (o, x, y) => sample(o.h, o, x, y);
  const slopeAt = (o, x, y) => { const e = o.cell; return Math.hypot(heightAt(o, x + e, y) - heightAt(o, x - e, y), heightAt(o, x, y + e) - heightAt(o, x, y - e)) / (2 * e); };

  // ================================================================ Pflanzen

  function pickFrom(list, t) { let sum = 0; for (const x of list) sum += x[1]; t *= sum; for (const x of list) { t -= x[1]; if (t <= 0) return x[0]; } return list[list.length - 1][0]; }

  function plants(o) {
    const { r } = o, t = THEMES[r.theme], out = [], nA = noise2(r.seed + 505), nB = noise2(r.seed + 606);
    const palm = r.theme === 'tropen' || r.theme === 'vulkan';
    const put = (kind, list, step, dens, cap, ok, seed) => {
      if (dens <= 0) return;
      const rd = rng(r.seed * 31 + seed), all = [];
      for (let y = -o.half + step / 2; y < o.half; y += step) for (let x = -o.half + step / 2; x < o.half; x += step) {
        const a = rd(), b = rd(), c = rd(), d = rd(), e = rd(), f = rd(), px = x + (a - 0.5) * step * 0.9, py = y + (b - 0.5) * step * 0.9;
        const z = heightAt(o, px, py); if (z < 0.6) continue;
        const i = Math.round((px + o.half) / o.cell), j = Math.round((py + o.half) / o.cell), k = clamp(j, 0, o.N) * o.W + clamp(i, 0, o.N);
        if (o.edits.c[k]) continue;
        if (o.sites.some((s) => Math.hypot(px - s.x, py - s.y) < s.r + 3)) continue;
        const sl = slopeAt(o, px, py), w = ok(px, py, z, sl, k); if (c >= w * dens) continue;
        const m = pickFrom(list, clamp(0.5 + 0.75 * nB(px / 45 + seed, py / 45) + (d - 0.5) * 0.7, 0, 0.999)), s = FIXED.test(m) ? 1 : 0.82 + e * 0.42;
        const sink = kind === 'trees' ? 0.08 + sl * 0.45 : kind === 'rocks' ? 0.25 + sl * 0.6 : 0.05 + sl * 0.3;
        all.push({ kind, m, x: px, y: py, z: z - sink, r: f * Math.PI * 2, s, l: FAR[kind], key: rd() });
      }
      if (all.length > cap) { all.sort((p, q) => p.key - q.key); all.length = cap; }
      out.push(...all);
    };
    const wild = (k) => { const m = o.b[k * 3 + 2]; return m === 4 || m === 5 ? 1 : m === 6 ? 1.5 : 0; };
    put('trees', t.trees, 6.5, r.trees, 1500, (x, y, z, sl, k) => {
      if (sl > 0.62) return 0; const p = smooth(-0.28, 0.4, nA(x / 55, y / 55));
      return wild(k) ? 0.62 * p * wild(k) : palm && z > 1.4 && sl < 0.3 ? 0.16 * p : 0;
    }, 1);
    put('bushes', t.bushes, 4.5, r.bushes, 1500, (x, y, z, sl, k) => (sl > 0.8 ? 0 : 0.4 * wild(k) * smooth(-0.35, 0.45, nA(x / 40 + 9, y / 40))), 2);
    put('rocks', ROCKS, 7, r.rocks, 500, (x, y, z, sl, k) => (o.b[k * 3 + 2] === 7 ? 0.35 : 0.13 * smooth(0, 0.5, nA(x / 30 - 20, y / 30))), 3);
    put('beach', BEACH, 9, r.deko, 160, (x, y, z, sl, k) => (z > 1 && z < 2.6 && sl < 0.18 && [0, 8].includes(o.b[k * 3 + 2]) ? 0.3 * smooth(-0.1, 0.4, nA(x / 35 + 40, y / 35)) : 0), 4);
    for (const p of r.extra) out.push({ ...p, z: heightAt(o, p.x, p.y) - 0.1, l: FAR[p.kind] || 200, own: true });
    return out;
  }

  /** Guter Platz zum Ankommen: Bauplatz, sonst flach und über Wasser */
  function spawn(o, list) {
    if (o.sites.length) { const s = o.sites[0]; return [s.x, s.y, heightAt(o, s.x, s.y)]; }
    let best = null, bs = -1e9;
    for (let j = 4; j < o.N - 4; j += 3) for (let i = 4; i < o.N - 4; i += 3) {
      const x = i * o.cell - o.half, y = j * o.cell - o.half, z = heightAt(o, x, y); if (z < 1.2) continue;
      const s = -slopeAt(o, x, y) * 14 - Math.abs(z - 4) * 0.15 - Math.hypot(x, y) / o.R;
      if (s > bs && !(list || []).some((p) => Math.hypot(p.x - x, p.y - y) < 4)) { bs = s; best = [x, y, z]; }
    }
    return best || [0, 0, Math.max(2, heightAt(o, 0, 0))];
  }

  function stats(o, list) {
    let land = 0, top = 0, flat = 0; const a = o.cell * o.cell;
    for (let k = 0; k < o.h.length; k++) if (o.h[k] > 0.2) { land += a; if (o.h[k] > top) top = o.h[k]; if (o.b[k * 3 + 2] !== 7 && o.h[k] > 1.5) flat += a; }
    return { land, top, plants: list.length, points: o.W * o.W, flat };
  }

  /** Bild von oben (RGBA), Zeile 0 = Norden – für Karte und Übersicht */
  const TOP = { sand_hell: [225, 206, 160], sand_schwarz: [66, 64, 66], kies: [150, 148, 142], gras_saftig: [84, 128, 52], gras_trocken: [168, 150, 88], waldboden: [92, 84, 54], erde_trocken: [168, 128, 92], fels_grau: [136, 134, 130], fels_rot: [172, 104, 72], fels_basalt: [74, 72, 76], schnee: [238, 243, 250] };
  function topView(o, size) {
    const px = new Uint8ClampedArray(size * size * 4), c = layersOf(o.r).map((l) => TOP[l] || [150, 150, 150]);
    for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
      const i = Math.round((x / (size - 1)) * o.N), j = Math.round((1 - y / (size - 1)) * o.N), k = j * o.W + i, z = o.h[k], t = (y * size + x) * 4;
      if (z <= 0) { const w = smooth(-14, 0, z); px[t] = 60 + 70 * w; px[t + 1] = 140 + 70 * w; px[t + 2] = 170 + 40 * w; px[t + 3] = z < -12 ? 0 : 215 * w; continue; }
      const g = o.b[k * 3] / 255, b = o.b[k * 3 + 1] / 255, sh = clamp(1 + (z - o.h[Math.max(0, j - 1) * o.W + Math.min(o.N, i + 1)]) * -0.1 / o.cell * 2.4, 0.6, 1.3);
      for (let q = 0; q < 3; q++) px[t + q] = lerp(lerp(c[0][q], c[1][q], b), lerp(c[2][q], c[3][q], b), g) * sh;
      px[t + 3] = 255;
    }
    return px;
  }

  return { THEMES, SHAPES, RELIEF, LAYERS, SLOTS, PRESETS, DEFAULT, FAR, TOP, gridOf, landKey, make, heights, ground, materials, layersOf, plants, palette, pickFrom, spawn, stats, topView, heightAt, slopeAt, editsFor, fitEdits, clamp, lerp, smooth, rng };
})();
if (typeof module !== 'undefined') module.exports = IslandGen;
