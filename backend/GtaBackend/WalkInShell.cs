using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>Innenraum, Tür, Stufen, Licht, Raum, Portale und Kollision eines begehbaren Objekts.</summary>
public static partial class WalkIn
{
    // Innen-Texturen aus Trevors Wohnwagen: Textur, Größe einer Kachel in Metern, Klang der Fläche
    record Finish(string Tex, float U, float V, int Sound);
    static readonly Dictionary<string, Finish> WallKinds = new()
    {
        ["tapete"] = new("gz_v_tp_wallpap03", 1.5f, 1.5f, 75), ["holz"] = new("gz_v_tp_wood04", 1.2f, 1.2f, 75), ["putz"] = new("gz_v_ml_plaster01", 2, 2, 101),
    };
    static readonly Dictionary<string, Finish> FloorKinds = new()
    {
        ["lino"] = new("os_v_tp_lino03", 0.7f, 0.7f, 96), ["holz"] = new("gz_v_tp_wood04", 1.2f, 1.2f, 73), ["fliesen"] = new("gz_v_tp_tiles01", 0.9f, 0.9f, 81), ["teppich"] = new("gz_v_tp_carpet03", 1.5f, 1.5f, 97),
    };
    static readonly Dictionary<string, Finish> CeilingKinds = new() { ["putz"] = new("gz_v_ml_plaster01", 2, 2, 101), ["holz"] = new("gz_v_tp_wood04", 1.2f, 1.2f, 75) };
    static readonly Finish Frames = new("gz_v_tp_wood04", 1.2f, 1.2f, 75), Lamp = new("gz_v_ml_plaster01", 4, 4, 0);
    const string TemplateModel = "v_26_trailerint", GlassModel = "v_26_glass1";

    /// <summary>Flächen eines Materials.</summary>
    class Surface
    {
        public string Tex;
        public string Kind = "";                    // "" = Vorlage, "lampe" = leuchtend, "glas" = Scheibe
        public readonly List<(Vector3 p, Vector3 n, Vector2 uv, Vector2 col)> V = new();
        public readonly List<int> I = new();
    }

    class Builder
    {
        public readonly List<Surface> Parts = new();
        public Func<Vector3, Vector3, Vector2> Shade = (_, _) => new Vector2(30, 130);     // (Tageslicht, Kunstlicht) 0–255
        Surface For(string tex, string kind)
        {
            var s = Parts.FirstOrDefault(p => p.Tex == tex && p.Kind == kind);
            if (s == null) Parts.Add(s = new Surface { Tex = tex, Kind = kind });
            return s;
        }

        /// <summary>Viereck mit Blickrichtung n; u/v = Achsen der Textur (in Metern).</summary>
        public void Quad(Finish f, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, Vector3 u, Vector3 v, string kind = "")
        {
            if (Vector3.Cross(c - a, d - b).Length() < 1e-6f) return;
            var s = For(f.Tex, kind);
            if (Vector3.Dot(Vector3.Cross(c - a, d - b), n) < 0) (b, d) = (d, b);
            int at = s.V.Count;
            foreach (var p in new[] { a, b, c, d }) s.V.Add((p, n, new Vector2(Vector3.Dot(p, u) / f.U, Vector3.Dot(p, v) / f.V), Shade(p, n)));
            s.I.AddRange(new[] { at, at + 1, at + 2, at, at + 2, at + 3 });
        }

        public void Box(Finish f, Vector3 mn, Vector3 mx, string kind = "", bool bottom = true)
        {
            Vector3 P(int i) => new((i & 1) == 0 ? mn.X : mx.X, (i & 2) == 0 ? mn.Y : mx.Y, (i & 4) == 0 ? mn.Z : mx.Z);
            Vector3 X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ;
            Quad(f, P(0), P(1), P(5), P(4), -Y, X, -Z, kind); Quad(f, P(2), P(3), P(7), P(6), Y, X, -Z, kind);
            Quad(f, P(0), P(2), P(6), P(4), -X, Y, -Z, kind); Quad(f, P(1), P(3), P(7), P(5), X, Y, -Z, kind);
            Quad(f, P(4), P(5), P(7), P(6), Z, X, Y, kind); if (bottom) Quad(f, P(0), P(1), P(3), P(2), -Z, X, Y, kind);
        }
    }

    static List<float> Grid(IEnumerable<float> fixedAt, float step)
    {
        var res = new List<float>();
        foreach (var v in fixedAt.OrderBy(x => x)) if (res.Count == 0 || v - res[^1] > 1e-4f) { if (res.Count > 0) { float a = res[^1]; int n = (int)MathF.Ceiling((v - a) / step); for (int i = 1; i < n; i++) res.Add(a + (v - a) * i / n); } res.Add(v); }
        return res;
    }

    static (Dictionary<string, byte[]> files, List<XElement> items) Inside(Ctx c, Plan p, Outside o, string export, List<string> warnings)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var items = new List<XElement>();
        var r = p.Room;
        var frame = Frame(p.Door.P, p.Door.D);
        var sides = o.Sides[p];
        var skin = o.Skin[p];
        var origin = new Vector3((r.Right - r.Left) / 2, (r.Front + r.Back) / 2, 0);     // Tür-Raum → Interior: nur verschieben
        Vector3 ToMlo(Vector3 v, Side s) => (s == null ? v : Vector3.TransformCoordinate(v, s.ToDoor)) - origin;
        // Beim Bauen eines Raums: in seinen eigenen Achsen (ein gedrehter Raum wird erst zum Schluss gedreht)
        Vector3 ToRoom(Vector3 v, Side s) => Vector3.TransformCoordinate(v, s.ToRoom) - origin;
        Vector3 Turn(Vector3 v, Side s) => Vector3.TransformNormal(v, s.ToRoom);
        Matrix spin = Matrix.Identity;
        Vector3 Spun(Vector3 v) => Vector3.TransformCoordinate(v + origin, spin) - origin;
        var ceil = CeilingKinds.GetValueOrDefault(p.Ceiling ?? "", CeilingKinds["putz"]);
        var cells = Cells(p);
        float pitch = Pitch(p);
        int floors = p.Floors;
        var core = p.Stairs?.Rect(pitch);
        float lod = Math.Clamp(o.Lod[p] + 20, 100, 500);

        var parts = new List<Collision.Part>();
        void Solid(Vector3 a, Vector3 z, int sound, int room, bool stairs = false)
        {
            if (z.X - a.X < 0.01f || z.Y - a.Y < 0.01f || z.Z - a.Z < 0.01f) return;
            var m = Spun((a + z) / 2 - origin); var s = z - a; var q = Quaternion.RotationMatrix(spin);
            parts.Add(new Collision.Part { Type = "box", Center = new[] { m.X, m.Y, m.Z }, Rot = new[] { q.X, q.Y, q.Z, q.W }, Size = new[] { s.X, s.Y, s.Z }, Material = sound, Stairs = stairs, Room = room });
        }
        // Liegende Platte; hole = Öffnung für die Treppe
        void Plate(Vector3 a, Vector3 z, int sound, int room, bool hole)
        {
            if (!hole || core is not { } k) { Solid(a, z, sound, room); return; }
            Solid(a, new Vector3(k.x0, z.Y, z.Z), sound, room); Solid(new Vector3(k.x1, a.Y, a.Z), z, sound, room);
            Solid(new Vector3(Math.Max(a.X, k.x0), a.Y, a.Z), new Vector3(Math.Min(z.X, k.x1), k.y0, z.Z), sound, room); Solid(new Vector3(Math.Max(a.X, k.x0), k.y1, a.Z), new Vector3(Math.Min(z.X, k.x1), z.Y, z.Z), sound, room);
        }
        var extras = new List<object>();
        var rooms = new List<(string name, float[] min, float[] max)>();

        foreach (var cell in cells)
        {
            var lv = cell.Box;
            int k = cell.Level, no = cell.No;
            var mine = sides.Where(s => s.C.Id == cell.Id).ToList();
            float z0 = cell.Z0, z1 = z0 + cell.Height;
            spin = TurnOf(lv);
            var wall = WallKinds.GetValueOrDefault(string.IsNullOrEmpty(cell.Walls) ? p.Walls ?? "" : cell.Walls, WallKinds["tapete"]);
            var floor = FloorKinds.GetValueOrDefault(string.IsNullOrEmpty(cell.Floor) ? p.Floor ?? "" : cell.Floor, FloorKinds["lino"]);
            Vector3 mn = new Vector3(-lv.Left, lv.Front, z0) - origin, mx = new Vector3(lv.Right, lv.Back, z1) - origin;
            bool first = no == 1, below = cell.Main && k > 0, above = cell.Main && k < floors - 1;      // Treppe nach unten / oben
            (float x0, float x1, float y0, float y1)? hole = cell.Main && core is { } q0 ? (q0.x0 - origin.X, q0.x1 - origin.X, q0.y0 - origin.Y, q0.y1 - origin.Y) : null;

            // ---- Hülle innen
            var holesAt = mine.SelectMany(s => s.Holes.Where(h => !h.Pass).Select(h => (h, at: ToRoom(new Vector3(h.MidU, s.Wall, (h.Z0 + h.Z1) / 2), s)))).ToList();
            var b = new Builder
            {
                Shade = (v, n) =>
                {
                    // Ecken etwas dunkler, in der Nähe von Tür und Fenstern mehr Tageslicht
                    float edge = 1;
                    foreach (var d in new[] { v.Z - mn.Z, mx.Z - v.Z }) if (d > 0.01f) edge *= 0.55f + 0.45f * Math.Clamp(d / 0.45f, 0, 1);
                    foreach (var s in mine)
                    {
                        var q = Vector3.TransformCoordinate(v + origin, Matrix.Invert(s.ToRoom)); float d = q.Y - s.Wall;
                        // Wo es offen in den Nachbarraum geht, ist keine Ecke
                        if (d > 0.01f && !s.Holes.Any(h => h.Open && q.X > h.U0 - 0.01f && q.X < h.U1 + 0.01f)) edge *= 0.55f + 0.45f * Math.Clamp(d / 0.45f, 0, 1);
                    }
                    float day = 14 + holesAt.Sum(h => 90 * (h.h.U1 - h.h.U0) * (h.h.Z1 - h.h.Z0) / (1 + (v - h.at).LengthSquared() * 1.6f));
                    return new Vector2(Math.Clamp(day * edge, 3, 200), 165 * edge);
                },
            };
            foreach (var s in mine)
            {
                var us = Grid(s.Holes.SelectMany(h => new[] { h.U0, h.U1 }).Append(s.U0).Append(s.U1), 0.5f);
                var zs = Grid(s.Holes.SelectMany(h => new[] { h.Z0, h.Z1 }).Append(z0).Append(z1), 0.5f);
                for (int i = 0; i + 1 < us.Count; i++)
                    for (int j = 0; j + 1 < zs.Count; j++)
                    {
                        float u = (us[i] + us[i + 1]) / 2, z = (zs[j] + zs[j + 1]) / 2;
                        if (s.Holes.Any(h => u > h.U0 && u < h.U1 && z > h.Z0 && z < h.Z1)) continue;
                        Vector3 V(float a, float d) => ToRoom(new Vector3(a, s.Wall, d), s);
                        b.Quad(wall, V(us[i], zs[j]), V(us[i + 1], zs[j]), V(us[i + 1], zs[j + 1]), V(us[i], zs[j + 1]), Turn(Vector3.UnitY, s), Turn(-Vector3.UnitX, s), -Vector3.UnitZ);
                    }
                if (s.Holes.Count == 0) continue;
                var near = Soup2(skin.Where(t => t.Mn.Z < z1 + 0.5f && t.Mx.Z > z0 - 0.5f), s);
                foreach (var h in s.Holes.Where(h => !h.Far)) Reveal(b, h, s, h.Door || h.Pass ? floor : Frames, h.Open ? wall : Frames, h.Open ? ceil : Frames, near, (v) => ToRoom(v, s), (v) => Turn(v, s));
            }
            // Boden und Decke, mit Öffnung für die Treppe
            var cutX = hole is { } hx ? new[] { mn.X, mx.X, hx.x0, hx.x1 } : new[] { mn.X, mx.X }; var cutY = hole is { } hy ? new[] { mn.Y, mx.Y, hy.y0, hy.y1 } : new[] { mn.Y, mx.Y };
            var gx = Grid(cutX, 0.5f); var gy = Grid(cutY, 0.5f);
            for (int i = 0; i + 1 < gx.Count; i++)
                for (int j = 0; j + 1 < gy.Count; j++)
                {
                    float cx = (gx[i] + gx[i + 1]) / 2, cy = (gy[j] + gy[j + 1]) / 2;
                    bool open = hole is { } q && cx > q.x0 && cx < q.x1 && cy > q.y0 && cy < q.y1;
                    foreach (var (z, n, f, gone) in new[] { (mn.Z, Vector3.UnitZ, floor, below && open), (mx.Z, -Vector3.UnitZ, ceil, above && open) })
                        if (!gone) b.Quad(f, new Vector3(gx[i], gy[j], z), new Vector3(gx[i + 1], gy[j], z), new Vector3(gx[i + 1], gy[j + 1], z), new Vector3(gx[i], gy[j + 1], z), n, Vector3.UnitX, Vector3.UnitY);
                }
            if (p.Stairs != null && cell.Main)
                Staircase(b, p.Stairs, origin, pitch, r.Height, k, floors, wall, lv, (a, z, sound, stairs) => Solid(a, z, sound, no, stairs), parts.Add);
            // Lampen an der Decke, je etwa 4 m eine; breite Räume bekommen mehrere Reihen
            var lamps = new List<Vector3>();
            if (p.Light)
            {
                bool alongX = mx.X - mn.X > mx.Y - mn.Y;
                float len = alongX ? mx.X - mn.X : mx.Y - mn.Y, wide = alongX ? mx.Y - mn.Y : mx.X - mn.X;
                var center = (mn + mx) / 2;
                int n = Math.Clamp((int)MathF.Round(len / 4f), 1, 5), rows = Math.Clamp((int)MathF.Round(wide / 5f), 1, 3);
                var shade = b.Shade; b.Shade = (_, _) => new Vector2(255, 255);
                for (int j = 0; j < rows; j++)
                    for (int i = 0; i < n; i++)
                    {
                        float a = -len / 2 + len * (i + 0.5f) / n, q = -wide / 2 + wide * (j + 0.5f) / rows;
                        var at = new Vector3(center.X + (alongX ? a : q), center.Y + (alongX ? q : a), mx.Z);
                        if (hole is { } w && at.X > w.x0 - 0.35f && at.X < w.x1 + 0.35f && at.Y > w.y0 - 0.35f && at.Y < w.y1 + 0.35f)
                        {
                            // Hier ist das Treppenhaus: die Lampe davor hängen
                            var v = p.Stairs.At(0, -0.9f, 0) - origin; at.X = v.X; at.Y = v.Y;
                            if (lamps.Any(x => new Vector2(x.X - at.X, x.Y - at.Y).Length() < 1.2f)) continue;
                        }
                        b.Box(Lamp, at - new Vector3(0.16f, 0.16f, 0.05f), at + new Vector3(0.16f, 0.16f, 0), "lampe", true);
                        lamps.Add(at - new Vector3(0, 0, 0.12f));
                    }
                if (p.Stairs != null && above)
                {
                    // Wandlampe über dem Podest
                    float d = StairDepth(pitch);
                    Vector3 a = p.Stairs.At(-0.16f, d - 0.06f, z1 - 0.25f) - origin, z = p.Stairs.At(0.16f, d, z1 - 0.13f) - origin;
                    b.Box(Lamp, Vector3.Min(a, z), Vector3.Max(a, z), "lampe", true);
                    lamps.Add(p.Stairs.At(0, d - 0.2f, z1 - 0.19f) - origin);
                }
                b.Shade = shade;
            }
            Program.Progress(cells.Count > 1 ? $"Raum {no} von {cells.Count} wird geschrieben …" : "Innenraum-Modell wird geschrieben …");
            if (lv.Turn != 0)
            {
                foreach (var part in b.Parts) for (int i = 0; i < part.V.Count; i++) part.V[i] = (Spun(part.V[i].p), Vector3.TransformNormal(part.V[i].n, spin), part.V[i].uv, part.V[i].col);
                for (int i = 0; i < lamps.Count; i++) lamps[i] = Spun(lamps[i]);
            }
            var model = p.Name + cell.Model;
            var bytes = ModelBytes(c, model, b, lamps, Path.Combine(export, "t" + model[p.Name.Length..]), Math.Max(4.5f, cell.Height + 1.8f));
            if (!first)
            {
                files[model + ".ydr"] = bytes;
                var y = new YdrFile(); y.Load(bytes);
                items.Add(NewItem(model, y.Drawable.BoundingBoxMin, y.Drawable.BoundingBoxMax, null, false, 0, 0, Math.Max(200, lod)));
                extras.Add(new { archetype = model, position = new[] { 0f, 0, 0 }, room = no });
            }
            else File.WriteAllBytes(Path.Combine(export, model + ".ydr"), bytes);

            // ---- Kollision: Boden, Decke, Wände um die Öffnungen herum
            const float t = 0.05f;
            Plate(new Vector3(-lv.Left - t, lv.Front - (below ? t : 0), z0 - 0.1f), new Vector3(lv.Right + t, lv.Back + t, z0), floor.Sound, no, below);
            if (first) Solid(new Vector3(-p.Door.W / 2 - 0.02f, 0, -0.1f), new Vector3(p.Door.W / 2 + 0.02f, r.Front, 0), floor.Sound, 1);
            Plate(new Vector3(-lv.Left - t, lv.Front - t, z1), new Vector3(lv.Right + t, lv.Back + t, z1 + 0.1f), ceil.Sound, no, above);
            foreach (var s in mine)
            {
                var us = s.Holes.SelectMany(h => new[] { h.U0 - 0.02f, h.U1 + 0.02f }).Append(s.U0 - t).Append(s.U1 + t).OrderBy(x => x).ToList();
                for (int i = 0; i + 1 < us.Count; i++)
                {
                    float u = (us[i] + us[i + 1]) / 2;
                    var over = s.Holes.Where(h => u > h.U0 - 0.02f && u < h.U1 + 0.02f).OrderBy(h => h.Z0).ToList();
                    float z = z0 - 0.05f, deep = s.Holes.Any(h => !h.Pass) ? Math.Clamp(s.Wall - s.Holes.Where(h => !h.Pass).Min(h => h.Skin) - 0.01f, 0.03f, 0.25f) : t;
                    void Slab(float from, float to)
                    {
                        if (to - from < 0.01f) return;
                        Vector3 a = Vector3.TransformCoordinate(new Vector3(us[i], s.Wall - deep, from), s.ToRoom), e = Vector3.TransformCoordinate(new Vector3(us[i + 1], s.Wall, to), s.ToRoom);
                        Solid(Vector3.Min(a, e), Vector3.Max(a, e), wall.Sound, no);
                    }
                    foreach (var h in over) { Slab(z, h.Z0 - (h.Door || h.Pass ? 0.05f : 0)); z = h.Z1 + 0.01f; }
                    Slab(z, z1 + 0.05f);
                }
                // Boden und Decke in der Zwischenwand
                foreach (var h in s.Holes.Where(h => h.Pass && !h.Far))
                {
                    void Bar(float u0, float u1, float y, float from, float to, int sound)
                    {
                        Vector3 a = Vector3.TransformCoordinate(new Vector3(u0, y, from), s.ToRoom), e = Vector3.TransformCoordinate(new Vector3(u1, s.Wall, to), s.ToRoom);
                        Solid(Vector3.Min(a, e), Vector3.Max(a, e), sound, no);
                    }
                    // Schräg angesetzte Räume: in schmalen Streifen, damit nichts in den Nachbarraum ragt
                    int n = Math.Abs(h.S0 - h.S1) < 0.02f ? 1 : (int)MathF.Ceiling((h.U1 - h.U0) / 0.25f);
                    for (int i = 0; i < n; i++)
                    {
                        float a = (float)i / n, e = (float)(i + 1) / n, ya = h.S0 + (h.S1 - h.S0) * a, ye = h.S0 + (h.S1 - h.S0) * e, u0 = h.U0 + (h.U1 - h.U0) * a, u1 = h.U0 + (h.U1 - h.U0) * e;
                        Bar(u0, u1, Math.Min(ya, ye), z0 - 0.1f, z0, floor.Sound);
                        Bar(u0, u1, Math.Max(ya, ye), h.Z1, Math.Max(h.Z1, z1) + 0.1f, ceil.Sound);
                    }
                    Bar(h.U0 - 0.06f, h.U0, h.S0, z0 - 0.05f, h.Z1 + 0.05f, wall.Sound); Bar(h.U1, h.U1 + 0.06f, h.S1, z0 - 0.05f, h.Z1 + 0.05f, wall.Sound);
                }
                // Fensterscheiben: Kugeln gehen durch, Leute nicht
                foreach (var h in s.Holes.Where(h => !h.Door && !h.Pass))
                {
                    Vector3 a = Vector3.TransformCoordinate(new Vector3(h.U0, h.Skin + 0.01f, h.Z0), s.ToRoom), e = Vector3.TransformCoordinate(new Vector3(h.U1, h.Skin + 0.03f, h.Z1), s.ToRoom);
                    int have = parts.Count;
                    Solid(Vector3.Min(a, e), Vector3.Max(a, e), 112, no);
                    if (parts.Count > have) parts[^1].Shoot = true;
                }
            }
            var corner = Corners(lv).Select(v => v - new Vector2(origin.X, origin.Y)).ToList();
            float ry = corner.Min(v => v.Y);
            rooms.Add((cell.Name, new[] { corner.Min(v => v.X), first ? Math.Min(ry, -origin.Y) : ry, z0 - 0.05f }, new[] { corner.Max(v => v.X), corner.Max(v => v.Y), above ? z0 + pitch - 0.1f : z1 + 0.05f }));
        }

        spin = Matrix.Identity;

        // ---- Tür
        var doors = new List<object>();
        var gta = GtaLeaves(c, p.DoorType, p.Door.Double, p.HingeRight);
        foreach (var g in gta)
        {
            var mid = g.Min + g.Size / 2;
            var turn = g.Turn ? Matrix.RotationZ(MathF.PI) : Matrix.Identity;
            float at = gta.Count == 1 ? 0 : g.Side * (p.Door.W / 2 - 0.01f - g.Size.X / 2);      // zwei Flügel: jeder an seine Seite
            var pos = new Vector3(at, 0.03f + g.Size.Y / 2, p.Door.H / 2) - Vector3.TransformCoordinate(mid, turn) - origin;
            doors.Add(new { archetype = g.Name, position = new[] { pos.X, pos.Y, pos.Z }, rotation = new[] { 0f, 0, g.Turn ? 1f : 0f, g.Turn ? 0f : 1f }, room = 1, portal = 0 });
        }
        if (gta.Count == 0 && p.DoorType == "original")
        {
            float half = p.Door.W / 2;
            var leaves = p.Door.Double ? new[] { ("_door", -half, 0f, -1), ("_door2", 0f, half, 1) } : new[] { ("_door", -half, half, p.HingeRight ? 1 : -1) };
            foreach (var (suffix, x0, x1, side) in leaves)
            {
                if (MakeDoor(c, p, o.Pieces[p], frame, Path.Combine(export, "t" + suffix), p.Name + suffix, x0, x1, side) is not { } d) continue;
                files[p.Name + suffix + ".ydr"] = d.data;
                items.Add(NewItem(p.Name + suffix, d.min, d.max, d.txd, true, 67239936, 7, lod));
                var pos = d.hinge - origin;
                doors.Add(new { archetype = p.Name + suffix, position = new[] { pos.X, pos.Y, pos.Z }, rotation = new[] { 0f, 0, 0, 1f }, room = 1, portal = 0 });
            }
            if (doors.Count == 0) warnings.Add("An dieser Stelle ist das Gebäude schon offen, es gab keine Türfläche zum Ausschneiden. Für eine Tür bitte eine GTA-Tür auswählen.");
        }

        // ---- Stufen vor der Tür
        var ents = Near(c, p.Door.P, 4);
        var around = Soup(ents, Matrix.Invert(frame), 8);
        var steps = p.Steps ? StepsNeeded(around, p.Door.W) : new List<float>();
        if (steps.Count > 0)
        {
            var light = OutsideLight(o.Pieces[p]);
            var sb = new Builder { Shade = (_, _) => light };
            float hw = p.Door.W / 2 + 0.08f, bottom = steps[^1] - 0.5f;
            for (int i = 0; i < steps.Count; i++)
            {
                Vector3 a = new(-hw, -0.3f * (i + 1), bottom), z = new(hw, -0.3f * i, steps[i]);
                sb.Box(Frames, a - origin, new Vector3(z.X, z.Y, z.Z - 0.045f) - origin, "", false);
                sb.Box(Frames, new Vector3(a.X - 0.02f, a.Y - 0.02f, z.Z - 0.045f) - origin, new Vector3(z.X + 0.02f, z.Y, z.Z) - origin);
                Solid(a, z, 70, 0, true);
            }
            var data = ModelBytes(c, p.Name + "_stufen", sb, new(), Path.Combine(export, "t_stufen"));
            files[p.Name + "_stufen.ydr"] = data;
            var y = new YdrFile(); y.Load(data);
            items.Add(NewItem(p.Name + "_stufen", y.Drawable.BoundingBoxMin, y.Drawable.BoundingBoxMax, null, false, 0, 0, lod));
            extras.Add(new { archetype = p.Name + "_stufen", position = new[] { 0f, 0, 0 }, room = 0 });
        }

        var mid0 = Vector3.TransformCoordinate(origin, frame);
        float heading = HeadingOf(frame);
        Collision.ApplyInterior(Path.Combine(export, p.Name + ".ybn"), parts, rooms.Select((x, i) => new Collision.Room { Index = i + 1, Min = x.min, Max = x.max }).ToList(), null);

        // ---- Raum und Portale (Ecken: unten, oben, oben, unten – die Richtung legt MloCreate wie bei GTA fest)
        var portals = sides.SelectMany(s => s.Holes).Where(h => !h.Pass).OrderByDescending(h => h.Door).Select((h, i) =>
        {
            float y = h.Skin - (h.Door ? 0.03f : 0.01f), m = 0.02f;
            float[] K(float u, float z) { var v = ToMlo(new Vector3(u, y, z), h.S); return new[] { v.X, v.Y, v.Z }; }
            return new { name = h.Door ? "tuer" : $"fenster{i}", corners = new[] { K(h.U0 - m, h.Z0 - m), K(h.U0 - m, h.Z1 + m), K(h.U1 + m, h.Z1 + m), K(h.U1 + m, h.Z0 - m) }, from = h.S.C.No, to = 0 };
        }).ToList();
        // Zwischen zwei Räumen steht das Portal mitten in der Zwischenwand, eine Tür hängt daran
        foreach (var g in sides.SelectMany(s => s.Holes).Where(h => h.Pass).GroupBy(h => h.L))
        {
            var h = g.First(x => !x.Far); int other = g.First(x => x.Far).S.C.No;
            // Bei schrägen Übergängen parallel zur Wand, dort wo auch die Tür hängt
            float leaf = h.S.Wall - Math.Min(Gap, Math.Min(h.S.Wall - h.S0, h.S.Wall - h.S1)) / 2;
            float[] K(float u, float z) { var v = ToMlo(new Vector3(u, leaf, z), h.S); return new[] { v.X, v.Y, v.Z }; }
            int at = portals.Count;
            portals.Add(new { name = $"durchgang{at}", corners = new[] { K(h.U0, h.Z0 - 0.02f), K(h.U0, h.Z1 + 0.02f), K(h.U1, h.Z1 + 0.02f), K(h.U1, h.Z0 - 0.02f) }, from = h.S.C.No, to = other });
            if (g.Key.Kind != "tuer") continue;
            foreach (var d in GtaLeaves(c, string.IsNullOrEmpty(g.Key.Door) ? InnerDoor : g.Key.Door, false, g.Key.HingeRight))
            {
                var turn = d.Turn ? Matrix.RotationZ(MathF.PI) : Matrix.Identity;
                var pos = ToMlo(new Vector3(h.MidU, leaf, h.Z0 + (h.Z1 - h.Z0) / 2) - Vector3.TransformCoordinate(d.Min + d.Size / 2, turn), h.S);
                var q = Quaternion.RotationMatrix(turn * h.S.ToDoor);
                doors.Add(new { archetype = d.Name, position = new[] { pos.X, pos.Y, pos.Z }, rotation = new[] { q.X, q.Y, q.Z, q.W }, room = h.S.C.No, portal = at });
            }
        }
        // Zwischen zwei Etagen liegt das Portal waagerecht in der Öffnung der Treppe, Richtung nach oben (so macht es GTA auch)
        if (core is { } st)
            for (int k = 1; k < floors; k++)
            {
                float z = k * pitch;
                float[] K(float x, float y) => new[] { x - origin.X, y - origin.Y, z };
                portals.Add(new { name = $"treppe{k}", corners = new[] { K(st.x0, st.y0), K(st.x1, st.y0), K(st.x1, st.y1), K(st.x0, st.y1) }, from = k, to = k + 1 });
            }
        File.WriteAllText(Path.Combine(export, "mlo.json"), JsonSerializer.Serialize(new
        {
            rooms = rooms.Select(x => new { x.name, x.min, x.max }), portals, doors, objects = extras, warnings = new List<string>(),
            position = new[] { mid0.X, mid0.Y, mid0.Z }, heading, lodDist = lod,
        }));
        return (files, items);
    }

    static List<Tri> Soup2(IEnumerable<Tri> door, Side s) => door.Select(t =>
    {
        var n = new Tri { A = Vector3.TransformCoordinate(t.A, s.FromDoor), B = Vector3.TransformCoordinate(t.B, s.FromDoor), C = Vector3.TransformCoordinate(t.C, s.FromDoor), N = Vector3.TransformNormal(t.N, s.FromDoor), E = t.E };
        n.Mn = Vector3.Min(n.A, Vector3.Min(n.B, n.C)); n.Mx = Vector3.Max(n.A, Vector3.Max(n.B, n.C));
        return n;
    }).ToList();

    /// <summary>Laibung: Verkleidung von der Außenhaut bis zur Innenwand. Der äußere Rand folgt der (evtl. gewellten) Außenhaut.</summary>
    static void Reveal(Builder b, Hole h, Side s, Finish sill, Finish jamb, Finish head, List<Tri> soup, Func<Vector3, Vector3> place, Func<Vector3, Vector3> turn)
    {
        float Skin(float u, float z)
        {
            if (h.Pass) return h.S0 + (h.S1 - h.S0) * Math.Clamp((u - h.U0) / (h.U1 - h.U0), 0, 1);
            float y = Cast(soup, new Vector3(u, h.Skin - 0.3f, z), Vector3.UnitY, 0.3f + s.Wall - h.Skin, Facing.Against, out _);
            return Math.Clamp(float.IsFinite(y) ? h.Skin - 0.3f + y : h.Skin, h.Skin - 0.12f, s.Wall - 0.005f);
        }
        void Strip(Vector2 a, Vector2 z, Vector2 push, Vector3 normal, Finish f)
        {
            int n = Math.Max(1, (int)MathF.Ceiling((z - a).Length() / 0.2f));
            Vector3 Edge(int i, bool outer)
            {
                var q = a + (z - a) * ((float)i / n);
                var probe = a + (z - a) * Math.Clamp((float)i / n, 0.02f, 0.98f) + push * 0.015f;
                return new Vector3(q.X, outer ? Skin(probe.X, probe.Y) : s.Wall, q.Y);
            }
            var along = new Vector3((z - a).X, 0, (z - a).Y); along.Normalize();
            for (int i = 0; i < n; i++)
                b.Quad(f, place(Edge(i, true)), place(Edge(i + 1, true)), place(Edge(i + 1, false)), place(Edge(i, false)), turn(normal), turn(Vector3.UnitY), turn(along));
        }
        Strip(new Vector2(h.U0, h.Z0), new Vector2(h.U0, h.Z1), new Vector2(-1, 0), Vector3.UnitX, jamb);
        Strip(new Vector2(h.U1, h.Z0), new Vector2(h.U1, h.Z1), new Vector2(1, 0), -Vector3.UnitX, jamb);
        Strip(new Vector2(h.U0, h.Z1), new Vector2(h.U1, h.Z1), new Vector2(0, 1), -Vector3.UnitZ, head);
        Strip(new Vector2(h.U0, h.Z0), new Vector2(h.U1, h.Z0), new Vector2(0, h.Door || h.Pass ? 0 : -1), Vector3.UnitZ, sill);
        if (h.Door || h.Pass) return;
        // Scheibe, von beiden Seiten sichtbar
        var glass = new Finish("glas", 1, 1, 112);
        foreach (var n in new[] { Vector3.UnitY, -Vector3.UnitY })
            b.Quad(glass, place(new Vector3(h.U0, h.Skin + 0.02f, h.Z0)), place(new Vector3(h.U1, h.Skin + 0.02f, h.Z0)), place(new Vector3(h.U1, h.Skin + 0.02f, h.Z1)), place(new Vector3(h.U0, h.Skin + 0.02f, h.Z1)), turn(n), turn(Vector3.UnitX), -Vector3.UnitZ, "glas");
    }

    // ================================================================== Modell schreiben

    static XElement XV(string n, Vector3 v) => new(n, new XAttribute("x", F(v.X)), new XAttribute("y", F(v.Y)), new XAttribute("z", F(v.Z)));

    /// <summary>Modell aus Flächen bauen. Material und Texturen kommen aus Trevors Wohnwagen (liegt in jeder GTA-Installation).</summary>
    static byte[] ModelBytes(Ctx c, string name, Builder b, List<Vector3> lamps, string dir, float falloff = 4.5f)
    {
        var file = Single(c, TemplateModel) ?? throw new UserError("Die Vorlage für den Innenraum fehlt in der GTA-Installation.");
        var doc = ShaderUpgrade.LoadDoc(file, dir);
        var root = doc.X.Root;
        var group = root.Element("ShaderGroup");
        var shaders = group.Element("Shaders").Elements("Item").ToList();
        var layouts = root.Element("DrawableModelsHigh").Descendants("Geometries").Elements("Item").GroupBy(g => GetInt(g, "ShaderIndex")).ToDictionary(g => g.Key, g => g.First());
        static string DiffuseName(XElement sh) => (string)sh.Element("Parameters")?.Elements("Item").FirstOrDefault(i => ShaderUpgrade.ParamHash(i) == ShaderUpgrade.Diffuse)?.Element("Name") ?? "";
        var newShaders = new XElement("Shaders"); var geos = new XElement("Geometries");
        Vector3 mn = new(float.MaxValue), mx = new(float.MinValue);
        int no = 0;
        foreach (var part in b.Parts.Where(p => p.I.Count > 0))
        {
            XElement shader, layout;
            if (part.Kind == "glas")
            {
                var gd = ShaderUpgrade.LoadDoc(Single(c, GlassModel) ?? throw new UserError("Die Fensterscheibe fehlt in der GTA-Installation."), dir + "_glas");
                shader = new XElement(gd.X.Root.Element("ShaderGroup").Element("Shaders").Elements("Item").First());
                layout = gd.X.Root.Element("DrawableModelsHigh").Descendants("Geometries").Elements("Item").First();
                foreach (var tn in TextureNames(shader)) EmbedFrom(c, GlassModel, tn, root, dir);
            }
            else
            {
                int si = shaders.FindIndex(s => DiffuseName(s).Equals(part.Tex, StringComparison.OrdinalIgnoreCase));
                if (si < 0 || !layouts.TryGetValue(si, out layout)) throw new UserError($"Die Innen-Textur {part.Tex} fehlt in der GTA-Installation.");
                shader = new XElement(shaders[si]);
                if (part.Kind == "lampe")
                {
                    layout = layouts[shaders.FindIndex(s => DiffuseName(s).Equals("gz_v_ml_plaster01", StringComparison.OrdinalIgnoreCase))];
                    shader = LiveEdit.NewShader(part.Tex, false, "emissive");
                    foreach (var i in shader.Element("Parameters").Elements("Item").Where(i => ShaderUpgrade.ParamHash(i) == ShaderUpgrade.H("emissiveMultiplier"))) i.SetAttributeValue("x", "3");
                }
                foreach (var tn in TextureNames(shader)) EmbedFrom(c, TemplateModel, tn, root, dir);
            }
            newShaders.Add(shader);
            var geo = new XElement(layout);
            geo.SetElementValue("ShaderIndex", null); geo.Element("ShaderIndex")?.Remove(); geo.AddFirst(new XElement("ShaderIndex", new XAttribute("value", no++)));
            var vb = geo.Element("VertexBuffer"); vb.Element("Data2")?.Remove();
            var names = VehicleEdit.LayoutNames(vb);
            Vector3 a = new(float.MaxValue), z = new(float.MinValue);
            var rows = part.V.Select(v =>
            {
                a = Vector3.Min(a, v.p); z = Vector3.Max(z, v.p);
                var tangent = Math.Abs(v.n.Z) > 0.9f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, v.n));
                return names.Select(n => n switch
                {
                    "Position" => new[] { F(v.p.X), F(v.p.Y), F(v.p.Z) },
                    "Normal" => new[] { F(v.n.X), F(v.n.Y), F(v.n.Z) },
                    "Tangent" => new[] { F(tangent.X), F(tangent.Y), F(tangent.Z), "1" },
                    "Colour0" => new[] { ((int)v.col.X).ToString(Inv), ((int)v.col.Y).ToString(Inv), ((int)v.col.X).ToString(Inv), "255" },
                    "Colour1" => new[] { "0", "0", "0", "255" },
                    _ => new[] { F(v.uv.X), F(v.uv.Y) },
                }).ToArray();
            }).ToList();
            VehicleEdit.WriteVerts(vb, rows); VehicleEdit.WriteIndices(geo, part.I);
            SetBox(geo, a, z);
            mn = Vector3.Min(mn, a); mx = Vector3.Max(mx, z);
            geos.Add(geo);
        }
        FinishModel(root, name, group, newShaders, geos, mn, mx);
        if (lamps.Count > 0) root.Element("Lights").Add(lamps.Select(l => LampXml(l, falloff)));
        return ShaderUpgrade.SaveDoc(doc);
    }

    static void SetBox(XElement geo, Vector3 a, Vector3 z)
    {
        foreach (var (n, v) in new[] { ("BoundingBoxMin", a), ("BoundingBoxMax", z) })
        {
            var e = geo.Element(n); if (e == null) continue;
            e.ReplaceWith(new XElement(n, new XAttribute("x", F(v.X)), new XAttribute("y", F(v.Y)), new XAttribute("z", F(v.Z)), new XAttribute("w", F(v.X))));
        }
    }

    /// <summary>Modell auf genau diese Materialien und Flächen einstellen; nicht mehr gebrauchte Texturen weglassen.</summary>
    static void FinishModel(XElement root, string name, XElement group, XElement shaders, XElement geos, Vector3 mn, Vector3 mx)
    {
        group.Element("Shaders").ReplaceWith(shaders);
        var used = shaders.Elements("Item").SelectMany(TextureNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var td = group.Element("TextureDictionary");
        td?.Elements("Item").Where(i => !used.Contains((string)i.Element("Name") ?? "")).Remove();
        if (td != null && !td.Elements().Any()) td.Remove();
        root.SetElementValue("Name", name + ".#dr");
        XElement V(string n, float v) => new(n, new XAttribute("value", F(v)));
        void Set(XElement e) { var old = root.Element(e.Name); if (old != null) old.ReplaceWith(e); else root.Add(e); }
        Set(XV("BoundingSphereCenter", (mn + mx) / 2)); Set(V("BoundingSphereRadius", (mx - mn).Length() / 2)); Set(XV("BoundingBoxMin", mn)); Set(XV("BoundingBoxMax", mx));
        foreach (var n in new[] { "DrawableModelsMedium", "DrawableModelsLow", "DrawableModelsVeryLow", "Bounds", "Skeleton", "Joints" }) root.Element(n)?.Remove();
        foreach (var n in new[] { "FlagsMed", "FlagsLow", "FlagsVlow" }) root.Element(n)?.SetAttributeValue("value", "0");
        Set(new XElement("DrawableModelsHigh", new XElement("Item", V("RenderMask", 255), V("Flags", 0), V("HasSkin", 0), V("BoneIndex", 0), V("Unknown1", 0), geos)));
        root.Element("Lights")?.Remove(); root.Add(new XElement("Lights"));
    }

    static IEnumerable<string> TextureNames(XElement shader) => shader.Element("Parameters")?.Elements("Item").Where(i => (string)i.Attribute("type") == "Texture").Select(i => (string)i.Element("Name")).Where(n => !string.IsNullOrEmpty(n)).ToList() ?? new List<string>();

    /// <summary>Textur aus der .ytd eines GTA-Objekts ins Modell übernehmen, falls sie dort noch nicht steckt.</summary>
    static bool EmbedFrom(Ctx c, string gtaName, string texture, XElement root, string dir)
    {
        if (root.Element("ShaderGroup")?.Element("TextureDictionary")?.Elements("Item").Any(i => texture.Equals((string)i.Element("Name"), StringComparison.OrdinalIgnoreCase)) == true) return true;
        var (_, ytds) = Props.Extract(c.Gta, c.Props, gtaName, Path.Combine(c.PropsDir, Session.SafeName(gtaName)));
        foreach (var f in ytds)
        {
            var y = new YtdFile(); y.Load(File.ReadAllBytes(f));
            var t = y.TextureDict?.Textures?.data_items?.FirstOrDefault(x => x.Name.Equals(texture, StringComparison.OrdinalIgnoreCase));
            if (t == null) continue;
            LiveEdit.Embed(root, t, dir);
            return true;
        }
        return false;
    }

    static XElement LampXml(Vector3 p, float falloff) => XElement.Parse($@"<Item><Position x=""{F(p.X)}"" y=""{F(p.Y)}"" z=""{F(p.Z)}"" /><Colour r=""255"" g=""214"" b=""160"" /><Flashiness value=""0"" /><Intensity value=""4"" />
<Flags value=""73856"" /><BoneId value=""0"" /><Type>Point</Type><GroupId value=""0"" /><TimeFlags value=""16777215"" /><Falloff value=""{F(falloff)}"" /><FalloffExponent value=""8"" />
<CullingPlaneNormal x=""0"" y=""0"" z=""-1"" /><CullingPlaneOffset value=""1"" /><Unknown45 value=""0"" /><Unknown46 value=""0"" /><VolumeIntensity value=""1"" /><VolumeSizeScale value=""1"" />
<VolumeOuterColour r=""255"" g=""255"" b=""255"" /><LightHash value=""9"" /><VolumeOuterIntensity value=""1"" /><CoronaSize value=""0"" /><VolumeOuterExponent value=""1"" /><LightFadeDistance value=""0"" />
<ShadowBlur value=""0"" /><ShadowFadeDistance value=""10"" /><SpecularFadeDistance value=""0"" /><VolumetricFadeDistance value=""12"" /><ShadowNearClip value=""0.01"" /><CoronaIntensity value=""1"" /><CoronaZBias value=""0.1"" />
<Direction x=""0"" y=""0"" z=""-1"" /><Tangent x=""1"" y=""0"" z=""0"" /><ConeInnerAngle value=""10"" /><ConeOuterAngle value=""90"" /><Extent x=""1"" y=""1"" z=""1"" /><ProjectedTextureHash /></Item>");

    // ================================================================== Tür aus der Außenhaut

    /// <summary>Durchschnittliche Helligkeit (Vertex-Farbe) der Außenhaut – damit neue Teile draußen genauso beleuchtet werden.</summary>
    static Vector2 OutsideLight(List<Piece> pieces)
    {
        var l = pieces.SelectMany(p => { int k = p.Names.IndexOf("Colour0"); return k < 0 ? Enumerable.Empty<float[]>() : p.Poly.Select(v => Values(v)[k]); }).ToList();
        return l.Count == 0 ? new Vector2(200, 0) : new Vector2(Math.Clamp(l.Average(v => v[0]), 60, 255), Math.Clamp(l.Average(v => v[1]), 0, 120));
    }

    /// <summary>
    /// Bewegliche Tür aus dem herausgeschnittenen Stück: außen und innen dieselbe Fläche, dazwischen 4,5 cm mit Kanten.
    /// Drehpunkt an der Seite, halbe Höhe – wie bei den Türen von GTA. x0…x1 = Bereich der Öffnung (bei Doppeltüren je eine Hälfte).
    /// </summary>
    static (byte[] data, Vector3 min, Vector3 max, Vector3 hinge, string txd)? MakeDoor(Ctx c, Plan p, List<Piece> pieces, Matrix frame, string dir, string name, float x0, float x1, int side)
    {
        float w = x1 - x0, h = p.Door.H, lw = w - (p.Door.Double ? 0.015f : 0.02f), lh = h - 0.02f, cx = (x0 + x1) / 2;
        var toDoor = Matrix.Invert(frame);
        if (p.Door.Double)
        {
            // Türfläche in der Mitte teilen
            var half = new Cut { Min = new Vector3(x0, -9, -9), Max = new Vector3(x1, 9, 9) };
            pieces = pieces.Select(pc =>
            {
                var m = pc.M * toDoor; int ip = pc.Names.IndexOf("Position");
                Vector3 At(Vert v) => Vector3.TransformCoordinate(v.P, m);
                if (pc.Poly.Min(v => At(v).X) >= x1 - 1e-4f || pc.Poly.Max(v => At(v).X) <= x0 + 1e-4f) return null;
                var part = Split(new List<Vert>(pc.Poly), half, At, (a, b, f) => Mix(a, b, f, pc.Names, ip), _ => { });
                return part.Count < 3 ? null : new Piece { E = pc.E, Doc = pc.Doc, Shader = pc.Shader, Geo = pc.Geo, Names = pc.Names, M = pc.M, Poly = part };
            }).Where(pc => pc != null).ToList();
        }
        var polys = new List<(Piece pc, Vector3[] at, Vector3 n, float area)>();
        foreach (var pc in pieces)
        {
            var at = pc.Poly.Select(v => Vector3.TransformCoordinate(v.P, pc.M * toDoor)).ToArray();
            var n = Vector3.Zero;
            for (int i = 1; i + 1 < at.Length; i++) n += Vector3.Cross(at[i] - at[0], at[i + 1] - at[0]) / 2;
            float a = n.Length();
            if (a < 1e-7f) continue;
            polys.Add((pc, at, n / a, a));
        }
        polys = polys.Where(x => x.at.Average(v => v.Y) < Math.Min(0.14f, p.Room.Front + 0.01f)).ToList();
        var front = polys.Where(x => x.n.Y < -0.5f).ToList();
        if (front.Sum(x => x.area) < w * h * 0.5f) return null;
        // Vorderfläche: Tiefe, in der die meiste Fläche liegt
        float y0 = Pick(front.SelectMany(x => Enumerable.Repeat(x.at.Average(v => v.Y), 1 + (int)(x.area * 40))).ToList(), 0.5f), y1 = y0 + 0.045f;
        var hinge = new Vector3(cx + side * lw / 2, (y0 + y1) / 2, h / 2);
        Vector3 Fit(Vector3 v) => new Vector3((v.X - cx) * lw / w + cx, v.Y, (v.Z - h / 2) * lh / h + h / 2) - hinge;

        var main = front.GroupBy(x => x.pc.Doc).OrderByDescending(g => g.Sum(x => x.area)).First().Key;
        var mainShader = front.Where(x => x.pc.Doc == main).GroupBy(x => (x.pc.Shader, x.pc.Geo)).OrderByDescending(g => g.Sum(x => x.area)).First().Key;
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(main.Dir)) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);
        var doc = new ShaderUpgrade.ModelDoc { File = main.File, Ext = ".ydr", Dir = dir, X = new XDocument(main.X) };
        var root = doc.X.Root;
        var group = root.Element("ShaderGroup");
        var shaders = new XElement("Shaders"); var geos = new XElement("Geometries");
        Vector3 mn = new(float.MaxValue), mx = new(float.MinValue);
        int no = 0;
        foreach (var g in polys.GroupBy(x => (x.pc.Doc, x.pc.Shader, x.pc.Geo)))
        {
            var names = g.First().pc.Names;
            int ip = names.IndexOf("Position"), inn = names.IndexOf("Normal"), it = names.IndexOf("Tangent");
            var rows = new List<string[][]>(); var idx = new List<int>();
            Vector3 a = new(float.MaxValue), z = new(float.MinValue);
            int Add(Piece pc, Vert v, Vector3 at, Vector3 normal, Vector3? tangent)
            {
                var val = Values(v).Select(x => (float[])x.Clone()).ToArray();
                (val[ip][0], val[ip][1], val[ip][2]) = (at.X, at.Y, at.Z);
                if (inn >= 0) (val[inn][0], val[inn][1], val[inn][2]) = (normal.X, normal.Y, normal.Z);
                if (it >= 0 && tangent is { } t) (val[it][0], val[it][1], val[it][2]) = (t.X, t.Y, t.Z);
                a = Vector3.Min(a, at); z = Vector3.Max(z, at);
                rows.Add(Row(new Vert { V = val }, names));
                return rows.Count - 1;
            }
            foreach (var (pc, at, n, _) in g)
            {
                var rot = pc.M * toDoor;
                Vector3 Dir(Vert v, int k, Vector3 fallback) { if (k < 0) return fallback; var q = Values(v)[k]; var d = Vector3.TransformNormal(new Vector3(q[0], q[1], q[2]), rot); return d.Length() > 1e-5f ? Vector3.Normalize(d) : fallback; }
                foreach (bool back in new[] { false, true })
                {
                    if (back && n.Y > -0.5f && n.Y < 0.5f && at.All(v => v.Y > y0 - 0.005f)) continue;
                    var ids = at.Select((v, i) =>
                    {
                        var no3 = Dir(pc.Poly[i], inn, n); var ta = Dir(pc.Poly[i], it, Vector3.UnitX);
                        var q = new Vector3(v.X, Math.Min(v.Y, y0 + 0.02f), v.Z);
                        if (back) { q.Y = y0 + y1 - q.Y; no3.Y = -no3.Y; ta.Y = -ta.Y; }
                        return Add(pc, pc.Poly[i], Fit(q), no3, ta);
                    }).ToArray();
                    for (int k = 1; k + 1 < ids.Length; k++) idx.AddRange(back ? new[] { ids[0], ids[k + 1], ids[k] } : new[] { ids[0], ids[k], ids[k + 1] });
                }
            }
            if (g.Key.Doc == main && (g.Key.Shader, g.Key.Geo) == mainShader)
            {
                // Kanten ringsum in der Farbe des nächstgelegenen Randpunkts
                var pts = g.Where(x => x.n.Y < -0.5f).SelectMany(x => x.at.Select((v, i) => (x.pc, v, vert: x.pc.Poly[i]))).ToList();
                foreach (var (p0, p1, n) in new[] { (new Vector2(x0, 0), new Vector2(x0, h), -Vector3.UnitX), (new Vector2(x1, 0), new Vector2(x1, h), Vector3.UnitX), (new Vector2(x0, 0), new Vector2(x1, 0), -Vector3.UnitZ), (new Vector2(x0, h), new Vector2(x1, h), Vector3.UnitZ) })
                {
                    var m = (p0 + p1) / 2;
                    var near = pts.OrderBy(x => (new Vector2(x.v.X, x.v.Z) - m).LengthSquared()).First();
                    var q = new[] { new Vector3(p0.X, y0, p0.Y), new Vector3(p1.X, y0, p1.Y), new Vector3(p1.X, y1, p1.Y), new Vector3(p0.X, y1, p0.Y) };
                    if (Vector3.Dot(Vector3.Cross(q[1] - q[0], q[2] - q[0]), n) < 0) Array.Reverse(q);
                    var ids = q.Select(v => Add(near.pc, near.vert, Fit(v), n, Vector3.UnitY)).ToArray();
                    idx.AddRange(new[] { ids[0], ids[1], ids[2], ids[0], ids[2], ids[3] });
                }
            }
            if (idx.Count == 0 || rows.Count > 65000) continue;
            var src = g.Key.Doc.X.Root.Element("ShaderGroup");
            var shader = new XElement(src.Element("Shaders").Elements("Item").ElementAt(g.Key.Shader));
            shaders.Add(shader);
            if (g.Key.Doc != main)
                foreach (var tn in TextureNames(shader))
                {
                    var own = src.Element("TextureDictionary")?.Elements("Item").FirstOrDefault(i => tn.Equals((string)i.Element("Name"), StringComparison.OrdinalIgnoreCase));
                    if (own == null) { EmbedFrom(c, g.First().pc.E.Name, tn, root, dir); continue; }
                    if (root.Element("ShaderGroup").Element("TextureDictionary")?.Elements("Item").Any(i => tn.Equals((string)i.Element("Name"), StringComparison.OrdinalIgnoreCase)) == true) continue;
                    if (group.Element("TextureDictionary") == null) group.AddFirst(new XElement("TextureDictionary"));
                    group.Element("TextureDictionary").Add(new XElement(own));
                    var fn = (string)own.Element("FileName");
                    if (!string.IsNullOrEmpty(fn) && File.Exists(Path.Combine(g.Key.Doc.Dir, fn))) File.Copy(Path.Combine(g.Key.Doc.Dir, fn), Path.Combine(dir, fn), true);
                }
            var geo = new XElement(g.Key.Geo);
            geo.Element("ShaderIndex").SetAttributeValue("value", no++);
            var vb = geo.Element("VertexBuffer"); vb.Element("Data2")?.Remove();
            if (vb.Element("Data") == null) vb.Add(new XElement("Data"));
            VehicleEdit.WriteVerts(vb, rows); VehicleEdit.WriteIndices(geo, idx); SetBox(geo, a, z);
            mn = Vector3.Min(mn, a); mx = Vector3.Max(mx, z);
            geos.Add(geo);
        }
        FinishModel(root, name, group, shaders, geos, mn, mx);
        var y = new YdrFile(); y.Load(ShaderUpgrade.SaveDoc(doc));
        var leaf = Fit(new Vector3(cx, (y0 + y1) / 2, h / 2));
        var box = Collision.Primitive(new Collision.Part { Type = "box", Center = new[] { leaf.X, leaf.Y, leaf.Z }, Rot = new[] { 0f, 0, 0, 1 }, Size = new[] { lw, y1 - y0, lh }, Material = 75 });
        box.UnkFlags = 18;      // wie bei GTA-Türen: nicht kletterbar, keine Deckung
        y.Drawable.Bound = Collision.Combine(new List<Bounds> { box }, y.Drawable);
        var txd = (string)ArchCache.GetValueOrDefault(front.First(x => x.pc.Doc == main).pc.E.Name)?.Element("textureDictionary");
        return (y.Save(), mn, mx, hinge, txd);
    }
}
