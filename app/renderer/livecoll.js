// Live-Editor – Kollision: Formen auf das Modell ziehen, automatisch anpassen, verschieben, drehen und in der Größe ändern.
//
// Ein Teil: { id, type, c, q, s, mat, shoot, stairs, src, mesh, auto }
//   c, q, s  Mitte, Drehung (Quaternion) und volle Maße – Achsen wie in three.js (y = oben), im Raum des Modells bzw. Interiors
//   src      Nummer des vorhandenen Teils in der Datei (−1 = neu); mesh = Schlüssel des Netzes; auto = aus dem Modell erzeugt
import * as THREE from './vendor/three/three.module.js';
import { TransformControls } from './vendor/three/TransformControls.js';

const { h, toast } = UI;
const V3 = (a) => new THREE.Vector3(a[0], a[1], a[2]);
const Q4 = (a) => new THREE.Quaternion(a[0], a[1], a[2], a[3]);
const arr = (v) => [v.x, v.y, v.z];
const qarr = (q) => [q.x, q.y, q.z, q.w];
const deg = (r) => (r * 180) / Math.PI, rad = (d) => (d * Math.PI) / 180;
const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
const UP = new THREE.Vector3(0, 1, 0);

/** Nummern aus der materials.dat des Spiels. Sie bestimmen Schritt- und Einschlaggeräusch und ob Kugeln durchgehen. */
export const MATERIALS = [
  ['Stein & Boden', [[1, 'Beton'], [4, 'Asphalt'], [11, 'Stein'], [13, 'Ziegel'], [14, 'Marmor'], [81, 'Fliesen / Keramik'], [101, 'Putz / Wand'], [82, 'Dachziegel']]],
  ['Holz', [[70, 'Holz'], [75, 'Holz, hohl (Tür, Schrank)'], [72, 'Holz, poliert'], [96, 'Laminat'], [73, 'Dielenboden']]],
  ['Metall', [[56, 'Metall'], [59, 'Metall, hohl'], [63, 'Wellblech'], [64, 'Gitter'], [65, 'Geländer'], [61, 'Maschendraht']]],
  ['Glas & Kunststoff', [[112, 'Glas (Kugeln gehen durch)'], [113, 'Panzerglas'], [86, 'Kunststoff'], [87, 'Kunststoff, hohl'], [93, 'Gummi']]],
  ['Weiches', [[97, 'Teppich'], [100, 'Stoff'], [109, 'Leder'], [106, 'Schaumstoff / Polster'], [104, 'Karton'], [105, 'Papier']]],
  ['Natur', [[43, 'Erde'], [47, 'Gras'], [18, 'Sand'], [31, 'Kies'], [9, 'Fels'], [54, 'Baumrinde'], [50, 'Gebüsch']]],
  ['Sonstiges', [[0, 'Standard']]],
];
const matName = (i) => { for (const [, l] of MATERIALS) for (const [n, t] of l) if (n === i) return t; return `Material Nr. ${i}`; };

const icon = (body) => `data:image/svg+xml;utf8,${encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 96 58"><g stroke="#ffb020" stroke-width="2" stroke-linejoin="round" stroke-linecap="round" fill="#ffb020" fill-opacity=".28">${body}</g></svg>`)}`;
const BOX = (x, y, w, t, d, e = d * 0.55) => `<path d="M${x} ${y}h${w}v${t}h${-w}z"/><path d="M${x} ${y}l${d} ${-e}h${w}l${-d} ${e}z"/><path d="M${x + w} ${y}l${d} ${-e}v${t}l${-d} ${e}z"/>`;
const CHAIR = '<path fill="none" d="M34 50V10M34 30h26v20M34 30l-6 6v18M60 30l-6 6v18M28 36h26"/>';
export const SHAPES = [
  { id: 'hull', name: 'Kasten ums Ganze', auto: true, tip: 'Ein Kasten genau um das ganze Teil – einfach und schnell', icon: icon(`${CHAIR}<path stroke-dasharray="4 4" d="M20 14h42v42H20zM20 14l10-10h42l-10 10M62 56l10-10V4"/>`) },
  { id: 'exact', name: 'Genaue Form', auto: true, tip: 'Die Kollision folgt der Form des Modells', icon: icon(`${CHAIR.replace('fill="none"', '')}<path fill="none" d="M34 10l26 20M34 30l26 20M60 30L34 50M34 10L60 50" stroke-width="1"/>`) },
  { id: 'box', name: 'Kasten', icon: icon(BOX(26, 22, 32, 30, 16)) },
  { id: 'cylinder', name: 'Zylinder', icon: icon('<path d="M32 13v32a16 7 0 0 0 32 0V13"/><ellipse cx="48" cy="13" rx="16" ry="7"/>') },
  { id: 'sphere', name: 'Kugel', icon: icon('<circle cx="48" cy="29" r="23"/><ellipse cx="48" cy="29" rx="23" ry="8" fill="none"/>') },
  { id: 'capsule', name: 'Kapsel', icon: icon('<rect x="35" y="4" width="26" height="50" rx="13"/><path fill="none" d="M35 17a13 5 0 0 0 26 0M35 41a13 5 0 0 0 26 0"/>') },
  { id: 'ramp', name: 'Rampe / Treppe', icon: icon('<path d="M14 50h46V18z"/><path d="M60 18l18-8v32l-18 8z"/><path d="M14 50l18-8 46-32-18 8z"/>') },
  { id: 'wall', name: 'Wand', icon: icon(BOX(20, 14, 48, 40, 6, 6)) },
  { id: 'floor', name: 'Boden', icon: icon(BOX(12, 38, 48, 7, 22, 20)) },
];
const LABEL = { box: 'Kasten', cylinder: 'Zylinder', sphere: 'Kugel', capsule: 'Kapsel', ramp: 'Rampe', mesh: 'Netz' };
const EMOJI = { box: '📦', cylinder: '🛢', sphere: '⚪', capsule: '💊', ramp: '📐', mesh: '🕸' };
const COLOR = { part: 0xffb020, shoot: 0x4aa3ff, sel: 0x3dbb84 };
const HOVER = 'hover';

/** Einheits-Rampe: hinten (−z) hoch, vorne (+z) flach. */
function rampGeometry() {
  const p = [[-0.5, -0.5, 0.5], [0.5, -0.5, 0.5], [0.5, -0.5, -0.5], [-0.5, -0.5, -0.5], [-0.5, 0.5, -0.5], [0.5, 0.5, -0.5]];
  return { pos: new Float32Array(p.flat()), idx: new Uint32Array([0, 2, 1, 0, 3, 2, 0, 1, 5, 0, 5, 4, 2, 3, 4, 2, 4, 5, 0, 4, 3, 1, 2, 5]) };
}
const RAMP = rampGeometry();

export class CollisionEditor {
  /**
   * engine: LiveEngine, core: Viewer3D.core(), scene: ganzes Interior statt eines Modells,
   * hooks: { doc() → { coll }, commit(), panel(), handles() }
   */
  constructor({ core, engine, stage, scene, hooks }) {
    Object.assign(this, { core, engine, stage, scene, hooks });
    this.meshes = new Map([['ramp', RAMP]]);
    this.objs = new Map();
    this.view = new THREE.Group(); this.view.matrixAutoUpdate = false; this.view.visible = false;
    this.geo = {
      box: new THREE.BoxGeometry(1, 1, 1), cylinder: new THREE.CylinderGeometry(0.5, 0.5, 1, 28), sphere: new THREE.SphereGeometry(0.5, 24, 16),
    };
    this.lines = { box: new THREE.EdgesGeometry(this.geo.box), cylinder: new THREE.EdgesGeometry(this.geo.cylinder, 30), sphere: new THREE.WireframeGeometry(new THREE.SphereGeometry(0.5, 12, 8)) };
    this.nextId = 1; this.sel = null; this.tool = 'size'; this.active = false; this.hover = null; this.base = '[]'; this.lastHit = null;
    this.proxy = new THREE.Object3D(); this.view.add(this.proxy);
    const tc = this.gizmo = new TransformControls(core.camera, core.renderer.domElement);
    tc.setSize(0.85);
    this.helper = tc.getHelper ? tc.getHelper() : tc;
    tc.addEventListener('change', () => core.invalidate());
    tc.addEventListener('dragging-changed', (e) => {
      core.controls.enabled = !e.value;
      if (e.value) this.gizmoUsed = true; else { hooks.commit(); hooks.panel(); }
    });
    tc.addEventListener('objectChange', () => {
      const p = this.part(); if (!p) return;
      p.c = arr(this.proxy.position); p.q = qarr(this.proxy.quaternion.normalize());
      this.sync(true); hooks.fields();
    });
  }

  // ---------------------------------------------------------------- Teile

  get parts() { const d = this.hooks.doc(); return d.coll || (d.coll = []); }
  part(id = this.sel) { return this.parts.find((p) => p.id === id) || null; }
  get changed() { return JSON.stringify(this.parts) !== this.base; }

  /** Antwort von collision:read übernehmen (GTA-Achsen → three). */
  setLoaded(r) {
    const f = r && r.mesh ? new Float32Array(r.mesh.buffer.slice(r.mesh.byteOffset, r.mesh.byteOffset + r.mesh.byteLength)) : new Float32Array(0);
    const stamp = this.nextId++;
    this.meshes.clear(); this.meshes.set('ramp', RAMP);   // alles wird frisch gelesen
    this.hooks.doc().coll = ((r && r.parts) || []).map((p, i) => {
      const o = { id: `k${this.nextId++}`, type: p.type, c: [p.center[0], p.center[2], -p.center[1]], q: [p.rot[0], p.rot[2], -p.rot[1], p.rot[3]], s: [p.size[0], p.size[2], p.size[1]], mat: p.material, shoot: p.shoot, stairs: p.stairs, src: p.src, old: true };
      if (p.type === 'mesh') {
        const pts = [];
        for (let k = p.offset * 9; k < (p.offset + p.triangles) * 9; k += 3) pts.push(f[k], f[k + 2], -f[k + 1]);
        const m = weld(pts, null, 1e-5);
        Object.assign(o, this.addMesh(`f${stamp}.${i}`, m));
      }
      return o;
    });
    this.orig = new Map(this.parts.map((p) => [p.id, JSON.parse(JSON.stringify(p))]));
    this.base = JSON.stringify(this.parts);
    this.sel = null; this.objs.clear(); this.setHidden(this.hideModel); this.sync();
  }

  /** Netz auf Einheitsgröße bringen und merken → { mesh, c, s } */
  addMesh(key, m) {
    const b = new THREE.Box3(), v = new THREE.Vector3();
    for (let i = 0; i < m.pos.length; i += 3) b.expandByPoint(v.set(m.pos[i], m.pos[i + 1], m.pos[i + 2]));
    const c = b.getCenter(new THREE.Vector3()), s = b.getSize(new THREE.Vector3()).max(new THREE.Vector3(1e-4, 1e-4, 1e-4));
    const pos = new Float32Array(m.pos.length);
    for (let i = 0; i < pos.length; i += 3) { pos[i] = (m.pos[i] - c.x) / s.x; pos[i + 1] = (m.pos[i + 1] - c.y) / s.y; pos[i + 2] = (m.pos[i + 2] - c.z) / s.z; }
    this.meshes.set(key, { pos, idx: m.idx });
    return { mesh: key, c: arr(c), s: arr(s) };
  }
  meshOf(p) { return p.type === 'ramp' ? RAMP : this.meshes.get(p.mesh); }

  /** Teile für das Backend (GTA-Achsen). Unveränderte bleiben über ihre Nummer erhalten. */
  output() {
    return this.parts.map((p) => {
      const o = p.src >= 0 ? this.orig.get(p.id) : null;
      if (o && ['c', 'q', 's'].every((k) => JSON.stringify(o[k]) === JSON.stringify(p[k]))) {
        return { type: p.type, src: p.src, material: p.mat !== o.mat ? p.mat : null, shoot: p.shoot !== o.shoot ? !!p.shoot : null, stairs: p.stairs !== o.stairs ? !!p.stairs : null };
      }
      const out = { type: p.type, src: -1, material: Math.max(0, p.mat), shoot: !!p.shoot, stairs: !!p.stairs, center: [p.c[0], -p.c[2], p.c[1]], rot: [p.q[0], -p.q[2], p.q[1], p.q[3]], size: [p.s[0], p.s[2], p.s[1]] };
      const m = p.type === 'ramp' || p.type === 'mesh' ? this.meshOf(p) : null;
      if (m) {
        const q = Q4(p.q), c = V3(p.c), v = new THREE.Vector3(), pos = new Float32Array(m.pos.length);
        for (let i = 0; i < pos.length; i += 3) {
          v.set(m.pos[i] * p.s[0], m.pos[i + 1] * p.s[1], m.pos[i + 2] * p.s[2]).applyQuaternion(q).add(c);
          pos[i] = v.x; pos[i + 1] = -v.z; pos[i + 2] = v.y;
        }
        Object.assign(out, { type: 'mesh', points: pos.length / 3, triangles: m.idx.length / 3, pos, idx: m.idx });
      }
      return out;
    });
  }

  // ---------------------------------------------------------------- Anzeige

  setActive(on) {
    this.active = on; this.view.visible = on;
    const { scene } = this.core;
    if (on) { scene.add(this.view, this.helper); } else { this.gizmo.detach(); scene.remove(this.view, this.helper); }
    this.setHidden(this.hideModel);
    this.sync();
  }
  setHidden(v) { this.hideModel = v; const r = this.engine.root; if (r) r.visible = !(v && this.active); this.core.invalidate(); }
  setTool(t) { this.tool = t; this.sync(); this.hooks.panel(); this.hooks.handles(); }

  geometry(p) {
    if (p.type === 'capsule') {
      const r = p.s[0] / 2, l = Math.max(1e-4, p.s[1] - 2 * r), key = `${r.toFixed(4)}|${l.toFixed(4)}`;
      return { key, own: true, make: () => { const g = new THREE.CapsuleGeometry(r, l, 6, 20); return [g, new THREE.WireframeGeometry(new THREE.CapsuleGeometry(r, l, 3, 10))]; }, scale: [1, 1, 1] };
    }
    if (p.type === 'mesh' || p.type === 'ramp') {
      const key = p.type === 'ramp' ? 'ramp' : p.mesh;
      return {
        key, own: true, scale: p.s, make: () => {
          const m = this.meshOf(p), g = new THREE.BufferGeometry();
          g.setAttribute('position', new THREE.BufferAttribute(m.pos, 3)); g.setIndex(new THREE.BufferAttribute(m.idx, 1));
          return [g, p.type === 'ramp' ? new THREE.EdgesGeometry(g) : m.idx.length < 60000 ? new THREE.WireframeGeometry(g) : new THREE.EdgesGeometry(g, 25)];
        },
      };
    }
    return { key: p.type, own: false, make: () => [this.geo[p.type], this.lines[p.type]], scale: p.s };
  }

  /** Anzeige an das Dokument angleichen. light = nur Lage und Größe haben sich geändert (Gizmo wird gerade gezogen). */
  sync(light) {
    if (this.engine.root) this.view.matrix.copy(this.engine.root.matrixWorld);
    this.view.matrixWorldNeedsUpdate = true;
    if (!this.part()) this.sel = null;
    const list = this.active ? [...this.parts, ...(this.hover ? [{ ...this.hover, id: HOVER }] : [])] : [];
    const have = new Map(this.view.children.filter((o) => o.userData.part).map((o) => [o.userData.part, o]));
    for (const p of list) {
      const g = this.geometry(p);
      let o = have.get(p.id);
      have.delete(p.id);
      if (!o || o.userData.key !== g.key) {
        if (o) this.drop(o);
        const [geo, line] = g.make();
        o = new THREE.Mesh(geo, new THREE.MeshBasicMaterial({ transparent: true, depthWrite: false, side: THREE.DoubleSide, polygonOffset: true, polygonOffsetFactor: -1, polygonOffsetUnits: -1 }));
        o.add(new THREE.LineSegments(line, new THREE.LineBasicMaterial({ transparent: true })));
        o.userData = { part: p.id, key: g.key, own: g.own }; o.renderOrder = 20;
        this.view.add(o);
      }
      o.position.fromArray(p.c); o.quaternion.fromArray(p.q); o.scale.fromArray(g.scale);
      const on = p.id === this.sel || p.id === HOVER, col = on ? COLOR.sel : p.shoot ? COLOR.shoot : COLOR.part;
      o.material.color.setHex(col); o.material.opacity = on ? 0.32 : 0.16;
      o.children[0].material.color.setHex(col); o.children[0].material.opacity = on ? 1 : 0.6; o.children[0].renderOrder = 21;
    }
    for (const o of have.values()) this.drop(o);
    if (!light) {
      const p = this.part(), want = this.active && p && this.tool !== 'size' && !this.hover;
      if (p) { this.proxy.position.fromArray(p.c); this.proxy.quaternion.fromArray(p.q); }
      if (want) { this.gizmo.attach(this.proxy); this.gizmo.setMode(this.tool === 'turn' ? 'rotate' : 'translate'); this.gizmo.setSpace(this.tool === 'turn' ? 'local' : 'world'); } else if (this.gizmo.object) this.gizmo.detach();
    }
    this.core.invalidate();
  }
  drop(o) {
    if (o.userData.own) { o.geometry.dispose(); o.children[0].geometry.dispose(); }
    o.material.dispose(); o.children[0].material.dispose(); this.view.remove(o);
  }

  // ---------------------------------------------------------------- Modell verstehen

  /** Das Objekt unter dem Zeiger: im Prop das ganze Modell, im Interior das angeklickte Teil. */
  object(prim) {
    const root = (prim && prim.obj) || this.engine.root, key = prim && prim.obj ? prim.obj.userData.entityId : 'model';
    if (this.objs.has(key)) return this.objs.get(key);
    const toRoot = this.engine.mainInv.clone().multiply(root.matrixWorld);   // Objekt → Modell- bzw. Interior-Raum
    const pos = new THREE.Vector3(), q = new THREE.Quaternion(), sc = new THREE.Vector3();
    toRoot.decompose(pos, q, sc);
    // Achsen des Objekts, aber echte Meter: Skalierung steckt in den Punkten
    const frame = new THREE.Matrix4().compose(pos, q, new THREE.Vector3(1, 1, 1)), inv = frame.clone().invert();
    const prims = this.engine.prims.filter((p) => (p.obj || this.engine.root) === root && p.isMain && !p.child && !p.gta.decal);
    const o = { key, frame, q, prims: prims.map((p) => ({ p, m: inv.clone().multiply(p.toMain) })), box: new THREE.Box3() };
    const v = new THREE.Vector3();
    for (const { p, m } of o.prims) { const a = p.geo.attributes.position; for (let i = 0; i < a.count; i++) o.box.expandByPoint(v.fromBufferAttribute(a, i).applyMatrix4(m)); }
    o.size = o.box.isEmpty() ? 1 : o.box.getSize(new THREE.Vector3()).length();
    this.objs.set(key, o);
    return o;
  }

  /** Zusammenhängende Stücke (z. B. ein Tischbein): Nummer je Punkt und Kasten je Stück. */
  islands(o) {
    if (o.isl) return o.isl;
    const cell = Math.max(1e-4, o.size * 2e-5), ids = new Map(), parent = [], v = new THREE.Vector3(), of = new Map(), at = [];
    const find = (i) => { while (parent[i] !== i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; };
    for (const { p, m } of o.prims) {
      const a = p.geo.attributes.position, idx = p.geo.index, map = new Int32Array(a.count);
      for (let i = 0; i < a.count; i++) {
        v.fromBufferAttribute(a, i).applyMatrix4(m);
        const k = `${Math.round(v.x / cell)},${Math.round(v.y / cell)},${Math.round(v.z / cell)}`;
        let n = ids.get(k);
        if (n === undefined) { n = parent.length; ids.set(k, n); parent.push(n); at.push(v.x, v.y, v.z); }
        map[i] = n;
      }
      const n = idx ? idx.count : a.count, g = (i) => map[idx ? idx.getX(i) : i];
      for (let i = 0; i + 2 < n; i += 3) { const x = find(g(i)); parent[find(g(i + 1))] = x; parent[find(g(i + 2))] = x; }
      of.set(p, map);
    }
    const boxes = new Map();
    for (let i = 0; i < parent.length; i++) { const r = find(i); if (!boxes.has(r)) boxes.set(r, new THREE.Box3()); boxes.get(r).expandByPoint(v.set(at[i * 3], at[i * 3 + 1], at[i * 3 + 2])); }
    o.isl = { of, find, boxes };
    return o.isl;
  }
  /** Kasten des Stücks an dieser Stelle, wenn es weder winzig noch das ganze Objekt ist. */
  islandBox(hit) {
    const o = this.object(hit.prim), isl = this.islands(o), map = isl.of.get(hit.prim);
    if (!map || !hit.face) return null;
    const b = isl.boxes.get(isl.find(map[hit.face.a])), d = b ? b.getSize(new THREE.Vector3()).length() : 0;
    return b && d > o.size * 0.04 ? { box: b, o, whole: d > o.size * 0.97 } : null;
  }

  /** Vereinfachtes Netz des Objekts. detail 1 … 10 (10 = Original). */
  exactMesh(o, detail) {
    const key = `a${o.key}~${detail}`;
    if (!this.meshes.has(key)) {
      const pts = [], idx = [], v = new THREE.Vector3();
      for (const { p, m } of o.prims) {
        const a = p.geo.attributes.position, ix = p.geo.index, base = pts.length / 3;
        for (let i = 0; i < a.count; i++) { v.fromBufferAttribute(a, i).applyMatrix4(m); pts.push(v.x, v.y, v.z); }
        const n = ix ? ix.count : a.count;
        for (let i = 0; i + 2 < n; i += 3) idx.push(base + (ix ? ix.getX(i) : i), base + (ix ? ix.getX(i + 1) : i + 1), base + (ix ? ix.getX(i + 2) : i + 2));
      }
      let m = weld(pts, idx, Math.max(2e-4, o.size * 2e-5));
      if (detail < 10) m = cluster(m, o.size / [10, 15, 22, 32, 47, 70, 105, 160, 250][detail - 1]);
      if (!m.idx.length) return null;
      this.meshes.set(key, { raw: this.addMesh(key, m), ...this.meshes.get(key) });
    }
    const got = this.meshes.get(key);
    return { ...got.raw, triangles: got.idx.length / 3 };
  }
  fromObject(o, c, s, extra) { return { c: arr(V3(c).applyMatrix4(o.frame)), q: qarr(o.q), s: [...s], ...extra }; }

  // ---------------------------------------------------------------- Einfügen

  static get material() { try { return Number(localStorage.getItem('live.kollision.material')) || 1; } catch { return 1; } }
  static set material(v) { try { localStorage.setItem('live.kollision.material', v); } catch { /* egal */ } }

  /** Neues Teil an dieser Stelle. free = nicht an ein Stück des Modells anpassen. */
  create(id, hit, free) {
    const p = { id: '', type: id, c: null, q: [0, 0, 0, 1], s: null, mat: CollisionEditor.material, shoot: false, stairs: false, src: -1 };
    if (id === 'hull' || id === 'exact') {
      const o = this.object(hit && hit.prim);
      if (o.box.isEmpty()) return null;
      if (id === 'hull') return { ...p, type: 'box', ...this.fromObject(o, arr(o.box.getCenter(new THREE.Vector3())), arr(o.box.getSize(new THREE.Vector3()).max(new THREE.Vector3(0.01, 0.01, 0.01)))) };
      let d = 10, m = this.exactMesh(o, d);
      while (m && m.triangles > 2500 && d > 1) m = this.exactMesh(o, --d) || m;
      if (!m) return null;
      return { ...p, type: 'mesh', mesh: m.mesh, auto: { obj: o.key, detail: d }, ...this.fromObject(o, m.c, m.s) };
    }
    if (!hit) return null;
    const isl = !free && ['box', 'cylinder', 'sphere', 'capsule'].includes(id) ? this.islandBox(hit) : null;
    if (isl && !isl.whole) return { ...p, ...this.fit(id, isl) };
    // freie Größe: passend zu Ansicht und Modell, auf der Oberfläche stehend
    const e = this.engine, room = !!this.scene, k = Math.min(e.viewHeight(hit.distance) * 0.25, room ? 1.5 : e.size * 0.4), n = hit.normal, t = room ? 0.1 : clamp(e.size * 0.02, 0.01, 0.1);
    const size = { box: [k, k, k], cylinder: [k * 0.6, k, k * 0.6], sphere: [k, k, k], capsule: [k * 0.5, k * 1.2, k * 0.5], ramp: room ? [1.2, 1, 2] : [k, k * 0.6, k * 1.2], wall: room ? [2, 2.5, t] : [e.size * 0.5, e.size * 0.4, t], floor: room ? [2, t, 2] : [e.size * 0.5, t, e.size * 0.5] }[id];
    const flat = new THREE.Vector3(n.x, 0, n.z), cam = this.core.camera.position.clone().applyMatrix4(e.mainInv).sub(hit.point).setY(0);
    const yaw = flat.length() > 0.5 && id === 'wall' ? Math.atan2(flat.x, flat.z) : Math.round(Math.atan2(cam.x, cam.z) / (Math.PI / 2)) * (Math.PI / 2);
    const q = new THREE.Quaternion().setFromAxisAngle(UP, yaw), c = hit.point.clone();
    // Abstand, damit das Teil auf bzw. an der Fläche liegt
    const local = n.clone().applyQuaternion(q.clone().invert()), reach = (Math.abs(local.x) * size[0] + Math.abs(local.y) * size[1] + Math.abs(local.z) * size[2]) / 2;
    c.addScaledVector(n, id === 'floor' && n.y > 0.7 ? -reach : reach);
    return { ...p, type: id === 'wall' || id === 'floor' ? 'box' : id, c: arr(c), q: qarr(q), s: size, stairs: id === 'ramp' };
  }

  /** Form passend um ein Stück des Modells legen. */
  fit(type, { box, o }) {
    const c = arr(box.getCenter(new THREE.Vector3())), d = arr(box.getSize(new THREE.Vector3())).map((x) => Math.max(x, 0.005));
    if (type === 'sphere') { const m = Math.max(...d); return { type, ...this.fromObject(o, c, [m, m, m]) }; }
    if (type === 'cylinder' || type === 'capsule') {
      // die Achse, neben der die beiden anderen Maße am ähnlichsten sind; bei Gleichstand die längste
      const score = (i) => { const [a, b] = [d[(i + 1) % 3], d[(i + 2) % 3]]; return Math.abs(a - b) / Math.max(a, b) - (d[i] / Math.max(...d)) * 0.35; };
      const ax = [0, 1, 2].sort((a, b) => score(a) - score(b))[0], w = Math.max(d[(ax + 1) % 3], d[(ax + 2) % 3]);
      const turn = ax === 1 ? new THREE.Quaternion() : new THREE.Quaternion().setFromUnitVectors(UP, ax === 0 ? new THREE.Vector3(1, 0, 0) : new THREE.Vector3(0, 0, 1));
      const r = this.fromObject(o, c, [w, Math.max(d[ax], type === 'capsule' ? w : 0), w]);
      return { type, ...r, q: qarr(o.q.clone().multiply(turn)) };
    }
    return { type, ...this.fromObject(o, c, d) };
  }

  add(p) {
    if (!p) return null;
    const n = { ...JSON.parse(JSON.stringify(p)), id: `k${this.nextId++}` };
    this.parts.push(n); this.sel = n.id; this.hover = null; this.tool = 'size';
    this.done();
    return n;
  }
  done() { this.sync(); this.hooks.commit(); this.hooks.panel(); this.hooks.handles(); }
  remove(p) { this.hooks.doc().coll = this.parts.filter((x) => x !== p); if (this.sel === p.id) this.sel = null; this.done(); }
  clear() { this.hooks.doc().coll = []; this.sel = null; this.done(); }
  copy(p, mirror) {
    const n = { ...JSON.parse(JSON.stringify(p)), src: -1, old: false };
    if (mirror) {
      const mid = this.engine.box.getCenter(new THREE.Vector3()).applyMatrix4(this.engine.mainInv).x;
      n.c[0] = 2 * mid - n.c[0]; n.q = [n.q[0], -n.q[1], -n.q[2], n.q[3]];
    } else { const r = new THREE.Vector3(1, 0, 0).applyQuaternion(this.core.camera.quaternion).setY(0).normalize(); n.c = arr(V3(n.c).addScaledVector(r, Math.min(...p.s) * 0.6 + 0.02)); }
    const tool = this.tool, made = this.add(n);
    if (tool !== 'size') this.setTool(tool);
    return made;
  }
  /** Das Stück des Modells suchen, das diesem Teil am nächsten liegt, und das Teil daran anpassen. */
  snap(p) {
    const c = V3(p.c), half = Math.hypot(...p.s) / 2;
    const near = this.scene ? [...new Set(this.engine.prims.filter((x) => x.sphere.center.distanceTo(c) < x.sphere.radius + half).map((x) => x.obj))].map((o) => this.object(this.engine.prims.find((x) => x.obj === o))) : [this.object(null)];
    let best = null;
    for (const o of near) {
      const at = c.clone().applyMatrix4(o.frame.clone().invert());
      for (const box of this.islands(o).boxes.values()) {
        const d = box.getSize(new THREE.Vector3()).length();
        if (d < o.size * 0.04) continue;
        const cost = box.getCenter(new THREE.Vector3()).distanceTo(at) + Math.abs(d - half * 2) * 0.5;
        if (!best || cost < best.cost) best = { cost, box, o };
      }
    }
    if (!best) { toast('Hier ist kein passendes Stück des Modells.', 'info'); return; }
    if (p.type === 'ramp' || p.type === 'mesh') Object.assign(p, this.fromObject(best.o, arr(best.box.getCenter(new THREE.Vector3())), arr(best.box.getSize(new THREE.Vector3())).map((x) => Math.max(x, 0.005))));
    else Object.assign(p, this.fit(p.type, best));
    this.done();
  }

  // ---------------------------------------------------------------- Maus

  ray(e) { const r = new THREE.Raycaster(); r.setFromCamera(this.engine.ndc(e.clientX, e.clientY), this.core.camera); r.ray.applyMatrix4(this.engine.mainInv); return r.ray; }
  hits(e) {
    this.view.updateMatrixWorld(true);
    const r = new THREE.Raycaster(); r.setFromCamera(this.engine.ndc(e.clientX, e.clientY), this.core.camera);
    const list = r.intersectObjects(this.view.children.filter((o) => o.userData.part && o.userData.part !== HOVER), false).map((x) => x.object.userData.part);
    return [...new Set(list)];
  }

  /** Griffe: Mitte (verschieben) und die Seiten (Größe). */
  grips() {
    const p = this.part();
    if (!this.active || !p || this.tool !== 'size' || this.hover || !this.engine.root) return [];
    const c = V3(p.c), q = Q4(p.q), cam = this.core.camera.position.clone().applyMatrix4(this.engine.mainInv), out = [];
    const mid = this.engine.screen(c);
    if (mid.behind) return [];
    const round = p.type === 'cylinder' || p.type === 'capsule', dirs = p.type === 'sphere' ? [[0, 1]] : round ? [[0, 1], [1, 1], [1, -1]] : [[0, 1], [0, -1], [1, 1], [1, -1], [2, 1], [2, -1]];
    for (const [ax, sg] of dirs) {
      let d = new THREE.Vector3().setComponent(ax, sg).applyQuaternion(q);
      if (ax === 0 && (round || p.type === 'sphere')) {   // Rundes: Griff immer seitlich im Bild
        const axis = round ? UP.clone().applyQuaternion(q) : null, view = cam.clone().sub(c).normalize();
        d = axis ? axis.clone().cross(view) : new THREE.Vector3(1, 0, 0).applyQuaternion(this.core.camera.quaternion);
        if (d.lengthSq() < 1e-4) d.set(1, 0, 0).applyQuaternion(q);
        d.normalize();
      }
      const at = c.clone().addScaledVector(d, p.s[ax] / 2), s = this.engine.screen(at);
      if (s.behind || Math.abs(d.dot(cam.clone().sub(at).normalize())) > 0.985) continue;
      // sehr flache Teile: Griffe nicht unter dem Kreuz in der Mitte verstecken
      const dx = s.x - mid.x, dy = s.y - mid.y, len = Math.hypot(dx, dy);
      if (len < 24 && len > 0.2) { s.x = mid.x + (dx / len) * 24; s.y = mid.y + (dy / len) * 24; }
      out.push({ ax, sg, d, s, sym: ax === 0 && (round || p.type === 'sphere') });
    }
    return [{ ax: -1, s: mid }, ...out];
  }

  down(e) {
    const g = e.target.dataset && e.target.dataset.g, p = this.part();
    this.gizmoUsed = false;
    if (this.gizmo.object && this.gizmo.axis) { this.grab = { kind: 'gizmo' }; return false; }
    if (g === undefined || !p) { this.grab = { kind: 'cam', x: e.clientX, y: e.clientY }; return false; }
    const grip = this.grips().find((x) => String(x.ax === -1 ? 'c' : `${x.ax}${x.sg > 0 ? '+' : '-'}`) === g);
    if (!grip) return false;
    const ray = this.ray(e), c = V3(p.c);
    if (grip.ax === -1) {
      // Verschieben in der Ebene, die am ehesten zum Blick zeigt (vorne: hoch/seitlich, von oben: auf dem Boden)
      const d = this.core.camera.getWorldDirection(new THREE.Vector3()).transformDirection(this.engine.mainInv), a = arr(d).map(Math.abs), k = a.indexOf(Math.max(...a));
      const plane = new THREE.Plane().setFromNormalAndCoplanarPoint(new THREE.Vector3().setComponent(k, 1), c), at = ray.intersectPlane(plane, new THREE.Vector3());
      if (!at) return false;
      this.grab = { kind: 'move', plane, off: c.clone().sub(at), c, free: [0, 1, 2].filter((i) => i !== k) };
    } else this.grab = { kind: 'size', ...grip, c, size: [...p.s], t0: along(ray, c, grip.d), q: Q4(p.q) };
    return true;
  }
  move(e) {
    const g = this.grab, p = this.part();
    if (this.gizmo.object) { this.gizmo.setTranslationSnap(e.shiftKey ? 0.05 : null); this.gizmo.setRotationSnap(e.shiftKey ? Math.PI / 12 : null); }
    if (!g || !p || (g.kind !== 'move' && g.kind !== 'size')) return false;
    const ray = this.ray(e), snap = (x) => (e.shiftKey ? Math.round(x / 0.05) * 0.05 : x);
    if (g.kind === 'move') {
      const at = ray.intersectPlane(g.plane, new THREE.Vector3());
      if (!at || at.distanceTo(g.c) > this.engine.size * 6 + 20) return true;
      at.add(g.off);
      for (const i of g.free) p.c[i] = snap(at.getComponent(i));
    } else {
      const t = along(ray, g.c, g.d) - g.t0, min = 0.005, max = this.engine.size * 6 + 20;
      if (g.sym) {
        const w = clamp(snap(g.size[0] + 2 * t), min, max);
        p.s = p.type === 'sphere' ? [w, w, w] : [w, p.type === 'capsule' ? Math.max(g.size[1], w) : g.size[1], w];
      } else {
        const lo = p.type === 'capsule' ? p.s[0] : min, w = clamp(snap(g.size[g.ax] + t), lo, max);
        p.s = [...g.size]; p.s[g.ax] = w;
        p.c = arr(g.c.clone().addScaledVector(g.d, (w - g.size[g.ax]) / 2));   // die gegenüberliegende Seite bleibt stehen
      }
    }
    this.sync(); this.hooks.fields(); this.hooks.handles();
    return true;
  }
  up(e) {
    const g = this.grab; this.grab = null;
    if (!g || g.kind === 'gizmo' || this.gizmoUsed) return false;
    if (g.kind === 'cam') {
      if (Math.abs(e.clientX - g.x) + Math.abs(e.clientY - g.y) > 4) return false;
      const list = this.hits(e), i = list.indexOf(this.sel);
      const next = !list.length ? null : i < 0 ? list[0] : list[(i + 1) % list.length];   // nochmal klicken = das Teil dahinter
      if (next !== this.sel) { this.sel = next; this.sync(); this.hooks.panel(); this.hooks.handles(); }
      return false;
    }
    this.hooks.commit(); this.hooks.panel();
    return true;
  }

  key(e) {
    const p = this.part(), k = e.key.toLowerCase(), ctrl = e.ctrlKey || e.metaKey;
    if (!ctrl && ['1', '2', '3'].includes(k)) { this.setTool(['size', 'move', 'turn'][Number(k) - 1]); return true; }
    if (!p) return false;
    if (ctrl && k === 'd') { this.copy(p); return true; }
    if (e.key === 'Delete' || e.key === 'Backspace') { this.remove(p); return true; }
    if (e.key === 'Escape') { this.sel = null; this.sync(); this.hooks.panel(); this.hooks.handles(); return true; }
    const dir = { ArrowLeft: [-1, 0, 0], ArrowRight: [1, 0, 0], ArrowUp: [0, 0, -1], ArrowDown: [0, 0, 1], PageUp: [0, 1, 0], PageDown: [0, -1, 0] }[e.key];
    if (!dir || ctrl) return false;
    // Pfeile bewegen auf dem Boden, aus Sicht der Kamera
    const back = new THREE.Vector3(0, 0, 1).applyQuaternion(this.core.camera.quaternion).setY(0), yaw = Math.round(Math.atan2(back.x, back.z) / (Math.PI / 2)) * (Math.PI / 2);
    p.c = arr(V3(p.c).addScaledVector(V3(dir).applyAxisAngle(UP, yaw), e.shiftKey ? 0.1 : 0.01));
    this.sync(); this.hooks.fields(); this.hooks.handles();
    clearTimeout(this.timer); this.timer = setTimeout(() => this.hooks.commit(), 400);
    return true;
  }

  // ---------------------------------------------------------------- Bedienfeld

  /** Zahlenfeld (Meter bzw. Grad). */
  number(label, title, get, set, step) {
    const n = h('input.num', { type: 'number', step, title }), show = () => { if (document.activeElement !== n) n.value = Number(get().toFixed(step === 1 ? 1 : 3)); };
    n.addEventListener('input', () => { const v = Number(n.value.replace(',', '.')); if (!Number.isFinite(v) || n.value === '') return; set(v); this.sync(); this.hooks.fields(n); this.hooks.handles(); });
    n.addEventListener('change', () => { this.hooks.commit(); this.hooks.fields(); });
    this.hooks.field(show); show();
    return h('label', label, n);
  }
  angles(p) {   // GTA-Achsen, wie überall im Tool
    const e = new THREE.Euler().setFromQuaternion(new THREE.Quaternion(p.q[0], -p.q[2], p.q[1], p.q[3]), 'ZYX');
    return [deg(e.x), deg(e.y), deg(e.z)];
  }
  setAngle(p, i, v) { const a = this.angles(p); a[i] = v; const q = new THREE.Quaternion().setFromEuler(new THREE.Euler(rad(a[0]), rad(a[1]), rad(a[2]), 'ZYX')); p.q = [q.x, q.z, -q.y, q.w]; }

  label(p) { return p.type === 'mesh' && p.auto ? 'Form des Modells' : LABEL[p.type] || p.type; }

  sections(section, seg) {
    const list = this.parts, p = this.part(), n = list.length, out = [], what = this.scene ? 'Interior' : 'Modell';
    const known = new Set(MATERIALS.flatMap(([, l]) => l.map(([i]) => i)));
    out.push(section('Kollision einfügen',
      h('p.muted.small', { style: { margin: 0 } }, n ? `${n > 1 ? `${n} Teile. Sie sind im Spiel unsichtbar, halten` : '1 Teil. Es ist im Spiel unsichtbar, hält'} aber Spieler, Autos und Kugeln auf.`
        : this.scene ? 'Zieh unten eine Form in das Interior – z. B. eine Wand, einen Boden oder eine Rampe. Vorhandene Kollision bleibt, wie sie ist.' : 'Noch keine Kollision: Man läuft im Spiel durch dieses Modell hindurch.'),
      this.scene ? null : h('div.row.gap-s.wrap',
        h('button.btn.small', { onclick: () => this.auto('hull'), title: 'Ein Kasten um das ganze Modell – reicht für Kisten, Schränke, Automaten …' }, '📦 Kasten ums Ganze'),
        h('button.btn.small', { onclick: () => this.auto('exact'), title: 'Die Kollision folgt der Form des Modells' }, '🕸 Genau wie das Modell')),
      h('label.check.small', h('input', { type: 'checkbox', checked: !!this.hideModel, onchange: (e) => this.setHidden(e.target.checked) }), `${what} ausblenden`),
      this.refs ? h('label.check.small', { title: 'Kollision, die das Interior schon mitbringt (grau)' }, h('input', { type: 'checkbox', checked: !!this.refs.on, onchange: (e) => this.refs.show(e.target.checked) }), 'Vorhandene Kollision zeigen') : null));
    if (n) {
      out.push(section('Teile', h('div.live-layers', list.map((x) => h(`div.live-layer${x.id === this.sel ? '.sel' : ''}`, { onclick: () => { this.sel = x.id; this.sync(); this.hooks.panel(); this.hooks.handles(); } },
        h('span', EMOJI[x.type] || '▫'), h('span.grow.name', this.label(x)), h('span.muted.small', x.mat < 0 ? 'gemischt' : matName(x.mat).replace(/ [(/].*/, '')),
        h('button.icon', { title: 'Löschen (Entf)', onclick: (e) => { e.stopPropagation(); this.remove(x); } }, '✕')))),
      n > 1 ? h('div', h('button.btn.small', { onclick: async () => { if (await UI.confirm('Alle Kollisionsteile löschen?', 'Danach ist nichts mehr davon übrig. Mit Strg+Z holst du sie zurück, solange der Live-Editor offen ist.', 'Alle löschen', { danger: true })) this.clear(); } }, '🗑 Alle löschen')) : null));
    }
    if (!p) return out;

    const mesh = p.type === 'mesh' || p.type === 'ramp', round = p.type === 'cylinder' || p.type === 'capsule';
    const upd = () => { this.sync(); this.hooks.commit(); this.hooks.panel(); };
    const sel = h('select', { 'data-f': 'mat', onchange: (e) => { p.mat = Number(e.target.value); CollisionEditor.material = p.mat; upd(); } },
      p.mat < 0 ? h('option', { value: -1, selected: true }, 'Verschiedene (beibehalten)') : !known.has(p.mat) ? h('option', { value: p.mat, selected: true }, `${matName(p.mat)} (beibehalten)`) : null,
      MATERIALS.map(([g, l]) => h('optgroup', { label: g }, l.map(([i, t]) => h('option', { value: i, selected: i === p.mat || null }, t)))));
    const flag = (label, k, title) => h('label.check.small', { title }, h('input', { type: 'checkbox', checked: !!p[k], onchange: (e) => { p[k] = e.target.checked; upd(); } }), label);
    const m = mesh ? this.meshOf(p) : null, tris = m ? m.idx.length / 3 : 0;
    out.push(section(this.label(p),
      h('label.live-field', { title: 'Bestimmt das Geräusch beim Laufen und Einschlagen' }, h('span.live-label', 'Material'), sel),
      p.auto ? this.detail(p) : null,
      p.type === 'mesh' ? h('p.muted.small', { style: { margin: 0 } }, `${tris.toLocaleString('de-DE')} Flächen`) : null,
      tris > 6000 ? h('p.small.live-warn', 'Sehr viele Flächen kosten im Spiel Leistung. Tipp: Genauigkeit verringern oder einfache Kästen benutzen.') : null,
      flag('Kugeln fliegen hindurch', 'shoot', 'Spieler und Autos werden aufgehalten, Schüsse nicht'),
      p.type === 'ramp' || p.stairs ? flag('Ist eine Treppe', 'stairs', 'Die Figur steigt Stufen, statt eine Schräge hochzulaufen') : null));

    const step = 0.01, size = [];
    const S = (label, i, title, both) => this.number(label, title, () => p.s[i], (v) => { const w = Math.max(0.002, v); if (both) for (const k of both) p.s[k] = w; else p.s[i] = w; if (p.type === 'capsule') p.s[1] = Math.max(p.s[1], p.s[0]); }, step);
    if (p.type === 'sphere') size.push(S('Durchmesser', 0, 'in Metern', [0, 1, 2]));
    else if (round) size.push(S('Durchmesser', 0, 'in Metern', [0, 2]), S('Länge', 1, 'in Metern'));
    else size.push(S('Breite', 0, 'in Metern'), S('Tiefe', 2, 'in Metern'), S('Höhe', 1, 'in Metern'));
    const turn = (ax) => () => { p.q = qarr(Q4(p.q).premultiply(new THREE.Quaternion().setFromAxisAngle(ax, Math.PI / 2)).normalize()); upd(); this.hooks.handles(); };
    out.push(section('Lage & Größe',
      seg([['size', '⤢ Größe', 'Punkte an den Seiten ziehen, Punkt in der Mitte = verschieben (Taste 1)'], ['move', '✥ Schieben', 'Genau an einer Achse entlang (Taste 2)'], ['turn', '⟳ Drehen', 'An den Ringen drehen (Taste 3)']], this.tool, (v) => this.setTool(v)),
      h('div.live-nums', size),
      h('div.live-nums', this.number('X', 'Position links/rechts (m)', () => p.c[0], (v) => { p.c[0] = v; }, step), this.number('Y', 'Position vor/zurück (m)', () => -p.c[2], (v) => { p.c[2] = -v; }, step), this.number('Z (Höhe)', 'Position hoch/runter (m)', () => p.c[1], (v) => { p.c[1] = v; }, step)),
      p.type === 'sphere' ? null : h('div.live-nums', ['Drehung X°', 'Drehung Y°', 'Drehung Z°'].map((l, i) => this.number(l, 'Grad', () => this.angles(p)[i], (v) => this.setAngle(p, i, v), 1))),
      h('div.row.gap-s.wrap',
        p.auto ? null : h('button.btn.small', { onclick: () => this.snap(p), title: 'Legt sich genau um das nächstgelegene Stück des Modells (z. B. ein Tischbein)' }, '🧲 Ans Modell anpassen'),
        p.type === 'sphere' ? null : h('button.btn.small', { onclick: turn(UP), title: 'Um die Hochachse drehen' }, '↻ 90°'),
        p.type === 'sphere' ? null : h('button.btn.small', { onclick: turn(new THREE.Vector3(1, 0, 0)), title: 'Umkippen' }, '⤵ Kippen'),
        h('button.btn.small', { onclick: () => this.copy(p), title: 'Strg+D' }, '⧉ Kopie'),
        p.type === 'mesh' || this.scene ? null : h('button.btn.small', { onclick: () => this.copy(p, true), title: 'Kopie auf der gegenüberliegenden Seite (links/rechts)' }, '⇋ Andere Seite'),
        h('button.btn.small.danger', { onclick: () => this.remove(p), title: 'Entf' }, '🗑'))));
    return out;
  }
  detail(p) {
    const val = h('span.mono.live-val', p.auto.detail === 10 ? 'Original' : `${p.auto.detail} / 10`);
    const inp = h('input', { type: 'range', min: 1, max: 10, step: 1 });
    inp.value = p.auto.detail;
    inp.addEventListener('input', () => {
      const d = Number(inp.value), o = this.objs.get(p.auto.obj) || this.object(this.engine.prims.find((x) => x.obj && x.obj.userData.entityId === p.auto.obj));
      const old = this.exactMesh(o, p.auto.detail), m = this.exactMesh(o, d);
      if (!m) { inp.value = p.auto.detail; return; }
      // selbst verschobene oder skalierte Netze behalten ihre Änderung
      const was = this.fromObject(o, old.c, old.s), now = this.fromObject(o, m.c, m.s);
      p.c = p.c.map((v, i) => v + now.c[i] - was.c[i]); p.s = p.s.map((v, i) => (v * now.s[i]) / was.s[i]);
      p.mesh = m.mesh; p.auto.detail = d; val.textContent = d === 10 ? 'Original' : `${d} / 10`;
      this.sync();
    });
    inp.addEventListener('change', () => { this.hooks.commit(); this.hooks.panel(); });
    return h('label.live-field', { title: 'Weniger Genauigkeit = weniger Flächen = besser für die Leistung im Spiel' }, h('span.live-label', 'Genauigkeit'), inp, val);
  }
  /** Knöpfe „Kasten ums Ganze“ / „Genau wie das Modell“ */
  auto(id) {
    const p = this.create(id, null);
    if (!p) { toast('Aus diesem Modell lässt sich keine Form ableiten.', 'warn'); return; }
    const had = this.parts.length;
    this.add(p);
    if (had) toast('Die bisherigen Teile sind noch da. Wenn das neue Teil sie ersetzen soll, lösche die alten in der Liste rechts.', 'info', 8000);
  }

  dispose() {
    clearTimeout(this.timer);
    if (this.engine.root) this.engine.root.visible = true;
    this.active = false; this.sync();
    this.gizmo.detach(); this.core.scene.remove(this.view, this.helper); this.gizmo.dispose();
    this.core.controls.enabled = true;
    for (const g of [...Object.values(this.geo), ...Object.values(this.lines)]) g.dispose();
    this.meshes.clear(); this.objs.clear();
  }
}

/** Abstand entlang einer Achse (durch c, Richtung d), der dem Strahl am nächsten liegt. */
function along(ray, c, d) {
  const w = ray.origin.clone().sub(c), b = ray.direction.dot(d), k = 1 - b * b;
  return k < 1e-6 ? 0 : (w.dot(d) - b * w.dot(ray.direction)) / k;
}

/** Gleiche Punkte zusammenfassen. idx leer = je drei Punkte ein Dreieck. */
function weld(pts, idx, cell) {
  const ids = new Map(), pos = [], map = new Uint32Array(pts.length / 3), out = [];
  for (let i = 0; i < map.length; i++) {
    const [x, y, z] = [pts[i * 3], pts[i * 3 + 1], pts[i * 3 + 2]], k = `${Math.round(x / cell)},${Math.round(y / cell)},${Math.round(z / cell)}`;
    let n = ids.get(k);
    if (n === undefined) { n = pos.length / 3; ids.set(k, n); pos.push(x, y, z); }
    map[i] = n;
  }
  const n = idx ? idx.length : map.length, seen = new Set();
  for (let i = 0; i + 2 < n; i += 3) {
    const a = map[idx ? idx[i] : i], b = map[idx ? idx[i + 1] : i + 1], c = map[idx ? idx[i + 2] : i + 2];
    if (a === b || b === c || a === c) continue;
    const m = Math.min(a, b, c), key = m === a ? `${a},${b},${c}` : m === b ? `${b},${c},${a}` : `${c},${a},${b}`;
    if (seen.has(key)) continue;
    seen.add(key); out.push(a, b, c);
  }
  return { pos: new Float32Array(pos), idx: new Uint32Array(out) };
}

/** Netz vereinfachen: Punkte je Rasterzelle zu dem Punkt zusammenziehen, der am besten auf allen Flächen der Zelle liegt (Kanten bleiben scharf). */
function cluster(m, cell) {
  const n = m.pos.length / 3, of = new Uint32Array(n), ids = new Map(), sum = [], mats = [], p = (i) => [m.pos[i * 3], m.pos[i * 3 + 1], m.pos[i * 3 + 2]];
  for (let i = 0; i < n; i++) {
    const a = p(i), k = a.map((x) => Math.floor(x / cell)).join();
    let c = ids.get(k);
    if (c === undefined) { c = sum.length; ids.set(k, c); sum.push([0, 0, 0, 0]); mats.push(new Float64Array(9)); }
    of[i] = c; const s = sum[c]; s[0] += a[0]; s[1] += a[1]; s[2] += a[2]; s[3]++;
  }
  const mean = sum.map((s) => [s[0] / s[3], s[1] / s[3], s[2] / s[3]]);
  for (let i = 0; i + 2 < m.idx.length; i += 3) {
    const [a, b, c] = [p(m.idx[i]), p(m.idx[i + 1]), p(m.idx[i + 2])];
    const u = b.map((x, k) => x - a[k]), v = c.map((x, k) => x - a[k]), nn = [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]], len = Math.hypot(...nn);
    if (len < 1e-12) continue;
    const [x, y, z] = nn.map((w) => w / len);
    for (const k of new Set([of[m.idx[i]], of[m.idx[i + 1]], of[m.idx[i + 2]]])) {   // Ebene, bezogen auf die Mitte der Zelle
      const q = mats[k], d = x * (a[0] - mean[k][0]) + y * (a[1] - mean[k][1]) + z * (a[2] - mean[k][2]);
      q[0] += len * x * x; q[1] += len * x * y; q[2] += len * x * z; q[3] += len * y * y; q[4] += len * y * z; q[5] += len * z * z; q[6] += len * x * d; q[7] += len * y * d; q[8] += len * z * d;
    }
  }
  const pts = [];
  mats.forEach((q, k) => {
    const e = (q[0] + q[3] + q[5]) * 0.003 + 1e-15, a = q[0] + e, b = q[1], c = q[2], d = q[3] + e, f = q[4], g = q[5] + e;
    const A = d * g - f * f, B = c * f - b * g, C = b * f - c * d, det = a * A + b * B + c * C;
    let o = [0, 0, 0];
    if (Math.abs(det) > 1e-40) o = [(A * q[6] + B * q[7] + C * q[8]) / det, (B * q[6] + (a * g - c * c) * q[7] + (b * c - a * f) * q[8]) / det, (C * q[6] + (b * c - a * f) * q[7] + (a * d - b * b) * q[8]) / det];
    const l = Math.hypot(...o), lim = cell * 0.9, s = l > lim ? lim / l : 1;
    pts.push(mean[k][0] + o[0] * s, mean[k][1] + o[1] * s, mean[k][2] + o[2] * s);
  });
  return weld(pts, Array.from(m.idx, (i) => of[i]), cell * 1e-3);
}
