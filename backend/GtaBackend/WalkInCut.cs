using System.Globalization;
using System.Xml.Linq;
using CodeWalker;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>Öffnungen in Modelle (.ydr) und Kollisionen schneiden.</summary>
public static partial class WalkIn
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string F(float f) => f.ToString("0.######", Inv);
    static float P(string s) => float.Parse(s, NumberStyles.Float, Inv);

    /// <summary>
    /// Quader, aus dem alles herausgeschnitten wird. Room: der Innenraum – dort fällt nur weg, was ganz darin liegt oder nach innen
    /// zeigt (Trennwände, Einbauten); die Außenhaut bleibt, auch wenn eine Rundung etwas in den Raum ragt.
    /// </summary>
    class Cut
    {
        public Matrix FromWorld;
        public Vector3 Min, Max;
        public bool Room;
        public bool Upright;     // nur senkrechte Flächen

        /// <summary>Zeigt die Fläche in den Raum hinein? Die Außenhaut dagegen zeigt zur nahen Raumgrenze hin.</summary>
        public bool FacesInside(Vector3 a, Vector3 b, Vector3 c)
        {
            var n = Vector3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-14f) return false;
            n.Normalize();
            var p = Vector3.Clamp((a + b + c) / 3, Min, Max);
            float way = float.MaxValue;     // Weg entlang n bis zur Raumgrenze
            for (int i = 0; i < 3; i++) if (Math.Abs(n[i]) > 1e-3f) way = Math.Min(way, ((n[i] > 0 ? Max[i] : Min[i]) - p[i]) / n[i]);
            return way > 0.3f;
        }
    }

    /// <summary>Punkt mit allen Vertex-Daten. Raw = unveränderte Zeile aus der Datei.</summary>
    class Vert
    {
        public Vector3 P;
        public float[][] V;
        public string[][] Raw;
        public Cut From;             // nur bei herausgeschnittenen Stücken (erster Punkt): aus welcher Öffnung
    }

    static readonly string[] AllLods = { "DrawableModelsHigh", "DrawableModelsMedium", "DrawableModelsLow", "DrawableModelsVeryLow" };
    static int GetInt(XElement parent, string name) => int.TryParse((string)parent?.Element(name)?.Attribute("value"), NumberStyles.Integer, Inv, out var v) ? v : 0;

    static float PlaneAt(Vector3 p, Cut c, int plane) => plane switch
    {
        0 => p.X - c.Min.X, 1 => c.Max.X - p.X, 2 => p.Y - c.Min.Y, 3 => c.Max.Y - p.Y, 4 => p.Z - c.Min.Z, _ => c.Max.Z - p.Z,
    };

    /// <summary>
    /// Schneidet ein Dreieck am Quader auf. Rückgabe: Stück im Quader (leer = keins); die Stücke außerhalb kommen über keep.
    /// </summary>
    static List<T> Split<T>(List<T> poly, Cut c, Func<T, Vector3> at, Func<T, T, float, T> mix, Action<List<T>> keep)
    {
        var parts = new List<List<T>>();
        for (int s = 0; s < 6 && poly.Count > 2; s++)
        {
            var inside = new List<T>(); var outside = new List<T>();
            for (int i = 0; i < poly.Count; i++)
            {
                T a = poly[i], b = poly[(i + 1) % poly.Count];
                float da = PlaneAt(at(a), c, s), db = PlaneAt(at(b), c, s);
                if (Math.Abs(da) < 1e-5f) da = 0;
                if (Math.Abs(db) < 1e-5f) db = 0;
                if (da >= 0) inside.Add(a);
                if (da <= 0) outside.Add(a);
                if ((da > 0 && db < 0) || (da < 0 && db > 0)) { var m = mix(a, b, da / (da - db)); inside.Add(m); outside.Add(m); }
            }
            if (outside.Count > 2) parts.Add(outside);
            poly = inside;
        }
        if (poly.Count < 3) return poly;   // berührt den Quader nur: Aufrufer behält das ganze Dreieck
        foreach (var p in parts) keep(p);
        return poly;
    }

    static bool Outside_(Vector3 a, Vector3 b, Vector3 c, Cut k)
    {
        const float e = 1e-5f;
        return Math.Max(a.X, Math.Max(b.X, c.X)) <= k.Min.X + e || Math.Min(a.X, Math.Min(b.X, c.X)) >= k.Max.X - e
            || Math.Max(a.Y, Math.Max(b.Y, c.Y)) <= k.Min.Y + e || Math.Min(a.Y, Math.Min(b.Y, c.Y)) >= k.Max.Y - e
            || Math.Max(a.Z, Math.Max(b.Z, c.Z)) <= k.Min.Z + e || Math.Min(a.Z, Math.Min(b.Z, c.Z)) >= k.Max.Z - e;
    }

    /// <summary>Dieser Quader nimmt nur senkrechte Flächen weg, Boden und Stufen bleiben.</summary>
    static bool Spared(Vector3 a, Vector3 b, Vector3 c, Cut k)
    {
        if (!k.Upright) return false;
        var n = Vector3.Cross(b - a, c - a);
        return Math.Abs(n.Z) > n.Length() * 0.5f;
    }

    static bool Contains(Vector3 p, Cut k) => p.X >= k.Min.X && p.Y >= k.Min.Y && p.Z >= k.Min.Z && p.X <= k.Max.X && p.Y <= k.Max.Y && p.Z <= k.Max.Z;

    // ================================================================== Modelle

    /// <summary>
    /// Öffnungen in alle Detailstufen eines Modells schneiden. taken bekommt die herausgeschnittenen Stücke der höchsten
    /// Detailstufe (Material, Layout, Punkte) – daraus wird die Tür gebaut. Liefert, ob sich etwas geändert hat.
    /// </summary>
    static bool CutModel(XElement drawable, Matrix world, List<Cut> cuts, Action<Cut, XElement, int, Matrix, List<Vert>> taken = null, Func<Cut, bool> wanted = null)
    {
        var bones = VehicleEdit.BoneMatrices(drawable);
        bool any = false;
        foreach (var lod in AllLods)
            foreach (var model in drawable.Element(lod)?.Elements("Item").ToList() ?? new())
            {
                int mb = GetInt(model, "BoneIndex");
                var m = (GetInt(model, "HasSkin") == 0 && mb >= 0 && mb < bones.Count ? bones[mb] : Matrix.Identity) * world;
                foreach (var geo in model.Element("Geometries")?.Elements("Item").ToList() ?? new())
                {
                    if (!CutGeometry(geo, m, cuts, taken == null || lod != AllLods[0] ? null : (c, p) => { if (wanted == null || wanted(c)) taken(c, geo, GetInt(geo, "ShaderIndex"), m, p); }, out bool empty)) continue;
                    any = true;
                    if (empty && model.Element("Geometries")!.Elements("Item").Count() > 1) geo.Remove();
                }
            }
        return any;
    }

    static bool CutGeometry(XElement geo, Matrix m, List<Cut> cuts, Action<Cut, List<Vert>> taken, out bool empty)
    {
        empty = false;
        var vb = geo.Element("VertexBuffer");
        var names = VehicleEdit.LayoutNames(vb);
        int ip = names.IndexOf("Position");
        if (ip < 0) return false;
        var raw = VehicleEdit.ReadVerts(vb);
        var pos = raw.Select(r => new Vector3(P(r[ip][0]), P(r[ip][1]), P(r[ip][2]))).ToArray();
        var idx = VehicleEdit.ReadIndices(geo);
        var tris = new List<(Vert a, Vert b, Vert c)>();
        var made = new Vert[raw.Count];
        Vert At(int i) => made[i] ??= new Vert { P = pos[i], Raw = raw[i] };
        for (int t = 0; t + 2 < idx.Count; t += 3) if (idx[t] < pos.Length && idx[t + 1] < pos.Length && idx[t + 2] < pos.Length) tris.Add((At(idx[t]), At(idx[t + 1]), At(idx[t + 2])));

        bool changed = false;
        foreach (var c in cuts)
        {
            var tf = m * c.FromWorld;
            Vector3 L(Vert v) => Vector3.TransformCoordinate(v.P, tf);
            var next = new List<(Vert, Vert, Vert)>(tris.Count);
            foreach (var t in tris)
            {
                Vector3 a = L(t.a), b = L(t.b), d = L(t.c);
                if (Outside_(a, b, d, c)) { next.Add(t); continue; }
                if (c.Room)
                {
                    if (Contains(a, c) && Contains(b, c) && Contains(d, c)) { changed = true; continue; }
                    if (!c.FacesInside(a, b, d)) { next.Add(t); continue; }
                }
                var rest = new List<(Vert, Vert, Vert)>();
                var inside = Split(new List<Vert> { t.a, t.b, t.c }, c, L, (x, y, f) => Mix(x, y, f, names, ip), poly =>
                {
                    for (int k = 1; k + 1 < poly.Count; k++) if (Solid(poly[0], poly[k], poly[k + 1])) rest.Add((poly[0], poly[k], poly[k + 1]));
                });
                if (inside.Count < 3) { next.Add(t); continue; }
                changed = true;
                next.AddRange(rest);
                if (taken != null) { inside[0] = new Vert { P = inside[0].P, V = inside[0].V, Raw = inside[0].Raw, From = c }; taken(c, inside); }
            }
            tris = next;
        }
        if (!changed) return false;
        var order = new Dictionary<Vert, int>(); var outV = new List<string[][]>(); var outI = new List<int>();
        foreach (var t in tris)
            foreach (var v in new[] { t.a, t.b, t.c })
            {
                if (!order.TryGetValue(v, out var i)) { order[v] = i = outV.Count; outV.Add(v.Raw ?? Row(v, names)); }
                outI.Add(i);
            }
        if (outV.Count > 65500) throw new UserError("Das Modell ist zu fein, um eine Öffnung hineinzuschneiden.");
        empty = outI.Count == 0;
        if (empty) { outV.Add(raw[0]); outI.AddRange(new[] { 0, 0, 0 }); }
        VehicleEdit.WriteVerts(vb, outV);
        vb.Element("Data2")?.Remove();
        VehicleEdit.WriteIndices(geo, outI);
        return true;
    }

    static bool Solid(Vert a, Vert b, Vert c) => Vector3.Cross(b.P - a.P, c.P - a.P).LengthSquared() > 1e-13f;

    static float[][] Values(Vert v) => v.V ??= v.Raw.Select(c => c.Select(P).ToArray()).ToArray();

    static Vert Mix(Vert a, Vert b, float f, List<string> names, int ip)
    {
        float[][] va = Values(a), vb = Values(b), near = f < 0.5f ? va : vb;
        var r = new float[va.Length][];
        for (int k = 0; k < r.Length; k++)
        {
            var nm = k < names.Count ? names[k] : "";
            if (nm is "BlendWeights" or "BlendIndices") { r[k] = near[k]; continue; }
            r[k] = new float[va[k].Length];
            for (int i = 0; i < r[k].Length; i++) r[k][i] = va[k][i] + (vb[k][i] - va[k][i]) * f;
            if (nm is "Normal" or "Tangent" or "Binormal" && r[k].Length >= 3)
            {
                float l = MathF.Sqrt(r[k][0] * r[k][0] + r[k][1] * r[k][1] + r[k][2] * r[k][2]);
                if (l > 1e-5f) for (int i = 0; i < 3; i++) r[k][i] /= l;
                if (r[k].Length > 3) r[k][3] = near[k][3];
            }
        }
        return new Vert { P = new Vector3(r[ip][0], r[ip][1], r[ip][2]), V = r };
    }

    static string[][] Row(Vert v, List<string> names) => Values(v).Select((c, k) =>
        k < names.Count && (names[k].StartsWith("Colour") || names[k] is "BlendIndices" or "BlendWeights")
            ? c.Select(x => ((int)Math.Clamp(MathF.Round(x), 0, 255)).ToString(Inv)).ToArray()
            : c.Select(F).ToArray()).ToArray();

    // ================================================================== Kollision

    /// <summary>Alles innerhalb der Quader aus einer Kollision entfernen. null = nichts übrig. changed = es wurde etwas geschnitten.</summary>
    static Bounds Carve(Bounds root, Matrix world, List<Cut> cuts, out bool changed)
    {
        changed = false;
        if (root == null) return null;
        bool Hits(Bounds b)
        {
            bool hit = false;
            Collision.Tessellate(b, world, (p, q, r) =>
            {
                if (hit) return;
                foreach (var c in cuts)
                {
                    Vector3 x = Vector3.TransformCoordinate(p, c.FromWorld), y = Vector3.TransformCoordinate(q, c.FromWorld), z = Vector3.TransformCoordinate(r, c.FromWorld);
                    if (!Outside_(x, y, z, c) && !Spared(x, y, z, c) && Split(new List<Vector3> { x, y, z }, c, v => v, Vector3.Lerp, _ => { }).Count > 2) { hit = true; return; }
                }
            });
            return hit;
        }
        if (root is not BoundComposite comp)
        {
            if (!Hits(root)) return root;
            changed = true;
            var only = CarveOne(root, world, cuts);
            return only == null ? null : Collision.Combine(new List<Bounds> { only }, root.Owner);
        }
        var kids = new List<Bounds>();
        foreach (var k in comp.Children?.data_items ?? Array.Empty<Bounds>())
        {
            if (k == null) continue;
            if (!Hits(k)) { kids.Add(k); continue; }
            changed = true;
            var n = CarveOne(k, world, cuts);
            if (n != null) kids.Add(n);
        }
        return !changed ? root : kids.Count == 0 ? null : Collision.Combine(kids, root.Owner);
    }

    static Bounds CarveOne(Bounds b, Matrix world, List<Cut> cuts)
    {
        var toWorld = cuts.Select(c => world * c.FromWorld).ToList();   // Lage der Kollision → Quader
        // Ein Dreieck nacheinander an allen Quadern aufschneiden (Punkte im Raum der Kollision)
        List<Vector3[]> Rest(Vector3 p, Vector3 q, Vector3 r, out bool cut)
        {
            cut = false;
            var list = new List<Vector3[]> { new[] { p, q, r } };
            for (int i = 0; i < cuts.Count; i++)
            {
                var tf = toWorld[i]; var c = cuts[i];
                var next = new List<Vector3[]>();
                foreach (var t in list)
                {
                    Vector3 x = Vector3.TransformCoordinate(t[0], tf), y = Vector3.TransformCoordinate(t[1], tf), z = Vector3.TransformCoordinate(t[2], tf);
                    if (Outside_(x, y, z, c) || Spared(x, y, z, c)) { next.Add(t); continue; }
                    var rest = new List<Vector3[]>();
                    var inside = Split(new List<Vector3>(t), c, v => Vector3.TransformCoordinate(v, tf), Vector3.Lerp, poly =>
                    {
                        for (int k = 1; k + 1 < poly.Count; k++)
                            if (Vector3.Cross(poly[k] - poly[0], poly[k + 1] - poly[0]).Length() > 1e-5f) rest.Add(new[] { poly[0], poly[k], poly[k + 1] });
                    });
                    if (inside.Count < 3) { next.Add(t); continue; }
                    cut = true;
                    next.AddRange(rest);
                }
                list = next;
            }
            return list;
        }

        if (b is not BoundBVH g)
        {
            // Kiste, Zylinder, einfaches Netz … → GeometryBVH mit denselben Eigenschaften
            var mesh = new Collision.Mesh();
            void Add3(Vector3 p, Vector3 q, Vector3 r, BoundMaterial_s mat) { foreach (var t in Rest(p, q, r, out _)) mesh.Triangle(mesh.Point(t[0]), mesh.Point(t[1]), mesh.Point(t[2]), mat); }
            if (b is BoundGeometry bg) { foreach (var poly in bg.Polygons ?? Array.Empty<BoundPolygon>()) { var mat = poly.Material; Collision.TessellatePolygon(bg, poly, (p, q, r) => Add3(p, q, r, mat)); } }
            else { var mat = new BoundMaterial_s { Type = b.MaterialIndex, Flags = (EBoundMaterialFlags)b.UnkFlags }; Collision.Tessellate(b, Matrix.Identity, (p, q, r) => Add3(p, q, r, mat)); }
            if (mesh.Empty) return null;
            var n = mesh.Build(false);
            if (b.CompositeFlags1.Flags1 != EBoundCompositeFlags.NONE) { n.CompositeFlags1 = b.CompositeFlags1; n.CompositeFlags2 = b.CompositeFlags2; }
            return n;
        }

        var verts = g.Vertices.ToList();
        var colours = g.VertexColours?.ToList();
        var back = g.TransformInv;
        var fresh = new Dictionary<Vector3, int>();
        int Add(Vector3 p, int like)
        {
            if (fresh.TryGetValue(p, out var i)) return i;
            verts.Add(Vector3.TransformCoordinate(p, back) - g.CenterGeom);
            colours?.Add(like < colours.Count ? colours[like] : new BoundMaterialColour());
            return fresh[p] = verts.Count - 1;
        }
        var polys = new List<(BoundPolygon p, BoundMaterial_s m)>();
        foreach (var poly in g.Polygons ?? Array.Empty<BoundPolygon>())
        {
            var m = poly.Material;
            var tris = new List<(Vector3, Vector3, Vector3)>();
            if (poly is BoundPolygonTriangle t) tris.Add((t.Vertex1, t.Vertex2, t.Vertex3));
            else Collision.TessellatePolygon(g, poly, (p, q, r) => tris.Add((p, q, r)));
            var rest = new List<Vector3[]>(); bool any = false;
            foreach (var (p, q, r) in tris) { rest.AddRange(Rest(p, q, r, out bool cut)); any |= cut; }
            if (!any) { polys.Add((poly, m)); continue; }
            int like = poly.VertexIndices?.FirstOrDefault() ?? 0;
            foreach (var r in rest) polys.Add((new BoundPolygonTriangle { vertIndex1 = Add(r[0], like), vertIndex2 = Add(r[1], like), vertIndex3 = Add(r[2], like) }, m));
        }
        if (polys.Count == 0) return null;
        if (polys.Count > 32767) throw new UserError("Die Kollision an dieser Stelle ist zu fein, um eine Öffnung hineinzuschneiden.");
        var place = new Dictionary<int, int>(); var usedV = new List<Vector3>(); var usedC = new List<BoundMaterialColour>();
        foreach (var (p, _) in polys)
        {
            var vi = p.VertexIndices;
            for (int i = 0; i < vi.Length; i++)
            {
                if (!place.TryGetValue(vi[i], out var to)) { place[vi[i]] = to = usedV.Count; usedV.Add(verts[vi[i]]); if (colours != null && vi[i] < colours.Count) usedC.Add(colours[vi[i]]); }
                vi[i] = to;
            }
            p.VertexIndices = vi;
        }
        g.Vertices = usedV.ToArray();
        if (colours != null) g.VertexColours = usedC.Count == usedV.Count ? usedC.ToArray() : null;
        g.Polygons = polys.Select(x => x.p).ToArray();
        for (int i = 0; i < polys.Count; i++) { var p = g.Polygons[i]; p.Owner = g; p.Index = i; p.MaterialCustom = polys[i].m; }
        g.BuildMaterials();
        foreach (var p in g.Polygons) p.MaterialCustom = null;
        // Mitte und Maße müssen zusammenpassen: Punkte werden im Verhältnis zum Kasten gespeichert
        g.BuildBVH(false);
        var shift = g.BoxCenter - g.CenterGeom;
        for (int i = 0; i < g.Vertices.Length; i++) g.Vertices[i] -= shift;
        g.CenterGeom = g.BoxCenter;
        return g;
    }
}
