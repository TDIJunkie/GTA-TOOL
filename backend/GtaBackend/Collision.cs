using CodeWalker;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Kollisionen lesen, anzeigen und einbauen (Live-Editor „Kollision“):
/// – Modelle (.ydr): Kisten, Zylinder, Kugeln, Kapseln und Netze als BoundComposite direkt im Modell. Damit das Spiel sie
///   benutzt, muss der Archetyp in „physicsDictionary“ auf das Modell zeigen – so ist es bei allen Original-Objekten.
/// – Interiors: im Raum des Interiors (ohne Position und Drehung), wie bei GTA nur aus GeometryBVH-Teilen und mit Raum-Nummer
///   je Fläche. Im Live-Editor eingefügte Teile liegen in der Sitzung als „&lt;interior&gt;_tool_extra.ybn“ daneben (siehe MloPack).
/// Alle Teile sind in GTA-Achsen beschrieben (z = oben). Zylinder und Kapsel stehen bei Drehung 0 aufrecht (Achse z);
/// in der Datei liegt ihre Achse dagegen auf y.
/// </summary>
public static class Collision
{
    const EBoundCompositeFlags Is = EBoundCompositeFlags.MAP_WEAPON | EBoundCompositeFlags.MAP_DYNAMIC | EBoundCompositeFlags.MAP_ANIMAL
        | EBoundCompositeFlags.MAP_COVER | EBoundCompositeFlags.MAP_VEHICLE;
    const EBoundCompositeFlags Hits = EBoundCompositeFlags.VEHICLE_NOT_BVH | EBoundCompositeFlags.VEHICLE_BVH | EBoundCompositeFlags.PED
        | EBoundCompositeFlags.RAGDOLL | EBoundCompositeFlags.ANIMAL | EBoundCompositeFlags.ANIMAL_RAGDOLL | EBoundCompositeFlags.OBJECT
        | EBoundCompositeFlags.PLANT | EBoundCompositeFlags.PROJECTILE | EBoundCompositeFlags.EXPLOSION | EBoundCompositeFlags.FORKLIFT_FORKS
        | EBoundCompositeFlags.TEST_WEAPON | EBoundCompositeFlags.TEST_CAMERA | EBoundCompositeFlags.TEST_AI | EBoundCompositeFlags.TEST_SCRIPT
        | EBoundCompositeFlags.TEST_VEHICLE_WHEEL | EBoundCompositeFlags.GLASS;
    /// <summary>Dieses Bit tragen alle Original-Archetypen, deren Modell eine eingebettete Kollision hat.</summary>
    const uint ArchetypeHasCollision = 1u << 29;

    const int MaxVerts = 32767;
    static readonly Matrix AxisYtoZ = Matrix.RotationX(MathF.PI / 2), AxisZtoY = Matrix.RotationX(-MathF.PI / 2);

    /// <summary>Ein Kollisionsteil, wie es der Live-Editor schickt.</summary>
    public class Part
    {
        public string Type { get; set; }        // box | cylinder | capsule | sphere | mesh
        public float[] Center { get; set; }
        public float[] Rot { get; set; }        // Quaternion x, y, z, w
        public float[] Size { get; set; }       // volle Maße in den eigenen Achsen
        public int? Material { get; set; }      // leer = wie bisher
        public bool? Shoot { get; set; }        // Kugeln fliegen hindurch
        public bool? Stairs { get; set; }
        public int? Room { get; set; }          // Interior: feste Raum-Nummer (leer = aus der Lage)
        public int Src { get; set; } = -1;      // vorhandenes Teil Nr. … unverändert behalten
        public string Raw { get; set; }         // Netz: Punkte (float32 x, y, z), danach Dreiecke (uint32)
        public int Points { get; set; }
        public int Triangles { get; set; }
    }

    public class Room
    {
        public int Index { get; set; }
        public float[] Min { get; set; }
        public float[] Max { get; set; }
        internal bool Has(Vector3 p, float m) => p.X >= Min[0] - m && p.Y >= Min[1] - m && p.Z >= Min[2] - m && p.X <= Max[0] + m && p.Y <= Max[1] + m && p.Z <= Max[2] + m;
        internal float Size => (Max[0] - Min[0]) * (Max[1] - Min[1]) * (Max[2] - Min[2]);
        internal float Distance(Vector3 p) => (p - Vector3.Clamp(p, V(Min), V(Max))).Length();
    }

    static Vector3 V(float[] a) => new(a[0], a[1], a[2]);
    static float[] A(Vector3 v) => new[] { v.X, v.Y, v.Z };
    static Matrix Clean(Matrix m) { m.M14 = m.M24 = m.M34 = 0; m.M44 = 1; return m; }
    static Matrix Place(Part p) => Matrix.RotationQuaternion(Quaternion.Normalize(new Quaternion(p.Rot[0], p.Rot[1], p.Rot[2], p.Rot[3]))) * Matrix.Translation(V(p.Center));

    // ================================================================== Dreiecke zum Anzeigen

    /// <summary>Alle Flächen einer Kollision als Dreiecke (auch Kugeln, Zylinder, Kapseln und gedrehte Kisten).</summary>
    public static void Tessellate(Bounds b, Matrix parent, Action<Vector3, Vector3, Vector3> tri)
    {
        if (b == null) return;
        var m = b.Parent != null ? Clean(b.Transform) * parent : parent;
        switch (b)
        {
            case BoundComposite c:
                foreach (var k in c.Children?.data_items ?? Array.Empty<Bounds>()) Tessellate(k, m, tri);
                break;
            case BoundGeometry g:
                // GetVertexPos rechnet die Lage des Teils schon mit ein
                foreach (var p in g.Polygons ?? Array.Empty<BoundPolygon>()) Polygon(g, p, parent, tri);
                break;
            case BoundSphere: Round(b.SphereCenter, Vector3.UnitZ, 0, b.SphereRadius, true, m, tri); break;
            case BoundCapsule:
            {
                float r = b.Margin > 0 ? b.Margin : (b.BoxMax.X - b.BoxMin.X) / 2;
                Round((b.BoxMin + b.BoxMax) * 0.5f, Vector3.UnitY, Math.Max(0, (b.BoxMax.Y - b.BoxMin.Y) / 2 - r), r, true, m, tri);
                break;
            }
            case BoundCylinder: Round((b.BoxMin + b.BoxMax) * 0.5f, Vector3.UnitY, (b.BoxMax.Y - b.BoxMin.Y) / 2, (b.BoxMax.X - b.BoxMin.X) / 2, false, m, tri); break;
            default: Cuboid((b.BoxMin + b.BoxMax) * 0.5f, Vector3.UnitX * (b.BoxMax.X - b.BoxMin.X), Vector3.UnitY * (b.BoxMax.Y - b.BoxMin.Y), Vector3.UnitZ * (b.BoxMax.Z - b.BoxMin.Z), m, tri); break;
        }
    }

    /// <summary>Nur die Dreiecke, die zu einem Raum des Interiors gehören (Raumnummer im Material).</summary>
    internal static void TessellateRoom(Bounds b, Matrix parent, int room, Action<Vector3, Vector3, Vector3> tri)
    {
        if (b is BoundComposite c) { var m = b.Parent != null ? Clean(b.Transform) * parent : parent; foreach (var k in c.Children?.data_items ?? Array.Empty<Bounds>()) TessellateRoom(k, m, room, tri); }
        else if (b is BoundGeometry g) { for (int i = 0; i < (g.Polygons?.Length ?? 0); i++) if (g.GetMaterial(i).RoomId == room) Polygon(g, g.Polygons[i], parent, tri); }
        else if (b != null && b.RoomId == room) Tessellate(b, parent, tri);
    }

    internal static void TessellatePolygon(BoundGeometry g, BoundPolygon p, Action<Vector3, Vector3, Vector3> tri) => Polygon(g, p, Matrix.Identity, tri);

    static void Polygon(BoundGeometry g, BoundPolygon p, Matrix m, Action<Vector3, Vector3, Vector3> tri)
    {
        switch (p)
        {
            case BoundPolygonTriangle t:
                tri(Vector3.TransformCoordinate(t.Vertex1, m), Vector3.TransformCoordinate(t.Vertex2, m), Vector3.TransformCoordinate(t.Vertex3, m));
                break;
            case BoundPolygonBox x: { var (c, a, b, d) = BoxAxes(x); Cuboid(c, a, b, d, m, tri); break; }
            case BoundPolygonSphere s: Round(g.GetVertexPos(s.sphereIndex), Vector3.UnitZ, 0, s.sphereRadius, true, m, tri); break;
            case BoundPolygonCapsule c: Rod(c.Vertex1, c.Vertex2, c.capsuleRadius, true, m, tri); break;
            case BoundPolygonCylinder c: Rod(c.Vertex1, c.Vertex2, c.cylinderRadius, false, m, tri); break;
        }
    }

    /// <summary>Kiste als Polygon: vier Ecken, die sich je eine Kante überspringen. Ergebnis: Mitte und drei volle Kanten.</summary>
    static (Vector3 c, Vector3 x, Vector3 y, Vector3 z) BoxAxes(BoundPolygonBox b)
    {
        Vector3 v1 = b.Vertex1, v2 = b.Vertex2, v3 = b.Vertex3, v4 = b.Vertex4;
        return ((v1 + v2 + v3 + v4) * 0.25f, (v2 + v4 - v1 - v3) * 0.5f, (v3 + v4 - v1 - v2) * 0.5f, (v2 + v3 - v1 - v4) * 0.5f);
    }

    static void Cuboid(Vector3 c, Vector3 x, Vector3 y, Vector3 z, Matrix m, Action<Vector3, Vector3, Vector3> tri)
    {
        if (Vector3.Dot(Vector3.Cross(x, y), z) < 0) z = -z;
        var p = new Vector3[8];
        for (int i = 0; i < 8; i++)
            p[i] = Vector3.TransformCoordinate(c + x * ((i & 1) == 0 ? -0.5f : 0.5f) + y * ((i & 2) == 0 ? -0.5f : 0.5f) + z * ((i & 4) == 0 ? -0.5f : 0.5f), m);
        foreach (var q in BoxFaces) { tri(p[q[0]], p[q[1]], p[q[2]]); tri(p[q[0]], p[q[2]], p[q[3]]); }
    }
    static readonly int[][] BoxFaces = { new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 }, new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 } };

    static void Rod(Vector3 a, Vector3 b, float r, bool caps, Matrix m, Action<Vector3, Vector3, Vector3> tri)
    {
        var d = b - a; float len = d.Length();
        Round((a + b) * 0.5f, len > 1e-6f ? d / len : Vector3.UnitZ, len / 2, r, caps, m, tri);
    }

    /// <summary>Kugel (half = 0), Kapsel (ball) oder Zylinder um eine Achse.</summary>
    static void Round(Vector3 c, Vector3 axis, float half, float r, bool ball, Matrix m, Action<Vector3, Vector3, Vector3> tri)
    {
        const int n = 16;
        var side = Vector3.Normalize(Vector3.Cross(axis, Math.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
        var front = Vector3.Cross(axis, side);
        var rings = new List<(float h, float r)>();
        if (ball)
        {
            const int k = 4;
            for (int i = 0; i <= k; i++) { float a = MathF.PI / 2 * (1 - i / (float)k); rings.Add((-half - r * MathF.Sin(a), r * MathF.Cos(a))); }
            for (int i = half > 0 ? 0 : 1; i <= k; i++) { float a = MathF.PI / 2 * (i / (float)k); rings.Add((half + r * MathF.Sin(a), r * MathF.Cos(a))); }
        }
        else rings.AddRange(new[] { (-half, 0f), (-half, r), (half, r), (half, 0f) });
        Vector3 P((float h, float r) ring, int i)
        {
            float a = i * 2 * MathF.PI / n;
            return Vector3.TransformCoordinate(c + axis * ring.h + (side * MathF.Cos(a) + front * MathF.Sin(a)) * ring.r, m);
        }
        for (int j = 0; j + 1 < rings.Count; j++)
            for (int i = 0; i < n; i++)
            {
                Vector3 a = P(rings[j], i), b = P(rings[j], i + 1), d = P(rings[j + 1], i + 1), e = P(rings[j + 1], i);
                if (rings[j].r > 1e-6f) tri(a, b, d);
                if (rings[j + 1].r > 1e-6f) tri(a, d, e);
            }
    }

    // ================================================================== Lesen

    static Matrix Rotation(Vector3 x, Vector3 y, Vector3 z) => new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
    static float[] Quat(Matrix m) { var q = Quaternion.Normalize(Quaternion.RotationMatrix(m)); return new[] { q.X, q.Y, q.Z, q.W }; }

    static bool ShootsThrough(Bounds b) => b.CompositeFlags1.Flags1 != EBoundCompositeFlags.NONE && (b.CompositeFlags1.Flags1 & EBoundCompositeFlags.MAP_WEAPON) == 0;

    /// <summary>
    /// Kollision eines Modells (oder der Zusatz-Datei eines Interiors) als einzelne Teile. Netze stehen als Dreiecke
    /// (float32, 9 Zahlen je Dreieck) hintereinander in outFile. interior: Zusatz-Datei eines Interiors, jede Form darin wird ein eigenes Teil.
    /// </summary>
    public static object Read(string file, string outFile, bool interior)
    {
        var parts = new List<object>();
        var soup = new List<float>();
        void Tri(Vector3 a, Vector3 b, Vector3 c) { foreach (var v in new[] { a, b, c }) { soup.Add(v.X); soup.Add(v.Y); soup.Add(v.Z); } }
        void Add(string type, Vector3 c, float[] q, Vector3 size, int material, bool shoot, bool stairs, int src, int tri0 = 0, int tris = 0) =>
            parts.Add(new { type, center = A(c), rot = q, size = A(size), material, shoot, stairs, src, offset = tri0, triangles = tris });

        Bounds root = null;
        if (File.Exists(file))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".ydr") { var y = new YdrFile(); y.Load(File.ReadAllBytes(file)); root = (y.Drawable ?? throw new UserError("Das Modell konnte nicht gelesen werden.")).Bound; }
            else if (ext == ".ybn") { var y = new YbnFile(); y.Load(File.ReadAllBytes(file)); root = y.Bounds; }
            else throw new UserError("Bei diesem Dateityp kann die Kollision hier nicht bearbeitet werden.");
        }
        var kids = root is BoundComposite rc ? rc.Children?.data_items ?? Array.Empty<Bounds>() : root != null ? new[] { root } : Array.Empty<Bounds>();
        for (int i = 0; i < kids.Length; i++)
        {
            var b = kids[i];
            if (b == null) continue;
            bool shoot = ShootsThrough(b);
            var m = b.Parent != null ? Clean(b.Transform) : Matrix.Identity;
            var mid = Vector3.TransformCoordinate((b.BoxMin + b.BoxMax) * 0.5f, m);
            var size = b.BoxMax - b.BoxMin;
            bool stairs = (b.UnkFlags & 1) != 0;
            var turn = m; turn.TranslationVector = Vector3.Zero;
            switch (b)
            {
                case BoundBox: Add("box", mid, Quat(turn), size, b.MaterialIndex, shoot, stairs, i); continue;
                case BoundSphere: Add("sphere", Vector3.TransformCoordinate(b.SphereCenter, m), new[] { 0f, 0, 0, 1 }, new Vector3(b.SphereRadius * 2), b.MaterialIndex, shoot, stairs, i); continue;
                case BoundCylinder: case BoundCapsule:
                    Add(b is BoundCylinder ? "cylinder" : "capsule", mid, Quat(AxisZtoY * turn), new Vector3(size.X, size.X, size.Y), b.MaterialIndex, shoot, stairs, i); continue;
            }
            int from = soup.Count / 9;
            int material = -1; stairs = false;
            if (b is BoundGeometry g)
            {
                var mats = (g.Polygons ?? Array.Empty<BoundPolygon>()).Select(p => (int)p.Material.Type.Index).Distinct().ToList();
                if (mats.Count == 1) material = mats[0];
                stairs = g.Polygons?.Length > 0 && g.Polygons.All(p => (p.Material.Flags & EBoundMaterialFlags.FLAG_STAIRS) != 0);
                foreach (var p in g.Polygons ?? Array.Empty<BoundPolygon>())
                {
                    if (!interior || p is BoundPolygonTriangle) { Polygon(g, p, Matrix.Identity, Tri); continue; }
                    // Zusatz-Datei eines Interiors: jede Form einzeln – so bleibt sie bearbeitbar
                    var mat = p.Material; bool st = (mat.Flags & EBoundMaterialFlags.FLAG_STAIRS) != 0;
                    void Rod(string type, Vector3 a, Vector3 z, float r, bool caps)
                    {
                        var d = z - a; float len = d.Length();
                        var up = len > 1e-6f ? d / len : Vector3.UnitZ;
                        var x = Math.Abs(up.Z) > 0.9999f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, up));
                        Add(type, (a + z) * 0.5f, Quat(Rotation(x, Vector3.Cross(up, x), up)), new Vector3(2 * r, 2 * r, len + (caps ? 2 * r : 0)), mat.Type.Index, shoot, st, -1);
                    }
                    switch (p)
                    {
                        case BoundPolygonBox bx:
                        {
                            var (c, x, y, z) = BoxAxes(bx);
                            if (Vector3.Dot(Vector3.Cross(x, y), z) < 0) z = -z;
                            Add("box", c, Quat(Rotation(Vector3.Normalize(x), Vector3.Normalize(y), Vector3.Normalize(z))), new Vector3(x.Length(), y.Length(), z.Length()), mat.Type.Index, shoot, st, -1);
                            break;
                        }
                        case BoundPolygonSphere s: Add("sphere", g.GetVertexPos(s.sphereIndex), new[] { 0f, 0, 0, 1 }, new Vector3(2 * s.sphereRadius), mat.Type.Index, shoot, st, -1); break;
                        case BoundPolygonCapsule s: Rod("capsule", s.Vertex1, s.Vertex2, s.capsuleRadius, true); break;
                        case BoundPolygonCylinder s: Rod("cylinder", s.Vertex1, s.Vertex2, s.cylinderRadius, false); break;
                    }
                }
            }
            else Tessellate(b, Matrix.Identity, Tri);
            int n = soup.Count / 9 - from;
            if (n > 0) Add("mesh", Vector3.Zero, new[] { 0f, 0, 0, 1 }, Vector3.One, material, shoot, stairs, interior ? -1 : i, from, n);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        var bytes = new byte[soup.Count * 4];
        Buffer.BlockCopy(soup.ToArray(), 0, bytes, 0, bytes.Length);
        File.WriteAllBytes(outFile, bytes);
        return new { parts, file = outFile };
    }

    // ================================================================== Bauen

    static void Fill(Bounds b, BoundsType type, uint vft, Vector3 half, float radius, float margin, float volume, Vector3 inertia, Part p)
    {
        b.Type = type; b.FileVFT = vft; b.FileUnknown = 1; b.Unknown_3Ch = 1;
        b.BoxMin = -half; b.BoxMax = half; b.BoxCenter = b.SphereCenter = Vector3.Zero;
        b.SphereRadius = radius; b.Margin = margin; b.Volume = volume; b.Unknown_60h = inertia;
        b.MaterialIndex = (byte)Math.Clamp(p.Material ?? 0, 0, 255);
        b.UnkFlags = (byte)(p.Stairs == true ? 1 : 0);
    }

    /// <summary>Kiste, Zylinder, Kapsel oder Kugel als eigenes Teil. Rand, Volumen und Trägheit wie in den Original-Dateien.</summary>
    internal static Bounds Primitive(Part p)
    {
        var s = Vector3.Max(V(p.Size), new Vector3(0.002f));
        var m = Place(p);
        Bounds b;
        float r = s.X / 2, h = s.Z;
        switch (p.Type)
        {
            case "box":
                b = new BoundBox();
                Fill(b, BoundsType.Box, 1080221016, s / 2, s.Length() / 2, Math.Min(0.04f, Math.Min(s.X, Math.Min(s.Y, s.Z)) / 8), s.X * s.Y * s.Z,
                    new Vector3(s.Y * s.Y + s.Z * s.Z, s.X * s.X + s.Z * s.Z, s.X * s.X + s.Y * s.Y) / 12, p);
                break;
            case "sphere":
                b = new BoundSphere();
                Fill(b, BoundsType.Sphere, 1080221960, new Vector3(r), r, r, 4f / 3 * MathF.PI * r * r * r, new Vector3(0.4f * r * r), p);
                m = Matrix.Translation(V(p.Center));
                break;
            case "cylinder":
                b = new BoundCylinder();
                Fill(b, BoundsType.Cylinder, 1080202872, new Vector3(r, h / 2, r), MathF.Sqrt(r * r + h * h / 4), Math.Min(0.04f, Math.Min(r, h / 2) / 4), MathF.PI * r * r * h,
                    new Vector3((3 * r * r + h * h) / 12, r * r / 2, (3 * r * r + h * h) / 12), p);
                m = AxisYtoZ * m;
                break;
            case "capsule":
            {
                b = new BoundCapsule();
                h = Math.Max(h, 2 * r + 0.001f);
                float l = h - 2 * r, vc = MathF.PI * r * r * l, vs = 4f / 3 * MathF.PI * r * r * r, k = vc / (vc + vs);
                float side = k * (l * l / 12 + r * r / 4) + (1 - k) * (0.4f * r * r + l * l / 4 + 0.375f * l * r);
                Fill(b, BoundsType.Capsule, 1080213112, new Vector3(r, h / 2, r), h / 2, r, vc + vs, new Vector3(side, r * r * (k / 2 + (1 - k) * 0.4f), side), p);
                m = AxisYtoZ * m;
                break;
            }
            default: throw new UserError($"Unbekannte Kollisionsform „{p.Type}“.");
        }
        b.Transform = m; b.TransformInv = Matrix.Invert(m);
        SetFlags(b, p.Shoot == true);
        return b;
    }

    static void SetFlags(Bounds b, bool shoot)
    {
        var f = new BoundCompositeChildrenFlags { Flags1 = shoot ? Is & ~EBoundCompositeFlags.MAP_WEAPON : Is, Flags2 = Hits };
        b.CompositeFlags1 = f; b.CompositeFlags2 = f;
    }

    static BoundMaterial_s Material(Part p, int room = 0)
    {
        var m = new BoundMaterial_s { Type = (byte)Math.Clamp(p.Material ?? 0, 0, 255), RoomId = (byte)room };
        if (p.Stairs == true) m.Flags = EBoundMaterialFlags.FLAG_STAIRS;
        return m;
    }

    /// <summary>Sammelt Flächen für ein GeometryBVH-Teil.</summary>
    internal class Mesh
    {
        readonly List<Vector3> verts = new();
        readonly List<(BoundPolygon p, BoundMaterial_s m)> polys = new();
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        public bool Empty => polys.Count == 0;
        public bool Fits(int more) => verts.Count + more <= MaxVerts && polys.Count + more < MaxVerts;
        int Vert(Vector3 v) { verts.Add(v); return verts.Count - 1; }
        void Grow(Vector3 v, float r = 0) { min = Vector3.Min(min, v - r); max = Vector3.Max(max, v + r); }

        public int Point(Vector3 v) { Grow(v); return Vert(v); }
        public void Triangle(int a, int b, int c, BoundMaterial_s m) => polys.Add((new BoundPolygonTriangle { vertIndex1 = a, vertIndex2 = b, vertIndex3 = c }, m));
        public void Shape(Part p, BoundMaterial_s m)
        {
            var s = Vector3.Max(V(p.Size), new Vector3(0.002f));
            var place = Place(p);
            Vector3 At(float x, float y, float z) => Vector3.TransformCoordinate(new Vector3(x, y, z), place);
            float r = s.X / 2;
            switch (p.Type)
            {
                case "box":
                {
                    var h = s / 2;
                    for (int i = 0; i < 8; i++) Grow(At((i & 1) == 0 ? -h.X : h.X, (i & 2) == 0 ? -h.Y : h.Y, (i & 4) == 0 ? -h.Z : h.Z));
                    polys.Add((new BoundPolygonBox
                    {
                        boxIndex1 = (short)Vert(At(-h.X, -h.Y, -h.Z)), boxIndex2 = (short)Vert(At(h.X, -h.Y, h.Z)),
                        boxIndex3 = (short)Vert(At(-h.X, h.Y, h.Z)), boxIndex4 = (short)Vert(At(h.X, h.Y, -h.Z)),
                    }, m));
                    break;
                }
                case "sphere": { var c = At(0, 0, 0); Grow(c, r); polys.Add((new BoundPolygonSphere { sphereIndex = (ushort)Vert(c), sphereRadius = r }, m)); break; }
                case "cylinder": case "capsule":
                {
                    float l = p.Type == "cylinder" ? s.Z / 2 : Math.Max(0.0005f, s.Z / 2 - r);
                    Vector3 a = At(0, 0, -l), b = At(0, 0, l);
                    Grow(a, r); Grow(b, r);
                    ushort ia = (ushort)Vert(a), ib = (ushort)Vert(b);
                    polys.Add((p.Type == "cylinder" ? new BoundPolygonCylinder { cylinderIndex1 = ia, cylinderIndex2 = ib, cylinderRadius = r }
                        : new BoundPolygonCapsule { capsuleIndex1 = ia, capsuleIndex2 = ib, capsuleRadius = r }, m));
                    break;
                }
                default: throw new UserError($"Unbekannte Kollisionsform „{p.Type}“.");
            }
        }

        public BoundBVH Build(bool shoot)
        {
            const float margin = 0.005f;
            // ganz flache Netze (eine einzelne Fläche) brauchen etwas Dicke, sonst geht die Rechengenauigkeit auf null
            var pad = Vector3.Max(new Vector3(margin) - (max - min) / 2, new Vector3(0.0001f));
            Vector3 mn = min - pad, mx = max + pad, c = (mn + mx) * 0.5f;
            var g = new BoundBVH
            {
                Type = BoundsType.GeometryBVH, FileVFT = 1080228536, FileUnknown = 1, Unknown_3Ch = 1,
                BoxMin = mn, BoxMax = mx, BoxCenter = c, SphereCenter = c, SphereRadius = (mx - c).Length(),
                Margin = margin, Volume = 1, Unknown_60h = Vector3.One, Unknown_9Ch = 7.6296274E-08f, Unknown_ACh = 0.0025f,
                CenterGeom = c, Vertices = verts.Select(v => v - c).ToArray(), Polygons = polys.Select(x => x.p).ToArray(),
            };
            for (int i = 0; i < polys.Count; i++) { var p = g.Polygons[i]; p.Owner = g; p.Index = i; p.MaterialCustom = polys[i].m; }
            g.BuildMaterials();
            foreach (var p in g.Polygons) p.MaterialCustom = null;
            SetFlags(g, shoot);
            return g;
        }
    }

    /// <summary>Netz eines Teils. roomOf: Raum-Nummer eines Punktes im Raum des Interiors.</summary>
    static IEnumerable<BoundBVH> MeshBounds(Part p, Func<Vector3, int> roomOf)
    {
        var raw = File.ReadAllBytes(p.Raw);
        if (raw.Length < p.Points * 12 + p.Triangles * 12) throw new UserError("Das Kollisionsnetz ist unvollständig angekommen.");
        var xyz = new float[p.Points * 3]; Buffer.BlockCopy(raw, 0, xyz, 0, xyz.Length * 4);
        var idx = new uint[p.Triangles * 3]; Buffer.BlockCopy(raw, xyz.Length * 4, idx, 0, idx.Length * 4);
        var pts = new Vector3[p.Points];
        for (int i = 0; i < pts.Length; i++) pts[i] = new Vector3(xyz[i * 3], xyz[i * 3 + 1], xyz[i * 3 + 2]);
        var mesh = new Mesh(); var map = new Dictionary<uint, int>();
        for (int i = 0; i + 2 < idx.Length; i += 3)
        {
            Vector3 a = pts[idx[i]], b = pts[idx[i + 1]], c = pts[idx[i + 2]];
            if (Vector3.Cross(b - a, c - a).Length() < 1e-9f) continue;   // Strich statt Fläche
            if (!mesh.Fits(3)) { yield return mesh.Build(p.Shoot == true); mesh = new Mesh(); map.Clear(); }
            int At(uint k) { if (!map.TryGetValue(k, out var v)) map[k] = v = mesh.Point(pts[k]); return v; }
            mesh.Triangle(At(idx[i]), At(idx[i + 1]), At(idx[i + 2]), Material(p, roomOf == null ? 0 : roomOf((a + b + c) / 3)));
        }
        if (!mesh.Empty) yield return mesh.Build(p.Shoot == true);
    }

    /// <summary>Teile zu einem BoundComposite zusammenfassen.</summary>
    internal static BoundComposite Combine(List<Bounds> kids, object owner)
    {
        var root = new BoundComposite { Type = BoundsType.Composite, FileVFT = 1080212136, FileUnknown = 1, Unknown_3Ch = 1, Owner = owner };
        Vector3 mn = new(float.MaxValue), mx = new(float.MinValue), inertia = Vector3.Zero, mass = Vector3.Zero;
        float volume = 0;
        foreach (var k in kids)
        {
            k.Parent = root; k.Owner = owner;
            var box = new BoundingBox(k.BoxMin, k.BoxMax).Transform(k.Transform);
            mn = Vector3.Min(mn, box.Minimum); mx = Vector3.Max(mx, box.Maximum);
            float v = Math.Max(k.Volume, 1e-7f);
            volume += v; mass += Vector3.TransformCoordinate(k.BoxCenter, k.Transform) * v;
        }
        var center = (mn + mx) * 0.5f;
        mass /= volume;
        float radius = 0;
        foreach (var k in kids)
        {
            float v = Math.Max(k.Volume, 1e-7f);
            var d = Vector3.TransformCoordinate(k.BoxCenter, k.Transform) - mass;
            // Trägheit des Teils in die Achsen des Ganzen drehen (Diagonale von R · I · Rᵀ), dann um den Abstand ergänzen
            var i = k.Unknown_60h; var t = k.Transform;
            var turned = new Vector3(
                i.X * t.M11 * t.M11 + i.Y * t.M21 * t.M21 + i.Z * t.M31 * t.M31,
                i.X * t.M12 * t.M12 + i.Y * t.M22 * t.M22 + i.Z * t.M32 * t.M32,
                i.X * t.M13 * t.M13 + i.Y * t.M23 * t.M23 + i.Z * t.M33 * t.M33);
            inertia += (turned + new Vector3(d.Y * d.Y + d.Z * d.Z, d.X * d.X + d.Z * d.Z, d.X * d.X + d.Y * d.Y)) * (v / volume);
            radius = Math.Max(radius, (Vector3.TransformCoordinate(k.SphereCenter, k.Transform) - center).Length() + k.SphereRadius);
        }
        root.BoxMin = mn; root.BoxMax = mx; root.BoxCenter = root.SphereCenter = center;
        root.SphereRadius = Math.Min(radius, (mx - center).Length());
        root.Volume = volume; root.Unknown_60h = inertia;
        root.Children = new ResourcePointerArray64<Bounds> { data_items = kids.ToArray() };
        return root;
    }

    /// <summary>Vorhandenes Teil behalten; Material, Durchschuss und Treppe nur ändern, wenn sie gesetzt sind.</summary>
    static Bounds Keep(Bounds b, Part p)
    {
        if (b is BoundGeometry g)
        {
            if (p.Material != null || p.Stairs != null)
                for (int i = 0; i < (g.Polygons?.Length ?? 0); i++)
                {
                    var m = g.Polygons[i].Material;
                    if (p.Material != null) m.Type = (byte)p.Material.Value;
                    if (p.Stairs != null) m.Flags = p.Stairs.Value ? m.Flags | EBoundMaterialFlags.FLAG_STAIRS : m.Flags & ~EBoundMaterialFlags.FLAG_STAIRS;
                    g.Polygons[i].MaterialCustom = m;
                }
        }
        else
        {
            if (p.Material != null) b.MaterialIndex = (byte)p.Material.Value;
            if (p.Stairs != null) b.UnkFlags = (byte)(p.Stairs.Value ? b.UnkFlags | 1 : b.UnkFlags & ~1);
        }
        if (b.CompositeFlags1.Flags1 == EBoundCompositeFlags.NONE) SetFlags(b, p.Shoot == true);   // war allein, ohne Angaben
        else if (p.Shoot != null)
        {
            var f = b.CompositeFlags1;
            f.Flags1 = p.Shoot.Value ? f.Flags1 & ~EBoundCompositeFlags.MAP_WEAPON : f.Flags1 | EBoundCompositeFlags.MAP_WEAPON;
            b.CompositeFlags1 = b.CompositeFlags2 = f;
        }
        return b;
    }

    // ================================================================== Schreiben

    /// <summary>Kollision eines Modells (.ydr) ersetzen. Keine Teile = Kollision entfernen. Der Archetyp wird passend verknüpft.</summary>
    public static object ApplyModel(string file, List<Part> parts, string sessionDir, string backupDir)
    {
        if (!file.EndsWith(".ydr", StringComparison.OrdinalIgnoreCase)) throw new UserError("Kollisionen lassen sich hier nur in .ydr-Modelle einbauen.");
        var y = new YdrFile(); y.Load(File.ReadAllBytes(file));
        var d = y.Drawable ?? throw new UserError("Das Modell konnte nicht gelesen werden.");
        var old = d.Bound is BoundComposite oc ? oc.Children?.data_items ?? Array.Empty<Bounds>() : d.Bound != null ? new[] { d.Bound } : Array.Empty<Bounds>();
        Program.Progress("Kollision wird eingebaut …");
        var kids = new List<Bounds>();
        foreach (var p in parts ?? new())
        {
            if (p.Src >= 0) { if (p.Src < old.Length && old[p.Src] != null) kids.Add(Keep(old[p.Src], p)); }
            else if (p.Type == "mesh") kids.AddRange(MeshBounds(p, null));
            else kids.Add(Primitive(p));
        }
        d.Bound = kids.Count > 0 ? Combine(kids, d) : null;
        var bytes = y.Save();
        Session.Backup(file, backupDir);
        File.WriteAllBytes(file, bytes);
        var files = new List<string> { file };
        files.AddRange(Link(sessionDir, Path.GetFileNameWithoutExtension(file), d.Bound != null, backupDir, out bool linked));
        return new { files, parts = kids.Count, linked };
    }

    /// <summary>Kollision (oder Zusatz-Kollision) eines Interiors in dessen eigenem Raum schreiben. Keine Teile = Datei löschen.</summary>
    public static object ApplyInterior(string file, List<Part> parts, List<Room> rooms, string backupDir)
    {
        if (parts == null || parts.Count == 0)
        {
            if (File.Exists(file)) { Session.Backup(file, backupDir); File.Delete(file); }
            return new { files = new List<string> { file }, parts = 0, linked = true };
        }
        Program.Progress("Kollision wird geschrieben …");
        var inside = (rooms ?? new()).Where(r => r.Index > 0).OrderBy(r => r.Size).ToList();
        int RoomOf(Vector3 p) => (inside.FirstOrDefault(r => r.Has(p, 0.05f)) ?? inside.OrderBy(r => r.Distance(p)).FirstOrDefault(r => r.Distance(p) < 1f))?.Index ?? 0;
        var kids = new List<Bounds>();
        foreach (var shoot in new[] { false, true })
        {
            var shapes = new Mesh();
            foreach (var p in parts.Where(p => p.Type != "mesh" && (p.Shoot == true) == shoot))
            {
                if (!shapes.Fits(4)) { kids.Add(shapes.Build(shoot)); shapes = new Mesh(); }
                shapes.Shape(p, Material(p, p.Room ?? RoomOf(V(p.Center))));
            }
            if (!shapes.Empty) kids.Add(shapes.Build(shoot));
        }
        foreach (var p in parts.Where(p => p.Type == "mesh")) kids.AddRange(MeshBounds(p, RoomOf));
        if (kids.Count == 0) throw new UserError("Die Kollision enthält keine Flächen.");
        Save(file, Combine(kids, null), backupDir);
        return new { files = new List<string> { file }, parts = kids.Count, linked = true };
    }

    internal static void Save(string file, Bounds root, string backupDir)
    {
        var y = new YbnFile { Bounds = root };
        root.OwnerYbn = y;
        var bytes = y.Save();
        if (File.Exists(file)) Session.Backup(file, backupDir);
        File.WriteAllBytes(file, bytes);
    }

    // ================================================================== Lage der ganzen Datei

    internal static Bounds Load(string file) { var y = new YbnFile(); y.Load(File.ReadAllBytes(file)); return y.Bounds; }

    static float Distance(Vector3 p, Vector3 mn, Vector3 mx) => (p - Vector3.Clamp(p, mn, mx)).Length();

    /// <summary>
    /// Liegt die Kollision im Raum des Interiors (so braucht GTA sie) oder in der Welt? Entscheidend ist, in welcher Lesart ihre Mitte
    /// näher an den Räumen (mn/mx, im Raum des Interiors) liegt. world: Platzierung des Interiors.
    /// </summary>
    internal static bool IsLocal(Bounds b, Matrix world, Vector3 mn, Vector3 mx)
    {
        var c = (b.BoxMin + b.BoxMax) * 0.5f;
        return Distance(c, mn, mx) <= Distance(Vector3.TransformCoordinate(c, Matrix.Invert(world)), mn, mx) + 0.01f;
    }

    /// <summary>Alles in dieser Kollision mit derselben Lageänderung umrechnen (z. B. Welt → Raum des Interiors).</summary>
    internal static Bounds Moved(Bounds root, Matrix change)
    {
        Bounds One(Bounds k)
        {
            if (k is not BoundBVH g || g.Vertices == null)
            {
                k.Transform = Clean(k.Transform) * change; k.TransformInv = Matrix.Invert(k.Transform);
                return k;
            }
            var pts = Enumerable.Range(0, g.Vertices.Length).Select(i => Vector3.TransformCoordinate(g.GetVertexPos(i), change)).ToArray();
            float reach = (g.BoxMax - g.BoxMin).Length() / 2;
            var center = Vector3.TransformCoordinate(Vector3.TransformCoordinate(g.BoxCenter, g.Parent != null ? Clean(g.Transform) : Matrix.Identity), change);
            g.Transform = g.TransformInv = Matrix.Identity;
            g.CenterGeom = center;
            g.Vertices = pts.Select(v => v - center).ToArray();
            g.BoxMin = center - reach; g.BoxMax = center + reach;
            g.BuildMaterials(); g.BuildBVH(false);   // genaue Maße aus den Flächen
            var mid = g.BoxCenter;
            g.Vertices = pts.Select(v => v - mid).ToArray(); g.CenterGeom = mid;
            return g;
        }
        return Combine(Kids(root).Select(One).ToList(), null);
    }

    /// <summary>Einzelteile einer Datei. Eine Form ganz allein bekommt die üblichen Angaben, damit sie in eine Sammlung passt.</summary>
    static List<Bounds> Kids(Bounds root)
    {
        if (root is BoundComposite c) return (c.Children?.data_items ?? Array.Empty<Bounds>()).Where(k => k != null).ToList();
        if (root == null) return new();
        if (root.CompositeFlags1.Flags1 == EBoundCompositeFlags.NONE) SetFlags(root, false);
        return new() { root };
    }

    /// <summary>Datei an Ort und Stelle umrechnen. Liefert falsch, wenn es sie nicht gibt.</summary>
    public static bool Move(string file, Matrix change, string backupDir)
    {
        if (!File.Exists(file)) return false;
        Save(file, Moved(Load(file), change), backupDir);
        return true;
    }

    /// <summary>Zusatz-Teile hinten an die Kollision anhängen.</summary>
    internal static Bounds Merge(Bounds root, Bounds extra) => Combine(Kids(root).Concat(Kids(extra)).ToList(), null);

    /// <summary>Gegenstück zu Merge: Stehen die Zusatz-Teile hinten in der Kollision, dann die Kollision ohne sie, sonst null.</summary>
    internal static Bounds Without(Bounds root, Bounds extra)
    {
        List<Bounds> all = Kids(root), more = Kids(extra);
        if (more.Count == 0 || more.Count >= all.Count) return null;
        for (int i = 0; i < more.Count; i++)
        {
            Bounds a = all[all.Count - more.Count + i], b = more[i];
            if (a.Type != b.Type || (a.BoxMin - b.BoxMin).Length() + (a.BoxMax - b.BoxMax).Length() > 0.01f) return null;
            if (a is BoundGeometry g && b is BoundGeometry h && (g.Vertices?.Length != h.Vertices?.Length || g.Polygons?.Length != h.Polygons?.Length)) return null;
        }
        return Combine(all.Take(all.Count - more.Count).ToList(), null);
    }

    // ================================================================== Archetyp

    /// <summary>Verweist der Archetyp auf die Kollision im Modell? Ohne diesen Verweis läuft man im Spiel hindurch.</summary>
    internal static bool Link(ref CBaseArchetypeDef d, string model, bool has)
    {
        var h = JenkHash.GenHash(model.ToLowerInvariant());
        if (has)
        {
            if (d.physicsDictionary.Hash != 0) return false;
            JenkIndex.Ensure(model.ToLowerInvariant());
            d.physicsDictionary = h; d.flags |= ArchetypeHasCollision;
            return true;
        }
        if (d.physicsDictionary.Hash != h) return false;
        d.physicsDictionary = 0; d.flags &= ~ArchetypeHasCollision;
        return true;
    }

    /// <summary>Alle Archetypen dieses Modells im Paket passend verknüpfen. Liefert die geänderten .ytyp-Dateien.</summary>
    static List<string> Link(string sessionDir, string model, bool has, string backupDir, out bool linked)
    {
        linked = false;
        var files = new List<string>();
        foreach (var (y, file) in PropPack.AllYtyps(sessionDir))
        {
            bool any = false;
            foreach (var a in y.AllArchetypes ?? Array.Empty<Archetype>())
            {
                if (a is MloArchetype) continue;
                var d = a._BaseArchetypeDef;
                if (d.assetType != rage__fwArchetypeDef__eAssetType.ASSET_TYPE_DRAWABLE) continue;
                var h = JenkHash.GenHash(model.ToLowerInvariant());
                if (d.assetName.Hash != h && d.name.Hash != h) continue;
                bool changed = Link(ref d, model, has);
                linked |= d.physicsDictionary.Hash != 0;
                if (!changed) continue;
                a._BaseArchetypeDef = d; any = true;
            }
            if (!any) continue;
            PropPack.SaveYtyp(y, file, backupDir);
            files.Add(file);
        }
        return files;
    }

    /// <summary>.ytyp-Dateien, die ApplyModel ändern könnte (für die Sicherung davor).</summary>
    public static object Related(string sessionDir) => new { files = Directory.GetFiles(Path.Combine(sessionDir, "stream"), "*.ytyp") };
}
