// Lader für eigene 3D-Felgen (GLB, FBX, OBJ, STL) – liefert einfache Listen für den Felgen-Baukasten
import * as THREE from './vendor/three/three.module.js';
import { GLTFLoader } from './vendor/three/GLTFLoader.js';
import { FBXLoader } from './vendor/three/FBXLoader.js';
import { OBJLoader } from './vendor/three/OBJLoader.js';
import { STLLoader } from './vendor/three/STLLoader.js';

const buf = (b) => (b.buffer ? b.buffer.slice(b.byteOffset, b.byteOffset + b.byteLength) : b);

async function read(bytes, file) {
  const ext = file.split('.').pop().toLowerCase(), data = buf(bytes);
  if (ext === 'stl') return new THREE.Mesh(new STLLoader().parse(data), new THREE.MeshStandardMaterial({ color: '#b8bcc2', name: 'Felge' }));
  if (ext === 'obj') return new OBJLoader().parse(new TextDecoder().decode(data));
  if (ext === 'fbx') return new FBXLoader().parse(data, '');
  return new Promise((ok, no) => new GLTFLoader().parse(data, '', (g) => ok(g.scene), no));
}

/** Bild einer Textur als Zeichenfläche; nach kurzer Wartezeit ohne Bild weiter. */
async function picture(tex) {
  if (!tex) return null;
  for (let k = 0; k < 40 && !(tex.image && (tex.image.width || tex.image.naturalWidth)); k++) await new Promise((r) => setTimeout(r, 50));
  const img = tex.image, w = img && (img.naturalWidth || img.width), h = img && (img.naturalHeight || img.height);
  if (!w || !h) return null;
  const k = Math.min(1, 1024 / Math.max(w, h)), c = document.createElement('canvas');
  c.width = Math.max(4, Math.round(w * k)); c.height = Math.max(4, Math.round(h * k));
  try { c.getContext('2d').drawImage(img, 0, 0, c.width, c.height); c.getContext('2d').getImageData(0, 0, 1, 1); } catch { return null; }
  return c;
}

/** → [{ name, color, image, tris, v (Position, Normale, UV je Punkt = 8 Werte), i }] nach Material zusammengefasst */
async function load(bytes, file) {
  const root = await read(bytes, file);
  root.updateMatrixWorld(true);
  const parts = new Map(), p = new THREE.Vector3(), n = new THREE.Vector3(), nm = new THREE.Matrix3();
  const meshes = [];
  root.traverse((o) => { if (o.isMesh && o.geometry && o.geometry.attributes.position && o.visible) meshes.push(o); });
  for (const o of meshes) {
    const g = o.geometry, mats = Array.isArray(o.material) ? o.material : [o.material];
    if (!g.attributes.normal) g.computeVertexNormals();
    nm.getNormalMatrix(o.matrixWorld);
    const flip = o.matrixWorld.determinant() < 0, count = g.index ? g.index.count : g.attributes.position.count;
    const groups = g.groups.length && mats.length > 1 ? g.groups : [{ start: 0, count, materialIndex: 0 }];
    for (const gr of groups) {
      const m = mats[gr.materialIndex] || mats[0];
      let part = parts.get(m);
      if (!part) parts.set(m, (part = { name: m.name || `Material ${parts.size + 1}`, color: /\.obj$/i.test(file) && !m.map && m.color && m.color.getHex() === 0xffffff ? '#8d9299' : `#${(m.color ? m.color.getHexString(THREE.SRGBColorSpace) : 'b8bcc2')}`, map: m.map || null, v: [], i: [] }));
      const seen = new Map(), uvFlip = m.map && m.map.flipY;
      const end = Math.min(count, gr.start + (gr.count === Infinity ? count : gr.count));
      for (let k = gr.start; k + 2 < end; k += 3) for (const j of flip ? [0, 2, 1] : [0, 1, 2]) {
        const s = g.index ? g.index.getX(k + j) : k + j;
        if (!seen.has(s)) {
          seen.set(s, part.v.length / 8);
          p.fromBufferAttribute(g.attributes.position, s).applyMatrix4(o.matrixWorld);
          n.fromBufferAttribute(g.attributes.normal, s).applyMatrix3(nm).normalize();
          const uv = g.attributes.uv ? [g.attributes.uv.getX(s), g.attributes.uv.getY(s)] : [0, 0];
          part.v.push(p.x, p.y, p.z, n.x, n.y, n.z, uv[0], uvFlip ? 1 - uv[1] : uv[1]);
        }
        part.i.push(seen.get(s));
      }
    }
  }
  const list = [...parts.values()].filter((x) => x.i.length);
  if (!list.length) throw new Error('In der Datei ist kein 3D-Modell.');
  for (const x of list) { x.image = await picture(x.map); delete x.map; x.tris = x.i.length / 3; }
  return list;
}
window.WheelLoad = { load };
