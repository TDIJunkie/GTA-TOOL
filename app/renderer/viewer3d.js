// 3D-Ansicht (three.js) – eine WebGL-Fläche, die zwischen Ansichten umgehängt wird
import * as THREE from './vendor/three/three.module.js';
import { GLTFLoader } from './vendor/three/GLTFLoader.js';
import { OrbitControls } from './vendor/three/OrbitControls.js';
import { RoomEnvironment } from './vendor/three/RoomEnvironment.js';
import { TransformControls } from './vendor/three/TransformControls.js';

let renderer, scene, camera, controls, ground, host, resizeObs;
let main = null, overlay = null, extras = null;
let paintColor = new THREE.Color('#9ea3aa');
let needsRender = true;
let shown = false;          // ist die 3D-Fläche gerade sichtbar?

let dayLights = null;
function init() {
  renderer = new THREE.WebGLRenderer({ antialias: true, alpha: false, preserveDrawingBuffer: true });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
  renderer.outputColorSpace = THREE.SRGBColorSpace;
  renderer.toneMapping = THREE.ACESFilmicToneMapping;
  renderer.toneMappingExposure = 1.0;
  renderer.shadowMap.enabled = true;
  renderer.shadowMap.type = THREE.PCFSoftShadowMap;
  renderer.shadowMap.autoUpdate = false;   // Schatten nur neu rechnen, wenn sich die Szene ändert – nicht bei jeder Kamerabewegung

  scene = new THREE.Scene();
  scene.background = new THREE.Color('#161a27');
  const pmrem = new THREE.PMREMGenerator(renderer);
  scene.environment = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;

  camera = new THREE.PerspectiveCamera(40, 1, 0.05, 500);
  camera.position.set(4.5, 2.2, 5.5);

  const sun = new THREE.DirectionalLight(0xffffff, 1.6);
  sun.position.set(5, 10, 6);
  sun.castShadow = true;
  sun.shadow.mapSize.set(2048, 2048);
  Object.assign(sun.shadow.camera, { left: -6, right: 6, top: 6, bottom: -6, near: 0.5, far: 40 });
  scene.add(sun);
  const hemi = new THREE.HemisphereLight(0xdfe8ff, 0x30302c, 0.5);
  scene.add(hemi);
  dayLights = { sun, hemi };

  ground = new THREE.Mesh(new THREE.CircleGeometry(12, 64), new THREE.MeshStandardMaterial({ color: '#232839', roughness: 0.95 }));
  ground.rotation.x = -Math.PI / 2;
  ground.receiveShadow = true;
  scene.add(ground);
  const grid = new THREE.GridHelper(24, 48, 0x39415a, 0x2b3247);
  gridHelper = grid;
  grid.position.y = 0.002;
  scene.add(grid);

  controls = new OrbitControls(camera, renderer.domElement);
  controls.enableDamping = true;
  controls.dampingFactor = 0.08;
  controls.maxPolarAngle = Math.PI * 0.495;
  let camMoved = false;
  controls.addEventListener('change', () => { camMoved = true; });

  resizeObs = new ResizeObserver(() => resize());
  const loop = () => {
    requestAnimationFrame(loop);
    const dt = animClock.getDelta();
    if (!host || !host.isConnected || !shown) return;   // Ansicht nicht zu sehen: nichts rechnen
    if (animMixer && animAction && !animAction.paused) animStep(dt);
    if (mapActive) mapTick();
    if (lamps && lamps.opts && lamps.opts.tick) lampTick();
    const moved = controls.update() || camMoved;
    camMoved = false;
    if (live && live.before) live.before();
    if (moved || needsRender) { if (needsRender) renderer.shadowMap.needsUpdate = true; renderer.render(scene, camera); needsRender = false; if (live && live.after) live.after(); }
  };
  loop();
}

// Live-Editor: Solange er offen ist, gehört die 3D-Fläche ihm – Aufrufe der Studios im Hintergrund werden ignoriert.
let live = null;   // { before(), after() }
function core() {
  return {
    THREE, renderer, scene, camera, controls,
    get main() { return main; }, get extras() { return extras; }, get host() { return host; },
    get sceneRoot() { return sceneRoot; },
    invalidate: () => { needsRender = true; },
  };
}

function resize() {
  if (!host) return;
  const w = host.clientWidth, h = host.clientHeight;
  shown = !!(w && h);
  if (!shown) return;
  renderer.setSize(w, h, false);
  renderer.domElement.style.width = '100%';
  renderer.domElement.style.height = '100%';
  camera.aspect = w / h;
  camera.updateProjectionMatrix();
  needsRender = true;
}

function mount(container) {
  if (!renderer) init();
  if (lamps && lamps.host !== container) lampHide();
  if (isle && isle.host !== container) isleHide();
  host = container;
  container.prepend(renderer.domElement);
  resizeObs.disconnect();
  resizeObs.observe(container);
  resize();
}

function disposeObject(o) {
  if (!o) return;
  scene.remove(o);
  o.traverse((c) => {
    if (c.geometry) c.geometry.dispose();
    const mats = Array.isArray(c.material) ? c.material : (c.material ? [c.material] : []);
    // alle Bilder des Materials freigeben, nicht nur die Farbtextur (sonst wächst der Grafikspeicher)
    for (const m of mats) { for (const v of Object.values(m)) if (v && v.isTexture) v.dispose(); if (m.userData.liveryMap) m.userData.liveryMap.dispose(); if (m.userData.detailMap) m.userData.detailMap.dispose(); m.dispose(); }
  });
}

function parse(buffer) {
  return new Promise((resolve, reject) => {
    const ab = buffer.buffer ? buffer.buffer.slice(buffer.byteOffset, buffer.byteOffset + buffer.byteLength) : buffer;
    new GLTFLoader().parse(ab, '', (g) => resolve(g.scene), reject);
  });
}

function prepare(root, { ghost = false, highlight = false } = {}) {
  let stickers = 0;
  root.traverse((c) => {
    if (!c.isMesh) return;
    c.castShadow = !ghost;
    c.receiveShadow = !ghost;
    const m = c.material;
    if (m.name === 'paint') {
      m.color.copy(paintColor);
      m.userData.paint = true;
      // Folie: liegt mit Transparenz über der Lackfarbe (wie im Spiel).
      // Das Material wird von vielen Teilen geteilt – Folie deshalb am Material merken.
      if (m.map && !m.userData.ready) { m.userData.liveryMap = m.map; m.map = null; }
      m.userData.ready = true;
      // Farbtextur des Lacks (kommt über den „emissive“-Platz): wird wie im Spiel mit der Lackfarbe malgenommen
      if (m.emissiveMap) { m.userData.detailMap = m.emissiveMap; m.emissiveMap = null; }
      const fixed = m.userData.gta && m.userData.gta.fixed;
      if (fixed) { m.userData.paint = false; m.color.setRGB(...fixed, THREE.SRGBColorSpace); }
      const liveryMap = m.userData.liveryMap;
      if (liveryMap && !ghost) {
        if (!m.userData.liveryMaterial) {
          m.userData.liveryMaterial = new THREE.MeshStandardMaterial({
            map: liveryMap, transparent: true, metalness: 0.3, roughness: 0.4,
            // nur ein Hauch vor dem Lack: dünn aufliegende Teile (Schriften, Embleme) bleiben wie im Spiel über der Folie
            polygonOffset: true, polygonOffsetFactor: 0, polygonOffsetUnits: -1, depthWrite: false,
          });
        }
        const layer = new THREE.Mesh(c.geometry, m.userData.liveryMaterial);
        layer.renderOrder = 1;
        c.add(layer);
      }
      m.map = m.userData.detailMap || null;
      m.needsUpdate = true;
    } else if (m.userData.gta && m.userData.gta.tint) {
      m.userData.paint = true;   // z. B. Türkanten: im Spiel in Wagenfarbe
      m.color.copy(paintColor);
    }
    // Eingebaute Aufkleber (Live-Editor) liegen über Lack und Folie, der zuletzt eingebaute ganz oben
    if (m.name.startsWith('aufkleber_')) {
      c.renderOrder = 2 + 0.001 * stickers++;
      Object.assign(m, { transparent: true, depthWrite: false, polygonOffset: true, polygonOffsetFactor: -2, polygonOffsetUnits: -2 });
    }
    if (ghost) {
      m.transparent = true;
      m.opacity = 0.18;
      m.depthWrite = false;
    }
    if (highlight) {
      m.emissive = new THREE.Color('#3dbb84');
      m.emissiveIntensity = 0.25;
    }
  });
}

/** Lädt das Hauptmodell. keepCamera: Kamera nicht neu ausrichten (bei Aktualisierung). */
let gridHelper = null;

let loadSeq = 0, extrasSeq = 0;   // nur das zuletzt angeforderte Modell zeigen (ein älteres, langsameres verwerfen)
async function load(buffer, { keepCamera = false, ghost = false } = {}) {
  mapHide(); worldHide();
  sceneClear();
  const my = ++loadSeq;
  const root = await parse(buffer);
  if (my !== loadSeq) { disposeObject(root); return; }
  prepare(root, { ghost });
  setAreas(null);
  disposeObject(main);
  main = root;
  scene.add(root);
  placeOnGround();
  if (!keepCamera) fit(main || overlay);
  needsRender = true;
}

async function loadOverlay(buffer, { keepCamera = false } = {}) {
  const root = await parse(buffer);
  prepare(root, { highlight: true });
  disposeObject(overlay);
  overlay = root;
  scene.add(root);
  placeOnGround();
  if (!keepCamera) fit(main || overlay);
  needsRender = true;
}

/** Fertig gebautes three-Objekt als Hauptmodell zeigen (Felgen Studio). */
function loadObject(root, { keepCamera = false, dir = null } = {}) {
  mapHide(); worldHide(); sceneClear(); clearOverlay();
  loadSeq++;
  animDispose(); disposeObject(extras); extras = null;
  root.traverse((c) => { if (c.isMesh) { c.castShadow = true; c.receiveShadow = true; } });
  disposeObject(main);
  main = root; scene.add(root);
  placeOnGround();
  if (!keepCamera) { if (dir) view(...dir); else fit(main); }
  needsRender = true;
}

function clearOverlay() { disposeObject(overlay); overlay = null; needsRender = true; }
function clear() { animDispose(); disposeObject(main); disposeObject(overlay); disposeObject(extras); main = overlay = extras = null; needsRender = true; }

/** Angebaute Tuningteile (normal dargestellt, mit Folie). */
async function setExtras(buffers) {
  const my = ++extrasSeq;
  disposeObject(extras);
  extras = null;
  if (buffers && buffers.length) {
    const group = new THREE.Group();
    for (const b of buffers) {
      const root = await parse(b);
      if (my !== extrasSeq) { disposeObject(root); disposeObject(group); return; }
      prepare(root);
      group.add(root);
    }
    extras = group;
    scene.add(extras);
  }
  placeOnGround();
  needsRender = true;
}

// Fahrzeuge liegen im Modellraum etwas unter/über 0 – auf den Boden stellen
let groundMode = 'main';           // 'all' = Boden am Gesamtbild (Kleidung am Körper)
let mainOffset = { x: 0, y: 0, z: 0, s: 1 };
let mainCenterLocal = null;
let mainBaseY = 0;

function placeOnGround() {
  if (groundMode === 'all') {
    const objs = [main, overlay, extras].filter(Boolean);
    if (!objs.length) return;
    for (const o of objs) { o.position.set(0, 0, 0); o.scale.setScalar(1); }
    const box = new THREE.Box3();
    for (const o of objs) box.expandByObject(o);
    const dy = -box.min.y;
    for (const o of objs) o.position.y = dy;
    mainBaseY = dy;
    if (main) {
      const mb = new THREE.Box3().setFromObject(main);
      const c = mb.getCenter(new THREE.Vector3());
      mainCenterLocal = c.sub(main.position);
    }
    applyMainOffset();
    return;
  }
  const ref = main || overlay;
  if (!ref) return;
  ref.position.y = 0;
  if (overlay && ref !== overlay) overlay.position.y = 0;
  const box = new THREE.Box3().setFromObject(ref);
  const dy = -box.min.y;
  ref.position.y = dy;
  if (overlay && ref !== overlay) overlay.position.y = dy;
  if (extras) extras.position.y = dy;
}

function applyMainOffset() {
  if (!main) return;
  const s = mainOffset.s || 1;
  main.scale.setScalar(s);
  const c = mainCenterLocal || new THREE.Vector3();
  // GTA-Achsen (X rechts, Y vorne, Z oben) → three (x, z, -y)
  main.position.set(
    (1 - s) * c.x + mainOffset.x,
    mainBaseY + (1 - s) * c.y + mainOffset.z,
    (1 - s) * c.z - mainOffset.y,
  );
  needsRender = true;
}

/** Live-Vorschau für Verschieben (Meter) und Skalieren der Kleidung. */
function setMainOffset(x, y, z, s) { mainOffset = { x, y, z, s }; applyMainOffset(); }
/** GLB wie in der Fahrzeugansicht aufbereitet (Lack, Glas, Folie) – zum Einsetzen in eine eigene Szene mit loadObject. */
/** Kleines freigestelltes Bild eines Modells, ohne die offene Ansicht zu verändern (Auswahlliste im Karten-Editor). */
async function thumb(buffer, size = 160, dir = [0.6, 0.42, 1]) {
  const root = await modelFrom(buffer);
  scene.add(root);
  try { return snapshot({ size, object: root, dir: new THREE.Vector3(...dir) }); } finally { scene.remove(root); disposeObject(root); }
}
async function modelFrom(buffer) { if (!renderer) init(); const root = await parse(buffer); prepare(root); return root; }

/** Live-Vorschau: Texturen des Hauptmodells verschieben/skalieren (uv' = uv·repeat + offset, Kachel-Wiederholung). */
function setMainUv(ox, oy, rep) {
  if (!main) return;
  const keys = ['map', 'normalMap', 'roughnessMap', 'metalnessMap', 'emissiveMap', 'aoMap', 'alphaMap'];
  main.traverse((o) => {
    if (!o.material) return;
    for (const m of Array.isArray(o.material) ? o.material : [o.material]) {
      for (const k of keys) {
        const t = m[k];
        if (!t) continue;
        if (t.wrapS !== THREE.RepeatWrapping || t.wrapT !== THREE.RepeatWrapping) { t.wrapS = t.wrapT = THREE.RepeatWrapping; t.needsUpdate = true; }
        t.offset.set(ox, oy); t.repeat.set(rep, rep); t.rotation = 0; t.center.set(0, 0);
      }
    }
  });
  needsRender = true;
}
function setGround(mode) { groundMode = mode; }
function fitAll() {
  const g = new THREE.Group();
  const objs = [main, overlay, extras].filter(Boolean);
  if (!objs.length) return;
  const box = new THREE.Box3();
  for (const o of objs) box.expandByObject(o);
  const size = box.getSize(new THREE.Vector3());
  const center = box.getCenter(new THREE.Vector3());
  const radius = Math.max(size.length() / 2, 0.3);
  const dist = radius / Math.sin((camera.fov * Math.PI) / 360) * 0.8;
  const dir = new THREE.Vector3(0.35, 0.15, 1).normalize();
  camera.position.copy(center).addScaledVector(dir, dist);
  camera.near = Math.max(0.01, dist / 200); camera.far = dist * 30; camera.updateProjectionMatrix();
  controls.target.copy(center); controls.minDistance = radius * 0.2; controls.maxDistance = dist * 4; controls.update();
  void g;
  needsRender = true;
}

let fitDir = null;
function fit(obj) {
  if (!obj) return;
  const box = new THREE.Box3().setFromObject(obj);
  const size = box.getSize(new THREE.Vector3());
  const center = box.getCenter(new THREE.Vector3());
  const radius = Math.max(size.length() / 2, 0.3);
  // Schmale Fläche: weiter weg, sonst ragt das Modell seitlich hinaus
  const dist = radius / Math.sin((camera.fov * Math.PI) / 360) * 0.72 * Math.max(1, 1.35 / camera.aspect);
  const dir = (fitDir || new THREE.Vector3(0.75, 0.38, 0.85)).clone().normalize();
  camera.position.copy(center).addScaledVector(dir, dist);
  camera.near = Math.max(0.01, dist / 200);
  camera.far = dist * 30;
  camera.updateProjectionMatrix();
  controls.target.copy(center);
  controls.minDistance = radius * 0.4;
  controls.maxDistance = dist * 4;
  controls.update();
  needsRender = true;
}

function setPaint(hex) {
  paintColor = new THREE.Color(hex);
  for (const r of [main, overlay, extras]) {
    r && r.traverse((c) => { if (c.isMesh && c.material.userData.paint) c.material.color.copy(paintColor); });
  }
  needsRender = true;
}

// Flächen des Autos (Lackierbar machen): gewählte wie echten Lack zeigen, eine kurz aufleuchten lassen
let areaPaint = null, areaFlash = null, areaTimer = 0;
function setAreas(on, flash = null) {
  clearTimeout(areaTimer);
  if (on && !areaPaint) {
    areaPaint = new THREE.MeshStandardMaterial({ metalness: 0.6, roughness: 0.3 }); areaPaint.userData.paint = true;
    areaFlash = new THREE.MeshBasicMaterial({ color: '#ffb93c' });
  }
  if (areaPaint) areaPaint.color.copy(paintColor);
  main && main.traverse((c) => {
    if (!c.isMesh) return;
    const own = c.userData.ownMaterial || c.material, key = own.userData.gta && own.userData.gta.area;
    const next = key && on ? (key === flash ? areaFlash : on.has(key) ? areaPaint : own) : own;
    if (next !== own) c.userData.ownMaterial = own; else delete c.userData.ownMaterial;
    c.material = next;
  });
  if (on && flash) areaTimer = setTimeout(() => setAreas(on), 700);
  needsRender = true;
}

function resetView() { fitDir = null; fit(main || overlay || animWrap); }
// Feste Blickrichtungen (x, y, z) – z. B. view(1,0.2,0) = Seite
function view(x, y, z) { fitDir = new THREE.Vector3(x, y, z); fit(main || overlay || animWrap); fitDir = null; }

/**
 * Freigestelltes Bild des gezeigten Modells aus der aktuellen Blickrichtung (Canvas, eng zugeschnitten) oder null.
 * Durchsichtigkeit entsteht aus zwei Aufnahmen vor Schwarz und vor Weiß – so stimmen auch Glas und weiche Kanten.
 */
function snapshot({ size = 768, extras: withExtras = true, object = null, dir = null } = {}) {
  if (!renderer || !scene) return null;
  const objs = object ? [object] : (animWrap ? [animWrap] : [main, overlay, withExtras ? extras : null]).filter((o) => o && o.visible);
  if (!objs.length) return null;
  const box3 = new THREE.Box3();
  for (const o of objs) box3.expandByObject(o);
  if (box3.isEmpty()) return null;
  const center = box3.getCenter(new THREE.Vector3()), radius = Math.max(0.01, box3.getSize(new THREE.Vector3()).length() / 2);
  const cam = new THREE.PerspectiveCamera(24, 1, 0.01, 10), dist = (radius / Math.sin((cam.fov * Math.PI) / 360)) * 1.02;
  cam.position.copy(center).addScaledVector((dir || camera.position.clone().sub(controls.target)).normalize(), dist);
  cam.near = Math.max(0.005, dist - radius * 1.2); cam.far = dist + radius * 1.2; cam.lookAt(center); cam.updateProjectionMatrix(); cam.updateMatrixWorld();

  const hidden = [], bg = scene.background, fog = scene.fog, ratio = renderer.getPixelRatio(), planes = renderer.clippingPlanes;
  for (const o of scene.children) if (o.visible && !o.isLight && !objs.includes(o)) { o.visible = false; hidden.push(o); }
  if (!object && !animWrap && !withExtras && extras && extras.visible) { extras.visible = false; if (!hidden.includes(extras)) hidden.push(extras); }
  const gl = renderer.getContext();
  const take = (n, color) => {
    scene.background = new THREE.Color(color); renderer.render(scene, cam);
    const px = new Uint8Array(n * n * 4); gl.readPixels(0, 0, n, n, gl.RGBA, gl.UNSIGNED_BYTE, px); return px;
  };
  const shoot = (n) => {
    renderer.setSize(n, n, false);
    const b = take(n, '#000000'), w = take(n, '#ffffff'), px = new Uint8ClampedArray(n * n * 4);
    for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) {
      const i = ((n - 1 - y) * n + x) * 4, o = (y * n + x) * 4;
      const a = 255 - (w[i] - b[i] + w[i + 1] - b[i + 1] + w[i + 2] - b[i + 2]) / 3;
      if (a < 2) continue;
      for (let k = 0; k < 3; k++) px[o + k] = (b[i + k] * 255) / a;
      px[o + 3] = a;
    }
    return px;
  };
  const bounds = (px, n) => {
    let x0 = n, y0 = n, x1 = -1, y1 = -1;
    for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) if (px[(y * n + x) * 4 + 3] > 6) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
    return x1 < 0 ? null : [x0, y0, x1 + 1, y1 + 1];
  };
  try {
    renderer.setPixelRatio(1); renderer.clippingPlanes = []; scene.fog = null; renderer.shadowMap.needsUpdate = true;
    // Erst klein aufnehmen, dann genau auf das Objekt zuschneiden – so nutzt es die volle Auflösung
    const probe = 256, b = bounds(shoot(probe), probe);
    if (!b) return null;
    const side = Math.min(probe, Math.max(b[2] - b[0], b[3] - b[1]) + 4), cx = (b[0] + b[2]) / 2, cy = (b[1] + b[3]) / 2;
    cam.setViewOffset(probe, probe, cx - side / 2, cy - side / 2, side, side);
    const n = Math.min(size, 2048, gl.getParameter(gl.MAX_RENDERBUFFER_SIZE)), px = shoot(n), e = bounds(px, n);
    if (!e) return null;
    const full = document.createElement('canvas'); full.width = full.height = n;
    full.getContext('2d').putImageData(new ImageData(px, n, n), 0, 0);
    const c = document.createElement('canvas'); c.width = e[2] - e[0]; c.height = e[3] - e[1];
    c.getContext('2d').drawImage(full, -e[0], -e[1]);
    return c;
  } finally {
    for (const o of hidden) o.visible = true;
    scene.background = bg; scene.fog = fog; renderer.clippingPlanes = planes; renderer.setPixelRatio(ratio);
    renderer.shadowMap.needsUpdate = true; resize(); needsRender = true;
  }
}

// Diagnose (Entwicklung): Lack- und Folienschichten auflisten
function debugInfo() {
  const out = [];
  main && main.traverse((c) => {
    if (!c.isMesh || !c.material) return;
    if (c.material.userData.paint || (c.parent && c.parent.material && c.parent.material.userData && c.parent.material.userData.paint)) {
      const m = c.material;
      out.push({
        name: c.name, paint: !!m.userData.paint, layer: !m.userData.paint,
        map: m.map ? { w: m.map.image && (m.map.image.width || m.map.image.naturalWidth), channel: m.map.channel } : null,
        uv: !!c.geometry.attributes.uv, uv1: !!c.geometry.attributes.uv1, transparent: m.transparent, visible: c.visible,
      });
    }
  });
  return out;
}

// ================================================================ Szenenmodus (MLO)
// Jedes Modell (Archetyp) wird einmal geladen und für jedes Objekt geklont. GTA-Achsen: X rechts, Y vorne, Z oben.

let sceneRoot = null, collisionRoot = null, tctrl = null, selBox = null;
const templates = new Map();
let selectedId = null, onPick = null, onMoved = null, pickHooked = false;

const toThreePos = (p) => new THREE.Vector3(p[0], p[2], -p[1]);
const toThreeQuat = (q) => new THREE.Quaternion(q[0], q[2], -q[1], q[3]);
const toGtaPos = (v) => [v.x, -v.z, v.y];
const toGtaQuat = (q) => [q.x, -q.z, q.y, q.w];

function sceneClear() {
  sceneEdit(null);
  pl.ids = new Set(); plMarks();
  animDispose();
  if (tctrl) { tctrl.detach(); }
  if (selBox) { scene.remove(selBox); selBox = null; }
  if (sceneRoot) { scene.remove(sceneRoot); sceneRoot = null; }
  if (collisionRoot) { disposeObject(collisionRoot); collisionRoot = null; }
  for (const t of templates.values()) disposeObject(t);
  templates.clear();
  selectedId = null;
  if (ground) ground.visible = true;
  if (gridHelper) gridHelper.visible = true;
  needsRender = true;
}

function ensureTransformControls() {
  if (tctrl) return;
  tctrl = new TransformControls(camera, renderer.domElement);
  tctrl.setSize(0.8);
  const helper = tctrl.getHelper ? tctrl.getHelper() : tctrl;
  scene.add(helper);
  tctrl.addEventListener('change', () => { if (selBox) selBox.update(); needsRender = true; });
  tctrl.addEventListener('mouseDown', () => { pl.start = plStart(); });
  tctrl.addEventListener('objectChange', () => plFollow());
  tctrl.addEventListener('dragging-changed', (e) => {
    controls.enabled = !e.value;
    if (!e.value && pl.on && pl.commit && tctrl.object && tctrl.object !== worldObj) { plCommit(); return; }
    if (!e.value && tctrl.object && onMoved) {
      const o = tctrl.object;
      onMoved(o.userData.entityId, toGtaPos(o.position), toGtaQuat(o.quaternion));
    }
  });
}

function hookPicking() {
  if (pickHooked) return;
  pickHooked = true;
  const el = renderer.domElement;
  let down = null;
  el.addEventListener('pointerdown', (e) => { down = e.button === 0 ? { x: e.clientX, y: e.clientY } : null; });
  el.addEventListener('pointerup', (e) => {
    if (live || worldActive || pl.swallow || !down || !sceneRoot || (tctrl && tctrl.dragging)) return;
    if (Math.abs(e.clientX - down.x) + Math.abs(e.clientY - down.y) > 4) return;
    const r = el.getBoundingClientRect();
    const ray = new THREE.Raycaster();
    ray.setFromCamera(new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1), camera);
    const hits = ray.intersectObjects(sceneRoot.children.filter((c) => c.visible), true).filter(plSeen);
    for (const h of hits) {
      let o = h.object;
      while (o && o.userData.entityId === undefined) o = o.parent;
      if (yard && o && yard.tap && (yard.any || o.userData.env)) {
        const s = new THREE.Box3().setFromObject(o).getSize(new THREE.Vector3());
        yard.tap({ id: o.userData.entityId, env: o.userData.env || null, pos: toGtaPos(h.point), size: Math.max(s.x, s.y, s.z), shift: e.shiftKey });
        return;
      }
      if (o && o.userData.env) break;         // Umgebung verdeckt, was dahinter steht
      if (o && o.userData.locked) continue;   // z. B. das Fahrzeug beim Teile-Platzieren
      if (o && o.visible) {
        const id = o.userData.entityId, now = performance.now();
        const twice = pl.on && pl.lastPick && pl.lastPick.id === id && now - pl.lastPick.t < 350;
        pl.lastPick = { id, t: now };
        if (twice) sceneStack(id); else sceneSelect(id, pl.on && e.shiftKey);
        if (onPick) onPick(selectedId, [...pl.ids]);
        return;
      }
    }
    if (pl.on && !e.shiftKey && pl.ids.size) { sceneSelect(null); if (onPick) onPick(null, []); }
  });
}

// Fehlendes Modell: gut sichtbare, halbtransparente orange Box mit Kanten
function placeholder() {
  const geo = new THREE.BoxGeometry(0.6, 0.6, 0.6);
  const m = new THREE.Mesh(geo, new THREE.MeshBasicMaterial({ color: 0xff8a1f, transparent: true, opacity: 0.45, depthWrite: false }));
  const edges = new THREE.LineSegments(new THREE.EdgesGeometry(geo), new THREE.LineBasicMaterial({ color: 0xffb347 }));
  const g = new THREE.Group(); g.add(m); g.add(edges); return g;
}

function applyTransform(o, e) {
  o.position.copy(toThreePos(e.position));
  o.quaternion.copy(toThreeQuat(e.rotation));
  const sxy = (e.scale && e.scale[0]) || 1, sz = (e.scale && e.scale[1]) || 1;
  o.scale.set(sxy, sz, sxy);
}

/** items: [{ name, glb (Uint8Array|null) }], entities: [{ id, name, position, rotation, scale }] */
async function sceneLoad(items, entities, { keepCamera = false } = {}) {
  mapHide(); worldHide();
  animDispose();
  disposeObject(main); disposeObject(overlay); disposeObject(extras); main = overlay = extras = null;
  const keepSel = selectedId;
  if (tctrl) tctrl.detach();
  if (selBox) { scene.remove(selBox); selBox = null; }
  if (sceneRoot) scene.remove(sceneRoot);
  for (const it of items) {
    if (templates.has(it.name)) continue;
    if (!it.glb) { templates.set(it.name, placeholder()); continue; }
    try {
      const root = await parse(it.glb);
      prepare(root);
      templates.set(it.name, root);
    } catch { templates.set(it.name, placeholder()); }
  }
  sceneRoot = new THREE.Group();
  for (const e of entities) {
    const t = templates.get(e.name) || placeholder();
    const o = t.clone(true);
    o.userData.entityId = e.id;
    o.userData.locked = !!e.locked;
    applyTransform(o, e);
    sceneRoot.add(o);
  }
  scene.add(sceneRoot);
  if (ground) ground.visible = false;
  if (gridHelper) gridHelper.visible = false;
  hookPicking();
  ensureTransformControls();
  if (!keepCamera) fitScene();
  if (keepSel) sceneSelect(keepSel, [...pl.ids].filter((i) => entities.some((e) => e.id === i)));
  needsRender = true;
}

/** Kamera auf die Szene ausrichten – ohne Ausreißer (manche Interiors enthalten Objekte, die kilometerweit entfernt stehen). */
function fitScene() {
  if (!sceneRoot) return;
  if (yard) { yardFit(); return; }
  const objs = sceneRoot.children;
  const median = (a) => { const s = [...a].sort((x, y) => x - y); return s[s.length >> 1] || 0; };
  const mid = new THREE.Vector3(median(objs.map((o) => o.position.x)), median(objs.map((o) => o.position.y)), median(objs.map((o) => o.position.z)));
  const dist = objs.map((o) => o.position.distanceTo(mid));
  const limit = Math.max(60, median(dist) * 8);
  const box = new THREE.Box3();
  objs.forEach((o, i) => { if (dist[i] <= limit) box.expandByObject(o); });
  fitObject(sceneRoot, box);
}

function fitObject(obj, ownBox) {
  const box = ownBox || new THREE.Box3().setFromObject(obj);
  if (box.isEmpty()) return;
  const size = box.getSize(new THREE.Vector3());
  const center = box.getCenter(new THREE.Vector3());
  const radius = Math.max(size.length() / 2, 0.5);
  const dist = radius / Math.sin((camera.fov * Math.PI) / 360) * 0.7;
  camera.position.copy(center).addScaledVector(new THREE.Vector3(0.6, 0.9, 0.7).normalize(), dist);
  camera.near = Math.max(0.01, dist / 500); camera.far = dist * 40; camera.updateProjectionMatrix();
  controls.target.copy(center); controls.minDistance = 0.1; controls.maxDistance = dist * 5; controls.update();
  needsRender = true;
}

/** add: zur Auswahl dazunehmen oder wieder herausnehmen (Umschalt-Klick) */
function sceneSelect(id, add = false) {
  if (add === true && id != null) {
    if (pl.ids.has(id) && pl.ids.size > 1) { pl.ids.delete(id); if (id === selectedId) id = [...pl.ids].pop(); else id = selectedId; }
    else pl.ids.add(id);
  } else if (!Array.isArray(add)) pl.ids = new Set(id == null ? [] : [id]);
  else pl.ids = new Set([id, ...add].filter((v) => v != null));
  selectedId = id;
  plMarks();
  if (selBox) { scene.remove(selBox); selBox = null; }
  if (!sceneRoot) return;
  const o = sceneRoot.children.find((c) => c.userData.entityId === id);
  if (!o) { if (tctrl) tctrl.detach(); needsRender = true; return; }
  selBox = new THREE.BoxHelper(o, 0x3dbb84);
  scene.add(selBox);
  ensureTransformControls();
  if (pl.on && pl.mode === 'drag') tctrl.detach(); else tctrl.attach(o);
  needsRender = true;
}

function sceneFocus(id) {
  const o = sceneRoot && sceneRoot.children.find((c) => c.userData.entityId === id);
  if (!o) return;
  const box = new THREE.Box3().setFromObject(o);
  const c = box.getCenter(new THREE.Vector3());
  const r = Math.max(box.getSize(new THREE.Vector3()).length(), 0.8);
  const dir = camera.position.clone().sub(controls.target).normalize();
  controls.target.copy(c);
  camera.position.copy(c).addScaledVector(dir, r * 1.8);
  controls.update();
  needsRender = true;
}

function sceneMode(mode) {
  ensureTransformControls();
  pl.mode = mode;
  if (mode === 'drag') { tctrl.detach(); needsRender = true; return; }
  const at = sceneRoot && sceneRoot.children.find((c) => c.userData.entityId === selectedId);
  if (at && !worldActive) tctrl.attach(at);
  tctrl.setMode(mode); tctrl.setSpace(mode === 'rotate' ? 'local' : 'world'); needsRender = true; }

function sceneUpdate(id, e) {
  const o = sceneRoot && sceneRoot.children.find((c) => c.userData.entityId === id);
  if (!o) return;
  applyTransform(o, e);
  if (selBox) selBox.update();
  for (const b of pl.boxes) b.update();
  needsRender = true;
}

/** Sichtbarkeit je Objekt (z. B. Raumfilter). */
function sceneFilter(fn) {
  if (!sceneRoot) return;
  for (const o of sceneRoot.children) o.visible = fn(o.userData.entityId);
  needsRender = true;
}

/** faint: nur als zarter grauer Hinweis (Live-Editor, dort sind die eigenen Teile farbig) */
async function sceneSetCollision(buffers, visible, faint) {
  if (collisionRoot) { disposeObject(collisionRoot); collisionRoot = null; }
  if (visible && buffers && buffers.length) {
    collisionRoot = new THREE.Group();
    for (const b of buffers) {
      const r = await parse(b);
      r.traverse((c) => {
        if (!c.isMesh) return;
        c.material = new THREE.MeshBasicMaterial({ color: faint ? 0x9aa6bd : 0xff6a1a, transparent: true, opacity: faint ? 0.03 : 0.1, depthWrite: false, side: THREE.DoubleSide });
        c.add(new THREE.LineSegments(new THREE.WireframeGeometry(c.geometry), new THREE.LineBasicMaterial({ color: faint ? 0xb8c2d6 : 0xff8a3a, transparent: true, opacity: faint ? 0.16 : 0.55 })));
        c.raycast = () => {};
      });
      collisionRoot.add(r);
    }
    scene.add(collisionRoot);
  }
  needsRender = true;
}

// ================================================================ Platzieren
// Gemeinsamer Editor für Auto-Teile, MLO-Objekte und die Welt-Platzierung: direkt mit der Maus ziehen (bleibt auf Boden, Tisch,
// Wand oder Karosserie), Raster, Magnet, mehrere Objekte zusammen, Tasten. Die Bedienleiste dazu steht in placer.js.

const pl = {
  on: false, mode: 'translate', stick: 'auto', grid: 0, angle: 0, magnet: true, align: true, carry: true, ids: new Set(), boxes: [],
  commit: null, live: null, start: null, drag: null, swallow: false, cut: null, lastPick: null, hooked: false,
};

/** cfg: { commit([{ id, pos, rot }]), live(id, pos, rot), stick, grid, angle, magnet, align } oder null = aus */
function sceneEdit(cfg) {
  pl.on = !!cfg;
  pl.commit = cfg ? cfg.commit : null;
  pl.live = cfg ? cfg.live : null;
  if (!cfg) { pl.drag = null; pl.lastPick = null; sceneCut(null); sceneEditSet({ grid: 0, angle: 0 }); return; }
  plHook();
  sceneEditSet(cfg);
}

function sceneEditSet(o) {
  for (const k of ['stick', 'grid', 'angle', 'magnet', 'align', 'carry']) if (o[k] !== undefined) pl[k] = o[k];
  if (tctrl) { tctrl.setTranslationSnap(pl.grid || null); tctrl.setRotationSnap(pl.angle ? (pl.angle * Math.PI) / 180 : null); }
}

const sceneIds = () => (sceneRoot ? sceneRoot.children.map((c) => c.userData.entityId) : []);
const plFind = (id) => sceneRoot && sceneRoot.children.find((c) => c.userData.entityId === id);
/** Ausgewählte Objekte, das zuletzt angeklickte zuerst. */
function plObjs() {
  if (worldActive) return worldObj ? [worldObj] : [];
  return [selectedId, ...[...pl.ids].filter((i) => i !== selectedId)].map(plFind).filter((o) => o && !o.userData.locked);
}
function plMarks() {
  for (const b of pl.boxes) scene.remove(b);
  pl.boxes = [];
  for (const id of pl.ids) {
    const o = id !== selectedId && plFind(id);
    if (!o) continue;
    const b = new THREE.BoxHelper(o, 0x7fd8ff);
    pl.boxes.push(b); scene.add(b);
  }
}
const plSeen = (h) => !pl.cut || h.point.y <= pl.cut.constant;

/** Was auf einem Möbelstück steht oder liegt. */
function plOn(o) {
  const b = new THREE.Box3().setFromObject(o), more = [];
  if (!sceneRoot || b.max.x - b.min.x > 6 || b.max.z - b.min.z > 6) return more;
  for (const c of sceneRoot.children) {
    if (c === o || c.userData.locked || !c.visible) continue;
    const k = new THREE.Box3().setFromObject(c), m = k.getCenter(new THREE.Vector3());
    if (k.isEmpty() || m.x < b.min.x || m.x > b.max.x || m.z < b.min.z || m.z > b.max.z) continue;
    if (k.max.x - k.min.x > (b.max.x - b.min.x) * 1.1 + 0.05 || k.max.z - k.min.z > (b.max.z - b.min.z) * 1.1 + 0.05) continue;
    if (k.min.y > b.min.y + 0.15 && k.min.y < b.max.y + 0.06) more.push(c);
  }
  return more;
}
/** Auswahl in Ausgangslage; was darauf steht, kommt mit. */
function plStart() { return [...new Set([...plObjs(), ...(pl.carry && !worldActive ? plObjs().flatMap(plOn) : [])])].map((o) => ({ o, p: o.position.clone(), q: o.quaternion.clone() })); }
/** Die übrigen Objekte machen die Bewegung des ersten mit. */
function plFollow() {
  const s = pl.start;
  if (!s || !s.length) return;
  const a = s[0], turn = a.o.quaternion.clone().multiply(a.q.clone().invert());
  for (const b of s.slice(1)) {
    b.o.position.copy(b.p).sub(a.p).applyQuaternion(turn).add(a.o.position);
    b.o.quaternion.copy(turn).multiply(b.q);
  }
  for (const b of pl.boxes) b.update();
  if (selBox) selBox.update();
  if (pl.live && !worldActive) pl.live(a.o.userData.entityId, toGtaPos(a.o.position), toGtaQuat(a.o.quaternion));
  needsRender = true;
}
function plCommit() {
  const s = pl.start || [];
  pl.start = null;
  if (worldActive) { if (worldObj && worldOnChange) worldOnChange(worldGta(worldObj)); return; }
  const list = s.filter((b) => b.o.position.distanceTo(b.p) > 1e-5 || Math.abs(b.o.quaternion.dot(b.q)) < 1 - 1e-9)
    .map((b) => ({ id: b.o.userData.entityId, pos: toGtaPos(b.o.position), rot: toGtaQuat(b.o.quaternion) }));
  if (list.length && pl.commit) pl.commit(list);
}
/** Änderung ohne Maus: fn verschiebt/dreht das erste Objekt, der Rest zieht mit. */
function plChange(fn) {
  const objs = plObjs();
  if (!objs.length) return false;
  pl.start = plStart();
  if (fn(objs[0]) === false) { pl.start = null; return false; }
  plFollow(); plCommit();
  return true;
}

/** Kasten um das Objekt in seinen eigenen Achsen (Meter, Größe schon eingerechnet). */
function plBox(o) {
  const keepP = o.position.clone(), keepQ = o.quaternion.clone();
  o.position.set(0, 0, 0); o.quaternion.identity(); o.updateMatrixWorld(true);
  const b = new THREE.Box3().setFromObject(o);
  o.position.copy(keepP); o.quaternion.copy(keepQ); o.updateMatrixWorld(true);
  return b;
}
function plCorners(b, q) {
  const r = [];
  for (let i = 0; i < 8; i++) r.push(new THREE.Vector3(i & 1 ? b.max.x : b.min.x, i & 2 ? b.max.y : b.min.y, i & 4 ? b.max.z : b.min.z).applyQuaternion(q));
  return r;
}

const plRay = new THREE.Raycaster();
/** Erster Treffer der Umgebung; ok(Richtung der Fläche) wählt aus. */
function plCast(from, dir, far, ok) {
  const root = worldActive ? worldRoot : sceneRoot;
  if (!root) return null;
  const skip = new Set([...plObjs(), ...(pl.start || []).map((s) => s.o)]);
  plRay.set(from, dir); plRay.near = 0; plRay.far = far;
  for (const h of plRay.intersectObjects(root.children.filter((c) => c.visible && !skip.has(c)), true)) {
    if (!h.face || !h.object.isMesh || !plSeen(h)) continue;
    const n = h.face.normal.clone().transformDirection(h.object.matrixWorld);
    if (n.dot(dir) > 0) n.negate();
    if (!ok || ok(n)) return { point: h.point, n, distance: h.distance };
  }
  return null;
}
const plDown = new THREE.Vector3(0, -1, 0);
const plSupport = (x, y, z) => plCast(new THREE.Vector3(x, y, z), plDown, 400, (n) => n.y > 0.6);

function plBegin(e) {
  const objs = plObjs();
  if (!objs.length) return null;
  const el = renderer.domElement, r = el.getBoundingClientRect();
  const ndc = (cx, cy) => new THREE.Vector2(((cx - r.left) / r.width) * 2 - 1, -((cy - r.top) / r.height) * 2 + 1);
  const ray = new THREE.Raycaster(); ray.setFromCamera(ndc(e.clientX, e.clientY), camera);
  // Nur wenn das Objekt unter der Maus wirklich ausgewählt ist – sonst dreht sich wie gewohnt die Ansicht
  const all = worldActive ? [worldObj, ...worldRoot.children] : sceneRoot.children;
  const hit = ray.intersectObjects(all.filter((c) => c.visible), true).filter((h) => h.object.isMesh && plSeen(h))[0];
  if (!hit) return null;
  let top = hit.object;
  while (top && !all.includes(top)) top = top.parent;
  if (!objs.includes(top)) return null;
  const o = objs[0], box = plBox(o), size = box.getSize(new THREE.Vector3());
  if (!worldActive && Math.max(size.x, size.z) > 12) return null;       // Gebäudehülle: nur mit den Pfeilen
  const corners = plCorners(box, o.quaternion);
  const low = Math.min(...corners.map((c) => c.y)), c = box.getCenter(new THREE.Vector3()).applyQuaternion(o.quaternion);
  const mid = c.clone().add(o.position);
  pl.start = plStart();
  let stick = worldActive ? 'floor' : pl.stick;
  if (stick === 'auto') {
    const s = plSupport(mid.x, o.position.y + low + 0.3, mid.z);
    if (s && Math.abs(s.point.y - o.position.y - low) < 0.25) stick = 'floor';
    else {
      const reach = Math.max(size.x, size.z) / 2 + 0.25;
      stick = [0, 1, 2, 3].some((i) => plCast(mid, new THREE.Vector3(i === 0 ? 1 : i === 1 ? -1 : 0, 0, i === 2 ? 1 : i === 3 ? -1 : 0).applyQuaternion(o.quaternion).setY(0).normalize(), reach, (n) => Math.abs(n.y) < 0.5)) ? 'wall' : 'free';
    }
  }
  const at = mid.clone().project(camera), m = ndc(e.clientX, e.clientY);
  const d = { stick, box, low: worldActive ? 0 : low, grab: hit.point.clone(), off: new THREE.Vector2(at.x - m.x, at.y - m.y), ndc, x: e.clientX, y: e.clientY, moved: false, wheel: 0, base: null, queued: null };
  if (stick === 'wall' || stick === 'body') d.base = plTouch(d, m);
  return d;
}

/** Punkt auf Wand oder Karosserie unter der Mausposition und die Lage des Objekts, das dort anliegt. */
function plTouch(d, m) {
  const o = pl.start[0], ray = new THREE.Raycaster();
  ray.setFromCamera(m.clone().add(d.off), camera);
  const h = plCast(ray.ray.origin, ray.ray.direction, 400, d.stick === 'wall' ? (n) => Math.abs(n.y) < 0.5 : null);
  if (!h) return null;
  const n = h.n.clone();
  if (d.stick === 'wall') n.setY(0).normalize();
  const q = o.q.clone();
  if (pl.align || d.stick === 'wall') {
    let from = d.base ? d.base.n : null;
    if (!from) {
      // Wo liegt es jetzt an? Sonst zeigt die Vorderseite (GTA: -Y) von der Fläche weg
      const mid = d.box.getCenter(new THREE.Vector3()).applyQuaternion(o.q).add(o.p);
      const near = plCast(mid, n.clone().negate(), d.box.getSize(new THREE.Vector3()).length() / 2 + 0.2, null);
      from = near ? n : d.stick === 'wall' ? new THREE.Vector3(0, 0, 1).applyQuaternion(o.q).setY(0).normalize() : n;
    }
    if (from.lengthSq() > 0.5) {
      const turn = d.stick === 'wall'
        ? new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 1, 0), Math.atan2(n.x, n.z) - Math.atan2(from.x, from.z))
        : new THREE.Quaternion().setFromUnitVectors(from, n);
      q.premultiply(turn);
    }
  }
  const cs = plCorners(d.box, q), c = d.box.getCenter(new THREE.Vector3()).applyQuaternion(q);
  const min = Math.min(...cs.map((v) => v.dot(n)));
  return { n, q, p: h.point.clone().sub(c).addScaledVector(n, c.dot(n) - min) };
}

function plSnap(v, free) {
  if (!pl.grid || free) return;
  const org = worldActive ? toThreePos(worldOrigin) : new THREE.Vector3();
  for (const a of ['x', 'z']) v[a] = Math.round((v[a] + org[a]) / pl.grid) * pl.grid - org[a];
}

/** Bündig an Wände und Nachbarn, wenn die Lücke klein ist. */
function plMagnet(o, box) {
  const mid = box.getCenter(new THREE.Vector3()).applyQuaternion(o.quaternion).add(o.position), size = box.getSize(new THREE.Vector3());
  for (const a of ['x', 'z']) {
    let best = null;
    for (const s of [1, -1]) {
      const dir = new THREE.Vector3(a === 'x' ? s : 0, 0, a === 'z' ? s : 0).applyQuaternion(o.quaternion);
      if (Math.abs(dir.y) > 0.1) continue;
      dir.setY(0).normalize();
      const h = plCast(mid, dir, size[a] / 2 + 0.12, (n) => n.dot(dir) < -0.98);
      const gap = h ? h.distance - size[a] / 2 : null;
      if (gap !== null && gap > -0.1 && (!best || Math.abs(gap) < Math.abs(best.gap))) best = { gap, dir };
    }
    if (best) { o.position.addScaledVector(best.dir, best.gap); mid.addScaledVector(best.dir, best.gap); }
  }
}

function plMove() {
  const d = pl.drag;
  if (!d || !d.queued || !pl.start || !pl.start.length) return;
  const e = d.queued; d.queued = null;
  const s = pl.start[0], o = s.o, m = d.ndc(e.x, e.y);
  if (d.stick === 'wall' || d.stick === 'body') {
    const t = plTouch(d, m);
    if (!t) return;
    // Kleinen Abstand vom Anfang behalten (z. B. leicht in die Karosserie eingelassen)
    const rest = d.base ? s.p.clone().sub(d.base.p) : new THREE.Vector3();
    const deep = d.base ? rest.dot(d.base.n) : 0;
    o.quaternion.copy(t.q); o.position.copy(t.p);
    if (rest.length() < 0.3) { if (d.stick === 'body') o.position.addScaledVector(t.n, deep); }
    if (d.stick === 'body' && pl.grid && !e.ctrl) for (const a of ['x', 'z']) o.position[a] = Math.round(o.position[a] / pl.grid) * pl.grid;
    if (d.stick === 'wall' && pl.grid && !e.ctrl) o.position.y = Math.round(o.position.y / pl.grid) * pl.grid;
  } else {
    const ray = new THREE.Raycaster(); ray.setFromCamera(m, camera);
    const on = new THREE.Vector3();
    if (Math.abs(ray.ray.direction.y) < 0.03 || !ray.ray.intersectPlane(new THREE.Plane(new THREE.Vector3(0, 1, 0), -d.grab.y), on)) return;
    if (on.distanceTo(d.grab) > (worldActive ? 400 : 60)) return;
    o.quaternion.copy(s.q);
    o.position.set(s.p.x + on.x - d.grab.x, o.position.y, s.p.z + on.z - d.grab.z);
    plSnap(o.position, e.ctrl);
    if (d.stick === 'floor') {
      const c = d.box.getCenter(new THREE.Vector3()).applyQuaternion(o.quaternion).add(o.position);
      const up = plSupport(worldActive ? o.position.x : c.x, o.position.y + d.low + (worldActive ? 6 : yard ? 2.2 : 1.1), worldActive ? o.position.z : c.z);
      if (up) o.position.y = up.point.y - d.low;
    }
  }
  if (d.wheel) o.quaternion.premultiply(new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 1, 0), d.wheel));
  if (pl.magnet && !worldActive && !pl.grid && !e.ctrl && d.stick === 'floor') plMagnet(o, d.box);
  plFollow();
  if (worldActive && worldOnChange) worldOnChange(worldGta(worldObj));
}

function plHook() {
  if (pl.hooked || !renderer) return;
  pl.hooked = true;
  const el = renderer.domElement;
  const ready = (e) => !live && e.button === 0 && !e.shiftKey && ((worldActive && worldObj && worldMode === 'drag') || (!worldActive && pl.on && pl.mode === 'drag' && sceneRoot));
  el.addEventListener('pointerdown', (e) => {
    pl.swallow = false;
    if (!ready(e)) return;
    const d = plBegin(e);
    if (!d) return;
    pl.drag = d;
    controls.enabled = false;
    try { el.setPointerCapture(e.pointerId); } catch { /* künstlicher Zeiger */ }
  }, true);
  el.addEventListener('pointermove', (e) => {
    const d = pl.drag;
    if (!d) return;
    if (!d.moved && Math.abs(e.clientX - d.x) + Math.abs(e.clientY - d.y) < 5) return;
    d.moved = true; pl.swallow = true;
    const first = !d.queued;
    d.queued = { x: e.clientX, y: e.clientY, ctrl: e.ctrlKey };
    d.last = d.queued;
    if (first) requestAnimationFrame(plMove);
  }, true);
  const end = () => {
    const d = pl.drag;
    if (!d) return;
    plMove();
    pl.drag = null;
    controls.enabled = true;
    if (d.moved) { plCommit(); setTimeout(() => { pl.swallow = false; }, 0); } else pl.start = null;
  };
  el.addEventListener('pointerup', end, true);
  el.addEventListener('pointercancel', end, true);
  // Beim Ziehen dreht das Mausrad das Objekt
  el.addEventListener('wheel', (e) => {
    const d = pl.drag;
    if (!d) return;
    e.preventDefault(); e.stopImmediatePropagation();
    d.moved = true; pl.swallow = true;
    d.wheel += (Math.sign(e.deltaY) * (pl.angle || 15) * Math.PI) / 180;
    d.queued = d.last || { x: d.x, y: d.y, ctrl: false };
    requestAnimationFrame(plMove);
  }, { capture: true, passive: false });
}

/** Mit den Pfeiltasten: rechts/vor aus Sicht der Kamera, auf die nächste Achse gelegt; hoch = Höhe. */
function sceneNudge(right, fwd, up, step) {
  const f = controls.target.clone().sub(camera.position).setY(0);
  const ahead = Math.abs(f.x) > Math.abs(f.z) ? new THREE.Vector3(Math.sign(f.x) || 1, 0, 0) : new THREE.Vector3(0, 0, Math.sign(f.z) || -1);
  const side = new THREE.Vector3(-ahead.z, 0, ahead.x);
  return plChange((o) => { o.position.addScaledVector(side, right * step).addScaledVector(ahead, fwd * step); o.position.y += up * step; });
}
/** Drehen um die Hochachse, alle zusammen um das zuletzt gewählte Objekt. */
function sceneTurn(deg) { return plChange((o) => { o.quaternion.premultiply(new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 1, 0), (deg * Math.PI) / 180)); }); }
/** Auf die Fläche darunter stellen. */
function sceneDrop() {
  return plChange((o) => {
    const b = plBox(o), low = Math.min(...plCorners(b, o.quaternion).map((c) => c.y)), c = b.getCenter(new THREE.Vector3()).applyQuaternion(o.quaternion).add(o.position);
    const h = plSupport(c.x, o.position.y + low + 0.5, c.z) || plSupport(c.x, c.y + 0.5, c.z);
    if (!h) return false;
    o.position.y = h.point.y - low;
  });
}
/** Mit der Rückseite (GTA: +Y) an die Wand, sonst an die nächste. */
function sceneToWall() {
  return plChange((o) => {
    const b = plBox(o), size = b.getSize(new THREE.Vector3()), c = b.getCenter(new THREE.Vector3()).applyQuaternion(o.quaternion).add(o.position);
    let best = null;
    for (const [i, v] of [[0, 0, -1], [1, 0, 0], [-1, 0, 0], [0, 0, 1]].entries()) {
      const dir = new THREE.Vector3(...v).applyQuaternion(o.quaternion).setY(0).normalize();
      const h = plCast(c, dir, 15, (n) => Math.abs(n.y) < 0.3);
      if (!h) continue;
      const gap = h.distance - (v[0] ? size.x : size.z) / 2, cost = i ? gap * 2.5 + 0.5 : gap;
      if (!best || cost < best.cost) best = { cost, gap, dir };
    }
    if (!best) return false;
    o.position.addScaledVector(best.dir, best.gap);
  });
}
/** Objekt und alles, was darauf steht oder liegt. */
function sceneStack(id) {
  const o = plFind(id);
  if (!o) return;
  const more = plOn(o).map((c) => c.userData.entityId);
  sceneSelect(id, more);
  return more.length;
}

/** Blickrichtung: oben, vorne, hinten, links, rechts – auf die Auswahl oder die ganze Szene. */
function sceneView(side) {
  if (!sceneRoot) return;
  const objs = plObjs(), box = new THREE.Box3();
  if (objs.length) for (const o of objs) box.expandByObject(o); else { fitScene(); box.setFromCenterAndSize(controls.target, new THREE.Vector3(1, 1, 1)); }
  const c = box.getCenter(new THREE.Vector3());
  const dist = objs.length ? Math.max(box.getSize(new THREE.Vector3()).length() * 1.8, 3) : camera.position.distanceTo(controls.target);
  const dir = { oben: [0, 1, 0.001], vorne: [0, 0.12, -1], hinten: [0, 0.12, 1], links: [-1, 0.12, 0], rechts: [1, 0.12, 0] }[side];
  controls.target.copy(c);
  camera.position.copy(c).addScaledVector(new THREE.Vector3(...dir).normalize(), dist);
  controls.update();
  needsRender = true;
}
/** Alles über dieser Höhe (GTA-Z) wegschneiden, damit man von oben in den Raum sieht. */
function sceneCut(z) {
  pl.cut = z == null ? null : new THREE.Plane(new THREE.Vector3(0, -1, 0), z);
  if (renderer) renderer.clippingPlanes = pl.cut ? [pl.cut] : [];
  needsRender = true;
}
/** Höhenbereich der sichtbaren Szene. */
function sceneRange() {
  if (!sceneRoot) return [0, 3];
  const box = new THREE.Box3();
  for (const o of sceneRoot.children) if (o.visible) box.expandByObject(o);
  return box.isEmpty() ? [0, 3] : [box.min.y, box.max.y];
}

function sceneOn(pick, moved) { sceneEdit(null); onPick = pick; onMoved = moved; }

// ================================================================ Animationsmodus
// Freemode-Körper als Skin-Modell (Bones mit userData.tag), YCD-Spuren werden als AnimationClip abgespielt.
// Laufweg (Mover) bewegt eine Hülle um das Modell; die Kamera kann mitlaufen.

const animClock = { last: performance.now(), getDelta() { const n = performance.now(), d = (n - this.last) / 1000; this.last = n; return d; } };
let animRig = null, animWrap = null, animMixer = null, animAction = null, animOnTick = null;
let animFollow = true, animDuration = 0, animLoop = true;
const animBones = new Map();          // tag -> Bone
const animBind = new Map();           // Bone -> {p,q,s}
const animLastWrap = new THREE.Vector3();

function animDispose() {
  if (animMixer) { animMixer.stopAllAction(); animMixer = null; }
  animAction = null;
  if (animWrap) { disposeObject(animWrap); animWrap = null; }
  if (holdCtrl) holdCtrl.detach();
  held = null; holdSeq++;
  animRig = null; animBones.clear(); animBind.clear();
}

/** Lädt das Rig (GLB mit Skelett). Bleibt geladen, bis ein anderes Modell kommt. */
async function animLoadRig(buffer, { keepCamera = false } = {}) {
  mapHide(); worldHide();
  sceneClear();
  disposeObject(main); disposeObject(overlay); disposeObject(extras); main = overlay = extras = null;
  animDispose();
  const root = await parse(buffer);
  animDispose();   // inzwischen kann ein zweiter Aufruf fertig geworden sein, sonst stehen zwei Figuren da
  prepare(root);
  root.traverse((c) => {
    if (c.isSkinnedMesh) c.frustumCulled = false;
    if (c.isBone && c.userData && c.userData.tag !== undefined) {
      animBones.set(c.userData.tag, c);
      animBind.set(c, { p: c.position.clone(), q: c.quaternion.clone(), s: c.scale.clone() });
    }
  });
  animWrap = new THREE.Group();
  animWrap.add(root);
  scene.add(animWrap);
  animRig = root;
  // Auf den Boden stellen (Grundpose)
  root.updateMatrixWorld(true);
  root.traverse((c) => { if (c.isSkinnedMesh) { c.skeleton.update(); c.computeBoundingBox && c.computeBoundingBox(); } });
  const box = new THREE.Box3().setFromObject(root);
  if (!box.isEmpty()) root.position.y = -box.min.y;
  animMixer = new THREE.AnimationMixer(animWrap);
  if (!keepCamera) fit(animWrap);
  needsRender = true;
}

function animResetPose() {
  for (const [b, v] of animBind) { b.position.copy(v.p); b.quaternion.copy(v.q); b.scale.copy(v.s); }
  if (animWrap) { animWrap.position.set(0, 0, 0); animWrap.quaternion.identity(); }
  animLastWrap.set(0, 0, 0);
}

function b64f(s) {
  const bin = atob(s);
  const u = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) u[i] = bin.charCodeAt(i);
  return new Float32Array(u.buffer);
}

/** sample: Ergebnis von anim.sample. mover: Laufweg mitbewegen. Gibt Anzahl gefundener Bones zurück. */
function animSetClip(sample, { mover = true, play = true } = {}) {
  if (!animMixer) return 0;
  animMixer.stopAllAction();
  if (animAction) animMixer.uncacheAction(animAction.getClip());
  animAction = null;
  animResetPose();
  const n = sample.frames;
  const dur = Math.max(sample.duration, 1e-3);
  const times = new Float32Array(n);
  for (let k = 0; k < n; k++) times[k] = (dur * k) / (n - 1);
  const tracks = [];
  let matched = 0;
  for (const t of sample.tracks) {
    const data = b64f(t.data);
    if (t.type === 'mt' || t.type === 'mr') {
      if (!mover || t.bone !== 0) continue;
      if (t.type === 'mt') {
        const v = new Float32Array(n * 3);
        for (let k = 0; k < n; k++) { v[k * 3] = data[k * 3]; v[k * 3 + 1] = data[k * 3 + 2]; v[k * 3 + 2] = -data[k * 3 + 1]; }
        tracks.push(new THREE.VectorKeyframeTrack(`${animWrap.uuid}.position`, times, v));
      } else {
        const q = new Float32Array(n * 4);
        for (let k = 0; k < n; k++) { q[k * 4] = data[k * 4]; q[k * 4 + 1] = data[k * 4 + 2]; q[k * 4 + 2] = -data[k * 4 + 1]; q[k * 4 + 3] = data[k * 4 + 3]; }
        tracks.push(new THREE.QuaternionKeyframeTrack(`${animWrap.uuid}.quaternion`, times, q));
      }
      continue;
    }
    const bone = animBones.get(t.bone);
    if (!bone) continue;
    matched++;
    if (t.type === 'r' && data.length === n * 4) tracks.push(new THREE.QuaternionKeyframeTrack(`${bone.uuid}.quaternion`, times, data));
    else if (t.type === 't' && data.length === n * 3) tracks.push(new THREE.VectorKeyframeTrack(`${bone.uuid}.position`, times, data));
  }
  const clip = new THREE.AnimationClip(sample.name || 'clip', dur, tracks);
  animAction = animMixer.clipAction(clip);
  animDuration = dur;
  animAction.setLoop(animLoop ? THREE.LoopRepeat : THREE.LoopOnce, Infinity);
  animAction.clampWhenFinished = true;
  animAction.play();
  animAction.paused = !play;
  animMixer.update(0);
  animLastWrap.copy(animWrap.position);
  needsRender = true;
  return matched;
}

function animStep(dt) {
  animMixer.update(dt);
  if (animFollow && animWrap) {
    const d = animWrap.position.clone().sub(animLastWrap);
    if (d.lengthSq() > 0) { camera.position.add(d); controls.target.add(d); }
  }
  if (animWrap) animLastWrap.copy(animWrap.position);
  if (!animLoop && animAction.time >= animDuration - 1e-4) animAction.paused = true;
  needsRender = true;
  if (animOnTick) animOnTick(animState());
}

function animState() {
  return { time: animAction ? animAction.time : 0, duration: animDuration, playing: !!(animAction && !animAction.paused) };
}

function animPlay(on) {
  if (!animAction) return;
  if (on && !animLoop && animAction.time >= animDuration - 1e-3) { animAction.time = 0; animResetWrap(); }
  animAction.paused = !on;
  animClock.getDelta();
  if (animOnTick) animOnTick(animState());
}
function animResetWrap() { animMixer.update(0); if (animWrap) animLastWrap.copy(animWrap.position); }
function animSeek(t) {
  if (!animAction) return;
  animAction.time = Math.max(0, Math.min(t, animDuration));
  animMixer.update(0);
  if (animWrap) {
    const d = animWrap.position.clone().sub(animLastWrap);
    if (animFollow && d.lengthSq() > 0) { camera.position.add(d); controls.target.add(d); }
    animLastWrap.copy(animWrap.position);
  }
  needsRender = true;
  if (animOnTick) animOnTick(animState());
}
function animSpeed(s) { if (animMixer) animMixer.timeScale = s; }
function animSetLoop(on) {
  animLoop = on;
  if (animAction) { animAction.setLoop(on ? THREE.LoopRepeat : THREE.LoopOnce, Infinity); animAction.clampWhenFinished = true; }
}
function animSetFollow(on) { animFollow = on; }
function animOn(fn) { animOnTick = fn; }
function animHasRig() { return !!animRig; }
function animFit() { if (animWrap) { fit(animWrap); } }

// ---------------------------------------------------------------- Gegenstand in der Hand
// Die Knochen des Körpers liegen in GTA-Achsen, das Objekt (GLB) in Three-Achsen – deshalb steckt es in einer um 90° gedrehten Hülle.
// Winkel wie bei AttachEntityToEntity: Reihenfolge 2 = 'ZXY', Reihenfolge 1 (Emote-Scripts) = 'YZX'.
let held = null, holdCtrl = null, holdSeq = 0;
const turnQuat = (r, order) => new THREE.Quaternion().setFromEuler(new THREE.Euler(...r.map((a) => (a * Math.PI) / 180), order));
const turnAngles = (q, order) => { const e = new THREE.Euler().setFromQuaternion(q, order); return [e.x, e.y, e.z].map((a) => (a * 180) / Math.PI); };
const turnOrder = (r, from, to) => turnAngles(turnQuat(r, from), to);

/** cfg: { key, glb, bone, pos, rot, tool: 'translate' | 'rotate' | null, onChange(pos, rot) } oder null = weg. */
async function animHold(cfg) {
  const my = ++holdSeq;
  const bone = cfg && animBones.get(cfg.bone);
  if (!bone) { if (held) { if (holdCtrl) holdCtrl.detach(); held.group.removeFromParent(); disposeObject(held.group); held = null; needsRender = true; } return false; }
  if (!held || held.key !== cfg.key) {
    const root = await parse(cfg.glb);
    if (my !== holdSeq || !animRig) { disposeObject(root); return true; }
    prepare(root);
    if (held) { if (holdCtrl) holdCtrl.detach(); held.group.removeFromParent(); disposeObject(held.group); }
    const inner = new THREE.Group(), group = new THREE.Group();
    inner.rotation.x = Math.PI / 2; inner.add(root); group.add(inner);
    held = { key: cfg.key, group };
  }
  held.onChange = cfg.onChange;
  if (held.group.parent !== bone) bone.add(held.group);
  if (!(holdCtrl && holdCtrl.dragging)) { held.group.position.set(...cfg.pos); held.group.quaternion.copy(turnQuat(cfg.rot, 'ZXY')); }
  if (cfg.tool) {
    if (!holdCtrl) {
      holdCtrl = new TransformControls(camera, renderer.domElement);
      holdCtrl.setSize(0.55); holdCtrl.setSpace('local');
      scene.add(holdCtrl.getHelper ? holdCtrl.getHelper() : holdCtrl);
      let resume = false;
      holdCtrl.addEventListener('change', () => { needsRender = true; });
      // Beim Ziehen anhalten, sonst läuft die Hand unter der Maus weg
      holdCtrl.addEventListener('mouseDown', () => { resume = !!(animAction && !animAction.paused); if (resume) animPlay(false); });
      holdCtrl.addEventListener('mouseUp', () => { if (resume) animPlay(true); });
      holdCtrl.addEventListener('dragging-changed', (e) => { controls.enabled = !e.value; });
      holdCtrl.addEventListener('objectChange', () => { if (held && held.onChange) held.onChange(held.group.position.toArray(), turnAngles(held.group.quaternion, 'ZXY')); needsRender = true; });
    }
    holdCtrl.setMode(cfg.tool); holdCtrl.attach(held.group);
  } else if (holdCtrl) holdCtrl.detach();
  needsRender = true;
  return true;
}

// ================================================================ Kartenmodus
// Radar-Karte von GTA (echte Weltkoordinaten, flach bei y = 0). Draufsicht, Norden oben, Klick wählt eine Position.

let mapPinObj = null, mapPinList = [], mapPinPick = null, mapPinHover = null;
// ================================================================ Karte draußen
// Szenenmodus mitten in der GTA-Welt: eigene Objekte beweglich, die Umgebung gesperrt. Lagen sind relativ zum gewählten Ort (Genauigkeit).

let yard = null;
/** Leere Szene mit Himmel; danach yardAdd / yardEnv. */
async function yardShow() {
  await sceneLoad([], [], { keepCamera: true });
  const sun = scene.children.find((o) => o.isDirectionalLight && o.castShadow);
  yard = { bg: scene.background, near: camera.near, far: camera.far, minD: controls.minDistance, maxD: controls.maxDistance, maxPolar: controls.maxPolarAngle, sun, tap: null, any: false };
  if (sun) sun.castShadow = false;
  scene.background = new THREE.Color('#8fa9c4');
  camera.near = 0.2; camera.far = 5000; camera.updateProjectionMatrix();
  controls.minDistance = 0.5; controls.maxDistance = 1200; controls.maxPolarAngle = Math.PI * 0.495;
  needsRender = true;
}
function yardHide() {
  if (!yard) return;
  const y = yard; yard = null;
  if (y.sun) y.sun.castShadow = true;
  scene.background = y.bg; camera.near = y.near; camera.far = y.far; camera.updateProjectionMatrix();
  controls.minDistance = y.minD; controls.maxDistance = y.maxD; controls.maxPolarAngle = y.maxPolar;
  renderer.domElement.style.cursor = '';
  sceneClear();
}
const yardHas = (name) => templates.has(name);
/** Eigene Objekte dazustellen; glb nur beim ersten Mal nötig, ohne Modell steht ein Platzhalter da. */
async function yardAdd(name, glb, entities) {
  const y = yard; if (!y) return;
  if (!templates.has(name)) {
    let t = null;
    if (glb) try { t = await parse(glb); prepare(t); } catch { t = null; }
    if (yard !== y) return;
    if (!templates.has(name)) templates.set(name, t || placeholder());
  }
  for (const e of entities) {
    if (plFind(e.id)) continue;
    const o = templates.get(name).clone(true); o.userData.entityId = e.id; applyTransform(o, e); sceneRoot.add(o);
  }
  needsRender = true;
}
function yardRemove(ids) {
  if (!yard || !sceneRoot) return;
  const gone = new Set(ids);
  if (gone.has(selectedId) || [...pl.ids].some((i) => gone.has(i))) sceneSelect(null);
  for (const o of sceneRoot.children.filter((c) => gone.has(c.userData.entityId))) sceneRoot.remove(o);
  needsRender = true;
}
/** GTA-Umgebung: Modell bleibt für alle Ansichten im Speicher (wie bei der Welt-Platzierung). */
async function yardEnv(name, glb, entities) {
  const y = yard; if (!y) return;
  let t = worldTemplates.get(name);
  if (!t && glb) {
    try { t = await parse(glb); t.traverse((c) => { if (c.isMesh) { c.castShadow = false; c.receiveShadow = false; } }); worldTemplates.set(name, t); } catch { return; }
  }
  if (!t || yard !== y) return;
  for (const e of entities) {
    const o = t.clone(true); o.userData.entityId = e.id; o.userData.locked = true; o.userData.env = e; applyTransform(o, e); o.visible = !e.hidden; sceneRoot.add(o);
  }
  needsRender = true;
}
function yardVisible(id, on) { const o = plFind(id); if (o) { o.visible = on; needsRender = true; } }
/** fn({ id, env, pos, size, shift }) bekommt den nächsten Klick; any: auch auf eigene Objekte. null = wieder auswählen. */
function yardTap(fn, any = false) { if (!yard) return; yard.tap = fn; yard.any = any; renderer.domElement.style.cursor = fn ? 'crosshair' : ''; }
/** Boden unter einem Punkt (GTA-Lage, Suche ab etwas darüber) oder null */
function yardGround(pos, above = 3) {
  if (!sceneRoot) return null;
  sceneRoot.updateMatrixWorld();
  const from = toThreePos(pos); from.y += above;
  const keep = pl.ids, sel = selectedId; pl.ids = new Set(); selectedId = null;
  try { const h = plSupport(from.x, from.y, from.z); return h ? toGtaPos(h.point) : null; } finally { pl.ids = keep; selectedId = sel; }
}
/** Unterkante eines Objekts unter seinem Ursprung (m) – damit Neues auf statt im Boden steht. */
function yardLow(name, rot = [0, 0, 0, 1]) {
  const t = templates.get(name); if (!t) return 0;
  const o = t.clone(true); o.scale.set(1, 1, 1); return Math.min(...plCorners(plBox(o), toThreeQuat(rot)).map((c) => c.y));
}
function yardSize(name) { const t = templates.get(name); if (!t) return [1, 1, 1]; const s = plBox(t.clone(true)).getSize(new THREE.Vector3()); return [s.x, s.z, s.y]; }
/** Kamera: auf Punkt (GTA-Lage) schauen, dist m entfernt – aus einer Richtung, in der kein Gebäude im Weg steht */
function yardLook(pos, dist = 25) {
  const c = toThreePos(pos), eye = c.clone(); eye.y += 1.2; let best = null;
  if (sceneRoot) sceneRoot.updateMatrixWorld();
  for (const up of [0.45, 0.8, 1.6]) for (let i = 0; i < 8 && !(best && best.free >= 1); i++) {
    const a = 0.63 + (i * Math.PI) / 4, d = new THREE.Vector3(Math.sin(a), up, Math.cos(a)).normalize(), hit = yard && sceneRoot ? plCast(eye, d, dist * 1.3) : null, free = hit ? hit.distance / (dist * 1.3) : 1;
    if (!best || free > best.free + 0.05) best = { d, free };
  }
  controls.target.copy(c); camera.position.copy(c).addScaledVector(best.d, best.free >= 1 ? dist : Math.max(3, Math.min(dist, dist * 1.3 * best.free * 0.9))); controls.update(); needsRender = true;
  if (yard) yard.seen = camera.position.clone();
}
/** Hat der Nutzer die Kamera seit dem letzten yardLook bewegt? */
const yardMoved = () => !!(yard && yard.seen && yard.seen.distanceTo(camera.position) > 0.5);
const yardCenter = () => toGtaPos(controls.target);
function yardFit() {
  const own = sceneRoot.children.filter((o) => !o.userData.env), box = new THREE.Box3();
  for (const o of own) box.expandByObject(o);
  if (box.isEmpty()) { yardLook([0, 0, controls.target.y], 45); return; }
  const c = box.getCenter(new THREE.Vector3()), r = Math.min(400, Math.max(4, box.getSize(new THREE.Vector3()).length() / 2));
  yardLook(toGtaPos(c), r * 2.2);
}

let mapRoot = null, mapActive = false, mapMarker = null, mapOnPick = null, mapSaved = null, mapHooked = false;

async function mapShow(buffer, { center = [0, 0], height = 9000 } = {}) {
  isleHide(); worldHide();
  sceneClear();
  disposeObject(main); disposeObject(overlay); disposeObject(extras); main = overlay = extras = null;
  if (!mapRoot) {
    mapRoot = await parse(buffer);
    mapRoot.traverse((c) => { if (c.isMesh) { c.material = new THREE.MeshBasicMaterial({ vertexColors: true, side: THREE.DoubleSide }); } });
  }
  if (!mapRoot.parent) scene.add(mapRoot);
  if (!mapActive) {
    mapSaved = { bg: scene.background, near: camera.near, far: camera.far, rot: controls.enableRotate, left: controls.mouseButtons.LEFT, ssp: controls.screenSpacePanning, maxPolar: controls.maxPolarAngle, minD: controls.minDistance, maxD: controls.maxDistance };
  }
  mapActive = true;
  scene.background = new THREE.Color('#29445e');
  if (ground) ground.visible = false;
  if (gridHelper) gridHelper.visible = false;
  controls.enableRotate = false;
  controls.mouseButtons.LEFT = THREE.MOUSE.PAN;
  controls.screenSpacePanning = true;
  controls.minDistance = 30; controls.maxDistance = 16000;
  camera.near = 1; camera.far = 60000; camera.updateProjectionMatrix();
  mapFocus(center[0], center[1], height);
  hookMapPick();
  needsRender = true;
}

function mapFocus(x, y, height) {
  const h = height || camera.position.y || 3000;
  controls.target.set(x, 0, -y);
  camera.position.set(x, h, -y + 0.001);
  controls.update();
  needsRender = true;
}

function mapHide() {
  isleHide();
  if (!mapActive) return;
  mapActive = false;
  if (mapRoot && mapRoot.parent) scene.remove(mapRoot);
  if (mapMarker) { scene.remove(mapMarker); mapMarker = null; }
  mapPins(null);
  if (mapSaved) {
    scene.background = mapSaved.bg; camera.near = mapSaved.near; camera.far = mapSaved.far; camera.updateProjectionMatrix();
    controls.enableRotate = mapSaved.rot; controls.mouseButtons.LEFT = mapSaved.left; controls.screenSpacePanning = mapSaved.ssp;
    controls.maxPolarAngle = mapSaved.maxPolar; controls.minDistance = mapSaved.minD; controls.maxDistance = mapSaved.maxD;
  }
  if (ground) ground.visible = true;
  if (gridHelper) gridHelper.visible = true;
  mapOnPick = null;
  needsRender = true;
}

function hookMapPick() {
  if (mapHooked) return;
  mapHooked = true;
  const el = renderer.domElement;
  let down = null;
  el.addEventListener('pointerdown', (e) => { down = { x: e.clientX, y: e.clientY }; });
  el.addEventListener('pointermove', (e) => {
    if (!mapActive || !mapPinObj || e.buttons) return;
    const p = mapPinAt(e);
    el.style.cursor = p ? 'pointer' : '';
    if (mapPinHover) mapPinHover(p);
  });
  el.addEventListener('pointerup', (e) => {
    if (!mapActive || !down) return;
    if (Math.abs(e.clientX - down.x) + Math.abs(e.clientY - down.y) > 4) return;
    const pin = mapPinObj && mapPinAt(e);
    if (pin) { if (mapPinPick) mapPinPick(pin); return; }
    const r = el.getBoundingClientRect();
    const ray = new THREE.Raycaster();
    ray.setFromCamera(new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1), camera);
    const p = new THREE.Vector3();
    if (!ray.ray.intersectPlane(new THREE.Plane(new THREE.Vector3(0, 1, 0), 0), p)) return;
    if (mapOnPick) mapOnPick(p.x, -p.z);
  });
}

/** Marker: Grundriss (Breite × Tiefe, Drehung in Grad, GTA-Heading) + gut sichtbare Nadel. */
function mapSetMarker(x, y, heading = 0, w = 10, d = 8) {
  if (mapMarker) scene.remove(mapMarker);
  const g = new THREE.Group();
  const foot = new THREE.Mesh(new THREE.PlaneGeometry(w, d), new THREE.MeshBasicMaterial({ color: 0xff4d4d, transparent: true, opacity: 0.55, side: THREE.DoubleSide, depthTest: false }));
  foot.rotation.x = -Math.PI / 2;
  const edge = new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.PlaneGeometry(w, d)), new THREE.LineBasicMaterial({ color: 0xffffff, depthTest: false }));
  edge.rotation.x = -Math.PI / 2;
  const arrow = new THREE.Mesh(new THREE.ConeGeometry(Math.min(w, d) * 0.18, Math.min(w, d) * 0.35, 3), new THREE.MeshBasicMaterial({ color: 0xffffff, depthTest: false }));
  arrow.rotation.set(-Math.PI / 2, 0, 0); arrow.position.set(0, 0.1, -d / 2 - Math.min(w, d) * 0.1);
  const room = new THREE.Group(); room.add(foot, edge);
  room.rotation.y = (heading * Math.PI) / 180;
  const pin = new THREE.Group();
  const ring = new THREE.Mesh(new THREE.RingGeometry(0.7, 1, 32), new THREE.MeshBasicMaterial({ color: 0xff3030, side: THREE.DoubleSide, depthTest: false }));
  ring.rotation.x = -Math.PI / 2;
  const dot = new THREE.Mesh(new THREE.CircleGeometry(0.25, 16), new THREE.MeshBasicMaterial({ color: 0xffffff, depthTest: false }));
  dot.rotation.x = -Math.PI / 2;
  pin.add(ring, dot);
  pin.userData.pin = true;
  g.add(room, pin);
  room.add(arrow);
  g.position.set(x, 2, -y);
  g.renderOrder = 10;
  g.traverse((c) => { c.renderOrder = 10; });
  mapMarker = g;
  scene.add(g);
  needsRender = true;
}

function mapTick() {
  if (!mapMarker) return;
  const pin = mapMarker.children.find((c) => c.userData.pin);
  if (pin) { const s = Math.max(4, camera.position.y / 45); if (Math.abs(pin.scale.x - s) > 0.01) { pin.scale.setScalar(s); needsRender = true; } }
}

/** Nadeln auf der Karte: [{ pos: [x, y], color, … }]. Klick liefert den Eintrag, onHover den Eintrag unter der Maus (oder null). */
function mapPins(list, { onPick, onHover } = {}) {
  if (mapPinObj) { scene.remove(mapPinObj); mapPinObj.geometry.dispose(); mapPinObj.material.map.dispose(); mapPinObj.material.dispose(); mapPinObj = null; }
  mapPinList = list || []; mapPinPick = onPick || null; mapPinHover = onHover || null;
  if (renderer) renderer.domElement.style.cursor = '';
  needsRender = true;
  if (!mapPinList.length) return;
  const cv = document.createElement('canvas'); cv.width = cv.height = 64;
  const g = cv.getContext('2d');
  g.beginPath(); g.arc(32, 32, 26, 0, 7); g.fillStyle = '#fff'; g.fill(); g.lineWidth = 8; g.strokeStyle = '#10131a'; g.stroke();
  const pos = [], col = [];
  for (const p of mapPinList) { pos.push(p.pos[0], 3, -p.pos[1]); const c = new THREE.Color(p.color || '#ffb02e'); col.push(c.r, c.g, c.b); }
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute(pos, 3));
  geo.setAttribute('color', new THREE.Float32BufferAttribute(col, 3));
  mapPinObj = new THREE.Points(geo, new THREE.PointsMaterial({ size: 14 * renderer.getPixelRatio(), sizeAttenuation: false, map: new THREE.CanvasTexture(cv), vertexColors: true, transparent: true, alphaTest: 0.3, depthTest: false }));
  mapPinObj.renderOrder = 9; mapPinObj.frustumCulled = false;
  scene.add(mapPinObj);
}

function mapPinAt(e) {
  const r = renderer.domElement.getBoundingClientRect();
  const v = new THREE.Vector3();
  let best = null, bd = 12;
  for (const p of mapPinList) {
    v.set(p.pos[0], 3, -p.pos[1]).project(camera);
    const d = Math.hypot(r.left + ((v.x + 1) / 2) * r.width - e.clientX, r.top + ((1 - v.y) / 2) * r.height - e.clientY);
    if (d < bd) { bd = d; best = p; }
  }
  return best;
}

function mapOn(fn) { mapOnPick = fn; }
function mapIsActive() { return mapActive; }

// ================================================================ Welt-Platzierung
// Echte GTA-Umgebung (Gelände, Gebäude) um einen Ursprung + ein verschiebbares/drehbares Objekt (Box oder MLO-Szene).
// Alles relativ zum Ursprung (Genauigkeit), GTA (x, y, z) → three (x, z, -y).

let worldActive = false, worldRoot = null, worldOrigin = [0, 0, 0], worldObj = null, worldOnChange = null, worldSaved = null;
let worldCaptured = null, worldChangeHooked = false;
const worldTemplates = new Map();

function worldShow(origin, { fromScene = false } = {}) {
  if (worldActive) {
    // Neu laden (z. B. anderer Umkreis): nur die Umgebung ersetzen, Objekt und gesicherte Szene bleiben
    if (worldRoot) scene.remove(worldRoot);
    worldRoot = new THREE.Group();
    scene.add(worldRoot);
    worldOrigin = origin.slice();
    needsRender = true;
    return;
  }
  mapHide();
  sceneCut(null);
  const captured = fromScene && sceneRoot ? sceneRoot.clone(true) : null;
  worldSaved = { sceneRoot, onMoved, bg: scene.background, near: camera.near, far: camera.far, minD: controls.minDistance, maxD: controls.maxDistance, maxPolar: controls.maxPolarAngle };
  if (tctrl) tctrl.detach();
  if (selBox) { scene.remove(selBox); selBox = null; }
  if (sceneRoot) scene.remove(sceneRoot);
  if (collisionRoot) { disposeObject(collisionRoot); collisionRoot = null; }
  sceneRoot = null; onMoved = null;
  animDispose();
  disposeObject(main); disposeObject(overlay); disposeObject(extras); main = overlay = extras = null;
  if (worldRoot) scene.remove(worldRoot);
  worldRoot = new THREE.Group();
  scene.add(worldRoot);
  worldOrigin = origin.slice();
  worldActive = true;
  worldCaptured = captured;
  scene.background = new THREE.Color('#8fa9c4');
  if (ground) ground.visible = false;
  if (gridHelper) gridHelper.visible = false;
  camera.near = 0.3; camera.far = 6000; camera.updateProjectionMatrix();
  controls.minDistance = 2; controls.maxDistance = 1500; controls.maxPolarAngle = Math.PI * 0.49;
  controls.target.set(0, 0, 0);
  camera.position.set(45, 55, 70);
  controls.update();
  needsRender = true;
}

/** Modell (GLB) einmal laden und für alle Objekte dieses Namens in die Umgebung setzen. */
async function worldAdd(name, buffer, entities) {
  if (!worldActive) return;
  let t = worldTemplates.get(name);
  if (!t && buffer) {
    try {
      t = await parse(buffer);
      t.traverse((c) => { if (c.isMesh) { c.castShadow = false; c.receiveShadow = false; } });
      worldTemplates.set(name, t);
    } catch { return; }
  }
  if (!t || !worldActive || !worldRoot) return;
  for (const e of entities) {
    const o = t.clone(true);
    const p = e.position;
    o.position.copy(toThreePos([p[0] - worldOrigin[0], p[1] - worldOrigin[1], p[2] - worldOrigin[2]]));
    o.quaternion.copy(toThreeQuat(e.rotation));
    const sxy = (e.scale && e.scale[0]) || 1, sz = (e.scale && e.scale[1]) || 1;
    o.scale.set(sxy, sz, sxy);
    o.userData.ent = e;
    worldRoot.add(o);
  }
  needsRender = true;
}

function worldGta(o) {
  const g = toGtaPos(o.position);
  const e = new THREE.Euler().setFromQuaternion(o.quaternion, 'YXZ');
  let hdg = (e.y * 180) / Math.PI;
  hdg = ((hdg % 360) + 360) % 360;
  return { pos: [g[0] + worldOrigin[0], g[1] + worldOrigin[1], g[2] + worldOrigin[2]], heading: hdg };
}

/** Objekt zum Platzieren: Box (Breite, Tiefe, Höhe; Ursprung = Bodenmitte) oder die zuvor geladene MLO-Szene. */
function worldSetObject(pos, heading, box) {
  if (worldObj) { if (tctrl) tctrl.detach(); scene.remove(worldObj); }
  const g = new THREE.Group();
  if (worldCaptured) {
    g.add(worldCaptured);
  } else {
    const [w, d, h] = box || [10, 8, 3.5];
    const geo = new THREE.BoxGeometry(w, h, d);
    geo.translate(0, h / 2, 0);
    const m = new THREE.Mesh(geo, new THREE.MeshBasicMaterial({ color: 0xff4d4d, transparent: true, opacity: 0.35, depthWrite: false }));
    const edges = new THREE.LineSegments(new THREE.EdgesGeometry(geo), new THREE.LineBasicMaterial({ color: 0xffffff }));
    // Vorderseite (Eingang der Vorlage liegt bei -Y = three +Z)
    const front = new THREE.Mesh(new THREE.ConeGeometry(Math.min(w, d) * 0.12, Math.min(w, d) * 0.25, 3), new THREE.MeshBasicMaterial({ color: 0xffffff }));
    front.rotation.set(Math.PI / 2, 0, 0); front.position.set(0, 0.05, d / 2 + Math.min(w, d) * 0.15);
    g.add(m, edges, front);
  }
  g.position.copy(toThreePos([pos[0] - worldOrigin[0], pos[1] - worldOrigin[1], pos[2] - worldOrigin[2]]));
  g.rotation.set(0, (heading * Math.PI) / 180, 0, 'YXZ');
  worldObj = g;
  scene.add(g);
  plHook();
  worldModeSet(worldMode);
  needsRender = true;
}

let worldMode = 'drag';
function worldModeSet(mode) {
  ensureTransformControls();
  worldMode = mode;
  if (mode === 'drag') tctrl.detach(); else { tctrl.attach(worldObj); tctrl.setMode(mode); }
  tctrl.setSpace(mode === 'rotate' ? 'local' : 'world');
  tctrl.showX = mode !== 'rotate'; tctrl.showZ = mode !== 'rotate'; tctrl.showY = true;
  if (!worldChangeHooked) {
    worldChangeHooked = true;
    tctrl.addEventListener('objectChange', () => {
      if (!worldActive || !worldObj || tctrl.object !== worldObj) return;
      worldObj.rotation.set(0, new THREE.Euler().setFromQuaternion(worldObj.quaternion, 'YXZ').y, 0, 'YXZ');
      if (worldOnChange) worldOnChange(worldGta(worldObj));
    });
  }
  needsRender = true;
}

/** Objekt auf die Oberfläche darunter setzen (Gelände/Gebäude). */
function worldSnap() {
  if (!worldObj || !worldRoot) return null;
  worldRoot.updateMatrixWorld(true);
  const from = worldObj.position.clone(); from.y += 300;
  const ray = new THREE.Raycaster(from, new THREE.Vector3(0, -1, 0), 0, 1000);
  const hits = ray.intersectObject(worldRoot, true);
  if (!hits.length) return null;
  worldObj.position.y = hits[0].point.y;
  needsRender = true;
  const r = worldGta(worldObj);
  if (worldOnChange) worldOnChange(r);
  return r;
}

/** Werte von außen setzen (Zahlenfelder). */
function worldSetValues(pos, heading) {
  if (!worldObj) return;
  worldObj.position.copy(toThreePos([pos[0] - worldOrigin[0], pos[1] - worldOrigin[1], pos[2] - worldOrigin[2]]));
  worldObj.rotation.set(0, (heading * Math.PI) / 180, 0, 'YXZ');
  needsRender = true;
}

function worldFocusObject() {
  if (!worldObj) return;
  const c = worldObj.position.clone();
  const dir = camera.position.clone().sub(controls.target);
  controls.target.copy(c);
  camera.position.copy(c).add(dir);
  controls.update();
  needsRender = true;
}

function worldHide() {
  yardHide();
  if (!worldActive) return;
  worldActive = false;
  if (tctrl) { tctrl.detach(); tctrl.showX = tctrl.showY = tctrl.showZ = true; }
  if (worldObj) { scene.remove(worldObj); worldObj = null; }
  if (worldRoot) { scene.remove(worldRoot); worldRoot = null; }
  worldCaptured = null;
  worldOnChange = null;
  worldMark(null); worldPick(null);
  if (worldSaved) {
    sceneRoot = worldSaved.sceneRoot; onMoved = worldSaved.onMoved;
    if (sceneRoot) scene.add(sceneRoot);
    scene.background = worldSaved.bg; camera.near = worldSaved.near; camera.far = worldSaved.far; camera.updateProjectionMatrix();
    controls.minDistance = worldSaved.minD; controls.maxDistance = worldSaved.maxD; controls.maxPolarAngle = worldSaved.maxPolar;
    worldSaved = null;
  }
  if (ground) ground.visible = true;
  if (gridHelper) gridHelper.visible = true;
  needsRender = true;
}

function worldOn(fn) { worldOnChange = fn; }
function worldHas(name) { return worldTemplates.has(name); }

/** Klick auf die Umgebung: cb({ name, ent, pos, dir }) – Punkt und Flächenrichtung (zur Kamera hin) in GTA-Weltkoordinaten. */
let worldPickCb = null, worldPickHooked = false;
function worldPick(cb) {
  worldPickCb = cb || null;
  if (!renderer) return;
  const el = renderer.domElement;
  el.style.cursor = cb ? 'crosshair' : '';
  if (worldPickHooked || !cb) return;
  worldPickHooked = true;
  let down = null;
  el.addEventListener('pointerdown', (e) => { down = { x: e.clientX, y: e.clientY, b: e.button }; });
  el.addEventListener('pointerup', (e) => {
    if (!worldActive || !worldPickCb || !worldRoot || !down || down.b !== 0) return;
    if (Math.abs(e.clientX - down.x) + Math.abs(e.clientY - down.y) > 4) return;
    const r = el.getBoundingClientRect();
    const ray = new THREE.Raycaster();
    ray.setFromCamera(new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1), camera);
    worldRoot.updateMatrixWorld(true);
    const hit = ray.intersectObject(worldRoot, true).find((x) => x.object.isMesh && x.object.visible && x.face);
    if (!hit) return;
    let o = hit.object;
    while (o && !o.userData.ent) o = o.parent;
    if (!o) return;
    const n = hit.face.normal.clone().transformDirection(hit.object.matrixWorld);
    if (n.dot(ray.ray.direction) > 0) n.negate();
    const p = toGtaPos(hit.point), d = toGtaPos(n);
    worldPickCb({ name: o.userData.ent.name, ent: o.userData.ent, pos: p.map((v, i) => v + worldOrigin[i]), dir: d });
  });
}

/** Türen (Rahmen) und Raum (Kasten) einzeichnen. Tür: { pos, dir, w, h, active }, dir zeigt nach draußen. */
let worldMarks = null;
function worldMark(m) {
  if (worldMarks) { scene.remove(worldMarks); worldMarks.traverse((c) => { if (c.geometry) c.geometry.dispose(); if (c.material) c.material.dispose(); }); worldMarks = null; }
  needsRender = true;
  if (!m || !worldActive) return;
  worldMarks = new THREE.Group();
  // Tür-Raum: x entlang der Wand, y nach innen, z oben
  const place = (g, d) => {
    g.position.copy(toThreePos(d.pos.map((v, i) => v - worldOrigin[i])));
    g.rotation.y = Math.atan2(d.dir[0], -d.dir[1]);
    worldMarks.add(g);
  };
  const box = (x0, x1, y0, y1, z0, z1, color, fill, through) => {
    const geo = new THREE.BoxGeometry(x1 - x0, z1 - z0, y1 - y0);
    geo.translate((x0 + x1) / 2, (z0 + z1) / 2, -(y0 + y1) / 2);
    const g = new THREE.Group();
    const line = new THREE.LineSegments(new THREE.EdgesGeometry(geo), new THREE.LineBasicMaterial({ color, depthTest: !through, transparent: true }));
    const face = new THREE.Mesh(geo, new THREE.MeshBasicMaterial({ color, transparent: true, opacity: fill, depthWrite: false, depthTest: !through }));
    line.renderOrder = 12; face.renderOrder = 11;
    g.add(face, line);
    return g;
  };
  for (const w of m.windows || []) place(box(-w.w / 2, w.w / 2, -0.04, 0.04, 0, w.h, 0x59b7ff, 0.3, false), w);
  for (const d of m.doors || []) place(box(-d.w / 2, d.w / 2, -0.06, 0.06, 0, d.h, d.active ? 0x34e07a : 0xffb02e, d.active ? 0.35 : 0.25, !!d.active), d);
  for (const d of m.doors || []) if (d.double) place(box(-0.012, 0.012, -0.07, 0.07, 0, d.h, d.active ? 0x34e07a : 0xffb02e, 0.8, !!d.active), d);   // Mittellinie der Doppeltür
  if (m.room && m.door) {
    // Erdgeschoss, darüber die weiteren Etagen (0,30 m Decke dazwischen) und das Treppenhaus
    const pitch = m.room.height + 0.3, all = [m.room, ...(m.levels || [])];
    all.forEach((r, k) => place(box(-r.left, r.right, r.front, r.back, k * pitch, k * pitch + m.room.height, 0xc026ff, all.length > 1 ? 0.08 : 0.13, true), m.door));
    if (m.stairs && m.stairs.rect && all.length > 1) { const [x0, x1, y0, y1] = m.stairs.rect; place(box(x0, x1, y0, y1, 0, (all.length - 1) * pitch + 1, 0xffd23f, 0.22, true), m.door); }
    // Weitere Räume, in schräg stehenden Flügeln um die Haustür gedreht
    for (const x of m.extras || []) {
      const g = new THREE.Group(), b = box(-x.left, x.right, x.front, x.back, x.level * pitch, x.level * pitch + x.height, 0x35b6ff, 0.09, true);
      b.rotation.y = ((x.turn || 0) * Math.PI) / 180;
      g.add(b);
      place(g, m.door);
    }
  }
  scene.add(worldMarks);
}

/** Kamera vor eine Wand stellen (dir zeigt nach draußen). */
function worldView(pos, dir, dist = 8) {
  const p = pos.map((v, i) => v - worldOrigin[i]);
  controls.target.copy(toThreePos([p[0], p[1], p[2] + 1.1]));
  const side = [-dir[1], dir[0]];
  camera.position.copy(toThreePos([p[0] + dir[0] * dist + side[0] * dist * 0.35, p[1] + dir[1] * dist + side[1] * dist * 0.35, p[2] + 2.2 + dist * 0.12]));
  controls.update();
  needsRender = true;
}

// ---- Punkt auf dem Modell wählen (z. B. Blaulicht-Punkt) – Ergebnis in GTA-Koordinaten (Modellraum)
let pointPick = null, pointHooked = false, pointMarkers = null;
function pickPoint(cb) {
  if (!renderer) init();
  pointPick = cb || null;
  renderer.domElement.style.cursor = cb ? 'crosshair' : '';
  if (pointHooked) return;
  pointHooked = true;
  const el = renderer.domElement;
  let down = null;
  el.addEventListener('pointerdown', (e) => { down = { x: e.clientX, y: e.clientY, b: e.button }; });
  el.addEventListener('pointerup', (e) => {
    if (!pointPick || !down || !main || down.b !== 0) return;
    if (Math.abs(e.clientX - down.x) + Math.abs(e.clientY - down.y) > 4) return;
    const r = el.getBoundingClientRect();
    const ray = new THREE.Raycaster();
    ray.setFromCamera(new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1), camera);
    const hits = ray.intersectObjects([main, extras].filter(Boolean), true).filter((h) => h.object.visible && h.object.isMesh && !h.object.userData.pointMarker);
    if (!hits.length) return;
    const local = main.worldToLocal(hits[0].point.clone());
    const hit = hits[0].object, own = [hit, hit.parent].map((o) => o && (o.userData.ownMaterial || o.material)).find((m) => m && m.userData && m.userData.gta);
    pointPick([+local.x.toFixed(4), +(-local.z).toFixed(4), +local.y.toFixed(4)], own ? own.userData.gta : null);
  });
}
/** Zeigt Punkte (GTA-Koordinaten) als kleine Kugeln auf dem Hauptmodell. */
function setPointMarkers(points, color = '#ffcc00', radius = 0) {
  if (pointMarkers) { pointMarkers.parent && pointMarkers.parent.remove(pointMarkers); disposeObject(pointMarkers); pointMarkers = null; }
  if (!main || !points || !points.length) { needsRender = true; return; }
  pointMarkers = new THREE.Group();
  // radius: echte Größe in Metern (durchscheinend), sonst kleiner Punkt
  const geo = new THREE.SphereGeometry(radius || 0.035, radius ? 28 : 16, radius ? 20 : 12);
  const mat = new THREE.MeshBasicMaterial({ color, depthTest: false, transparent: true, opacity: radius ? 0.35 : 0.95 });
  for (const p of points) {
    const m = new THREE.Mesh(geo, mat);
    m.position.set(p[0], p[2], -p[1]);
    m.renderOrder = 999;
    m.userData.pointMarker = true;
    pointMarkers.add(m);
  }
  main.add(pointMarkers);
  needsRender = true;
}

/** Dreiecke am Hauptmodell farbig hervorheben: [{ mesh: Float32Array (GTA-Koordinaten), color, faint }] */
let markGroup = null;
function setMarks(list) {
  if (markGroup) { markGroup.removeFromParent(); disposeObject(markGroup); markGroup = null; }
  needsRender = true;
  if (!main || !list || !list.length) return;
  markGroup = new THREE.Group();
  for (const m of list) {
    const p = new Float32Array(m.mesh.length);
    for (let i = 0; i < p.length; i += 3) { p[i] = m.mesh[i]; p[i + 1] = m.mesh[i + 2]; p[i + 2] = -m.mesh[i + 1]; }
    const geo = new THREE.BufferGeometry(); geo.setAttribute('position', new THREE.BufferAttribute(p, 3));
    // deckend, wo man es sieht – und schwach durch das Auto hindurch, damit kein Logo übersehen wird
    for (const [depthTest, opacity] of [[true, m.faint ? 0.55 : 0.9], [false, m.faint ? 0.12 : 0.28]]) {
      const x = new THREE.Mesh(geo, new THREE.MeshBasicMaterial({ color: m.color, transparent: true, opacity, depthTest, depthWrite: false, side: THREE.DoubleSide, polygonOffset: true, polygonOffsetFactor: -4, polygonOffsetUnits: -8 }));
      x.renderOrder = 998; x.userData.pointMarker = true; x.raycast = () => {}; markGroup.add(x);
    }
  }
  main.add(markGroup);
}
/** Kamera von außen auf eine Stelle des Fahrzeugs richten (GTA-Koordinaten). */
function lookAt(p, dist = 1.5) {
  if (!main) return;
  const at = main.localToWorld(new THREE.Vector3(p[0], p[2], -p[1])), box = new THREE.Box3().setFromObject(main), mid = box.getCenter(new THREE.Vector3()), size = box.getSize(new THREE.Vector3());
  const dir = at.clone().sub(mid).divide(size); dir.y = 0;
  if (Math.abs(dir.x) > Math.abs(dir.z)) dir.z *= 0.4; else dir.x *= 0.4;
  if (dir.length() < 0.05) dir.set(0, 0, 1);
  dir.normalize(); dir.y = 0.28;
  camera.position.copy(at).addScaledVector(dir.normalize(), dist);
  controls.target.copy(at); controls.minDistance = 0.15; controls.update(); needsRender = true;
}

// ---- Lichtpunkte am Fahrzeug: Kugeln zum Ziehen, Lichtkegel und Nachtansicht
let lamps = null, lampHooked = false;
const LAMP_COLORS = { light: 0xffd24a, tail: 0xff4b3e, exhaust: 0x9aa4bd, neon: 0xb06cff, seat: 0x58a6ff };
const fromGta = (p) => new THREE.Vector3(p[0], p[2], -p[1]);
const toGta = (v) => [+v.x.toFixed(3), +(-v.z).toFixed(3), +v.y.toFixed(3)];

/** opts: { points:[{name,pos,color,free,beam}], sel, night, beam:{color,range,cone,intensity}, onSelect(name), onDrag(name,pos,done) } */
function lampShow(opts) {
  if (!main) return;
  if (!lamps) { lamps = { host, group: null }; lampHook(); }
  if (lamps.group) { lamps.group.removeFromParent(); disposeObject(lamps.group); }
  lamps.opts = opts;
  const g = lamps.group = new THREE.Group();
  lamps.marks = new Map();
  const b = opts.beam || { color: '#ffffcc', range: 35, cone: 60, intensity: 1 };
  for (const p of opts.points) {
    const node = new THREE.Group();
    node.position.copy(fromGta(p.pos));
    const on = p.name === opts.sel;
    const ball = new THREE.Mesh(new THREE.SphereGeometry(on ? 0.05 : 0.034, 18, 12),
      new THREE.MeshBasicMaterial({ color: p.hex || LAMP_COLORS[p.color] || 0xffffff, depthTest: false, transparent: true, opacity: on ? 1 : 0.8 }));
    ball.renderOrder = 999; node.add(ball);
    if (on) {
      const ring = new THREE.Mesh(new THREE.TorusGeometry(0.085, 0.008, 8, 32), new THREE.MeshBasicMaterial({ color: 0xffffff, depthTest: false, transparent: true }));
      ring.renderOrder = 1000; ring.userData.face = true; node.add(ring);
    }
    if (p.siren) sirenGlow(node, p, ball);
    if (p.beam) {
      const len = 1.3, half = Math.min(1.2, THREE.MathUtils.degToRad(b.cone) * 0.3);
      const geo = new THREE.ConeGeometry(Math.tan(half) * len, len, 32, 1, true);
      geo.translate(0, -len / 2, 0); geo.rotateX(Math.PI / 2);      // Spitze am Punkt, öffnet nach vorne (-Z)
      // zum Ende hin ausblenden
      const at = geo.attributes.position, fade = new Float32Array(at.count * 4);
      for (let i = 0; i < at.count; i++) fade.set([1, 1, 1, at.getZ(i) < -len / 2 ? 0 : 1], i * 4);
      geo.setAttribute('color', new THREE.BufferAttribute(fade, 4));
      const cone = new THREE.Mesh(geo, new THREE.MeshBasicMaterial({ color: b.color, vertexColors: true, transparent: true, opacity: opts.night ? 0.3 : 0.55, side: THREE.DoubleSide, depthWrite: false }));
      node.add(cone);
      if (opts.night) {
        const s = new THREE.SpotLight(b.color, 420 * Math.max(0.05, b.intensity), Math.max(2, b.range), half * 1.9, 0.8, 1.5);
        s.position.set(0, 0, 0); s.target.position.set(0, -0.6, -6);
        node.add(s, s.target);
      }
    }
    g.add(node);
    lamps.marks.set(p.name, node);
  }
  main.add(g);
  lampNight(!!opts.night);
  needsRender = true;
}
/** Blaulicht: Leuchtschein und Kegel in Leuchtrichtung. */
let glowTex = null;
function sirenGlow(node, p, ball) {
  if (!glowTex) {
    const c = document.createElement('canvas'); c.width = c.height = 128;
    const x = c.getContext('2d'), r = x.createRadialGradient(64, 64, 0, 64, 64, 64);
    r.addColorStop(0, 'rgba(255,255,255,1)'); r.addColorStop(0.16, 'rgba(255,255,255,.6)'); r.addColorStop(0.45, 'rgba(255,255,255,.18)'); r.addColorStop(1, 'rgba(255,255,255,0)');
    x.fillStyle = r; x.fillRect(0, 0, 128, 128); glowTex = new THREE.CanvasTexture(c);
  }
  // Dunkles Blau leuchtet auf dem Bildschirm kaum – für den Schein etwas aufhellen
  const col = new THREE.Color(p.hex), glow = col.clone().lerp(new THREE.Color('#ffffff'), 0.1), parts = [];
  const add = (o, full) => { o.userData.full = full; o.renderOrder = 998; node.add(o); parts.push(o); };
  const s = new THREE.Sprite(new THREE.SpriteMaterial({ map: glowTex, color: glow, transparent: true, blending: THREE.AdditiveBlending, depthWrite: false, depthTest: false }));
  s.scale.setScalar(Math.min(1.6, 0.25 + p.size * 0.55)); add(s, 1);
  if (!p.round) {
    const len = 0.55, geo = new THREE.ConeGeometry(0.16, len, 24, 1, true); geo.translate(0, -len / 2, 0); geo.rotateX(Math.PI / 2);
    const at = geo.attributes.position, fade = new Float32Array(at.count * 4);
    for (let i = 0; i < at.count; i++) fade.set([1, 1, 1, at.getZ(i) < -len / 2 ? 0 : 1], i * 4);
    geo.setAttribute('color', new THREE.BufferAttribute(fade, 4));
    add(new THREE.Mesh(geo, new THREE.MeshBasicMaterial({ color: glow, vertexColors: true, transparent: true, side: THREE.DoubleSide, depthWrite: false })), 0.55);
  }
  node.rotation.y = THREE.MathUtils.degToRad(p.dir || 0);
  node.userData.siren = { parts, ball, spin: p.spin, dir: node.rotation.y, v: 1, full: ball.material.opacity };
  for (const o of parts) o.material.opacity = o.userData.full;
}
/** Blinken: nur neu zeichnen, wenn sich ein Licht ändert (ohne neue Schatten). */
function lampTick() {
  const t = performance.now() / 1000;
  for (const [name, node] of lamps.marks) {
    const s = node.userData.siren;
    if (!s) continue;
    const v = lamps.opts.tick(name, t);
    if (v !== s.v) { s.v = v; for (const o of s.parts) { o.material.opacity = o.userData.full * v; o.visible = v > 0; } s.ball.material.opacity = v ? s.full : 0.35; camMoved = true; }
    if (s.spin && v) { node.rotation.y = s.dir + t * s.spin * 2; camMoved = true; }
  }
}
function lampNight(on) {
  if (!dayLights) return;
  dayLights.sun.intensity = on ? 0.05 : 1.6;
  dayLights.hemi.intensity = on ? 0.12 : 0.5;
  scene.environmentIntensity = on ? 0.09 : 1;
  scene.background.set(on ? '#05070d' : '#161a27');
  if (gridHelper) { gridHelper.material.transparent = true; gridHelper.material.opacity = on ? 0.15 : 1; }
  needsRender = true;
}
function lampHide() {
  if (!lamps) return;
  if (lamps.group) { lamps.group.removeFromParent(); disposeObject(lamps.group); }
  lamps = null;
  if (controls) controls.enabled = true;
  lampNight(false);
}
/** Punkt verschieben, ohne alles neu aufzubauen. */
function lampMove(name, pos) { const n = lamps && lamps.marks.get(name); if (n) { n.position.copy(fromGta(pos)); needsRender = true; } }
/** Bildschirmlage eines Punkts (für Tests). */
function lampScreen(name) { const n = lamps && lamps.marks.get(name); if (!n) return null; const r = renderer.domElement.getBoundingClientRect(), v = n.getWorldPosition(new THREE.Vector3()).project(camera); return [r.left + (v.x + 1) / 2 * r.width, r.top + (1 - v.y) / 2 * r.height]; }
/** Kamera auf eine Seite des Autos stellen. */
function lampView(side) {
  if (!main) return;
  const box = new THREE.Box3(), mark = lamps && lamps.group;
  if (mark) mark.removeFromParent();       // Kugeln und Kegel zählen nicht zur Größe
  box.setFromObject(main);
  if (mark) main.add(mark);
  const c = box.getCenter(new THREE.Vector3()), s = box.getSize(new THREE.Vector3());
  const d = Math.max(s.x, s.y, s.z) * (side === 'front' || side === 'rear' ? 1.25 : 0.95);
  const dir = { front: [0.25, 0.22, -1], rear: [0.25, 0.22, 1], side: [-1, 0.15, 0], top: [0, 1.3, -0.02], drive: [0, 0.55, 1.5] }[side] || [0.6, 0.4, -1];
  controls.target.copy(c);
  if (side === 'drive') controls.target.z = box.min.z - 2;
  camera.position.copy(c).add(new THREE.Vector3(...dir).multiplyScalar(d));
  controls.update(); needsRender = true;
}
function lampHook() {
  if (lampHooked) return;
  lampHooked = true;
  const el = renderer.domElement;
  let drag = null;
  const ndc = (e) => { const r = el.getBoundingClientRect(); return new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1); };
  const nearest = (e) => {
    const r = el.getBoundingClientRect(); let best = null, bd = 16;
    for (const [name, node] of lamps.marks) {
      const v = node.getWorldPosition(new THREE.Vector3()).project(camera);
      if (v.z > 1) continue;
      const dist = Math.hypot((v.x + 1) / 2 * r.width + r.left - e.clientX, (1 - v.y) / 2 * r.height + r.top - e.clientY) - (name === lamps.opts.sel ? 4 : 0);
      if (dist < bd) { bd = dist; best = name; }
    }
    return best;
  };
  el.addEventListener('pointerdown', (e) => {
    if (!lamps || e.button !== 0) return;
    const name = nearest(e);
    if (!name) return;
    e.stopImmediatePropagation(); e.preventDefault();
    el.setPointerCapture(e.pointerId);
    const p = lamps.opts.points.find((q) => q.name === name), at = lamps.marks.get(name).getWorldPosition(new THREE.Vector3());
    drag = { name, free: p.free, x: e.clientX, y: e.clientY, moved: false, plane: new THREE.Plane().setFromNormalAndCoplanarPoint(camera.getWorldDirection(new THREE.Vector3()), at), pos: p.pos };
    if (name !== lamps.opts.sel) lamps.opts.onSelect(name);
  }, true);
  el.addEventListener('pointermove', (e) => {
    if (!lamps) { drag = null; return; }
    if (!drag) { if (!pointPick) el.style.cursor = nearest(e) ? 'grab' : ''; return; }
    e.stopImmediatePropagation();
    if (!drag.moved && Math.hypot(e.clientX - drag.x, e.clientY - drag.y) < 4) return;
    drag.moved = true; el.style.cursor = 'grabbing';
    const ray = new THREE.Raycaster(); ray.setFromCamera(ndc(e), camera);
    let hit = null;
    if (!drag.free && !e.shiftKey) {
      const inLamps = (o) => { for (; o; o = o.parent) if (o === lamps.group) return true; return false; };
      const h = ray.intersectObjects([main, extras].filter(Boolean), true).find((q) => q.object.isMesh && q.object.visible && !inLamps(q.object));
      hit = h && h.point.clone();
    }
    if (!hit) hit = ray.ray.intersectPlane(drag.plane, new THREE.Vector3());
    if (!hit) return;
    drag.pos = toGta(main.worldToLocal(hit));
    lampMove(drag.name, drag.pos);
    lamps.opts.onDrag(drag.name, drag.pos, false);
  }, true);
  const end = (e) => {
    if (!drag) return;
    e.stopImmediatePropagation();
    const d = drag; drag = null; el.style.cursor = '';
    if (lamps && d.moved) lamps.opts.onDrag(d.name, d.pos, true);
  };
  el.addEventListener('pointerup', end, true);
  el.addEventListener('pointercancel', end, true);
}

// ================================================================ Insel Studio: große Landschaft ohne Bodenplatte, Kamera bleibt beim Wechsel erhalten

let isle = null, isleCam = null;
/** root gehört dem Insel Studio und wird hier nie freigegeben. size = Durchmesser in m */
function isleShow(root, { size = 400, reset = false } = {}) {
  if (isle && isle.root === root && !reset) { needsRender = true; return; }
  if (!isle) {
    mapHide(); worldHide(); sceneClear(); clear();
    isle = { bg: scene.background, env: scene.environmentIntensity, near: camera.near, far: camera.far, minD: controls.minDistance, maxD: controls.maxDistance, ssp: controls.screenSpacePanning, host };
    scene.background = new THREE.Color('#9fc4dc'); scene.environmentIntensity = 0.42; scene.fog = new THREE.Fog('#9fc4dc', 1800, 7500);
    ground.visible = false; gridHelper.visible = false;
    camera.near = 1; camera.far = 12000; camera.updateProjectionMatrix();
    controls.minDistance = 8; controls.maxDistance = 4000; controls.screenSpacePanning = false;
  } else scene.remove(isle.root);
  isle.root = root; scene.add(root);
  if (isleCam && !reset) { camera.position.copy(isleCam.pos); controls.target.copy(isleCam.target); }
  else { camera.position.set(size * 0.55, size * 0.62, size * 0.95); controls.target.set(0, 0, size * 0.04); }
  controls.update(); needsRender = true;
}
function isleHide() {
  if (!isle) return;
  const s = isle; isle = null;
  isleCam = { pos: camera.position.clone(), target: controls.target.clone() };
  scene.remove(s.root); scene.background = s.bg; scene.environmentIntensity = s.env; scene.fog = null; ground.visible = true; gridHelper.visible = true;
  camera.near = s.near; camera.far = s.far; camera.updateProjectionMatrix();
  controls.minDistance = s.minD; controls.maxDistance = s.maxD; controls.screenSpacePanning = s.ssp;
  needsRender = true;
}
const isleActive = () => !!isle;

const api = { snapshot, thumb, yardShow, yardHas, yardAdd, yardRemove, yardEnv, yardVisible, yardTap, yardGround, yardLow, yardSize, yardLook, yardMoved, yardCenter, modelFrom, animHold, turnOrder, isleShow, isleHide, isleActive, lampShow, lampScreen, lampHide, lampMove, lampView, sceneEdit, sceneEditSet, sceneSelection: () => [...pl.ids], sceneNudge, sceneTurn, sceneDrop, sceneToWall, sceneView, sceneCut, sceneRange, sceneStack, sceneIds,  worldShow, worldAdd, worldSetObject, worldModeSet, worldSnap, worldSetValues, worldFocusObject, worldHide, worldOn, worldHas, worldPick, worldMark, worldView, mapPins, mapShow, mapHide, mapFocus, mapSetMarker, mapOn, mapIsActive, animLoadRig, animSetClip, animPlay, animSeek, animSpeed, animSetLoop, animSetFollow, animOn, animState, animHasRig, animFit, animDispose, renderNow: () => { controls.update(); if (live && live.before) live.before(); renderer.render(scene, camera); if (live && live.after) live.after(); },
  sceneLoad, sceneSelect, sceneFocus, sceneMode, sceneUpdate, sceneFilter, sceneSetCollision, sceneOn, sceneClear, fitObject: () => fitScene(),
   setMainOffset, setMainUv, setGround, fitAll, mount, pickPoint, setPointMarkers, setMarks, lookAt, load, loadOverlay, clearOverlay, clear, loadObject, setExtras, setPaint, setAreas, resetView, view, debugInfo };
const always = new Set(['renderNow', 'resetView', 'view', 'debugInfo']);
window.Viewer3D = Object.fromEntries(Object.entries(api).map(([k, f]) => [k, always.has(k) ? f : (...a) => (live ? undefined : f(...a))]));
/** Platz im Fenster und Kamera merken; die zurückgegebene Funktion stellt beides wieder her (falls der Platz noch da ist). */
function keepPlace() {
  if (!renderer) return () => {};
  const at = host, pos = camera.position.clone(), target = controls.target.clone();
  const { near, far } = camera, { minDistance, maxDistance } = controls;
  return () => {
    if (!at || !at.isConnected) return;
    mount(at);
    camera.position.copy(pos); camera.near = near; camera.far = far; camera.updateProjectionMatrix();
    Object.assign(controls, { minDistance, maxDistance });
    controls.target.copy(target); controls.update();
    needsRender = true;
  };
}
window.Viewer3D.keepPlace = keepPlace;
/** Für den Live-Editor: Zugriff auf die Szene und alle Funktionen an der Sperre vorbei. */
window.Viewer3D.core = core;
window.Viewer3D.raw = api;
window.Viewer3D.parseGlb = parse;
window.Viewer3D.setLive = (hooks) => { live = hooks; if (renderer) renderer.clippingPlanes = hooks ? [] : pl.cut ? [pl.cut] : []; needsRender = true; };
window.dispatchEvent(new Event('viewer3d-ready'));
