'use strict';
// Hair Studio: Frisuren in 3D formen, Bärte, Augenbrauen und Haaransätze direkt ins Gesicht malen, Haarfarben ausprobieren, als FiveM-Paket exportieren.

const HairStudio = (() => {
  const { h, call, toast, modal, base } = UI, K = SkinView, D = TattooDraw;
  const $ = (id) => document.getElementById(id), clone = (o) => JSON.parse(JSON.stringify(o)), clamp = (v, a, b) => Math.min(b, Math.max(a, v));
  const KINDS = { beard: ['Bart', '🧔'], brow: ['Augenbrauen', '👁'], scalp: ['Haaransatz', '💈'] };
  const S = { on: false, model: null, faces: [], sel: null, sex: 'm', dirty: false, coll: 'meine_haare', c1: 3, c2: 5, tone: 0.1, tab: 'form', tex: 0, mesh: null };
  const CMW = 48;   // Die Zeichenfläche ist am Gesicht rund 48 cm breit und hoch (ausgemessen)
  const PEN = { tool: 'haare', size: 1.2, dens: 0.5, len: 0.9, thick: 0.5, dir: 'auto', sym: true };
  const CUT = { tool: 'ziehen', size: 5, power: 0.5, sym: true };
  const hairs = () => (S.model ? S.model.items.filter((x) => x.comp === 'hair' || x.comp === 'berd') : []);
  const hair = () => (S.sel && S.sel.k === 'hair' ? hairs().find((x) => x.id === S.sel.id) || null : null);
  const face = () => (S.sel && S.sel.k === 'face' ? S.faces.find((x) => x.id === S.sel.id) || null : null);
  const hairName = (x) => `${x.comp === 'berd' ? '3D-Bart' : 'Frisur'} ${x.index}`;
  const count = () => hairs().length + S.faces.length;

  // ================================================================ Start

  function init() {
    document.querySelectorAll('[data-hsopen]').forEach((b) => b.addEventListener('click', async () => { const p = await call('dialog:open', { kind: b.dataset.hsopen }); if (p && p.length) open(p); }));
    $('hs-newhair').addEventListener('click', () => gtaHair()); $('hs-newbeard').addEventListener('click', () => newFace('beard')); $('hs-add').addEventListener('click', newDialog); $('hs-close').addEventListener('click', closeAll); $('hs-export').addEventListener('click', exportDialog);
    const view = $('view-hair'), dz = $('hs-drop');
    view.addEventListener('dragover', (e) => { e.preventDefault(); dz.classList.add('over'); }); view.addEventListener('dragleave', (e) => { if (!view.contains(e.relatedTarget)) dz.classList.remove('over'); });
    view.addEventListener('drop', async (e) => {
      e.preventDefault(); dz.classList.remove('over'); const paths = [...e.dataTransfer.files].map((f) => window.api.pathForFile(f)).filter(Boolean); if (!paths.length) return;
      if (paths.length === 1 && hair() && /\.(png|jpe?g|webp|tga|dds)$/i.test(paths[0])) return ownTexture(paths[0]); open(paths, S.on);
    });
    document.addEventListener('keydown', (e) => {
      if (App.view !== 'hair' || !S.on || document.querySelector('.modal-back') || (e.target.closest && e.target.closest('input[type=text], input[type=number], textarea'))) return;
      const k = e.key.toLowerCase(), ctrl = e.ctrlKey || e.metaKey; if (ctrl && k === 'z' && !e.shiftKey) { e.preventDefault(); undo(-1); } else if (ctrl && (k === 'y' || (k === 'z' && e.shiftKey))) { e.preventDefault(); undo(1); } else if (k === 'delete') remove();
    });
  }
  async function show() { await call('studio:set', { studio: 'hair' }, { quiet: true }); await renderAll(); }
  async function start() { if (S.on) return true; const m = await call('hair:analyze'); if (!m) return false; S.model = m; S.on = true; return true; }

  async function open(paths, add) {
    if (!add && S.dirty && !await UI.confirm('Neu öffnen?', 'Nicht exportierte Änderungen gehen verloren. Fortfahren?', 'Öffnen', { danger: true })) return;
    await flush(); const r = await call('skin:open', { paths, add: !!add }, { busyText: 'Haare werden geöffnet …' }); if (!r) return; const m = await call('hair:analyze'); if (!m) return;
    const before = add ? new Set(hairs().map((x) => x.id)) : new Set(); if (!add) { D.forget(); S.faces = ((r.notes && r.notes.items) || []).map(revive); S.coll = (r.notes && r.notes.coll) || 'meine_haare'; if (r.notes && r.notes.farbe) [S.c1, S.c2] = r.notes.farbe; hist.past = []; hist.next = []; S.dirty = false; } else S.dirty = true;
    S.model = m; S.on = true; for (const w of r.warnings.slice(0, 5)) toast(w, 'warn', 10000); const fresh = hairs().find((x) => !before.has(x.id)); S.sel = null; S.mesh = null;
    if (fresh) pick('hair', fresh.id, true); else if (S.faces.length && !add) pick('face', S.faces[0].id, true); else if (hairs().length) pick('hair', hairs()[0].id, true);
    if (!count()) { S.on = false; toast('Darin sind keine Frisuren, 3D-Bärte oder Gesichtshaare.', 'warn', 8000); } else toast(add ? 'Hinzugefügt.' : `${count()} Einträge geladen.`); renderAll();
  }
  function revive(x) {
    const kind = KINDS[x.kind] ? x.kind : 'scalp', it = { look: {}, ...x, kind }; if (!it.file && it.layers && it.layers[0]) { it.file = it.layers[0].file; it.raw = !x.scalp && !x.replace; it.space = x.replace && kind !== 'scalp' ? 'face' : 'head'; }
    it.space = it.space || (kind === 'scalp' ? 'head' : 'face'); it.men = x.men ?? !!(x.m || x.replace); it.women = x.women ?? !!(x.f || x.replace); return it;
  }
  async function closeAll() {
    if (S.dirty && !await UI.confirm('Schließen?', 'Nicht exportierte Änderungen gehen verloren. Wirklich schließen?', 'Schließen', { danger: true })) return;
    await flush(); await call('session:close'); D.forget(); Object.assign(S, { on: false, model: null, faces: [], sel: null, dirty: false, mesh: null }); hist.past = []; hist.next = []; renderAll();
  }

  // ================================================================ Speichern, rückgängig

  let timer = null, chain = Promise.resolve();
  function changed() { S.dirty = true; updateStatus(); clearTimeout(timer); timer = setTimeout(flush, 900); }
  function notes() {
    return { version: 1, coll: S.coll, farbe: [S.c1, S.c2], items: S.faces.map((x) => { const o = clone(x), at = K.SCALP; o.zone = 'ZONE_HEAD'; o.type = o.type || 'TYPE_TATTOO'; o.scalp = !!x.tint; if (x.replace) { delete o.m; delete o.f; } else { o.m = x.men ? x.m || at : null; o.f = x.women ? x.f || at : null; } return o; }) };
  }
  function flush() { clearTimeout(timer); if (S.on) { const n = notes(); chain = chain.then(() => call('skin:save', { notes: n }, { quiet: true })); } saveShape(); return chain; }
  // Schritte: Gesichtshaare als Text-Kopie, Frisuren als Punkte
  const hist = { past: [], next: [], key: null, at: 0 };
  function snap(kind) { return kind === 'mesh' ? { k: 'mesh', id: S.sel && S.sel.id, pos: S.mesh.pos.slice(), cut: S.mesh.cut.slice(), par: { ...S.mesh.par } } : { k: 'face', sel: S.sel && S.sel.k === 'face' ? S.sel.id : null, faces: clone(S.faces) }; }
  function before(kind, key) { const now = Date.now(); if (key && hist.key === key && now - hist.at < 1200) { hist.at = now; return; } hist.key = key || null; hist.at = now; hist.past.push(snap(kind)); if (hist.past.length > 40) hist.past.shift(); hist.next = []; updateStatus(); }
  async function undo(d) {
    const from = d < 0 ? hist.past : hist.next, to = d < 0 ? hist.next : hist.past; let o = from.pop(); hist.key = null;
    while (o && o.k === 'mesh' && (!hairs().some((x) => x.id === o.id))) o = from.pop(); if (!o) { updateStatus(); return; }
    if (o.k === 'mesh') { if (!S.mesh || S.mesh.id !== o.id) { await pick('hair', o.id); if (!S.mesh || S.mesh.id !== o.id) return; } to.push(snap('mesh')); S.mesh.pos = o.pos; S.mesh.cut = o.cut; S.mesh.par = o.par; S.mesh.changed = true; apply(); changed(); renderSide(); updateStatus(); return; }
    to.push(snap('face')); S.faces = o.faces; const keep = o.sel && S.faces.some((x) => x.id === o.sel) ? { k: 'face', id: o.sel } : S.sel && S.sel.k === 'hair' ? S.sel : S.faces[0] ? { k: 'face', id: S.faces[0].id } : hairs()[0] ? { k: 'hair', id: hairs()[0].id } : null; const same = keep && S.sel && keep.id === S.sel.id;
    S.sel = keep; changed(); if (same) { renderTree(); renderHead(); renderSide(); paint(); updateStatus(); } else renderAll();
  }

  // ================================================================ Frisur: laden, formen, speichern

  /** Rohdaten eines Modells für die Ansicht vorbereiten */
  async function rawHair(file, ytd) { const r = await call('skin:mesh', { file, ytd }); if (!r) return null; const image = r.image ? await K.bitmap(r.image) : D.canvas(4); return { parts: K.readParts(r.bin, r.parts), image, mask: r.image ? K.isMask(image) : true }; }
  async function loadMesh(it) {
    const t = it.textures[Math.min(S.tex, it.textures.length - 1)], d = await rawHair(it.file, t && t.file); if (!d) return null; const n = d.parts.reduce((a, p) => a + p.verts, 0), tris = d.parts.reduce((a, p) => a + p.idx.length / 3, 0), pos = new Float32Array(n * 3); let o = 0; for (const p of d.parts) { p.first = o; pos.set(p.pos, o * 3); o += p.verts; }
    S.mesh = { id: it.id, file: it.file, ytd: t && t.file, data: d, base: d.image, pos, cut: new Uint8Array(tris), par: {}, look: {}, changed: false, fresh: true }; return S.mesh;
  }
  const PAR = { vol: 0, len: 0, wide: 0, deep: 0, top: 0, up: 0, fwd: 0 };
  function headBox() { const { THREE: T } = window.Viewer3D.core(), b = new T.Box3(); for (const m of K.api.skin) if (m.userData.comp === 'head') { m.geometry.computeBoundingBox(); b.union(m.geometry.boundingBox); } return b; }
  /** Regler auf die geformten Punkte anwenden */
  function deformed() {
    const M = S.mesh, q = { ...PAR, ...M.par }; if (!Object.values(q).some(Boolean)) return M.pos; const b = headBox(), top = b.max.y, cy = top - 0.115, cz = (b.max.z + b.min.z) / 2 - 0.005, out = new Float32Array(M.pos.length);
    for (let i = 0; i < out.length; i += 3) {
      let x = M.pos[i], y = M.pos[i + 1], z = M.pos[i + 2]; const dx = x, dy = y - cy, dz = z - cz, l = Math.hypot(dx, dy, dz) || 1, far = clamp((l - 0.075) / 0.05, 0, 1.6);
      x += (dx / l) * q.vol * 0.05 * far; y += (dy / l) * q.vol * 0.05 * far; z += (dz / l) * q.vol * 0.05 * far; if (y < cy) y = cy + (y - cy) * (1 + q.len); if (y > cy) y += ((y - cy) / 0.12) * q.top * 0.05; x *= 1 + q.wide * 0.3; z = cz + (z - cz) * (1 + q.deep * 0.3); out[i] = x; out[i + 1] = y + q.up * 0.03; out[i + 2] = z + q.fwd * 0.03;
    }
    return out;
  }
  /** Punkte und abgeschnittene Teile in der Ansicht zeigen */
  function apply() {
    const M = S.mesh; if (!M || !K.api || !K.api.hairs) return; const p = deformed(); let t0 = 0;
    for (const m of K.api.hairs) { const part = m.userData.part; if (m.userData.hair !== M.data) continue; const a = m.geometry.attributes.position; a.array.set(p.subarray(part.first * 3, (part.first + part.verts) * 3)); a.needsUpdate = true; m.geometry.boundingSphere = null; const n = part.idx.length / 3, src = part.idx, I = m.geometry.index; let k = 0; for (let t = 0; t < n; t++) if (!M.cut[t0 + t]) { I.array[k++] = src[t * 3]; I.array[k++] = src[t * 3 + 1]; I.array[k++] = src[t * 3 + 2]; } I.needsUpdate = true; m.geometry.setDrawRange(0, k); t0 += n; }
    K.refresh();
  }
  function saveShape() {
    const M = S.mesh; if (!M || !M.changed) return chain; M.changed = false; const a = { file: M.file, positions: new Uint8Array(deformed().slice().buffer), cut: M.cut.some(Boolean) ? M.cut.slice() : null, fresh: M.fresh }; M.fresh = false;
    chain = chain.then(() => call('skin:reshape', a)); return chain;
  }
  /** Regler fest in die Punkte übernehmen, bevor mit dem Pinsel weitergeformt wird */
  function bakePar() { const M = S.mesh; if (Object.values(M.par).some(Boolean)) { M.pos = deformed().slice(); M.par = {}; renderSide(); } }

  let grab = null;
  function sculpt(e, hit) {
    const M = S.mesh, r = CUT.size / 100, pts = [[hit.x, hit.y, hit.z]]; if (CUT.sym) pts.push([-hit.x, hit.y, hit.z]);
    if (CUT.tool === 'schneiden') { let t0 = 0; for (const p of M.data.parts) { for (let t = 0; t < p.idx.length / 3; t++) { const a = (p.first + p.idx[t * 3]) * 3, b = (p.first + p.idx[t * 3 + 1]) * 3, c = (p.first + p.idx[t * 3 + 2]) * 3, x = (M.pos[a] + M.pos[b] + M.pos[c]) / 3, y = (M.pos[a + 1] + M.pos[b + 1] + M.pos[c + 1]) / 3, z = (M.pos[a + 2] + M.pos[b + 2] + M.pos[c + 2]) / 3; if (pts.some((q) => Math.hypot(x - q[0], y - q[1], z - q[2]) < r * 0.6)) M.cut[t0 + t] = 1; } t0 += p.idx.length / 3; } apply(); return; }
    const b = headBox(), cy = b.max.y - 0.115, cz = (b.max.z + b.min.z) / 2, s = (CUT.tool === 'flach' ? -1 : 1) * 0.004 * CUT.power * 2;
    for (let i = 0; i < M.pos.length; i += 3) { let w = 0; for (const q of pts) w = Math.max(w, 1 - Math.hypot(M.pos[i] - q[0], M.pos[i + 1] - q[1], M.pos[i + 2] - q[2]) / r); if (w <= 0) continue; w = w * w * (3 - 2 * w); const dx = M.pos[i], dy = M.pos[i + 1] - cy, dz = M.pos[i + 2] - cz, l = Math.hypot(dx, dy, dz) || 1; if (s < 0 && l < 0.095) continue; M.pos[i] += (dx / l) * s * w; M.pos[i + 1] += (dy / l) * s * w; M.pos[i + 2] += (dz / l) * s * w; }
    apply();
  }
  function startGrab(e, hit) { const M = S.mesh, r = CUT.size / 100, w = []; for (let i = 0; i < M.pos.length; i += 3) { const a = 1 - Math.hypot(M.pos[i] - hit.x, M.pos[i + 1] - hit.y, M.pos[i + 2] - hit.z) / r, b = CUT.sym ? 1 - Math.hypot(M.pos[i] + hit.x, M.pos[i + 1] - hit.y, M.pos[i + 2] - hit.z) / r : 0; if (a > 0 || b > 0) { const f = (v) => (v > 0 ? v * v * (3 - 2 * v) : 0), A = f(a), B = f(b), n = Math.max(1, A + B); w.push([i, A / n, B / n]); } } return { w, from: M.pos.slice(), at: hit.clone(), sx: e.clientX, sy: e.clientY }; }
  function moveGrab(e) {
    const { THREE: T, camera, renderer } = window.Viewer3D.core(), M = S.mesh, H = renderer.domElement.getBoundingClientRect().height, d = camera.position.distanceTo(grab.at), k = ((2 * Math.tan((camera.fov * Math.PI) / 360) * d) / H) * (0.4 + CUT.power * 1.2), v = new T.Vector3((e.clientX - grab.sx) * k, -(e.clientY - grab.sy) * k, 0).applyQuaternion(camera.quaternion);
    for (const [i, a, b] of grab.w) { M.pos[i] = grab.from[i] + v.x * (a - b); M.pos[i + 1] = grab.from[i + 1] + v.y * (a + b); M.pos[i + 2] = grab.from[i + 2] + v.z * (a + b); } apply();
  }

  // ================================================================ Gesichtshaare: malen und färben

  const live = { id: null, c: null, file: null };      // gerade bearbeitete Zeichnung
  async function maskOf(it) {
    if (live.id === it.id && live.file === it.file && live.c) return live.c; const c = D.canvas(1024); if (it.file) { const i = await D.file(it.file); if (i) c.getContext('2d').drawImage(i, 0, 0, 1024, 1024); } if (S.sel && S.sel.id === it.id) Object.assign(live, { id: it.id, c, file: it.file }); return c;
  }
  const rgb = (x) => [1, 3, 5].map((i) => parseInt(x.slice(i, i + 2), 16));
  /** how: farbe = so wie es aussieht, maske = GTA-Format (das Spiel färbt selbst) */
  function colored(it, mask, how, n = 1024) {
    const L = { op: 1, light: 0, soft: 0, dy: 0, sx: 1, sy: 1, ...it.look }, c = D.canvas(n), g = c.getContext('2d', { willReadFrequently: true }); if (L.soft) g.filter = `blur(${L.soft * n * 0.006}px)`; const cy = it.kind === 'brow' ? 0.32 : it.kind === 'beard' ? 0.55 : 0.6;
    g.translate(n / 2, (cy + L.dy * 0.1) * n); g.scale(L.sx, L.sy); g.drawImage(mask, -n / 2, -cy * n, n, n); g.setTransform(1, 0, 0, 1, 0, 0); g.filter = 'none'; const im = g.getImageData(0, 0, n, n), d = im.data, own = !it.replace && !it.tint, a = rgb(K.HAIR[own && it.c1 != null ? it.c1 : S.c1]), b = rgb(K.HAIR[own && it.c2 != null ? it.c2 : S.c2]);
    for (let i = 0; i < d.length; i += 4) {
      if (!d[i + 3]) continue; d[i + 3] = Math.min(255, d[i + 3] * L.op); if (it.raw && how === 'farbe') continue; const v = clamp(d[i] / 255 + L.light * 0.5, 0, 1);
      if (how === 'maske') { d[i] = 0; d[i + 1] = it.kind === 'scalp' ? 12 + v * 40 : 40 + v * 110; d[i + 2] = 0; } else { const m = clamp((v - 0.55) * 1.6, 0, 1), k = 0.45 + v * 0.8; for (let j = 0; j < 3; j++) d[i + j] = Math.min(255, (a[j] + (b[j] - a[j]) * m) * k); }
    }
    g.putImageData(im, 0, 0); return c;
  }
  /** GTA-Bild (Grün = Helligkeit) in unsere Zeichnung umrechnen */
  function fromGta(img) { const c = D.canvas(1024), g = c.getContext('2d', { willReadFrequently: true }); g.imageSmoothingQuality = 'high'; g.drawImage(img, 0, 0, 1024, 1024); const im = g.getImageData(0, 0, 1024, 1024), d = im.data; let mx = 1; for (let i = 0; i < d.length; i += 4) if (d[i + 3] > 60 && d[i + 1] > mx) mx = d[i + 1]; for (let i = 0; i < d.length; i += 4) d[i] = d[i + 1] = d[i + 2] = Math.min(255, (d[i + 1] / mx) * 190); g.putImageData(im, 0, 0); return c; }
  let busy = false, again = false;
  async function paint() {
    if (busy) { again = true; return; } busy = true;
    try {
      do {
        again = false; if (!S.on || App.view !== 'hair' || !K.api) break; const it = face(), show = it ? S.faces.filter((x) => x === it || (x.vis && x.kind !== it.kind)) : S.faces.filter((x) => x.vis), pics = []; for (const x of show) pics.push([x, colored(x, await maskOf(x), 'farbe')]);
        K.paintFace((g) => { for (const [x, c] of pics) if (x.space === 'face') g.drawImage(c, 0, 0, K.SIZE, K.SIZE); }); K.paintZone(1, (g) => { for (const [x, c] of pics) if (x.space !== 'face') K.stamp(g, c, x.m || K.SCALP); });
      } while (again);
    } finally { busy = false; }
  }
  /** Stelle der Maus auf der Zeichnung (0…1) */
  function at(it, p) { if (!p || p.comp !== 'head') return null; if (it.space === 'face') return [p.uv.x, p.uv.y]; const s = it.m || K.SCALP, x = (p.x - s.x) / (s.w * 2) + 0.5, y = 0.5 - (p.y - s.y) / (s.h * 2); return x < 0 || x > 1 || y < 0 || y > 1 ? null : [x, y]; }
  function dab(it, c, p, dir) {
    const g = c.getContext('2d'), n = 1024, r = (PEN.size / CMW) * n, all = PEN.sym ? [[p[0], dir], [1 - p[0], dir && [-dir[0], dir[1]]]] : [[p[0], dir]];
    for (const [px, d0] of all) {
      const X = px * n, Y = p[1] * n;
      if (PEN.tool === 'radierer') { const f = g.createRadialGradient(X, Y, 0, X, Y, r); f.addColorStop(0, `rgba(0,0,0,${0.25 + PEN.dens * 0.75})`); f.addColorStop(0.6, `rgba(0,0,0,${0.2 + PEN.dens * 0.6})`); f.addColorStop(1, 'rgba(0,0,0,0)'); g.globalCompositeOperation = 'destination-out'; g.fillStyle = f; g.fillRect(X - r, Y - r, r * 2, r * 2); g.globalCompositeOperation = 'source-over'; continue; }
      if (PEN.tool === 'weich') { const s = Math.ceil(r * 1.4), t = document.createElement('canvas'); t.width = t.height = s * 2; const q = t.getContext('2d'); q.filter = `blur(${1 + PEN.dens * 4}px)`; q.drawImage(c, X - s, Y - s, s * 2, s * 2, 0, 0, s * 2, s * 2); q.filter = 'none'; q.globalCompositeOperation = 'destination-in'; q.beginPath(); q.arc(s, s, r, 0, 7); q.fill(); g.save(); g.beginPath(); g.arc(X, Y, r, 0, 7); g.clip(); g.clearRect(X - r, Y - r, r * 2, r * 2); g.drawImage(t, X - s, Y - s); g.restore(); continue; }
      if (PEN.tool === 'schatten') { const f = g.createRadialGradient(X, Y, 0, X, Y, r); f.addColorStop(0, `rgba(70,70,70,${0.02 + PEN.dens * 0.14})`); f.addColorStop(1, 'rgba(70,70,70,0)'); g.fillStyle = f; g.fillRect(X - r, Y - r, r * 2, r * 2); continue; }
      const dots = PEN.tool === 'stoppeln', count = Math.max(1, Math.round(((r * r) / (dots ? 4 : 7)) * (0.06 + PEN.dens))); g.lineCap = 'round'; { const f = g.createRadialGradient(X, Y, 0, X, Y, r); f.addColorStop(0, `rgba(60,60,60,${PEN.dens * 0.09})`); f.addColorStop(1, 'rgba(60,60,60,0)'); g.fillStyle = f; g.fillRect(X - r, Y - r, r * 2, r * 2); }   // leichter Schatten unter den Haaren
      for (let i = 0; i < count; i++) {
        const a = Math.random() * 6.283, q = Math.sqrt(Math.random()) * r, x = X + Math.cos(a) * q, y = Y + Math.sin(a) * q, v = Math.round(60 + Math.random() * 170), fade = 1 - (q / r) ** 3; if (Math.random() > fade) continue; const w = 0.55 + PEN.thick * 1.5 * (0.6 + Math.random() * 0.6);
        if (dots) { g.fillStyle = `rgba(${v},${v},${v},${0.35 + Math.random() * 0.5})`; g.beginPath(); g.arc(x, y, w * 0.6, 0, 7); g.fill(); continue; }
        const u = x / n - 0.5; let d = PEN.dir === 'maus' && d0 ? d0 : it.kind === 'brow' ? [Math.sign(u) || 1, -0.35 + Math.min(0.7, Math.abs(u) * 3.2)] : it.kind === 'beard' ? [u * 1.1, 1] : [u * 0.25, 1]; if (PEN.dir === 'hoch') d = [d[0], -Math.abs(d[1])];
        const l = Math.hypot(d[0], d[1]) || 1, j = (Math.random() - 0.5) * 0.7, dx = (d[0] / l) * Math.cos(j) - (d[1] / l) * Math.sin(j), dy = (d[0] / l) * Math.sin(j) + (d[1] / l) * Math.cos(j), L = (PEN.len / CMW) * n * (0.55 + Math.random() * 0.6), bend = (Math.random() - 0.5) * L * 0.3, ax = x - (dx * L) / 2, ay = y - (dy * L) / 2, mx = x - dy * bend, my = y + dx * bend, bx = x + (dx * L) / 2, by = y + (dy * L) / 2;
        g.strokeStyle = `rgba(${v},${v},${v},${0.45 + Math.random() * 0.45})`; g.lineWidth = w; g.beginPath(); g.moveTo(ax, ay); g.quadraticCurveTo(mx, my, (mx + bx) / 2, (my + by) / 2); g.stroke(); g.lineWidth = w * 0.5; g.beginPath(); g.moveTo((mx + bx) / 2, (my + by) / 2); g.lineTo(bx, by); g.stroke();
      }
    }
  }
  async function keepCanvas(c) { const b = await new Promise((r) => c.toBlob(r, 'image/png')), x = await call('skin:keep', { data: new Uint8Array(await b.arrayBuffer()), ext: 'png' }); return x && x.file; }

  // ---------------------------------------------------------------- Maus
  let hooked = false, draw = null, ring = null, pickBusy = false;
  function cursor(point, r) {
    const { THREE: T, scene, camera } = window.Viewer3D.core(); if (!ring) { ring = new T.Mesh(new T.RingGeometry(0.96, 1, 48), new T.MeshBasicMaterial({ color: 0xffffff, depthTest: false, transparent: true, opacity: 0.85 })); ring.renderOrder = 99; }
    if (!point) { if (ring.parent) { ring.parent.remove(ring); K.refresh(); } return; } if (!ring.parent) scene.add(ring); ring.position.copy(point); ring.quaternion.copy(camera.quaternion); ring.scale.setScalar(r); K.refresh();
  }
  function hook() {
    if (hooked) return; hooked = true; const el = window.Viewer3D.core().renderer.domElement, mine = () => App.view === 'hair' && S.on && K.api && K.api.el && K.api.el.isConnected && !document.querySelector('.modal-back'), local = (h2) => h2.object.worldToLocal(h2.point.clone());
    el.addEventListener('pointerdown', async (e) => {
      if (!mine() || e.button !== 0) return; const it = face();
      if (it) { const p = at(it, K.pick(e)); if (!p || it.raw) { if (p) toast('Dieses fertige Bild kannst du nur im Ganzen anpassen. Für einen gemalten Bart lege rechts oben einen neuen an.', 'warn'); return; } e.stopImmediatePropagation(); el.setPointerCapture(e.pointerId); draw = { it, last: p, c: null, q: [p] }; const c = await maskOf(it); if (!draw) return; before('face'); const w = D.canvas(1024); w.getContext('2d').drawImage(c, 0, 0); live.c = w; draw.c = w; for (const q of draw.q) dab(it, w, q, null); draw.q = []; paint(); return; }
      if (hair() && S.tab === 'form' && S.mesh && CUT.tool !== 'drehen') { const i = K.pickHair(e); if (!i) return; e.stopImmediatePropagation(); el.setPointerCapture(e.pointerId); before('mesh'); bakePar(); const p = local(i); if (CUT.tool === 'ziehen') grab = startGrab(e, p); else { grab = { brush: true }; sculpt(e, p); } }
    }, true);
    el.addEventListener('pointermove', (e) => {
      if (!mine()) return;
      if (draw) { e.stopImmediatePropagation(); const p = at(draw.it, K.pick(e)); if (!p) return; const l = draw.last, d = Math.hypot(p[0] - l[0], p[1] - l[1]), step = Math.max(0.004, (PEN.size / CMW) * 0.45); if (d < step || d > 0.4) { if (d > 0.4) draw.last = p; return; } const n = Math.min(20, Math.floor(d / step)), dir = [(p[0] - l[0]) / d, (p[1] - l[1]) / d]; for (let i = 1; i <= n; i++) { const q = [l[0] + ((p[0] - l[0]) * i) / n, l[1] + ((p[1] - l[1]) * i) / n]; if (draw.c) dab(draw.it, draw.c, q, dir); else draw.q.push(q); } draw.last = p; if (draw.c) paint(); return; }
      if (grab) { e.stopImmediatePropagation(); if (grab.w) moveGrab(e); else { const i = K.pickHair(e); if (i) sculpt(e, local(i)); } return; }
      if (e.buttons || pickBusy) return; pickBusy = true; requestAnimationFrame(() => { pickBusy = false; if (!mine()) return; if (face()) { const p = K.pick(e); cursor(p && p.comp === 'head' ? p.point : null, PEN.size / 100); el.style.cursor = p && p.comp === 'head' ? 'crosshair' : ''; } else if (hair() && S.tab === 'form' && CUT.tool !== 'drehen') { const i = K.pickHair(e); cursor(i ? i.point : null, (CUT.size / 100) * (CUT.tool === 'schneiden' ? 0.6 : 1)); el.style.cursor = i ? 'grab' : ''; } else { cursor(null); el.style.cursor = ''; } });
    }, true);
    const end = async (e) => {
      if (grab) { e.stopImmediatePropagation(); grab = null; S.mesh.changed = true; changed(); return; } if (!draw) return; e.stopImmediatePropagation(); const { it, c } = draw; draw = null; if (!c) return;
      const f = await keepCanvas(c); if (!f) return; it.file = f; if (live.id === it.id && live.c === c) live.file = f; changed(); paint(); thumbLater(it);
    };
    el.addEventListener('pointerup', end, true); el.addEventListener('pointercancel', end, true); el.addEventListener('pointerleave', () => { if (ring) cursor(null); });
    el.addEventListener('wheel', (e) => { if (!mine() || !e.shiftKey) return; e.preventDefault(); e.stopImmediatePropagation(); const k = (e.deltaY || e.deltaX) < 0 ? 1.12 : 0.89; if (face()) PEN.size = clamp(PEN.size * k, 0.2, 6); else CUT.size = clamp(CUT.size * k, 1, 20); renderSide(); }, { capture: true, passive: false });
  }

  // ================================================================ Anlegen

  function newDialog() {
    const card = (i, t, x, f) => h('button.isle-preset.tt-start', { onclick: () => { m.close(); f(); } }, h('span.tt-ico', i), h('b', t), h('span', x));
    const m = modal({ title: 'Was möchtest du machen?', wide: true, body: h('div.isle-presets', card('💇', 'Frisur', 'Originalfrisur aus GTA als Vorlage nehmen und formen', () => gtaHair()), card('🧔', 'Bart', 'Selbst malen oder mit einem GTA-Bart anfangen', () => newFace('beard')), card('👁', 'Augenbrauen', 'Form, Dichte und Schwung ändern', () => newFace('brow')), card('💈', 'Haaransatz', 'Kurzrasur, Fade und Muster auf der Kopfhaut', () => newFace('scalp')), card('📁', 'Eigene Datei', 'Frisur oder 3D-Bart als .ydd mit .ytd', async () => { const p = await call('dialog:open', { kind: 'hairfiles' }); if (p && p.length) open(p, S.on); })), buttons: [{ label: 'Abbrechen' }] });
  }

  const FACE = { beard: 'facialHair', brow: 'eyebrow' };
  /** Vorlagen aus GTA für Bart, Augenbrauen oder Haaransatz: [{ txd, name, slot }] */
  async function templates(kind) {
    const c = await K.catalog(); if (!c) return null; if (FACE[kind]) return (c.faces[FACE[kind]] || []).map((t, i) => ({ txd: t, slot: i, name: `${KINDS[kind][0]} ${i}` }));
    const seen = new Set(); return c.presets.filter((p) => p.zone === 'ZONE_HEAD' && Math.abs(p.w) >= 0.55 && Math.abs(p.h) >= 0.45 && !seen.has(p.txd.toLowerCase()) && seen.add(p.txd.toLowerCase())).map((p, i) => ({ txd: p.txd, name: `Ansatz ${i + 1}` }));
  }
  /** Raster mit GTA-Vorlagen, choose(t, image) */
  function grid(list, kind, choose) {
    const box = h('div.tt-grid'); const crop = { beard: [0.18, 0.28, 0.64], brow: [0.3, 0.17, 0.4], scalp: [0, 0, 1] }[kind]; const cells = list.map((t) => { const c = h('canvas', { width: 150, height: 150 }); return [t, c, h('button.tt-card', { onclick: async () => { const i = (await K.gtaImages([t.txd])).get(t.txd.toLowerCase()); if (i) choose(t, i); else toast('Diese Vorlage konnte nicht aus GTA gelesen werden.', 'error'); } }, c, h('span', t.name))]; }); box.append(...cells.map((x) => x[2]));
    (async () => { for (let i = 0; i < cells.length; i += 24) { const part = cells.slice(i, i + 24), im = await K.gtaImages(part.map((x) => x[0].txd)); if (i && !box.isConnected) return; for (const [t, c] of part) { const p = im.get(t.txd.toLowerCase()); if (p) { const m = colored({ kind, look: {}, replace: 'x' }, fromGta(p), 'farbe', 512); c.getContext('2d').drawImage(m, crop[0] * 512, crop[1] * 512, crop[2] * 512, crop[2] * 512, 0, 0, 150, 150); } } await new Promise((r) => setTimeout(r)); } })();
    return box;
  }
  async function newFace(kind) {
    const list = await templates(kind); if (!list) return; const [name] = KINDS[kind];
    const m = modal({ title: `${name}: Womit anfangen?`, wide: true, body: h('div', h('p.muted', kind === 'scalp' ? 'Der Haaransatz ist die Farbe auf der Kopfhaut unter der Frisur, zum Beispiel ein Fade.' : 'Nimm eine Vorlage aus GTA und male darin weiter, oder fang leer an.'), h('button.btn.primary', { onclick: () => { m.close(); addFace(kind, null, null); } }, '✏ Leer anfangen und selbst malen'), grid(list, kind, (t, i) => { m.close(); addFace(kind, t, i); })), buttons: [{ label: 'Abbrechen' }] });
  }
  async function addFace(kind, t, img) {
    if (!await start()) return null; before('face'); let n = 1; while (S.faces.some((x) => x.id === `h${String(n).padStart(3, '0')}`)) n++; const names = new Set(S.faces.map((x) => x.label)), first = `Mein ${kind === 'scalp' ? 'Haaransatz' : kind === 'brow' ? 'Brauen-Stil' : 'Bart'}`; let label = first; for (let k = 2; names.has(label); k++) label = `${first} ${k}`;
    const it = { id: `h${String(n).padStart(3, '0')}`, kind, label, space: kind === 'scalp' ? 'head' : 'face', look: {}, tint: kind === 'scalp', men: true, women: kind !== 'beard', cost: 0 }; if (img) it.file = await keepCanvas(fromGta(img)); const taken = t && t.slot != null && S.faces.some((x) => x.replace === t.txd.toLowerCase()); if (t && t.slot != null && !taken) { it.replace = t.txd.toLowerCase(); it.slot = t.slot; }
    S.faces.push(it); S.sel = { k: 'face', id: it.id }; S.tab = 'malen'; PEN.size = kind === 'brow' ? 0.5 : kind === 'scalp' ? 2 : 1.2; PEN.len = kind === 'brow' ? 0.5 : kind === 'scalp' ? 0.6 : 0.8; changed(); await renderAll(); K.look(kind === 'scalp' ? 'profil' : 'gesicht'); return it;
  }

  /** Originalfrisur aussuchen: links die Liste, rechts am Kopf */
  async function gtaHair() {
    const st = await call('clothing:catalogStatus'); if (!st) return; if (!st.built && !await call('clothing:catalogBuild', {}, { busyText: 'GTA-Frisuren werden gelesen (einmalig) …' })) return;
    const q = { sex: S.sex, coll: '', items: [], sel: null, seq: 0 }, list = h('div.gta-list'), box = h('div.viewer.small', h('div.viewer-status', 'Frisur wird geladen …')), collSel = h('select', { onchange: (e) => { q.coll = e.target.value; load(); } }), asNew = h('input', { type: 'radio', name: 'hsart', checked: true }), asRep = h('input', { type: 'radio', name: 'hsart' }); let taken = false;
    const m = modal({ title: 'Frisur aus GTA wählen', wide: true, onClose: () => { if (!taken && S.on) renderAll(); }, body: h('div', h('div.row.gap.wrap', h('select', { onchange: (e) => { q.sex = e.target.value; q.coll = ''; load(); } }, h('option', { value: 'm', selected: q.sex === 'm' || null }, 'Männer'), h('option', { value: 'f', selected: q.sex === 'f' || null }, 'Frauen')), collSel), h('div.gta-pick.hs-pick', list, box), h('label.check', asNew, h('span', 'Neue Frisur ', h('span.muted.small', '– kommt zu den vorhandenen dazu'))), h('label.check', asRep, h('span', 'Original ersetzen ', h('span.muted.small', '– diese GTA-Frisur sieht dann überall anders aus')))),
      buttons: [{ label: 'Abbrechen' }, { label: 'Übernehmen', primary: true, onClick: async () => {
        if (!q.sel) { toast('Bitte zuerst eine Frisur auswählen.', 'warn'); return true; } if (!await start()) return true; await flush(); const r = await call('clothing:addFromGta', { catalogId: q.sel.id, collection: S.coll.replace(/_overlays$/, ''), keepTextures: true, replace: asRep.checked }, { busyText: 'Frisur wird übernommen …' }); if (!r) return true;
        taken = true; S.model = r.model; S.sex = q.sex; S.sel = { k: 'hair', id: r.id }; S.mesh = null; S.tex = 0; S.tab = 'form'; changed(); await renderAll(); K.look('profil'); return false;
      } }] });
    async function load() {
      const r = await call('clothing:browse', { ped: q.sex === 'f' ? 'mp_f_freemode_01' : 'mp_m_freemode_01', comp: 'hair', coll: q.coll }); if (!r) return; if (!r.items.length && r.collections.length && !r.collections.includes(q.coll)) { q.coll = r.collections[0]; return load(); }
      collSel.replaceChildren(...r.collections.map((c) => h('option', { value: c, selected: c === q.coll || null }, c === '' ? 'Basisspiel' : c.replace(/^mp_[mf]_/, '')))); q.items = r.items; list.replaceChildren(...r.items.map((x) => { const b = h('div.tree-item', { onclick: () => choose(x, b) }, `Frisur ${x.index}`, h('span.muted.small', ` ${x.textures} Texturen`)); return b; })); if (r.items.length) choose(r.items[Math.min(1, r.items.length - 1)], list.children[Math.min(1, r.items.length - 1)]);
    }
    async function choose(x, b) {
      q.sel = x; const my = ++q.seq; list.querySelectorAll('.active').forEach((y) => y.classList.remove('active')); b.classList.add('active'); const p = await call('clothing:gtaPreview', { id: x.id }); if (!p || my !== q.seq) return; const d = await rawHair(p.model, p.textures[0]); if (!d || my !== q.seq || !box.isConnected) return; const first = !q.shown; q.shown = true;
      const A = await K.show(box, q.sex, { hair: d }); if (!A) return; K.clear(); K.setTone(S.tone); K.setHair(S.c1, S.c2); if (first) K.look('profil'); box.querySelector('.viewer-status').textContent = d.parts.length ? `Frisur ${x.index} · ziehen zum Drehen` : `Frisur ${x.index} hat kein sichtbares Modell (Glatze)`;
    }
    load();
  }

  // ================================================================ Oberfläche

  async function pick(k, id, quiet) { if (S.sel && S.sel.k === k && S.sel.id === id) return; await flush(); const was = S.sel && S.sel.k; S.sel = { k, id }; S.tex = 0; if (k === 'hair') { S.mesh = null; const it = hair(); if (it && (it.gender === 'm' || it.gender === 'f')) S.sex = it.gender; if (was !== k) S.tab = 'form'; } else if (was !== k) S.tab = 'malen'; if (!quiet) await renderAll(); }
  async function renderAll() {
    const has = S.on && count() > 0; $('hs-empty').classList.toggle('hidden', has); $('hs-main').classList.toggle('hidden', !has); updateStatus(); if (!has || App.view !== 'hair') return; if (!hair() && !face()) S.sel = hairs()[0] ? { k: 'hair', id: hairs()[0].id } : { k: 'face', id: S.faces[0].id };
    renderTree(); $('hs-content').replaceChildren(h('div', { id: 'hs-head' }), h('div.wheel-edit', h('div.wheel-left', h('div.wheel-bar', { id: 'hs-tools' }), h('div.tt-stage', { id: 'hs-stage' })), h('div.wheel-side', { id: 'hs-side' }))); renderHead(); await renderStage(); renderSide();
  }
  function updateStatus() { $('hs-export').disabled = !S.on || !count(); $('hs-status-text').textContent = !S.on ? 'Bereit.' : S.dirty ? 'Es gibt Änderungen, die noch nicht exportiert sind.' : 'Alles exportiert.'; App.markDirty && App.markDirty(); const a = $('hs-undo'), b = $('hs-redo'); if (a) a.disabled = !hist.past.length; if (b) b.disabled = !hist.next.length; }
  function renderHead() {
    const x = hair(), it = face(), el = $('hs-head'); if (!el || (!x && !it)) return; const G = { m: 'Männer', f: 'Frauen' };
    el.replaceChildren(h('div.content-head', h('div.title-block', h('h1', x ? hairName(x) : it.label), h('div.subtitle', x ? `${G[x.gender] || 'Geschlecht unklar'} · ${x.replace ? 'ersetzt das Original' : x.coll ? `Sammlung ${x.coll}` : 'Basisspiel'}` : `${KINDS[it.kind][0]} · ${it.replace ? `ersetzt ${KINDS[it.kind][0]} ${it.slot ?? it.replace}` : 'neu'}`)), h('div.row.gap-s.isle-actions', h('button.btn.small.danger', { onclick: remove }, '🗑 Löschen'))));
  }
  let thumbTimer = null; const thumbs = new Map();
  async function thumb(it) { const c = thumbs.get(it.id); if (!c || !c.isConnected) return; const m = colored(it, await maskOf(it), 'farbe', 256), g = c.getContext('2d'), k = { beard: [0.18, 0.28, 0.64], brow: [0.3, 0.17, 0.4], scalp: [0, 0, 1] }[it.kind]; g.clearRect(0, 0, 64, 64); if (it.space === 'face') g.drawImage(m, k[0] * 256, k[1] * 256, k[2] * 256, k[2] * 256, 0, 0, 64, 64); else g.drawImage(m, 0, 0, 64, 64); }
  const thumbLater = () => { clearTimeout(thumbTimer); thumbTimer = setTimeout(() => S.faces.forEach(thumb), 400); };
  function renderTree() {
    const t = $('hs-tree'); if (!t || !S.on) return; const out = [], hs = hairs(); for (const [n, l] of [['Frisuren', hs.filter((x) => x.comp === 'hair')], ['3D-Bärte und Masken', hs.filter((x) => x.comp === 'berd')]]) if (l.length) out.push(h('div.tree-group', n), ...l.map((x) => h(`div.tree-item.tt-item${S.sel && S.sel.id === x.id ? '.active' : ''}`, { onclick: () => pick('hair', x.id) }, h('span', '💇'), h('span.name', hairName(x)), h('span.muted.small', x.gender === 'f' ? 'Frau' : x.gender === 'm' ? 'Mann' : '?'))));
    for (const k of ['beard', 'brow', 'scalp']) { const l = S.faces.filter((x) => x.kind === k); if (!l.length) continue; out.push(h('div.tree-group', { beard: 'Bärte', brow: 'Augenbrauen', scalp: 'Haaransätze' }[k])); for (const it of l) { const c = h('canvas.tt-thumb', { width: 64, height: 64 }); thumbs.set(it.id, c); out.push(h(`div.tree-item.tt-item${S.sel && S.sel.id === it.id ? '.active' : ''}`, { onclick: () => pick('face', it.id) }, c, h('span.name', it.label), h('button.btn.small.ghost', { title: 'Auch bei anderen Einträgen mit anzeigen', onclick: (e) => { e.stopPropagation(); it.vis = !it.vis; renderTree(); paint(); changed(); } }, it.vis ? '👁' : '🙈'))); } }
    t.replaceChildren(...out); S.faces.forEach(thumb);
  }
  async function renderStage() {
    const bar = $('hs-tools'), stage = $('hs-stage'); if (!bar) return; const x = hair(), it = face();
    bar.replaceChildren(h('button.btn.small', { id: 'hs-undo', title: 'Rückgängig (Strg+Z)', onclick: () => undo(-1) }, '↶'), h('button.btn.small', { id: 'hs-redo', title: 'Wiederholen (Strg+Y)', onclick: () => undo(1) }, '↷'), h('span.tt-sep'), ...['m', 'f'].map((s) => h(`button.btn.small${S.sex === s ? '.primary' : ''}`, { disabled: (x && x.gender !== '?') || null, title: x ? 'Diese Frisur gehört zu diesem Körper' : '', onclick: () => { S.sex = s; renderStage(); } }, s === 'm' ? 'Mann' : 'Frau')), h('span.tt-sep'), ...[['gesicht', 'Vorne'], ['profil', 'Schräg'], ['nacken', 'Hinten'], ['oben', 'Oben']].map(([v, t]) => h('button.btn.small', { onclick: () => K.look(v) }, t)));
    const st = h('div.viewer-status', 'Kopf wird geladen …'), v = h('div.viewer', st); stage.replaceChildren(v); updateStatus(); let extra = null; if (x && (!S.mesh || S.mesh.id !== x.id)) await loadMesh(x); if (S.sel && (hair() !== x || face() !== it)) return;
    const first = !K.api || S.seen !== true, A = await K.show(v, S.sex, { hair: x && S.mesh ? S.mesh.data : null, extra }); if (!A) { st.textContent = 'Der Kopf konnte nicht geladen werden.'; return; } hook(); K.clear(); K.setTone(S.tone); K.setHair(S.c1, S.c2); if (first) { K.look('gesicht'); S.seen = true; } if (x) apply(); paint();
    st.textContent = it ? 'Auf die Haut malen · neben dem Kopf ziehen = drehen · Umschalt+Mausrad = Pinselgröße' : 'Auf den Haaren ziehen = formen · daneben ziehen = drehen · Umschalt+Mausrad = Pinselgröße';
  }

  // ================================================================ Rechte Seite

  const row = (name, input, val) => h('div.wheel-row', h('span', { title: name }, name), input, val || h('span')), pct = (v) => `${Math.round(v * 100)} %`, cm = (v) => `${v.toLocaleString('de-DE', { maximumFractionDigits: 1 })} cm`;
  function range(name, get, set, min, max, step, fmt, kind) { const v = h('span.mono', fmt(get())), i = h('input', { type: 'range', min, max, step, value: get(), oninput: () => { if (kind) before(kind, name); set(Number(i.value)); v.textContent = fmt(Number(i.value)); } }); return row(name, i, v); }
  const chips = (list, cur, set) => h('div.wheel-chips', list.map(([v, t, tip]) => h(`button.btn.small${cur === v ? '.primary' : ''}`, { title: tip, onclick: () => set(v) }, t)));
  const check = (text, on, set) => h('label.check', h('input', { type: 'checkbox', checked: on || null, onchange: (e) => set(e.target.checked) }), ` ${text}`);

  function renderSide() {
    const el = $('hs-side'), x = hair(), it = face(); if (!el || (!x && !it)) return; const tabs = x ? [['form', '💇 Form'], ['farbe', '🎨 Farbe'], ['textur', '🖼 Textur'], ['spiel', '🎮 Im Spiel']] : [['malen', '✏ Malen'], ['form', '📐 Form'], ['farbe', '🎨 Farbe'], ['spiel', '🎮 Im Spiel']]; if (!tabs.some((t) => t[0] === S.tab)) S.tab = tabs[0][0]; const top = el.scrollTop;
    el.replaceChildren(h('div.row.gap-s.wheel-tabs.isle-tabs', tabs.map(([k, t]) => h(`button.btn.small${S.tab === k ? '.primary' : ''}`, { onclick: () => { S.tab = k; cursorOff(); renderSide(); } }, t))), ...(S.tab === 'farbe' ? sideColor(it) : x ? { form: sideShape, textur: sideTex, spiel: sideHairGame }[S.tab](x) : { malen: sidePaint, form: sideFit, spiel: sideFaceGame }[S.tab](it)).filter(Boolean)); el.scrollTop = top;
  }
  const cursorOff = () => { if (ring) cursor(null); };
  function sideShape() {
    const M = S.mesh; if (!M || !M.data.parts.length) return [h('p.muted', 'Dieses Teil hat kein sichtbares Modell und lässt sich nicht formen.')]; const p = (k) => [() => M.par[k] || 0, (v) => { M.par[k] = v; M.changed = true; apply(); changed(); }], r = (n, k) => range(n, ...p(k), k === 'len' ? -0.9 : -1, k === 'len' ? 1.5 : 1, 0.01, pct, 'mesh');
    const low = () => { let y = 9; for (let i = 1; i < M.pos.length; i += 3) y = Math.min(y, M.pos[i]); return y; }, b = headBox();
    return [h('h3', 'Ganze Frisur'), r('Volumen', 'vol'), r('Länge', 'len'), r('Breite', 'wide'), r('Tiefe', 'deep'), r('Oben höher', 'top'), r('Hoch/runter', 'up'), r('Vor/zurück', 'fwd'),
      h('h3', 'Von Hand formen'), chips([['ziehen', '✋ Ziehen', 'Haare greifen und verschieben'], ['auf', '🎈 Aufplustern', 'Mehr Volumen an dieser Stelle'], ['flach', '🫳 Andrücken', 'Näher an den Kopf'], ['schneiden', '✂ Abschneiden', 'Strähnen entfernen'], ['drehen', '👁 Nur ansehen', 'Ansicht drehen, ohne etwas zu ändern']], CUT.tool, (v) => { CUT.tool = v; cursorOff(); renderSide(); }), range('Pinselgröße', () => CUT.size, (v) => { CUT.size = v; }, 1, 20, 0.5, cm), range('Stärke', () => CUT.power, (v) => { CUT.power = v; }, 0.05, 1, 0.05, pct), check('Links und rechts gleich', CUT.sym, (v) => { CUT.sym = v; }),
      h('h3', 'Gerade kürzen'), h('p.muted.small', 'Schneidet alles unterhalb einer Höhe ab.'), h('div.wheel-chips', [['Kinn', 0.235], ['Hals', 0.29], ['Schulter', 0.36], ['Brust', 0.48]].map(([t, d]) => h('button.btn.small', { disabled: low() > b.max.y - d || null, onclick: () => cutBelow(b.max.y - d) }, t))),
      h('div.wheel-chips', { style: { marginTop: '12px' } }, h('button.btn.small', { onclick: resetShape }, '⟲ Form zurücksetzen')), M.data.helper ? check('Hilfsfläche der Frisur anzeigen', M.data.showHelper, (v) => { M.data.showHelper = v; for (const m of K.api.hairs) if (m.userData.helper) m.visible = v; K.refresh(); }) : null, M.data.helper ? h('p.muted.small', 'GTA-Frisuren haben oft eine grobe Hülle, die in der Vorschau stört. Sie wird mitgeformt und mit exportiert.') : null];
  }
  function cutBelow(y) { const M = S.mesh; before('mesh'); bakePar(); let t0 = 0; for (const p of M.data.parts) { const n = p.idx.length / 3; for (let t = 0; t < n; t++) { const ys = [0, 1, 2].map((k) => M.pos[(p.first + p.idx[t * 3 + k]) * 3 + 1]); if (Math.max(...ys) < y) M.cut[t0 + t] = 1; } t0 += n; } for (let i = 1; i < M.pos.length; i += 3) if (M.pos[i] < y) M.pos[i] = y + (M.pos[i] - y) * 0.08; M.changed = true; apply(); changed(); }
  function resetShape() { const M = S.mesh; before('mesh'); for (const p of M.data.parts) M.pos.set(p.pos, p.first * 3); M.cut.fill(0); M.par = {}; M.changed = true; apply(); changed(); renderSide(); }

  function sideColor(it) {
    const own = it && !it.replace && !it.tint && !it.raw, get = (k) => (own && it[k] != null ? it[k] : S[k]), set = (k, i) => { if (own) { before('face', 'farbe'); it.c1 = get('c1'); it.c2 = get('c2'); it[k] = i; } else S[k] = i; K.setHair(S.c1, S.c2); paint(); changed(); thumbLater(); renderSide(); }, pal = (k) => h('div.hs-colors', K.HAIR.map((c, i) => h(`button${get(k) === i ? '.active' : ''}`, { style: { background: c }, title: `Farbe ${i}`, onclick: () => set(k, i) })));
    return [h('h3', `Haarfarbe (Nummer ${get('c1')})`), pal('c1'), h('h3', `Strähnen (Nummer ${get('c2')})`), pal('c2'), h('div.wheel-chips', h('button.btn.small', { onclick: () => set('c2', get('c1')) }, 'Keine Strähnen'), h('button.btn.small', { onclick: () => { S.c1 = Math.floor(Math.random() * 64); set('c2', Math.floor(Math.random() * 64)); } }, '🎲 Zufall')),
      h('div.notice.info', { style: { marginTop: '10px' } }, own ? 'Diese Farbe wird fest in den Bart gemalt.' : 'Das ist nur die Vorschau. Im Spiel wählt jeder Spieler seine Haarfarbe selbst, die Nummern sind dieselben wie dort. Die Farbtöne können leicht abweichen.'), h('h3', 'Hautton der Vorschau'), row('Hautton', h('input', { type: 'range', min: 0, max: 1, step: 0.02, value: S.tone, oninput: (e) => { S.tone = Number(e.target.value); K.setTone(S.tone); } }))];
  }

  function sidePaint(it) {
    if (it.raw) return [h('div.notice.info', { style: { marginTop: '12px' } }, 'Das ist ein fertiges Bild aus einem Paket. Größe und Lage stellst du unter „Form“ ein.')];
    return [h('h3', 'Werkzeug'), chips([['haare', '✏ Haare', 'Einzelne Haare'], ['stoppeln', '✨ Stoppeln', 'Kurze Punkte'], ['schatten', '🌑 Schatten', 'Weicher Bartschatten'], ['weich', '🫧 Verwischen', 'Übergänge weich machen'], ['radierer', '🧽 Radierer', 'Haare entfernen']], PEN.tool, (v) => { PEN.tool = v; renderSide(); }),
      range('Pinselgröße', () => PEN.size, (v) => { PEN.size = v; }, 0.2, 6, 0.1, cm), range(PEN.tool === 'radierer' || PEN.tool === 'weich' ? 'Stärke' : 'Dichte', () => PEN.dens, (v) => { PEN.dens = v; }, 0.02, 1, 0.02, pct), PEN.tool === 'haare' ? range('Haarlänge', () => PEN.len, (v) => { PEN.len = v; }, 0.1, 4, 0.1, cm) : null, ['haare', 'stoppeln'].includes(PEN.tool) ? range('Haardicke', () => PEN.thick, (v) => { PEN.thick = v; }, 0, 1, 0.02, pct) : null,
      PEN.tool === 'haare' ? h('div', h('h3', 'Wuchsrichtung'), chips([['auto', 'Natürlich'], ['maus', 'Wie die Maus'], ['hoch', 'Nach oben']], PEN.dir, (v) => { PEN.dir = v; renderSide(); })) : null, check('Links und rechts gleich', PEN.sym, (v) => { PEN.sym = v; }),
      h('h3', 'Vorlage'), h('div.wheel-chips', h('button.btn.small', { onclick: () => blend(it, true) }, '🎮 GTA-Vorlage dazu'), h('button.btn.small', { onclick: () => blend(it, false) }, '🎮 Durch Vorlage ersetzen'), h('button.btn.small', { onclick: () => replaceMask(it, D.canvas(1024)) }, '🗑 Leeren'), h('button.btn.small', { onclick: () => mirror(it) }, '⇋ Links auf rechts spiegeln'))];
  }
  async function replaceMask(it, c) { before('face'); const f = await keepCanvas(c); if (!f) return; it.file = f; it.raw = false; Object.assign(live, { id: null, c: null }); changed(); paint(); thumbLater(); }
  async function blend(it, add) { const list = await templates(it.kind); if (!list) return; const m = modal({ title: 'GTA-Vorlage wählen', wide: true, body: grid(list, it.kind, async (t, i) => { m.close(); const c = D.canvas(1024), g = c.getContext('2d'); if (add) g.drawImage(await maskOf(it), 0, 0); g.drawImage(fromGta(i), 0, 0); await replaceMask(it, c); }), buttons: [{ label: 'Abbrechen' }] }); }
  async function mirror(it) { const m = await maskOf(it), c = D.canvas(1024), g = c.getContext('2d'); g.drawImage(m, 512, 0, 512, 1024, 512, 0, 512, 1024); g.translate(1024, 0); g.scale(-1, 1); g.drawImage(m, 512, 0, 512, 1024, 512, 0, 512, 1024); await replaceMask(it, c); }
  function sideFit(it) { const L = it.look, r = (n, k, d, a, b, f = pct) => range(n, () => L[k] ?? d, (v) => { L[k] = v; paint(); changed(); thumbLater(); }, a, b, 0.01, f, 'face'); return [h('h3', 'Aussehen'), r('Deckkraft', 'op', 1, 0.1, 2), r('Helligkeit', 'light', 0, -1, 1), r('Weichheit', 'soft', 0, 0, 1), h('h3', 'Größe und Lage'), r('Breite', 'sx', 1, 0.6, 1.5), r('Höhe', 'sy', 1, 0.5, 1.6), r('Hoch/runter', 'dy', 0, -1, 1), h('div.wheel-chips', { style: { marginTop: '10px' } }, h('button.btn.small', { onclick: () => { before('face'); it.look = {}; paint(); changed(); renderSide(); } }, '⟲ Zurücksetzen'))]; }

  // ---------------------------------------------------------------- Textur der Frisur
  function sideTex(x) {
    const M = S.mesh; if (!M || !M.ytd) return [h('p.muted', 'Zu dieser Frisur gibt es keine Textur.'), h('button.btn', { onclick: addVariant }, '➕ Bild als Textur hinzufügen')]; const L = M.look, r = (n, k, a, b) => range(n, () => L[k] || 0, (v) => { L[k] = v; texLater(); }, a, b, 0.02, pct), prev = h('canvas.hs-tex', { width: 320, height: Math.round((320 * M.data.image.height) / M.data.image.width) }); prev.getContext('2d').drawImage(M.data.image, 0, 0, prev.width, prev.height);
    return [h('h3', 'Texturen'), h('div.wheel-chips', x.textures.map((t, i) => h(`button.btn.small${i === S.tex ? '.primary' : ''}`, { onclick: async () => { await texFlush(); await flush(); S.tex = i; S.mesh = null; await renderStage(); renderSide(); } }, String(i + 1))), h('button.btn.small', { onclick: addVariant, title: 'Weitere Textur aus einem Bild' }, '➕'), x.textures.length > 1 ? h('button.btn.small', { title: 'Diese Textur löschen', onclick: async () => { await texFlush(); await flush(); const m = await call('clothing:removeVariant', { id: x.id, file: x.textures[S.tex].file }); if (!m) return; S.model = m.model || await call('hair:analyze'); S.tex = 0; S.mesh = null; changed(); await renderAll(); } }, '🗑') : null), prev,
      h('h3', 'Anpassen'), r('Helligkeit', 'light', -1, 1), r('Kontrast', 'con', -0.8, 1), M.data.mask ? r('Strähnen', 'str', -1, 1) : null, r('Dichte', 'op', -0.8, 1), h('div.wheel-chips', h('button.btn.small', { onclick: async () => { const p = await call('dialog:open', { kind: 'liveimages' }); if (p && p[0]) ownTexture(p[0]); } }, '🖼 Eigenes Bild einsetzen'), h('button.btn.small', { onclick: () => { M.look = {}; texLater(); renderSide(); } }, '⟲ Zurücksetzen')),
      h('p.muted.small', M.data.mask ? 'Haar-Texturen sind in GTA grün und rot: Grün ist die Helligkeit, Rot bekommt die Farbe der Strähnen. Erst das Spiel färbt die Haare ein.' : 'Diese Textur hat feste Farben.')];
  }
  let texTimer = null;
  function texLater() { clearTimeout(texTimer); showTex(); changed(); S.mesh.texDirty = true; texTimer = setTimeout(texFlush, 900); }
  function showTex() {
    const M = S.mesh, b = M.base, c = document.createElement('canvas'); c.width = b.width; c.height = b.height; const g = c.getContext('2d', { willReadFrequently: true }); g.drawImage(b, 0, 0); const L = M.look; if (Object.values(L).some(Boolean)) { const im = g.getImageData(0, 0, c.width, c.height), d = im.data, k = 1 + (L.con || 0), l = 1 + (L.light || 0), s = L.str || 0, o = L.op || 0; for (let i = 0; i < d.length; i += 4) { if (!d[i + 3]) continue; for (let j = 0; j < 3; j++) d[i + j] = clamp(((d[i + j] - 70) * k + 70) * l, 0, 255); if (M.data.mask) d[i] = clamp(d[i] * (1 + Math.min(0, s)) + Math.max(0, s) * d[i + 1], 0, 255); d[i + 3] = o >= 0 ? 255 * (d[i + 3] / 255) ** (1 / (1 + o * 2)) : d[i + 3] * (1 + o); } g.putImageData(im, 0, 0); }
    M.data.image = c; for (const m of K.api.hairs) if (m.userData.hair === M.data) { m.material.map.dispose(); m.material.map.image = c; m.material.map.needsUpdate = true; } K.refresh(); const p = document.querySelector('.hs-tex'); if (p) { const q = p.getContext('2d'); q.clearRect(0, 0, p.width, p.height); q.drawImage(c, 0, 0, p.width, p.height); }
  }
  async function texFlush() { clearTimeout(texTimer); const M = S.mesh; if (!M || !M.texDirty) return; M.texDirty = false; const b = await new Promise((r) => M.data.image.toBlob(r, 'image/png')), data = new Uint8Array(await b.arrayBuffer()); chain = chain.then(() => call('skin:texture', { ytd: M.ytd, data })); await chain; }
  async function ownTexture(p) { const M = S.mesh; if (!M || !M.ytd) return; const r = await call('live:image', { path: p, name: base(p) }); if (!r) return; let img; try { img = await createImageBitmap(new Blob([r.data], { type: r.type })); } catch { toast('Das Bild konnte nicht gelesen werden.', 'error'); return; } const c = document.createElement('canvas'); c.width = M.base.width; c.height = M.base.height; c.getContext('2d').drawImage(img, 0, 0, c.width, c.height); M.base = c; M.look = {}; const mask = K.isMask(c); if (mask !== M.data.mask) { M.data.mask = mask; M.data.image = c; await renderStage(); } texLater(); renderSide(); }
  async function addVariant() { const x = hair(), p = await call('dialog:open', { kind: 'liveimages' }); if (!p || !p.length) return; await texFlush(); await flush(); const r = await call('clothing:addVariant', { id: x.id, images: p }, { busyText: 'Textur wird hinzugefügt …' }); if (!r) return; S.model = r.model || await call('hair:analyze'); S.tex = hair().textures.length - 1; S.mesh = null; changed(); await renderAll(); }

  // ---------------------------------------------------------------- Im Spiel
  function after(r, id) { S.model = r.model; S.sel = { k: 'hair', id: id || S.sel.id }; S.mesh = null; hist.past = hist.past.filter((x) => x.k !== 'mesh'); hist.next = []; const x = hair(); if (x && x.gender !== '?') S.sex = x.gender; changed(); return renderAll(); }
  const settle = async () => { await texFlush(); await flush(); await chain; };
  function sideHairGame(x) {
    const other = x.gender === 'f' ? 'Männer' : 'Frauen';
    return [h('h3', 'Art'), h('p', x.replace || !x.coll ? `Ersetzt im Spiel die ${hairName(x)}.` : `Neue Frisur, Nummer ${x.index} in der Sammlung „${x.coll}“.`), h('div.wheel-chips', x.replace || !x.coll ? h('button.btn.small', { onclick: async () => { await settle(); const r = await call('clothing:toAddon', { ids: [x.id], collection: S.coll.replace(/_overlays$/, '') }); if (r) after(r, r.moved[0]); } }, '➕ Neue Frisur daraus machen') : h('button.btn.small', { onclick: () => replaceDialog(x) }, '🔁 Original ersetzen')),
      x.gender === '?' ? h('div', h('h3', 'Für wen?'), h('div.wheel-chips', ['m', 'f'].map((g) => h('button.btn.small', { onclick: async () => { await settle(); const r = await call('clothing:setGender', { id: x.id, gender: g }); if (r) after(r, r.id); } }, g === 'm' ? 'Männer' : 'Frauen')))) : h('div', h('h3', `Auch für ${other}`), h('p.muted.small', 'Legt eine angepasste Kopie für den anderen Körper an.'), h('button.btn.small', { onclick: async () => { await settle(); const r = await call('clothing:gender', { id: x.id }, { busyText: 'Frisur wird angepasst …' }); if (r) { toast(`Kopie für ${other} angelegt.`); after(r, r.id || (r.moved && r.moved[0])); } } }, '⚧ Kopie anlegen')),
      h('div.notice.info', { style: { marginTop: '12px' } }, x.replace || !x.coll ? 'Ersetzte Originale findest du im Spiel überall, wo es die GTA-Frisur schon gibt.' : 'Neue Frisuren hängt GTA hinten an die Liste an. Im Friseur-Menü deines Scripts stehen sie am Ende.')];
  }
  function replaceDialog(x) { const n = h('input', { type: 'number', min: 0, max: 999, value: 1 }); modal({ title: 'Welche GTA-Frisur ersetzen?', body: h('div', h('div.field', h('label', 'Nummer der Frisur im Basisspiel'), n), h('p.muted.small', 'Die Nummern sind dieselben wie in der Liste „Frisur aus GTA wählen“.')), buttons: [{ label: 'Abbrechen' }, { label: 'Ersetzen', primary: true, onClick: async () => { await settle(); const r = await call('clothing:toReplace', { id: x.id, index: Number(n.value) }); if (!r) return true; after(r, r.moved[0]); return false; } }] }); }
  function sideFaceGame(it) {
    const name = h('input', { type: 'text', value: it.label, maxlength: 40, oninput: () => { before('face', 'name'); it.label = name.value.trim() || 'Eintrag'; changed(); renderTree(); renderHead(); } }), can = !!FACE[it.kind], what = KINDS[it.kind][0];
    return [h('h3', 'Name'), h('div.field', name), h('h3', 'Art'), can ? h('label.check', h('input', { type: 'radio', name: 'hsface', checked: !!it.replace || null, onchange: () => slotDialog(it) }), h('span', 'GTA-Original ersetzen ', h('span.muted.small', it.replace ? `– ${what} ${it.slot ?? ''}` : '– empfohlen: Haarfarbe und Friseur funktionieren sofort'))) : null, can && it.replace ? h('button.btn.small', { onclick: () => slotDialog(it) }, 'Anderes Original wählen') : null,
      can ? h('label.check', h('input', { type: 'radio', name: 'hsface', checked: !it.replace || null, onchange: () => { before('face'); delete it.replace; delete it.slot; changed(); paint(); renderHead(); renderSide(); } }), h('span', 'Neu ', h('span.muted.small', '– wird wie ein Tattoo ins Gesicht gesetzt'))) : h('p.muted.small', 'Haaransätze kommen als neue Einträge ins Spiel und werden wie ein Tattoo auf den Kopf gesetzt.'),
      !it.replace ? h('div', h('h3', 'Einstellungen'), check('Haarfarbe des Spielers benutzen', it.tint, (v) => { before('face'); it.tint = v; changed(); paint(); renderSide(); }), h('p.muted.small', it.tint ? 'Das Bild wird als Maske gespeichert, die das Spiel einfärben soll. Bitte im Spiel prüfen, ob dein Script das mitmacht.' : `Fest eingefärbt mit Farbe ${it.c1 ?? S.c1}.`), check('Bei Männern', it.men, (v) => { before('face'); it.men = v; changed(); }), check('Bei Frauen', it.women, (v) => { before('face'); it.women = v; changed(); })) : null,
      h('div.notice.info', { style: { marginTop: '12px' } }, it.replace ? 'Das Original sieht dann bei allen Spielern so aus, auch bei Männern und Frauen gleich.' : 'Neue Einträge muss dein Script kennen. Beim Export bekommst du fertige Listen dafür.')];
  }
  async function slotDialog(it) { const list = await templates(it.kind); if (!list) return; const m = modal({ title: `Welches Original soll „${it.label}“ ersetzen?`, wide: true, onClose: renderSide, body: grid(list, it.kind, (t) => { if (S.faces.some((x) => x !== it && x.replace === t.txd.toLowerCase())) { toast('Dieses Original ersetzt schon ein anderer Eintrag.', 'warn'); return; } before('face'); it.replace = t.txd.toLowerCase(); it.slot = t.slot; it.space = 'face'; changed(); paint(); renderHead(); m.close(); }), buttons: [{ label: 'Abbrechen' }] }); }
  async function remove() {
    const x = hair(), it = face(); if (it) { before('face'); S.faces = S.faces.filter((y) => y !== it); toast(`„${it.label}“ gelöscht. Mit Strg+Z holst du es zurück.`); } else if (x) { if (!await UI.confirm('Frisur löschen?', `${hairName(x)} aus dem Paket entfernen?`, 'Löschen', { danger: true })) return; S.mesh = null; await chain; const r = await call('clothing:delete', { id: x.id }); if (!r) return; S.model = r.model || r; } else return; S.sel = null; if (count()) { changed(); } else S.dirty = false; await renderAll();
  }

  // ================================================================ Export

  async function bakeAll() {
    for (const it of S.faces) { let c = it.raw ? colored(it, await maskOf(it), 'farbe') : colored(it, await maskOf(it), it.replace || it.tint ? 'maske' : 'farbe'); if (!it.replace && it.space === 'face') c = await K.faceToHead(c, 'm'); let o = c; if (it.replace) { o = D.canvas(512); const g = o.getContext('2d'); g.imageSmoothingQuality = 'high'; g.drawImage(c, 0, 0, 512, 512); } const b = await new Promise((r) => o.toBlob(r, 'image/png')); if (!await call('skin:bake', { id: it.id, data: new Uint8Array(await b.arrayBuffer()) })) return false; }
    return true;
  }
  async function exportDialog() {
    if (!S.on || !count()) return; const empty = S.faces.find((x) => !x.file); if (empty) { toast(`„${empty.label}“ ist noch leer. Male etwas oder lösche den Eintrag.`, 'warn', 7000); pick('face', empty.id); return; } if (hairs().some((x) => x.gender === '?')) { toast('Bei einer Frisur ist nicht klar, ob sie für Männer oder Frauen ist. Bitte unter „Im Spiel“ festlegen.', 'warn', 8000); pick('hair', hairs().find((x) => x.gender === '?').id); return; }
    const settings = await call('settings:get'), orig = await Sftp.originalName(), nameIn = h('input', { type: 'text', value: orig || S.coll.replace(/_overlays$/, '') }), dirIn = h('input', { type: 'text', value: (settings && (settings.lastResourceDir || settings.lastExportDir)) || '', placeholder: 'Bitte Ordner wählen …' }), testCmd = h('input', { type: 'checkbox', checked: true });
    const localField = h('div.field', h('label', 'Zielordner'), h('div.input-row', dirIn, h('button.btn', { onclick: async () => { const r = await call('dialog:open', { kind: 'outdir' }); if (r && r[0]) dirIn.value = r[0]; } }, 'Durchsuchen'))), target = Sftp.targetField(localField, dirIn);
    modal({ title: 'Haare als FiveM-Resource exportieren', body: h('div', h('p.muted', 'Erstellt eine fertige Resource mit allen Frisuren, Bärten, Augenbrauen und Haaransätzen.'), Sftp.keepNotice(orig), h('div.field', h('label', 'Name der Resource'), nameIn), target.el, localField, h('label.check', testCmd, ' Test-Befehle einbauen (', h('code', '/frisur'), ', ', h('code', '/bart'), ', ', h('code', '/haarfarbe'), ')')),
      buttons: [{ label: 'Abbrechen' }, { label: '📦 Exportieren', primary: true, onClick: async () => {
        const resourceName = nameIn.value.trim(), r = await Sftp.runExport(target.get(), resourceName, async (outDir) => { UI.busy('Haare werden gezeichnet …'); try { if (!await bakeAll()) return null; await settle(); } finally { UI.done(); } return call('skin:export', { outDir, resourceName, testCommand: testCmd.checked }, { busyText: 'Resource wird erstellt …' }); }); if (!r) return true; S.dirty = false; updateStatus();
        modal({ title: '✓ Export fertig', body: h('div', Sftp.resultPath(r), h('p', [r.hairs ? `${r.hairs} Frisuren` : '', r.replaced ? `${r.replaced} ersetzte Bärte/Augenbrauen` : '', r.addons ? `${r.addons} neue Gesichtshaare` : ''].filter(Boolean).join(' · ')), r.warnings.length ? h('div.notice.warn', h('ul', r.warnings.map((w) => h('li', w)))) : null, h('div.notice.info', r.remote ? 'server.cfg: ' : 'Ordner nach „resources“ kopieren → server.cfg: ', h('code', `ensure ${base(r.folder)}`)), testCmd.checked ? h('p.muted.small', 'Zum Testen im Spiel /frisur, /bart oder /haarfarbe eingeben.') : null), buttons: Sftp.resultButtons(r) }); return false;
      } }] });
  }

  return { init, show, open, get dirty() { return S.dirty; }, _state: S, _face: addFace, _templates: templates, _tab: (t) => { S.tab = t; renderSide(); }, _bake: bakeAll, _settle: settle, _pick: pick, _pen: PEN, _cut: CUT, _gta: gtaHair, _start: start, _render: renderAll, _undo: undo, _hist: hist, _hairs: hairs, _par: (p) => { before('mesh'); Object.assign(S.mesh.par, p); S.mesh.changed = true; apply(); changed(); renderSide(); }, _below: cutBelow, _head: headBox };
})();
