using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>Mehrere Etagen: wie viele passen in das Gebäude, wo steht die Treppe, und die Treppe selbst (Modell und Kollision).</summary>
public static partial class WalkIn
{
    /// <summary>Höchstens so viele Etagen (die Raum-Nummer in der Kollision reicht nur bis 31, und jede Etage kostet Leistung).</summary>
    const int MaxFloors = 10;
    const float Slab = 0.3f;            // Decke zwischen zwei Etagen
    const float FlightW = 1.1f, Spine = 0.1f, StairW = FlightW * 2 + Spine, Tread = 0.28f, Landing = 1.1f, FreeAhead = 1.1f, CoreWall = 0.1f;

    /// <summary>
    /// Treppenhaus mit zwei Läufen und einem Podest dazwischen. X/Y = Mitte der offenen Seite im Tür-Raum, Turn = Drehung in 90°-Schritten.
    /// Eigene Achsen: u quer (links geht es hinauf, rechts kommt man von unten an), v von der offenen Seite nach hinten.
    /// </summary>
    public class StairBox
    {
        public float X { get; set; }
        public float Y { get; set; }
        public int Turn { get; set; }
        internal Vector3 U => (Turn & 3) switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, 2 => -Vector3.UnitX, _ => -Vector3.UnitY };
        internal Vector3 V => (Turn & 3) switch { 0 => Vector3.UnitY, 1 => -Vector3.UnitX, 2 => -Vector3.UnitY, _ => Vector3.UnitX };
        internal Vector3 At(float u, float v, float z) => new Vector3(X, Y, z) + U * u + V * v;
        /// <summary>Grundfläche im Tür-Raum.</summary>
        internal (float x0, float x1, float y0, float y1) Rect(float pitch, float grow = 0)
        {
            Vector3 a = At(-StairW / 2 - grow, -grow, 0), b = At(StairW / 2 + grow, StairDepth(pitch) + grow, 0);
            return (Math.Min(a.X, b.X), Math.Max(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y));
        }
    }

    /// <summary>Stufen je Etage: immer gerade, damit das Podest genau in der Mitte liegt.</summary>
    static int Risers(float pitch) => 2 * (int)MathF.Ceiling(pitch / 0.19f / 2);
    static float StairDepth(float pitch) => (Risers(pitch) / 2 - 1) * Tread + Landing;

    /// <summary>Alle Etagen eines Plans, unten beginnend.</summary>
    static List<RoomBox> Levels(Plan p) => (p.Levels ?? new()).Prepend(p.Room).ToList();
    static float Pitch(Plan p) => p.Room.Height + Slab;

    static float Area(RoomBox r) => (r.Left + r.Right) * (r.Back - r.Front);

    // ================================================================== Etagen einmessen

    /// <summary>Größtes Rechteck auf dieser Höhe, das im Gebäude und über dem Raum darunter liegt. null = hier passt keine Etage mehr.</summary>
    static RoomBox Above(List<Tri> soup, RoomBox below, float z0, float h, float reach)
    {
        float wide = below.Left + below.Right, deep = below.Back - below.Front;
        const float edge = 0.05f;
        int nx = Math.Clamp((int)MathF.Ceiling(wide / 0.3f), 8, 48) + 1, ny = Math.Clamp((int)MathF.Ceiling(deep / 0.3f), 8, 48) + 1;
        float sx = (wide - edge * 2) / (nx - 1), sy = (deep - edge * 2) / (ny - 1);
        float X(int i) => -below.Left + edge + i * sx;
        float Y(int j) => below.Front + edge + j * sy;
        var votes = Votes(soup, new[] { z0 + 0.3f, z0 + 1.3f, z0 + h - 0.1f }, nx, X, ny, Y, sx, sy, reach, out _);
        var strips = Rows(soup.Where(t => t.Mx.Z > z0 + h - 0.1f && Math.Abs(t.N.Z) > 0.01f).ToList(), nx, X, sx, t => t.Mn.X, t => t.Mx.X);
        var bad = new int[nx + 1, ny + 1];
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                bool inside = votes[i, j] >= 9 && float.IsFinite(Cast(strips[i], new Vector3(X(i), Y(j), z0 + h - 0.1f), Vector3.UnitZ, Sky, Facing.Any, out _));
                bad[i + 1, j + 1] = (inside ? 0 : 1) + bad[i, j + 1] + bad[i + 1, j] - bad[i, j];
            }
        (float score, int a, int b, int c, int d) best = (0, 0, 0, 0, 0);
        for (int a = 0; a < nx; a++)
            for (int b = nx - 1; b > a; b--)
                for (int c = 0; c < ny; c++)
                    for (int d = ny - 1; d > c; d--)
                    {
                        float w = (b - a) * sx, l = (d - c) * sy, score = w * l * MathF.Pow(Math.Min(w, l) / Math.Max(w, l), 0.25f);
                        if (score <= best.score) break;
                        int n = bad[b + 1, d + 1] - bad[a, d + 1] - bad[b + 1, c] + bad[a, c];
                        if (n > (b - a + 1) * (d - c + 1) * 0.01f) continue;
                        best = (score, a, b, c, d); break;
                    }
        if (best.score == 0) return null;
        var r = new RoomBox
        {
            Left = best.a == 0 ? below.Left : Cm(-X(best.a) - Wall), Right = best.b == nx - 1 ? below.Right : Cm(X(best.b) - Wall),
            Front = best.c == 0 ? below.Front : Cm(Y(best.c) + Wall), Back = best.d == ny - 1 ? below.Back : Cm(Y(best.d) - Wall), Height = h,
        };
        return Math.Min(r.Left + r.Right, r.Back - r.Front) < 2.6f ? null : r;
    }

    /// <summary>So viele Etagen übereinander, wie hineinpassen (ohne die unterste). Jede liegt ganz über der darunter und hat Platz für die Treppe.</summary>
    static List<RoomBox> Stack(List<Tri> soup, RoomBox ground, float h, int max, float hw, float reach)
    {
        var res = new List<RoomBox>();
        var below = ground;
        for (int k = 1; k < max; k++)
        {
            var up = Above(soup, below, k * (h + Slab), h, reach);
            if (up == null || PlaceStairs(ground, up, h + Slab, hw, null) == null) break;
            res.Add(up); below = up;
        }
        return res;
    }

    /// <summary>
    /// Platz für das Treppenhaus: in einer Ecke der obersten (kleinsten) Etage, davor überall mindestens 1,1 m frei und nicht im Weg der Tür.
    /// windows = Fenster im Tür-Raum (Mitte); davor soll die Treppe möglichst nicht stehen.
    /// </summary>
    static StairBox PlaceStairs(RoomBox ground, RoomBox top, float pitch, float hw, List<Vector3> windows)
    {
        float depth = StairDepth(pitch);
        (float score, StairBox s) best = (float.NegativeInfinity, null);
        for (int turn = 0; turn < 4; turn++)
        {
            var o = new StairBox { Turn = turn };
            // Raum in den Achsen der Treppe
            Vector3 a = new(-top.Left, top.Front, 0), b = new(top.Right, top.Back, 0);
            float ua = Math.Min(Vector3.Dot(a, o.U), Vector3.Dot(b, o.U)), ub = Math.Max(Vector3.Dot(a, o.U), Vector3.Dot(b, o.U));
            float va = Math.Min(Vector3.Dot(a, o.V), Vector3.Dot(b, o.V)), vb = Math.Max(Vector3.Dot(a, o.V), Vector3.Dot(b, o.V));
            if (vb - depth - FreeAhead < va || ub - ua < StairW + CoreWall + 0.9f) continue;
            foreach (var u in new[] { ua + StairW / 2, ub - StairW / 2 })
            {
                var p = o.U * u + o.V * (vb - depth);
                var s = new StairBox { X = MathF.Round(p.X, 3), Y = MathF.Round(p.Y, 3), Turn = turn };
                var (x0, x1, y0, y1) = s.Rect(pitch, CoreWall + 0.02f);
                if (x0 < hw + 0.25f && x1 > -hw - 0.25f && y0 < ground.Front + 1.5f) continue;      // Weg zur Tür
                var mid = s.At(0, depth / 2, 0);
                float score = Math.Min(mid.Length(), 9);
                // An den Außenwänden des Erdgeschosses steht sie besser als mitten im Raum
                if (Math.Min(x0 + ground.Left, ground.Right - x1) < 0.5f) score += 2;
                if (Math.Min(y0 - ground.Front, ground.Back - y1) < 0.5f) score += 2;
                if (windows != null) score -= 1.5f * windows.Count(w => w.X > x0 - 0.6f && w.X < x1 + 0.6f && w.Y > y0 - 0.6f && w.Y < y1 + 0.6f);
                if (score > best.score + 0.01f) best = (score, s);
            }
        }
        return best.s;
    }

    /// <summary>Plan mit mehreren Etagen prüfen: Etagen passend ineinander schachteln, die Treppe muss auf jeder Platz haben.</summary>
    static void CheckFloors(Plan p)
    {
        if (p.Floors <= 1 || p.Levels == null || p.Levels.Count == 0 || p.Stairs == null) { p.Floors = 1; p.Levels = new(); p.Stairs = null; return; }
        p.Floors = Math.Min(p.Floors, Math.Min(MaxFloors, p.Levels.Count + 1));
        p.Levels = p.Levels.Take(p.Floors - 1).ToList();
        if (p.Room.Height > 3.6f) throw new UserError("Mit mehreren Etagen darf ein Raum höchstens 3,60 m hoch sein.");
        var below = p.Room;
        // Mit weiteren Räumen darf eine Etage auch neben dem Hauptraum darunter liegen, nur das Treppenhaus muss überall hineinpassen
        bool free = p.Extras is { Count: > 0 };
        if (free) foreach (var l in p.Levels) l.Height = p.Room.Height;
        else foreach (var l in p.Levels)
        {
            l.Left = Math.Min(l.Left, below.Left); l.Right = Math.Min(l.Right, below.Right); l.Front = Math.Max(l.Front, below.Front); l.Back = Math.Min(l.Back, below.Back); l.Height = p.Room.Height;
            below = l;
        }
        var (x0, x1, y0, y1) = p.Stairs.Rect(Pitch(p), -0.02f);
        if (Levels(p).Any(l => x0 < -l.Left || x1 > l.Right || y0 < l.Front || y1 > l.Back)) throw new UserError("Die Treppe passt nicht in jede Etage. Bitte weniger Etagen nehmen oder den Raum mit der Treppe größer machen.");
    }

    // ================================================================== Treppe bauen

    /// <summary>Kiste im Treppenhaus (u, v, z).</summary>
    static void StairBoxQuad(Builder b, Finish f, Func<float, float, float, Vector3> at, float u0, float u1, float v0, float v1, float z0, float z1)
        => Prism(b, f, at, new[] { new Vector2(v0, z0), new Vector2(v1, z0), new Vector2(v1, z1), new Vector2(v0, z1) }, u0, u1);

    /// <summary>Körper mit vier Ecken im Längsschnitt (v, z), über die Breite u0…u1 gezogen.</summary>
    static void Prism(Builder b, Finish f, Func<float, float, float, Vector3> at, Vector2[] q, float u0, float u1)
    {
        Vector3 zero = at(0, 0, 0), U = at(1, 0, 0) - zero, V = at(0, 1, 0) - zero;
        Vector3 P(float u, Vector2 p) => at(u, p.X, p.Y);
        b.Quad(f, P(u0, q[0]), P(u0, q[1]), P(u0, q[2]), P(u0, q[3]), -U, V, -Vector3.UnitZ);
        b.Quad(f, P(u1, q[0]), P(u1, q[1]), P(u1, q[2]), P(u1, q[3]), U, V, -Vector3.UnitZ);
        var mid = (q[0] + q[1] + q[2] + q[3]) / 4;
        for (int i = 0; i < 4; i++)
        {
            Vector2 a = q[i], c = q[(i + 1) % 4], d = c - a;
            if (d.Length() < 1e-4f) continue;
            d.Normalize();
            var n = new Vector2(d.Y, -d.X);
            if (Vector2.Dot(n, a - mid) < 0) n = -n;
            b.Quad(f, P(u0, a), P(u1, a), P(u1, c), P(u0, c), V * n.X + Vector3.UnitZ * n.Y, U, V * d.X + Vector3.UnitZ * d.Y);
        }
    }

    /// <summary>
    /// Treppenhaus einer Etage: Läufe, Podest, Brüstung in der Mitte, Wände ringsum. k = Etage (0 = unten), n = Anzahl der Etagen.
    /// gap(Richtung) = Abstand zur Raumwand dahinter; solid nimmt Kisten für die Kollision, ramp schräge Platten.
    /// </summary>
    static void Staircase(Builder b, StairBox s, Vector3 origin, float pitch, float height, int k, int n, Finish wall, RoomBox room, Action<Vector3, Vector3, int, bool> solid, Action<Collision.Part> part)
    {
        float z0 = k * pitch, depth = StairDepth(pitch);
        int half = Risers(pitch) / 2, treads = half - 1;
        float h = pitch / (half * 2), L = treads * Tread, W = StairW / 2, m = z0 + half * h, up = h / Tread;
        bool top = k == n - 1, ground = k == 0;
        Vector3 At(float u, float v, float z) => s.At(u, v, z) - origin;
        void Box(Finish f, float u0, float u1, float v0, float v1, float a, float z, bool stairs = false, bool show = true)
        {
            if (u1 - u0 < 0.005f || v1 - v0 < 0.005f || z - a < 0.005f) return;
            if (show) StairBoxQuad(b, f, At, u0, u1, v0, v1, a, z);
            Vector3 p = s.At(u0, v0, a), q = s.At(u1, v1, z);
            solid(Vector3.Min(p, q), Vector3.Max(p, q), f.Sound, stairs);
        }
        // Schräge Platte entlang einer Linie (v0,a)–(v1,z) im Längsschnitt; thick nach unten
        void Slope(float u0, float u1, Vector2 a, Vector2 z, float thick, int sound, bool stairs)
        {
            var d = z - a; float len = d.Length(), angle = MathF.Atan2(d.Y, d.X);
            var mid = (a + z) / 2 - new Vector2(-MathF.Sin(angle), MathF.Cos(angle)) * (thick / 2);
            var c = At((u0 + u1) / 2, mid.X, mid.Y);
            var q = Quaternion.RotationMatrix(Matrix.RotationX(angle) * Matrix.RotationZ(s.Turn * MathF.PI / 2));
            part(new Collision.Part { Type = "box", Center = new[] { c.X, c.Y, c.Z }, Rot = new[] { q.X, q.Y, q.Z, q.W }, Size = new[] { u1 - u0, len, thick }, Material = sound, Stairs = stairs, Room = k + 1 });
        }

        // ---- Wände des Treppenhauses: steht es an der Raumwand, ist die schon da (dann fehlt nur das Stück in der Decke)
        var r = new[] { new Vector3(-room.Left, room.Front, 0), new Vector3(room.Right, room.Back, 0) };
        float Reach2(Vector3 d) => Math.Max(Vector3.Dot(r[0], d), Vector3.Dot(r[1], d));
        float end = top ? z0 + height : z0 + pitch;
        void Side(float gap, float u0, float u1, float v0, float v1, Vector3 inward, Action<float> box)
        {
            if (gap < 0.03f)
            {
                if (!top) b.Quad(wall, At(u0, v0, z0 + height), At(u1, v1, z0 + height), At(u1, v1, end), At(u0, v0, end), inward, Vector3.Cross(inward, Vector3.UnitZ), -Vector3.UnitZ);
                gap = CoreWall;     // Kollision in der Decke trotzdem schließen
                var (p, q) = (s.At(Math.Min(u0, u1), Math.Min(v0, v1), 0) - inward * gap, s.At(Math.Max(u0, u1), Math.Max(v0, v1), 0));
                if (!top) solid(Vector3.Min(p, q) + Vector3.UnitZ * (z0 + height), Vector3.Max(p, q) + Vector3.UnitZ * end, wall.Sound, false);
                return;
            }
            box(gap < 0.5f ? gap : CoreWall);
        }
        Side(Reach2(-s.U) - Vector3.Dot(s.At(-W, 0, 0), -s.U), -W, -W, 0, depth, s.U, g => Box(wall, -W - g, -W, 0, depth, z0, end));
        Side(Reach2(s.U) - Vector3.Dot(s.At(W, 0, 0), s.U), W, W, 0, depth, -s.U, g => Box(wall, W, W + g, 0, depth, z0, end));
        float sideL = Reach2(-s.U) - Vector3.Dot(s.At(-W, 0, 0), -s.U), sideR = Reach2(s.U) - Vector3.Dot(s.At(W, 0, 0), s.U);
        float Beside(float g) => g < 0.03f ? 0 : g < 0.5f ? g : CoreWall;
        Side(Reach2(s.V) - Vector3.Dot(s.At(0, depth, 0), s.V), -W, W, depth, depth, -s.V, g => Box(wall, -W - Beside(sideL), W + Beside(sideR), depth, depth + g, z0, end));
        if (!top) b.Quad(wall, At(-W, 0, z0 + height), At(W, 0, z0 + height), At(W, 0, end), At(-W, 0, end), s.V, s.U, -Vector3.UnitZ);

        float Line1(float v) => z0 + h + v * up;                    // Kanten der Stufen, erster Lauf
        float Line2(float v) => m + h + (L - v) * up;               // zweiter Lauf
        const float under = 0.32f, rail = 0.85f, g2 = Spine / 2;

        if (top)
        {
            // Oben: Brüstung vor dem Loch über dem ersten Lauf
            Box(wall, -W, g2, -0.1f, 0, z0, z0 + 0.95f);
            StairBoxQuad(b, Frames, At, -W, g2 + 0.02f, -0.12f, 0.02f, z0 + 0.95f, z0 + 0.99f);
            return;
        }

        // ---- Läufe und Podest
        for (int i = 1; i <= treads; i++)
        {
            float v0 = (i - 1) * Tread, v1 = i * Tread, t1 = z0 + i * h, t2 = m + i * h;
            Prism(b, Frames, At, new[] { new Vector2(v0, Math.Max(z0, Line1(v0) - under)), new Vector2(v1, Math.Max(z0, Line1(v1) - under)), new Vector2(v1, t1), new Vector2(v0, t1) }, -W, -g2);
            Prism(b, Frames, At, new[] { new Vector2(L - v1, Line2(L - v1) - under), new Vector2(L - v0, Line2(L - v0) - under), new Vector2(L - v0, t2), new Vector2(L - v1, t2) }, g2, W);
        }
        Box(Frames, -W, W, L, depth, m - 0.2f, m, true);
        // Begehbar sind schräge Platten wie bei den Treppen von GTA: ohne Kante vom Boden auf das Podest
        Slope(-W, 0, new Vector2(0, z0), new Vector2(L, m), 0.12f, Frames.Sound, true);
        Slope(0, W, new Vector2(0, z0 + pitch), new Vector2(L, m), 0.12f, Frames.Sound, true);

        // ---- Brüstung zwischen den Läufen
        void Rail(Func<float, float> line)
        {
            Prism(b, wall, At, new[] { new Vector2(0, line(0) - under), new Vector2(L, line(L) - under), new Vector2(L, line(L) + rail), new Vector2(0, line(0) + rail) }, -g2, g2);
            Prism(b, Frames, At, new[] { new Vector2(0, line(0) + rail), new Vector2(L, line(L) + rail), new Vector2(L, line(L) + rail + 0.04f), new Vector2(0, line(0) + rail + 0.04f) }, -g2 - 0.02f, g2 + 0.02f);
            // Kollision in geraden Stücken: Eine schräge Platte würde unten in den Raum hineinragen
            for (int i = 0; i < treads; i++)
            {
                float a = i * Tread, z = a + Tread;
                Box(wall, -g2, g2, a, z, Math.Min(line(a), line(z)) - under, Math.Max(line(a), line(z)) + rail, false, false);
            }
        }
        Rail(Line2);
        if (!ground) { Rail(Line1); return; }
        // Unten: der Raum unter dem zweiten Lauf ist zugemauert
        Prism(b, wall, At, new[] { new Vector2(0, z0), new Vector2(L, z0), new Vector2(L, Line2(L) - under), new Vector2(0, Line2(0) - under) }, -g2, g2);
        for (int i = 0; i < treads; i++) Box(wall, -g2, g2, i * Tread, (i + 1) * Tread, z0, Line2((i + 1) * Tread) - under, false, false);
        Box(wall, g2, W, 0, 0.08f, z0, z0 + pitch - Slab);
        // Handlauf am ersten Lauf
        Prism(b, Frames, At, new[] { new Vector2(0, Line1(0) + rail), new Vector2(L, Line1(L) + rail), new Vector2(L, Line1(L) + rail + 0.06f), new Vector2(0, Line1(0) + rail + 0.06f) }, -g2 - 0.05f, -g2);
    }
}
