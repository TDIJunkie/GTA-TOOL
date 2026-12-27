using System.Text.RegularExpressions;
using CodeWalker;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Objekte der GTA-Karte begehbar machen (Wohnwagen, Container, Hütten):
/// – Umgebung einlesen, aufgemalte Türen und Fenster finden, den Innenraum einmessen (diese Datei)
/// – Öffnungen in Modelle und Kollisionen schneiden (WalkInCut.cs)
/// – Innenraum, Tür, Raum, Portal, Licht und Kollision bauen, Karten-Dateien anpassen (WalkInBuild.cs)
///
/// Gerechnet wird im „Tür-Raum“: Ursprung = Türmitte unten auf der Außenhaut, x = entlang der Wand, y = nach innen, z = oben.
/// </summary>
public static partial class WalkIn
{
    // ================================================================== Kandidaten auf der Karte

    static readonly Regex Caravan = new(@"trailer|trailr|caravan|camper|motorhome|_tlr(tmp)?_|trlr|des_meth_grp", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Hut = new(@"portacabin|_cabin_|cabine_01|shed(?!_o|_d)|shack", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Box = new(@"container_", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // Einzelteile, Anhänger ohne Aufbau und Dinge, die schon innen sind
    static readonly Regex NotWhole = new(@"cloth|_dets?$|_details?|_o$|_rls?\d*$|_\d?rl$|_fnc|_sign|_strs|stairs|_rail|rails$|lod|decal|_dec$|truk|tank|heli|boat|air_|porch|frame|reflect|refs|retainer|monitor|ovrly|tarp|cover|bits|_ld_d|hole|props|_int$|trailerint|tractor|crashed|fizz|filler|fade|cabinet|^prop_trailer01|^prop_snow_trailer|tentrailer|_rack|_\d+o$|shacks_d", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static string KindOf(string name) => Caravan.IsMatch(name) ? "wohnwagen" : Box.IsMatch(name) ? "container" : Hut.IsMatch(name) ? "huette" : "haus";

    internal static World.Spot SpotOf(Props.Catalog catalog, YmapEntityDef e)
    {
        var name = Props.NameOf(e._CEntityDef.archetypeName.Hash);
        if (name == null) return null;
        bool house = Houses.ContainsKey(name);
        if (!house && NotWhole.IsMatch(name)) return null;
        string kind = KindOf(name);
        if (kind == "haus" && !house || !catalog.Archetypes.TryGetValue(name, out var a) || a.BbMin == null) return null;
        Vector3 mn = new(a.BbMin), mx = new(a.BbMax), s = mx - mn;
        if (!house && (s.Z < 2f || s.Z > 8 || Math.Min(s.X, s.Y) < 2f || Math.Max(s.X, s.Y) < 3.2f || Math.Max(s.X, s.Y) > 26)) return null;
        var p = Vector3.Transform((mn + mx) * 0.5f, e.Orientation) + e.Position;
        if (house && Houses[name][0] is { Length: > 8 } best && best[8] >= 3) kind = "hochhaus";      // so viele Etagen passen hinein
        return new World.Spot { N = name.ToLowerInvariant(), K = kind, P = new[] { MathF.Round(p.X, 1), MathF.Round(p.Y, 1), MathF.Round(p.Z, 1) } };
    }

    /// <summary>Alle bekannten Stellen für die Karte.</summary>
    public static object Spots(string cacheFile)
    {
        var i = World.LoadIndex(cacheFile) ?? throw new UserError("Die GTA-Welt wurde noch nicht eingelesen.");
        return new { spots = i.Spots.Select(s => new { name = s.N, kind = s.K, pos = s.P }).ToList() };
    }

    // ================================================================== Umgebung

    /// <summary>Wo GTA, der Objektkatalog und die Zwischenspeicher liegen.</summary>
    public class Ctx
    {
        public string Gta, World, Props, PropsDir;
    }

    class Tri { public Vector3 A, B, C, N, Mn, Mx; public string Tex; public bool Decal; public Ent E; }

    class Model
    {
        public string File;
        public List<Tri> Tris = new();      // im Modellraum
        public Bounds Bound;
        bool? building;
        /// <summary>Gebäude statt Gelände: ein großer Teil der Flächen steht senkrecht.</summary>
        public bool Building => building ??= Upright() > 0.3f;
        float Upright()
        {
            float all = 0, up = 0;
            foreach (var t in Tris) { if (t.Decal) continue; float a = Vector3.Cross(t.B - t.A, t.C - t.A).Length(); all += a; if (Math.Abs(t.N.Z) < 0.2f) up += a; }
            return all > 0 ? up / all : 0;
        }
    }

    /// <summary>Ein Objekt der Karte. Steht es in mehreren YMAPs (Story/Online), gibt es je YMAP einen Eintrag in Maps.</summary>
    class Ent
    {
        public string Name;
        public CEntityDef D;
        public MetaWrapper[] Ext;
        public Matrix W;
        public BoundingBox Box;
        public Model M;
        public List<World.YmapRef> Maps = new();
        float Wide => Math.Max(Box.Maximum.X - Box.Minimum.X, Box.Maximum.Y - Box.Minimum.Y);
        public bool Big => Wide > 40 && !(Wide < (Box.Maximum.Z - Box.Minimum.Z > 25 ? 130 : 90) && M is { Building: true } && !Terrain.IsMatch(Name));   // Gelände, Straßen
        public string Key => $"{D.archetypeName.Hash:X8}|{D.position.X:0.00}|{D.position.Y:0.00}|{D.position.Z:0.00}";
    }

    static readonly Regex Terrain = new(@"land|terrain|ground|gr[ou]*nd|_gnd|_grd|road|rock|_rks|sea|coast|hill|cliff", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Plants = new(@"weed|grass|bush|tree|plant|_fur|glue|cactus|_veg|flower|wires?\d*$|_tele?_|_elec_|rain_proxy", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Dictionary<string, Model> Models = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Objekte rund um einen Punkt. up: so weit nach oben (0 = wie zur Seite) – für Hochhäuser aus mehreren Teilen.</summary>
    static List<Ent> Near(Ctx c, Vector3 at, float radius, float up = 0, float down = 0)
    {
        var catalog = Props.Load(c.Props) ?? throw new UserError("Der Katalog der GTA-Objekte wurde noch nicht eingelesen.");
        var res = new Dictionary<string, Ent>();
        foreach (var (r, ym) in World.MapsAt(c.Gta, c.World, at.X, at.Y, 130))
            foreach (var e in ym.AllEntities ?? Array.Empty<YmapEntityDef>())
            {
                if (e.IsMlo || !World.IsHd(e._CEntityDef)) continue;
                var name = Props.NameOf(e._CEntityDef.archetypeName.Hash);
                if (name == null || Plants.IsMatch(name) || !catalog.Archetypes.TryGetValue(name, out var a) || a.BbMin == null) continue;
                var w = Matrix.Scaling(e.Scale) * Matrix.RotationQuaternion(e.Orientation) * Matrix.Translation(e.Position);
                var box = new BoundingBox(new Vector3(a.BbMin), new Vector3(a.BbMax)).Transform(w);
                if (at.X + radius < box.Minimum.X || at.X - radius > box.Maximum.X || at.Y + radius < box.Minimum.Y || at.Y - radius > box.Maximum.Y
                    || at.Z + Math.Max(radius, up) < box.Minimum.Z || at.Z - Math.Max(radius, down) > box.Maximum.Z) continue;
                var x = new Ent { Name = name.ToLowerInvariant(), D = e._CEntityDef, Ext = e.Extensions, W = w, Box = box };
                if (res.TryGetValue(x.Key, out var have)) { if (!have.Maps.Any(m => m.P == r.P)) have.Maps.Add(r); continue; }
                x.Maps.Add(r);
                res[x.Key] = x;
            }
        foreach (var e in res.Values) e.M = Load(c, e.Name);
        return res.Values.Where(e => e.M != null).ToList();
    }

    /// <summary>Modell eines GTA-Objekts als einzelne .ydr (aus .ydd geholt, aus .yft umgewandelt).</summary>
    static string Single(Ctx c, string name)
    {
        var dir = Path.Combine(c.PropsDir, Session.SafeName(name));
        var (model, _) = Props.Extract(c.Gta, c.Props, name, dir, textures: false);
        if (model == null || model.EndsWith(".ydr", StringComparison.OrdinalIgnoreCase)) return model;
        var target = Path.Combine(dir, "einzeln_" + name + ".ydr");
        if (File.Exists(target)) return target;
        if (model.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase)) return Props.SingleModel(model, name, "einzeln_" + name, dir);
        var tmp = Textures.TempDir();
        try
        {
            var d = ShaderUpgrade.LoadDoc(model, Path.Combine(tmp, "yft"));
            var drawable = d.X.Root?.Element("Drawable");
            if (drawable == null) return null;
            var y = XmlYdr.GetYdr(drawable.ToString(), d.Dir);
            try { y.Drawable.Bound = Mlo.LoadBounds(model); } catch (UserError) { }
            File.WriteAllBytes(target, y.Save());
            return target;
        }
        finally { Textures.TryDelete(tmp); }
    }

    static Model Load(Ctx c, string name)
    {
        if (Models.TryGetValue(name, out var m)) return m;
        try
        {
            var file = Single(c, name);
            if (file != null)
            {
                var y = new YdrFile(); y.Load(File.ReadAllBytes(file));
                m = new Model { File = file, Bound = y.Drawable?.Bound };
                foreach (var dm in y.Drawable?.DrawableModels?.High ?? Array.Empty<DrawableModel>())
                    foreach (var g in dm?.Geometries ?? Array.Empty<DrawableGeometry>())
                    {
                        var vd = g.VertexData; var ib = g.IndexBuffer?.Indices;
                        if (vd?.Info == null || ib == null) continue;
                        var tex = DiffuseOf(g.Shader);
                        bool decal = g.Shader != null && (g.Shader.RenderBucket == 2 || LiveEdit.IsOverlayShader(ShaderUpgrade.NameOf(g.Shader.Name.Hash)));
                        var p = new Vector3[vd.VertexCount];
                        for (int i = 0; i < p.Length; i++) p[i] = vd.GetVector3(i, 0);
                        for (int t = 0; t + 2 < ib.Length; t += 3)
                        {
                            if (ib[t] >= p.Length || ib[t + 1] >= p.Length || ib[t + 2] >= p.Length) continue;
                            Vector3 a = p[ib[t]], b = p[ib[t + 1]], d = p[ib[t + 2]], n = Vector3.Cross(b - a, d - a);
                            if (n.LengthSquared() < 1e-14f) continue;
                            n.Normalize();
                            m.Tris.Add(new Tri { A = a, B = b, C = d, N = n, Tex = tex, Decal = decal });
                        }
                    }
            }
        }
        catch (Exception ex) { Program.Log($"Begehbar {name}: {ex.Message}"); m = null; }
        return Models[name] = m;
    }

    static string DiffuseOf(ShaderFX s)
    {
        var ps = s?.ParametersList;
        for (int i = 0; i < (ps?.Hashes?.Length ?? 0); i++)
            if ((uint)ps.Hashes[i] == ShaderUpgrade.Diffuse && ps.Parameters[i].Data is TextureBase t) return t.Name ?? "";
        return "";
    }

    // ================================================================== Tür-Raum und Strahlen

    /// <summary>Tür-Raum → Welt. pos = Mitte unten auf der Außenhaut, dir = nach außen (waagerecht).</summary>
    static Matrix Frame(Vector3 pos, Vector3 dir)
    {
        var y = Vector3.Normalize(new Vector3(-dir.X, -dir.Y, 0));
        var x = Vector3.Cross(y, Vector3.UnitZ);
        return new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, 0, 0, 1, 0, pos.X, pos.Y, pos.Z, 1);
    }

    static float HeadingOf(Matrix frame)
    {
        float h = MathF.Atan2(-frame.M21, frame.M22) * 180 / MathF.PI;
        return h < 0 ? h + 360 : h;
    }

    static List<Tri> Soup(IEnumerable<Ent> ents, Matrix toLocal, float reach, bool decals = false, float up = 0)
    {
        up = Math.Max(up, reach);
        var res = new Tris { Size = Math.Max(1, reach / 30) };
        foreach (var e in ents)
        {
            var m = e.W * toLocal;
            // Liegt das ganze Objekt außer Reichweite, die Flächen gar nicht erst umrechnen
            var far = e.Box.Transform(toLocal);
            if (far.Minimum.X > reach || far.Minimum.Y > reach || far.Minimum.Z > up || far.Maximum.X < -reach || far.Maximum.Y < -reach || far.Maximum.Z < -reach) continue;
            foreach (var t in e.M.Tris)
            {
                if (t.Decal && !decals) continue;
                Vector3 a = Vector3.TransformCoordinate(t.A, m), b = Vector3.TransformCoordinate(t.B, m), c = Vector3.TransformCoordinate(t.C, m);
                var mn = Vector3.Min(a, Vector3.Min(b, c)); var mx = Vector3.Max(a, Vector3.Max(b, c));
                if (mn.X > reach || mn.Y > reach || mn.Z > up || mx.X < -reach || mx.Y < -reach || mx.Z < -reach) continue;
                var n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared() < 1e-14f) continue;
                n.Normalize();
                res.Add(new Tri { A = a, B = b, C = c, N = n, Mn = mn, Mx = mx, Tex = t.Tex, Decal = t.Decal, E = e });
            }
        }
        return res;
    }

    /// <summary>
    /// Flächen mit einem Raster von oben (1 m, bei großer Reichweite gröber): Ein Strahl sieht nur die Flächen in seinen Feldern an statt alle.
    /// Die Reihenfolge bleibt wie in der Liste, das Ergebnis ist also dasselbe wie beim Durchgehen aller Flächen.
    /// </summary>
    class Tris : List<Tri>
    {
        const int N = 64;
        List<int>[] cells; int built = -1, stamp; int[] seen;
        readonly List<int> found = new(); readonly List<Tri> res = new();
        public float Size = 1;
        public Tris() { }
        public Tris(IEnumerable<Tri> list) : base(list) { }

        int Cell(float v) => Math.Clamp((int)MathF.Floor(v / Size) + N / 2, 0, N - 1);

        public List<Tri> Near(Vector3 a, Vector3 b)
        {
            if (Count < 200) return this;
            if (built != Count)
            {
                cells = new List<int>[N * N]; seen = new int[Count]; stamp = 0; built = Count;
                for (int i = 0; i < Count; i++)
                    for (int x = Cell(this[i].Mn.X - 0.001f), x1 = Cell(this[i].Mx.X + 0.001f); x <= x1; x++)
                        for (int y = Cell(this[i].Mn.Y - 0.001f), y1 = Cell(this[i].Mx.Y + 0.001f); y <= y1; y++) (cells[x * N + y] ??= new()).Add(i);
            }
            stamp++; found.Clear(); res.Clear();
            for (int x = Cell(Math.Min(a.X, b.X)), x1 = Cell(Math.Max(a.X, b.X)); x <= x1; x++)
                for (int y = Cell(Math.Min(a.Y, b.Y)), y1 = Cell(Math.Max(a.Y, b.Y)); y <= y1; y++)
                    if (cells[x * N + y] is { } cell)
                        foreach (var i in cell) if (seen[i] != stamp) { seen[i] = stamp; if (Reach(this[i], a, b)) found.Add(i); }
            found.Sort();
            foreach (var i in found) res.Add(this[i]);
            return res;
        }
    }

    static List<Tri> Candidates(List<Tri> soup, Vector3 a, Vector3 b) => soup is Tris t ? t.Near(a, b) : soup;

    enum Facing { Any, Against, Along }   // Against: von vorne auf die Fläche · Along: von hinten (aus dem Inneren heraus)

    /// <summary>Kann der Strahl o + d·[0…max] das Dreieck überhaupt treffen?</summary>
    static bool Reach(Tri t, Vector3 o, Vector3 e)
    {
        const float m = 1e-4f;
        return Math.Max(o.X, e.X) >= t.Mn.X - m && Math.Min(o.X, e.X) <= t.Mx.X + m && Math.Max(o.Y, e.Y) >= t.Mn.Y - m && Math.Min(o.Y, e.Y) <= t.Mx.Y + m && Math.Max(o.Z, e.Z) >= t.Mn.Z - m && Math.Min(o.Z, e.Z) <= t.Mx.Z + m;
    }

    static float Cast(List<Tri> soup, Vector3 o, Vector3 d, float max, Facing f, out Tri hit, float min = 0.001f)
    {
        float best = max; hit = null;
        var end = o + d * max;
        foreach (var t in Candidates(soup, o, end))
        {
            if (!Reach(t, o, end)) continue;
            float nd = Vector3.Dot(t.N, d);
            if (f == Facing.Against ? nd > -0.05f : f == Facing.Along ? nd < 0.05f : Math.Abs(nd) < 1e-5f) continue;
            float k = Vector3.Dot(t.A - o, t.N) / nd;
            if (k < min || k >= best) continue;
            var p = o + d * k;
            if (Vector3.Dot(Vector3.Cross(t.B - t.A, p - t.A), t.N) < -1e-6f || Vector3.Dot(Vector3.Cross(t.C - t.B, p - t.B), t.N) < -1e-6f
                || Vector3.Dot(Vector3.Cross(t.A - t.C, p - t.C), t.N) < -1e-6f) continue;
            best = k; hit = t;
        }
        return hit != null ? best : float.PositiveInfinity;
    }

    /// <summary>
    /// Abstand vom Inneren bis zur Außenhaut, auf zwei Arten:
    /// open – erste Fläche, durch die der Strahl hinausgeht und hinter der kein Dach mehr ist. Einbauten und Innenwände stören nicht,
    ///        unter einem Vordach läuft der Strahl aber bis zu dessen Ende weiter.
    /// thin – erste Fläche, durch die er hinausgeht, ohne vorher in einen Körper hineinzugehen: die Außenhaut eines Wagens, der nur aus
    ///        der Hülle besteht (auch unter einem Vordach oder einer Brücke).
    /// </summary>
    static (float open, float thin) Leave(List<Tri> soup, Vector3 o, Vector3 d, float max)
    {
        var hits = new List<(float k, bool enter)>();
        var end = o + d * max;
        foreach (var t in Candidates(soup, o, end))
        {
            if (!Reach(t, o, end)) continue;
            float nd = Vector3.Dot(t.N, d);
            if (Math.Abs(nd) < 0.02f) continue;
            float k = Vector3.Dot(t.A - o, t.N) / nd;
            if (k < 0.02f || k >= max) continue;
            var p = o + d * k;
            if (Vector3.Dot(Vector3.Cross(t.B - t.A, p - t.A), t.N) < -1e-6f || Vector3.Dot(Vector3.Cross(t.C - t.B, p - t.B), t.N) < -1e-6f
                || Vector3.Dot(Vector3.Cross(t.A - t.C, p - t.C), t.N) < -1e-6f) continue;
            // Kanten zwischen zwei Dreiecken nicht doppelt zählen
            if (hits.Any(h => h.enter == nd < 0 && Math.Abs(h.k - k) < 1e-4f)) continue;
            hits.Add((k, nd < 0));
        }
        int depth = 0; float open = float.PositiveInfinity, thin = float.PositiveInfinity;
        foreach (var (k, enter) in hits.OrderBy(h => h.k - (h.enter ? 0.002f : 0)))
        {
            if (enter) { depth++; continue; }
            if (depth > 0) depth--; else if (!float.IsFinite(thin)) thin = k;
            if (!Covered(soup, o + d * (k + 0.12f))) { open = k; break; }
        }
        return (open, thin);
    }

    /// <summary>Wandabstand aus vielen Strahlen. share: so viel Prozent dürfen näher liegen (Wölbungen, Radkästen).</summary>
    static float Limit(List<(float open, float thin)> rays, float share)
    {
        var thin = rays.Select(r => r.thin).Where(float.IsFinite).OrderBy(v => v).ToList();
        var open = rays.Select(r => r.open).Where(float.IsFinite).OrderBy(v => v).ToList();
        if (thin.Count > rays.Count * 0.7f)
        {
            float mid = thin[thin.Count / 2];
            bool steady = thin.Count(v => Math.Abs(v - mid) < 0.3f) > thin.Count * 0.6f;
            if (steady && (open.Count < rays.Count / 2 || open[open.Count / 2] > mid + 0.3f)) return Pick(thin, share);
        }
        return open.Count > rays.Count / 4 ? Pick(open, share) : Pick(thin, share);
    }

    static bool Covered(List<Tri> soup, Vector3 p) => float.IsFinite(Cast(soup, p, Vector3.UnitZ, 5, Facing.Any, out _));

    static float Pick(List<float> v, float share)
    {
        var s = v.Where(float.IsFinite).OrderBy(x => x).ToList();
        return s.Count == 0 ? float.PositiveInfinity : s[Math.Clamp((int)(s.Count * share), 0, s.Count - 1)];
    }

    static IEnumerable<float> Steps(float a, float b, float step)
    {
        if (b <= a) { yield return (a + b) / 2; yield break; }
        int n = Math.Max(1, (int)MathF.Ceiling((b - a) / step));
        for (int i = 0; i <= n; i++) yield return a + (b - a) * i / n;
    }

    // ================================================================== Türen und Fenster finden

    public class Opening
    {
        public float[] Pos { get; set; }     // Mitte unten, Welt
        public float[] Dir { get; set; }     // nach außen (waagerecht)
        public float W { get; set; }
        public float H { get; set; }
        public bool Open { get; set; }       // hier ist schon ein offener Eingang
        public bool Auto { get; set; }       // freie Wand, vom Tool ausgesucht
        public bool Double { get; set; }     // zwei Flügel, die in der Mitte zusammenstoßen
        internal bool Checked;               // von DoorSpots vermessen
        internal string Tex;                 // Textur der gefundenen Fläche
        internal Vector3 P => new(Pos);
        internal Vector3 D => Vector3.Normalize(new Vector3(Dir[0], Dir[1], 0));
    }

    static readonly Regex DoorTex = new(@"door|_dr\d*(_|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex WindowTex = new(@"window|windw|_win\d*(_|$)|glass|_wind\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Zusammenhängende, senkrechte Flächen mit passender Textur (aufgemalte Türen oder Fenster).</summary>
    static List<(Opening o, float area)> Painted(IEnumerable<Ent> ents, Regex tex, float w0, float w1, float h0, float h1)
    {
        var res = new List<(Opening o, float area)>();
        foreach (var e in ents)
            foreach (var g in e.M.Tris.Where(t => t.Tex != null && tex.IsMatch(t.Tex)).GroupBy(t => t.Tex))
            {
                var tris = g.Select(t => new Tri { A = Vector3.TransformCoordinate(t.A, e.W), B = Vector3.TransformCoordinate(t.B, e.W), C = Vector3.TransformCoordinate(t.C, e.W) }).ToList();
                foreach (var t in tris) { t.N = Vector3.Cross(t.B - t.A, t.C - t.A) * 0.5f; }
                tris = tris.Where(t => t.N.Length() > 1e-6f && Math.Abs(t.N.Z) / t.N.Length() < 0.45f).ToList();
                // Teile, die sich Punkte teilen, gehören zusammen
                var parent = Enumerable.Range(0, tris.Count).ToArray();
                int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
                var at = new Dictionary<(int, int, int, int), int>();
                for (int i = 0; i < tris.Count; i++)
                {
                    int side = (int)MathF.Round(MathF.Atan2(tris[i].N.Y, tris[i].N.X) / 0.6f);
                    foreach (var p in new[] { tris[i].A, tris[i].B, tris[i].C })
                    {
                        var k = ((int)MathF.Round(p.X * 40), (int)MathF.Round(p.Y * 40), (int)MathF.Round(p.Z * 40), side);
                        if (at.TryGetValue(k, out var j)) parent[Root(i)] = Root(j); else at[k] = i;
                    }
                }
                foreach (var part in Enumerable.Range(0, tris.Count).GroupBy(Root))
                {
                    var n = Vector3.Zero; float area = 0;
                    foreach (var i in part) { n += tris[i].N; area += tris[i].N.Length(); }
                    n.Z = 0;
                    if (n.Length() < area * 0.5f) continue;   // rundum verteilt, keine Wand
                    n.Normalize();
                    var x = Vector3.Cross(-n, Vector3.UnitZ);
                    float u0 = float.MaxValue, u1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue, v1 = float.MinValue;
                    foreach (var i in part)
                        foreach (var p in new[] { tris[i].A, tris[i].B, tris[i].C })
                        {
                            float u = Vector3.Dot(p, x);
                            u0 = Math.Min(u0, u); u1 = Math.Max(u1, u); z0 = Math.Min(z0, p.Z); z1 = Math.Max(z1, p.Z); v1 = Math.Max(v1, Vector3.Dot(p, n));
                        }
                    float w = u1 - u0, h = z1 - z0;
                    if (w < w0 || w > w1 || h < h0 || h > h1 || area < w * h * 0.45f) continue;
                    var mid = x * ((u0 + u1) / 2) + n * v1; mid.Z = z0;
                    if (res.Any(r => (r.o.P - mid).Length() < 0.35f)) continue;
                    res.Add((new Opening { Pos = new[] { mid.X, mid.Y, mid.Z }, Dir = new[] { n.X, n.Y, 0 }, W = w, H = h, Tex = g.Key }, area));
                }
            }
        return res;
    }

    /// <summary>
    /// Sprossenfenster bestehen aus vielen kleinen Scheiben. Scheiben, die in derselben Ebene direkt nebeneinander oder übereinander
    /// liegen, werden zu einem Fenster – sonst ginge nur jede zweite auf.
    /// </summary>
    static List<Opening> Panes(List<Opening> all)
    {
        const float Bar = 0.16f, MaxW = 3.2f, MaxH = 2.2f;
        var res = all.Where(o => o.W >= 0.9f && o.H >= 0.6f).ToList();
        var small = all.Where(o => o.W < 0.9f || o.H < 0.6f).Select(o => (o, area: o.W * o.H)).ToList();
        for (bool again = true; again;)
        {
            again = false;
            for (int i = 0; i < small.Count; i++)
                for (int j = small.Count - 1; j > i; j--)
                {
                    var (a, b) = (small[i].o, small[j].o);
                    var gap = b.P - a.P;
                    if (Vector3.Dot(a.D, b.D) < 0.995f || Math.Abs(Vector3.Dot(gap, a.D)) > 0.08f) continue;
                    var x = Vector3.Cross(-a.D, Vector3.UnitZ);
                    float at = Vector3.Dot(gap, x), side = Math.Abs(at) - (a.W + b.W) / 2, up = Math.Max(gap.Z - a.H, -gap.Z - b.H);
                    // nebeneinander auf gleicher Höhe oder übereinander an gleicher Stelle
                    if (!(side <= Bar && up < -0.6f * Math.Min(a.H, b.H)) && !(up <= Bar && side < -0.6f * Math.Min(a.W, b.W))) continue;
                    float u0 = Math.Min(-a.W / 2, at - b.W / 2), u1 = Math.Max(a.W / 2, at + b.W / 2), z0 = Math.Min(0, gap.Z), z1 = Math.Max(a.H, gap.Z + b.H);
                    float area = small[i].area + small[j].area;
                    if (u1 - u0 > MaxW || z1 - z0 > MaxH || area < (u1 - u0) * (z1 - z0) * 0.6f) continue;
                    var mid = a.P + x * ((u0 + u1) / 2) + Vector3.UnitZ * z0;
                    small[i] = (new Opening { Pos = new[] { mid.X, mid.Y, mid.Z }, Dir = a.Dir, W = u1 - u0, H = z1 - z0, Tex = a.Tex }, area);
                    small.RemoveAt(j); again = true;
                }
        }
        res.AddRange(small.Select(s => s.o));
        return res;
    }

    static object View(Opening o) => new { pos = o.Pos, dir = o.Dir, w = MathF.Round(o.W, 2), h = MathF.Round(o.H, 2), open = o.Open, auto = o.Auto, @double = o.Double };

    /// <summary>
    /// Ein Objekt wurde gewählt: aufgemalte Türen und Fenster suchen. Mit Klickpunkt und Flächenrichtung (dir) wird die Tür
    /// genau dort vorgeschlagen – auf einer gefundenen Tür rastet sie ein.
    /// </summary>
    /// <summary>Modellierte Türen, die nicht an der Textur zu erkennen sind (Modellraum: Mitte unten, Richtung nach außen).</summary>
    static readonly Dictionary<string, (Vector3 pos, Vector3 dir, float w, float h, bool open)[]> KnownDoors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["prop_portacabin01"] = new[] { (new Vector3(-1.105f, -1.75f, 0.44f), new Vector3(0, -1, 0), 1.25f, 2.26f, false) },
        ["prop_trailer_01_new"] = new[] { (new Vector3(1.72f, -1.5f, -1.17f), new Vector3(0, -1, 0), 0.92f, 2.12f, true) },
    };

    static IEnumerable<Opening> Known(Ent e)
    {
        foreach (var d in Houses.GetValueOrDefault(e.Name) ?? Array.Empty<float[]>())
        {
            var at = Vector3.TransformCoordinate(new Vector3(d[0], d[1], d[2]), e.W); var n = Vector3.TransformNormal(new Vector3(d[3], d[4], 0), e.W); n.Z = 0; n.Normalize();
            yield return new Opening { Pos = new[] { at.X, at.Y, at.Z }, Dir = new[] { n.X, n.Y, 0 }, W = d[5], H = d[6], Auto = d[7] == 2 };
        }
        if (!KnownDoors.TryGetValue(e.Name, out var l)) yield break;
        foreach (var (p, d, w, h, open) in l)
        {
            var at = Vector3.TransformCoordinate(p, e.W); var n = Vector3.TransformNormal(d, e.W); n.Z = 0; n.Normalize();
            yield return new Opening { Pos = new[] { at.X, at.Y, at.Z }, Dir = new[] { n.X, n.Y, 0 }, W = w, H = h, Open = open };
        }
    }

    public static object Look(Ctx c, string name, float[] pos, float[] dir, List<Opening> have = null)
    {
        Program.Progress("Gebäude wird angesehen …");
        var at = new Vector3(pos);
        var ents = Near(c, at, 1.5f);
        var main = ents.Where(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).OrderBy(e => (e.Box.Center - at).Length()).FirstOrDefault()
            ?? throw new UserError($"„{name}“ wurde an dieser Stelle nicht gefunden.");
        if (main.Big) throw new UserError("Das ist ein großes Kartenstück (z. B. Gelände, Straße oder ein ganzer Häuserblock) und lässt sich nicht aufschneiden. Bitte ein einzelnes Gebäude wählen.");
        var size = main.Box.Maximum - main.Box.Minimum;
        var around = Near(c, main.Box.Center, Math.Min(35, new Vector2(size.X, size.Y).Length() / 2 + 1), size.Z / 2 + 2, size.Z / 2 + 2);
        var all = around.Where(e => !e.Big).ToList();
        bool Inside(Opening o, float m) => main.Box.Expand(m).Contains(o.P + new Vector3(0, 0, o.H / 2)) != ContainmentType.Disjoint;
        var doors = Painted(all, DoorTex, 0.55f, 1.7f, 1.55f, 2.7f).Where(d => Inside(d.o, 0.3f)).OrderByDescending(d => Math.Min(d.area, 1.5f)).Select(d => d.o).ToList();
        var known = Known(main).ToList();
        doors.RemoveAll(d => known.Any(k => (k.P - d.P).Length() < 0.6f));
        doors.InsertRange(0, known);
        if (dir != null && have is { Count: > 0 }) doors = have;     // Klick auf die Wand: die schon gefundenen Türen behalten
        var kind = KindOf(main.Name);
        // Haus ohne Eintrag in der Liste (oder gar keine Tür gefunden): passende Stellen suchen, die beste zuerst
        if (dir == null && known.Count == 0 && (doors.Count == 0 || kind == "haus"))
        {
            var spots = DoorSpots(around, main, kind == "haus").OrderBy(s => Existing(c, s.m) != null).Select(s => { s.o.Auto = s.kind == 2; s.o.Checked = true; return s.o; }).ToList();
            doors.RemoveAll(d => spots.Any(s => (s.P - d.P).Length() < 0.6f));
            doors.InsertRange(0, spots);
        }
        // Bei Häusern heißen auch Fensterläden, Garagen und Schranktüren „door“: außer den geprüften Türen nur die zeigen, durch die man gehen kann
        if (kind == "haus" && doors != have)
        {
            var world = Soup(around, Matrix.Translation(-main.Box.Center), size.Length() / 2 + 5);
            int sure = dir == null && known.Count == 0 ? doors.TakeWhile(d => d.Auto || d.Checked).Count() : known.Count;
            doors = doors.Take(sure).Concat(doors.Skip(sure).Where(d => d.W >= 0.7f && d.H >= 1.8f && Standing(world, main.Box.Center, d))).Take(8).ToList();
        }
        if (kind != "container" && doors != have) doors = Doubles(around, all, doors, kind == "haus");
        var windows = Painted(all, WindowTex, 0.3f, 3.2f, 0.25f, 1.6f).Where(d => Inside(d.o, 0.3f)).Select(d => d.o).ToList();
        windows = Panes(windows);
        windows.RemoveAll(w => doors.Any(d => (new Vector2(d.P.X, d.P.Y) - new Vector2(w.P.X, w.P.Y)).Length() < d.W / 2 && w.P.Z < d.P.Z + d.H));
        Opening pick = null;
        if (dir != null)
        {
            var n = new Vector3(dir[0], dir[1], 0);
            if (n.Length() < 0.35f) throw new UserError("Bitte auf eine Seitenwand klicken, nicht auf Dach oder Boden.");
            n.Normalize();
            pick = doors.FirstOrDefault(d => Vector3.Dot(d.D, n) > 0.7f && Math.Abs(Vector3.Dot(at - d.P, Vector3.Cross(d.D, Vector3.UnitZ))) < d.W / 2 + 0.05f && at.Z > d.P.Z - 0.1f && at.Z < d.P.Z + d.H + 0.1f)
                ?? FreeDoor(all.Concat(ents.Where(e => e.Big)).ToList(), at, n, doors, kind == "haus");
        }
        return new { name = main.Name, kind, doors = doors.Select(View).ToList(), windows = windows.Select(View).ToList(), pick = pick == null ? null : View(pick), center = new[] { main.Box.Center.X, main.Box.Center.Y, main.Box.Center.Z }, size = new[] { size.X, size.Y, size.Z } };
    }

    /// <summary>Höhe des Dachs über dem Klickpunkt.</summary>
    static float RoofAt(List<Tri> soup, float y) => Limit(Steps(-0.4f, 0.4f, 0.2f).SelectMany(x => new[] { y - 0.3f, y, y + 0.3f }.Select(q => Leave(soup, new Vector3(x, q, 0), Vector3.UnitZ, 5))).ToList(), 0.1f);

    /// <summary>Tür an einer Wand ohne aufgemalte Tür: Standardgröße, Höhe aus Wand, Dach und Gelände geschätzt.</summary>
    static Opening FreeDoor(List<Ent> ents, Vector3 at, Vector3 n, List<Opening> known, bool house)
    {
        var f = Frame(at, n);
        float down = house ? 15 : 6;     // bei Häusern darf man auch weit oben an die Wand klicken
        var soup = Soup(ents, Matrix.Invert(f), down);
        float ground = Cast(house ? Footing(soup) : soup, new Vector3(0, -0.7f, 0.3f), -Vector3.UnitZ, down, Facing.Against, out _) is var g && float.IsFinite(g) ? 0.3f - g : -1.2f;
        if (house)
        {
            // Häuser: immer auf Höhe des Bodens vor der Wand, auch wenn weiter oben geklickt wurde (Balkon und Veranda zählen als Boden)
            // Weit oben geklickt: auf die Höhe der nächsten bekannten Tür hinunter, nicht auf das Vordach dazwischen
            var next = known.OrderBy(d => new Vector2(d.P.X - at.X, d.P.Y - at.Y).Length()).FirstOrDefault();
            if (next != null && ground > next.P.Z - at.Z + 1.2f)
            {
                float from = next.P.Z - at.Z + 1.9f, low = from - Cast(house ? Footing(soup) : soup, new Vector3(0, -0.7f, from), -Vector3.UnitZ, 3.4f, Facing.Against, out _);
                if (float.IsFinite(low)) ground = low;
            }
            float z = ground + 0.03f;
            var level = known.Where(d => !d.Auto && Math.Abs(d.P.Z - at.Z - z) < 0.45f).OrderBy(d => (d.P - at).Length()).FirstOrDefault();
            if (level != null && (level.P - at).Length() < 12) z = level.P.Z - at.Z;
            var q = at; q.Z += z;
            return new Opening { Pos = new[] { q.X, q.Y, q.Z }, Dir = new[] { n.X, n.Y, 0 }, W = 1.05f, H = 2.1f, Auto = true };
        }
        float bottom = 0;
        for (float z = 0; z > -3; z -= 0.04f) { if (!float.IsFinite(Cast(soup, new Vector3(0, -0.4f, z), Vector3.UnitY, 1.1f, Facing.Against, out _))) break; bottom = z; }
        float roof = RoofAt(soup, 1f);
        float floor = Math.Max(bottom + 0.05f, ground + 0.02f);
        if (float.IsFinite(roof)) floor = Math.Max(floor, roof - 2.5f);
        // Hat der Wagen schon eine Tür, liegt der Boden überall gleich hoch
        var same = known.Where(d => at.Z > d.P.Z - 0.3f && at.Z < d.P.Z + 2.7f).OrderBy(d => (d.P - at).Length()).FirstOrDefault();
        if (same != null) floor = same.P.Z - at.Z;
        float h = float.IsFinite(roof) ? Math.Clamp(roof - floor - 0.15f, 1.7f, 2.05f) : 2.05f;
        var p = at; p.Z += floor;
        return new Opening { Pos = new[] { p.X, p.Y, p.Z }, Dir = new[] { n.X, n.Y, 0 }, W = 0.95f, H = h };
    }

    // ================================================================== Innenraum einmessen

    /// <summary>Innenraum im Tür-Raum: x von -Left bis Right, y von Front bis Back, z von 0 bis Height.</summary>
    public class RoomBox
    {
        public float Left { get; set; }
        public float Right { get; set; }
        public float Front { get; set; }
        public float Back { get; set; }
        public float Height { get; set; }
        /// <summary>Drehung in Grad um den Ursprung des Tür-Raums (nur bei weiteren Räumen in schräg stehenden Flügeln).</summary>
        public float Turn { get; set; }
    }

    const float Wall = 0.06f;

    /// <summary>Tür auf die Außenhaut setzen und den größten Raum suchen, der in die Hülle passt.</summary>
    /// <summary>Etagen und Treppe, die von Hand eingerichtet sind und beim erneuten Messen bleiben sollen.</summary>
    public class Kept { public List<RoomBox> Levels { get; set; } = new(); public StairBox Stairs { get; set; } public int Max { get; set; } }

    /// <summary>floors: gewünschte Etagen (0 = Vorschlag des Tools). room: von Hand geänderter Raum im Erdgeschoss (sonst null).</summary>
    public static object Fit(Ctx c, Opening door, string doorType, string arch, int floors = 0, RoomBox room = null, List<Opening> windows = null, Kept keep = null)
    {
        SizeToGtaDoor(c, door, doorType);
        Program.Progress("Innenraum wird eingemessen …");
        // Wohnwagen und Container sind einfache Hüllen, Häuser haben Dachüberstände und verwinkelte Grundrisse
        bool house = arch != null && KindOf(arch) == "haus";
        var at = door.P + new Vector3(0, 0, 1);
        List<Ent> wide = null;
        List<Ent> Wide() => wide ??= Near(c, at, 25, 60);
        var m = Measure(Near(c, at, 9), door, house, Wide);
        var warnings = new List<string>();
        if (m.NoBack) warnings.Add("Gegenüber der Tür wurde keine Wand gefunden – bitte die Tiefe prüfen.");
        if (m.NoRight) warnings.Add("Rechts wurde keine Wand gefunden – bitte die Breite prüfen.");
        if (m.NoLeft) warnings.Add("Links wurde keine Wand gefunden – bitte die Breite prüfen.");
        if (m.NoRoof) warnings.Add("Es wurde kein Dach gefunden – bitte die Raumhöhe prüfen.");
        if (m.Top < 1.95f) warnings.Add($"Innen sind nur {m.Top:0.00} m Platz bis zum Dach. Die Tür etwas tiefer setzen, sonst wird es zu niedrig.");
        if (m.Blocked) warnings.Add("Direkt vor der Tür steht etwas im Weg. Bitte eine andere Seite wählen oder die Tür verschieben.");
        if (m.Bump > 0.04f) warnings.Add($"Das Gelände ragt innen {m.Bump * 100:0} cm über den neuen Boden. Falls man es durch die offene Tür sieht, die Tür etwas höher setzen.");
        if (Existing(c, m) is { } own) warnings.Add($"Hier hat GTA schon ein eigenes Interior („{own}“). Beide würden ineinander stehen – bitte ein anderes Gebäude oder eine andere Seite wählen.");
        // Steckt in der Öffnung nur eine lose GTA-Tür (oder gar nichts), gibt es kein Türblatt zum Ausschneiden
        var fixedParts = m.Soup.Where(t => !Loose(t.E, arch)).ToList();
        var leaf = Steps(-m.Door.W / 2 + 0.1f, m.Door.W / 2 - 0.1f, 0.15f).SelectMany(x => Steps(0.2f, m.Door.H - 0.2f, 0.2f).Select(z => Cast(fixedParts, new Vector3(x, -0.2f, z), Vector3.UnitY, 0.5f, Facing.Against, out _))).ToList();
        bool noLeaf = leaf.Count(float.IsFinite) < leaf.Count * 0.3f;
        if (room is not { Height: > 0 }) room = null;
        if (room != null)
        {
            room.Left = Math.Max(room.Left, m.Door.W / 2 + 0.05f); room.Right = Math.Max(room.Right, m.Door.W / 2 + 0.05f);
            m.Room = room;
        }
        // Weitere Etagen: nur in geschlossenen Häusern
        var levels = new List<RoomBox>(); StairBox stairs = null; int most = 1;
        bool held = house && room != null && keep != null;
        if (held && keep.Max > 0) most = keep.Max;
        else if (house && !m.Rough && !m.NoRoof && !m.NoBack && m.Top > 4.4f && m.Room.Height <= 3.6f)
        {
            Program.Progress("Etagen werden gezählt …");
            float hw = m.Door.W / 2;
            var soup = Soup(Wide(), Matrix.Invert(m.Frame), FarReach, up: Sky);
            List<RoomBox> Fits(float h) => Stack(soup, m.Room, h, MaxFloors, hw, FarReach);
            float height = m.Room.Height;
            var stack = Fits(height);
            // Niedrige Häuser: Mit etwas niedrigeren Räumen passt vielleicht noch eine Etage mehr hinein
            int lowMost = 0;      // so viele wären es mit niedrigeren Räumen (steht dann mit zur Auswahl)
            if (stack.Count < 2)
                foreach (var h in new[] { 2.6f, 2.5f, 2.4f })
                {
                    if (h >= height || h < Math.Min(m.Door.H, 2.37f) + 0.03f) continue;
                    var lower = Fits(h);
                    if (lower.Count <= stack.Count) continue;
                    lowMost = lower.Count + 1;
                    if (floors > stack.Count + 1 || floors == 0 && room == null) { stack = lower; height = h; }
                    break;
                }
            // Steht weiter oben schon ein Interior von GTA (Wohnungen in Hochhäusern), ist darunter Schluss
            for (int k = 0; k < stack.Count; k++)
                if (Existing(c, m, stack[k], (k + 1) * (height + Slab)) != null) { stack = stack.Take(k).ToList(); break; }
            most = Math.Max(stack.Count + 1, lowMost);
            // Vorschlag: höchstens drei Etagen, und nur solche, die den Platz für die Treppe wert sind
            int want = floors > 0 ? Math.Min(floors, stack.Count + 1) : 1;
            if (floors <= 0) while (want < Math.Min(stack.Count + 1, 3) && Area(stack[want - 1]) > Math.Max(20, Area(m.Room) * 0.5f)) want++;
            if (want > 1 && !held)
            {
                levels = stack.Take(want - 1).ToList();
                m.Room.Height = height;
                if (m.Door.H > height - 0.03f) m.Door.H = MathF.Round(height - 0.03f, 2);
                var toDoor = Matrix.Invert(m.Frame);
                stairs = PlaceStairs(m.Room, levels[^1], height + Slab, hw, windows?.Select(w => Vector3.TransformCoordinate(w.P, toDoor)).Where(w => w.Z > -1 && w.Z < want * (height + Slab)).ToList());
            }
        }
        if (held)
        {
            // Von Hand eingerichtet: Etagen und Treppe bleiben, gemessen wird höchstens, wie viele Etagen möglich wären
            levels = keep.Levels ?? new(); stairs = levels.Count > 0 ? keep.Stairs : null;
            if (stairs == null) levels = new();
            most = Math.Max(most, levels.Count + 1);
        }
        var core = stairs?.Rect(m.Room.Height + Slab);
        return new
        {
            noLeaf, door = View(m.Door), room = m.Room, heading = HeadingOf(m.Frame), steps = StepsNeeded(m.Soup, m.Door.W), warnings,
            floors = levels.Count + 1, maxFloors = most, levels, top = float.IsFinite(m.Top) ? MathF.Round(m.Top, 2) : 0,
            stairs = stairs == null ? null : new { x = stairs.X, y = stairs.Y, turn = stairs.Turn, rect = new[] { core.Value.x0, core.Value.x1, core.Value.y0, core.Value.y1 } },
        };
    }

    /// <summary>Ergebnis der Messung im Tür-Raum.</summary>
    class Measured
    {
        public Opening Door;
        public RoomBox Room;
        public Matrix Frame;
        public List<Tri> Soup;
        public bool NoBack, NoLeft, NoRight, NoRoof, Blocked, Rough;      // Rough: kein geschlossenes Haus, Raum nur grob gemessen
        public float Top, Bump;      // Platz bis zum Dach · so weit ragt das Gelände über den Boden
    }

    // So weit reicht die Messung, und so groß wird ein Raum höchstens vorgeschlagen (von der Tür aus)
    const float Reach_ = 30, MaxBack = 16, MaxSide = 14;
    const float FarReach = 70, Sky = 400;      // dasselbe für große und hohe Gebäude

    /// <summary>
    /// Raum hinter der Tür einmessen. Bei großen Hallen und Hochhäusern liegen Rückwand und Dach außer Reichweite – klappt es deshalb nicht,
    /// ein zweites Mal mit viel größerer Reichweite messen (wide: dafür mehr von der Umgebung laden).
    /// </summary>
    static Measured Measure(List<Ent> ents, Opening door, bool house = false, Func<List<Ent>> wide = null)
    {
        var m = Measure(ents, door, house, false);
        if (!house || !(m.Rough || m.NoRoof)) return m;
        var l = Measure(wide?.Invoke() ?? ents, door, true, true);
        return l.Rough || l.NoRoof ? m : l;
    }

    static Measured Measure(List<Ent> ents, Opening door, bool house, bool far)
    {
        float reach = far ? FarReach : Reach_;
        door = OnSkin(ents, door);
        var f = Frame(door.P, door.D);
        var res = new Measured { Frame = f };
        var soup = res.Soup = Soup(ents, Matrix.Invert(f), reach, up: far ? Sky : 0);
        // Waagerechte Strahlen brauchen nur, was auf Raumhöhe liegt (dazu das Dach darüber)
        var level = new Tris(soup.Where(t => t.Mx.Z > 0 && t.Mn.Z < 8)) { Size = Math.Max(1, reach / 30) };
        var roof = far ? soup.Where(t => t.Mx.Z > 1.2f).ToList() : level;
        float[] zs = { 0.3f, 0.6f, 0.9f, 1.2f, 1.5f, 1.8f };
        float Side(IEnumerable<Vector3> from, Vector3 d, float share, float max) => Limit(from.Select(o => Leave(level, o, d, max)).ToList(), share);

        const float seed = 0.7f;
        float hw = door.W / 2;
        float left, right, back, front;
        if (house && Largest(level, hw, reach, roof, far ? Sky : 12) is { } big) { (left, right, front, back) = big; }
        else
        {
        res.Rough = house;
        back = Side(from: Steps(-hw * 0.9f, hw * 0.9f, 0.15f).SelectMany(x => zs.Select(z => new Vector3(x, seed, z))), Vector3.UnitY, 0.1f, Reach_ - 2) + seed;
        if (!float.IsFinite(back)) { back = 2.6f; res.NoBack = true; }
        back = Math.Clamp(back, 1.2f, MaxBack);
        var ys = Steps(Math.Min(seed, back / 2), back - 0.35f, 0.25f).ToList();
        right = Side(ys.SelectMany(y => zs.Select(z => new Vector3(0, y, z))), Vector3.UnitX, 0.06f, Reach_ - 2);
        left = Side(ys.SelectMany(y => zs.Select(z => new Vector3(0, y, z))), -Vector3.UnitX, 0.06f, Reach_ - 2);
        if (!float.IsFinite(right)) { right = 2; res.NoRight = true; }
        if (!float.IsFinite(left)) { left = 2; res.NoLeft = true; }
        right = Math.Min(right, MaxSide); left = Math.Min(left, MaxSide);
        // Über die ganze Länge: Rückwand, Vorderwand (ohne Türbereich) und Decke
        var row = Steps(-left + 0.2f, right - 0.2f, 0.3f).ToList();
        float mid = back / 2;
        float b2 = Side(row.SelectMany(x => zs.Select(z => new Vector3(x, mid, z))), Vector3.UnitY, 0.05f, Reach_ - 2) + mid;
        if (float.IsFinite(b2)) back = Math.Clamp(b2, 1.2f, MaxBack);
        var beside = row.Where(x => Math.Abs(x) > hw + 0.15f).ToList();
        // Vorderwand von kurz hinter der Tür aus messen: Die Raummitte kann schon in einem Anbau liegen
        float near = Math.Min(mid, 0.9f);
        float fr = Side((beside.Count > 2 ? beside : row).SelectMany(x => zs.Select(z => new Vector3(x, near, z))), -Vector3.UnitY, 0.05f, Reach_ - 2);
        front = float.IsFinite(fr) ? Math.Clamp(near - fr, 0, 0.8f) : 0;
        }
        // Große Häuser etwas gröber abtasten, sonst dauert es zu lange
        float fine = house ? 0.8f : 0.3f;
        var xs = Steps(-left + 0.2f, right - 0.2f, fine).ToList();
        // Senkrechte Strahlen: je Spalte nur die Flächen, die sie treffen können
        List<Tri> Column(List<Tri> all, float x) => all.Where(t => t.Mn.X <= x + 0.001f && t.Mx.X >= x - 0.001f).ToList();
        var above = roof.Where(t => t.Mx.Z > 1.2f).ToList();
        float top = Limit(xs.SelectMany(x => { var col = Column(above, x); return Steps(front + 0.2f, back - 0.2f, fine).Select(y => Leave(col, new Vector3(x, y, 1.2f), Vector3.UnitZ, far ? Sky : 8)); }).ToList(), 0.04f) + 1.2f;
        if (!float.IsFinite(top)) { top = 2.5f; res.NoRoof = true; }
        var room = res.Room = new RoomBox
        {
            Left = MathF.Round(Math.Max(hw + 0.05f, left - Wall), 2), Right = MathF.Round(Math.Max(hw + 0.05f, right - Wall), 2),
            Front = MathF.Round(front + Wall, 2), Back = MathF.Round(back - Wall, 2), Height = MathF.Round(Math.Clamp(top - Wall, 1.8f, 2.7f), 2),
        };
        res.Top = top - Wall;
        if (door.H > room.Height - 0.03f) door.H = MathF.Round(room.Height - 0.03f, 2);
        // Steht direkt vor der Tür etwas im Weg?
        var ahead = Steps(-hw * 0.7f, hw * 0.7f, 0.2f).SelectMany(x => new[] { 0.7f, 1.1f, 1.5f }.Select(z => Cast(soup, new Vector3(x, -0.18f, z), -Vector3.UnitY, 0.7f, Facing.Any, out _))).ToList();
        res.Blocked = ahead.Count(float.IsFinite) > ahead.Count / 3;
        // Gelände über dem neuen Boden? (Einbauten des Gebäudes werden ohnehin weggeschnitten)
        var ground = Soup(ents.Where(e => e.Big), Matrix.Invert(f), Reach_);
        float bump = Pick(xs.SelectMany(x => { var col = Column(ground, x); return Steps(room.Front + 0.1f, room.Back - 0.1f, fine + 0.1f).Select(y => -Cast(col, new Vector3(x, y, 1f), -Vector3.UnitZ, 3, Facing.Against, out _)); }).ToList(), 0.97f) + 1f;
        res.Bump = float.IsFinite(bump) ? bump : 0;
        res.Door = door;
        return res;
    }

    /// <summary>Tür in Blickrichtung auf die äußerste Fläche der Wand schieben.</summary>
    static Opening OnSkin(List<Ent> ents, Opening o)
    {
        var f = Frame(o.P, o.D);
        var soup = Soup(ents.Where(e => !e.Big), Matrix.Invert(f), 4);
        var hits = new List<float>();
        foreach (var x in Steps(-o.W / 2 + 0.06f, o.W / 2 - 0.06f, 0.12f))
            foreach (var z in Steps(0.1f, o.H - 0.1f, 0.15f))
                hits.Add(Cast(soup, new Vector3(x, -0.35f, z), Vector3.UnitY, 1.2f, Facing.Against, out _) - 0.35f);
        // Offener Eingang: Wandebene links und rechts daneben messen
        if (o.Open || hits.Count(float.IsFinite) < hits.Count / 5)
            hits = new[] { -o.W / 2 - 0.16f, -o.W / 2 - 0.1f, o.W / 2 + 0.1f, o.W / 2 + 0.16f }.SelectMany(x => Steps(0.2f, o.H - 0.2f, 0.15f)
                .Select(z => Cast(soup, new Vector3(x, -0.35f, z), Vector3.UnitY, 1.2f, Facing.Against, out _) - 0.35f)).ToList();
        float y = Pick(hits, 0.08f);
        if (!float.IsFinite(y)) throw new UserError("An dieser Stelle ist keine Wand. Bitte die Tür auf eine Wand setzen.");
        var p = Vector3.TransformCoordinate(new Vector3(0, y, 0), f);
        return new Opening { Pos = new[] { p.X, p.Y, p.Z }, Dir = new[] { o.D.X, o.D.Y, 0 }, W = o.W, H = o.H, Open = o.Open, Auto = o.Auto, Double = o.Double };
    }

    /// <summary>Trittstufen von der Tür nach draußen: Oberkanten (Tür-Raum, unter 0). Leer, wenn schon Treppe, Podest oder Boden da ist.</summary>
    static List<float> StepsNeeded(List<Tri> soup, float width)
    {
        const float depth = 0.3f, rise = 0.19f;
        float Ground(float y)
        {
            var v = Steps(-width * 0.35f, width * 0.35f, 0.2f).Select(x => 0.12f - Cast(soup, new Vector3(x, y, 0.12f), -Vector3.UnitZ, 4, Facing.Against, out _)).Where(float.IsFinite).ToList();
            return v.Count == 0 ? float.NegativeInfinity : v.Max();
        }
        var res = new List<float>();
        float z = 0;
        for (int i = 0; i < 9; i++)
        {
            float g = Ground(-depth * i - 0.15f);
            if (!float.IsFinite(g) || g > z - 0.3f) break;
            z -= rise;
            res.Add(MathF.Round(z, 3));
        }
        return res;
    }
}
