"""GTA Tool – Blender-Brücke.

Start (vom GTA Tool):
    blender --python gta_tool_bridge.py -- --yft <pfad.yft> --export <ordner> --status <status.json> [--auto-export]

- importiert das Modell mit Sollumz (Texturen liegen als DDS in <modellordner>/<modellname>/)
- zeigt in der Seitenleiste (Taste N) den Reiter „GTA Tool“ mit dem Knopf „Speichern & zurück zum GTA Tool“
- der Knopf exportiert mit Sollumz (nativ, GEN8) in den Export-Ordner und meldet das per Statusdatei
- --auto-export: nur für Tests (importieren, sofort exportieren, beenden)
"""

import contextlib
import hashlib
import json
import re
import shutil
import os
import struct
import sys
import time
import traceback
import zlib
from pathlib import Path

import bpy

ARGS = {}
if "--" in sys.argv:
    rest = sys.argv[sys.argv.index("--") + 1:]
    i = 0
    while i < len(rest):
        key = rest[i]
        if key.startswith("--"):
            if i + 1 < len(rest) and not rest[i + 1].startswith("--"):
                ARGS[key[2:]] = rest[i + 1]
                i += 2
                continue
            ARGS[key[2:]] = True
        i += 1

YCD = ARGS.get("ycd")                    # Animation (.ycd.xml) – Körper kommt über --body/--skeleton
IS_ANIM = bool(YCD)
CLIP = str(ARGS.get("clip") or "")
YFT = Path(ARGS.get("yft") or ARGS.get("ydd") or ARGS.get("file") or YCD or "")
EXT = YFT.suffix.lower()
IS_YDD = EXT == ".ydd"
IS_GENERIC = EXT in (".ydd", ".ydr", ".ybn")   # Export über das Wurzelobjekt (nicht Fragment)
ROOT_TYPES = {".ydd": "sollumz_drawable_dictionary", ".ydr": "sollumz_drawable", ".ybn": "sollumz_bound_composite"}
SKELETON = ARGS.get("skeleton")          # Freemode-Skelett (.yft) für Kleidung
BODY = [Path(b) for b in str(ARGS.get("body") or "").split(";") if b]   # Körper-Referenz (nicht exportiert)
EXPORT_DIR = Path(ARGS.get("export", ""))
STATUS = ARGS.get("status")
NEW_PROP = str(ARGS.get("new-prop") or "").strip().lower()   # Neues Prop von Grund auf modellieren
NEW_MLO = str(ARGS.get("new-mlo") or "").strip().lower()     # Neues Interior von Grund auf
IS_MLO = bool(NEW_MLO)
IS_NEW = bool(NEW_PROP)
MODEL = NEW_MLO if IS_MLO else NEW_PROP if IS_NEW else (YFT.name[:-len(".ycd.xml")].lower() if IS_ANIM else YFT.stem.lower())
IS_ANIMAL = bool(ARGS.get("animal"))    # Animal Studio: --ydd oder --ycd gehört zu einem Tier
OWN_MODEL = ARGS.get("own-model")        # eigene 3D-Datei, die gleich mit geladen wird
ANIM = {"clip": None, "full": False, "action_end": None}
STATE = {"exports": 0, "last": None, "error": None}


def write_status(event: str, **extra):
    if not STATUS:
        return
    data = {"event": event, "model": MODEL, "time": time.time(), "pid": os.getpid(), **STATE, **extra}
    tmp = STATUS + ".tmp"
    try:
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(data, fh)
        os.replace(tmp, STATUS)
    except OSError:
        pass


def ensure_sollumz():
    import addon_utils
    for name in ("bl_ext.user_default.sollumz", "bl_ext.blender_org.sollumz", "sollumz"):
        try:
            if addon_utils.check(name)[1]:
                return True
            mod = addon_utils.enable(name, default_set=True)
            if mod:
                return True
        except Exception:
            pass
    return hasattr(bpy.ops, "sollumz") and hasattr(bpy.ops.sollumz, "import_assets")


def clear_scene():
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj, do_unlink=True)


def import_with_skeleton(model: Path):
    """Kleidung (.ydd): mit Freemode-Skelett laden, sonst gehen die Bone-Gewichte verloren."""
    options = {}
    if SKELETON:
        options = {"dwd_import_external_skeleton": "SAVED", "dwd_import_external_skeleton_saved_path": str(SKELETON)}
    before = set(bpy.data.objects)
    res = bpy.ops.sollumz.import_assets(directory=str(model.parent), files=[{"name": model.name}], use_custom_settings=True, **options)
    if "FINISHED" not in res:
        raise RuntimeError(f"Sollumz konnte {model.name} nicht importieren.")
    new = [o for o in bpy.data.objects if o not in before]
    for o in new:
        if o.type == "ARMATURE":
            o.data.pose_position = "REST"
    return new


def import_body_reference():
    """Grundkörper als gesperrte Referenz (wird nicht exportiert)."""
    if not BODY:
        return
    col = bpy.data.collections.get("Körper (Referenz)") or bpy.data.collections.new("Körper (Referenz)")
    if col.name not in bpy.context.scene.collection.children:
        bpy.context.scene.collection.children.link(col)
    col.color_tag = "COLOR_02"
    for part in BODY:
        if not part.is_file():
            continue
        try:
            new = import_with_skeleton(part)
        except Exception as exc:  # noqa: BLE001
            print("Körperteil übersprungen:", part, exc)
            continue
        for o in new:
            for c in list(o.users_collection):
                c.objects.unlink(o)
            col.objects.link(o)
            o.hide_select = True
            o.name = "REF_" + o.name
    col.hide_select = True


def sollumz_import(model: Path):
    if IS_YDD:
        import_with_skeleton(model)
        return
    if EXT in (".ydr", ".ybn"):
        res = bpy.ops.sollumz.import_assets(directory=str(model.parent), files=[{"name": model.name}], use_custom_settings=True)
        if "FINISHED" not in res:
            raise RuntimeError(f"Sollumz konnte {model.name} nicht importieren.")
        return
    before = set(bpy.data.objects)
    try:
        res = bpy.ops.sollumz.import_assets(directory=str(model.parent), files=[{"name": model.name}], use_custom_settings=True)
        if "FINISHED" not in res:
            raise RuntimeError(f"Sollumz konnte {model.name} nicht importieren.")
        return
    except RuntimeError as exc:
        if "IndexError" not in str(exc):
            raise
    # Tuningteile verweisen oft auf Bones des Fahrzeugs → ohne Aufteilen erneut laden
    for obj in [o for o in bpy.data.objects if o not in before]:
        bpy.data.objects.remove(obj, do_unlink=True)
    res = bpy.ops.sollumz.import_assets(directory=str(model.parent), files=[{"name": model.name}],
                                        use_custom_settings=True, split_by_group=False)
    if "FINISHED" not in res:
        raise RuntimeError(f"Sollumz konnte {model.name} nicht importieren.")


def fragments():
    return [o for o in bpy.context.scene.objects if str(getattr(o, "sollum_type", "")) == "sollumz_fragment"]


def clothing_root():
    wanted = ROOT_TYPES.get(EXT, "sollumz_drawable_dictionary")
    roots = [o for o in bpy.context.scene.objects
             if str(getattr(o, "sollum_type", "")) == wanted and not o.name.startswith("REF_") and o.parent is None]
    return roots


MIN_BOX = 0.02


def fix_flat_boxes():
    """Sollumz speichert eine Kollisions-Box nur über 4 Eckpunkte. Ist sie in einer Richtung 0 dick
    (eine reine Fläche), lässt sie sich nicht mehr eindeutig zurücklesen – beim nächsten Laden (und in GTA)
    wird daraus wieder ein Klotz. Solche Flächen bekommen vor dem Export eine Mindestdicke von 2 cm
    (liegt die Fläche waagerecht, nach unten, damit die Oberkante bleibt)."""
    import bmesh
    from mathutils import Matrix, Vector
    fixed = 0
    for o in list(bpy.data.objects):
        if o.type != "MESH" or stype(o) != "sollumz_bound_poly_box":
            continue
        mw = o.matrix_world.copy()
        c = [mw @ Vector(v) for v in o.bound_box]
        p0 = c[0]
        edges = [c[4] - p0, c[3] - p0, c[1] - p0]
        thin = [i for i, e in enumerate(edges) if e.length < MIN_BOX]
        if not thin or len(thin) == 3:
            continue
        good = [edges[i] for i in range(3) if i not in thin]
        if len(thin) == 2:
            up = Vector((0, 0, 1)) if abs(good[0].normalized().z) < 0.9 else Vector((1, 0, 0))
            good.append(good[0].cross(up))
        for i in thin:
            n = good[0].cross(good[1]).normalized() if i == thin[-1] else good[1].normalized()
            if edges[i].length > 1e-9 and n.dot(edges[i]) < 0:
                n = -n
            if abs(n.z) > 0.7:
                if n.z > 0:
                    n = -n
            else:
                p0 = p0 - n * (MIN_BOX / 2)
            edges[i] = n * MIN_BOX
        if o.data.users > 1:
            o.data = o.data.copy()
        bm = bmesh.new()
        bmesh.ops.create_cube(bm, size=1.0)
        for v in bm.verts:
            v.co += Vector((0.5, 0.5, 0.5))
        bm.to_mesh(o.data)
        bm.free()
        o.data.update()
        m = Matrix.Identity(4)
        for r in range(3):
            m[r][0], m[r][1], m[r][2], m[r][3] = edges[0][r], edges[1][r], edges[2][r], p0[r]
        o.matrix_world = m
        fixed += 1
    if fixed:
        bpy.context.view_layer.update()
        print(f"[GTA Tool] {fixed} flache Kollisions-Box(en) auf {int(MIN_BOX * 100)} cm Dicke gebracht.")
    return fixed


def _is_plain_box(o):
    """True, wenn das Mesh noch ein einfacher Quader ist (8 Ecken = genau die 8 Ecken seines Hüllquaders)."""
    from mathutils import Vector
    me = o.data
    if len(me.vertices) != 8:
        return False
    corners = [Vector(c) for c in o.bound_box]
    size = max((corners[6] - corners[0]).length, 1e-6)
    tol = max(0.002, size * 1e-4)
    hit = set()
    for v in me.vertices:
        i = min(range(8), key=lambda k: (corners[k] - v.co).length)
        if (corners[i] - v.co).length > tol:
            return False
        hit.add(i)
    # bei Dicke 0 fallen Ecken zusammen – das bleibt eine (flache) Box, fix_flat_boxes kümmert sich
    return len(hit) == 8 or min((corners[4] - corners[0]).length, (corners[3] - corners[0]).length,
                                (corners[1] - corners[0]).length) < MIN_BOX


def convert_shaped_boxes():
    """Eine „Bound Poly Box“ ist in GTA immer ein Quader (gespeichert über 4 Ecken). Wurde sie im Edit-Mode
    umgeformt (z. B. zu einem L extrudiert), würde Sollumz nur den Hüllquader speichern – die Form wäre weg.
    Solche Boxen werden vor dem Export zu Dreiecks-Kollision („Bound Poly Triangle“), die jede Form hält."""
    n = 0
    for o in list(bpy.data.objects):
        if o.type != "MESH" or stype(o) != "sollumz_bound_poly_box":
            continue
        if _is_plain_box(o):
            continue
        o.sollum_type = "sollumz_bound_poly_triangle"
        n += 1
    if n:
        print(f"[GTA Tool] {n} umgeformte Kollisions-Box(en) als Dreiecks-Kollision gespeichert.")
    return n


# ---------------------------------------------------------------- Geänderte Texturen
# Beim Öffnen merkt sich die Brücke den Stand jedes Bildes. Beim Zurückspeichern erkennt sie:
#   bemalt (auch ungespeichert), Datei außerhalb geändert, anderes Bild am Material, ganz neue Materialien.
# Diese Bilder landen mit „bilder.json“ in <export>/bilder – einbauen (in die .ytd oder das Modell) übernimmt das GTA Tool.
# Sollumz selbst speichert nur DDS-Dateien und verliert Gemaltes, deshalb bekommt es beim Export reine Namensverweise.

IS_CLOTHING = bool(ARGS.get("ydd"))
IMG_KEY = "gta_tool"             # am Bild: Stand beim Öffnen
NAME_KEY = "gta_tool_name"       # am Bild: vom Tool vergebener Texturname (neue Bilder)
MAT_KEY = "gta_tool_tex"         # am Material: welche Textur an welcher Node hing
COPY_EXT = (".png", ".jpg", ".jpeg", ".tga", ".bmp", ".dds", ".tif", ".tiff")
KNOWN_TEX = set()                # alle Texturnamen, die es schon gibt
FIXED_NAME = re.compile(r"(_sign_\d+|_livery_?\d*)$")   # Folierungen findet das Spiel über den Namen


def tex_name(img):
    return os.path.splitext(bpy.path.basename(img.filepath or ""))[0].lower() if img else ""


def tex_nodes(mat):
    if mat is None or not mat.node_tree:
        return []
    return [n for n in mat.node_tree.nodes if n.bl_idname == "ShaderNodeTexImage" and n.image is not None]


def is_embedded(node):
    return bool(getattr(getattr(node, "texture_properties", None), "embedded", False))


def image_path(img):
    try:
        return Path(bpy.path.abspath(img.filepath)) if img.filepath else None
    except Exception:  # noqa: BLE001
        return None


def image_state(img):
    """Fingerabdruck: ändert sich, sobald das Bild bemalt, neu gepackt, umgehängt oder die Datei neu gespeichert wurde."""
    stat = None
    p = image_path(img)
    try:
        if p:
            s = p.stat()
            stat = [s.st_size, int(s.st_mtime * 1000)]
    except OSError:
        pass
    packed = hashlib.md5(img.packed_file.data).hexdigest() if img.packed_file else ""
    return [img.filepath, stat, packed, bool(img.is_dirty)]


def _load(owner, key):
    try:
        return json.loads(owner[key]) if key in owner else None
    except Exception:  # noqa: BLE001
        return None


def remember_textures():
    """Direkt nach dem Import: Stand aller Bilder und Zuordnungen merken."""
    for mat in bpy.data.materials:
        was = {}
        for n in tex_nodes(mat):
            tex = tex_name(n.image)
            if not tex:
                continue
            was[n.name] = [tex, is_embedded(n)]
            KNOWN_TEX.add(tex)
            info = _load(n.image, IMG_KEY)
            if info is None:
                info = {"tex": tex, "name": n.image.name, "emb": False, "state": image_state(n.image)}
            info["emb"] = info["emb"] or is_embedded(n)
            n.image[IMG_KEY] = json.dumps(info)
        if was:
            mat[MAT_KEY] = json.dumps(was)
    for d in YFT.parent.iterdir():
        if d.is_dir():
            KNOWN_TEX.update(p.stem.lower() for p in d.glob("*.dds"))


def image_pixels(img):
    """Bild als RGBA-Bytes, oberste Zeile zuerst."""
    import numpy as np
    w, h = img.size
    ch = img.channels
    if not w or not h or not ch:
        raise RuntimeError("Das Bild ist leer oder die Datei fehlt.")
    a = np.empty(w * h * ch, dtype=np.float32)
    img.pixels.foreach_get(a)
    a = a.reshape(h, w, ch)[::-1]
    out = np.ones((h, w, 4), dtype=np.float32)
    if ch < 3:
        out[..., :3] = a[..., :1]
    else:
        out[..., :min(ch, 4)] = a[..., :4]
    if img.is_float:   # 32-Bit-Bilder: lineare Farben, Alpha eingerechnet
        rgb = out[..., :3]
        al = out[..., 3:4]
        rgb = np.where(al > 1e-5, rgb / np.maximum(al, 1e-5), rgb)
        if not img.colorspace_settings.is_data:
            rgb = np.clip(rgb, 0, 1)
            rgb = np.where(rgb <= 0.0031308, rgb * 12.92, 1.055 * np.power(rgb, 1 / 2.4) - 0.055)
        out[..., :3] = rgb
    return (np.clip(out, 0, 1) * 255 + 0.5).astype(np.uint8)


def write_png(px, target):
    h, w = px.shape[:2]
    import numpy as np
    raw = np.zeros((h, w * 4 + 1), dtype=np.uint8)
    raw[:, 1:] = px.reshape(h, w * 4)

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    target.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
                       + chunk(b"IDAT", zlib.compress(raw.tobytes(), 3)) + chunk(b"IEND", b""))


def _packed_ext(data):
    for magic, ext in ((b"DDS ", ".dds"), (b"\x89PNG", ".png"), (b"\xff\xd8\xff", ".jpg"), (b"BM", ".bmp")):
        if data[:len(magic)] == magic:
            return ext
    return None


def newer_on_disk(img):
    """Im Bild steckt noch der Stand vom Öffnen, die Datei daneben wurde aber inzwischen in einem anderen Programm gespeichert."""
    info = _load(img, IMG_KEY)
    if not info or not img.packed_file:
        return False
    path, stat, packed, _ = image_state(img)
    return bool(stat) and path == info["state"][0] and stat != info["state"][1] and packed == info["state"][2]


def write_image(img, folder, name):
    """Bild so ablegen, wie es gerade in Blender zu sehen ist – auch wenn es dort bemalt und nicht gespeichert wurde.
    Unveränderte Dateien werden kopiert (kein Qualitätsverlust)."""
    if not img.is_dirty:
        if img.packed_file and not newer_on_disk(img):
            data = bytes(img.packed_file.data)
            ext = _packed_ext(data)
            if ext:
                target = folder / (name + ext)
                target.write_bytes(data)
                return target
        else:
            src = image_path(img)
            if src and src.is_file() and src.suffix.lower() in COPY_EXT:
                with open(src, "rb") as fh:   # Blender speichert Gemaltes auch mal als PNG unter „.dds“
                    ext = _packed_ext(fh.read(4)) or src.suffix.lower()
                target = folder / (name + ext)
                shutil.copyfile(src, target)
                return target
    target = folder / (name + ".png")
    write_png(image_pixels(img), target)
    return target


def model_objects(roots):
    return [o for r in roots for o in (r, *r.children_recursive)]


def convert_new_materials(roots):
    """Normale Blender-Materialien am Modell in GTA-Materialien umwandeln (Sollumz würde sie sonst weglassen)."""
    todo = []
    for o in model_objects(roots):
        if o.type != "MESH" or stype(o) != "sollumz_drawable_model":
            continue
        new = [m for m in o.data.materials if m is not None and str(getattr(m, "sollum_type", "")) != "sollumz_material_shader"]
        if not new:
            continue
        for i, m in enumerate(new):
            if not m.node_tree:
                m.use_nodes = True
            _ensure_color_texture(m, f"_{_safe_tex_name(m.name)}")
        todo.append(o)
    if not todo:
        return
    hidden = [(o, o.hide_get(), o.hide_viewport, o.hide_select) for o in todo]
    try:
        for o in todo:
            o.hide_viewport = False
            o.hide_set(False)
            o.hide_select = False
        bpy.ops.object.select_all(action="DESELECT")
        for o in todo:
            o.select_set(True)
        bpy.context.view_layer.objects.active = todo[0]
        bpy.ops.sollumz.autoconvertmaterials()
        for o in todo:
            for m in o.data.materials:
                if m is not None and MAT_KEY not in m:
                    for n in tex_nodes(m):
                        n.texture_properties.embedded = False
    finally:
        for o, hs, hv, sel in hidden:
            o.hide_set(hs)
            o.hide_viewport = hv
            o.hide_select = sel


def find_changed_textures(roots):
    """→ { Texturname: { img, nodes: [(node, embedded)], embedded, was, send } }"""
    mats = [m for m in bpy.data.materials if MAT_KEY in m and m.users]
    for o in model_objects(roots):
        if o.type == "MESH":
            mats += [m for m in o.data.materials if m is not None and m not in mats]
    out = {}
    names = {}   # Bild → schon vergebener Name
    files = {}   # Bilddatei → schon vergebener Name
    for mat in mats:
        before = _load(mat, MAT_KEY) or {}
        for n in tex_nodes(mat):
            img = n.image
            if img.source in {"VIEWER", "MOVIE", "SEQUENCE", "TILED"}:
                continue
            if img.source == "GENERATED" and not img.is_dirty and not img.filepath and img.name.startswith("Texture") and tuple(img.size) == (512, 512):
                continue   # leerer Platzhalter von Sollumz
            was, was_emb = before.get(n.name) or ("", False)
            info = _load(img, IMG_KEY)
            if info and info["name"] != img.name:
                first = bpy.data.images.get(info["name"])
                if first is not None and first != img and (_load(first, IMG_KEY) or {}).get("tex") == info["tex"]:
                    info = None   # eigenständige Kopie eines vorhandenen Bildes
            keep = was if was and (IS_CLOTHING or FIXED_NAME.search(was)) else ""   # Name muss bleiben
            if info:
                name, emb = info["tex"], info["emb"]
                changed = image_state(img) != info["state"]
                if keep and keep != name:
                    name, emb, changed = keep, was_emb, True
                if not changed:
                    if was != name and hasattr(n, "texture_properties"):
                        n.texture_properties.embedded = emb   # andere Textur desselben Modells zugewiesen
                    continue
            else:
                emb = was_emb
                given = _load(img, NAME_KEY)
                if keep:
                    name = keep
                elif given and given["name"] == img.name:
                    name = given["tex"]
                elif img in names:
                    name = names[img]
                elif not img.is_dirty and not img.packed_file and img.filepath and str(image_path(img)).lower() in files:
                    name = files[str(image_path(img)).lower()]   # dieselbe Datei zweimal geöffnet
                else:
                    base = _safe_tex_name(img.filepath or img.name)
                    if base == was:
                        name = was      # gleiche Textur, nur woanders gespeichert
                    else:
                        name, i = base, 1
                        while name in KNOWN_TEX:
                            i += 1
                            name = f"{base}_{i}"
                    KNOWN_TEX.add(name)
                    img[NAME_KEY] = json.dumps({"tex": name, "name": img.name})
                names[img] = name
                if not keep and not img.is_dirty and not img.packed_file and img.filepath:
                    files[str(image_path(img)).lower()] = name
            e = out.setdefault(name, {"img": img, "nodes": [], "embedded": False, "was": "", "slot": n.name})
            e["nodes"].append((n, img, is_embedded(n)))
            e["embedded"] = e["embedded"] or bool(emb)
            if was and was != name:
                e["was"] = was
    return out


@contextlib.contextmanager
def textures_for_export(roots):
    """Geänderte Bilder für das GTA Tool ablegen; während des Exports verweisen die Materialien nur per Name darauf."""
    folder = EXPORT_DIR / "bilder"
    shutil.rmtree(folder, ignore_errors=True)
    items, warnings, back, refs = [], [], [], []
    if EXT != ".ybn":
        convert_new_materials(roots)
        for name, e in find_changed_textures(roots).items():
            folder.mkdir(parents=True, exist_ok=True)
            img = e["img"]
            try:
                f = write_image(img, folder, name)
                items.append({"name": name, "file": f.name, "was": e["was"], "slot": e["slot"], "embedded": e["embedded"]})
            except Exception as exc:  # noqa: BLE001
                # z. B. Bild aus einem früheren Durchlauf, das nur noch dem Namen nach da ist: Verweis behalten
                print("Textur nicht lesbar:", name, exc)
                if NAME_KEY not in img:
                    warnings.append(f"Die Textur „{name}“ konnte in Blender nicht gelesen werden ({exc}) und bleibt, wie sie war.")
                    if IMG_KEY in img and e["embedded"]:
                        continue
            ref = bpy.data.images.new(f"{name}.ref", 4, 4)
            ref.source = "FILE"
            ref.filepath = f"//{name}.dds"
            refs.append(ref)
            for n, old, emb in e["nodes"]:
                back.append((n, old, emb))
                n.image = ref
                if hasattr(n, "texture_properties"):
                    n.texture_properties.embedded = False
        if items or warnings:
            folder.mkdir(parents=True, exist_ok=True)
            (folder / "bilder.json").write_text(json.dumps({"items": items, "warnings": warnings}), encoding="utf-8")
            print("[GTA Tool] Geänderte Texturen:", ", ".join(i["name"] for i in items))
    STATE["textures"] = len(items)
    try:
        yield
    finally:
        for n, old, emb in back:
            n.image = old
            if hasattr(n, "texture_properties"):
                n.texture_properties.embedded = emb
        for r in refs:
            bpy.data.images.remove(r)


def test_textures(steps):
    """Nur für automatische Tests: Texturen wie ein Nutzer ändern. Schritte mit Komma: paint[:name] | disk:<bild> | swap:<bild> | newmat:<bild>"""
    objs = [o for o in model_objects(fragments() if EXT == ".yft" else clothing_root()) if o.type == "MESH" and stype(o) == "sollumz_drawable_model"]
    nodes = [n for o in objs for m in o.data.materials for n in tex_nodes(m) if n.name.lower().startswith("diffuse")]
    for step in steps.split(","):
        kind, _, arg = step.partition(":")
        if kind == "paint":
            n = next(x for x in nodes if (not arg or tex_name(x.image) == arg) and x.image.size[0] and _image_has_data(x.image))
            img = n.image
            px = list(img.pixels)
            for i in range(0, len(px) // 2, img.channels):   # untere Hälfte rot
                px[i:i + 3] = [1.0, 0.0, 0.0][:img.channels]
            img.pixels = px
            print("TEST paint", tex_name(img), img.size[:], "dirty", img.is_dirty, "embedded", is_embedded(n))
        elif kind == "disk":   # Datei in einem Bildprogramm überschrieben, Blender weiß nichts davon
            n = next(x for x in nodes if image_path(x.image) and image_path(x.image).is_file())
            shutil.copyfile(arg, image_path(n.image))
            print("TEST disk", tex_name(n.image))
        elif kind == "swap":
            n = nodes[0]
            print("TEST swap", tex_name(n.image), "embedded", is_embedded(n))
            n.image = bpy.data.images.load(arg)
        elif kind == "newmat":
            m = bpy.data.materials.new("Neues Material")
            m.use_nodes = True
            t = m.node_tree.nodes.new("ShaderNodeTexImage")
            t.image = bpy.data.images.load(arg)
            _, inp = _base_color_input(m)
            m.node_tree.links.new(t.outputs["Color"], inp)
            objs[-1].data.materials[0] = m
            print("TEST newmat", objs[-1].name)


def do_export_ydd():
    roots = clothing_root()
    if not roots:
        raise RuntimeError("Das Modell wurde in der Szene nicht gefunden. Wurde es gelöscht?")
    root = next((o for o in roots if o.name.lower() == MODEL), roots[0])
    root.name = MODEL
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    convert_shaped_boxes()
    fix_flat_boxes()
    if IS_ANIMAL:
        animal_refresh_lods()
    for o in bpy.data.objects:
        if o.type == "ARMATURE":
            o.data.pose_position = "REST"
    bpy.ops.object.select_all(action="DESELECT")
    for o in [root, *root.children_recursive]:
        o.hide_select = False
        o.select_set(True)
    bpy.context.view_layer.objects.active = root
    with textures_for_export([root]):
        bpy.ops.object.select_all(action="DESELECT")
        for o in [root, *root.children_recursive]:
            o.select_set(True)
        bpy.context.view_layer.objects.active = root
        res = bpy.ops.sollumz.export_assets(
            directory=str(EXPORT_DIR),
            direct_export=True,
            limit_to_selected=True,
            apply_transforms=True,
            use_custom_settings=True,
            target_formats={"NATIVE"},
            target_versions={"GEN8"},
            export_ytds=False,
        )
    if "FINISHED" not in res:
        raise RuntimeError("Sollumz hat den Export abgebrochen (Details im Blender-Infofenster).")
    produced = [p for p in EXPORT_DIR.rglob("*" + EXT) if p.stem.lower() == MODEL]
    if not produced:
        raise RuntimeError(f"Der Export hat keine {MODEL}{EXT} erzeugt.")
    STATE["exports"] += 1
    STATE["last"] = time.time()
    STATE["error"] = None
    write_status("exported", files=[str(p) for p in produced])


def stype(o):
    return str(getattr(o, "sollum_type", ""))


def anim_import():
    """Animation: Freemode-Körper mit Skelett laden, YCD (XML) importieren, gewählten Clip aufs Skelett legen."""
    armatures = []
    for part in BODY:
        if not part.is_file():
            continue
        try:
            new = import_with_skeleton(part)
        except Exception as exc:  # noqa: BLE001
            print("Körperteil übersprungen:", part, exc)
            continue
        for o in new:
            if o.type == "ARMATURE":
                o.data.pose_position = "POSE"
                armatures.append(o)
    if not armatures:
        raise RuntimeError("Der Körper konnte nicht geladen werden (Skelett fehlt).")
    target = armatures[0]
    target.name = "Skelett"
    for o in armatures[1:]:
        o.hide_set(True)

    before = set(bpy.data.objects)
    res = bpy.ops.sollumz.import_assets(directory=str(YFT.parent), files=[{"name": YFT.name}], use_custom_settings=True)
    if "FINISHED" not in res:
        raise RuntimeError(f"Sollumz konnte {YFT.name} nicht importieren.")
    new = [o for o in bpy.data.objects if o not in before]
    for o in new:
        if stype(o) == "sollumz_animation":
            o.animation_properties.target_id_type = "ARMATURE"
            o.animation_properties.target_id = target.data

    clips = [o for o in new if stype(o) == "sollumz_clip"]
    if not clips:
        raise RuntimeError("In der Datei wurde kein Clip gefunden.")
    want = CLIP.lower()
    clip = next((c for c in clips if c.clip_properties.hash.lower() == want
                 or c.clip_properties.name.lower().replace("pack:/", "").replace(".clip", "") == want), clips[0])
    if not clip.clip_properties.animations or clip.clip_properties.animations[0].animation is None:
        raise RuntimeError("Der Clip enthält keine Animation.")
    ca = clip.clip_properties.animations[0]
    action = ca.animation.animation_properties.action
    for arm in armatures:
        ad = arm.animation_data_create()
        ad.action = action
        try:
            if getattr(ad, "action_slot", None) is None and len(action.slots):
                ad.action_slot = action.slots[0]
        except Exception:  # noqa: BLE001
            pass
    scene = bpy.context.scene
    scene.render.fps = 30
    scene.render.fps_base = 1.0
    start, end = action.frame_range
    scene.frame_start = int(round(start))
    scene.frame_end = max(int(round(end)), scene.frame_start + 1)
    if ca.end_frame > ca.start_frame + 0.5:   # bei Tieren liegen viele Clips hintereinander in einer langen Animation
        scene.frame_start = int(round(ca.start_frame))
        scene.frame_end = max(int(round(ca.end_frame)), scene.frame_start + 1)
    scene.frame_set(scene.frame_start)
    ANIM["clip"] = clip.name
    ANIM["action_end"] = end
    # Clip deckt die ganze Animation ab → beim Export die (evtl. geänderte) Länge übernehmen
    ANIM["full"] = abs(ca.start_frame - start) < 0.5 and abs(ca.end_frame - end) < 0.5
    bpy.ops.object.select_all(action="DESELECT")
    target.select_set(True)
    bpy.context.view_layer.objects.active = target


def do_export_anim():
    dicts = [o for o in bpy.context.scene.objects if stype(o) == "sollumz_clip_dictionary"]
    if not dicts:
        raise RuntimeError("Das Clip-Dictionary wurde in der Szene nicht gefunden. Wurde es gelöscht?")
    root = next((o for o in dicts if o.name.lower() == MODEL), dicts[0])
    root.name = MODEL
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    clip = bpy.data.objects.get(ANIM["clip"] or "")
    if clip is not None and ANIM["full"] and clip.clip_properties.animations:
        ca = clip.clip_properties.animations[0]
        action = ca.animation.animation_properties.action if ca.animation else None
        if action is not None:
            start, end = action.frame_range
            if abs(end - ANIM["action_end"]) > 0.01:
                ca.start_frame = start
                ca.end_frame = end
                clip.clip_properties.duration = (end - start) / bpy.context.scene.render.fps
    bpy.ops.object.select_all(action="DESELECT")
    for o in [root, *root.children_recursive]:
        o.hide_select = False
        o.select_set(True)
    bpy.context.view_layer.objects.active = root
    res = bpy.ops.sollumz.export_assets(
        directory=str(EXPORT_DIR),
        direct_export=True,
        limit_to_selected=True,
        apply_transforms=False,
        use_custom_settings=True,
        target_formats={"CWXML"},
        target_versions={"GEN8"},
    )
    if "FINISHED" not in res:
        raise RuntimeError("Sollumz hat den Export abgebrochen (Details im Blender-Infofenster).")
    produced = [p for p in EXPORT_DIR.rglob("*.ycd.xml")]
    if not produced:
        raise RuntimeError("Der Export hat keine Animation (.ycd.xml) erzeugt.")
    STATE["exports"] += 1
    STATE["last"] = time.time()
    STATE["error"] = None
    write_status("exported", files=[str(p) for p in produced])


# ---------------------------------------------------------------- Neues Prop

def new_prop_setup():
    """Startszene: Würfel (1 m) mit Ursprung unten in der Mitte – das ist später der Standpunkt im Spiel."""
    bpy.ops.mesh.primitive_cube_add(size=1.0, location=(0.0, 0.0, 0.0))
    cube = bpy.context.active_object
    for v in cube.data.vertices:
        v.co.z += 0.5
    cube.name = "Form"
    cube.data.name = "Form"
    mat = bpy.data.materials.new(f"{MODEL}_farbe")
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    if bsdf:
        bsdf.inputs["Base Color"].default_value = (0.55, 0.55, 0.58, 1.0)
    cube.data.materials.append(mat)
    bpy.context.scene.render.fps = 30
    bpy.ops.object.select_all(action="DESELECT")
    cube.select_set(True)
    bpy.context.view_layer.objects.active = cube


def _base_color_input(mat):
    if not mat or not mat.use_nodes or not mat.node_tree:
        return None, None
    for n in mat.node_tree.nodes:
        if n.bl_idname == "ShaderNodeBsdfPrincipled":
            return n, n.inputs.get("Base Color")
    return None, None


def _ensure_color_texture(mat, index, model=None):
    """Material ohne Bildtextur: Farbe als kleine Textur einbacken (GTA braucht eine Textur)."""
    bsdf, inp = _base_color_input(mat)
    if inp is None:
        return
    if inp.is_linked and inp.links[0].from_node.bl_idname == "ShaderNodeTexImage" and inp.links[0].from_node.image:
        return
    color = list(inp.default_value) if not inp.is_linked else [0.6, 0.6, 0.6, 1.0]
    img = bpy.data.images.new(f"{model or MODEL}_farbe{index}", width=16, height=16, alpha=False)
    # Blender speichert linear – Basisfarbe ist bereits linear, Bild ist sRGB → umrechnen
    def to_srgb(c):
        return 12.92 * c if c <= 0.0031308 else 1.055 * (c ** (1 / 2.4)) - 0.055
    px = [to_srgb(color[0]), to_srgb(color[1]), to_srgb(color[2]), 1.0] * (16 * 16)
    img.pixels = px
    img.pack()
    node = mat.node_tree.nodes.new("ShaderNodeTexImage")
    node.image = img
    for l in list(inp.links):
        mat.node_tree.links.remove(l)
    mat.node_tree.links.new(node.outputs["Color"], inp)


NEW_TEXTURES = []


TEMP_IMAGES = []
TEX_BY_IMAGE = {}


def _safe_tex_name(n):
    n = os.path.splitext(bpy.path.basename(n or ""))[0].lower()
    n = "".join(c if (c.isascii() and (c.isalnum() or c == "_")) else "_" for c in n).strip("_")
    return n or "textur"


def save_texture(node, tex_dir):
    """Bild einer Textur-Node als Datei ablegen und der Node eine Bild-Kopie geben, deren Dateiname den
    Texturnamen bestimmt (Sollumz nimmt den Namen aus dem Dateipfad). Die Bilder des Nutzers bleiben unverändert."""
    img = node.image
    if IMG_KEY in img:   # gehört schon zum geöffneten Modell
        return
    if img.name in TEX_BY_IMAGE:
        node.image = TEX_BY_IMAGE[img.name]
        return
    base = _safe_tex_name(img.filepath if img.filepath else img.name)
    name, i = base, 1
    while name in NEW_TEXTURES:
        i += 1
        name = f"{base}_{i}"
    try:
        target = write_image(img, tex_dir, name)   # so, wie es in Blender zu sehen ist (auch ungespeichert Gemaltes)
        ref = img.copy()
        data = target.read_bytes()
        ref.filepath = str(target)   # erst der Pfad, sonst sucht Blender kurz eine Datei ohne Namen
        ref.source = "FILE"
        ref.pack(data=data, data_len=len(data))   # die Datei verschwindet nach dem Übernehmen, das Bild soll bleiben
        ref[NAME_KEY] = json.dumps({"tex": name, "name": ref.name})
        TEMP_IMAGES.append(ref)
        TEX_BY_IMAGE[img.name] = ref
        node.image = ref
        NEW_TEXTURES.append(name)
    except Exception as exc:  # noqa: BLE001
        print("Textur übersprungen:", name, exc)


def plain_meshes(objs):
    return [o for o in objs if o.type == "MESH" and o.visible_get() and stype(o) in ("", "sollumz_none", "SollumType.NONE")]


def prepared_copies(meshes, model):
    """Meshes für GTA vorbereiten (Kopien): Modifikatoren angewendet, Weltlage eingebacken, Materialien kopiert,
    Farbe → Textur, UVs, „UVMap 0“, „Color 1“."""
    scene = bpy.context.scene
    dg = bpy.context.evaluated_depsgraph_get()
    dups = []
    for i, o in enumerate(meshes):
        eo = o.evaluated_get(dg)
        mesh = bpy.data.meshes.new_from_object(eo, preserve_all_data_layers=True, depsgraph=dg)
        mesh.transform(o.matrix_world)
        d = bpy.data.objects.new(f"{model}_teil{i}", mesh)
        scene.collection.objects.link(d)
        if not mesh.materials:
            m = bpy.data.materials.new(f"{model}_standard")
            m.use_nodes = True
            mesh.materials.append(m)
        for si in range(len(mesh.materials)):
            if mesh.materials[si] is None:
                continue
            mesh.materials[si] = mesh.materials[si].copy()
            if str(getattr(mesh.materials[si], "sollum_type", "")) != "sollumz_material_shader":   # GTA-Shader schon fertig
                _ensure_color_texture(mesh.materials[si], f"{i}_{si}", model)
        if not mesh.uv_layers:
            mesh.uv_layers.new(name="UVMap")
            bpy.ops.object.select_all(action="DESELECT")
            d.select_set(True)
            bpy.context.view_layer.objects.active = d
            try:
                bpy.ops.object.mode_set(mode="EDIT")
                bpy.ops.mesh.select_all(action="SELECT")
                bpy.ops.uv.smart_project()
            finally:
                bpy.ops.object.mode_set(mode="OBJECT")
        mesh.uv_layers[0].name = "UVMap 0"
        if "Color 1" not in mesh.color_attributes:
            ca = mesh.color_attributes.new(name="Color 1", type="BYTE_COLOR", domain="CORNER")
            ca.data.foreach_set("color", [1.0] * (len(ca.data) * 4))
        dups.append(d)
    return dups


def collision_material():
    for prefix in ("bl_ext.user_default.sollumz", "bl_ext.blender_org.sollumz", "sollumz"):
        try:
            import importlib
            cm = importlib.import_module(prefix + ".ybn.collision_materials")
            idx = next((i for i, m in enumerate(cm.collisionmats) if m.name == "CONCRETE"), 0)
            return cm.create_collision_material_from_index(idx)
        except Exception:  # noqa: BLE001
            continue
    return None


def new_prop_build(meshes=None, model=None, embed_col=True):
    """Meshes kopieren und in ein Sollumz-Drawable umwandeln (Kollision optional eingebettet, Texturen als Dateien).
    Die Arbeitsobjekte des Nutzers bleiben unverändert. Gibt (root, temporäre Objekte) zurück."""
    model = model or MODEL
    scene = bpy.context.scene
    if meshes is None:
        existing = [o for o in scene.objects if stype(o) == "sollumz_drawable" and o.parent is None and not o.name.startswith("REF_")]
        if existing:
            return existing[0], []
        meshes = plain_meshes(scene.objects)
    if not meshes:
        raise RuntimeError("Keine sichtbaren Objekte gefunden. Modelliere dein Prop als Mesh (z. B. ausgehend vom Würfel).")
    dups = prepared_copies(meshes, model)
    bpy.ops.object.select_all(action="DESELECT")
    for d in dups:
        d.select_set(True)
    bpy.context.view_layer.objects.active = dups[0]
    bpy.ops.sollumz.autoconvertmaterials()
    NEW_TEXTURES.clear()
    TEX_BY_IMAGE.clear()
    tex_dir = EXPORT_DIR / "texturen"
    shutil.rmtree(tex_dir, ignore_errors=True)
    tex_dir.mkdir(parents=True, exist_ok=True)
    for d in dups:
        for m in d.data.materials:
            if not m or not m.node_tree:
                continue
            for n in m.node_tree.nodes:
                if n.bl_idname == "ShaderNodeTexImage" and n.image is not None:
                    n.texture_properties.embedded = False
                    save_texture(n, tex_dir)
    scene.auto_create_embedded_col = embed_col
    scene.create_seperate_drawables = False
    scene.center_drawable_to_selection = False
    before = set(scene.objects)
    bpy.ops.object.select_all(action="DESELECT")
    for d in dups:
        d.select_set(True)
    bpy.context.view_layer.objects.active = dups[0]
    res = bpy.ops.sollumz.converttodrawable()
    if "FINISHED" not in res:
        raise RuntimeError("Sollumz konnte das Modell nicht umwandeln.")
    roots = [o for o in scene.objects if o not in before and stype(o) == "sollumz_drawable"]
    if not roots:
        raise RuntimeError("Sollumz hat kein Drawable erzeugt.")
    root = roots[0]
    temp = [root, *root.children_recursive]
    # Automatische Kollision: Materialien durch ein Kollisionsmaterial ersetzen (Beton = solide, normale Geräusche)
    colmat = collision_material() if embed_col else None
    if colmat is not None:
        for o in temp:
            if o.type == "MESH" and stype(o).startswith("sollumz_bound"):
                o.data.materials.clear()
                o.data.materials.append(colmat)
    return root, temp


def test_mlo():
    """Nur für Tests: zweiten Raum mit Durchgang anbauen, eine Tür innen."""
    W, D, H = MLO_SIZE
    shell = _coll(COLL_SHELL)
    o = bpy.data.objects.new("Anbau Boden", _box_mesh("anbau", (W / 2, -2, -0.2), (W / 2 + 4, 2, 0)))
    o.data.materials.append(_mat("Boden", (0.35, 0.30, 0.26)))
    shell.objects.link(o)
    mlo_add_room("Lager", (W / 2, -2, 0), (W / 2 + 4, 2, H))
    mlo_add_portal("Durchgang Lager", (W / 2 - 0.1, 0, 0), 1.2, 2.2, rot_z=1.5707963)


def test_model():
    """Nur für automatische Tests: wie ein Nutzer etwas modellieren."""
    cube = bpy.data.objects.get("Form")
    bsdf, inp = _base_color_input(cube.active_material)
    inp.default_value = (0.8, 0.05, 0.05, 1.0)
    mod = cube.modifiers.new("Abgerundet", "BEVEL")
    mod.width = 0.08
    mod.segments = 3
    bpy.ops.mesh.primitive_cylinder_add(radius=0.15, depth=1.0, location=(0.0, 0.0, 1.5))


def export_drawable(meshes, model, embed_col):
    """Meshes als <model>.ydr nach EXPORT_DIR (Texturen nach EXPORT_DIR/texturen). Gibt den Pfad zurück."""
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    root, temp = new_prop_build(meshes, model, embed_col)
    try:
        root.name = model
        bpy.ops.object.select_all(action="DESELECT")
        for o in [root, *root.children_recursive]:
            o.hide_select = False
            o.select_set(True)
        bpy.context.view_layer.objects.active = root
        for p in EXPORT_DIR.glob(f"{model}.ydr"):
            p.unlink()
        res = bpy.ops.sollumz.export_assets(
            directory=str(EXPORT_DIR), direct_export=True, limit_to_selected=True, apply_transforms=True,
            use_custom_settings=True, target_formats={"NATIVE"}, target_versions={"GEN8"}, export_ytds=False,
        )
        if "FINISHED" not in res:
            raise RuntimeError("Sollumz hat den Export abgebrochen (Details im Blender-Infofenster).")
        produced = [p for p in EXPORT_DIR.rglob("*.ydr") if p.stem.lower() == model]
        if not produced:
            raise RuntimeError(f"Der Export hat keine {model}.ydr erzeugt.")
        return produced[0]
    finally:
        cleanup_temp(temp)


def cleanup_temp(temp):
    """Umgewandelte Kopien wieder entfernen – der Nutzer arbeitet an seinen Originalen weiter."""
    for im in TEMP_IMAGES:
        try:
            bpy.data.images.remove(im)
        except Exception:  # noqa: BLE001
            pass
    TEMP_IMAGES.clear()
    for o in temp:
        try:
            data = o.data if o.type == "MESH" else None
            bpy.data.objects.remove(o, do_unlink=True)
            if data is not None and data.users == 0:
                bpy.data.meshes.remove(data)
        except Exception:  # noqa: BLE001
            pass


# ---------------------------------------------------------------- Neues Interior (MLO)

def _floats(s, n, default):
    try:
        v = [float(x) for x in str(s).split(",")]
        return v if len(v) == n else default
    except Exception:  # noqa: BLE001
        return default


MLO_POS = _floats(ARGS.get("pos"), 3, [0.0, 0.0, 0.0])
MLO_HEADING = _floats(ARGS.get("heading"), 1, [0.0])[0]
MLO_SIZE = _floats(ARGS.get("size"), 3, [10.0, 8.0, 3.5])
DOORS = []
if ARGS.get("doors"):
    try:
        DOORS = json.loads(Path(ARGS["doors"]).read_text(encoding="utf-8"))
    except Exception:  # noqa: BLE001
        DOORS = []
if not DOORS:
    DOORS = [{"name": "v_ilev_ra_door1_l", "bbMin": [0.0, -0.13, -1.15], "bbMax": [1.1, 0.13, 1.15],
              "pair": {"name": "v_ilev_ra_door1_r", "bbMin": [-1.1, -0.13, -1.15], "bbMax": [0.0, 0.13, 1.15]}}]
COLL_SHELL, COLL_ROOMS, COLL_PORTALS, COLL_DOORS = "Gebäude", "Räume", "Portale", "Türen"


def _coll(name, color=None):
    c = bpy.data.collections.get(name)
    if c is None:
        c = bpy.data.collections.new(name)
        bpy.context.scene.collection.children.link(c)
    if color:
        c.color_tag = color
    return c


def _box_mesh(name, mn, mx):
    import bmesh
    me = bpy.data.meshes.new(name)
    bm = bmesh.new()
    v = [bm.verts.new((mx[0] if i & 1 else mn[0], mx[1] if i & 2 else mn[1], mx[2] if i & 4 else mn[2])) for i in range(8)]
    for f in ((0, 2, 3, 1), (4, 5, 7, 6), (0, 1, 5, 4), (2, 6, 7, 3), (0, 4, 6, 2), (1, 3, 7, 5)):
        bm.faces.new([v[i] for i in f])
    bm.normal_update()
    bm.to_mesh(me)
    bm.free()
    return me


def _mat(name, rgb):
    m = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    m.use_nodes = True
    b = m.node_tree.nodes.get("Principled BSDF")
    if b:
        b.inputs["Base Color"].default_value = (*rgb, 1.0)
    m.diffuse_color = (*rgb, 1.0)
    return m


def mlo_add_room(name, mn, mx):
    o = bpy.data.objects.new(f"Raum: {name}", _box_mesh(f"raum_{name}", mn, mx))
    _coll(COLL_ROOMS, "COLOR_04").objects.link(o)
    o.display_type = "WIRE"
    o.show_in_front = True
    o.hide_render = True
    o.color = (0.2, 0.6, 1.0, 1.0)
    return o


def mlo_add_portal(name, loc, width, height, rot_z=0.0):
    me = bpy.data.meshes.new(f"portal_{name}")
    w = width / 2
    me.from_pydata([(-w, 0, 0), (-w, 0, height), (w, 0, height), (w, 0, 0)], [], [(0, 1, 2, 3)])
    o = bpy.data.objects.new(f"Portal: {name}", me)
    _coll(COLL_PORTALS, "COLOR_03").objects.link(o)
    o.location = loc
    o.rotation_euler = (0, 0, rot_z)
    o.display_type = "WIRE"
    o.show_in_front = True
    o.hide_render = True
    return o


def mlo_add_door(door, loc, rot_z=0.0):
    mn, mx = door["bbMin"], door["bbMax"]
    o = bpy.data.objects.new(f"Tür: {door['name']}", _box_mesh(f"tuer_{door['name']}", mn, mx))
    _coll(COLL_DOORS, "COLOR_02").objects.link(o)
    o["gta_archetype"] = door["name"]
    # Unterkante auf den Boden (viele GTA-Türen haben den Drehpunkt auf halber Höhe)
    o.location = (loc[0], loc[1], loc[2] - mn[2])
    o.rotation_euler = (0, 0, rot_z)
    o.data.materials.append(_mat("Tür (Platzhalter)", (0.55, 0.35, 0.2)))
    return o


def mlo_double_size(door):
    """Breite und Höhe einer Doppeltür aus dieser Tür und ihrem Gegenstück."""
    pair = [door, door.get("pair") or door]
    return (sum(d["bbMax"][0] - d["bbMin"][0] for d in pair) + 0.01, max(d["bbMax"][2] - d["bbMin"][2] for d in pair))


def mlo_add_double_door(door, loc):
    """Zwei Flügel, die in der Mitte (loc) zusammenstoßen; Scharniere außen. Ohne Gegenstück: zweimal dieselbe Tür, eine umgedreht."""
    from math import pi
    def hinge(d):   # Scharnierseite des Modells: -1 = links, 1 = rechts
        return 1 if (d["bbMin"][0] + d["bbMax"][0]) / 2 < -0.15 else -1
    left, right = door, door.get("pair") or door
    if hinge(left) == 1 and hinge(right) == -1:
        left, right = right, left
    res = []
    for d, side in ((left, -1), (right, 1)):
        turn = hinge(d) != side
        x0, x1 = (-d["bbMax"][0], -d["bbMin"][0]) if turn else (d["bbMin"][0], d["bbMax"][0])
        x = -0.005 - x1 if side < 0 else 0.005 - x0
        res.append(mlo_add_door(d, (loc[0] + x, loc[1], loc[2]), pi if turn else 0.0))
    return res


def new_mlo_setup():
    """Vorlage: Boden, vier Wände mit Türöffnung vorne, Decke, ein Raum, ein Portal, eine Tür (oder Doppeltür).
    Ursprung (0/0/0) = Mitte des Bodens = Position auf der Karte."""
    W, D, H = MLO_SIZE
    t = 0.2
    shell = _coll(COLL_SHELL, "COLOR_05")
    def part(name, mn, mx, mat):
        o = bpy.data.objects.new(name, _box_mesh(name, mn, mx))
        o.data.materials.append(mat)
        shell.objects.link(o)
        return o
    wall = _mat("Wand", (0.75, 0.73, 0.70))
    floor = _mat("Boden", (0.35, 0.30, 0.26))
    ceil = _mat("Decke", (0.85, 0.85, 0.85))
    door = DOORS[0]
    double = ARGS.get("double") == "1"
    w, h = mlo_double_size(door) if double else (door["bbMax"][0] - door["bbMin"][0], door["bbMax"][2] - door["bbMin"][2])
    dw, dh = max(0.8, w) + 0.1, max(2.0, h) + 0.05
    part("Boden", (-W / 2, -D / 2, -t), (W / 2, D / 2, 0), floor)
    part("Decke", (-W / 2, -D / 2, H), (W / 2, D / 2, H + t), ceil)
    part("Wand hinten", (-W / 2, D / 2 - t, 0), (W / 2, D / 2, H), wall)
    part("Wand links", (-W / 2, -D / 2, 0), (-W / 2 + t, D / 2, H), wall)
    part("Wand rechts", (W / 2 - t, -D / 2, 0), (W / 2, D / 2, H), wall)
    part("Wand vorne links", (-W / 2, -D / 2, 0), (-dw / 2, -D / 2 + t, H), wall)
    part("Wand vorne rechts", (dw / 2, -D / 2, 0), (W / 2, -D / 2 + t, H), wall)
    part("Wand vorne oben", (-dw / 2, -D / 2, dh), (dw / 2, -D / 2 + t, H), wall)
    mlo_add_room("Hauptraum", (-W / 2 + t, -D / 2 + t, 0), (W / 2 - t, D / 2 - t, H))
    mlo_add_portal("Eingang", (0, -D / 2 + t / 2, 0), dw, dh)
    if double:
        mlo_add_double_door(door, (0, -D / 2 + t / 2, 0))
    else:
        mlo_add_door(door, (-(door["bbMax"][0] - door["bbMin"][0]) / 2 - door["bbMin"][0], -D / 2 + t / 2, 0))
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"


COLL_ENV = "GTA-Umgebung (nur Referenz)"


def _file_is_local(place):
    """Kollisionen von Interiors liegen mal in Weltkoordinaten, mal relativ zum Interior.
    Entscheidung: Liegt die geladene Datei näher am Ursprung als an der Interior-Position → relativ."""
    from mathutils import Vector
    inst = place.get("inst")
    if not inst:
        return False
    pts = [o.matrix_world @ Vector(c) for o in bpy.data.objects if o.type == "MESH" for c in o.bound_box]
    if not pts:
        return False
    center = sum(pts, Vector()) / len(pts)
    return center.length < (center - Vector(inst["pos"])).length


COLL_REF = "Interior (nur Referenz)"
COLL_REF_COL = "Interior-Kollision (nur Referenz)"


def _instance_glbs(models, coll, base, prefix, wire=False):
    """GLB je Modell einmal importieren, dann je Platzierung ein Objekt (gemeinsame Mesh-Daten) in coll anlegen."""
    from mathutils import Matrix, Quaternion
    count = 0
    for m in models:
        glb = m.get("glb")
        if not glb or not Path(glb).exists():
            continue
        before = set(bpy.data.objects)
        try:
            res = bpy.ops.import_scene.gltf(filepath=str(glb))
        except Exception as exc:  # noqa: BLE001
            print("GLB-Import fehlgeschlagen:", glb, exc)
            continue
        new = [o for o in bpy.data.objects if o not in before]
        if "FINISHED" not in res or not new:
            for o in new:
                bpy.data.objects.remove(o, do_unlink=True)
            continue
        bpy.context.view_layer.update()
        meshes = []
        for o in new:
            if o.type == "MESH":
                me = o.data.copy()
                me.transform(o.matrix_world)
                me.name = f"ref_{m['name']}"
                meshes.append(me)
        for o in new:
            bpy.data.objects.remove(o, do_unlink=True)
        for e in m.get("entities", []):
            p, q = e["position"], e["rotation"]
            s = e.get("scale") or [1, 1]
            mw = (Matrix.Translation(p) @ Quaternion((q[3], q[0], q[1], q[2])).to_matrix().to_4x4()
                  @ Matrix.Diagonal((s[0] or 1, s[0] or 1, s[1] or 1, 1)))
            for me in meshes:
                o = bpy.data.objects.new(f"{prefix}: {m['name']}", me)
                coll.objects.link(o)
                o.matrix_world = base @ mw
                o.hide_render = True
                if wire:
                    o.display_type = "WIRE"
                    o.show_in_front = True
                count += 1
    scene = bpy.context.scene
    for o in list(scene.collection.objects):   # Importer-Reste (leere Objekte) entfernen
        if o.type == "EMPTY" and not o.children:
            bpy.data.objects.remove(o, do_unlink=True)
    return count


def mlo_load_surroundings(path):
    """Umliegende GTA-Gebäude als Referenz laden (werden NICHT exportiert).
    Blender-Ursprung = Interior-Position, gedreht um die Interior-Drehung → Weltkoordinaten umrechnen."""
    from mathutils import Matrix, Quaternion
    import math
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
    except Exception as exc:  # noqa: BLE001
        print("Umgebung nicht lesbar:", exc)
        return
    old = bpy.data.collections.get(COLL_ENV)
    if old is not None:
        same = (list(old.get("gta_pos", [])) == [round(v, 2) for v in MLO_POS]
                and round(float(old.get("gta_heading", -999)), 1) == round(MLO_HEADING, 1))
        if same:
            return
        for o in list(old.all_objects):   # Interior wurde verschoben → Umgebung neu laden
            bpy.data.objects.remove(o, do_unlink=True)
        bpy.data.collections.remove(old)
    env = _coll(COLL_ENV, "COLOR_07")
    env["gta_pos"] = [round(v, 2) for v in MLO_POS]
    env["gta_heading"] = round(MLO_HEADING, 1)
    env.hide_select = True
    def tr(p, q, s=None):
        m = Matrix.Translation(p) @ Quaternion((q[3], q[0], q[1], q[2])).to_matrix().to_4x4()
        if s:
            m = m @ Matrix.Diagonal((s[0] or 1, s[0] or 1, s[1] or 1, 1))
        return m
    place = data.get("place")
    if not place:   # neues Interior: Ursprung = Interior-Position, gedreht
        inv = (Matrix.Translation(MLO_POS) @ Matrix.Rotation(math.radians(MLO_HEADING), 4, "Z")).inverted()
    elif place.get("world") and not _file_is_local(place):   # Datei liegt in Weltkoordinaten (z. B. Kollision)
        inv = Matrix.Identity(4)
    else:   # Modell eines Interiors: Welt = Interior-Platzierung · Objekt-Platzierung im Interior
        world = tr(place["inst"]["pos"], place["inst"]["rot"])
        if place.get("ent"):
            e = place["ent"]
            world = world @ tr(e["position"], e["rotation"], e.get("scale"))
        inv = world.inverted()
    count = _instance_glbs(data.get("models", []), env, inv, "GTA")
    print(f"Umgebung: {count} Objekte geladen")
    if count == 0:
        bpy.data.collections.remove(env)
    # Rest des Interiors (Koordinaten relativ zum Interior) → Datei-Koordinaten: inv · Interior-Platzierung
    refs = data.get("mlo") or []
    if refs and place and place.get("inst"):
        base = inv @ tr(place["inst"]["pos"], place["inst"]["rot"])
        for kind, cname, color, prefix in (("model", COLL_REF, "COLOR_06", "Interior"), ("collision", COLL_REF_COL, "COLOR_01", "Kollision")):
            items = [r for r in refs if r.get("kind") == kind]
            if not items:
                continue
            old = bpy.data.collections.get(cname)
            if old is not None:
                for o in list(old.all_objects):
                    bpy.data.objects.remove(o, do_unlink=True)
                bpy.data.collections.remove(old)
            c = _coll(cname, color)
            c.hide_select = True
            n = _instance_glbs(items, c, base, prefix, wire=(kind == "collision"))
            print(f"Referenz {prefix}: {n} Objekte geladen")


def _bbox_world(o):
    from mathutils import Vector
    pts = [o.matrix_world @ Vector(c) for c in o.bound_box]
    return [min(p[i] for p in pts) for i in range(3)], [max(p[i] for p in pts) for i in range(3)]


def _room_of(point, rooms, margin=0.05):
    for i, r in enumerate(rooms):
        mn, mx = r["min"], r["max"]
        if all(mn[k] - margin <= point[k] <= mx[k] + margin for k in range(3)):
            return i + 1          # 0 = draußen (limbo)
    return 0


def mlo_collect():
    """Räume, Portale und Türen für das GTA Tool einsammeln (MLO-lokale Koordinaten = Blender-Welt)."""
    from mathutils import Vector
    bpy.context.view_layer.update()
    warnings = []
    rooms = []
    for o in sorted(_coll(COLL_ROOMS).all_objects, key=lambda x: x.name):
        if o.type != "MESH":
            continue
        mn, mx = _bbox_world(o)
        rooms.append({"name": o.name.replace("Raum:", "").strip() or f"raum{len(rooms) + 1}", "min": mn, "max": mx})
    if not rooms:
        raise RuntimeError("Es gibt keinen Raum. Bitte mindestens einen Raum anlegen (Knopf „Raum hinzufügen“).")
    portals = []
    for o in sorted(_coll(COLL_PORTALS).all_objects, key=lambda x: x.name):
        if o.type != "MESH" or len(o.data.vertices) < 4:
            continue
        loc = [v.co.copy() for v in o.data.vertices][:4]
        # Reihenfolge wie in GTA: unten-links, oben-links, oben-rechts, unten-rechts (in Portal-Ebene)
        loc.sort(key=lambda v: (round(v.x, 3), round(v.z, 3)))
        ordered = [loc[0], loc[1], loc[3], loc[2]] if loc[0].z <= loc[1].z else [loc[1], loc[0], loc[2], loc[3]]
        corners = [list(o.matrix_world @ v) for v in ordered]
        center = sum((Vector(c) for c in corners), Vector()) / 4
        n = (o.matrix_world.to_3x3() @ Vector((0, 1, 0))).normalized()
        a = _room_of(list(center + n * 0.3), rooms)
        b = _room_of(list(center - n * 0.3), rooms)
        if a == b:
            warnings.append(f"{o.name}: liegt nicht zwischen zwei Räumen (beide Seiten: {'draußen' if a == 0 else rooms[a - 1]['name']}).")
        rf, rt = (a, b) if a != 0 else (b, a)
        portals.append({"name": o.name, "corners": corners, "from": rf, "to": rt, "center": list(center)})
    doors = []
    for o in sorted(_coll(COLL_DOORS).all_objects, key=lambda x: x.name):
        arch = o.get("gta_archetype")
        if not arch:
            continue
        p = list(o.matrix_world.translation)
        q = o.matrix_world.to_quaternion()
        mn, mx = _bbox_world(o)
        mid = [(mn[i] + mx[i]) / 2 for i in range(3)]
        room = _room_of(mid, rooms)
        best, bd = -1, 2.0
        for i, pt in enumerate(portals):
            d = (Vector(pt["center"]) - Vector(mid)).length
            if d < bd:
                best, bd = i, d
        if room == 0 and best >= 0:
            room = portals[best]["from"] or portals[best]["to"]
        doors.append({"archetype": str(arch), "position": p, "rotation": [q.x, q.y, q.z, q.w], "room": room, "portal": best})
    return {"rooms": rooms, "portals": portals, "doors": doors, "warnings": warnings,
            "position": MLO_POS, "heading": MLO_HEADING}


def export_collision(meshes, name):
    """Kollision der Gebäudehülle als .ybn im Raum des Interiors (ohne Kartenposition und Drehung, wie bei GTA)."""
    scene = bpy.context.scene
    dg = bpy.context.evaluated_depsgraph_get()
    dups = []
    for i, o in enumerate(meshes):
        mesh = bpy.data.meshes.new_from_object(o.evaluated_get(dg), depsgraph=dg)
        mesh.transform(o.matrix_world)
        mesh.materials.clear()
        d = bpy.data.objects.new(f"{name}_teil{i}", mesh)
        scene.collection.objects.link(d)
        dups.append(d)
    scene.create_seperate_composites = False
    scene.center_composite_to_selection = False
    before = set(scene.objects)
    bpy.ops.object.select_all(action="DESELECT")
    for d in dups:
        d.select_set(True)
    bpy.context.view_layer.objects.active = dups[0]
    res = bpy.ops.sollumz.converttocomposite()
    if "FINISHED" not in res:
        cleanup_temp(dups)
        raise RuntimeError("Sollumz konnte die Kollision nicht erzeugen.")
    roots = [o for o in scene.objects if o not in before and stype(o) == "sollumz_bound_composite"]
    temp = list(dups)
    try:
        if not roots:
            raise RuntimeError("Sollumz hat keine Kollision erzeugt.")
        root = roots[0]
        temp += [root, *root.children_recursive]
        root.name = name
        colmat = collision_material()
        for o in [root, *root.children_recursive]:
            if o.type == "MESH" and colmat is not None:
                o.data.materials.clear()
                o.data.materials.append(colmat)
        bpy.ops.object.select_all(action="DESELECT")
        for o in [root, *root.children_recursive]:
            o.select_set(True)
        bpy.context.view_layer.objects.active = root
        for p in EXPORT_DIR.glob(f"{name}.ybn"):
            p.unlink()
        res = bpy.ops.sollumz.export_assets(directory=str(EXPORT_DIR), direct_export=True, limit_to_selected=True,
                                            apply_transforms=True, use_custom_settings=True,
                                            target_formats={"NATIVE"}, target_versions={"GEN8"})
        if "FINISHED" not in res or not (EXPORT_DIR / f"{name}.ybn").exists():
            raise RuntimeError("Die Kollision (.ybn) konnte nicht exportiert werden.")
    finally:
        cleanup_temp(list(dict.fromkeys(temp)))


def do_export_new_mlo():
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    shell_meshes = plain_meshes(_coll(COLL_SHELL).all_objects)
    if not shell_meshes:
        raise RuntimeError("Die Sammlung „Gebäude“ ist leer – dort gehört die Hülle (Wände, Boden, Decke) hinein.")
    data = mlo_collect()
    export_drawable(shell_meshes, f"{MODEL}_shell", embed_col=False)
    export_collision(shell_meshes, MODEL)
    (EXPORT_DIR / "mlo.json").write_text(json.dumps(data, indent=1), encoding="utf-8")
    if ARGS.get("blend-save"):
        try:
            bpy.ops.wm.save_as_mainfile(filepath=str(ARGS["blend-save"]), copy=True)
        except Exception as exc:  # noqa: BLE001
            print("Blend nicht gespeichert:", exc)
    STATE["exports"] += 1
    STATE["last"] = time.time()
    STATE["error"] = None
    write_status("exported", files=[str(EXPORT_DIR / "mlo.json")], warnings=data["warnings"])


class GTATOOL_OT_mlo_add_room(bpy.types.Operator):
    bl_idname = "gtatool.mlo_add_room"
    bl_label = "Raum hinzufügen"
    bl_description = "Neuer Raum (Box) am 3D-Cursor – mit S skalieren, sodass er den Raum ausfüllt"

    def execute(self, context):
        c = context.scene.cursor.location
        n = len([o for o in _coll(COLL_ROOMS).all_objects]) + 1
        o = mlo_add_room(f"Raum {n}", (c.x - 2, c.y - 2, c.z), (c.x + 2, c.y + 2, c.z + 3))
        bpy.ops.object.select_all(action="DESELECT")
        o.select_set(True)
        context.view_layer.objects.active = o
        return {"FINISHED"}


class GTATOOL_OT_mlo_add_portal(bpy.types.Operator):
    bl_idname = "gtatool.mlo_add_portal"
    bl_label = "Portal (Durchgang) hinzufügen"
    bl_description = "Rahmen für eine Tür-/Fensteröffnung am 3D-Cursor – in die Öffnung schieben (G) und drehen (R Z)"

    def execute(self, context):
        c = context.scene.cursor.location
        n = len([o for o in _coll(COLL_PORTALS).all_objects]) + 1
        o = mlo_add_portal(f"Durchgang {n}", (c.x, c.y, c.z), 1.2, 2.2)
        bpy.ops.object.select_all(action="DESELECT")
        o.select_set(True)
        context.view_layer.objects.active = o
        return {"FINISHED"}


def _door_items(self, context):
    return [(str(i), d["name"], f"{d['bbMax'][0] - d['bbMin'][0]:.2f} × {d['bbMax'][2] - d['bbMin'][2]:.2f} m") for i, d in enumerate(DOORS)]


class GTATOOL_OT_mlo_add_door(bpy.types.Operator):
    bl_idname = "gtatool.mlo_add_door"
    bl_label = "Tür einfügen"
    bl_description = "GTA-Tür am 3D-Cursor einfügen (Platzhalter in Originalgröße, Drehpunkt = Scharnier)"
    door: bpy.props.EnumProperty(name="Tür", items=_door_items)

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self, width=360)

    def execute(self, context):
        d = DOORS[int(self.door)]
        o = mlo_add_door(d, tuple(context.scene.cursor.location))
        bpy.ops.object.select_all(action="DESELECT")
        o.select_set(True)
        context.view_layer.objects.active = o
        return {"FINISHED"}


class GTATOOL_OT_mlo_add_double_door(bpy.types.Operator):
    bl_idname = "gtatool.mlo_add_double_door"
    bl_label = "Doppeltür einfügen"
    bl_description = "Zwei GTA-Türen als Flügel am 3D-Cursor einfügen – sie stoßen in der Mitte zusammen und gehen beide auf"
    door: bpy.props.EnumProperty(name="Tür", items=_door_items)
    portal: bpy.props.BoolProperty(name="Passendes Portal (Durchgang) mit anlegen", default=True)

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self, width=360)

    def execute(self, context):
        d = DOORS[int(self.door)]
        c = tuple(context.scene.cursor.location)
        new = mlo_add_double_door(d, c)
        if self.portal:
            w, h = mlo_double_size(d)
            n = len(_coll(COLL_PORTALS).all_objects) + 1
            new.append(mlo_add_portal(f"Durchgang {n}", c, w + 0.1, h + 0.05))
        bpy.ops.object.select_all(action="DESELECT")
        for o in new:
            o.select_set(True)
        context.view_layer.objects.active = new[0]
        return {"FINISHED"}


def do_export_new_prop():
    produced = export_drawable(None, MODEL, True)
    STATE["exports"] += 1
    STATE["last"] = time.time()
    STATE["error"] = None
    write_status("exported", files=[str(produced)])


def do_export():
    EXPORT_DIR.mkdir(parents=True, exist_ok=True)
    if IS_MLO:
        do_export_new_mlo()
        return
    if IS_NEW:
        do_export_new_prop()
        return
    if IS_ANIM:
        do_export_anim()
        return
    if IS_GENERIC:
        do_export_ydd()
        return
    frags = fragments()
    if not frags:
        raise RuntimeError("Kein Sollumz-Fragment in der Szene gefunden. Wurde das Fahrzeug gelöscht?")
    if not any(o.name.lower() == MODEL for o in frags):
        names = ", ".join(o.name for o in frags)
        raise RuntimeError(f"Das Fragment muss „{MODEL}“ heißen (gefunden: {names}). Bitte zurück umbenennen.")
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    with textures_for_export(frags):
        res = bpy.ops.sollumz.export_assets(
            directory=str(EXPORT_DIR),
            direct_export=True,
            limit_to_selected=False,
            apply_transforms=True,
            use_custom_settings=True,
            target_formats={"NATIVE"},
            target_versions={"GEN8"},
            export_ytds=False,
        )
    if "FINISHED" not in res:
        raise RuntimeError("Sollumz hat den Export abgebrochen (Details im Blender-Infofenster).")
    produced = [p for p in EXPORT_DIR.rglob("*.yft") if p.stem.lower() in (MODEL, MODEL + "_hi")]
    if not produced:
        raise RuntimeError(f"Der Export hat keine {MODEL}.yft erzeugt.")
    STATE["exports"] += 1
    STATE["last"] = time.time()
    STATE["error"] = None
    write_status("exported", files=[str(p) for p in produced])


def test_edit():
    """Nur für automatische Tests: Kopf-Rotation in allen Keyframes deutlich verändern."""
    arm = bpy.data.objects.get("Skelett")
    action = arm.animation_data.action
    if hasattr(action, "fcurves"):          # Blender 4.x
        fcurves = list(action.fcurves)
    else:                                   # Blender 5: Kurven liegen je Slot in einer „Channelbag“
        from bpy_extras import anim_utils
        cb = anim_utils.action_get_channelbag_for_slot(action, arm.animation_data.action_slot)
        fcurves = list(cb.fcurves) if cb else []
    target = [fc for fc in fcurves if fc.data_path == 'pose.bones["SKEL_Head"].rotation_quaternion' and fc.array_index == 1]
    if not target:
        target = [fc for fc in fcurves if fc.data_path.endswith("rotation_quaternion") and fc.array_index == 1][:1]
    for fc in target:
        for kp in fc.keyframe_points:
            kp.co[1] += 0.35
        fc.update()
    print("TEST-EDIT", [fc.data_path for fc in target])


# ---------------------------------------------------------------- Fahrzeug: Blaulicht & Extras
# GTA: Blaulicht-Punkte = Bones „siren1“ … „siren20“ (Licht/Corona sitzt am Bone), leuchtende Gläser = „siren_glassN“.
# Extras = Bone „extra_N“ (10 heißt „extra_ten“) mit eigenem Teil + eigener Kollision (sonst nicht schaltbar).
# Bone-Tags berechnet Sollumz beim Export aus dem Namen – sie stimmen mit GTA überein.

MAX_SIRENS = 20
MAX_EXTRAS = 14


def extra_bone_name(n):
    return "extra_ten" if n == 10 else f"extra_{n}"


def extra_number(name):
    n = name.lower()
    if n == "extra_ten":
        return 10
    if n.startswith("extra_") and n[6:].isdigit():
        return int(n[6:])
    return None


def vehicle_frag():
    for o in fragments():
        if o.type == "ARMATURE" and o.data.bones.get("chassis") is not None:
            return o
    return None


def _frag_parts(frag):
    drawables = [c for c in frag.children if stype(c) == "sollumz_drawable"]
    composite = next((c for c in frag.children if stype(c) == "sollumz_bound_composite"), None)
    return (drawables[0] if drawables else None), composite


def siren_numbers(frag):
    out = []
    for b in frag.data.bones:
        n = b.name.lower()
        if n.startswith("siren") and n[5:].isdigit():
            out.append(int(n[5:]))
    return sorted(out)


def extra_numbers(frag):
    return sorted(n for n in (extra_number(b.name) for b in frag.data.bones) if n)


def _set_rot_flags(bone):
    bp = bone.bone_properties
    if not len(bp.flags):
        for f in ("RotX", "RotY", "RotZ"):
            bp.flags.add().name = f


def _edit_armature(frag):
    bpy.ops.object.select_all(action="DESELECT")
    frag.hide_set(False)
    frag.select_set(True)
    bpy.context.view_layer.objects.active = frag
    bpy.ops.object.mode_set(mode="EDIT")


def add_bones(frag, items):
    """items: [(name, (x, y, z) im Fahrzeug-Raum, parent-name)] → neue Bones (Länge 5 cm, wie GTA)."""
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    _edit_armature(frag)
    try:
        eb = frag.data.edit_bones
        for name, pos, parent in items:
            b = eb.new(name)
            b.head = pos
            b.tail = (pos[0], pos[1] + 0.05, pos[2])
            b.parent = eb.get(parent) or eb.get("chassis")
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")
    for name, _, _ in items:
        _set_rot_flags(frag.data.bones[name])


def _bone_at(frag, point):
    """Bone des Teils unter dem Punkt (z. B. Lichtbalken = extra_1) – sonst chassis."""
    best, dist = None, 1e9
    for o in frag.children_recursive:
        if o.type != "MESH" or stype(o) != "sollumz_drawable_model" or not o.vertex_groups:
            continue
        bb = [o.matrix_world @ v.co for v in o.data.vertices[:2000]] if o.data.vertices else []
        if not bb:
            continue
        mn = [min(v[i] for v in bb) for i in range(3)]
        mx = [max(v[i] for v in bb) for i in range(3)]
        inside = all(mn[i] - 0.03 <= point[i] <= mx[i] + 0.03 for i in range(3))
        if not inside:
            continue
        vol = (mx[0] - mn[0]) * (mx[1] - mn[1]) * (mx[2] - mn[2])
        if vol < dist:
            best, dist = o.vertex_groups[0].name, vol
    if best and frag.data.bones.get(best) is not None and not best.lower().startswith("siren"):
        return best
    return "chassis"


def vehicle_add_siren(point, mirror=False):
    frag = vehicle_frag()
    if frag is None:
        raise RuntimeError("Kein Fahrzeug in der Szene.")
    used = set(siren_numbers(frag))
    free = [n for n in range(1, MAX_SIRENS + 1) if n not in used]
    pts = [tuple(point)]
    if mirror and abs(point[0]) > 0.02:
        pts.append((-point[0], point[1], point[2]))
    if len(free) < len(pts):
        raise RuntimeError(f"GTA erlaubt höchstens {MAX_SIRENS} Blaulicht-Punkte – alle belegt.")
    inv = frag.matrix_world.inverted()
    items = []
    for i, p in enumerate(pts):
        lp = inv @ __import__("mathutils").Vector(p)
        items.append((f"siren{free[i]}", tuple(lp), _bone_at(frag, p)))
    add_bones(frag, items)
    return [n for n, _, _ in items]


def _delete_bone_geometry(frag, names):
    """Alles löschen, was an diesen Bones hängt: Teile (Vertex-Gruppen), Kollisionen, die Bones selbst."""
    names = set(names)
    removed_objs = 0
    for o in list(frag.children_recursive):
        if o.type != "MESH":
            continue
        st = stype(o)
        if st.startswith("sollumz_bound"):
            c = next((c for c in o.constraints if c.type == "COPY_TRANSFORMS" and c.subtarget), None)
            if c is not None and c.subtarget in names:
                bpy.data.objects.remove(o, do_unlink=True)
                removed_objs += 1
            continue
        if st != "sollumz_drawable_model":
            continue
        idx = {g.index for g in o.vertex_groups if g.name in names}
        if not idx:
            continue
        doomed = [v.index for v in o.data.vertices if any(g.group in idx and g.weight > 0.5 for g in v.groups)]
        if len(doomed) >= len(o.data.vertices):
            bpy.data.objects.remove(o, do_unlink=True)
            removed_objs += 1
            continue
        if doomed:
            import bmesh
            bm = bmesh.new()
            bm.from_mesh(o.data)
            bm.verts.ensure_lookup_table()
            bmesh.ops.delete(bm, geom=[bm.verts[i] for i in doomed], context="VERTS")
            bm.to_mesh(o.data)
            bm.free()
            # auch in den anderen LOD-Stufen nicht mehr benutzen
        for g in [g for g in o.vertex_groups if g.name in names]:
            o.vertex_groups.remove(g)
    _edit_armature(frag)
    try:
        eb = frag.data.edit_bones
        for n in names:
            b = eb.get(n)
            if b is None:
                continue
            for ch in list(b.children):
                if ch.name not in names:
                    ch.parent = b.parent
            eb.remove(b)
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")
    return removed_objs


def vehicle_remove_sirens():
    frag = vehicle_frag()
    if frag is None:
        raise RuntimeError("Kein Fahrzeug in der Szene.")
    names = [b.name for b in frag.data.bones if b.name.lower().startswith("siren")]
    if not names:
        raise RuntimeError("Das Fahrzeug hat keine Blaulicht-Punkte.")
    _delete_bone_geometry(frag, names)
    return len(names)


def vehicle_remove_extra(n):
    frag = vehicle_frag()
    name = extra_bone_name(n)
    if frag is None or frag.data.bones.get(name) is None:
        raise RuntimeError(f"Extra {n} gibt es nicht.")
    # alles darunter (z. B. Blaulichter auf dem Lichtbalken) gehört dazu
    names = [name] + [b.name for b in frag.data.bones[name].children_recursive]
    _delete_bone_geometry(frag, names)
    return names


def _belongs(o, root):
    p = o.parent
    while p is not None:
        if p == root:
            return True
        p = p.parent
    return False


def _image_has_data(img):
    if img.packed_file:
        return True
    try:
        return bool(img.filepath) and Path(bpy.path.abspath(img.filepath)).is_file()
    except Exception:  # noqa: BLE001
        return False


def attach_parts(spec_path):
    """Teile (.yft/.ydr) an gewählter Stelle als Extras ins Fahrzeug einbauen (vom GTA Tool, ohne Fenster).
    spec: {"parts": [{"file", "pos": [x,y,z], "rot": [x,y,z,w] (GTA-Quaternion), "extra": n|null}]}"""
    import mathutils
    with open(spec_path, encoding="utf-8") as fh:
        spec = json.load(fh)
    frag = vehicle_frag()
    if frag is None:
        raise RuntimeError("Kein Fahrzeug in der Szene.")
    done = []
    for p in spec.get("parts", []):
        f = Path(p["file"])
        before = set(bpy.data.objects)
        res = bpy.ops.sollumz.import_assets(directory=str(f.parent), files=[{"name": f.name}], use_custom_settings=True)
        if "FINISHED" not in res:
            raise RuntimeError(f"Sollumz konnte {f.name} nicht importieren.")
        new = [o for o in bpy.data.objects if o not in before]
        pos = p.get("pos") or [0, 0, 0]
        q = p.get("rot") or [0, 0, 0, 1]
        place = mathutils.Matrix.Translation(pos) @ mathutils.Quaternion((q[3], q[0], q[1], q[2])).to_matrix().to_4x4()
        for r in [o for o in new if o.parent is None]:
            r.matrix_world = place @ r.matrix_world
        bpy.context.view_layer.update()
        meshes = [o for o in new if o.type == "MESH" and stype(o) == "sollumz_drawable_model" and o.data.vertices]
        if not meshes:
            raise RuntimeError(f"{f.name} enthält kein sichtbares Modell.")
        n = vehicle_make_extra(meshes, p.get("extra"))
        for o in new:
            if o.name in bpy.data.objects:
                bpy.data.objects.remove(o, do_unlink=True)
        done.append({"file": f.name, "extra": n})
        print("ANGEBAUT", f.name, "→ Extra", n)
    STATE["attached"] = done
    return done


def _template_col_material(composite):
    for o in (composite.children if composite else []):
        if o.type == "MESH" and o.data.materials and o.data.materials[0] is not None:
            return o.data.materials[0]
    return collision_material()


def vehicle_make_extra(meshes, n=None):
    """Ausgewählte Meshes → neues Extra (eigenes Teil + Bone + Kollisionsbox). Gibt die Nummer zurück."""
    import mathutils
    frag = vehicle_frag()
    if frag is None:
        raise RuntimeError("Kein Fahrzeug in der Szene.")
    drawable, composite = _frag_parts(frag)
    if drawable is None or composite is None:
        raise RuntimeError("Fahrzeug ohne Modell oder Kollision – Extra kann nicht angelegt werden.")
    meshes = [m for m in meshes if m.type == "MESH" and not stype(m).startswith("sollumz_bound")]
    if not meshes:
        raise RuntimeError("Bitte zuerst das Teil auswählen, das ein Extra werden soll (Klick darauf).")
    used = set(extra_numbers(frag))
    if n is None:
        free = [i for i in range(1, MAX_EXTRAS + 1) if i not in used]
        if not free:
            raise RuntimeError(f"Alle {MAX_EXTRAS} Extras sind belegt.")
        n = free[0]
    name = extra_bone_name(n)
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")

    own = [m for m in meshes if stype(m) == "sollumz_drawable_model" and _belongs(m, frag)]   # Teile des Autos (z. B. Lichtbalken)
    foreign = [m for m in meshes if m not in own]                     # neu importierte Teile
    parts = []
    if foreign:
        dups = prepared_copies(foreign, MODEL)
        bpy.ops.object.select_all(action="DESELECT")
        for d in dups:
            d.select_set(True)
        bpy.context.view_layer.objects.active = dups[0]
        bpy.ops.sollumz.autoconvertmaterials()
        for d in dups:
            for m in d.data.materials:
                if m and m.node_tree:
                    for node in m.node_tree.nodes:
                        if node.bl_idname == "ShaderNodeTexImage" and node.image is not None and IMG_KEY not in node.image:
                            node.texture_properties.embedded = False  # Textur kommt in die .ytd des Fahrzeugs (GTA Tool)
                            if _image_has_data(node.image):           # fehlende Bilder: Name bleibt, Textur kommt aus der .ytd
                                tex_dir = EXPORT_DIR / "texturen"
                                tex_dir.mkdir(parents=True, exist_ok=True)
                                save_texture(node, tex_dir)
        if len(dups) > 1:
            bpy.ops.object.select_all(action="DESELECT")
            for d in dups:
                d.select_set(True)
            bpy.context.view_layer.objects.active = dups[0]
            bpy.ops.object.join()
        new = dups[0]
        new.name = name
        for o in foreign:   # Original (z. B. importiertes .obj) ausblenden, nicht löschen
            o.hide_set(True)
            o.hide_render = True
        mw = new.matrix_world.copy()
        new.parent = drawable
        new.matrix_world = mw
        try:
            from importlib import import_module
            dh = None
            for prefix in ("bl_ext.user_default.sollumz", "bl_ext.blender_org.sollumz", "sollumz"):
                try:
                    dh = import_module(prefix + ".tools.drawablehelper")
                    break
                except Exception:  # noqa: BLE001
                    continue
            dh.convert_obj_to_model(new)
        except Exception as exc:  # noqa: BLE001
            raise RuntimeError(f"Teil konnte nicht umgewandelt werden: {exc}")
        mod = new.modifiers.new("skel", "ARMATURE")
        mod.object = frag
        parts.append(new)
    parts += own

    # Mittelpunkt der Auswahl (Weltlage) → Bone-Position
    pts = [p.matrix_world @ v.co for p in parts for v in p.data.vertices]
    if not pts:
        raise RuntimeError("Das ausgewählte Teil hat keine Punkte.")
    mn = mathutils.Vector([min(v[i] for v in pts) for i in range(3)])
    mx = mathutils.Vector([max(v[i] for v in pts) for i in range(3)])
    center = (mn + mx) / 2
    inv = frag.matrix_world.inverted()
    if frag.data.bones.get(name) is None:
        add_bones(frag, [(name, tuple(inv @ center), "chassis")])
    bone = frag.data.bones[name]
    bone.sollumz_use_physics = True

    # Alle Punkte der Teile hängen zu 100 % am Extra-Bone
    for p in parts:
        for g in list(p.vertex_groups):
            p.vertex_groups.remove(g)
        g = p.vertex_groups.new(name=name)
        g.add([v.index for v in p.data.vertices], 1.0, "REPLACE")
        if not any(m.type == "ARMATURE" for m in p.modifiers):
            mod = p.modifiers.new("skel", "ARMATURE")
            mod.object = frag

    # Kollisionsbox im Bone-Raum (ohne eigene Kollision lässt sich ein Extra im Spiel nicht schalten)
    head = frag.matrix_world @ bone.head_local
    lmn, lmx = mn - head, mx - head
    for i in range(3):   # flache Teile: mind. 2 cm dick
        if lmx[i] - lmn[i] < 0.02:
            lmn[i] -= 0.01
            lmx[i] += 0.01
    col = bpy.data.objects.new(name + ".col", _box_mesh(name + ".col", tuple(lmn), tuple(lmx)))
    col.sollum_type = "sollumz_bound_geometry"
    mat = _template_col_material(composite)
    if mat is not None:
        col.data.materials.append(mat)
    for c in composite.users_collection:
        c.objects.link(col)
    col.parent = composite
    con = col.constraints.new("COPY_TRANSFORMS")
    con.target = frag
    con.subtarget = name
    try:
        con.target_space = "POSE"
        con.owner_space = "LOCAL"
    except Exception:  # noqa: BLE001
        pass
    return n


class GTATOOL_OT_add_siren(bpy.types.Operator):
    bl_idname = "gtatool.add_siren"
    bl_label = "Blaulicht-Punkt am 3D-Cursor"
    bl_description = "Neuer Blaulicht-Punkt (Bone sirenN) an der Stelle des 3D-Cursors – Shift + Rechtsklick setzt den Cursor aufs Auto"
    mirror: bpy.props.BoolProperty(name="Gespiegelt (links + rechts)", default=False)

    def execute(self, context):
        try:
            names = vehicle_add_siren(context.scene.cursor.location, self.mirror)
            self.report({"INFO"}, "Blaulicht-Punkt angelegt: " + ", ".join(names))
            return {"FINISHED"}
        except Exception as exc:  # noqa: BLE001
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}


class GTATOOL_OT_remove_sirens(bpy.types.Operator):
    bl_idname = "gtatool.remove_sirens"
    bl_label = "Alle Blaulichter entfernen"
    bl_description = "Löscht alle Blaulicht-Punkte und -Gläser (siren…) samt Leuchten"

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        try:
            n = vehicle_remove_sirens()
            self.report({"INFO"}, f"{n} Blaulicht-Bones entfernt.")
            return {"FINISHED"}
        except Exception as exc:  # noqa: BLE001
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}


def _extra_items(self, context):
    frag = vehicle_frag()
    nums = extra_numbers(frag) if frag else []
    return [(str(n), f"Extra {n}", "") for n in nums] or [("0", "keine Extras", "")]


class GTATOOL_OT_remove_extra(bpy.types.Operator):
    bl_idname = "gtatool.remove_extra"
    bl_label = "Extra entfernen"
    bl_description = "Löscht ein Extra komplett (Teil, Kollision und alles, was daran hängt – z. B. Blaulichter auf dem Lichtbalken)"
    extra: bpy.props.EnumProperty(name="Extra", items=_extra_items)

    def execute(self, context):
        try:
            if self.extra == "0":
                raise RuntimeError("Das Fahrzeug hat keine Extras.")
            names = vehicle_remove_extra(int(self.extra))
            self.report({"INFO"}, "Entfernt: " + ", ".join(names))
            return {"FINISHED"}
        except Exception as exc:  # noqa: BLE001
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}


class GTATOOL_OT_make_extra(bpy.types.Operator):
    bl_idname = "gtatool.make_extra"
    bl_label = "Auswahl als neues Extra"
    bl_description = "Macht die ausgewählten Teile zu einem Extra (im Spiel an-/abschaltbar). Auch für importierte Teile, z. B. Lichtbalken oder Rammschutz"

    def execute(self, context):
        try:
            n = vehicle_make_extra(list(context.selected_objects))
            self.report({"INFO"}, f"Extra {n} angelegt.")
            return {"FINISHED"}
        except Exception as exc:  # noqa: BLE001
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}


VEHICLE_OPS = (GTATOOL_OT_add_siren, GTATOOL_OT_remove_sirens, GTATOOL_OT_remove_extra, GTATOOL_OT_make_extra)


def draw_vehicle_tools(col):
    frag = vehicle_frag()
    if frag is None:
        return
    col.separator()
    box = col.box()
    box.label(text="Blaulicht & Extras", icon="LIGHT_SUN")
    sir = siren_numbers(frag)
    ext = extra_numbers(frag)
    box.label(text=f"Blaulicht-Punkte: {len(sir)} / {MAX_SIRENS}")
    box.label(text="Extras: " + (", ".join(str(n) for n in ext) if ext else "keine"))
    r = box.row(align=True)
    r.operator(GTATOOL_OT_add_siren.bl_idname, text="Punkt", icon="ADD").mirror = False
    r.operator(GTATOOL_OT_add_siren.bl_idname, text="Links + rechts", icon="MOD_MIRROR").mirror = True
    box.label(text="Cursor setzen: Shift + Rechtsklick")
    box.operator(GTATOOL_OT_remove_sirens.bl_idname, icon="TRASH")
    box.separator()
    box.operator(GTATOOL_OT_make_extra.bl_idname, icon="PLUS")
    box.operator_menu_enum(GTATOOL_OT_remove_extra.bl_idname, "extra", text="Extra entfernen", icon="X")
    box.label(text="Farbe/Muster: im GTA Tool einstellen")


# ---------------------------------------------------------------- Tier (Animal Studio)
# Ein GTA-Tier besteht aus mehreren Teilen (head, uppr, lowr …). Der Körper steckt fast immer in „head“, die übrigen Teile
# sind bei GTA selbst nur ein einziges Dreieck. Ein eigenes 3D-Modell wird genauso eingebaut: alles in den Körper-Teil.
# Das Spiel setzt je Teil genau EINE Farbtextur ein – mehrere Bilder kommen deshalb zusammen in eine Textur.

OWN_COLL = "Eigenes Modell"
ANIMAL = {"high": {}}
MAX_TRIS = 40000


def animal_parts():
    """Modell-Teile des Tieres, das mit den meisten Flächen (Körper) zuerst."""
    parts = [o for o in model_objects(clothing_root()) if o.type == "MESH" and stype(o) == "sollumz_drawable_model"]
    if not parts:
        raise RuntimeError("Das Tier wurde in der Szene nicht gefunden. Wurde es gelöscht?")
    return sorted(parts, key=lambda o: -len(o.data.polygons))


def _coords(mesh):
    import numpy as np
    v = np.empty(len(mesh.vertices) * 3, dtype=np.float32)
    mesh.vertices.foreach_get("co", v)
    return v.reshape(-1, 3)


def _mesh_state(mesh):
    import hashlib
    return hashlib.md5(_coords(mesh).tobytes()).hexdigest() if mesh else None


def _lods(o):
    return [o.sz_lods.high, o.sz_lods.medium, o.sz_lods.low, o.sz_lods.very_low]


def animal_remember():
    for o in animal_parts():
        high = o.sz_lods.high.mesh
        ANIMAL["high"][o.name] = {"state": _mesh_state(high), "polys": [len(x.mesh.polygons) if x.mesh else 0 for x in _lods(o)],
                                  "lods": [_mesh_state(x.mesh) for x in _lods(o)]}


def _decimated(o, mesh, ratio):
    """Vereinfachte Kopie eines Meshes; Gewichte, UVs und Farben bleiben erhalten."""
    tmp = bpy.data.objects.new("gta_lod", mesh.copy())
    bpy.context.scene.collection.objects.link(tmp)
    try:
        if not tmp.vertex_groups:   # die Namen der Gruppen stecken seit Blender 3 im Mesh
            for g in o.vertex_groups:
                tmp.vertex_groups.new(name=g.name)
        m = tmp.modifiers.new("Weniger", "DECIMATE")
        m.ratio = max(0.01, min(1.0, ratio))
        m.use_collapse_triangulate = True
        dg = bpy.context.evaluated_depsgraph_get()
        dg.update()
        return bpy.data.meshes.new_from_object(tmp.evaluated_get(dg), preserve_all_data_layers=True, depsgraph=dg)
    finally:
        old = tmp.data
        bpy.data.objects.remove(tmp, do_unlink=True)
        bpy.data.meshes.remove(old)


def animal_refresh_lods():
    """Wurde nur das nahe Modell umgeformt, die Fern-Modelle daraus neu erzeugen – sonst springt das Tier aus der Entfernung zurück."""
    for o in animal_parts():
        was = ANIMAL["high"].get(o.name)
        if was is None or not o.sz_lods.high.mesh:
            continue
        now = _mesh_state(o.sz_lods.high.mesh)
        if now == was["state"]:
            continue
        for i, lod in enumerate(_lods(o)):
            if i == 0 or not lod.mesh or was["polys"][0] < 50 or _mesh_state(lod.mesh) != was["lods"][i]:
                continue
            lod.mesh = _decimated(o, o.sz_lods.high.mesh, was["polys"][i] / max(1, was["polys"][0]))
            was["lods"][i] = _mesh_state(lod.mesh)
        was["state"] = now


def _bounds(objs, dg=None):
    from mathutils import Vector
    pts = []
    for o in objs:
        eo = o.evaluated_get(dg) if dg else o
        pts += [o.matrix_world @ Vector(c) for c in eo.bound_box]
    lo = Vector([min(p[i] for p in pts) for i in range(3)])
    hi = Vector([max(p[i] for p in pts) for i in range(3)])
    return lo, hi


def own_meshes():
    """Eigene Objekte des Nutzers: alles Sichtbare, das nicht zum Tier gehört."""
    return plain_meshes(bpy.context.scene.objects)


def own_holder(create=False):
    e = bpy.data.objects.get(OWN_COLL)
    if e is None and create:
        e = bpy.data.objects.new(OWN_COLL, None)
        e.empty_display_size = 0.3
        bpy.context.scene.collection.objects.link(e)
    return e


def animal_import(path):
    p = Path(path)
    ext = p.suffix.lower()
    before = set(bpy.data.objects)
    if ext in (".glb", ".gltf"):
        bpy.ops.import_scene.gltf(filepath=str(p))
    elif ext == ".fbx":
        if hasattr(bpy.ops.wm, "fbx_import"):
            bpy.ops.wm.fbx_import(filepath=str(p))
        else:
            bpy.ops.import_scene.fbx(filepath=str(p))
    elif ext == ".obj":
        bpy.ops.wm.obj_import(filepath=str(p))
    elif ext == ".stl":
        bpy.ops.wm.stl_import(filepath=str(p))
    elif ext == ".blend":
        with bpy.data.libraries.load(str(p), link=False) as (src, dst):
            dst.objects = list(src.objects)
        for o in dst.objects:
            if o is not None:
                bpy.context.scene.collection.objects.link(o)
    else:
        raise RuntimeError(f"Dieses Format wird nicht unterstützt: {ext}. Möglich sind GLB, GLTF, FBX, OBJ, STL und BLEND.")
    new = [o for o in bpy.data.objects if o not in before]
    for o in list(new):
        if o.type in {"CAMERA", "LIGHT"}:
            new.remove(o)
            bpy.data.objects.remove(o, do_unlink=True)
    if not any(o.type == "MESH" for o in new):
        raise RuntimeError("In der Datei ist kein 3D-Modell.")
    for o in new:   # Knochen-Darstellungen und andere Hilfsobjekte des Importers nicht mitnehmen
        if o.type == "MESH" and any(getattr(b, "custom_shape", None) == o for a in new if a.type == "ARMATURE" for b in a.pose.bones):
            o.hide_set(True)
    animal_fit()
    return new


def animal_fit(turn=0.0):
    """Eigenes Modell so drehen, skalieren und hinstellen, dass es über dem GTA-Tier liegt."""
    import math
    from mathutils import Matrix
    meshes = own_meshes()
    if not meshes:
        raise RuntimeError("Kein eigenes Modell gefunden. Bitte zuerst eine 3D-Datei laden oder etwas modellieren.")
    holder = own_holder(create=True)
    roots = []
    for o in meshes:
        r = o
        while r.parent is not None and r.parent != holder:
            r = r.parent
        if r not in roots and r != holder:
            roots.append(r)
    for r in roots:
        if r.parent is None:
            r.parent = holder
            r.matrix_parent_inverse = holder.matrix_world.inverted()
    vl = bpy.context.view_layer
    vl.update()
    dg = bpy.context.evaluated_depsgraph_get()
    tlo, thi = _bounds(animal_parts()[:1])
    lo, hi = _bounds(meshes, dg)
    size = hi - lo
    if not turn and size.x > size.y * 1.15 and (thi - tlo).y > (thi - tlo).x:
        turn = math.pi / 2   # GTA-Tiere schauen nach vorn (+Y), das Modell liegt quer
    if turn:
        mid = (lo + hi) / 2
        holder.matrix_world = Matrix.Translation(mid) @ Matrix.Rotation(turn, 4, "Z") @ Matrix.Translation(-mid) @ holder.matrix_world
        vl.update()
        lo, hi = _bounds(meshes, dg)
        size = hi - lo
    want = thi - tlo
    axis = max(range(3), key=lambda i: want[i])
    k = want[axis] / max(size[axis], 1e-6)
    holder.matrix_world = Matrix.Scale(k, 4) @ holder.matrix_world
    vl.update()
    lo, hi = _bounds(meshes, dg)
    mid, tmid = (lo + hi) / 2, (tlo + thi) / 2
    move = tmid - mid
    move.z = tlo.z - lo.z   # auf die Füße stellen
    holder.matrix_world = Matrix.Translation(move) @ holder.matrix_world
    vl.update()
    for o in animal_parts():
        o.show_in_front = True
        o.display_type = "WIRE"
    bpy.ops.object.select_all(action="DESELECT")
    holder.hide_select = False
    holder.select_set(True)
    vl.objects.active = holder


def _weights_from(template, points):
    """Knochen-Gewichte des Tieres auf Punkte übertragen: nächste Stelle der Oberfläche, zwischen den Ecken gemittelt."""
    import numpy as np
    from mathutils import Vector
    from mathutils.bvhtree import BVHTree
    from mathutils.interpolate import poly_3d_calc
    names, index = [], {}
    verts, polys, rows = [], [], []
    for o in template:
        mesh = o.sz_lods.high.mesh or o.data
        if len(mesh.polygons) < 8 and len(template) > 1 and polys:
            continue   # leere Teile (ein Dreieck im Nullpunkt)
        base = len(verts)
        gmap = {}
        for g in o.vertex_groups:
            if g.name not in index:
                index[g.name] = len(names)
                names.append(g.name)
            gmap[g.index] = index[g.name]
        mw = o.matrix_world
        for v in mesh.vertices:
            verts.append(mw @ v.co)
            rows.append([(gmap[g.group], g.weight) for g in v.groups if g.group in gmap and g.weight > 0])
        polys += [[base + i for i in p.vertices] for p in mesh.polygons]
    tree = BVHTree.FromPolygons(verts, polys)
    w = np.zeros((len(points), len(names)), dtype=np.float32)
    for i, p in enumerate(points):
        loc, _, face, _ = tree.find_nearest(Vector(p))
        if face is None:
            continue
        ids = polys[face]
        for vi, f in zip(ids, poly_3d_calc([verts[j] for j in ids], loc)):
            for g, x in rows[vi]:
                w[i, g] += x * f
    return names, w


def _smooth(w, edges, rounds):
    """Übergänge glätten, damit Beine und Hals beim Laufen nicht einreißen."""
    import numpy as np
    n = np.bincount(edges.ravel(), minlength=len(w)).astype(np.float32)[:, None]
    for _ in range(rounds):
        s = np.zeros_like(w)
        np.add.at(s, edges[:, 0], w[edges[:, 1]])
        np.add.at(s, edges[:, 1], w[edges[:, 0]])
        w = np.where(n > 0, 0.5 * w + 0.5 * s / np.maximum(n, 1), w)
    return w


def _linked_image(sock):
    """Bild hinter einem Eingang suchen (auch durch Normal-Map-, Misch- und Trenn-Nodes hindurch)."""
    seen, todo = set(), [sock]
    while todo:
        s = todo.pop(0)
        for l in getattr(s, "links", []):
            n = l.from_node
            if n in seen:
                continue
            seen.add(n)
            if n.bl_idname == "ShaderNodeTexImage" and n.image is not None:
                return n.image
            todo += [i for i in n.inputs if i.is_linked]
    return None


def _pixels(img, w, h):
    import numpy as np
    c = img.copy()
    try:
        if tuple(c.size) != (w, h):
            c.scale(w, h)
        px = np.empty(w * h * c.channels, dtype=np.float32)
        c.pixels.foreach_get(px)
        px = px.reshape(h, w, c.channels)
        out = np.ones((h, w, 4), dtype=np.float32)
        out[..., :min(4, c.channels)] = px[..., :4]
        if c.channels == 1:
            out[..., 1] = out[..., 2] = out[..., 0]
        return out
    finally:
        bpy.data.images.remove(c)


def _own_textures(mesh):
    """Alle Bilder des Modells in eine Farb- (und wenn vorhanden Normal-)Textur legen und die UVs darauf umrechnen."""
    import math
    import numpy as np

    def pow2(n, top):
        return max(64, min(top, 2 ** math.ceil(math.log2(max(1, n)) - 0.2)))
    cells = []
    for i, m in enumerate(mesh.materials):
        color, normal, flat = None, None, (0.6, 0.6, 0.6, 1.0)
        bsdf, inp = _base_color_input(m) if m is not None else (None, None)
        if inp is not None:
            color = _linked_image(inp)
            if color is None:
                flat = tuple(inp.default_value)
            nrm = bsdf.inputs.get("Normal")
            normal = _linked_image(nrm) if nrm is not None else None
        elif m is not None and m.node_tree:
            color = next((n.image for n in tex_nodes(m) if n.image.size[0]), None)
        if color is not None and not color.size[0]:
            color = None
        cells.append((color, normal if normal is not None and normal.size[0] else None, flat))
    used = np.empty(len(mesh.polygons), dtype=np.int32)
    mesh.polygons.foreach_get("material_index", used)
    used = np.clip(used, 0, max(0, len(cells) - 1))
    if not cells:
        cells = [(None, None, (0.6, 0.6, 0.6, 1.0))]
    keys, uniq = {}, []
    cell_of = np.zeros(len(cells), dtype=np.int32)
    for i, c in enumerate(cells):
        if i not in used and len(cells) > 1:
            continue
        if c[0] and max(c[0].size) <= 16 and not c[1]:   # einfarbig: gleiche Farben nur einmal
            key = tuple(round(float(x), 2) for x in _pixels(c[0], 1, 1)[0, 0])
        else:
            key = c[0].name if c[0] else tuple(round(x, 4) for x in c[2])
        if key not in keys:
            uniq.append(c)
        cell_of[i] = keys.setdefault(key, len(keys))
    grid = math.ceil(math.sqrt(len(uniq)))
    grid = 2 ** math.ceil(math.log2(grid)) if grid > 1 else 1
    big = max([max(c[0].size) for c in uniq if c[0]] or [64])
    if len(uniq) == 1 and uniq[0][0]:
        W, H = pow2(uniq[0][0].size[0], 2048), pow2(uniq[0][0].size[1], 2048)
    else:
        W = H = min(2048, pow2(big, 1024) * grid)
    cw, ch = W // grid, H // grid
    col = np.ones((H, W, 4), dtype=np.float32)
    nrm = np.empty((H, W, 4), dtype=np.float32)
    nrm[:] = (0.5, 0.5, 1.0, 1.0)

    def srgb(c):
        return 12.92 * c if c <= 0.0031308 else 1.055 * (c ** (1 / 2.4)) - 0.055
    for k, (ci, ni, flat) in enumerate(uniq):
        y, x = (k // grid) * ch, (k % grid) * cw
        col[y:y + ch, x:x + cw] = _pixels(ci, cw, ch) if ci else [srgb(v) for v in flat[:3]] + [1.0]
        if ni:
            nrm[y:y + ch, x:x + cw] = _pixels(ni, cw, ch)
    # UVs
    if not mesh.uv_layers:
        mesh.uv_layers.new(name="UVMap 0")
    active = next((u for u in mesh.uv_layers if u.active_render), mesh.uv_layers[0])
    uv = np.empty(len(mesh.loops) * 2, dtype=np.float32)
    active.data.foreach_get("uv", uv)
    uv = uv.reshape(-1, 2)
    start = np.empty(len(mesh.polygons), dtype=np.int32)
    total = np.empty(len(mesh.polygons), dtype=np.int32)
    mesh.polygons.foreach_get("loop_start", start)
    mesh.polygons.foreach_get("loop_total", total)
    tiled = False
    if len(uniq) > 1:
        face = np.repeat(np.arange(len(start)), total)
        order = np.concatenate([np.arange(s, s + t) for s, t in zip(start, total)]) if len(start) else np.empty(0, dtype=np.int32)
        lo = np.full((len(start), 2), np.inf, dtype=np.float32)
        np.minimum.at(lo, face, uv[order])
        uv[order] -= np.floor(lo + 1e-5)[face]
        tiled = bool((uv > 1.01).any())
        uv = np.clip(uv, 0.0, 1.0)
        pad = 1.0 / min(cw, ch)
        uv = uv * (1 - 2 * pad) + pad   # am Rand nicht in das Nachbarbild greifen
        k = cell_of[used][face]
        uv[order, 0] = (uv[order, 0] + (k % grid)) / grid
        uv[order, 1] = (uv[order, 1] + (k // grid)) / grid
    while mesh.uv_layers:
        mesh.uv_layers.remove(mesh.uv_layers[0])
    for name in ("UVMap 0", "UVMap 1"):
        mesh.uv_layers.new(name=name).data.foreach_set("uv", uv.ravel())

    def image(name, px, data):
        img = bpy.data.images.new(name, W, H, alpha=True, is_data=data)
        img.pixels.foreach_set(px.ravel())
        img.update()
        img.pack()
        return img
    has_normal = any(c[1] for c in uniq)
    spec = np.empty((H, W, 4), dtype=np.float32)
    spec[:] = (0.12, 0.25, 0.0, 1.0)   # wenig Glanz, wie Fell
    return image("tier_farbe", col, False), image("tier_normal", nrm, True), image("tier_glanz", spec, True), len(uniq), has_normal, tiled


def _tiny(o, name):
    """Leeres Teil wie bei GTA: ein winziges Dreieck."""
    import numpy as np
    src = o.sz_lods.high.mesh or o.data
    me = bpy.data.meshes.new(name)
    me.from_pydata([(0, 0, 0), (0.0001, 0, 0), (0, 0.0001, 0)], [], [(0, 1, 2)])
    me.materials.append(src.materials[0])
    for n in ("UVMap 0", "UVMap 1"):
        me.uv_layers.new(name=n)
    for ca in src.color_attributes:
        v = np.empty(len(ca.data) * 4, dtype=np.float32)
        ca.data.foreach_get("color", v)
        a = me.color_attributes.new(name=ca.name, type="BYTE_COLOR", domain="CORNER")
        a.data.foreach_set("color", np.tile(np.median(v.reshape(-1, 4), axis=0), len(a.data)).astype(np.float32))
    return me


def _set_lods(o, meshes):
    """Meshes für nah/mittel/fern setzen; fehlende Stufen bleiben leer."""
    names = ("HIGH", "MEDIUM", "LOW", "VERYLOW")
    o.sz_lods.active_lod_level = next((i.identifier for i in o.sz_lods.bl_rna.properties["active_lod_level"].enum_items
                                       if i.identifier.upper().endswith("_HIGH") and "VERY" not in i.identifier.upper()), o.sz_lods.active_lod_level)
    for lod, me in zip(_lods(o), meshes + [None] * (len(names) - len(meshes))):
        if lod.mesh is not None or me is not None:
            lod.mesh = me


def animal_adopt(meshes=None):
    """Eigenes Modell zum Tier machen: Skelett-Gewichte vom GTA-Tier, GTA-Material, Texturen, Fern-Modelle."""
    import numpy as np
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    meshes = meshes or own_meshes()
    if not meshes:
        raise RuntimeError("Kein eigenes Modell gefunden. Bitte zuerst eine 3D-Datei laden oder etwas modellieren.")
    parts = animal_parts()
    body = parts[0]
    lo, hi = _bounds(meshes, bpy.context.evaluated_depsgraph_get())
    tlo, thi = _bounds(parts[:1])
    ratio = max(hi - lo) / max(max(thi - tlo), 1e-6)
    if not 0.4 < ratio < 2.5:
        raise RuntimeError("Dein Modell ist viel größer oder kleiner als das Tier. Bitte zuerst „Einpassen“ drücken. Die endgültige Größe stellst du danach im GTA Tool ein.")
    dups = prepared_copies(meshes, "eigenes_tier")
    # Beim Zusammenfügen muss die benutzte UV-Karte überall gleich heißen
    for d in dups:
        act = next((u for u in d.data.uv_layers if u.active_render), d.data.uv_layers[0]).name
        for n in [u.name for u in d.data.uv_layers if u.name != act]:
            d.data.uv_layers.remove(d.data.uv_layers[n])
        d.data.uv_layers[0].name = "UVMap 0"
        d.vertex_groups.clear()
        for me in [d.data]:
            if me.shape_keys:
                d.shape_key_clear()
    bpy.ops.object.select_all(action="DESELECT")
    for d in dups:
        d.select_set(True)
    bpy.context.view_layer.objects.active = dups[0]
    if len(dups) > 1:
        bpy.ops.object.join()
    own = bpy.context.view_layer.objects.active
    mesh = own.data
    notes = []
    mesh.calc_loop_triangles()
    tris = len(mesh.loop_triangles)
    if tris < 4:
        raise RuntimeError("Dein Modell hat keine Flächen.")
    if tris > MAX_TRIS:
        mesh = _decimated(own, mesh, MAX_TRIS / tris)
        notes.append(f"von {tris} auf {len(mesh.polygons)} Dreiecke vereinfacht")
    color, normal, spec, pics, has_normal, tiled = _own_textures(mesh)
    if pics > 1:
        notes.append(f"{pics} Farben/Bilder zu einer Textur vereint")
    if tiled:
        notes.append("wiederholte (gekachelte) Texturen gehen beim Vereinen nicht – bitte Aussehen prüfen")

    # Gewichte
    co = _coords(mesh)
    edges = np.empty(len(mesh.edges) * 2, dtype=np.int32)
    mesh.edges.foreach_get("vertices", edges)
    # Punkte an derselben Stelle (harte Kanten, UV-Nähte) gemeinsam rechnen, sonst reißt das Modell beim Laufen auf
    eps = max(float((co.max(axis=0) - co.min(axis=0)).max()) * 2e-5, 1e-7)
    _, first, weld = np.unique(np.round(co / eps).astype(np.int64), axis=0, return_index=True, return_inverse=True)
    weld = weld.ravel()
    names, w = _weights_from(parts, co[first])
    links = weld[edges.reshape(-1, 2)]
    w = _smooth(w, np.unique(np.sort(links[links[:, 0] != links[:, 1]], axis=1), axis=0), 5)[weld]
    order = np.argsort(-w, axis=1)[:, :4]
    top = np.take_along_axis(w, order, axis=1)
    top[top < 0.01] = 0
    s = top.sum(axis=1, keepdims=True)
    if (s <= 0).any():
        raise RuntimeError("Die Knochen des Tieres konnten nicht auf dein Modell übertragen werden.")
    top /= s

    # Material: das des Körpers, mit den eigenen Bildern
    src = body.sz_lods.high.mesh or body.data
    mat = src.materials[0].copy()
    if MAT_KEY in src.materials[0]:
        mat[MAT_KEY] = src.materials[0][MAT_KEY]
    was = _load(mat, MAT_KEY) or {}
    for n in tex_nodes(src.materials[0]):
        t = mat.node_tree.nodes.get(n.name)
        slot, name = n.name.lower(), (was.get(n.name) or [""])[0]
        if slot.startswith("diffuse"):
            t.image = color
        elif name and "checker" not in name:   # „givemechecker“ ist das neutrale Bild von GTA und gehört allen Teilen
            if slot.startswith("bump"):
                t.image = normal
            elif slot.startswith("spec"):
                t.image = spec
    mesh.materials.clear()
    mesh.materials.append(mat)
    mesh.polygons.foreach_set("material_index", [0] * len(mesh.polygons))
    colors = {}
    for ca in src.color_attributes:
        v = np.empty(len(ca.data) * 4, dtype=np.float32)
        ca.data.foreach_get("color", v)
        colors[ca.name] = np.median(v.reshape(-1, 4), axis=0)
    for n in [c.name for c in mesh.color_attributes]:
        mesh.color_attributes.remove(mesh.color_attributes[n])
    for n in ("Color 1", "Color 2"):
        a = mesh.color_attributes.new(name=n, type="BYTE_COLOR", domain="CORNER")
        a.data.foreach_set("color", np.tile(colors.get(n, np.array([1, 1, 1, 1] if n == "Color 1" else [0, 0, 0, 0])), len(a.data)).astype(np.float32))
    mesh.transform(body.matrix_world.inverted())
    mesh.name = "eigenes_tier"

    levels = sum(1 for x in _lods(body) if x.mesh)
    for o in parts[1:]:
        me = _tiny(o, o.name + "_leer")
        bone = o.vertex_groups[0].name if o.vertex_groups else "SKEL_ROOT"
        n = sum(1 for x in _lods(o) if x.mesh)
        _set_lods(o, [me])
        o.vertex_groups.clear()
        g = o.vertex_groups.new(name=bone)
        _weigh(me, {g.index: np.ones(3, dtype=np.float32)}, 3)
        _set_lods(o, [me] + [me.copy() for _ in range(n - 1)])   # Kopien erst jetzt: Gruppen und Gewichte stecken im Mesh
    _set_lods(body, [mesh])
    body.vertex_groups.clear()
    used = {int(i) for i in np.unique(order[top > 0])}
    gi = {i: body.vertex_groups.new(name=names[i]).index for i in sorted(used)}
    full = np.zeros_like(w)
    np.put_along_axis(full, order, top, axis=1)
    _weigh(mesh, {gi[i]: full[:, i] for i in used}, len(mesh.vertices))
    _set_lods(body, [mesh] + [_decimated(body, mesh, r) for r in (0.3, 0.1, 0.05)[:levels - 1]])
    if not body.modifiers.get("Armature"):
        arm = next((o for o in bpy.data.objects if o.type == "ARMATURE" and not o.name.startswith("REF_")), None)
        if arm and not any(m.type == "ARMATURE" for m in body.modifiers):
            body.modifiers.new("Armature", "ARMATURE").object = arm

    bpy.data.objects.remove(own, do_unlink=True)
    for o in meshes:
        o.hide_set(True)
    for o in parts:
        o.show_in_front = False
        o.display_type = "TEXTURED"
    STATE["own"] = True   # das GTA Tool gleicht dann alle Fellfarben an
    animal_remember()
    bpy.ops.object.select_all(action="DESELECT")
    body.select_set(True)
    bpy.context.view_layer.objects.active = body
    print("[GTA Tool] Eigenes Tier:", len(mesh.polygons), "Flächen,", len(used), "Knochen,", notes)
    return notes


def _weigh(mesh, groups, count):
    """Gewichte direkt in ein Mesh schreiben (das Objekt zeigt vielleicht gerade eine andere Entfernungsstufe)."""
    import bmesh
    bm = bmesh.new()
    bm.from_mesh(mesh)
    layer = bm.verts.layers.deform.verify()
    for v in bm.verts:
        v[layer].clear()
    bm.verts.ensure_lookup_table()
    for g, w in groups.items():
        for i in range(count):
            if w[i] > 0:
                bm.verts[i][layer][g] = float(w[i])
    bm.to_mesh(mesh)
    bm.free()


class _AnimalOp:
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        try:
            msg = self.work(context)
            STATE["error"] = None
            self.report({"INFO"}, msg)
            return {"FINISHED"}
        except Exception as exc:  # noqa: BLE001
            traceback.print_exc()
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}


class GTATOOL_OT_animal_import(_AnimalOp, bpy.types.Operator):
    bl_idname = "gtatool.animal_import"
    bl_label = "3D-Datei laden …"
    bl_description = "Eigenes oder heruntergeladenes Tier-Modell laden (GLB, FBX, OBJ, STL, BLEND) und einpassen"
    filepath: bpy.props.StringProperty(subtype="FILE_PATH")
    filter_glob: bpy.props.StringProperty(default="*.glb;*.gltf;*.fbx;*.obj;*.stl;*.blend", options={"HIDDEN"})

    def invoke(self, context, event):
        context.window_manager.fileselect_add(self)
        return {"RUNNING_MODAL"}

    def work(self, context):
        animal_import(self.filepath)
        return "Geladen und eingepasst. Jetzt Beine und Kopf über das Drahtgitter schieben, dann „Zum Tier machen“."


class GTATOOL_OT_animal_fit(_AnimalOp, bpy.types.Operator):
    bl_idname = "gtatool.animal_fit"
    bl_label = "Einpassen"
    bl_description = "Eigenes Modell auf Größe und Position des GTA-Tieres bringen"
    turn: bpy.props.BoolProperty(default=False, options={"HIDDEN"})

    def work(self, context):
        animal_fit(3.14159265 if self.turn else 0.0)
        return "Eingepasst."


class GTATOOL_OT_animal_adopt(_AnimalOp, bpy.types.Operator):
    bl_idname = "gtatool.animal_adopt"
    bl_label = "Zum Tier machen"
    bl_description = "Ersetzt den Körper des GTA-Tieres durch dein Modell. Skelett und Animationen bleiben"

    def work(self, context):
        notes = animal_adopt()
        return "Fertig – mit „Speichern & zurück“ ins GTA Tool schicken." + (" (" + "; ".join(notes) + ")" if notes else "")


class GTATOOL_OT_animal_pose(_AnimalOp, bpy.types.Operator):
    bl_idname = "gtatool.animal_sculpt"
    bl_label = "Körper formen (Sculpt)"
    bl_description = "Körper auswählen und in den Sculpt-Modus wechseln"

    def work(self, context):
        body = animal_parts()[0]
        bpy.ops.object.mode_set(mode="OBJECT") if context.object and context.object.mode != "OBJECT" else None
        bpy.ops.object.select_all(action="DESELECT")
        body.hide_select = False
        body.select_set(True)
        context.view_layer.objects.active = body
        bpy.ops.object.mode_set(mode="SCULPT")
        return "Mit dem Pinsel „Grab“ (G) ziehst du die Form zurecht."


ANIMAL_OPS = (GTATOOL_OT_animal_import, GTATOOL_OT_animal_fit, GTATOOL_OT_animal_adopt, GTATOOL_OT_animal_pose)


def draw_animal_tools(col):
    col.separator()
    box = col.box()
    box.label(text="Tier umformen", icon="SCULPTMODE_HLT")
    box.operator(GTATOOL_OT_animal_pose.bl_idname, icon="BRUSH_DATA")
    box = col.box()
    box.label(text="Eigenes 3D-Modell benutzen", icon="IMPORT")
    box.operator(GTATOOL_OT_animal_import.bl_idname, text="1. 3D-Datei laden …", icon="FILE_FOLDER")
    r = box.row(align=True)
    r.operator(GTATOOL_OT_animal_fit.bl_idname, text="2. Einpassen", icon="FULLSCREEN_ENTER").turn = False
    r.operator(GTATOOL_OT_animal_fit.bl_idname, text="Umdrehen", icon="FILE_REFRESH").turn = True
    box.operator(GTATOOL_OT_animal_adopt.bl_idname, text="3. Zum Tier machen", icon="CHECKMARK")
    for line in ("Beine und Kopf müssen ungefähr", "auf dem Drahtgitter liegen."):
        box.label(text=line)


def test_animal(steps):
    """Nur für automatische Tests: reshape | import:<datei> | turn | adopt"""
    for step in steps.split(","):
        kind, _, arg = step.partition(":")
        if kind == "reshape":
            for v in animal_parts()[0].data.vertices:
                v.co.x *= 1.8
        elif kind == "import":
            animal_import(arg)
        elif kind == "turn":
            animal_fit(3.14159265)
        elif kind == "adopt":
            print("TEST adopt", animal_adopt())


class GTATOOL_OT_send_back(bpy.types.Operator):
    bl_idname = "gtatool.send_back"
    bl_label = "Speichern & zurück zum GTA Tool"
    bl_description = "Exportiert das Modell mit Sollumz und übernimmt es automatisch ins GTA Tool"

    def execute(self, context):
        try:
            do_export()
            self.report({"INFO"}, "Gespeichert – das GTA Tool übernimmt das Modell jetzt.")
            return {"FINISHED"}
        except Exception as exc:  # noqa: BLE001
            STATE["error"] = str(exc)
            write_status("error")
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}


class GTATOOL_PT_panel(bpy.types.Panel):
    bl_label = "GTA Tool"
    bl_idname = "GTATOOL_PT_panel"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "GTA Tool"

    def draw(self, context):
        col = self.layout.column(align=True)
        if IS_MLO:
            col.label(text=f"Interior: {MODEL}", icon="HOME")
            col.label(text=f"Karte: {MLO_POS[0]:.1f} / {MLO_POS[1]:.1f} / {MLO_POS[2]:.1f}")
            col.label(text=f"Drehung: {MLO_HEADING:.0f}°")
            col.separator()
            col.operator(GTATOOL_OT_mlo_add_room.bl_idname, icon="MESH_CUBE")
            col.operator(GTATOOL_OT_mlo_add_portal.bl_idname, icon="MOD_WIREFRAME")
            col.operator_menu_enum(GTATOOL_OT_mlo_add_door.bl_idname, "door", text="Tür einfügen", icon="OUTLINER_OB_EMPTY")
            col.operator_menu_enum(GTATOOL_OT_mlo_add_double_door.bl_idname, "door", text="Doppeltür einfügen", icon="OUTLINER_OB_EMPTY")
        elif IS_NEW:
            col.label(text=f"Neues Prop: {MODEL}", icon="MESH_CUBE")
        elif IS_ANIM:
            col.label(text=f"Animation: {MODEL}", icon="ARMATURE_DATA")
            if CLIP:
                col.label(text=f"Clip: {CLIP}")
        else:
            col.label(text=f"{'Tier' if IS_ANIMAL else 'Modell'}: {MODEL}", icon="AUTO")
            if IS_ANIMAL:
                draw_animal_tools(col)
            if EXT == ".yft":
                draw_vehicle_tools(col)
        shown = False
        for cname, label, icon in ((COLL_ENV, "Umliegende GTA-Gebäude", "WORLD"), (COLL_REF, "Restliches Interior", "HOME"),
                                   (COLL_REF_COL, "Andere Kollisionen", "MOD_PHYSICS")):
            c = bpy.data.collections.get(cname)
            if c is None:
                continue
            col.separator()
            col.label(text=f"{label}:", icon=icon)
            row = col.row(align=True)
            row.prop(c, "hide_viewport", text="Ausblenden", toggle=True)
            row.prop(c, "hide_select", text="Gesperrt", toggle=True)
            shown = True
        if shown:
            col.label(text="(nur Vorlage, wird nicht exportiert)")
        col.separator()
        row = col.row()
        row.scale_y = 2.0
        row.operator(GTATOOL_OT_send_back.bl_idname, icon="EXPORT")
        col.separator()
        if STATE["error"]:
            box = col.box()
            box.alert = True
            for line in wrap(STATE["error"], 40):
                box.label(text=line)
        elif STATE["exports"]:
            col.label(text=f"Übernommen ({STATE['exports']}×)", icon="CHECKMARK")
        col.separator()
        if IS_MLO:
            for line in ("So geht's:", "• „Gebäude“: Wände, Boden, Decke,", "  Einrichtung – wird zur Hülle.", "• „Räume“: Drahtboxen = Räume", "  (mit S auf Raumgröße ziehen).",
                         "• „Portale“: Rahmen in jede", "  Öffnung zwischen Räumen/nach außen.", "• „Türen“: GTA-Türen (Platzhalter).",
                         "• 0/0/0 = Kartenposition (Boden).", "• 1 Einheit = 1 Meter.",
                         "• „GTA-Umgebung“ = nur Vorlage,", "  wird nicht exportiert.", "• Beliebig oft zurückschicken."):
                col.label(text=line)
        elif IS_NEW:
            for line in ("So geht's:", "• Modelliere ganz normal – alle", "  sichtbaren Objekte werden", "  zusammen zum Prop.",
                         "• Der Punkt 0/0/0 ist der Standpunkt", "  am Boden (Unterkante dorthin).",
                         "• 1 Blender-Einheit = 1 Meter.", "• Farbe oder Bild an „Base Color“", "  → wird zur Textur.",
                         "• Kollision entsteht automatisch.", "• Beliebig oft zurückschicken."):
                col.label(text=line)
        elif IS_ANIM:
            for line in ("So bearbeitest du:", "1. „Skelett“ anklicken", "2. Strg+Tab = Pose-Modus",
                         "3. Bone wählen, R = drehen", "4. I = Keyframe setzen", "Leertaste = abspielen"):
                col.label(text=line)
            col.label(text="Clip-Namen nicht ändern.", icon="INFO")
            if IS_ANIMAL and not ANIM["full"]:
                for line in ("Nur die Bilder zwischen Start und Ende", "der Zeitleiste gehören zu diesem Clip."):
                    col.label(text=line)
        else:
            if EXT != ".ybn":
                for line in ("Texturen kommen mit zurück:", "• bemalen (Texture Paint)", "• anderes Bild am Material wählen", "• neues Material mit Bild"):
                    col.label(text=line)
                col.separator()
            col.label(text="Tipp: Fragment-Namen nicht ändern.", icon="INFO")


def wrap(text, width):
    words, line, out = text.split(), "", []
    for w in words:
        if len(line) + len(w) + 1 > width:
            out.append(line)
            line = w
        else:
            line = (line + " " + w).strip()
    if line:
        out.append(line)
    return out


def open_sidebar():
    try:
        for window in bpy.context.window_manager.windows:
            for area in window.screen.areas:
                if area.type == "VIEW_3D":
                    space = area.spaces.active
                    space.show_region_ui = True
                    for region in area.regions:
                        if region.type == "UI":
                            try:
                                region.active_panel_category = "GTA Tool"
                            except Exception:
                                pass
                    with bpy.context.temp_override(window=window, area=area):
                        try:
                            bpy.ops.view3d.view_all(center=False)
                        except Exception:
                            pass
    except Exception:
        pass
    return None


def main():
    try:
        bpy.utils.register_class(GTATOOL_OT_send_back)
        bpy.utils.register_class(GTATOOL_PT_panel)
    except ValueError:
        pass
    write_status("starting")
    if not ensure_sollumz():
        raise RuntimeError("Das Blender-Add-on Sollumz ist nicht installiert oder nicht aktiviert.")
    if IS_MLO:
        for cls in (GTATOOL_OT_mlo_add_room, GTATOOL_OT_mlo_add_portal, GTATOOL_OT_mlo_add_door, GTATOOL_OT_mlo_add_double_door):
            try:
                bpy.utils.register_class(cls)
            except ValueError:
                pass
        if bpy.data.collections.get(COLL_SHELL) is None:   # sonst: gespeicherte .blend wurde geöffnet
            clear_scene()
            new_mlo_setup()
        if ARGS.get("surroundings"):
            write_status("starting", note="Umliegende Gebäude werden geladen …")
            try:
                mlo_load_surroundings(ARGS["surroundings"])
            except Exception as exc:  # noqa: BLE001
                print("Umgebung konnte nicht geladen werden:", exc)
        write_status("ready")
        if ARGS.get("auto-export"):
            if ARGS.get("test-model"):
                test_mlo()
            do_export()
            bpy.ops.wm.quit_blender()
            return
        bpy.app.timers.register(open_sidebar, first_interval=0.5)
        return
    if IS_NEW:
        clear_scene()
        new_prop_setup()
        write_status("ready")
        if ARGS.get("auto-export"):
            if ARGS.get("test-model"):
                test_model()
            do_export()
            bpy.ops.wm.quit_blender()
            return
        bpy.app.timers.register(open_sidebar, first_interval=0.5)
        return
    if not YFT.is_file():
        raise RuntimeError(f"Modelldatei nicht gefunden: {YFT}")
    clear_scene()
    if IS_ANIM:
        anim_import()
        write_status("ready")
        if ARGS.get("auto-export"):
            if ARGS.get("test-edit"):
                test_edit()
            do_export()
            bpy.ops.wm.quit_blender()
            return
        bpy.app.timers.register(open_sidebar, first_interval=0.5)
        return
    sollumz_import(YFT)
    remember_textures()
    if EXT == ".yft":
        for cls in VEHICLE_OPS:
            try:
                bpy.utils.register_class(cls)
            except ValueError:
                pass
    if IS_YDD:
        import_body_reference()
    if IS_ANIMAL:
        for cls in ANIMAL_OPS:
            try:
                bpy.utils.register_class(cls)
            except ValueError:
                pass
        animal_remember()
        if OWN_MODEL:
            animal_import(OWN_MODEL)
    if ARGS.get("surroundings"):
        try:
            mlo_load_surroundings(ARGS["surroundings"])
        except Exception as exc:  # noqa: BLE001
            print("Umgebung konnte nicht geladen werden:", exc)
    if ARGS.get("attach"):
        attach_parts(ARGS["attach"])
    write_status("ready")
    if ARGS.get("auto-export"):
        if ARGS.get("test-vehicle"):
            test_vehicle(str(ARGS["test-vehicle"]))
        if ARGS.get("test-textures"):
            test_textures(str(ARGS["test-textures"]))
        if ARGS.get("test-animal"):
            test_animal(str(ARGS["test-animal"]))
        do_export()
        bpy.ops.wm.quit_blender()
        return
    bpy.app.timers.register(open_sidebar, first_interval=0.5)


def test_vehicle(steps):
    """Nur für automatische Tests: Blaulicht/Extras wie ein Nutzer bearbeiten (Schritte mit Komma getrennt)."""
    for step in steps.split(","):
        step = step.strip()
        if step == "add_siren":
            print("TEST add_siren", vehicle_add_siren((0.45, -0.2, 1.45), mirror=True))
        elif step == "remove_sirens":
            print("TEST remove_sirens", vehicle_remove_sirens())
        elif step.startswith("remove_extra"):
            print("TEST remove_extra", vehicle_remove_extra(int(step.split(":")[1])))
        elif step == "make_extra":
            bpy.ops.mesh.primitive_cube_add(size=0.3, location=(0.0, 1.9, 0.75))
            cube = bpy.context.object
            print("TEST make_extra", vehicle_make_extra([cube]))
        elif step.startswith("make_extra_own:"):
            o = bpy.data.objects[step.split(":")[1]]
            print("TEST make_extra_own", vehicle_make_extra([o]))


def heartbeat():
    write_status("alive")
    return 2.0


try:
    main()
    if not ARGS.get("auto-export"):
        bpy.app.timers.register(heartbeat, first_interval=2.0, persistent=True)
except Exception as exc:  # noqa: BLE001
    STATE["error"] = f"{exc}"
    traceback.print_exc()
    write_status("error", trace=traceback.format_exc()[-1500:])
    if ARGS.get("auto-export"):
        sys.exit(1)
