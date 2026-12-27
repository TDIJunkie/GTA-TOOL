using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Verwinkelte Häuser und mehrere Räume: Der Grundriss wird je Etage ausgemessen und mit weiteren Rechtecken gefüllt, die an den Raum hinter
/// der Tür (und aneinander) anschließen. Zwischen zwei Räumen ist es offen, ein Durchgang, eine Tür oder eine Wand.
/// </summary>
public static partial class WalkIn
{
    /// <summary>Weiterer Raum im Tür-Raum. Left/Right wie bei RoomBox: x von -Left bis Right (Left darf negativ sein).</summary>
    public class Extra : RoomBox
    {
        public string Id { get; set; }
        public int Level { get; set; }
        public string Name { get; set; }
        public bool Fixed { get; set; }          // Höhe von Hand eingestellt
        public string Walls { get; set; }        // leer = wie im Hauptraum
        public string Floor { get; set; }
        public string Furniture { get; set; }
    }

    /// <summary>
    /// Verbindung zweier Räume. A/B = Id eines Raums, „e0“, „e1“ … = Hauptraum der Etage. Gerechnet wird in der Wand von A (Wand-Raum wie bei Side):
    /// Öffnung von U0 bis U1, dahinter G0 bzw. G1 tief bis zur Wand von B, dort von V0 bis V1. Schräge Flügel ergeben einen Keil.
    /// </summary>
    public class Link
    {
        public string A { get; set; }
        public string B { get; set; }
        public string Kind { get; set; }         // offen | durchgang | tuer | wand
        public float? At { get; set; }           // Mitte entlang der Wand von A, leer = automatisch
        public float? W { get; set; }            // Breite des Durchgangs
        public string Door { get; set; }         // GTA-Tür
        public bool HingeRight { get; set; }
        // berechnet
        public int Level { get; set; }
        public int Sa { get; set; }              // Nummer der Wand (Reihenfolge wie in Sides)
        public int Sb { get; set; }
        public float U0 { get; set; }
        public float U1 { get; set; }
        public float G0 { get; set; }
        public float G1 { get; set; }
        public float V0 { get; set; }
        public float V1 { get; set; }
        public float H { get; set; }
        public float Lo { get; set; }            // in diesem Bereich der Wand darf die Öffnung liegen
        public float Hi { get; set; }
        public float[] Pts { get; set; }         // Öffnung im Grundriss (Tür-Raum): vier Ecken
    }

    /// <summary>Ein Raum des Interiors: die Haupträume der Etagen zuerst (Nummer = Etage), danach die weiteren.</summary>
    class Cell
    {
        public string Id, Name, Model, Walls, Floor;
        public int No, Level;
        public bool Main;
        public RoomBox Box;
        public float Height, Z0;
        public Extra X;
    }

    const int MaxExtras = 12;
    const float Gap = 0.12f, MaxGap = 1f, MinShare = 0.8f;      // Zwischenwand · so dick darf sie höchstens sein · so viel gemeinsame Wand ist nötig
    const string InnerDoor = "v_ilev_ra_door3";

    static List<Cell> Cells(Plan p)
    {
        float pitch = Pitch(p);
        var res = Levels(p).Select((l, k) => new Cell { Id = "e" + k, Name = k == 0 ? "raum" : $"etage{k + 1}", Model = k == 0 ? "_shell" : $"_e{k + 1}", No = k + 1, Level = k, Main = true, Box = l, Height = p.Room.Height, Z0 = k * pitch }).ToList();
        int n = 0;
        foreach (var x in p.Extras ?? new())
        {
            n++;
            var name = Session.SafeName((x.Name ?? "").Trim().ToLowerInvariant());
            if (string.IsNullOrWhiteSpace(x.Name) || name.Length == 0) name = $"zimmer{n}";
            if (name.Length > 24) name = name[..24];
            var stem = name;
            for (int i = 2; res.Any(c => c.Name == name) || name == "limbo"; i++) name = $"{stem}_{i}";
            res.Add(new Cell { Id = x.Id, Name = name, Model = $"_r{n}", No = res.Count + 1, Level = x.Level, Box = x, Height = x.Height, Z0 = x.Level * pitch, Walls = x.Walls, Floor = x.Floor, X = x });
        }
        return res;
    }

    // ------------------------------------------------------------------ Gedrehte Räume

    /// <summary>Raum-Achsen → Tür-Raum (Drehung um den Ursprung des Tür-Raums).</summary>
    /// <summary>
    /// Umriss eines Raums in einem begehbar gemachten Gebäude mit mehreren Räumen, für die Einrichtung:
    /// toRoom führt vom Interior in die geraden Achsen des Raums. null = kein solches Gebäude.
    /// </summary>
    internal static (Matrix toRoom, RoomBox box, float floor)? OutlineOf(string sessionDir, string mlo, int room)
    {
        var p = LoadPlans(sessionDir).FirstOrDefault(x => string.Equals(x.Name, mlo, StringComparison.OrdinalIgnoreCase));
        if (p?.Extras is not { Count: > 0 } || Cells(p).FirstOrDefault(x => x.No == room) is not { } k) return null;
        return (Matrix.Translation((p.Room.Right - p.Room.Left) / 2, (p.Room.Front + p.Room.Back) / 2, 0) * Matrix.Invert(TurnOf(k.Box)), k.Box, k.Z0);
    }

    static Matrix TurnOf(RoomBox r) => r.Turn == 0 ? Matrix.Identity : Matrix.RotationZ(r.Turn * MathF.PI / 180);

    static Vector2 Spin(Vector2 v, float deg)
    {
        if (deg == 0) return v;
        float a = deg * MathF.PI / 180, c = MathF.Cos(a), s = MathF.Sin(a);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }

    /// <summary>Ecken eines Raums in Achsen, die um turn Grad gedreht sind (0 = Tür-Raum).</summary>
    static Vector2[] Corners(RoomBox r, float turn = 0) => new[] { new Vector2(-r.Left, r.Front), new Vector2(r.Right, r.Front), new Vector2(r.Right, r.Back), new Vector2(-r.Left, r.Back) }.Select(v => Spin(v, r.Turn - turn)).ToArray();

    /// <summary>Vieleck an einer Achse abschneiden: axis 0 = x, 1 = y; above = der Teil ab at bleibt.</summary>
    static List<Vector2> Half(List<Vector2> p, int axis, float at, bool above)
    {
        var res = new List<Vector2>();
        for (int i = 0; i < p.Count; i++)
        {
            Vector2 a = p[i], b = p[(i + 1) % p.Count];
            float da = (a[axis] - at) * (above ? 1 : -1), db = (b[axis] - at) * (above ? 1 : -1);
            if (da >= 0) res.Add(a);
            if (da > 0 && db < 0 || da < 0 && db > 0) res.Add(Vector2.Lerp(a, b, da / (da - db)));
        }
        return res;
    }

    /// <summary>Teil von n im Streifen lo…hi (axis = Achse des Streifens), in den Achsen von b.</summary>
    static List<Vector2> Band(RoomBox n, float turn, int axis, float lo, float hi) => Half(Half(Corners(n, turn).ToList(), axis, lo, true), axis, hi, false);

    static bool Holds(RoomBox r, Vector2 door, float g) { var v = Spin(door, -r.Turn); return v.X > -r.Left - g && v.X < r.Right + g && v.Y > r.Front - g && v.Y < r.Back + g; }

    /// <summary>Kommen sich zwei Räume näher als gap (oder überschneiden sie sich)?</summary>
    static bool Meets(RoomBox a, RoomBox b, float gap)
    {
        bool Apart(RoomBox r, RoomBox o)
        {
            var c = Corners(o, r.Turn);
            return c.Min(v => v.X) >= r.Right + gap || c.Max(v => v.X) <= -r.Left - gap || c.Min(v => v.Y) >= r.Back + gap || c.Max(v => v.Y) <= r.Front - gap;
        }
        return !Apart(a, b) && !Apart(b, a);
    }

    /// <summary>Umriss aller Räume (Tür-Raum).</summary>
    static (float x0, float x1, float y0, float y1, float top) Extent(Plan p)
    {
        var c = Cells(p); var v = c.SelectMany(a => Corners(a.Box)).ToList();
        return (v.Min(a => a.X), v.Max(a => a.X), v.Min(a => a.Y), v.Max(a => a.Y), c.Max(a => a.Z0 + a.Height));
    }

    /// <summary>So weit reichen die Räume von der Tür weg (für das Einlesen der Umgebung).</summary>
    static float FarOf(Plan p) { var e = Extent(p); return Math.Max(Reach_, Math.Max(Math.Max(-e.x0, e.x1), Math.Max(-e.y0, e.y1)) + 3); }

    // ================================================================== Grundriss messen

    class Plot
    {
        public float X0, Y0, Step, Turn; public int Nx, Ny;
        public bool[,] In;
        public Dictionary<float, List<Tri>> Slices;
        public float X(int i) => X0 + i * Step;
        public float Y(int j) => Y0 + j * Step;
        public bool At(Vector2 v)
        {
            int i = (int)MathF.Round((v.X - X0) / Step), j = (int)MathF.Round((v.Y - Y0) / Step);
            return i >= 0 && j >= 0 && i < Nx && j < Ny && In[i, j];
        }
        /// <summary>Anteil der Fläche, der im Haus liegt.</summary>
        public float Share(RoomBox r)
        {
            int n = 0, ok = 0;
            foreach (var x in Steps(-r.Left + 0.15f, r.Right - 0.15f, Step)) foreach (var y in Steps(r.Front + 0.15f, r.Back - 0.15f, Step)) { n++; if (At(new Vector2(x, y))) ok++; }
            return n == 0 ? 0 : (float)ok / n;
        }
    }

    /// <summary>Die Umgebung in den Achsen eines Flügels.</summary>
    class Axes
    {
        public List<Tri> Soup, Ground;
        public BoundingBox House;
    }

    /// <summary>Umgebung eines Hauses im Tür-Raum. Wird behalten, solange an derselben Tür gearbeitet wird.</summary>
    class Site
    {
        public string Key;
        public Matrix ToDoor;
        public List<Ent> Hull, Land;
        public Ent Main;
        public List<float> Turns = new();       // 0 und die Richtungen schräg stehender Flügel
        readonly Dictionary<float, Axes> axes = new();
        public readonly Dictionary<string, Plot> Plots = new();

        public Axes In(float turn)
        {
            if (axes.TryGetValue(turn, out var a)) return a;
            var m = ToDoor * Matrix.RotationZ(-turn * MathF.PI / 180);
            Vector3 mn = new(-10, 0, 0), mx = new(10, 12, 4);
            if (Main != null)
            {
                mn = new(float.MaxValue); mx = new(float.MinValue);
                var w = Main.W * m;
                foreach (var t in Main.M.Tris) foreach (var v in new[] { t.A, t.B, t.C }) { var q = Vector3.TransformCoordinate(v, w); mn = Vector3.Min(mn, q); mx = Vector3.Max(mx, q); }
            }
            return axes[turn] = new Axes { House = new BoundingBox(mn, mx), Soup = Soup(Hull, m, FarReach, up: Sky), Ground = Soup(Land, m, FarReach) };
        }
    }

    static Site site;

    static Site SiteOf(Ctx c, Opening door, string arch)
    {
        var key = $"{arch}|{door.Pos[0]:0.000}|{door.Pos[1]:0.000}|{door.Pos[2]:0.000}|{door.Dir[0]:0.0000}|{door.Dir[1]:0.0000}";
        if (site?.Key == key) return site;
        Program.Progress("Grundriss wird ausgemessen …");
        var ents = Near(c, door.P + Vector3.UnitZ, 40, 60);
        var main = ents.Where(e => e.Name.Equals(arch, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Box.Expand(0.5f).Contains(door.P + Vector3.UnitZ) == ContainmentType.Disjoint).ThenBy(e => (e.Box.Center - door.P).Length()).FirstOrDefault();
        var s = new Site { Key = key, ToDoor = Matrix.Invert(Frame(door.P, door.D)), Main = main, Hull = ents.Where(e => !e.Big && !Loose(e, arch)).ToList(), Land = ents.Where(e => e.Big).ToList() };
        s.Turns.Add(0);
        if (main != null)
        {
            // Wandrichtungen nach Fläche: Stehen Flügel schräg zur Haustür, bekommen sie eigene Achsen
            var sum = new float[90]; float all = 0; var walls = new List<(float a, float area)>();
            foreach (var t in main.M.Tris)
            {
                if (t.Decal) continue;
                var m = main.W * s.ToDoor;
                Vector3 a = Vector3.TransformCoordinate(t.A, m), n = Vector3.Cross(Vector3.TransformCoordinate(t.B, m) - a, Vector3.TransformCoordinate(t.C, m) - a);
                float area = n.Length() / 2; if (area < 0.02f) continue;
                n.Normalize(); if (Math.Abs(n.Z) > 0.1f) continue;
                float deg = MathF.Atan2(n.Y, n.X) * 180 / MathF.PI; deg -= MathF.Round(deg / 90) * 90;
                walls.Add((deg, area)); all += area; sum[((int)MathF.Round(deg) + 90) % 90] += area;
            }
            static float Off(float a, float b) { float d = a - b; return d - MathF.Round(d / 90) * 90; }
            while (s.Turns.Count < 3)
            {
                int best = Enumerable.Range(0, 90).Where(i => s.Turns.All(t => Math.Abs(Off(i, t)) > 4)).OrderByDescending(i => sum[i] + sum[(i + 1) % 90] + sum[(i + 89) % 90]).DefaultIfEmpty(-1).First();
                if (best < 0) break;
                var near = walls.Where(w => Math.Abs(Off(w.a, best)) < 1.6f).ToList(); float got = near.Sum(w => w.area);
                if (got < 20 || got < all * 0.05f) break;
                float turn = best + near.Sum(w => Off(w.a, best) * w.area) / got;
                s.Turns.Add(MathF.Round(turn > 45 ? turn - 90 : turn, 2));
            }
        }
        return site = s;
    }

    /// <summary>
    /// Welche Punkte liegen auf dieser Höhe im Haus und haben genug Platz bis zum Dach? Ähnlich wie beim Raum hinter der Tür (Largest), aber
    /// für den ganzen Grundriss. Wo sich Flügel durchdringen, sieht man die Wand des anderen von vorn; darum zählt auch, ob der Strahl unter dem
    /// Strich öfter aus einem Körper hinausgeht als hinein.
    /// </summary>
    static Plot PlotOf(Site s, float z0, float head, float turn)
    {
        var key = $"{z0:0.00}|{head:0.00}|{turn:0.00}";
        if (s.Plots.TryGetValue(key, out var p)) return p;
        const float step = 0.3f;
        var env = s.In(turn);
        float x0 = Math.Max(env.House.Minimum.X, -45), x1 = Math.Min(env.House.Maximum.X, 45), y0 = Math.Max(env.House.Minimum.Y, -45), y1 = Math.Min(env.House.Maximum.Y, 45);
        p = new Plot { Step = step, Turn = turn, X0 = MathF.Floor(x0 / step) * step, Y0 = MathF.Floor(y0 / step) * step };
        p.Nx = Math.Max(1, (int)MathF.Ceiling((x1 - p.X0) / step) + 1); p.Ny = Math.Max(1, (int)MathF.Ceiling((y1 - p.Y0) / step) + 1);
        float[] zs = { z0 + 0.4f, z0 + 1.1f, z0 + 1.8f, z0 + head };
        var votes = new int[p.Nx, p.Ny];
        void Line(List<Tri> near, Vector3 o, Vector3 d, int count, float first, Action<int> vote)
        {
            var hits = Along(near, o, d, FarReach * 2);
            // Kanten zwischen zwei Dreiecken nicht doppelt zählen
            for (int i = hits.Count - 1; i > 0; i--) if (hits[i].exit == hits[i - 1].exit && hits[i].k - hits[i - 1].k < 1e-3f) hits.RemoveAt(i);
            if (hits.Count == 0) return;
            int all = hits.Sum(h => h.exit ? 1 : -1), before = 0;
            for (int i = 0, h = 0; i < count; i++)
            {
                float at = first + i * step;
                while (h < hits.Count && hits[h].k <= at) { before += hits[h].exit ? 1 : -1; h++; }
                if (h < hits.Count && (hits[h].exit || all - before > 0)) vote(i);
                if (h > 0 && (!hits[h - 1].exit || before < 0)) vote(i);
            }
        }
        p.Slices = zs.ToDictionary(z => z, z => env.Soup.Where(t => t.Mn.Z <= z && t.Mx.Z >= z).ToList());
        foreach (var z in zs)
        {
            var ry = Rows(p.Slices[z], p.Ny, p.Y, step, t => t.Mn.Y, t => t.Mx.Y); var rx = Rows(p.Slices[z], p.Nx, p.X, step, t => t.Mn.X, t => t.Mx.X);
            for (int j = 0; j < p.Ny; j++) { int q = j; Line(ry[j], new Vector3(-FarReach, p.Y(j), z), Vector3.UnitX, p.Nx, p.X0 + FarReach, i => votes[i, q]++); }
            for (int i = 0; i < p.Nx; i++) { int q = i; Line(rx[i], new Vector3(p.X(i), -FarReach, z), Vector3.UnitY, p.Ny, p.Y0 + FarReach, j => votes[q, j]++); }
        }
        var strips = Rows(env.Soup.Where(t => t.Mx.Z > z0 + head && Math.Abs(t.N.Z) > 0.01f).ToList(), p.Nx, p.X, step, t => t.Mn.X, t => t.Mx.X);
        var land = Rows(env.Ground.Where(t => t.Mx.Z > z0 + 0.12f && t.Mn.Z < z0 + 2).ToList(), p.Nx, p.X, step, t => t.Mn.X, t => t.Mx.X);
        bool Dry(int i, int j) => float.IsFinite(Cast(strips[i], new Vector3(p.X(i), p.Y(j), z0 + head), Vector3.UnitZ, Sky, Facing.Any, out _))
            && !(Cast(land[i], new Vector3(p.X(i), p.Y(j), z0 + 2), -Vector3.UnitZ, 1.88f, Facing.Against, out _) < 1.88f);
        var raw = new bool[p.Nx, p.Ny];
        for (int i = 0; i < p.Nx; i++) for (int j = 0; j < p.Ny; j++) raw[i, j] = votes[i, j] >= 11 && Dry(i, j);
        // Schmale Lücken zwischen zwei Innenflächen (Innenwände, Säulen, doppelte Wände zwischen zwei Flügeln) schließen, sofern ein Dach darüber ist
        p.In = (bool[,])raw.Clone();
        bool Raw(int i, int j) => i >= 0 && j >= 0 && i < p.Nx && j < p.Ny && raw[i, j];
        for (int i = 0; i < p.Nx; i++)
            for (int j = 0; j < p.Ny; j++)
            {
                if (raw[i, j]) continue;
                bool Between(int dx, int dy)
                {
                    int a = 1, b = 1;
                    while (a < 4 && !Raw(i - dx * a, j - dy * a)) a++;
                    while (b < 4 && !Raw(i + dx * b, j + dy * b)) b++;
                    return a + b <= 4;
                }
                p.In[i, j] = (Between(1, 0) || Between(0, 1)) && Dry(i, j);
            }
        return s.Plots[key] = p;
    }

    /// <summary>Platz bis zum Dach über einer Fläche (vom Boden z0 aus).</summary>
    static float HeadRoom(Site s, RoomBox r, float z0)
    {
        var above = s.In(r.Turn).Soup.Where(t => t.Mx.Z > z0 + 1.2f && t.Mn.X < r.Right && t.Mx.X > -r.Left && t.Mn.Y < r.Back && t.Mx.Y > r.Front).ToList();
        return Limit(Steps(-r.Left + 0.1f, r.Right - 0.1f, 0.6f).SelectMany(x =>
        {
            var col = above.Where(t => t.Mn.X <= x + 0.001f && t.Mx.X >= x - 0.001f).ToList();
            return Steps(r.Front + 0.1f, r.Back - 0.1f, 0.6f).Select(y => Leave(col, new Vector3(x, y, z0 + 1.2f), Vector3.UnitZ, Sky));
        }).ToList(), 0.02f) + 1.2f;
    }

    static float Cm(float v) => MathF.Round(v, 2);

    /// <summary>Platz vor der Haustür, der frei bleiben muss.</summary>
    static RoomBox Doorstep(Opening d) => new() { Left = d.W / 2 + 0.15f, Right = d.W / 2 + 0.15f, Front = -1.3f, Back = 0 };

    /// <summary>
    /// Das beste noch freie Rechteck im Haus, das an einen vorhandenen Raum dieser Etage anschließt – auch in den Achsen schräg stehender Flügel.
    /// null = nichts Brauchbares mehr. anywhere = muss nicht anschließen.
    /// </summary>
    static RoomBox NextRoom(List<Plot> plots, List<RoomBox> have, Opening door, bool ground, HashSet<string> tried, Func<RoomBox, bool> fits, float minArea, bool anywhere = false)
    {
        var step = Doorstep(door);
        var free = plots.Select(p =>
        {
            var f = new bool[p.Nx, p.Ny];
            for (int i = 0; i < p.Nx; i++)
                for (int j = 0; j < p.Ny; j++)
                    if (p.In[i, j]) { var at = Spin(new Vector2(p.X(i), p.Y(j)), p.Turn); f[i, j] = !have.Any(r => Holds(r, at, Gap)) && !(ground && Holds(step, at, 0)); }
            return f;
        }).ToList();
        for (int turn = 0; turn < 25; turn++)
        {
            (float score, int plot, int a, int b, int c, int d) best = (0, 0, 0, 0, 0, 0);
            for (int g = 0; g < plots.Count; g++)
            {
                var p = plots[g];
                var up = new int[p.Nx];
                for (int j = 0; j < p.Ny; j++)
                {
                    for (int i = 0; i < p.Nx; i++) up[i] = free[g][i, j] ? up[i] + 1 : 0;
                    // Alle größtmöglichen Rechtecke, die in dieser Zeile enden
                    var st = new Stack<(int from, int h)>();
                    for (int i = 0; i <= p.Nx; i++)
                    {
                        int h = i < p.Nx ? up[i] : 0, from = i;
                        while (st.Count > 0 && st.Peek().h >= h)
                        {
                            var (f, hh) = st.Pop(); from = f;
                            if (hh == h) continue;
                            float w = (i - f) * p.Step, l = hh * p.Step, lo = Math.Min(w, l);
                            if (lo < 1.5f || w * l < minArea) continue;
                            float score = w * l * MathF.Pow(lo / Math.Max(w, l), 0.25f);
                            if (score <= best.score || tried.Contains($"{g}|{f}|{i - 1}|{j - hh + 1}|{j}")) continue;
                            var b = Raw(p, f, i - 1, j - hh + 1, j);
                            if (anywhere || have.Any(r => Beside(b, r))) best = (score, g, f, i - 1, j - hh + 1, j);
                        }
                        if (h > 0) st.Push((from, h));
                    }
                }
            }
            if (best.score == 0) return null;
            tried.Add($"{best.plot}|{best.a}|{best.b}|{best.c}|{best.d}");
            var box = Settle(plots[best.plot], Raw(plots[best.plot], best.a, best.b, best.c, best.d), have);
            if (box != null && Area(box) >= minArea && fits(box)) return box;
        }
        return null;
    }

    static RoomBox Raw(Plot p, int a, int b, int c, int d) => new() { Turn = p.Turn, Left = -(p.X(a) - 0.1f), Right = p.X(b) + 0.1f, Front = p.Y(c) - 0.1f, Back = p.Y(d) + 0.1f };

    /// <summary>Liegen zwei Räume nebeneinander, mit genug gemeinsamer Wand?</summary>
    static bool Beside(RoomBox a, RoomBox b)
    {
        if (!Meets(a, b, 0.8f)) return false;
        bool Wide(RoomBox r, RoomBox o)
        {
            for (int axis = 0; axis < 2; axis++)
            {
                float lo = axis == 0 ? -r.Left : r.Front, hi = axis == 0 ? r.Right : r.Back;
                var v = Half(Half(Corners(o, r.Turn).ToList(), 1 - axis, (axis == 0 ? r.Front : -r.Left) - 0.8f, true), 1 - axis, (axis == 0 ? r.Back : r.Right) + 0.8f, false);
                if (v.Count > 2 && Math.Min(hi, v.Max(q => q[axis])) - Math.Max(lo, v.Min(q => q[axis])) >= 1) return true;
            }
            return false;
        }
        return Wide(a, b) && Wide(b, a);
    }

    // Seiten eines Raums: 0 = links, 1 = rechts, 2 = vorn, 3 = hinten
    static float SideAt(RoomBox r, int side) => side switch { 0 => -r.Left, 1 => r.Right, 2 => r.Front, _ => r.Back };
    static void SetSide(RoomBox r, int side, float v) { if (side == 0) r.Left = -v; else if (side == 1) r.Right = v; else if (side == 2) r.Front = v; else r.Back = v; }

    /// <summary>So weit müsste die Kante nach außen (minus = nach innen) rücken, um an der Hauswand zu liegen. null = keine Wand in der Nähe.</summary>
    static float? ToWall(Plot p, RoomBox r, int side)
    {
        bool x = side < 2;
        float at = SideAt(r, side), sign = side % 2 == 0 ? -1 : 1, lo = x ? r.Front : -r.Left, hi = x ? r.Back : r.Right;
        var d = (x ? Vector3.UnitX : Vector3.UnitY) * sign;
        var v = Steps(lo + 0.15f, hi - 0.15f, 0.3f).SelectMany(q => p.Slices.Select(s => Along(s.Value, (x ? new Vector3(at, q, s.Key) : new Vector3(q, at, s.Key)) - d * 0.6f, d, 1.15f).Where(h => h.exit).Select(h => h.k).DefaultIfEmpty(float.PositiveInfinity).First())).ToList();
        return v.Count(float.IsFinite) > v.Count / 4 ? Pick(v, 0.06f) - 0.6f - Wall : null;
    }

    /// <summary>Kante, die sich mit einer dünnen Zwischenwand an einen Nachbarraum anschließt; null, wenn keiner nah genug ist (in/out = so weit darf sie wandern).</summary>
    static float? ToRoom(RoomBox r, int side, List<RoomBox> have, float inward, float outward)
    {
        bool x = side < 2; float at = SideAt(r, side); float? res = null;
        foreach (var n in have)
        {
            var band = Band(n, r.Turn, x ? 1 : 0, (x ? r.Front : -r.Left) + 0.2f, (x ? r.Back : r.Right) - 0.2f);
            if (band.Count < 3) continue;
            float lo = band.Min(v => x ? v.X : v.Y), hi = band.Max(v => x ? v.X : v.Y);
            if (side % 2 == 0) { if (hi < at + inward && hi > at - outward) res = Math.Max(res ?? float.MinValue, hi + Gap); }
            else if (lo > at - inward && lo < at + outward) res = Math.Min(res ?? float.MaxValue, lo - Gap);
        }
        return res;
    }

    /// <summary>Kanten genau an die Hauswand legen bzw. mit einer dünnen Zwischenwand an den Nachbarraum.</summary>
    static RoomBox Settle(Plot p, RoomBox r, List<RoomBox> have)
    {
        var b = new RoomBox { Turn = r.Turn, Left = r.Left, Right = r.Right, Front = r.Front, Back = r.Back };
        for (int side = 0; side < 4; side++) SetSide(b, side, ToRoom(r, side, have, 0.5f, 0.8f) ?? SideAt(r, side) + (ToWall(p, r, side) ?? 0) * (side % 2 == 0 ? -1 : 1));
        return Trim(b, have) && b.Left + b.Right > 1.4f && b.Back - b.Front > 1.4f ? Rounded(b) : null;
    }

    /// <summary>Von Hand gezogene Kanten einrasten lassen, wenn eine Wand oder ein Nachbarraum dicht daneben liegt.</summary>
    static void SnapSides(Plot p, RoomBox r, List<int> sides, List<RoomBox> have)
    {
        // Alle vier Seiten = frisch aufgezogener Raum: Was über das Haus hinausragt, fällt weg, und er darf weiter wandern
        bool fresh = sides.Count == 4; float reach = fresh ? 0.9f : 0.35f;
        if (fresh)
            for (int side = 0; side < 4; side++)
                for (int k = 0; k < 40 && r.Left + r.Right > 1.2f && r.Back - r.Front > 1.2f; k++)
                {
                    var strip = new RoomBox { Turn = r.Turn, Left = r.Left, Right = r.Right, Front = r.Front, Back = r.Back };
                    SetSide(strip, side ^ 1, SideAt(r, side) + (side % 2 == 0 ? 0.3f : -0.3f));
                    if (p.Share(strip) >= 0.5f) break;
                    SetSide(r, side, SideAt(r, side) + (side % 2 == 0 ? 0.15f : -0.15f));
                }
        foreach (var side in sides)
        {
            if (ToRoom(r, side, have, reach, reach) is { } at) { SetSide(r, side, at); continue; }
            if (ToWall(p, r, side) is { } d && Math.Abs(d) < Math.Min(reach, 0.55f)) SetSide(r, side, SideAt(r, side) + d * (side % 2 == 0 ? -1 : 1));
        }
    }

    static RoomBox Rounded(RoomBox b) { b.Left = Cm(b.Left); b.Right = Cm(b.Right); b.Front = Cm(b.Front); b.Back = Cm(b.Back); return b; }

    /// <summary>Raum so weit kürzen, dass er keinen anderen berührt (dort, wo am wenigsten verloren geht). false = nichts mehr übrig.</summary>
    static bool Trim(RoomBox b, IEnumerable<RoomBox> have)
    {
        foreach (var n in have)
        {
            if (!Meets(b, n, Gap - 0.011f)) continue;
            // Der Teil des anderen, der in diesen Raum ragt
            var v = Half(Half(Band(n, b.Turn, 0, -b.Left - Gap, b.Right + Gap), 1, b.Front - Gap, true), 1, b.Back + Gap, false);
            if (v.Count < 3) continue;
            float x0 = v.Min(q => q.X), x1 = v.Max(q => q.X), y0 = v.Min(q => q.Y), y1 = v.Max(q => q.Y), wide = b.Left + b.Right, deep = b.Back - b.Front;
            var cut = new (float lost, Action go)[]
            {
                ((x1 + Gap + b.Left) * deep, () => b.Left = -(x1 + Gap)), ((b.Right - x0 + Gap) * deep, () => b.Right = x0 - Gap),
                ((y1 + Gap - b.Front) * wide, () => b.Front = y1 + Gap), ((b.Back - y0 + Gap) * wide, () => b.Back = y0 - Gap),
            }.OrderBy(k => k.lost).First();
            cut.go();
            if (b.Left + b.Right < 0.9f || b.Back - b.Front < 0.9f) return false;
        }
        return true;
    }

    // ================================================================== Verbindungen

    static string Pair(string a, string b) => string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;

    /// <summary>
    /// Alle Stellen, an denen zwei Räume Wand an Wand liegen, mit Art und Lage der Öffnung. Bekannte Verbindungen behalten ihre Einstellung,
    /// neue bekommen die Art aus mode – bei Türen nur so viele, dass jeder Raum erreichbar ist.
    /// </summary>
    static List<Link> Connect(Plan p, string mode, Func<string, (float w, float h)> size, List<string> warnings)
    {
        var cells = Cells(p);
        var walls = cells.ToDictionary(c => c, c => Sides(c.Box));
        var old = new Dictionary<string, Link>();
        foreach (var l in p.Links ?? new()) if (l.A != null && l.B != null) old[Pair(l.A, l.B)] = l;
        var stairs = p.Stairs?.Rect(Pitch(p), CoreWall + 0.02f);
        var res = new List<Link>(); var auto = new List<(Link l, float share)>();
        var places = new Dictionary<Link, Action>();
        for (int i = 0; i < cells.Count; i++)
            for (int j = i + 1; j < cells.Count; j++)
            {
                Cell a = cells[i], b = cells[j];
                if (a.Level != b.Level || a.X == null && b.X == null || !Meets(a.Box, b.Box, MaxGap)) continue;
                // Das Wandpaar mit der längsten gemeinsamen Strecke. Wand von B in den Achsen der Wand von A: y = y0 + (u − u0) · tilt
                (float len, int sa, int sb, float lo, float hi, float y, float tilt) pair = (0, 0, 0, 0, 0, 0, 0);
                for (int m = 0; m < 4; m++)
                    for (int n = 0; n < 4; n++)
                    {
                        Side s = walls[a][m], t = walls[b][n];
                        if (Vector3.Dot(s.Out, t.Out) > -0.8f) continue;
                        Vector3 q0 = Vector3.TransformCoordinate(Vector3.TransformCoordinate(new Vector3(t.U0, t.Wall, 0), t.ToDoor), s.FromDoor), q1 = Vector3.TransformCoordinate(Vector3.TransformCoordinate(new Vector3(t.U1, t.Wall, 0), t.ToDoor), s.FromDoor);
                        if (q0.X > q1.X) (q0, q1) = (q1, q0);
                        float tilt = (q1.Y - q0.Y) / (q1.X - q0.X), y = q0.Y - q0.X * tilt;      // Wandlinie von B
                        float lo = Math.Max(s.U0, q0.X), hi = Math.Min(s.U1, q1.X);
                        // Abstand muss zwischen „gerade noch eine Wand“ und „höchstens so dick“ liegen
                        foreach (var (limit, less) in new[] { (0.04f, false), (MaxGap, true) })
                        {
                            float g0 = s.Wall - (y + lo * tilt), g1 = s.Wall - (y + hi * tilt);
                            bool in0 = less ? g0 <= limit : g0 >= limit, in1 = less ? g1 <= limit : g1 >= limit;
                            if (in0 && in1) continue;
                            if (!in0 && !in1) { hi = lo; break; }
                            float at = (s.Wall - limit - y) / tilt;
                            if (in0) hi = at; else lo = at;
                        }
                        if (hi - lo > pair.len) pair = (hi - lo, m, n, lo, hi, y, tilt);
                    }
                if (pair.len < MinShare) continue;
                Side wa = walls[a][pair.sa], wb = walls[b][pair.sb];
                // Teile der Wand, die frei bleiben müssen: Haustür und Treppenhaus im Hauptraum
                var busy = new List<(float a, float b)>();
                if (a.Main)
                {
                    if (stairs is { } q)
                    {
                        Vector3 e = Vector3.TransformCoordinate(new Vector3(q.x0, q.y0, 0), wa.FromDoor), f = Vector3.TransformCoordinate(new Vector3(q.x1, q.y1, 0), wa.FromDoor);
                        if (Math.Min(e.Y, f.Y) - wa.Wall < 0.75f) busy.Add((Math.Min(e.X, f.X) - 0.05f, Math.Max(e.X, f.X) + 0.05f));
                    }
                    if (a.Level == 0 && pair.sa == 0) busy.Add((-p.Door.W / 2 - 0.15f, p.Door.W / 2 + 0.15f));
                }
                var free = new List<(float a, float b)>(); float from = pair.lo;
                foreach (var k in busy.OrderBy(k => k.a)) { if (k.b <= pair.lo || k.a >= pair.hi) continue; if (k.a > from) free.Add((from, k.a)); from = Math.Max(from, k.b); }
                if (from < pair.hi) free.Add((from, pair.hi));
                free.RemoveAll(k => k.b - k.a < MinShare);
                if (free.Count == 0) continue;
                old.TryGetValue(Pair(a.Id, b.Id), out var have);
                var l = new Link { A = a.Id, B = b.Id, Kind = have?.Kind, At = have?.At, W = have?.W, Door = have?.Door, HingeRight = have?.HingeRight ?? false, Level = a.Level, Sa = pair.sa, Sb = pair.sb };
                void Place()
                {
                    var most = free.OrderByDescending(k => k.b - k.a).First();
                    if (l.At is { } want) most = free.OrderBy(k => want >= k.a && want <= k.b ? 0 : Math.Min(Math.Abs(want - k.a), Math.Abs(want - k.b))).First();
                    float room = most.b - most.a, low = Math.Min(a.Height, b.Height), w, u = (most.a + most.b) / 2;
                    l.Lo = most.a; l.Hi = most.b;
                    if (l.Kind is "offen" or "wand") { w = room; l.H = low; }
                    else
                    {
                        float high; (w, high) = l.Kind == "tuer" ? size(l.Door) : (Math.Min(Math.Max(l.W ?? 1.1f, 0.7f), Math.Max(0.7f, room)), 2.1f);
                        if (l.Kind == "tuer" && (w > room - 0.04f || high > low - 0.02f)) { l.Kind = "durchgang"; w = Math.Min(1.1f, room); high = 2.1f; if (have?.Kind == "tuer") warnings.Add("Zwischen zwei Räumen ist für eine Tür zu wenig Platz – dort bleibt es ein Durchgang."); }
                        l.H = Math.Min(high, low - 0.03f);
                        float edge = Math.Min(0.1f, (room - w) / 2);
                        u = Math.Min(Math.Max(l.At ?? u, most.a + edge + w / 2), Math.Max(most.a + edge + w / 2, most.b - edge - w / 2));
                        if (l.At != null) l.At = u;
                    }
                    l.U0 = u - w / 2; l.U1 = u + w / 2;
                    Vector3 On(float x, bool far) => Vector3.TransformCoordinate(new Vector3(x, far ? pair.y + x * pair.tilt : wa.Wall, 0), wa.ToDoor);
                    l.G0 = wa.Wall - (pair.y + l.U0 * pair.tilt); l.G1 = wa.Wall - (pair.y + l.U1 * pair.tilt);
                    float v0 = Vector3.TransformCoordinate(On(l.U0, true), wb.FromDoor).X, v1 = Vector3.TransformCoordinate(On(l.U1, true), wb.FromDoor).X;
                    l.V0 = Math.Max(wb.U0, Math.Min(v0, v1)); l.V1 = Math.Min(wb.U1, Math.Max(v0, v1));
                    l.Pts = new[] { On(l.U0, false), On(l.U1, false), On(l.U1, true), On(l.U0, true) }.SelectMany(v => new[] { v.X, v.Y }).ToArray();
                }
                places[l] = Place;
                if (l.Kind == null) { auto.Add((l, pair.len)); l.Kind = mode == "tuer" ? "?" : "offen"; }
                if (l.Kind != "?") Place();
                res.Add(l);
            }
        // Türen: von der Haustür aus jeden Raum genau einmal anbinden, die breiteste gemeinsame Wand zuerst
        var seen = Reachable(p, res);
        while (auto.Where(k => k.l.Kind == "?" && seen.Contains(k.l.A) != seen.Contains(k.l.B)).OrderByDescending(k => k.share).Select(k => k.l).FirstOrDefault() is { } next)
        {
            next.Kind = "tuer"; places[next]();
            seen = Reachable(p, res);
        }
        foreach (var l in res.Where(l => l.Kind == "?")) { l.Kind = "wand"; places[l](); }
        return res;
    }

    /// <summary>Räume, in die man von der Haustür aus kommt.</summary>
    static HashSet<string> Reachable(Plan p, List<Link> links)
    {
        var seen = Levels(p).Select((_, k) => "e" + k).ToHashSet();      // die Etagen verbindet die Treppe
        for (bool more = true; more;)
        {
            more = false;
            foreach (var l in links.Where(l => l.Kind is "offen" or "durchgang" or "tuer" && seen.Contains(l.A) != seen.Contains(l.B))) { seen.Add(l.A); seen.Add(l.B); more = true; }
        }
        return seen;
    }

    static (float w, float h) InnerSize(Ctx c, string door)
    {
        if (GtaDoor(c, string.IsNullOrEmpty(door) ? InnerDoor : door) is not { } d) throw new UserError("Bitte für die Verbindung eine Tür aus GTA auswählen.");
        return (MathF.Round(d.size.X + 0.02f, 3), MathF.Round(d.size.Z + 0.01f, 3));
    }

    // ================================================================== Befehl

    static string NewId(IEnumerable<Extra> have) { int i = 1; while (have.Any(x => x.Id == "r" + i)) i++; return "r" + i; }

    /// <summary>
    /// Grundriss und Räume. extras null = Räume automatisch vorschlagen, sonst die vorhandenen prüfen und ihre Verbindungen neu berechnen.
    /// addLevel = zusätzlich den nächsten freien Raum auf dieser Etage suchen (-1 = nein). snap/sides = gerade von Hand geänderter Raum und seine Kanten
    /// (0 links, 1 rechts, 2 vorn, 3 hinten): Er rastet an Wänden ein, und andere Räume machen ihm Platz.
    /// </summary>
    public static object Shape(Ctx c, Plan p, string mode, bool auto, int addLevel, string snap = null, float[] sides = null)
    {
        if (p?.Door == null || p.Room == null) throw new UserError("Tür oder Raum fehlt.");
        var warnings = new List<string>();
        p.Levels ??= new(); p.Floors = p.Levels.Count + 1;
        if (p.Floors == 1) p.Stairs = null;
        p.Extras = auto || p.Extras == null ? new() : p.Extras.Take(MaxExtras).ToList();
        if (auto) p.Links = new();
        var s = SiteOf(c, p.Door, p.Arch);
        float pitch = Pitch(p);
        // Mit einer Etage darüber darf kein Raum höher sein als der Hauptraum
        float Most(int level) => p.Floors > 1 ? p.Room.Height : 2.7f;
        // Jede Achsrichtung misst für sich; was eine davon im Haus sieht, gilt für alle
        var joined = new Dictionary<(int, float), Plot>();
        Plot On(int level, float turn = 0)
        {
            if (joined.TryGetValue((level, turn), out var have)) return have;
            float head = p.Floors > 1 ? p.Room.Height - 0.1f : 2.2f;
            var own = PlotOf(s, level * pitch, head, turn);
            var others = s.Turns.Where(t => t != turn).Select(t => PlotOf(s, level * pitch, head, t)).ToList();
            var all = new Plot { X0 = own.X0, Y0 = own.Y0, Step = own.Step, Turn = turn, Nx = own.Nx, Ny = own.Ny, Slices = own.Slices, In = (bool[,])own.In.Clone() };
            if (others.Count > 0)
                for (int i = 0; i < all.Nx; i++)
                    for (int j = 0; j < all.Ny; j++)
                        if (!all.In[i, j]) { var at = new Vector2(all.X(i), all.Y(j)); all.In[i, j] = others.Any(o => o.At(Spin(at, turn - o.Turn))); }
            return joined[(level, turn)] = all;
        }
        List<RoomBox> Have(int level) => Levels(p).Where((_, k) => k == level).Concat(p.Extras.Where(x => x.Level == level)).ToList();
        float Measure_(Extra x)
        {
            float top = HeadRoom(s, x, x.Level * pitch) - Wall;
            if (!x.Fixed) x.Height = Cm(Math.Clamp(float.IsFinite(top) ? top : 2.5f, 2.1f, Most(x.Level)));
            else x.Height = Math.Clamp(x.Height, 1.9f, p.Floors > 1 ? p.Room.Height : 5);
            return top;
        }
        var tried = new HashSet<string>();
        bool Grow(int level, float area, bool anywhere = false)
        {
            if (p.Extras.Count >= MaxExtras) return false;
            Extra made = null;
            NextRoom(s.Turns.Select(t => On(level, t)).ToList(), Have(level), p.Door, level == 0, tried, box =>
            {
                var x = new Extra { Id = NewId(p.Extras), Level = level, Turn = box.Turn, Left = box.Left, Right = box.Right, Front = box.Front, Back = box.Back };
                if (Measure_(x) < 2.1f) return false;      // zu niedrig (Dachschräge)
                p.Extras.Add(x);
                if (anywhere) { made = x; return true; }
                // Nur Räume, in die man auch hineinkommt
                var links = Connect(p, "offen", d => (0.9f, 2.1f), new());
                if (links.Any(l => l.A == x.Id || l.B == x.Id)) { made = x; return true; }
                p.Extras.Remove(x);
                return false;
            }, area, anywhere);
            return made != null;
        }
        if (auto)
        {
            // Bei hohen Häusern nur das Erdgeschoss, sonst werden es zu viele Räume
            for (int level = 0; level < (p.Floors > 3 ? 1 : p.Floors); level++)
            {
                Program.Progress(p.Floors > 1 ? $"Räume in Etage {level + 1} werden gesucht …" : "Räume werden gesucht …");
                int most = Math.Min(p.Floors > 1 ? 5 : 8, MaxExtras - p.Extras.Count);
                var before = p.Extras.ToList();
                // Zwei Wege, der mit mehr Fläche gewinnt: Raum an Raum setzen – oder erst die großen Flügel suchen und dann verbinden, was sich berührt
                (float area, List<Extra> list) best = (-1, new());
                foreach (bool wings in new[] { false, true })
                {
                    p.Extras = before.ToList(); tried.Clear();
                    int Mine() => p.Extras.Count(x => x.Level == level);
                    if (wings)
                    {
                        for (int i = 0; i < 4 && Mine() < most && Grow(level, 20, true); i++) { }
                        for (int i = 0; i < 4 && Mine() < most; i++) if (!Grow(level, 5)) break;
                        var reach = Reachable(p, Connect(p, "offen", d => (0.9f, 2.1f), new()));
                        p.Extras.RemoveAll(x => x.Level == level && !reach.Contains(x.Id));
                    }
                    while (Mine() < most && Grow(level, 6)) { }
                    float area = p.Extras.Where(x => x.Level == level).Sum(Area) - Mine() * 3;      // lieber wenige große als viele kleine
                    if (area > best.area) best = (area, p.Extras);
                }
                p.Extras = best.list;
            }
        }
        else
        {
            var gone = new List<Extra>();
            var order = p.Extras.OrderBy(x => x.Id == snap ? 0 : 1).ToList();
            var moved = order.FirstOrDefault(x => x.Id == snap);
            foreach (var x in p.Extras) x.Turn = Math.Clamp(x.Turn, -89, 89);
            if (moved != null && moved.Level < p.Floors) SnapSides(On(moved.Level, moved.Turn), moved, (sides ?? Array.Empty<float>()).Select(v => (int)v).ToList(), Have(moved.Level).Where(r => r != moved).ToList());
            else if (snap is { Length: > 1 } && snap[0] == 'e' && int.TryParse(snap[1..], out var lv) && lv >= 0 && lv < p.Floors)
            {
                // Hauptraum: Haustür und Treppenhaus müssen darin bleiben
                var r = Levels(p)[lv];
                SnapSides(On(lv), r, (sides ?? Array.Empty<float>()).Select(v => (int)v).ToList(), new());
                if (lv == 0) { r.Left = Math.Max(r.Left, p.Door.W / 2 + 0.05f); r.Right = Math.Max(r.Right, p.Door.W / 2 + 0.05f); r.Back = Math.Max(r.Back, r.Front + 1); }
                if (p.Stairs?.Rect(pitch) is { } q) { r.Left = Math.Max(r.Left, -q.x0); r.Right = Math.Max(r.Right, q.x1); r.Front = Math.Min(r.Front, q.y0); r.Back = Math.Max(r.Back, q.y1); }
                Rounded(r);
            }
            foreach (var x in order)
            {
                if (x.Level < 0 || x.Level >= p.Floors) { gone.Add(x); continue; }
                Rounded(x);
                var others = Levels(p).Where((_, k) => k == x.Level).Concat(order.TakeWhile(o => o != x).Where(o => o.Level == x.Level && !gone.Contains(o)));
                if (x.Level == 0) others = others.Append(Doorstep(p.Door));
                if (!Trim(x, others)) { gone.Add(x); continue; }
                Rounded(x);
                Measure_(x);
            }
            foreach (var x in gone) p.Extras.Remove(x);
            if (gone.Count > 0) warnings.Add(gone.Count == 1 ? "Ein Raum hatte keinen Platz mehr und wurde entfernt." : $"{gone.Count} Räume hatten keinen Platz mehr und wurden entfernt.");
        }
        bool added = false;
        if (addLevel >= 0 && addLevel < p.Floors) added = Grow(addLevel, 3);
        p.Links = Connect(p, mode, d => InnerSize(c, d), warnings);
        // Hinweise
        var ok = Reachable(p, p.Links); var cells = Cells(p);
        foreach (var k in cells.Where(k => k.X != null))
        {
            var label = string.IsNullOrWhiteSpace(k.X.Name) ? $"Zimmer {p.Extras.IndexOf(k.X) + 1}" : $"„{k.X.Name}“";
            if (!ok.Contains(k.Id)) warnings.Add($"{label} hat keinen Zugang. Bitte an einen anderen Raum heranziehen oder die Verbindung öffnen.");
            if (On(k.Level, k.Box.Turn).Share(k.Box) < 0.9f) warnings.Add($"{label} ragt aus dem Haus heraus oder ins Dach.");
            else if (HeadRoom(s, k.Box, k.Z0) is var h && float.IsFinite(h) && h < k.Height - 0.05f) warnings.Add($"{label} stößt oben ans Dach (Platz: {h - Wall:0.00} m).");
        }
        return new
        {
            turns = s.Turns, room = p.Room, levels = p.Levels, extras = p.Extras, links = p.Links, added, warnings = warnings.Distinct().ToList(), rooms = cells.Count,
            grids = Enumerable.Range(0, p.Floors).Select(k =>
            {
                var g = On(k);
                return new { x0 = g.X0, y0 = g.Y0, step = g.Step, nx = g.Nx, ny = g.Ny, rows = Enumerable.Range(0, g.Ny).Select(j => string.Concat(Enumerable.Range(0, g.Nx).Select(i => g.In[i, j] ? '1' : '0'))).ToList() };
            }).ToList(),
        };
    }

    /// <summary>Räume und Verbindungen vor dem Bauen prüfen.</summary>
    static void CheckRooms(Ctx c, Plan p)
    {
        p.Extras ??= new(); p.Links ??= new();
        if (p.Extras.Count == 0) { p.Links = new(); return; }
        if (p.Extras.Count > MaxExtras) throw new UserError($"Mehr als {MaxExtras} zusätzliche Räume gehen nicht.");
        p.Extras.RemoveAll(x => x.Level >= p.Floors || x.Level < 0);
        foreach (var x in p.Extras)
        {
            if (string.IsNullOrEmpty(x.Id) || p.Extras.Count(o => o.Id == x.Id) > 1 || x.Id[0] == 'e') x.Id = NewId(p.Extras);
            if (x.Left + x.Right < 0.85f || x.Back - x.Front < 0.85f || x.Height < 1.8f) throw new UserError("Einer der Räume ist zu klein.");
            if (p.Floors > 1) x.Height = Math.Min(x.Height, p.Room.Height);
        }
        var cells = Cells(p);
        foreach (var a in cells) foreach (var b in cells) if (a.No < b.No && a.Level == b.Level && Meets(a.Box, b.Box, 0.04f)) throw new UserError("Zwei Räume überschneiden sich. Bitte im Grundriss auseinanderziehen.");
        if (cells.Any(a => a.X != null && a.Level == 0 && Meets(a.Box, Doorstep(p.Door), 0))) throw new UserError("Ein Raum liegt vor der Haustür. Bitte im Grundriss verschieben.");
        p.Links = Connect(p, "offen", d => InnerSize(c, d), new());
        var ok = Reachable(p, p.Links);
        if (cells.FirstOrDefault(k => !ok.Contains(k.Id)) is { } lost) throw new UserError($"Der Raum „{lost.X?.Name ?? lost.Name}“ hat keinen Zugang. Bitte im Grundriss verbinden oder löschen.");
    }
}
