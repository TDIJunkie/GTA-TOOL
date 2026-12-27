using System.Text.Json;
using System.Text.Json.Serialization;
using CodeWalker;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Standardeinrichtungen für Interiors: stellt passende Möbelgruppen in einen Raum.
/// Boden, Wände, Treppen und Schrägen kommen aus der Kollision, Türen und Fenster aus den Portalen –
/// deshalb klappt es auch bei heruntergeladenen Interiors. Vor Türen und Treppen bleibt Platz,
/// und jede Gruppe muss zu Fuß erreichbar bleiben.
/// Gruppen-Raum: x nach rechts, Wand bei y = 0, der Raum liegt bei y &lt; 0 (GTA-Möbel schauen nach -y).
/// </summary>
public static class Furnish
{
    // Vom Tool aufgestellte Möbel erkennt man an diesen GUIDs. Beim Neuaufbau des Interiors bleiben sie erhalten.
    const uint GuidBase = 0x6A7B0000;
    internal static bool IsOurs(uint g) => (g & 0xFFFF0000) == GuidBase;

    // ================================================================== Vorlagen (einrichtung.json)

    class Piece
    {
        [JsonPropertyName("p")] public string P { get; set; }
        [JsonPropertyName("an")] public int? An { get; set; }             // steht neben Teil Nr.
        [JsonPropertyName("seite")] public string Side { get; set; }      // vorn | hinten | links | rechts (aus Sicht des Teils, vorn = Vorderseite)
        [JsonPropertyName("abstand")] public float Gap { get; set; }
        [JsonPropertyName("u")] public float? U { get; set; }             // Versatz entlang der Seite, -1 … 1
        [JsonPropertyName("v")] public float V { get; set; }
        [JsonPropertyName("auf")] public int? On { get; set; }            // liegt auf Teil Nr.
        [JsonPropertyName("unter")] public int? Under { get; set; }       // liegt als Teppich unter Teil Nr.
        [JsonPropertyName("haengt")] public float? Hang { get; set; }     // Unterkante an der Wand
        [JsonPropertyName("vor")] public float Off { get; set; }          // Abstand zur Wand
        [JsonPropertyName("drehen")] public int Turn { get; set; }
        [JsonPropertyName("zu")] public bool Face { get; set; }           // schaut zum Teil daneben
        [JsonPropertyName("opt")] public bool Opt { get; set; }
    }
    class Group
    {
        [JsonPropertyName("an")] public string At { get; set; }           // wand | mitte
        [JsonPropertyName("ecke")] public bool Corner { get; set; }
        [JsonPropertyName("fern")] public bool Far { get; set; }          // weit weg von der Tür
        [JsonPropertyName("nahtuer")] public bool NearDoor { get; set; }
        [JsonPropertyName("weit")] public bool Open { get; set; }         // braucht Platz bis zur Wand gegenüber
        [JsonPropertyName("reihe")] public bool Row { get; set; }
        [JsonPropertyName("verteilt")] public bool Spread { get; set; }   // Abstand zu gleichen Gruppen
        [JsonPropertyName("gegenueber")] public string Opposite { get; set; }
        [JsonPropertyName("nah")] public string Near { get; set; }
        [JsonPropertyName("teile")] public List<Piece> Pieces { get; set; }
        [JsonPropertyName("frei")] public Dictionary<string, float> Free { get; set; } = new();
        [JsonPropertyName("oder")] public List<string> Or { get; set; } = new();
    }
    class Entry
    {
        [JsonPropertyName("g")] public string G { get; set; }
        [JsonPropertyName("stufe")] public int Level { get; set; } = 1;
        [JsonPropertyName("ab")] public float From { get; set; }          // erst ab so vielen m²
        [JsonPropertyName("sonst")] public string Else { get; set; }      // darunter diese Gruppe
        [JsonPropertyName("je")] public float Per { get; set; }           // je so viele m² einmal
        [JsonPropertyName("max")] public int Max { get; set; } = 1;
    }
    class Preset
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("icon")] public string Icon { get; set; }
        [JsonPropertyName("gruppen")] public List<Entry> Groups { get; set; }
    }
    class Book
    {
        [JsonPropertyName("moebel")] public Dictionary<string, List<string>> Kinds { get; set; }
        [JsonPropertyName("drehen")] public Dictionary<string, int> Turn { get; set; }
        [JsonPropertyName("wechsel")] public HashSet<string> Mixed { get; set; }
        [JsonPropertyName("gruppen")] public Dictionary<string, Group> Groups { get; set; }
        [JsonPropertyName("vorlagen")] public List<Preset> Presets { get; set; }
    }
    static readonly Lazy<Book> Data = new(() =>
    {
        using var s = typeof(Furnish).Assembly.GetManifestResourceStream("GtaBackend.einrichtung.json") ?? throw new UserError("Die Möbellisten fehlen im Programm.");
        return JsonSerializer.Deserialize<Book>(s);
    });

    // ================================================================== Raum einlesen

    const float Cell = 0.1f;

    class Tri { public Vector3 A, B, C; public float Nz; }
    /// <summary>Quader im Raum; X/Y im gedrehten Raum, Z ab Boden.</summary>
    struct Box
    {
        public Vector3 Mn, Mx;
        public Box(Vector3 a, Vector3 b) { Mn = Vector3.Min(a, b); Mx = Vector3.Max(a, b); }
        public bool Hits(in Box o, float e = 0.005f) => Mn.X < o.Mx.X - e && Mx.X > o.Mn.X + e && Mn.Y < o.Mx.Y - e && Mx.Y > o.Mn.Y + e && Mn.Z < o.Mx.Z - e && Mx.Z > o.Mn.Z + e;
        public bool Over(in Box o, float e = 0.005f) => Mn.X < o.Mx.X - e && Mx.X > o.Mn.X + e && Mn.Y < o.Mx.Y - e && Mx.Y > o.Mn.Y + e;
    }

    class Space
    {
        public float X0, Y0, Z0, Height, Angle;
        public int Nx, Ny;
        public float[] Low;            // so hoch ist an dieser Stelle Platz
        public bool[] Floor, Inside, Keep, Bar;
        public List<int>[] Walls;
        public List<Tri> Tris = new();
        public List<Box> Fixed = new(), Windows = new();
        public List<Vector2> Seeds = new();
        public List<Vector2> Doors = new();
        public List<string> Warnings = new();
        public int I(int x, int y) => y * Nx + x;
        public bool In(int x, int y) => x >= 0 && y >= 0 && x < Nx && y < Ny;
        public Vector2 At(int x, int y) => new(X0 + (x + 0.5f) * Cell, Y0 + (y + 0.5f) * Cell);
        public (int x, int y) Of(Vector2 p) => ((int)MathF.Floor((p.X - X0) / Cell), (int)MathF.Floor((p.Y - Y0) / Cell));
        public float Area => Inside.Count(x => x) * Cell * Cell;
    }

    static List<Vector3> Clip(List<Vector3> p, int axis, float at, bool above)
    {
        var r = new List<Vector3>(p.Count + 1);
        for (int i = 0; i < p.Count; i++)
        {
            Vector3 a = p[i], b = p[(i + 1) % p.Count];
            float da = above ? a[axis] - at : at - a[axis], db = above ? b[axis] - at : at - b[axis];
            if (da >= 0) r.Add(a);
            if ((da > 0 && db < 0) || (da < 0 && db > 0)) r.Add(a + (b - a) * (da / (da - db)));
        }
        return r;
    }

    static float FlatArea(List<Vector3> p)
    {
        float s = 0;
        for (int i = 0; i < p.Count; i++) { var a = p[i]; var b = p[(i + 1) % p.Count]; s += a.X * b.Y - b.X * a.Y; }
        return MathF.Abs(s) / 2;
    }

    static (Matrix world, Vector3 pos, Quaternion rot)? Placed(string sessionDir, MloArchetype m)
    {
        foreach (var f in Directory.GetFiles(Mlo.Stream(sessionDir), "*.ymap"))
        {
            try
            {
                foreach (var d in Mlo.LoadYmap(f).CMloInstanceDefs ?? Array.Empty<CMloInstanceDef>())
                    if (d.CEntityDef.archetypeName.Hash == m._BaseArchetypeDef.name.Hash)
                    {
                        var q = new Quaternion(d.CEntityDef.rotation);
                        return (Matrix.RotationQuaternion(q) * Matrix.Translation(d.CEntityDef.position), d.CEntityDef.position, q);
                    }
            }
            catch (Exception ex) { Program.Log($"Einrichten: {Path.GetFileName(f)}: {ex.Message}"); }
        }
        return null;
    }

    static Matrix Pose(in CEntityDef d)
    {
        var q = new Quaternion(d.rotation);
        if (q != Quaternion.Identity) q = Quaternion.Invert(q);
        return Matrix.Scaling(d.scaleXY, d.scaleXY, d.scaleZ) * Matrix.RotationQuaternion(q) * Matrix.Translation(d.position);
    }

    /// <summary>Die Raumbox im Interior. Bei vielen Interiors von Rockstar liegt sie um den Nullpunkt des Raums statt an ihrem Platz –
    /// deshalb gilt die Kollision mit der Nummer des Raums, ohne sie die Lage der Durchgänge.</summary>
    static (Vector3 mn, Vector3 mx) RoomBox(string sessionDir, MloArchetype m, int room, Matrix? world)
    {
        var rd = m.rooms[room];
        Vector3 mn = Vector3.Min(rd.BBMin, rd.BBMax), mx = Vector3.Max(rd.BBMin, rd.BBMax);
        var c = (m.portals ?? Array.Empty<MCMloPortalDef>()).Where(p => (p._Data.roomFrom == room || p._Data.roomTo == room) && p.Corners?.Length >= 3).SelectMany(p => p.Corners.Select(v => new Vector3(v.X, v.Y, v.Z))).ToList();
        var lo = c.Count > 0 ? c.Aggregate(Vector3.Min) : (mn + mx) / 2; var hi = c.Count > 0 ? c.Aggregate(Vector3.Max) : lo;
        bool Holds(Vector3 a, Vector3 b, float e) => lo.X > a.X - e && lo.Y > a.Y - e && lo.Z > a.Z - 0.3f && hi.X < b.X + e && hi.Y < b.Y + e && hi.Z < b.Z + 0.3f;
        bool holds0 = Holds(mn, mx, 0.6f);

        var own = (m.rooms[room].AttachedObjects ?? Array.Empty<uint>()).Where(o => o < (m.entities?.Length ?? 0)).Select(o => m.entities[o]._Data.position).ToList();
        var mid = own.Count > 0 ? (own.Aggregate(Vector3.Min) + own.Aggregate(Vector3.Max)) / 2 : (lo + hi) / 2;
        var by = Vector3.Zero;
        for (int k = 0; k < 3; k++)
        {
            float a = hi[k] - mx[k], b = lo[k] - mn[k], want = mid[k] - (mn[k] + mx[k]) / 2;
            by[k] = a <= b ? Math.Clamp(want, a, b) : (a + b) / 2;
        }
        Vector3 smn = mn + by, smx = mx + by;
        if (room is > 0 and < 32)
        {
            Vector3 a0 = new(float.MaxValue), a1 = new(float.MinValue);
            void Add(Vector3 p, Vector3 q, Vector3 r) { a0 = Vector3.Min(a0, Vector3.Min(p, Vector3.Min(q, r))); a1 = Vector3.Max(a1, Vector3.Max(p, Vector3.Max(q, r))); }
            foreach (var f in Directory.GetFiles(Mlo.Stream(sessionDir), "*.ybn"))
            {
                Bounds b;
                try { b = Mlo.LoadBounds(f); } catch { continue; }
                if (b != null) Collision.TessellateRoom(b, world is { } w && !Collision.IsLocal(b, w, smn, smx) ? Matrix.Invert(w) : Matrix.Identity, room, Add);
            }
            var was = mx - mn; var now = a1 - a0;
            if (a0.X < a1.X && Math.Abs(now.X - was.X) < 1.5f && Math.Abs(now.Y - was.Y) < 1.5f
                && (c.Count == 0 || lo.X > a0.X - 0.8f && lo.Y > a0.Y - 0.8f && hi.X < a1.X + 0.8f && hi.Y < a1.Y + 0.8f))
            {
                // Oft trägt nur der Boden die Nummer – die Höhe kommt dann aus der Datei
                float z = c.Count > 0 ? Math.Min(a0.Z, lo.Z) : a0.Z;
                if (holds0 && Math.Abs(z - mn.Z) < 0.5f) z = mn.Z;
                return (new Vector3(a0.X, a0.Y, z), new Vector3(a1.X, a1.Y, Math.Max(z + was.Z, a1.Z)));
            }
        }
        return holds0 ? (mn, mx) : (smn, smx);
    }

    static Space Read(string sessionDir, MloArchetype m, int room, Props.Catalog gta)
    {
        var place = Placed(sessionDir, m);
        var (mn, mx) = RoomBox(sessionDir, m, room, place?.world);
        if (mx.X - mn.X < 1 || mx.Y - mn.Y < 1) throw new UserError("Dieser Raum ist zu klein zum Einrichten.");
        if ((mx.X - mn.X) * (mx.Y - mn.Y) > 4000) throw new UserError("Dieser Raum ist zu groß zum Einrichten.");
        var sp = new Space();
        var raw = new List<(Vector3 a, Vector3 b, Vector3 c)>();
        // Begehbar gemachte Gebäude mit mehreren Räumen: genauer Umriss, sonst zählt bei schrägen Räumen die Terrasse nebenan mit
        var own = WalkIn.OutlineOf(sessionDir, Mlo.ArchName(m._BaseArchetypeDef.name), room);
        var back = own is { } mine ? Matrix.Invert(mine.toRoom) : Matrix.Identity;
        void Take(Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 lo = Vector3.Min(a, Vector3.Min(b, c)), hi = Vector3.Max(a, Vector3.Max(b, c));
            if (hi.X < mn.X - 0.4f || lo.X > mx.X + 0.4f || hi.Y < mn.Y - 0.4f || lo.Y > mx.Y + 0.4f || hi.Z < mn.Z - 0.6f || lo.Z > mx.Z + 0.3f) return;
            if (own is not { } area) { raw.Add((a, b, c)); return; }
            const float Rim = 0.08f;
            var p = new List<Vector3> { a, b, c }.Select(v => Vector3.TransformCoordinate(v, area.toRoom)).ToList();
            p = Clip(Clip(Clip(Clip(p, 0, -area.box.Left - Rim, true), 0, area.box.Right + Rim, false), 1, area.box.Front - Rim, true), 1, area.box.Back + Rim, false);
            p = p.Select(v => Vector3.TransformCoordinate(v, back)).ToList();
            for (int i = 2; i < p.Count; i++) raw.Add((p[0], p[i - 1], p[i]));
        }

        // ---- Kollision des Pakets (im Raum des Interiors oder in Weltkoordinaten)
        foreach (var f in Directory.GetFiles(Mlo.Stream(sessionDir), "*.ybn"))
        {
            Bounds b;
            try { b = Mlo.LoadBounds(f); } catch { continue; }
            if (b == null) continue;
            var to = place is { } w && !Collision.IsLocal(b, w.world, mn, mx) ? Matrix.Invert(w.world) : Matrix.Identity;
            Collision.Tessellate(b, to, Take);
        }
        // ---- Objekte, die schon da sind: feste Teile mit eigener Kollision genau, der Rest als Kasten
        var pack = Mlo.PackArchetypes(sessionDir);
        var solid = new Dictionary<string, Bounds>(StringComparer.OrdinalIgnoreCase);
        var boxes = new List<Vector3[]>();
        foreach (var (id, e, _) in Mlo.AllEntities(m))
        {
            var d = e._Data;
            if (IsOurs(d.guid) && (!id.StartsWith("e:") || Mlo.RoomOf(m, int.Parse(id[2..])) == room)) continue;
            var name = Mlo.ArchName(d.archetypeName);
            var pose = Pose(d);
            pack.TryGetValue(name, out var pa);
            if (pa?.Model != null && !name.Contains("door", StringComparison.OrdinalIgnoreCase))
            {
                if (!solid.TryGetValue(name, out var b))
                {
                    try { b = Mlo.LoadBounds(Path.Combine(sessionDir, pa.Model)); } catch { b = null; }
                    solid[name] = b;
                }
                if (b != null) { Collision.Tessellate(b, pose, Take); continue; }
            }
            if (name.Contains("door", StringComparison.OrdinalIgnoreCase)) continue;           // vor Türen bleibt ohnehin Platz
            Vector3 a0, a1;
            if (pa != null && Box3(sessionDir, pa, name) is { } pb) (a0, a1) = pb;
            else if (gta != null && gta.Archetypes.TryGetValue(name, out var ga) && ga.BbMin != null) { a0 = new Vector3(ga.BbMin); a1 = new Vector3(ga.BbMax); }
            else continue;
            var s = a1 - a0;
            if (s.X * s.Y > 12 || s.Z < 0.06f) continue;                                       // Hülle, Decken, Teppiche
            boxes.Add(Enumerable.Range(0, 8).Select(i => Vector3.TransformCoordinate(new Vector3((i & 1) == 0 ? a0.X : a1.X, (i & 2) == 0 ? a0.Y : a1.Y, (i & 4) == 0 ? a0.Z : a1.Z), pose)).ToArray());
        }

        // ---- Nur an der Raumbox ausrichten, wenn es keine Kollision gibt
        bool Up(Vector3 a, Vector3 b, Vector3 c, out float nz) { var n = Vector3.Cross(b - a, c - a); float l = n.Length(); nz = l < 1e-9f ? 0 : n.Z / l; return nz > 0.7f; }
        float FloorOf(bool any)
        {
            var bins = new Dictionary<int, (float area, float best, float z)>();
            foreach (var (a, b, c) in raw)
            {
                bool up = Up(a, b, c, out var nz);
                if (!up && !(any && nz < -0.7f)) continue;
                var p = new List<Vector3> { a, b, c };
                p = Clip(Clip(Clip(Clip(p, 0, mn.X, true), 0, mx.X, false), 1, mn.Y, true), 1, mx.Y, false);
                if (p.Count < 3) continue;
                float ar = FlatArea(p), z = p.Average(v => v.Z);
                if (z < mn.Z - 0.35f || z > mx.Z - 1.7f) continue;
                int k = (int)MathF.Round(z / 0.05f);
                bins.TryGetValue(k, out var o);
                bins[k] = (o.area + ar, Math.Max(o.best, ar), ar > o.best ? z : o.z);
            }
            if (bins.Count == 0) return float.NaN;
            float max = bins.Values.Max(b => b.area);
            return max < 1.5f ? float.NaN : bins.Where(b => b.Value.area > max * 0.5f).OrderBy(b => b.Key).Last().Value.z;
        }
        float z0 = own is { } exact && raw.Count > 0 ? exact.floor : FloorOf(false);
        if (float.IsNaN(z0)) z0 = FloorOf(true);
        if (float.IsNaN(z0))
        {
            z0 = mn.Z;
            raw.Clear();
            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { raw.Add((a, b, c)); raw.Add((a, c, d)); }
            Vector3 P(int i, float z) => new(i is 1 or 2 ? mx.X : mn.X, i is 2 or 3 ? mx.Y : mn.Y, z);
            Quad(P(0, z0), P(1, z0), P(2, z0), P(3, z0));
            for (int i = 0; i < 4; i++) Quad(P(i, z0), P((i + 1) % 4, z0), P((i + 1) % 4, mx.Z), P(i, mx.Z));
            sp.Warnings.Add("In diesem Raum wurde kein Boden in der Kollision gefunden. Die Möbel richten sich nur nach der Raumgröße – bitte kurz prüfen, ob alles richtig steht.");
        }
        sp.Z0 = z0; sp.Height = mx.Z - z0;

        // ---- Schräg stehende Räume gerade drehen: häufigste Wandrichtung
        var dir = new float[90];
        foreach (var (a, b, c) in raw)
        {
            var n = Vector3.Cross(b - a, c - a); float l = n.Length();
            if (l < 0.02f || MathF.Abs(n.Z) > l * 0.2f) continue;
            float deg = MathUtil.RadiansToDegrees(MathF.Atan2(n.Y, n.X)); deg = ((deg % 90) + 90) % 90;
            dir[(int)MathF.Round(deg) % 90] += l;
        }
        int bestDeg = Array.IndexOf(dir, dir.Max());
        if (dir.Max() > 0 && bestDeg is > 1 and < 89 && dir[bestDeg] > 1.5f * (dir[0] + dir[1] + dir[89])) sp.Angle = MathUtil.DegreesToRadians(bestDeg);
        var turn = Matrix.RotationZ(-sp.Angle);
        Vector3 T(Vector3 v) => Vector3.TransformCoordinate(new Vector3(v.X, v.Y, v.Z - z0), turn);

        var corners = new[] { new Vector3(mn.X, mn.Y, 0), new Vector3(mx.X, mn.Y, 0), new Vector3(mn.X, mx.Y, 0), new Vector3(mx.X, mx.Y, 0) }.Select(T).ToList();
        float x1 = corners.Max(c => c.X) + 0.25f, y1 = corners.Max(c => c.Y) + 0.25f;
        sp.X0 = corners.Min(c => c.X) - 0.25f; sp.Y0 = corners.Min(c => c.Y) - 0.25f;
        sp.Nx = (int)MathF.Ceiling((x1 - sp.X0) / Cell); sp.Ny = (int)MathF.Ceiling((y1 - sp.Y0) / Cell);
        int count = sp.Nx * sp.Ny;
        sp.Low = Enumerable.Repeat(sp.Height, count).ToArray();
        sp.Floor = new bool[count]; sp.Inside = new bool[count]; sp.Keep = new bool[count]; sp.Bar = new bool[count];
        sp.Walls = new List<int>[count];
        var step = new bool[count];

        // ---- Raster: Boden, Hindernisse, Stufen
        foreach (var (ra, rb, rc) in raw)
        {
            Vector3 a = T(ra), b = T(rb), c = T(rc);
            Vector3 lo = Vector3.Min(a, Vector3.Min(b, c)), hi = Vector3.Max(a, Vector3.Max(b, c));
            if (hi.Z < -0.45f || lo.Z > sp.Height + 0.1f) continue;
            Up(a, b, c, out var nz);
            int id = -1;
            if (MathF.Abs(nz) < 0.5f && hi.Z > 0.1f) { id = sp.Tris.Count; sp.Tris.Add(new Tri { A = a, B = b, C = c, Nz = nz }); }
            int ix0 = Math.Max(0, (int)MathF.Floor((lo.X - sp.X0) / Cell - 0.001f)), ix1 = Math.Min(sp.Nx - 1, (int)MathF.Floor((hi.X - sp.X0) / Cell + 0.001f));
            int iy0 = Math.Max(0, (int)MathF.Floor((lo.Y - sp.Y0) / Cell - 0.001f)), iy1 = Math.Min(sp.Ny - 1, (int)MathF.Floor((hi.Y - sp.Y0) / Cell + 0.001f));
            var whole = new List<Vector3> { a, b, c };
            for (int iy = iy0; iy <= iy1; iy++)
            {
                float cy = sp.Y0 + iy * Cell;
                var row = Clip(Clip(whole, 1, cy - 0.0005f, true), 1, cy + Cell + 0.0005f, false);
                if (row.Count == 0) continue;
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    float cx = sp.X0 + ix * Cell;
                    var p = Clip(Clip(row, 0, cx - 0.0005f, true), 0, cx + Cell + 0.0005f, false);
                    if (p.Count == 0) continue;
                    int i = sp.I(ix, iy);
                    float zl = p.Min(v => v.Z), zh = p.Max(v => v.Z);
                    if (id >= 0) (sp.Walls[i] ??= new()).Add(id);
                    if (zh <= 0.06f)
                    {
                        if (zh > -0.08f && MathF.Abs(nz) > 0.7f) sp.Floor[i] = true;
                        else if (nz > 0.7f && zh > -0.4f && zh < -0.08f) step[i] = true;
                        continue;
                    }
                    if (nz > 0.7f && zh > 0.08f && zh < 0.36f) step[i] = true;
                    sp.Low[i] = Math.Min(sp.Low[i], Math.Max(zl, 0.06f));
                }
            }
        }

        // ---- Türen, Fenster und Treppen
        var center = (T(mn) + T(mx)) / 2;
        foreach (var p in m.portals ?? Array.Empty<MCMloPortalDef>())
        {
            if ((p._Data.roomFrom != room && p._Data.roomTo != room) || p.Corners == null || p.Corners.Length < 3) continue;
            var k = p.Corners.Select(c => T(new Vector3(c.X, c.Y, c.Z))).ToArray();
            var n = Vector3.Cross(k[1] - k[0], k[2] - k[0]); n.Normalize();
            if (MathF.Abs(n.Z) > 0.7f) continue;                                               // Treppenöffnung: die Stufen reichen
            float bottom = k.Min(c => c.Z), top = k.Max(c => c.Z);
            Vector2 a = new(k[0].X, k[0].Y), b = a; float far = 0;
            foreach (var c in k) foreach (var c2 in k) { float d = Vector2.Distance(new(c.X, c.Y), new(c2.X, c2.Y)); if (d > far) { far = d; a = new(c.X, c.Y); b = new(c2.X, c2.Y); } }
            if (far < 0.3f || top < 0.4f || bottom > sp.Height) continue;
            var mid = (a + b) / 2; var along = Vector2.Normalize(b - a); var into = new Vector2(-along.Y, along.X);
            if (Vector2.Dot(into, new Vector2(center.X, center.Y) - mid) < 0) into = -into;
            bool door = bottom < 0.4f && top > 1.5f;
            float depth = door ? 1.1f : 0.3f, side = door ? 0.12f : 0.05f;
            for (int iy = 0; iy < sp.Ny; iy++)
                for (int ix = 0; ix < sp.Nx; ix++)
                {
                    var q = sp.At(ix, iy) - mid; float u = MathF.Abs(Vector2.Dot(q, along)), v = Vector2.Dot(q, into);
                    if (!door || u > far / 2 + side) continue;
                    if (MathF.Abs(v) < 0.075f) sp.Bar[sp.I(ix, iy)] = true;
                    if (v > -0.4f && v < depth) sp.Keep[sp.I(ix, iy)] = true;
                }
            if (door) { sp.Doors.Add(mid); sp.Seeds.Add(mid + into * 0.45f); }
            else
            {
                Vector2 e = into * depth, s0 = a - along * side, s1 = b + along * side, o0 = -into * 0.3f;
                var pts = new[] { s0 + e, s1 + e, s0 + o0, s1 + o0 };
                sp.Windows.Add(new Box(new Vector3(pts.Min(x => x.X), pts.Min(x => x.Y), bottom + 0.03f), new Vector3(pts.Max(x => x.X), pts.Max(x => x.Y), top)));
            }
        }

        // ---- Was gehört zum Raum? Von den Türen aus füllen, über Türschwellen nicht hinaus
        bool Open(int i) => sp.Floor[i] && sp.Low[i] > 0.3f && !sp.Bar[i];
        var starts = new Queue<int>();
        int Nearest(Vector2 p, Func<int, bool> ok, float reach)
        {
            var (px, py) = sp.Of(p); int r = (int)(reach / Cell), best = -1; float bd = float.MaxValue;
            for (int y = py - r; y <= py + r; y++) for (int x = px - r; x <= px + r; x++)
                    if (sp.In(x, y) && ok(sp.I(x, y))) { float d = Vector2.DistanceSquared(sp.At(x, y), p); if (d < bd) { bd = d; best = sp.I(x, y); } }
            return best;
        }
        void Fill(int from, bool[] mark)
        {
            starts.Enqueue(from); mark[from] = true;
            while (starts.Count > 0)
            {
                int i = starts.Dequeue(), x = i % sp.Nx, y = i / sp.Nx;
                foreach (var (dx, dy) in Four) if (sp.In(x + dx, y + dy)) { int j = sp.I(x + dx, y + dy); if (!mark[j] && Open(j)) { mark[j] = true; starts.Enqueue(j); } }
            }
        }
        foreach (var s in sp.Seeds) if (Nearest(s, Open, 0.5f) is >= 0 and var i0 && !sp.Inside[i0]) Fill(i0, sp.Inside);
        if (sp.Area < 2)
        {
            // Keine brauchbare Tür: die größte zusammenhängende Fläche
            var seen = new bool[count]; bool[] best = null; int most = 0;
            for (int i = 0; i < count; i++)
                if (!seen[i] && Open(i)) { var one = new bool[count]; Fill(i, one); int n = 0; for (int j = 0; j < count; j++) if (one[j]) { n++; seen[j] = true; } if (n > most) { most = n; best = one; } }
            if (best == null || most * Cell * Cell < 2) throw new UserError("In diesem Raum ist kein freier Boden zu finden.");
            sp.Inside = best;
        }
        // Vor der untersten (und obersten) Stufe bleibt Platz
        bool Behind(int i) => sp.Walls[i]?.Any(w => { var t = sp.Tris[w]; return Math.Max(t.A.Z, Math.Max(t.B.Z, t.C.Z)) > 1.2f; }) ?? false;     // Absatz hinter einer Wand, keine Stufe
        var near = new List<Vector2>();
        for (int i = 0; i < count; i++) if (step[i] && !sp.Inside[i] && !Behind(i)) near.Add(sp.At(i % sp.Nx, i / sp.Nx));
        if (near.Count > 5)
        {
            const int r = 9; bool any = false; var sum = Vector2.Zero; int hits = 0;
            foreach (var p in near)
            {
                var (px, py) = sp.Of(p);
                bool touches = Four.Any(d => sp.In(px + d.dx, py + d.dy) && sp.Inside[sp.I(px + d.dx, py + d.dy)]);
                if (!touches) continue;
                any = true; sum += p; hits++;
                for (int y = py - r; y <= py + r; y++) for (int x = px - r; x <= px + r; x++) if (sp.In(x, y) && (x - px) * (x - px) + (y - py) * (y - py) <= r * r) sp.Keep[sp.I(x, y)] = true;
            }
            if (any) sp.Seeds.Add(sum / hits);
        }

        foreach (var b in boxes)
        {
            var p = b.Select(T).ToList();
            var k = new Box(new Vector3(p.Min(v => v.X), p.Min(v => v.Y), p.Min(v => v.Z)), new Vector3(p.Max(v => v.X), p.Max(v => v.Y), p.Max(v => v.Z)));
            if (k.Mx.Z > 0.05f && k.Mn.Z < sp.Height && k.Mx.X > sp.X0 && k.Mn.X < x1 && k.Mx.Y > sp.Y0 && k.Mn.Y < y1) sp.Fixed.Add(k);
        }
        return sp;
    }

    static readonly (int dx, int dy)[] Four = { (1, 0), (-1, 0), (0, 1), (0, -1) };

    static (Vector3, Vector3)? Box3(string sessionDir, Mlo.PackArch pa, string name)
    {
        try
        {
            foreach (var a in Mlo.LoadYtyp(Path.Combine(sessionDir, pa.Ytyp)).AllArchetypes ?? Array.Empty<Archetype>())
                if (Mlo.ArchName(a._BaseArchetypeDef.name).Equals(name, StringComparison.OrdinalIgnoreCase)) return (a._BaseArchetypeDef.bbMin, a._BaseArchetypeDef.bbMax);
        }
        catch { }
        return null;
    }

    /// <summary>Entfernung bis zur nächsten Wand; unendlich, wenn innerhalb von max nichts steht.</summary>
    static float Ray(Space s, Vector2 from, Vector2 dir, float z, float max)
    {
        float best = float.PositiveInfinity;
        var o = new Vector3(from.X, from.Y, z); var d = new Vector3(dir.X, dir.Y, 0);
        int last = -1;
        for (float t = 0; t <= max + Cell / 2 && t < best + Cell; t += Cell / 2)
        {
            var (x, y) = s.Of(from + dir * t);
            if (!s.In(x, y)) break;
            int i = s.I(x, y);
            if (i == last || s.Walls[i] == null) continue;
            last = i;
            foreach (var k in s.Walls[i])
            {
                var w = s.Tris[k];
                Vector3 e1 = w.B - w.A, e2 = w.C - w.A, p = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, p);
                if (MathF.Abs(det) < 1e-9f) continue;
                var q = o - w.A; float u = Vector3.Dot(q, p) / det; if (u < -0.001f || u > 1.001f) continue;
                var r = Vector3.Cross(q, e1); float v = Vector3.Dot(d, r) / det; if (v < -0.001f || u + v > 1.002f) continue;
                float h = Vector3.Dot(e2, r) / det;
                if (h >= -0.001f && h < best) best = Math.Max(0, h);
            }
        }
        return best <= max ? best : float.PositiveInfinity;
    }

    // ================================================================== Möbelgruppen

    class Part
    {
        public string Name; public Box B; public int Rot, Real, Parent = -1;     // Rot = Blickrichtung, Real = Drehung des Modells
        public bool Opt, Hang, Rug;
        public Vector3 Origin;      // Ursprung des Modells im Gruppen-Raum
    }

    static Vector2 Spin(Vector2 v, int deg) => (((deg % 360) + 360) % 360) switch { 90 => new(-v.Y, v.X), 180 => -v, 270 => new(v.Y, -v.X), _ => v };

    /// <summary>Gruppe zusammensetzen. null = ein nötiges Möbelstück gibt es in dieser GTA-Version nicht.</summary>
    static List<Part> Build(Group g, Func<string, string> pick, Props.Catalog gta)
    {
        var res = new List<Part>();
        for (int n = 0; n < g.Pieces.Count; n++)
        {
            var pc = g.Pieces[n];
            var name = pick(pc.P);
            if (name == null) { if (!pc.Opt) return null; res.Add(null); continue; }
            var a = gta.Archetypes[name];
            Vector3 mn = new(a.BbMin), mx = new(a.BbMax);
            int own = Data.Value.Turn.GetValueOrDefault(name);
            int pi = pc.An ?? pc.On ?? pc.Under ?? (n == 0 || pc.Hang != null ? -1 : 0);
            var pa = pi >= 0 ? res[pi] : null;
            if (pi >= 0 && pa == null) { if (!pc.Opt) return null; res.Add(null); continue; }
            int rot = pc.Turn;                                  // Blickrichtung der Gruppe, ohne die Eigenheit des Modells
            if (pa != null) rot += pa.Rot;
            string side = pc.Side ?? "";
            if (pc.An != null && pc.Face) rot = pa.Rot + side switch { "vorn" => 180, "links" => 90, "rechts" => 270, _ => 0 };
            rot = ((rot % 360) + 360) % 360;
            int real = (rot + own) % 360;
            Vector2 c0 = Spin(new(mn.X, mn.Y), real), c1 = Spin(new(mx.X, mx.Y), real);
            Vector2 lo = Vector2.Min(c0, c1), size = Vector2.Max(c0, c1) - lo;
            float h = mx.Z - mn.Z, z = 0;
            Vector2 at;                                          // linke untere Ecke
            if (pc.Hang is { } hang) { at = new(-size.X / 2, -size.Y); z = hang; }
            else if (pc.On != null)
            {
                Vector2 ps = new(pa.B.Mx.X - pa.B.Mn.X, pa.B.Mx.Y - pa.B.Mn.Y), pm = new((pa.B.Mx.X + pa.B.Mn.X) / 2, (pa.B.Mx.Y + pa.B.Mn.Y) / 2);
                Vector2 room = Spin(new(ps.X, ps.Y), pa.Rot), item = Spin(size, pa.Rot);
                room = new(MathF.Abs(room.X), MathF.Abs(room.Y)); item = new(MathF.Abs(item.X), MathF.Abs(item.Y));
                var off = Spin(new((pc.U ?? 0) * Math.Max(0, room.X - item.X - 0.04f) / 2, pc.V * Math.Max(0, room.Y - item.Y - 0.04f) / 2), pa.Rot);
                if (item.X > room.X + 0.25f || item.Y > room.Y + 0.05f) { if (!pc.Opt) return null; res.Add(null); continue; }
                at = pm + off - size / 2; z = pa.B.Mx.Z;
            }
            else if (pc.Under != null) at = new((pa.B.Mx.X + pa.B.Mn.X) / 2 - size.X / 2, (pa.B.Mx.Y + pa.B.Mn.Y) / 2 - size.Y / 2);
            else if (pc.An != null)
            {
                // Seite aus Sicht des Nachbarn → Richtung im Gruppen-Raum
                var d = Spin(side switch { "vorn" => new(0, -1), "hinten" => new(0, 1), "links" => new(-1, 0), _ => new Vector2(1, 0) }, pa.Rot);
                Vector2 pm = new((pa.B.Mx.X + pa.B.Mn.X) / 2, (pa.B.Mx.Y + pa.B.Mn.Y) / 2), ph = new((pa.B.Mx.X - pa.B.Mn.X) / 2, (pa.B.Mx.Y - pa.B.Mn.Y) / 2);
                var m = pm + new Vector2(d.X * (ph.X + pc.Gap + size.X / 2), d.Y * (ph.Y + pc.Gap + size.Y / 2));
                var l = Spin(side is "vorn" or "hinten" ? new Vector2(1, 0) : new(0, 1), pa.Rot);
                if (pc.U is { } u) m += new Vector2(l.X * ph.X * u, l.Y * ph.Y * u);
                else if (side is "links" or "rechts") m += l * ((MathF.Abs(l.X) > 0.5f ? ph.X : ph.Y) - (MathF.Abs(l.X) > 0.5f ? size.X : size.Y) / 2);   // Rückseiten bündig
                at = m - size / 2;
            }
            else at = new(-size.X / 2, -size.Y - pc.Off);
            res.Add(new Part
            {
                Name = name, Rot = rot, Real = real, Parent = pi, Opt = pc.Opt, Hang = pc.Hang != null, Rug = pc.Under != null,
                B = new Box(new Vector3(at.X, at.Y, z), new Vector3(at.X + size.X, at.Y + size.Y, z + h)),
                Origin = new Vector3(at.X - lo.X, at.Y - lo.Y, z - mn.Z),
            });
        }
        // Gruppen in der Raummitte drehen sich um ihre eigene Mitte
        if (g.At == "mitte")
        {
            var all = res.Where(p => p != null && !p.Opt).ToList();
            var c = new Vector3((all.Min(p => p.B.Mn.X) + all.Max(p => p.B.Mx.X)) / 2, (all.Min(p => p.B.Mn.Y) + all.Max(p => p.B.Mx.Y)) / 2, 0);
            foreach (var p in res) if (p != null) { p.B.Mn -= c; p.B.Mx -= c; p.Origin -= c; }
        }
        return res;
    }

    // ================================================================== Aufstellen

    class Item { public string Name; public Vector3 Pos; public float Yaw; public Box B; }
    class Spot { public Vector2 O; public int K; public float Score; }

    class Layout
    {
        public List<Box> Boxes = new();            // Möbel und vorhandene Objekte (ohne Teppiche)
        public List<Box> Zones = new();
        public List<Item> Items = new();
        public Dictionary<string, List<(Vector2 at, Vector2 front, float w)>> Where = new();
        public bool[] Reach; public int Reached;
        public float Score; public int Groups;
        public List<string> Missing = new();
    }

    static Box Turned(in Box b, Vector2 o, int k)
    {
        Vector2 a = Spin(new(b.Mn.X, b.Mn.Y), k) + o, c = Spin(new(b.Mx.X, b.Mx.Y), k) + o;
        return new Box(new Vector3(a.X, a.Y, b.Mn.Z), new Vector3(c.X, c.Y, b.Mx.Z));
    }

    /// <summary>Alle Rasterfelder eines Kastens, rundum um „less“ verkleinert.</summary>
    static bool Cells(Space s, in Box b, float less, Func<int, bool> ok)
    {
        float lx = Math.Min(less, (b.Mx.X - b.Mn.X) * 0.4f), ly = Math.Min(less, (b.Mx.Y - b.Mn.Y) * 0.4f);
        var (x0, y0) = s.Of(new(b.Mn.X + lx, b.Mn.Y + ly)); var (x1, y1) = s.Of(new(b.Mx.X - lx, b.Mx.Y - ly));
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) if (!s.In(x, y) || !ok(s.I(x, y))) return false;
        return true;
    }

    static bool Walkable(Space s, int i) => s.Inside[i] && s.Low[i] > Math.Min(1.75f, s.Height - 0.15f);

    /// <summary>Wohin kommt man zu Fuß? 25 cm Abstand zu Wänden und Möbeln.</summary>
    static (bool[] reach, int count, int blocked, bool ok) Walk(Space s, List<Box> boxes, bool[] must)
    {
        int n = s.Nx * s.Ny; var no = new bool[n];
        for (int i = 0; i < n; i++) no[i] = !Walkable(s, i) && !(s.Bar[i] && s.Floor[i]);
        foreach (var b in boxes)
        {
            if (b.Mn.Z > 1.5f || b.Mx.Z < 0.15f) continue;
            var (x0, y0) = s.Of(new(b.Mn.X + 0.03f, b.Mn.Y + 0.03f)); var (x1, y1) = s.Of(new(b.Mx.X - 0.03f, b.Mx.Y - 0.03f));
            for (int y = Math.Max(0, y0); y <= Math.Min(s.Ny - 1, y1); y++) for (int x = Math.Max(0, x0); x <= Math.Min(s.Nx - 1, x1); x++) no[s.I(x, y)] = true;
        }
        var wide = new bool[n]; int blocked = 0;
        for (int y = 0; y < s.Ny; y++)
            for (int x = 0; x < s.Nx; x++)
            {
                bool bad = false;
                for (int dy = -2; dy <= 2 && !bad; dy++) for (int dx = -2; dx <= 2 && !bad; dx++) if (Math.Abs(dx) + Math.Abs(dy) < 4) bad = !s.In(x + dx, y + dy) || no[s.I(x + dx, y + dy)];
                wide[s.I(x, y)] = bad; if (bad) blocked++;
            }
        var reach = new bool[n]; int count = 0; bool ok = true;
        var q = new Queue<int>();
        for (int k = 0; k < s.Seeds.Count; k++)
        {
            // Von jeder Tür und Treppe aus muss man in den Raum kommen
            var (px, py) = s.Of(s.Seeds[k]); int best = -1, bd = int.MaxValue;
            for (int y = py - 7; y <= py + 7; y++) for (int x = px - 7; x <= px + 7; x++) if (s.In(x, y) && !wide[s.I(x, y)]) { int d = (x - px) * (x - px) + (y - py) * (y - py); if (d < bd) { bd = d; best = s.I(x, y); } }
            if (best < 0) { if (must == null || must[k]) ok = false; continue; }
            if (count == 0) { reach[best] = true; q.Enqueue(best); Flood(); }
            else if (!reach[best] && (must == null || must[k])) ok = false;
        }
        if (count == 0 && s.Seeds.Count == 0)
        {
            int c = Array.FindIndex(wide, w => !w);
            if (c >= 0) { reach[c] = true; q.Enqueue(c); Flood(); }
        }
        void Flood()
        {
            while (q.Count > 0)
            {
                int i = q.Dequeue(), x = i % s.Nx, y = i / s.Nx; count++;
                foreach (var (dx, dy) in Four) if (s.In(x + dx, y + dy)) { int j = s.I(x + dx, y + dy); if (!reach[j] && !wide[j]) { reach[j] = true; q.Enqueue(j); } }
            }
        }
        return (reach, count, blocked, ok);
    }

    static bool Reached(Space s, bool[] reach, in Box b, float grow)
    {
        var (x0, y0) = s.Of(new(b.Mn.X - grow, b.Mn.Y - grow)); var (x1, y1) = s.Of(new(b.Mx.X + grow, b.Mx.Y + grow));
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) if (s.In(x, y) && reach[s.I(x, y)]) return true;
        return false;
    }

    /// <summary>Steht dieses Teil frei? (Wände, Türen, Fenster, andere Möbel)</summary>
    static bool Fits(Space s, Layout l, Part p, in Box b, int k)
    {
        var bb = b;
        if (p.Rug) return Cells(s, b, 0.08f, i => s.Inside[i]);
        foreach (var o in l.Boxes) if (bb.Hits(o)) return false;
        foreach (var o in s.Windows) if (bb.Hits(o)) return false;
        if (bb.Mx.Z > s.Height - 0.02f) return false;
        if (p.Hang)
        {
            // Bild oder Fernseher: hinter allen Ecken muss eine gerade Wand sein
            var back = Spin(new(0, 1), k); var along = Spin(new(1, 0), k);
            float half = (MathF.Abs(along.X) > 0.5f ? b.Mx.X - b.Mn.X : b.Mx.Y - b.Mn.Y) / 2 - 0.03f, deep = MathF.Abs(back.X) > 0.5f ? b.Mx.X - b.Mn.X : b.Mx.Y - b.Mn.Y;
            var mid = new Vector2((b.Mn.X + b.Mx.X) / 2, (b.Mn.Y + b.Mx.Y) / 2) - back * 0.1f;
            foreach (var u in new[] { -half, 0, half })
                foreach (var z in new[] { b.Mn.Z + 0.04f, b.Mx.Z - 0.04f })
                {
                    float d = Ray(s, mid + along * u, back, z, 0.6f);
                    if (float.IsInfinity(d) || MathF.Abs(d - 0.1f - deep / 2) > 0.07f) return false;
                }
            return Cells(s, b, 0.12f, i => s.Inside[i] || s.Floor[i]);
        }
        if (p.Parent >= 0 && b.Mn.Z > 0.2f) return Cells(s, b, 0.1f, i => s.Low[i] >= bb.Mx.Z - 0.02f);
        if (!Cells(s, b, 0.1f, i => s.Inside[i] && s.Low[i] >= bb.Mx.Z - 0.02f)) return false;
        if (!Cells(s, b, 0.03f, i => !s.Keep[i])) return false;
        foreach (var z in l.Zones) if (bb.Hits(z)) return false;
        // Das Raster ist grob: mit Strahlen prüfen, dass nichts in einer Wand steckt
        var c = new Vector2((b.Mn.X + b.Mx.X) / 2, (b.Mn.Y + b.Mx.Y) / 2); float hx = (b.Mx.X - b.Mn.X) / 2 - 0.005f, hy = (b.Mx.Y - b.Mn.Y) / 2 - 0.005f, hz = Math.Min(0.5f, b.Mx.Z / 2);
        foreach (var t in new[] { -0.9f, 0f, 0.9f })
        {
            if (!float.IsInfinity(Ray(s, c + new Vector2(0, hy * t), new(1, 0), hz, hx)) || !float.IsInfinity(Ray(s, c + new Vector2(0, hy * t), new(-1, 0), hz, hx))) return false;
            if (!float.IsInfinity(Ray(s, c + new Vector2(hx * t, 0), new(0, 1), hz, hy)) || !float.IsInfinity(Ray(s, c + new Vector2(hx * t, 0), new(0, -1), hz, hy))) return false;
        }
        return true;
    }

    /// <summary>Gruppe an eine Stelle setzen. Liefert die Teile, die dort Platz haben (null = geht nicht).</summary>
    static (List<(Part p, Box b)> parts, List<Box> zones, Box hull)? Try(Space s, Layout l, Group g, List<Part> parts, Vector2 o, int k, float ease)
    {
        var res = new List<(Part, Box)>(); var dead = new HashSet<int>();
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (p == null) { dead.Add(i); continue; }
            if (p.Parent >= 0 && dead.Contains(p.Parent)) { if (!p.Opt) return null; dead.Add(i); continue; }
            var b = Turned(p.B, o, k);
            bool ok = Fits(s, l, p, b, k);
            // Zusatzteile dürfen auch in der eigenen Gruppe nirgends anstoßen
            if (ok && p.Opt && !p.Rug) foreach (var (q, qb) in res) if (!q.Rug && b.Hits(qb, 0.01f) && p.Parent != parts.IndexOf(q)) { ok = false; break; }
            if (!ok) { if (!p.Opt) return null; dead.Add(i); continue; }
            res.Add((p, b));
        }
        var solid = res.Where(x => !x.Item1.Rug).Select(x => x.Item1.B).ToList();
        var all = new Box(new Vector3(solid.Min(b => b.Mn.X), solid.Min(b => b.Mn.Y), 0), new Vector3(solid.Max(b => b.Mx.X), solid.Max(b => b.Mx.Y), 1.5f));
        var zones = new List<Box>();
        foreach (var (side, d0) in g.Free)
        {
            float d = d0 * ease;
            var z = side switch
            {
                "vorn" => new Box(new(all.Mn.X, all.Mn.Y - d, 0.05f), new(all.Mx.X, all.Mn.Y, 1.5f)), "hinten" => new Box(new(all.Mn.X, all.Mx.Y, 0.05f), new(all.Mx.X, all.Mx.Y + d, 1.5f)),
                "links" => new Box(new(all.Mn.X - d, all.Mn.Y, 0.05f), new(all.Mn.X, all.Mx.Y, 1.5f)), _ => new Box(new(all.Mx.X, all.Mn.Y, 0.05f), new(all.Mx.X + d, all.Mx.Y, 1.5f)),
            };
            var w = Turned(z, o, k);
            if (!Cells(s, w, 0.1f, i => s.Inside[i] && s.Low[i] > 1.2f || s.Bar[i])) return null;
            foreach (var b in l.Boxes) if (w.Hits(b)) return null;
            zones.Add(w);
        }
        return (res, zones, Turned(all, o, k));
    }

    static List<Spot> WallSpots(Space s, List<Part> parts)
    {
        var res = new List<Spot>(); var root = parts[0];
        float half = (root.B.Mx.X - root.B.Mn.X) / 2 - 0.04f, mid = (root.B.Mx.X + root.B.Mn.X) / 2;
        float zr = root.Hang ? root.B.Mn.Z + 0.1f : Math.Min(0.5f, Math.Max(0.15f, root.B.Mx.Z * 0.7f));
        for (int k = 0; k < 360; k += 90)
        {
            var back = Spin(new(0, 1), k); var along = Spin(new(1, 0), k); int bx = (int)MathF.Round(back.X), by = (int)MathF.Round(back.Y);
            for (int y = 0; y < s.Ny; y++)
                for (int x = 0; x < s.Nx; x++)
                {
                    if (!s.Inside[s.I(x, y)]) continue;
                    if (s.In(x + bx, y + by) && s.Inside[s.I(x + bx, y + by)]) continue;       // nur die Reihe direkt an der Wand
                    var p = s.At(x, y);
                    float d = Ray(s, p, back, zr, 0.35f);
                    if (float.IsInfinity(d)) continue;
                    var w = p + back * d;
                    bool flat = true;
                    foreach (var u in new[] { -half, half })
                    {
                        float e = Ray(s, w - back * 0.2f + along * u, back, zr, 0.35f);
                        if (float.IsInfinity(e) || MathF.Abs(e - 0.2f) > 0.05f) { flat = false; break; }
                    }
                    if (!flat) continue;
                    // Fast an der Seitenwand: ganz heranrücken
                    var from = w - back * Math.Max(0.15f, -(root.B.Mn.Y + root.B.Mx.Y) / 2);
                    foreach (var sg in new[] { 1f, -1f })
                    {
                        var solid = parts.Where(q => q != null && !q.Opt).ToList();
                        float edge = sg > 0 ? solid.Max(q => q.B.Mx.X) : -solid.Min(q => q.B.Mn.X);
                        float e = Ray(s, from, along * sg, zr, edge + 0.16f) - edge;
                        if (e is > 0.025f and < 0.16f) { w += along * sg * (e - 0.02f); break; }
                    }
                    res.Add(new Spot { O = w - back * (root.Hang ? 0.005f : 0.02f), K = k });
                }
        }
        return res;
    }

    static List<Spot> MiddleSpots(Space s, bool turn)
    {
        var res = new List<Spot>();
        int st = s.Area > 80 ? 3 : 2;
        for (int y = 0; y < s.Ny; y += st) for (int x = 0; x < s.Nx; x += st)
                if (s.Inside[s.I(x, y)]) { res.Add(new Spot { O = s.At(x, y), K = 0 }); res.Add(new Spot { O = s.At(x, y), K = turn ? 90 : 0 }); }
        return res;
    }

    static float Score(Space s, Layout l, string id, Group g, List<Part> parts, Spot p, Random rnd, Vector2 mid)
    {
        float v = (float)rnd.NextDouble() * 1.2f;
        var front = Spin(new(0, -1), p.K); var along = Spin(new(1, 0), p.K);
        var solid = parts.Where(q => q != null && !q.Opt && !q.Rug).ToList();
        float left = -solid.Min(q => q.B.Mn.X), right = solid.Max(q => q.B.Mx.X), depth = -solid.Min(q => q.B.Mn.Y);
        var body = p.O + front * (depth / 2);
        float toDoor = s.Doors.Count == 0 ? 0 : s.Doors.Min(d => Vector2.Distance(d, body));
        if (g.Far) v += Math.Min(6, toDoor) * 0.5f;
        if (g.NearDoor) v -= Math.Min(8, toDoor) * 0.4f;
        if (g.At == "wand")
        {
            // Lücken neben Möbeln vermeiden: dicht an die Seitenwand oder den Nachbarn, oder mit richtigem Abstand
            foreach (var (sg, e) in new[] { (1f, right), (-1f, left) })
            {
                float gap = Math.Min(Ray(s, body, along * sg, 0.4f, e + 0.5f) - e, NextBox(l, body, along * sg) - e);
                if (gap < 0.06f) v += g.Corner ? 1.6f : 0.3f; else if (gap < 0.45f) v -= 0.7f;
            }
            if (g.Open) { float far = Ray(s, body, front, 1f, 7); v += far < 2.4f ? -2 : far > 6 ? 0.3f : 1.5f; }
        }
        else
        {
            v -= Vector2.Distance(p.O, mid) * (g.Row ? 0.12f : 0.5f);
            if (g.Row && l.Where.TryGetValue(id, out var mates))
                foreach (var (at, f, _) in mates)
                {
                    if (MathF.Abs(Vector2.Dot(f, front)) < 0.5f) { v -= 4; continue; }
                    var d = p.O - at; float a1 = MathF.Abs(Vector2.Dot(d, along)), a2 = MathF.Abs(Vector2.Dot(d, front));
                    v += a1 < 0.06f ? 2 : a2 < 0.06f ? 1.6f : 0; v -= Math.Min(a1, a2) * 0.6f + Vector2.Distance(p.O, at) * 0.15f;
                }
            if (g.Row && !l.Where.ContainsKey(id))
            {
                // Lange Reihen in Richtung der längeren Raumseite
                bool wideX = s.Nx > s.Ny, mineX = MathF.Abs(along.X) > 0.5f;
                if (wideX == mineX) v += 1;
            }
        }
        void With(string other, bool face)
        {
            if (other == null) return;
            var hits = l.Where.Where(x => x.Key.StartsWith(other) || x.Key.Contains(other)).SelectMany(x => x.Value).ToList();
            if (hits.Count == 0) return;
            var (at, f, _) = hits.OrderBy(x => l.Where.Where(w => w.Key == id).SelectMany(w => w.Value).Count(w => Vector2.Distance(w.at, x.at) < 5)).First();
            var d = body - at;
            if (!face) { v -= Vector2.Distance(at, body) * 0.6f; return; }
            float ahead = Vector2.Dot(d, f), off = MathF.Abs(d.X * f.Y - d.Y * f.X);
            if (Vector2.Dot(f, front) < -0.9f && ahead > 1) v += 5 - off * 1.6f - MathF.Abs(ahead - 3) * 0.25f; else v -= 1.5f;
        }
        if (g.Spread && l.Where.TryGetValue(id, out var same)) v -= Math.Max(0, 4 - same.Min(q => Vector2.Distance(q.at, body))) * 1.2f;
        With(g.Opposite, true); With(g.Near, false);
        return v;
    }

    static float NextBox(Layout l, Vector2 from, Vector2 dir)
    {
        float best = float.PositiveInfinity;
        foreach (var b in l.Boxes)
        {
            if (b.Mn.Z > 1) continue;
            float d = float.PositiveInfinity;
            if (MathF.Abs(dir.X) > 0.5f) { if (from.Y > b.Mn.Y && from.Y < b.Mx.Y) d = dir.X > 0 ? b.Mn.X - from.X : from.X - b.Mx.X; }
            else if (from.X > b.Mn.X && from.X < b.Mx.X) d = dir.Y > 0 ? b.Mn.Y - from.Y : from.Y - b.Mx.Y;
            if (d > -0.02f && d < best) best = d;
        }
        return best;
    }

    static Layout Arrange(Space s, Preset preset, int level, Random rnd, Props.Catalog gta, bool[] must)
    {
        var book = Data.Value;
        var l = new Layout(); l.Boxes.AddRange(s.Fixed);
        var w0 = Walk(s, l.Boxes, must); l.Reach = w0.reach; l.Reached = w0.count;
        var mid = Vector2.Zero; int cells = 0;
        for (int i = 0; i < s.Inside.Length; i++) if (s.Inside[i] && !s.Keep[i]) { mid += s.At(i % s.Nx, i / s.Nx); cells++; }
        if (cells > 0) mid /= cells;
        float area = s.Area;
        var chosen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        List<string> Known(string kind) => book.Kinds[kind].Where(n => gta.Archetypes.TryGetValue(n, out var a) && a.BbMin != null && (gta.Files.ContainsKey(n + ".ydr") || gta.Files.ContainsKey(n + ".yft"))).ToList();
        string Pick(string kind)
        {
            if (!book.Mixed.Contains(kind) && chosen.TryGetValue(kind, out var c)) return c;
            var k = Known(kind);
            return k.Count == 0 ? null : chosen[kind] = k[rnd.Next(k.Count)];
        }
        string Small(string kind) => Known(kind).OrderBy(n => { var a = gta.Archetypes[n]; return (a.BbMax[0] - a.BbMin[0]) * (a.BbMax[1] - a.BbMin[1]); }).FirstOrDefault();

        var starts = new List<(int from, int n)>();
        bool Put(string id, bool first, int depth = 0)
        {
            var g = book.Groups[id];
            for (int pass = 0; pass < 2; pass++)
            {
                var parts = Build(g, pass == 0 ? Pick : Small, gta);
                if (parts == null || parts[0] == null) continue;
                var spots = g.At == "wand" ? WallSpots(s, parts) : MiddleSpots(s, true);
                foreach (var p in spots) p.Score = Score(s, l, id, g, parts, p, rnd, mid);
                foreach (var ease in first && pass == 1 ? new[] { 1f, 0.65f } : new[] { 1f })
                {
                    int tries = 0;
                    foreach (var p in spots.OrderByDescending(x => x.Score))
                    {
                        if (Try(s, l, g, parts, p.O, p.K, ease) is not { } t) continue;
                        if (++tries > 14) break;
                        var after = l.Boxes.Concat(t.parts.Where(x => !x.p.Rug).Select(x => x.b)).ToList();
                        var w = Walk(s, after, must);
                        int newly = Math.Max(0, w.blocked - w0.blocked);
                        if (!w.ok || l.Reached - w.count > newly * 1.35f + 25) continue;
                        if (t.zones.Count > 0 && !t.zones.Any(z => Reached(s, w.reach, z, 0.15f))) continue;
                        if (l.Zones.Count > 0 && !AllReached(w.reach)) continue;
                        l.Boxes = after; l.Reach = w.reach; l.Reached = w.count; w0 = w;
                        l.Zones.AddRange(t.zones);
                        starts.Add((l.Zones.Count - t.zones.Count, t.zones.Count));
                        l.Zones.Add(t.hull);                       // nichts Fremdes mitten in die Gruppe, z. B. hinter die Theke
                        foreach (var (part, b) in t.parts)
                        {
                            var at = Spin(new(part.Origin.X, part.Origin.Y), p.K) + p.O;
                            l.Items.Add(new Item { Name = part.Name, Pos = new Vector3(at.X, at.Y, part.Origin.Z + (part.Rug ? 0.004f : part.Parent >= 0 && part.Origin.Z > 0.2f ? 0.002f : 0)), Yaw = MathUtil.DegreesToRadians((part.Real + p.K) % 360), B = b });
                        }
                        var root = t.parts[0].b;
                        if (!l.Where.TryGetValue(id, out var list)) l.Where[id] = list = new();
                        list.Add((g.At == "mitte" ? p.O : new((root.Mn.X + root.Mx.X) / 2, (root.Mn.Y + root.Mx.Y) / 2), Spin(new(0, -1), p.K), root.Mx.X - root.Mn.X));
                        l.Groups++; l.Score += (first ? 10 : 3) - depth * 2 + Math.Clamp(p.Score, -3, 6) * 0.25f;
                        return true;
                    }
                }
            }
            foreach (var o in g.Or) if (Put(o, first, depth + 1)) return true;
            return false;
        }
        // Auch die schon stehenden Gruppen müssen erreichbar bleiben
        bool AllReached(bool[] reach) => starts.Where(x => x.n > 0).All(x => Enumerable.Range(x.from, x.n).Any(i => Reached(s, reach, l.Zones[i], 0.15f)));

        foreach (var stage in Enumerable.Range(1, level))
            foreach (var e in preset.Groups.Where(e => e.Level == stage))
            {
                var id = e.G;
                if (area < e.From) { if (e.Else == null) continue; id = e.Else; }
                int n = e.Per > 0 ? Math.Clamp((int)(area / e.Per), 1, e.Max) : 1;
                for (int i = 0; i < n; i++)
                    if (!Put(id, stage == 1 && i == 0)) { if (stage == 1 && i == 0) { l.Missing.Add(id); l.Score -= 5; } break; }
            }
        return l;
    }

    // ================================================================== Befehle

    /// <summary>Räume, die man einrichten kann, und alle Vorlagen.</summary>
    public static object Info(string sessionDir, string key)
    {
        var presets = Data.Value.Presets.Select(p => new { id = p.Id, name = p.Name, icon = p.Icon }).ToList();
        if (string.IsNullOrEmpty(key)) return new { presets, rooms = Array.Empty<object>() };
        var (_, m, _) = Mlo.Find(sessionDir, key);
        var rooms = new List<object>();
        for (int i = 0; i < (m.rooms?.Length ?? 0); i++)
        {
            var r = m.rooms[i];
            if (m.rooms.Length > 1 && (i == 0 || (r.RoomName ?? "").Equals("limbo", StringComparison.OrdinalIgnoreCase))) continue;
            var s = r.BBMax - r.BBMin;
            rooms.Add(new { index = i, name = r.RoomName, width = MathF.Abs(s.X), depth = MathF.Abs(s.Y), pieces = (r.AttachedObjects ?? Array.Empty<uint>()).Count(o => o < (m.entities?.Length ?? 0) && IsOurs(m.entities[o]._Data.guid)) });
        }
        return new { presets, rooms };
    }

    /// <summary>Raum einrichten. Eine frühere Einrichtung des Tools in diesem Raum wird ersetzt, eigene Objekte bleiben. preset leer = nur ausräumen.</summary>
    public static object Run(string sessionDir, string key, int room, string presetId, int level, int seed, string propsCache, string backupDir)
        => Place(sessionDir, key, room, presetId, level, seed, propsCache, backupDir).result;

    internal static (int added, object result) Place(string sessionDir, string key, int room, string presetId, int level, int seed, string propsCache, string backupDir)
    {
        var (y, m, file) = Mlo.Find(sessionDir, key);
        if (m.rooms == null || room < 0 || room >= m.rooms.Length) throw new UserError("Diesen Raum gibt es im Interior nicht.");
        var old = (m.rooms[room].AttachedObjects ?? Array.Empty<uint>()).Where(o => o < m.entities.Length && IsOurs(m.entities[o]._Data.guid)).Select(o => (int)o).Distinct().OrderByDescending(o => o).ToList();
        Layout best = null; Space s = null; Preset preset = null;
        if (!string.IsNullOrEmpty(presetId))
        {
            preset = Data.Value.Presets.FirstOrDefault(p => p.Id == presetId) ?? throw new UserError("Diese Einrichtung gibt es nicht.");
            var gta = Props.Load(propsCache) ?? throw new UserError("Der GTA-Objektkatalog fehlt. Bitte zuerst „Objekt einfügen“ öffnen und die GTA-Objekte einlesen.");
            Program.Progress("Raum wird vermessen …");
            s = Read(sessionDir, m, room, gta);
            // Türen, die schon im leeren Raum nicht zusammenhängen, dürfen das auch später nicht verlangen
            var must = new bool[s.Seeds.Count];
            for (int i = 0; i < must.Length; i++)
            {
                must[i] = true;
                var one = Walk(s, s.Fixed, must.Select((x, j) => j <= i && x).ToArray());
                if (!one.ok) must[i] = false;
            }
            level = Math.Clamp(level, 1, 3);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int a = 0; a < 10 && (a < 2 || clock.ElapsedMilliseconds < 6000); a++)
            {
                Program.Progress("Möbel werden aufgestellt …");
                var l = Arrange(s, preset, level, new Random(unchecked(seed * 7919 + a * 104729)), gta, must);
                if (best == null || l.Score > best.Score) best = l;
            }
            if (best.Items.Count == 0) throw new UserError("In diesem Raum ist kein Platz für diese Einrichtung. Bitte eine andere wählen oder Objekte entfernen.");
        }
        foreach (var o in old) Mlo.RemoveEntity(m, o);
        var added = new List<object>();
        if (best != null)
        {
            var used = m.entities.Select(e => e._Data.guid).ToHashSet();
            uint next = GuidBase + 1;
            var back = Matrix.RotationZ(s.Angle);
            foreach (var it in best.Items)
            {
                while (used.Contains(next)) next++;
                var pos = Vector3.TransformCoordinate(it.Pos, back); pos.Z += s.Z0;
                var size = it.B.Mx - it.B.Mn; float big = Math.Max(size.X, Math.Max(size.Y, size.Z));
                JenkIndex.Ensure(it.Name);
                var d = new CEntityDef
                {
                    archetypeName = JenkHash.GenHash(it.Name), guid = next++, flags = 1572865 | 32, position = pos,
                    rotation = Quaternion.Normalize(Quaternion.Invert(Quaternion.RotationAxis(Vector3.UnitZ, it.Yaw + s.Angle))).ToVector4(),
                    scaleXY = 1, scaleZ = 1, parentIndex = -1, lodDist = big < 0.6f ? 40 : big < 1.3f ? 60 : 100,
                    lodLevel = rage__eLodType.LODTYPES_DEPTH_ORPHANHD, priorityLevel = rage__ePriorityLevel.PRI_REQUIRED, ambientOcclusionMultiplier = 255, artificialAmbientOcclusion = 255,
                };
                var ent = new YmapEntityDef(null, 0, ref d);
                if (!m.AddEntity(ent, room)) throw new UserError("Ein Möbelstück konnte nicht eingefügt werden.");
                added.Add(new { name = it.Name, position = new[] { pos.X, pos.Y, pos.Z } });
            }
        }
        if (old.Count > 0 || added.Count > 0) Mlo.SaveYtyp(y, file, backupDir);
        return (added.Count, new { removed = old.Count, added = added.Count, groups = best?.Groups ?? 0, area = s?.Area ?? 0, missing = best?.Missing ?? new(), items = added, warnings = s?.Warnings ?? new() });
    }
}
