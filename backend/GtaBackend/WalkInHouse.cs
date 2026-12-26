using System.Text.Json;
using System.Text.RegularExpressions;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>Häuser: Türen auch dort vorschlagen, wo keine Textur „door“ heißt, und schon vorhandene GTA-Interiors erkennen.</summary>
public static partial class WalkIn
{
    /// <summary>
    /// Geprüfte Häuser der GTA-Karte: Modellname → Türen, die beste zuerst (Modellraum: x, y, z = Mitte unten, Richtung nach außen x, y, Breite, Höhe,
    /// Art wie bei DoorSpots). Entstanden durch einmaliges Durchmessen aller Gebäude mit DoorSpots.
    /// </summary>
    static readonly Dictionary<string, float[][]> Houses = LoadHouses();

    internal static string HouseVersion { get; private set; }     // ohne Startwert: LoadHouses setzt ihn

    static Dictionary<string, float[][]> LoadHouses()
    {
        using var st = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("GtaBackend.gebaeude.json");
        if (st == null) return new();
        using var ms = new MemoryStream(); st.CopyTo(ms);
        HouseVersion = Hash(ms.ToArray())[..12];
        return new(JsonSerializer.Deserialize<Dictionary<string, float[][]>>(ms.ToArray()), StringComparer.OrdinalIgnoreCase);
    }

    // Sammel-Texturen, in denen Fenster, Türen und Schaufenster zusammen liegen
    static readonly Regex FrontTex = new(@"window|windw|_win(s|\d|_|$)|glass|_wind\d|shop|front|page|det(ai)?l|dets", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex NoDoor = new(@"garage|shutter|fence|hedge|ivy|sign|roof|vent|grime|graf|decal|curtain|elec", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Stellen, an denen eine Tür gut passt, die beste zuerst. kind 0 = Tür an der Textur erkannt, 1 = türgroße Fläche auf Bodenhöhe
    /// (Terrassentür, Tür in einer Sammel-Textur), 2 = freie Wand, vor der man stehen kann.
    /// </summary>
    static List<(Opening o, int kind, float score, Measured m)> DoorSpots(List<Ent> around, Ent main, bool house = true, double seconds = 5, int max = 4)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var solid = around.Where(e => !e.Big).ToList();
        bool Inside(Opening o) => main.Box.Expand(0.4f).Contains(o.P + new Vector3(0, 0, o.H / 2)) != ContainmentType.Disjoint;
        var cand = Painted(solid, DoorTex, 0.7f, 2.6f, 1.8f, 2.75f).SelectMany(d => Leaves(d.o)).Select(o => (o, kind: 0)).ToList();
        foreach (var o in Painted(solid, FrontTex, 0.75f, 2.6f, 1.88f, 2.75f).SelectMany(d => Leaves(d.o)))
            if (!cand.Any(k => (k.o.P - o.P).Length() < 0.5f)) cand.Add((o, 1));
        var res = new List<(Opening o, int kind, float score, Measured m)>();
        // Umgebung nur einmal umrechnen: Nullpunkt in der Hausmitte, Achsen wie in der Welt
        var center = main.Box.Center;
        var half = (main.Box.Maximum - main.Box.Minimum) / 2;
        var world = Soup(around, Matrix.Translation(-center), Math.Max(half.X, Math.Max(half.Y, half.Z)) + 5);
        // In dichten Vierteln dauert das Vermessen: mit einem guten Fund ist nach ein paar Sekunden Schluss, ohne Fund etwas später
        bool Late() => clock.Elapsed.TotalSeconds > (res.Any(x => x.score > 0) ? seconds : seconds * 3);
        // Höchstens zwölf je Art vermessen, große und tief liegende zuerst
        void Rate(IEnumerable<(Opening o, int kind)> list)
        {
            foreach (var (o, kind) in list)
            {
                if (Late()) return;
                // Die Wände müssen zum gewählten Haus gehören, nicht zum Nachbarn
                if (Score(around, o, kind, house) is { } r && Share(r.m, main) >= 0.4f) res.Add((o, kind, r.score, r.m));
            }
        }
        foreach (var g in cand.Where(k => Inside(k.o) && Standing(world, center, k.o)).GroupBy(k => k.kind).OrderBy(g => g.Key))
            if (res.Count(r => r.score > 60) < 2) Rate(g.OrderBy(k => k.o.P.Z).ThenByDescending(k => k.o.H * k.o.W).Take(12));
        if (!res.Any(r => r.score > 40)) Rate(WallSpots(around, main, Late).Take(8).Select(o => (o, 2)));
        return res.OrderByDescending(r => r.score).Take(max).ToList();
    }

    /// <summary>Breite Türbilder, die nur einen Flügel zeigen: bis zu welcher Breite, und welcher Teil in der Mitte die Tür ist (daneben feste Seitenfenster).</summary>
    static readonly (string tex, float maxW, float part)[] OneLeaf =
    {
        ("scrn_hs03doors_ch208b", 1.9f, 1), ("rnbj_studiodoor_001", 9, 1), ("scrn_hs08windows", 9, 0.6f), ("scrn_hs14doors", 9, 0.6f),
    };

    /// <summary>
    /// Gehört eine gefundene Tür zu einer Doppeltür (ein breites Bild oder zwei Flügel nebeneinander), die ganze Öffnung mit zwei Flügeln nehmen –
    /// sofern der Raum dahinter breit genug ist.
    /// </summary>
    static List<Opening> Doubles(List<Ent> around, List<Ent> solid, List<Opening> doors, bool house)
    {
        if (doors.All(d => d.Auto || d.Open)) return doors;
        var wide = Painted(solid, DoorTex, 1.6f, 2.8f, 1.8f, 2.9f).Concat(Painted(solid, FrontTex, 1.6f, 2.8f, 1.88f, 2.9f)).Select(d => d.o).ToList();
        var leaves = Painted(solid, DoorTex, 0.6f, 1.45f, 1.8f, 2.9f).Select(d => d.o).ToList();
        // Lage von b, gesehen von a: entlang der Wand, davor, höher
        static Vector3 Off(Opening a, Opening b) { var v = b.P - a.P; return new Vector3(Vector3.Dot(v, Vector3.Cross(-a.D, Vector3.UnitZ)), Vector3.Dot(v, a.D), v.Z); }
        foreach (var a in leaves)
            foreach (var b in leaves)
            {
                if (Vector3.Dot(a.D, b.D) < 0.99f) continue;
                var v = Off(a, b); float gap = v.X - (a.W + b.W) / 2;
                if (v.X <= 0 || gap < -0.1f || gap > 0.15f || Math.Abs(v.Y) > 0.06f || Math.Abs(v.Z) > 0.06f || Math.Abs(a.W - b.W) > 0.12f || Math.Abs(a.H - b.H) > 0.1f) continue;
                float l = -a.W / 2, r = v.X + b.W / 2;
                var p = a.P + Vector3.Cross(-a.D, Vector3.UnitZ) * ((l + r) / 2);
                wide.Add(new Opening { Pos = new[] { p.X, p.Y, p.Z }, Dir = a.Dir, W = r - l, H = Math.Min(a.H, b.H), Tex = a.Tex });
            }
        var res = new List<Opening>(); var used = new HashSet<Opening>();
        // Nebeneinander liegende Glastüren: keine zwei Vorschläge, die sich überdecken
        bool Taken(Opening f) => used.Any(o => o != f && Vector3.Dot(o.D, f.D) > 0.97f && Off(o, f) is var v && Math.Abs(v.X) < (o.W + f.W) / 2 - 0.2f && Math.Abs(v.Y) < 0.5f && Math.Abs(v.Z) < 1);
        foreach (var d in doors)
        {
            if (Taken(d)) continue;
            var full = d.Auto || d.Open ? null : wide.FirstOrDefault(f => !Taken(f) && Vector3.Dot(f.D, d.D) > 0.97f && Off(f, d) is var v && Math.Abs(v.X) + d.W / 2 < f.W / 2 + 0.12f && Math.Abs(v.Y) < 0.3f && Math.Abs(v.Z) < 0.15f && Math.Abs(f.H - d.H) < 0.2f);
            if (full == null) { res.Add(d); continue; }
            if (used.Contains(full)) continue;
            var one = OneLeaf.FirstOrDefault(o => o.tex.Equals(full.Tex, StringComparison.OrdinalIgnoreCase) && full.W < o.maxW);
            var whole = new Opening { Pos = full.Pos, Dir = full.Dir, W = one.tex == null ? full.W : full.W * one.part, H = full.H, Double = one.tex == null, Checked = d.Checked, Tex = full.Tex };
            if (Score(around, whole, 0, house) is not { } s || s.m.Rough || s.m.Room.Left + s.m.Room.Right < whole.W + 0.1f) { res.Add(d); continue; }
            used.Add(full); res.Add(whole);
        }
        return res;
    }

    /// <summary>Doppeltüren und breite Glastüren in zwei Hälften: so viel Platz ist mindestens nötig (Doubles macht daraus wieder eine ganze Tür).</summary>
    static IEnumerable<Opening> Leaves(Opening o)
    {
        if (o.W <= 1.6f) { yield return o; yield break; }
        var x = Vector3.Cross(-o.D, Vector3.UnitZ);
        foreach (var side in new[] { 1, -1 })
        {
            var p = o.P + x * (side * o.W / 4);
            yield return new Opening { Pos = new[] { p.X, p.Y, p.Z }, Dir = o.Dir, W = o.W / 2, H = o.H };
        }
    }

    /// <summary>Flächen, auf denen man vor einem Haus steht: abgestellte Dinge (Container, Kisten …) zählen nicht als Boden.</summary>
    static List<Tri> Footing(List<Tri> soup) => soup.Where(t => !t.E.Name.StartsWith("prop_")).ToList();

    /// <summary>Kann man vor dieser Tür stehen? Boden höchstens 1,3 m tiefer (dafür gibt es Stufen) und nichts direkt davor.</summary>
    static bool Standing(List<Tri> world, Vector3 center, Opening o)
    {
        Vector3 at = o.P - center, wall = Vector3.Cross(-o.D, Vector3.UnitZ);
        var soup = world.Where(t => t.Mn.X < at.X + 3 && t.Mx.X > at.X - 3 && t.Mn.Y < at.Y + 3 && t.Mx.Y > at.Y - 3 && t.Mn.Z < at.Z + 3 && t.Mx.Z > at.Z - 3).ToList();
        Vector3 In(float x, float y, float z) => at + wall * x - o.D * y + Vector3.UnitZ * z;     // Tür-Raum
        var firm = Footing(soup);
        var g = new[] { -0.3f, 0, 0.3f }.Select(x => 1f - Cast(firm, In(x, -0.55f, 1f), -Vector3.UnitZ, 4, Facing.Against, out _)).Where(float.IsFinite).ToList();
        if (g.Count == 0 || g.Max() > 0.35f || g.Max() < -1.3f) return false;
        var ahead = new[] { -0.25f, 0, 0.25f }.SelectMany(x => new[] { 0.7f, 1.1f, 1.5f }.Select(z => Cast(soup, In(x, -0.2f, z), o.D, 0.8f, Facing.Any, out _))).ToList();
        return ahead.Count(float.IsFinite) <= 2;
    }

    /// <summary>Tür zur Probe einmessen: großer, geschlossener Raum gibt viele Punkte. null = hier geht es nicht.</summary>
    static (float score, Measured m)? Score(List<Ent> around, Opening o, int kind, bool house)
    {
        Measured m;
        try { m = Measure(around, o, house); } catch (UserError) { return null; }
        float w = m.Room.Left + m.Room.Right, d = m.Room.Back - m.Room.Front;
        if (m.NoBack || m.NoLeft && m.NoRight || m.Blocked || Math.Min(w, d) < 2 || m.Top < 1.95f) return null;
        float score = Math.Min(w * d, 90) + (kind == 0 ? 30 : kind == 1 ? 15 : 0);
        if (m.NoLeft || m.NoRight) score -= 40;
        if (m.NoRoof) score -= 40;
        if (m.Rough) score -= 25;
        if (m.Room.Height < 2.3f) score -= 15;
        if (m.Bump > 0.04f) score -= 5 + Math.Min(m.Bump, 1) * 40;
        if (o.W is < 0.85f or > 1.5f) score -= 8;
        return (score, m);
    }

    // ------------------------------------------------------------------ Größter Raum in einem Haus

    /// <summary>Alle Flächen auf einer Linie: Abstand und ob die Linie dort aus dem Körper hinausgeht.</summary>
    static List<(float k, bool exit)> Along(List<Tri> soup, Vector3 o, Vector3 d, float max)
    {
        var hits = new List<(float k, bool exit)>();
        var end = o + d * max;
        foreach (var t in Candidates(soup, o, end))
        {
            if (!Reach(t, o, end)) continue;
            float nd = Vector3.Dot(t.N, d);
            if (Math.Abs(nd) < 0.02f) continue;
            float k = Vector3.Dot(t.A - o, t.N) / nd;
            if (k < 0 || k > max) continue;
            var p = o + d * k;
            if (Vector3.Dot(Vector3.Cross(t.B - t.A, p - t.A), t.N) < -1e-6f || Vector3.Dot(Vector3.Cross(t.C - t.B, p - t.B), t.N) < -1e-6f
                || Vector3.Dot(Vector3.Cross(t.A - t.C, p - t.C), t.N) < -1e-6f) continue;
            hits.Add((k, nd > 0));
        }
        hits.Sort((a, b) => a.k.CompareTo(b.k));
        return hits;
    }

    /// <summary>Flächen vorsortieren: je Rasterlinie die, die sie treffen kann.</summary>
    static List<Tri>[] Rows(List<Tri> all, int count, Func<int, float> at, float step, Func<Tri, float> lo, Func<Tri, float> hi)
    {
        var rows = Enumerable.Range(0, count).Select(_ => new List<Tri>()).ToArray();
        float a0 = at(0);
        foreach (var t in all)
            for (int i = Math.Max(0, (int)MathF.Floor((lo(t) - a0) / step)); i < count && at(i) <= hi(t) + 0.001f; i++) if (at(i) >= lo(t) - 0.001f) rows[i].Add(t);
        return rows;
    }

    /// <summary>
    /// Raster im Grundriss: Je Punkt und Höhe schauen vier Strahlen nach links, rechts, vorn und hinten. Sehen sie die nächste Fläche von hinten,
    /// liegt der Punkt in dieser Richtung innen – das gibt je eine Stimme.
    /// </summary>
    static int[,] Votes(List<Tri> level, float[] zs, int w, Func<int, float> X, int ny, Func<int, float> Y, float stepX, float stepY, float reach, out Dictionary<float, List<Tri>> slices)
    {
        var votes = new int[w, ny];
        // Je Linie einmal schneiden, dann alle Rasterpunkte darauf auswerten
        void Line(List<Tri> near, Vector3 o, Vector3 d, float max, int count, Func<int, float> at, Action<int> vote)
        {
            var hits = Along(near, o, d, max);
            if (hits.Count == 0) return;
            for (int i = 0, h = 0; i < count; i++)
            {
                float s = at(i);
                while (h < hits.Count && hits[h].k <= s) h++;
                if (h < hits.Count && hits[h].exit) vote(i);
                if (h > 0 && !hits[h - 1].exit) vote(i);
            }
        }
        slices = zs.ToDictionary(z => z, z => level.Where(t => t.Mn.Z <= z && t.Mx.Z >= z).ToList());
        foreach (var z in zs)
        {
            var ry = Rows(slices[z], ny, Y, stepY, t => t.Mn.Y, t => t.Mx.Y); var rx = Rows(slices[z], w, X, stepX, t => t.Mn.X, t => t.Mx.X);
            for (int j = 0; j < ny; j++) { int q = j; Line(ry[j], new Vector3(-reach, Y(j), z), Vector3.UnitX, reach * 2, w, i => X(i) + reach, i => votes[i, q]++); }
            for (int i = 0; i < w; i++) { int q = i; Line(rx[i], new Vector3(X(i), -8, z), Vector3.UnitY, reach + 8, ny, j => Y(j) + 8, j => votes[q, j]++); }
        }
        return votes;
    }

    /// <summary>
    /// Größtes Rechteck hinter der Tür, das ganz im Haus liegt (Tür-Raum). Dafür wird ein Raster geprüft: Ein Punkt ist innen, wenn die nächsten
    /// Flächen ringsum von hinten zu sehen sind und ein Dach darüber ist. So stören Dachüberstände, Veranden und L-Formen nicht.
    /// </summary>
    static (float left, float right, float front, float back)? Largest(List<Tri> level, float hw, float reach, List<Tri> roof, float sky)
    {
        const float step = 0.3f, y0 = 0.45f;
        int nx = (int)(MaxSide / step), ny = (int)((MaxBack - y0) / step), w = nx * 2 + 1;
        float[] zs = { 0.5f, 1.2f, 1.9f };
        float X(int i) => (i - nx) * step;
        float Y(int j) => y0 + j * step;
        var votes = Votes(level, zs, w, X, ny, Y, step, step, reach, out var slices);
        // Dach darüber: nur Flächen, die im selben Streifen liegen, ansehen
        var over = roof.Where(t => t.Mx.Z > 1.2f && Math.Abs(t.N.Z) > 0.01f).ToList();
        var strips = Rows(over, w, X, step, t => t.Mn.X, t => t.Mx.X);
        bool Roofed(float x, float y) => float.IsFinite(Cast(strips[(int)MathF.Round(x / step) + nx], new Vector3(x, y, 1.2f), Vector3.UnitZ, sky, Facing.Any, out _));
        // Summen für beliebige Rechtecke
        var bad = new int[w + 1, ny + 1];
        for (int i = 0; i < w; i++)
            for (int j = 0; j < ny; j++)
            {
                bool inside = votes[i, j] >= 8 && Roofed(X(i), Y(j));
                bad[i + 1, j + 1] = (inside ? 0 : 1) + bad[i, j + 1] + bad[i + 1, j] - bad[i, j];
            }
        int Bad(int a, int b, int depth) => bad[b + 1, depth] - bad[a, depth];
        int half = (int)MathF.Ceiling(hw / step);
        (float score, int a, int b, int depth) best = (0, 0, 0, 0);
        for (int a = 0; a <= nx - half; a++)
            for (int b = nx + half; b < w; b++)
            {
                int depth = 0;
                for (int j = 1; j <= ny; j++) if (Bad(a, b, j) <= (b - a + 1) * j * 0.02f) depth = j; else if (Bad(a, b, j) > (b - a + 1) * j * 0.1f) break;
                float sx = (b - a) * step, sy = depth * step;
                if (Math.Min(sx, sy) < 1.5f) continue;
                float score = sx * sy * MathF.Pow(Math.Min(sx, sy) / Math.Max(sx, sy), 0.25f);
                if (score > best.score) best = (score, a, b, depth);
            }
        if (best.score == 0) return null;
        // Kanten genau an die Wand legen
        float Edge(Func<float, float, Vector3> from, Vector3 d, float lo, float hi, float cell)
        {
            var v = Steps(lo, hi, 0.3f).SelectMany(q => zs.Select(z => Along(slices[z], from(q, z), d, 1.2f).Where(h => h.exit).Select(h => h.k).DefaultIfEmpty(float.PositiveInfinity).First())).ToList();
            float k = Pick(v, 0.06f);
            return v.Count(float.IsFinite) > v.Count / 4 ? k - 0.6f : cell;
        }
        float l = X(best.a), r = X(best.b), y1 = Y(best.depth - 1);
        r += Edge((q, z) => new Vector3(r - 0.6f, q, z), Vector3.UnitX, y0, y1, 0.1f);
        l -= Edge((q, z) => new Vector3(l + 0.6f, q, z), -Vector3.UnitX, y0, y1, 0.1f);
        float back = y1 + Edge((q, z) => new Vector3(q, y1 - 0.6f, z), Vector3.UnitY, X(best.a), X(best.b), 0.1f);
        float front = y0 - Edge((q, z) => new Vector3(q, y0 + 0.6f, z), -Vector3.UnitY, X(best.a), X(best.b), y0);
        return (-l, r, Math.Clamp(front, 0, 0.8f), back);
    }

    /// <summary>Welcher Anteil der Wände rund um den Raum gehört zu diesem Objekt? (Anbauteile und Nachbarhäuser zählen nicht.)</summary>
    static float Share(Measured m, Ent main)
    {
        var r = m.Room; int own = 0, all = 0;
        var mid = new Vector3((r.Right - r.Left) / 2, (r.Front + r.Back) / 2, 0);
        for (int i = 0; i < 24; i++)
        {
            float a = i * MathF.PI / 12;
            foreach (var z in new[] { 0.6f, 1.5f, 2f })
            {
                if (!float.IsFinite(Cast(m.Soup, mid + new Vector3(0, 0, z), new Vector3(MathF.Cos(a), MathF.Sin(a), 0), Reach_, Facing.Along, out var hit))) continue;
                all++; if (hit.E.Key == main.Key) own++;
            }
        }
        return all == 0 ? 0 : (float)own / all;
    }

    /// <summary>Freie Wandstücke ohne Fenster, vor denen man stehen kann (Standardtür).</summary>
    static List<Opening> WallSpots(List<Ent> around, Ent main, Func<bool> late)
    {
        const float w = 1.05f, h = 2.1f;
        // Wände: gleiche Richtung und gleicher Abstand gehören zusammen
        var walls = new Dictionary<(int, int), (Vector3 n, float d, float area, float u0, float u1, float z0)>();
        foreach (var e in around.Where(e => !e.Big && (e == main || !e.Name.StartsWith("prop_"))))
            foreach (var t in e.M.Tris)
            {
                if (t.Decal || NoDoor.IsMatch(t.Tex ?? "")) continue;
                Vector3 a = Vector3.TransformCoordinate(t.A, e.W), b = Vector3.TransformCoordinate(t.B, e.W), c = Vector3.TransformCoordinate(t.C, e.W);
                var n = Vector3.Cross(b - a, c - a); float area = n.Length() / 2;
                if (area < 0.2f) continue;
                n.Normalize();
                if (Math.Abs(n.Z) > 0.05f) continue;
                n.Z = 0; n.Normalize();
                float d = Vector3.Dot(a - main.Box.Center, n);
                var x = Vector3.Cross(-n, Vector3.UnitZ);
                float U(Vector3 p) => Vector3.Dot(p - main.Box.Center, x);
                float lo = Math.Min(U(a), Math.Min(U(b), U(c))), hi = Math.Max(U(a), Math.Max(U(b), U(c))), z = Math.Min(a.Z, Math.Min(b.Z, c.Z));
                var key = ((int)MathF.Round(MathF.Atan2(n.Y, n.X) * 180 / MathF.PI / 3), (int)MathF.Round(d / 0.12f));
                walls[key] = walls.TryGetValue(key, out var k) ? (k.n, k.d, k.area + area, Math.Min(k.u0, lo), Math.Max(k.u1, hi), Math.Min(k.z0, z)) : (n, d, area, lo, hi, z);
            }
        var res = new List<(Opening o, float score)>();
        foreach (var k in walls.Values.Where(k => k.area > 4 && k.u1 - k.u0 > w + 0.3f).OrderByDescending(k => k.area).Take(14))
        {
            if (late()) break;
            var x = Vector3.Cross(-k.n, Vector3.UnitZ);
            float mid = (k.u0 + k.u1) / 2;
            var origin = main.Box.Center + k.n * k.d + x * mid; origin.Z = k.z0;
            var strip = Soup(around, Matrix.Invert(Frame(origin, k.n)), Math.Min((k.u1 - k.u0) / 2 + 2, 25)).Where(t => t.Mn.Y < 0.4f && t.Mx.Y > -1.4f).ToList();
            foreach (var u in Steps(k.u0 - mid + w / 2 + 0.1f, k.u1 - mid - w / 2 - 0.1f, 0.6f).OrderBy(Math.Abs))
            {
                if (res.Any(r => Math.Abs(Vector3.Dot(r.o.P - origin, x) - u) < 2.5f && Vector3.Dot(r.o.D, k.n) > 0.9f)) continue;
                var soup = strip.Where(t => t.Mx.X > u - 0.8f && t.Mn.X < u + 0.8f).ToList();
                var firm = Footing(soup);
                // Boden vor der Wand (auch Podest oder Veranda)
                float ground = float.NegativeInfinity;
                foreach (var from in new[] { 2f, 4f, 7f })
                {
                    var g = new[] { -0.3f, 0, 0.3f }.Select(q => from - Cast(firm, new Vector3(u + q, -0.6f, from), -Vector3.UnitZ, from + 3, Facing.Against, out _)).Where(float.IsFinite).ToList();
                    if (g.Count == 3 && g.Max() - g.Min() < 0.35f) { ground = g.Max(); break; }
                }
                if (!float.IsFinite(ground)) continue;
                float floor = Math.Max(ground, 0) + 0.04f;
                if (floor - ground > 1) continue;
                // Erst grob: Steht hier überhaupt eine Wand?
                if (new[] { 0.3f, 1.2f, 2f }.Any(z => Math.Abs(Cast(soup, new Vector3(u, -0.5f, floor + z), Vector3.UnitY, 0.8f, Facing.Against, out _) - 0.5f) > 0.07f)) continue;
                int ok = 0, all = 0, proud = 0; bool pane = false;
                foreach (var q in Steps(-w / 2 - 0.05f, w / 2 + 0.05f, 0.18f))
                    foreach (var z in Steps(0.12f, h + 0.05f, 0.25f))
                    {
                        all++;
                        float k1 = Cast(soup, new Vector3(u + q, -0.5f, floor + z), Vector3.UnitY, 0.8f, Facing.Against, out var hit) - 0.5f;
                        if (k1 < -0.07f) proud++;      // Sockel, Sims, Rohr: ragt in die Öffnung
                        if (Math.Abs(k1) < 0.07f) { ok++; if (WindowTex.IsMatch(hit.Tex ?? "") || NoDoor.IsMatch(hit.Tex ?? "")) pane = true; }
                    }
                if (pane || proud > 0 || ok < all * 0.93f) continue;
                if (new[] { -0.3f, 0, 0.3f }.SelectMany(q => new[] { 0.5f, 1.1f, 1.7f }.Select(z => Cast(soup, new Vector3(u + q, -0.12f, floor + z), -Vector3.UnitY, 1.1f, Facing.Any, out _))).Count(float.IsFinite) > 1) continue;
                var p = origin + x * u; p.Z = origin.Z + floor;
                res.Add((new Opening { Pos = new[] { p.X, p.Y, p.Z }, Dir = new[] { k.n.X, k.n.Y, 0 }, W = w, H = h }, Math.Min(k.area, 60) - Math.Abs(u) - (floor - ground) * 10));
            }
        }
        return res.OrderByDescending(r => r.score).Select(r => r.o).ToList();
    }

    /// <summary>Name eines GTA-Interiors, das schon an dieser Stelle steht (sonst null).</summary>
    static string Existing(Ctx c, Measured m, RoomBox level = null, float z = 0)
    {
        var at = m.Door.P;
        var r = level ?? m.Room;
        var pts = Steps(-r.Left + 0.5f, r.Right - 0.5f, 1.5f).SelectMany(x => Steps(r.Front + 0.5f, r.Back - 0.5f, 1.5f).Select(y => Vector3.TransformCoordinate(new Vector3(x, y, z + 1), m.Frame))).ToList();
        foreach (var i in World.InteriorsAt(c.World, at, 90))
        {
            var back = Matrix.Invert(Matrix.RotationQuaternion(new Quaternion(i.R[0], i.R[1], i.R[2], i.R[3])) * Matrix.Translation(new Vector3(i.P)));
            var box = new BoundingBox(new Vector3(i.Min), new Vector3(i.Max));
            if (pts.Count(p => { var q = Vector3.TransformCoordinate(p, back); return box.Contains(ref q) != ContainmentType.Disjoint; }) > pts.Count / 10) return i.N;
        }
        return null;
    }
}
