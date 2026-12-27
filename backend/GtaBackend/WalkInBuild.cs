using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CodeWalker;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>Aus einem Plan (Tür, Raum, Stil) alle Dateien bauen: Interior, Tür, aufgeschnittene Karten-Modelle in einer eigenen Karte und Kollision.</summary>
public static partial class WalkIn
{
    public class Plan
    {
        public string Name { get; set; }
        public string Arch { get; set; }
        public float[] Center { get; set; }                 // Mitte des gewählten Objekts
        public Opening Door { get; set; }
        public RoomBox Room { get; set; }
        public List<Opening> Windows { get; set; } = new();
        public string DoorType { get; set; } = "original";  // original | keine | Name einer GTA-Tür
        public bool HingeRight { get; set; }
        public bool Light { get; set; } = true;
        public bool Steps { get; set; } = true;
        public string Walls { get; set; } = "tapete";
        public string Floor { get; set; } = "lino";
        public string Ceiling { get; set; } = "putz";
        public int Floors { get; set; } = 1;
        public List<RoomBox> Levels { get; set; } = new();  // Etagen über dem Erdgeschoss
        public StairBox Stairs { get; set; }
        public List<string> Furniture { get; set; } = new();  // Einrichtung je Etage, leer = keine
        public List<Extra> Extras { get; set; } = new();      // weitere Räume (WalkInRooms.cs)
        public List<Link> Links { get; set; } = new();        // Verbindungen zwischen den Räumen
    }

    const string PlanDir = "begehbar";
    static string Dir(string sessionDir) => Path.Combine(sessionDir, PlanDir);
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    internal static List<Plan> LoadPlans(string sessionDir)
    {
        var d = Dir(sessionDir);
        var res = new List<Plan>();
        if (Directory.Exists(d))
            foreach (var f in Directory.GetFiles(d, "*.plan.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                try { res.Add(JsonSerializer.Deserialize<Plan>(File.ReadAllText(f), Json)); } catch (Exception ex) { Program.Log($"Begehbar {f}: {ex.Message}"); }
        return res;
    }

    /// <summary>Alle begehbar gemachten Objekte dieses Pakets.</summary>
    public static object List(string sessionDir) => new { plans = LoadPlans(sessionDir) };

    // ================================================================== Wände und Öffnungen

    /// <summary>Eine der vier Wände. Wand-Raum: x entlang der Wand, y nach innen, z oben; Ursprung wie im Tür-Raum.</summary>
    class Side
    {
        public Vector3 Out;
        public Matrix ToRoom, ToDoor, FromDoor;      // ToRoom: in die (evtl. gedrehten) Achsen des Raums
        public float U0, U1, Wall, Far;
        public int Level;            // Etage, 0 = unten
        public Cell C;               // zu diesem Raum gehört die Wand
        public float Z0, Z1;         // Boden und Decke
        public List<Hole> Holes = new();
    }

    class Hole
    {
        public Side S;
        public float U0, U1, Z0, Z1, Skin;
        public bool Door;
        public bool Pass, Open, Far;      // Öffnung zum Nachbarraum · ohne Türrahmen, über die ganze Breite · gehört zur Wand gegenüber (die Laibung baut die andere Seite)
        public float S0, S1;         // Durchgang: Tiefe an beiden Enden (Wand des Nachbarraums)
        public Link L;
        public Cut C;
        public Matrix FromWorld;      // Welt → Wand-Raum
        public float MidU => (U0 + U1) / 2;
    }

    static List<Side> Sides(RoomBox r)
    {
        var res = new List<Side>();
        foreach (var o in new[] { -Vector3.UnitY, Vector3.UnitX, Vector3.UnitY, -Vector3.UnitX })
        {
            Vector3 y = -o, x = Vector3.Cross(y, Vector3.UnitZ);
            var m = new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, 0, 0, 1, 0, 0, 0, 0, 1);
            var turn = TurnOf(r); var back = Matrix.Invert(m);
            var s = new Side { Out = Vector3.TransformNormal(o, turn), ToRoom = m, ToDoor = m * turn, FromDoor = Matrix.Invert(m * turn) };
            Vector3 a = Vector3.TransformCoordinate(new Vector3(-r.Left, r.Front, 0), back), b = Vector3.TransformCoordinate(new Vector3(r.Right, r.Back, 0), back);
            s.Z1 = r.Height;
            s.U0 = Math.Min(a.X, b.X); s.U1 = Math.Max(a.X, b.X); s.Wall = Math.Min(a.Y, b.Y); s.Far = Math.Max(a.Y, b.Y);
            res.Add(s);
        }
        return res;
    }

    /// <summary>Tür und Fenster des Plans als Öffnungen in den vier Wänden.</summary>
    static List<Side> Openings(Plan p, List<Ent> ents, List<string> warnings)
    {
        var frame = Frame(p.Door.P, p.Door.D);
        var toDoor = Matrix.Invert(frame);
        float pitch = Pitch(p);
        var sides = Cells(p).SelectMany(k => Sides(k.Box).Select(s => { s.C = k; s.Level = k.Level; s.Z0 = k.Z0; s.Z1 = k.Z0 + k.Height; return s; })).ToList();
        float reach = FarOf(p);
        var soups = new Dictionary<Vector3, List<Tri>>();
        var core = p.Stairs?.Rect(pitch, CoreWall + 0.05f);
        var hull = ents.Where(e => !e.Big && !Loose(e, p)).ToList();
        void Add(Side s, Hole h)
        {
            h.S = s; h.FromWorld = toDoor * s.FromDoor;
            h.C = new Cut { FromWorld = h.FromWorld, Min = new Vector3(h.U0, h.Skin - 0.15f, h.Z0), Max = new Vector3(h.U1, s.Wall + 0.02f, h.Z1) };
            s.Holes.Add(h);
        }
        Add(sides[0], new Hole { Door = true, U0 = -p.Door.W / 2, U1 = p.Door.W / 2, Z0 = 0, Z1 = p.Door.H, Skin = 0 });
        // Durchgänge: Die Wand von A bekommt die ganze Laibung bis zur Wand von B, dort ist nur das Loch
        foreach (var l in p.Links ?? new())
        {
            Side a = sides.Where(x => x.C.Id == l.A).ElementAtOrDefault(l.Sa), b = sides.Where(x => x.C.Id == l.B).ElementAtOrDefault(l.Sb);
            if (l.Kind == "wand" || a == null || b == null || l.U1 - l.U0 < 0.1f) continue;
            float high = Math.Min(l.H, Math.Min(a.Z1 - a.Z0, b.Z1 - b.Z0));
            foreach (var h in new[]
            {
                new Hole { S = a, U0 = Math.Max(l.U0, a.U0), U1 = Math.Min(l.U1, a.U1), Skin = a.Wall - Math.Max(l.G0, l.G1), S0 = a.Wall - l.G0, S1 = a.Wall - l.G1 },
                new Hole { S = b, U0 = Math.Max(l.V0, b.U0), U1 = Math.Min(l.V1, b.U1), Skin = b.Wall, S0 = b.Wall, S1 = b.Wall, Far = true },
            })
            {
                h.Pass = true; h.Open = l.Kind == "offen"; h.L = l; h.Z0 = h.S.Z0; h.Z1 = h.S.Z0 + high;
                Add(h.S, h);
                h.C.Min.Y = h.Skin - 0.01f;
            }
        }
        int skipped = 0, many = 0;
        // Je Etage höchstens so viele (jedes Fenster ist ein eigenes Portal), die größten zuerst
        int most = p.Floors > 4 ? 6 : 12;
        foreach (var w in (p.Windows ?? new()).OrderByDescending(w => w.W * w.H))
        {
            var n = Vector3.TransformNormal(w.D, toDoor);
            var mid = Vector3.TransformCoordinate(w.P + Vector3.UnitZ * (w.H / 2), toDoor);
            int level = p.Floors > 1 ? (int)MathF.Floor(mid.Z / pitch) : 0;
            if (level < 0 || level >= Math.Max(1, p.Floors)) continue;      // liegt über den Etagen oder im Keller
            var s = sides.Where(x => x.Level == level).OrderByDescending(x => Vector3.Dot(x.Out, n)).First();
            if (p.Extras is { Count: > 0 })
            {
                // Mehrere Räume: die Wand, die gleich hinter dem Fenster liegt
                var foot = Vector3.TransformCoordinate(w.P, toDoor);
                s = sides.Where(x => x.Level == level && Vector3.Dot(x.Out, n) >= 0.97f).Select(x => (x, q: Vector3.TransformCoordinate(foot, x.FromDoor)))
                    .Where(k => k.q.X > k.x.U0 && k.q.X < k.x.U1 && k.x.Wall - k.q.Y is > -0.3f and < 1.6f).OrderBy(k => Math.Abs(k.x.Wall - k.q.Y)).Select(k => k.x).FirstOrDefault();
                if (s == null) { skipped++; continue; }
            }
            if (Vector3.Dot(s.Out, n) < 0.97f) { skipped++; continue; }
            var at = Vector3.TransformCoordinate(Vector3.TransformCoordinate(w.P, toDoor), s.FromDoor);
            float u0 = Math.Max(at.X - w.W / 2, s.U0 + 0.04f), u1 = Math.Min(at.X + w.W / 2, s.U1 - 0.04f), z0 = Math.Max(at.Z, s.Z0 + 0.1f), z1 = Math.Min(at.Z + w.H, s.Z1 - 0.05f);
            if (u1 - u0 < 0.2f || z1 - z0 < 0.2f || s.Holes.Any(h => u0 < h.U1 + 0.05f && u1 > h.U0 - 0.05f && z0 < h.Z1 + 0.05f && z1 > h.Z0 - 0.05f)) { skipped++; continue; }
            if (core is { } k && s.C.Main)
            {
                // Dahinter steht die Treppe
                Vector3 a = Vector3.TransformCoordinate(new Vector3(u0, s.Wall, 0), s.ToDoor), b = Vector3.TransformCoordinate(new Vector3(u1, s.Wall + 0.5f, 0), s.ToDoor);
                if (Math.Max(a.X, b.X) > k.x0 && Math.Min(a.X, b.X) < k.x1 && Math.Max(a.Y, b.Y) > k.y0 && Math.Min(a.Y, b.Y) < k.y1) { skipped++; continue; }
            }
            if (sides.Where(x => x.Level == level).Sum(x => x.Holes.Count(h => !h.Door && !h.Pass)) >= most) { many++; continue; }
            if (!soups.TryGetValue(s.Out, out var soup)) soups[s.Out] = soup = Soup(hull, toDoor * s.FromDoor, reach, up: p.Floors * pitch + 3);
            float skin = Pick(Steps(u0 + 0.05f, u1 - 0.05f, 0.2f).SelectMany(u => Steps(z0 + 0.05f, z1 - 0.05f, 0.2f).Select(z => Cast(soup, new Vector3(u, at.Y - 0.35f, z), Vector3.UnitY, 1, Facing.Against, out _) + at.Y - 0.35f)).ToList(), 0.1f);
            if (!float.IsFinite(skin) || skin > s.Wall - 0.01f || skin < s.Wall - 1.5f) {      // zu weit weg: das gäbe einen langen Schacht
                skipped++; continue; }
            Add(s, new Hole { U0 = u0, U1 = u1, Z0 = z0, Z1 = z1, Skin = skin });
        }
        if (skipped > 0) warnings.Add(p.Extras is { Count: > 0 } ? $"{(skipped == 1 ? "Ein Fenster liegt" : $"{skipped} Fenster liegen")} nicht an einer Raumwand (oder über einer Tür oder hinter der Treppe) und {(skipped == 1 ? "bleibt" : "bleiben")} zu." : $"{skipped} Fenster liegen schräg, am Rand, weit vor der Raumwand, über der Tür oder hinter der Treppe und bleiben zu.");
        if (many > 0) warnings.Add($"{many} kleinere Fenster bleiben zu – mehr als {most} je Etage würden das Spiel ausbremsen.");
        return sides;
    }

    /// <summary>Frei stehendes Deko-Objekt (Fass, Stuhl …), kein Teil des Gebäudes.</summary>
    static bool Loose(Ent e, Plan p) => Loose(e, p.Arch);

    static bool Loose(Ent e, string arch)
    {
        if (e.Name.Equals(arch, StringComparison.OrdinalIgnoreCase)) return false;
        var s = e.Box.Maximum - e.Box.Minimum;
        return (e.Name.StartsWith("prop_") || e.Name.StartsWith("p_") || e.Name.StartsWith("v_")) && Math.Max(s.X, Math.Max(s.Y, s.Z)) < 2.8f;
    }

    // ================================================================== Außen: Karte aufschneiden

    /// <summary>Herausgeschnittenes Stück der Außenhaut (für die Tür).</summary>
    class Piece
    {
        public Ent E;
        public ShaderUpgrade.ModelDoc Doc;
        public int Shader;
        public XElement Geo;
        public List<string> Names;
        public Matrix M;             // Modell → Welt
        public List<Vert> Poly;
    }

    class Outside
    {
        public Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<Plan, List<XElement>> Items = new();
        public Dictionary<Plan, List<Piece>> Pieces = new();
        public Dictionary<Plan, List<Side>> Sides = new();
        public Dictionary<Plan, List<Tri>> Skin = new();       // Außenhaut im Tür-Raum
        public Dictionary<Plan, float> Lod = new();
        public Dictionary<string, List<OwnMap.Hide>> Hides = new();   // je Plan: Original-Objekte, die im Spiel ausgeblendet werden
        public List<Ent> Touched = new();                      // ersetzte und weggeräumte Objekte der Karte
        public List<string> Warnings = new();
        public int Models, Collisions, Hidden;
    }

    class State { public Dictionary<string, string> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase); }

    static string Hash(byte[] b) => System.Convert.ToHexString(SHA1.HashData(b));

    static State LoadState(string sessionDir)
    {
        var f = Path.Combine(Dir(sessionDir), "stand.json");
        try { return File.Exists(f) ? JsonSerializer.Deserialize<State>(File.ReadAllText(f), Json) : new State(); } catch { return new State(); }
    }

    /// <summary>Unveränderte Fassung einer Kollisions-Datei der Karte: aus dem Paket (falls sie schon vorher darin lag), sonst aus GTA.</summary>
    static byte[] BaseFile(Ctx c, string sessionDir, State st, string archive, string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..].ToLowerInvariant();
        var kept = Path.Combine(Dir(sessionDir), "basis", name);
        if (File.Exists(kept)) return File.ReadAllBytes(kept);
        var own = Path.Combine(sessionDir, "stream", name);
        if (File.Exists(own) && !st.Files.ContainsKey(name))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            File.Copy(own, kept);
            return File.ReadAllBytes(own);
        }
        var (data, fe) = World.ReadEntry(c.Gta, archive, path);
        if (data == null) return null;
        return fe is RpfResourceFileEntry rr ? ResourceBuilder.AddResourceHeader(rr, ResourceBuilder.Compress(data)) : data;
    }

    static Outside CutOutside(Ctx c, string sessionDir, List<Plan> plans, State st, string tmp)
    {
        var res = new Outside();
        var touched = new Dictionary<string, (Ent e, Plan first, List<(Plan p, Cut c)> cuts)>();
        var hide = new Dictionary<string, Ent>();
        var hider = new Dictionary<string, Plan>();
        var here = Present(c, sessionDir, st);
        var colCuts = new List<Cut>();
        foreach (var p in plans)
        {
            Program.Progress($"{p.Name}: Umgebung wird geladen …");
            var frame = Frame(p.Door.P, p.Door.D);
            var toDoor = Matrix.Invert(frame);
            var r = p.Room;
            var all = Extent(p);
            float pitch = Pitch(p), tall = all.top;
            var mid = Vector3.TransformCoordinate(new Vector3((all.x0 + all.x1) / 2, (all.y0 + all.y1) / 2, tall / 2), frame);
            var ents = Near(c, mid, new Vector2(all.x1 - all.x0, all.y1 - Math.Min(all.y0, 0)).Length() / 2 + 1.5f, tall / 2 + 1.5f, tall / 2 + 1.5f);
            var sides = Openings(p, ents, res.Warnings);
            // Je Etage ein Raum; bis auf die oberste reicht er durch die Decke hindurch
            var roomCuts = Cells(p).Select(k => new Cut { FromWorld = toDoor * Matrix.Invert(TurnOf(k.Box)), Min = new Vector3(-k.Box.Left, k.Box.Front, k.Z0), Max = new Vector3(k.Box.Right, k.Box.Back, !k.Main || k.Level == p.Floors - 1 ? k.Z0 + k.Height : k.Z0 + pitch), Room = true }).ToList();
            var cuts = sides.SelectMany(s => s.Holes).Select(h => h.C).Concat(roomCuts).ToList();
            // Gleich hinter Tür und Fenstern darf nichts vom Original stehen bleiben (schräge Innenflächen, Schürzen …)
            cuts.AddRange(sides.SelectMany(s => s.Holes).Select(h => new Cut { FromWorld = h.FromWorld, Min = new Vector3(h.U0, h.C.Max.Y, h.Z0), Max = new Vector3(h.U1, h.C.Max.Y + 0.6f, h.Z1) }).ToList());
            colCuts.AddRange(cuts.Where(k => !k.Room).Select(k => new Cut { FromWorld = k.FromWorld, Min = k.Min - new Vector3(0.02f, 0.05f, 0), Max = k.Max + new Vector3(0.02f, 0, 0.02f) }));
            colCuts.AddRange(roomCuts.Select(k => new Cut { FromWorld = k.FromWorld, Min = k.Min, Max = k.Max }));
            colCuts.Add(InFront(sides[0].Holes[0].C));
            res.Sides[p] = sides; res.Pieces[p] = new(); res.Items[p] = new();
            res.Skin[p] = Soup(ents.Where(e => !e.Big && !Loose(e, p)), toDoor, FarOf(p), up: tall + 2);
            var main = ents.Where(e => e.Name.Equals(p.Arch, StringComparison.OrdinalIgnoreCase)).ToList();
            res.Lod[p] = main.Select(e => e.D.lodDist).DefaultIfEmpty(0).Max();
            foreach (var e in ents)
            {
                bool isMain = e.Name.Equals(p.Arch, StringComparison.OrdinalIgnoreCase);
                if (!here(e))
                {
                    if (isMain && cuts.Any(k => Touches(e, k))) throw new UserError($"„{e.Name}“ steht in diesem Paket nicht mehr so da wie im Original – vermutlich ist er durch eine andere Map ersetzt. Bitte einen anderen auswählen.");
                    continue;
                }
                if (!isMain && OnlyStory(c, e)) continue;
                if (Loose(e, p))
                {
                    bool gone = cuts.Any(k => Contains(Vector3.TransformCoordinate(e.Box.Center, k.FromWorld), k.Room ? k : new Cut { Min = k.Min - new Vector3(0.1f, 0.35f, 0.1f), Max = k.Max + new Vector3(0.1f, 0.1f, 0.1f) }));
                    if (gone && hide.TryAdd(e.Key, e)) hider[e.Key] = p;
                    continue;
                }
                var hits = cuts.Where(k => Touches(e, k)).ToList();
                if (hits.Count == 0) continue;
                if (!touched.TryGetValue(e.Key, out var t)) touched[e.Key] = t = (e, p, new());
                t.cuts.AddRange(hits.Select(k => (p, k)));
            }
        }

        // Modelle aufschneiden
        var rename = new Dictionary<string, (Ent e, string name, float lod)>();
        var number = new Dictionary<Plan, int>();
        var arch = ArchetypeXml(c, touched.Values.Select(t => t.e.Name).Distinct());
        foreach (var (key, (e, first, list)) in touched.OrderByDescending(t => t.Value.e.Name.Equals(t.Value.first.Arch, StringComparison.OrdinalIgnoreCase)).ThenBy(t => t.Key).Select(t => (t.Key, t.Value)))
        {
            if (!arch.TryGetValue(e.Name, out var def)) { res.Warnings.Add($"{e.Name}: Die Objekt-Definition fehlt, das Teil bleibt unverändert."); continue; }
            int no = number[first] = number.GetValueOrDefault(first) + 1;
            Program.Progress($"Öffnung wird in {e.Name} geschnitten …");
            var name = $"{first.Name}_a{no}";
            var doc = ShaderUpgrade.LoadDoc(e.M.File, Path.Combine(tmp, name));
            var owner = list.ToDictionary(x => x.c, x => x.p);
            var pieces = new List<Piece>();
            bool any = CutModel(doc.X.Root, e.W, list.Select(x => x.c).ToList(), (k, geo, si, m, poly) =>
                pieces.Add(new Piece { E = e, Doc = doc, Shader = si, Geo = geo, Names = VehicleEdit.LayoutNames(geo.Element("VertexBuffer")), M = m, Poly = poly }), (k) => !k.Room && owner[k] != null && res.Sides[owner[k]][0].Holes[0].C == k);
            byte[] bytes = null;
            YdrFile y;
            if (any) { doc.X.Root.SetElementValue("Name", name + ".#dr"); bytes = ShaderUpgrade.SaveDoc(doc); }
            y = new YdrFile(); y.Load(bytes ?? File.ReadAllBytes(e.M.File));
            bool hadBound = y.Drawable.Bound != null, carved = false;
            if (hadBound)
            {
                var b = Carve(y.Drawable.Bound, e.W, list.Where(x => res.Sides[x.p][0].Holes[0].C == x.c).Select(x => InFront(x.c)).Concat(list.Select(x => x.c).Select(k => k.Room ? new Cut { FromWorld = k.FromWorld, Min = k.Min, Max = k.Max } : new Cut { FromWorld = k.FromWorld, Min = k.Min - new Vector3(0.02f, 0.05f, 0), Max = k.Max + new Vector3(0.02f, 0, 0.02f) })).ToList(), out carved);
                if (carved) { y.Drawable.Bound = b; y.Drawable.Name = name + ".#dr"; bytes = y.Save(); }
            }
            if (bytes == null) { number[first]--; continue; }
            res.Files[name + ".ydr"] = bytes;
            res.Models++;
            foreach (var pc in pieces) { var p = list.First(x => x.c == pc.Poly[0].From).p; res.Pieces[p].Add(pc); }
            // Archetyp: Kopie des Originals mit neuem Namen
            var item = new XElement(def);
            item.SetElementValue("name", name); item.SetElementValue("assetName", name); item.SetElementValue("assetType", "ASSET_TYPE_DRAWABLE");
            item.SetElementValue("drawableDictionary", "");
            bool bound = y.Drawable.Bound != null;
            if (hadBound) item.SetElementValue("physicsDictionary", bound ? name : "");
            if (hadBound && !bound) { uint fl = (uint)GetInt(item, "flags") & ~(1u << 29); item.Element("flags")?.SetAttributeValue("value", fl); }
            res.Items[first].Add(item);
            float lod = e.D.lodDist > 0 ? e.D.lodDist : P((string)item.Element("lodDist")?.Attribute("value") ?? "0");
            rename[key] = (e, name, lod);
            res.Lod[first] = Math.Max(res.Lod[first], lod);
        }

        // Die Original-Karten (.ymap) bleiben unangetastet: Die neuen Modelle kommen in eine eigene Karte, die alten Objekte blendet ein Skript aus
        var stay = plans.Count == 0 ? new() : Neighbours(c, rename.Values.Select(x => x.e).Concat(hide.Values).ToList());
        foreach (var p in plans)
        {
            var mine = rename.Where(x => touched[x.Key].first == p).Select(x => x.Value).ToList();
            var items = mine.Select(x => { var d = x.e.D; d.archetypeName = JenkHash.GenHash(x.name); d.lodDist = Math.Max(d.lodDist, x.lod); return new OwnMap.Item { D = d, Ext = x.e.Ext }; }).ToList();
            res.Hides[p.Name] = mine.Select(x => x.e).Concat(hide.Values.Where(e => hider[e.Key] == p)).Select(e =>
            {
                var h = OwnMap.HideOf(e.D, e.Name);
                // Ausgeblendet wird jedes gleiche Modell im Umkreis: Steht eins daneben, das bleiben soll, den Umkreis kleiner machen
                foreach (var n in stay.Where(n => n.Name == e.Name)) h.R = Math.Min(h.R, MathF.Round((n.D.position - e.D.position).Length() * 0.45f, 3));
                return h;
            }).Where(h => h.R > 0.01f).ToList();
            if (items.Count == 0) continue;
            foreach (var (_, name, _) in mine) JenkIndex.Ensure(name);
            var file = p.Name + OwnMap.Suffix;
            JenkIndex.Ensure(file);
            var box = mine.ToDictionary(x => JenkHash.GenHash(x.name), x => Props.BoxOf(x.e.D.archetypeName.Hash));
            res.Files[file + ".ymap"] = OwnMap.Build(file, items, h => box.TryGetValue(h, out var k) && k is { } v ? new OwnMap.Size(v.min, v.max, 0) : null);
        }
        res.Hidden = hide.Count;
        res.Touched = rename.Values.Select(x => x.e).Concat(hide.Values).ToList();

        // Kollision der Karte
        var idx = World.LoadIndex(c.World);
        var boxes = colCuts.Select(k => new BoundingBox(k.Min, k.Max).Transform(Matrix.Invert(k.FromWorld))).ToList();
        foreach (var col in idx.Cols.Where(x => boxes.Any(b => new BoundingBox(new Vector3(x.Min), new Vector3(x.Max)).Intersects(b))))
        {
            var file = col.P[(col.P.LastIndexOf('/') + 1)..].ToLowerInvariant();
            try
            {
                var raw = BaseFile(c, sessionDir, st, col.A, col.P);
                if (raw == null) continue;
                var y = new YbnFile(); y.Load(raw);
                var b = Carve(y.Bounds, Matrix.Identity, colCuts, out bool changed);
                if (!changed || b == null) continue;
                Program.Progress($"Kollision {file} wird geöffnet …");
                y.Bounds = b; b.OwnerYbn = y;
                res.Files[file] = y.Save();
                res.Collisions++;
            }
            catch (Exception ex) when (ex is not UserError) { res.Warnings.Add($"Kollision {file}: {ex.Message}"); }
        }
        return res;
    }

    /// <summary>Die Kollision ist gröber als das Modell und steht oft ein Stück vor der sichtbaren Wand: auch dort die Türöffnung frei machen.</summary>
    static Cut InFront(Cut door) => new() { FromWorld = door.FromWorld, Min = new Vector3(door.Min.X - 0.02f, door.Min.Y - 0.6f, door.Min.Z), Max = new Vector3(door.Max.X + 0.02f, door.Min.Y, door.Max.Z + 0.02f), Upright = true };

    static bool Touches(Ent e, Cut k)
    {
        var tf = e.W * k.FromWorld;
        var b = new BoundingBox(k.Min, k.Max).Transform(Matrix.Invert(k.FromWorld));
        if (!e.Box.Expand(0.05f).Intersects(b)) return false;
        foreach (var t in e.M.Tris)
        {
            Vector3 x = Vector3.TransformCoordinate(t.A, tf), y = Vector3.TransformCoordinate(t.B, tf), z = Vector3.TransformCoordinate(t.C, tf);
            if (Outside_(x, y, z, k)) continue;
            if (k.Room && e.Big && !(Contains(x, k) && Contains(y, k) && Contains(z, k))) continue;     // Gelände wird nicht beschnitten
            if (k.Room && !(Contains(x, k) && Contains(y, k) && Contains(z, k)) && !k.FacesInside(x, y, z)) continue;
            if (Split(new List<Vector3> { x, y, z }, k, v => v, Vector3.Lerp, _ => { }).Count > 2) return true;
        }
        if (e.M.Bound == null) return false;
        bool hit = false;
        Collision.Tessellate(e.M.Bound, tf, (x, y, z) => { if (!hit && !Outside_(x, y, z, k) && Split(new List<Vector3> { x, y, z }, k, v => v, Vector3.Lerp, _ => { }).Count > 2) hit = true; });
        return hit;
    }

    static BoundingBox Expand(this BoundingBox b, float m) => new(b.Minimum - m, b.Maximum + m);
    static ContainmentType Contains(this BoundingBox b, Vector3 p) => b.Contains(ref p);
    static bool Intersects(this BoundingBox a, BoundingBox b) => a.Minimum.X <= b.Maximum.X && a.Maximum.X >= b.Minimum.X && a.Minimum.Y <= b.Maximum.Y && a.Maximum.Y >= b.Minimum.Y && a.Minimum.Z <= b.Maximum.Z && a.Maximum.Z >= b.Minimum.Z;

    /// <summary>
    /// Steht das Objekt in diesem Paket noch da? Bringt eine geöffnete Resource ihre eigene Fassung der Karte mit, kann es dort fehlen oder ersetzt sein.
    /// (Diese Fassung wird nur gelesen.)
    /// </summary>
    static Func<Ent, bool> Present(Ctx c, string sessionDir, State st)
    {
        var cache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> Read(string file)
        {
            if (cache.TryGetValue(file, out var have)) return have;
            var f = Path.Combine(sessionDir, "stream", file);
            HashSet<string> keys = null;
            if (File.Exists(f) && !st.Files.ContainsKey(file))
                try { keys = (Mlo.LoadYmap(f).AllEntities ?? Array.Empty<YmapEntityDef>()).Select(e => new Ent { D = e._CEntityDef }.Key).ToHashSet(); } catch (Exception ex) { Program.Log($"{file}: {ex.Message}"); }
            return cache[file] = keys;
        }
        return e =>
        {
            var own = e.Maps.Select(m => Read(m.P[(m.P.LastIndexOf('/') + 1)..].ToLowerInvariant())).Where(k => k != null).ToList();
            return own.Count == 0 || own.Any(k => k.Contains(e.Key));
        };
    }

    /// <summary>Nur in der Einzelspieler-Fassung der Karte vorhanden: FiveM lädt die „hei_“-Fassung, dort steht das Objekt nicht.</summary>
    static bool OnlyStory(Ctx c, Ent e)
    {
        static string File(World.YmapRef m) => m.P[(m.P.LastIndexOf('/') + 1)..].ToLowerInvariant();
        return e.Maps.Count > 0 && e.Maps.All(m => !File(m).StartsWith("hei_") && World.HasMap(c.World, "hei_" + File(m)));
    }

    /// <summary>Gleiche Modelle dicht neben ausgeblendeten Objekten, die stehen bleiben sollen.</summary>
    static List<Ent> Neighbours(Ctx c, List<Ent> gone)
    {
        var res = new Dictionary<string, Ent>();
        var keys = gone.Select(e => e.Key).ToHashSet();
        foreach (var e in gone)
            foreach (var (_, ym) in World.MapsAt(c.Gta, c.World, e.D.position.X, e.D.position.Y, 5))
                foreach (var x in ym.AllEntities ?? Array.Empty<YmapEntityDef>())
                {
                    if (x._CEntityDef.archetypeName.Hash != e.D.archetypeName.Hash || (x.Position - e.D.position).Length() > 5) continue;
                    var n = new Ent { Name = e.Name, D = x._CEntityDef };
                    // Fast gleiche Stelle: dasselbe Objekt in der anderen Fassung der Karte
                    if (!keys.Contains(n.Key) && (x.Position - e.D.position).Length() > 0.1f) res[n.Key] = n;
                }
        return res.Values.ToList();
    }

    // ------------------------------------------------------------------ Archetyp-Definitionen

    static readonly Dictionary<string, XElement> ArchCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Vollständige Definitionen aus den .ytyp-Dateien des Spiels (die neueste gilt).</summary>
    static Dictionary<string, XElement> ArchetypeXml(Ctx c, IEnumerable<string> names)
    {
        var want = names.Where(n => !ArchCache.ContainsKey(n)).ToDictionary(n => JenkHash.GenHash(n.ToLowerInvariant()), n => n);
        if (want.Count > 0)
        {
            var hits = new Dictionary<string, (RpfFile owner, RpfFileEntry fe)>();
            int i = 0; var archives = Props.GameArchives(c.Gta);
            foreach (var a in archives)
            {
                Program.Progress($"Objekt-Definitionen werden gesucht ({++i}/{archives.Count}) …");
                RpfFile rpf; try { rpf = Props.Archive(a); } catch { continue; }
                foreach (var (owner, fe) in Props.Walk(rpf))
                {
                    if (!fe.Name.EndsWith(".ytyp", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        var data = owner.ExtractFile(fe); if (data == null) continue;
                        if (!want.Keys.Any(h => Has(data, h))) continue;
                        var y = new YtypFile(); y.Load(data, fe);
                        foreach (var x in y.AllArchetypes ?? Array.Empty<Archetype>())
                            if (x is not MloArchetype && want.TryGetValue(x._BaseArchetypeDef.name.Hash, out var n)) hits[n] = (owner, fe);
                    }
                    catch { }
                }
            }
            foreach (var g in hits.GroupBy(h => h.Value.fe.Path))
            {
                var (owner, fe) = g.First().Value;
                var y = new YtypFile(); y.Load(owner.ExtractFile(fe), fe);
                foreach (var it in XDocument.Parse(MetaXml.GetXml(y, out _)).Root.Element("archetypes").Elements("Item"))
                    foreach (var (n, _) in g)
                        if (ShaderUpgrade.NameHash((string)it.Element("name")) == JenkHash.GenHash(n.ToLowerInvariant())) ArchCache[n] = it;
            }
        }
        return ArchCache.ToDictionary(k => k.Key, k => k.Value, StringComparer.OrdinalIgnoreCase);
    }

    static bool Has(byte[] data, uint h)
    {
        for (int i = 0; i + 4 <= data.Length; i += 4) if (BitConverter.ToUInt32(data, i) == h) return true;
        return false;
    }

    /// <summary>Einfache Objekt-Definition für ein selbst gebautes Modell.</summary>
    static XElement NewItem(string name, Vector3 mn, Vector3 mx, string txd, bool bound, uint flags, int special, float lod)
    {
        XElement V(string n, Vector3 v) => new(n, new XAttribute("x", F(v.X)), new XAttribute("y", F(v.Y)), new XAttribute("z", F(v.Z)));
        XElement Val(string n, object v) => new(n, new XAttribute("value", v));
        return new XElement("Item", new XAttribute("type", "CBaseArchetypeDef"),
            Val("lodDist", F(lod)), Val("flags", flags), Val("specialAttribute", special), V("bbMin", mn), V("bbMax", mx), V("bsCentre", (mn + mx) / 2), Val("bsRadius", F((mx - mn).Length() / 2)),
            Val("hdTextureDist", F(Math.Min(100, lod))), new XElement("name", name), new XElement("textureDictionary", txd ?? ""), new XElement("clipDictionary"), new XElement("drawableDictionary"),
            new XElement("physicsDictionary", bound ? name : ""), new XElement("assetType", "ASSET_TYPE_DRAWABLE"), new XElement("assetName", name), new XElement("extensions"));
    }

    /// <summary>Außenteile, Tür und Stufen in die YTYP des Interiors eintragen (die wird im Spiel in jedem Fall geladen).</summary>
    static byte[] WithArchetypes(byte[] ytyp, string plan, List<XElement> items)
    {
        var y = new YtypFile(); y.Load(ytyp);
        var x = XDocument.Parse(MetaXml.GetXml(y, out _));
        var list = x.Root.Element("archetypes");
        var own = new System.Text.RegularExpressions.Regex($"^{System.Text.RegularExpressions.Regex.Escape(plan)}_(a\\d+|e\\d+|r\\d+|door2?|stufen)$");
        list.Elements("Item").Where(i => own.IsMatch((string)i.Element("name") ?? "")).Remove();
        list.Add(items.Select(i => new XElement(i)));
        var doc = new XmlDocument(); doc.LoadXml(x.ToString());
        return XmlMeta.GetData(doc, MetaFormat.RSC, "") ?? throw new UserError("Die Objekt-Definitionen konnten nicht geschrieben werden.");
    }

    // ================================================================== Alles zusammen

    /// <summary>Plan bauen (oder einen vorhandenen neu bauen). Andere Pläne im selben Paket werden dabei mit berücksichtigt.</summary>
    public static object Build(Ctx c, string sessionDir, Plan plan, string backupDir)
    {
        plan.Name = Session.SafeName(plan.Name);
        if (plan.Name.Length > 40) plan.Name = plan.Name[..40].Trim('_');
        if (plan.Door == null || plan.Room == null) throw new UserError("Tür oder Raum fehlt.");
        Check(c, plan);
        Directory.CreateDirectory(Path.Combine(sessionDir, "stream"));
        var plans = LoadPlans(sessionDir);
        var before = plans.FirstOrDefault(p => p.Name == plan.Name);
        if (before == null && File.Exists(Path.Combine(sessionDir, "stream", plan.Name + ".ytyp"))) throw new UserError($"Im Paket gibt es schon ein Interior „{plan.Name}“. Bitte einen anderen Namen nehmen.");
        plans = plans.Where(p => p.Name != plan.Name).Append(plan).ToList();
        foreach (var o in plans.Where(p => p != plan && (p.Door.P - plan.Door.P).Length() < 0.5f)) throw new UserError($"Diese Tür gehört schon zu „{o.Name}“.");
        var tmp = Textures.TempDir();
        try
        {
            var st = LoadState(sessionDir);
            var o = CutOutside(c, sessionDir, plans, st, tmp);
            Program.Progress("Innenraum wird gebaut …");
            var export = Path.Combine(tmp, "neu"); Directory.CreateDirectory(export);
            var warnings = o.Warnings;
            var inside = Inside(c, plan, o, export, warnings);
            var result = MloCreate.ApplyNew(sessionDir, export, plan.Name, backupDir, before == null ? null : Origin(before) * Matrix.Invert(Origin(plan)));
            foreach (var (n, b) in inside.files) Put(sessionDir, n, b, backupDir);
            foreach (var leaf in new[] { "_door.ydr", "_door2.ydr" }) if (!inside.files.ContainsKey(plan.Name + leaf)) Drop(sessionDir, plan.Name + leaf, backupDir);
            if (!inside.files.ContainsKey(plan.Name + "_stufen.ydr")) Drop(sessionDir, plan.Name + "_stufen.ydr", backupDir);
            for (int k = 2; k <= MaxFloors; k++) if (!inside.files.ContainsKey($"{plan.Name}_e{k}.ydr")) Drop(sessionDir, $"{plan.Name}_e{k}.ydr", backupDir);
            for (int k = 1; k <= MaxExtras; k++) if (!inside.files.ContainsKey($"{plan.Name}_r{k}.ydr")) Drop(sessionDir, $"{plan.Name}_r{k}.ydr", backupDir);
            WriteOutside(sessionDir, plans, o, st, backupDir, plan, inside.items);
            Directory.CreateDirectory(Dir(sessionDir));
            File.WriteAllText(Path.Combine(Dir(sessionDir), plan.Name + ".plan.json"), JsonSerializer.Serialize(plan, Json));
            int placed = Furnish_(c, sessionDir, plan, before, backupDir, warnings);
            return new { furniture = placed, name = plan.Name, key = $"stream/{plan.Name}.ytyp|{plan.Name}", models = o.Models, collisions = o.Collisions, hidden = o.Hidden, replaced = o.Touched.Count - o.Hidden, touched = o.Touched.Select(e => new { name = e.Name, pos = new[] { e.D.position.X, e.D.position.Y, e.D.position.Z } }).ToList(), files = o.Files.Keys.OrderBy(x => x).ToList(), warnings = warnings.Distinct().ToList(), result };
        }
        finally { Textures.TryDelete(tmp); }
    }

    /// <summary>Gewählte Einrichtungen aufstellen. Hat sich an Raum und Auswahl nichts geändert, bleibt alles stehen, wie es ist.</summary>
    static int Furnish_(Ctx c, string sessionDir, Plan plan, Plan before, string backupDir, List<string> warnings)
    {
        static string Of(Plan p, int i) => p?.Furniture != null && i < p.Furniture.Count ? p.Furniture[i] ?? "" : "";
        static string Shape(Plan p) => JsonSerializer.Serialize(new { p.Room, p.Door, p.Levels, p.Stairs, x = p.Extras?.Count > 0 ? Cells(p).Where(k => k.X != null).Select(k => new { k.No, k.Id, k.Box.Left, k.Box.Right, k.Box.Front, k.Box.Back, k.Box.Turn, k.Height }) : null, l = p.Extras?.Count > 0 ? p.Links?.Select(l => new { l.Kind, l.Pts }) : null });
        bool moved = before != null && Shape(before) != Shape(plan);
        int n = 0;
        var cells = Cells(plan); int floors = cells.Count;
        // Möbel eines gelöschten Raums nicht in den Nachbarraum mitnehmen
        bool lost = before?.Extras?.Any(x => !string.IsNullOrEmpty(x.Furniture) && !(plan.Extras ?? new()).Any(y => y.Id == x.Id)) == true;
        for (int i = 0; i < floors; i++)
        {
            string now = cells[i].X is { } own ? own.Furniture ?? "" : Of(plan, i), was = cells[i].X != null ? before?.Extras?.FirstOrDefault(x => x.Id == cells[i].Id)?.Furniture ?? "" : Of(before, i);
            if (now == was && (now == "" ? !lost : !moved)) continue;
            string key = $"stream/{plan.Name}.ytyp|{plan.Name}";
            try { n += Furnish.Place(sessionDir, key, i + 1, now, 2, 1 + i, c.Props, backupDir).added; }
            catch (Exception ex)
            {
                if (ex is not UserError) Program.Log($"Einrichtung: {ex}");
                warnings.Add((floors > 1 ? $"Einrichtung in „{cells[i].X?.Name ?? cells[i].Name}“: " : "Einrichtung: ") + (ex is UserError ? ex.Message : "Das hat nicht geklappt. Bitte im MLO Studio unter „Einrichten“ noch einmal versuchen."));
                if (was != "") Furnish.Place(sessionDir, key, i + 1, "", 2, 1, c.Props, backupDir);      // die alte passt nicht mehr zum neuen Raum
            }
        }
        return n;
    }

    /// <summary>Wieder zumachen: Interior löschen, Karte ohne diese Öffnung neu schreiben.</summary>
    public static object Remove(Ctx c, string sessionDir, string name, string backupDir)
    {
        var plans = LoadPlans(sessionDir);
        var plan = plans.FirstOrDefault(p => p.Name == name) ?? throw new UserError($"„{name}“ wurde nicht gefunden.");
        plans.Remove(plan);
        var tmp = Textures.TempDir();
        try
        {
            var st = LoadState(sessionDir);
            var o = CutOutside(c, sessionDir, plans, st, tmp);
            WriteOutside(sessionDir, plans, o, st, backupDir, null, null);
            foreach (var f in new[] { ".ytyp", MloPack.MapSuffix + ".ymap", OwnMap.Suffix + ".ymap", "_shell.ydr", ".ybn", MloPack.ExtraSuffix + ".ybn", "_door.ydr", "_door2.ydr", "_stufen.ydr" }.Concat(Enumerable.Range(2, MaxFloors - 1).Select(k => $"_e{k}.ydr")).Concat(Enumerable.Range(1, MaxExtras).Select(k => $"_r{k}.ydr"))) Drop(sessionDir, name + f, backupDir);
            File.Delete(Path.Combine(Dir(sessionDir), name + ".plan.json"));
            return new { ok = true, warnings = o.Warnings.Distinct().ToList() };
        }
        finally { Textures.TryDelete(tmp); }
    }

    static void Put(string sessionDir, string name, byte[] data, string backupDir)
    {
        var f = Path.Combine(sessionDir, "stream", name);
        if (File.Exists(f)) { if (Hash(File.ReadAllBytes(f)) == Hash(data)) return; Session.Backup(f, backupDir); }
        File.WriteAllBytes(f, data);
    }

    static void Drop(string sessionDir, string name, string backupDir)
    {
        var f = Path.Combine(sessionDir, "stream", name);
        if (File.Exists(f)) { Session.Backup(f, backupDir); File.Delete(f); }
    }

    static void WriteOutside(string sessionDir, List<Plan> plans, Outside o, State st, string backupDir, Plan current, List<XElement> items)
    {
        var s = Path.Combine(sessionDir, "stream");
        // Zwischenzeitlich von Hand geänderte Dateien nicht stillschweigend ersetzen
        foreach (var (n, h) in st.Files)
        {
            var f = Path.Combine(s, n);
            if ((n.EndsWith(".ybn") || n.EndsWith(".ymap")) && File.Exists(f) && Hash(File.ReadAllBytes(f)) != h) o.Warnings.Add($"{n} war inzwischen geändert und wurde neu geschrieben. Die alte Fassung liegt in den Sicherungen.");
        }
        foreach (var n in st.Files.Keys.Where(n => !o.Files.ContainsKey(n)).ToList())
        {
            var kept = Path.Combine(Dir(sessionDir), "basis", n);
            if (File.Exists(kept)) Put(sessionDir, n, File.ReadAllBytes(kept), backupDir); else Drop(sessionDir, n, backupDir);
        }
        foreach (var (n, b) in o.Files) Put(sessionDir, n, b, backupDir);
        foreach (var p in plans)
        {
            var file = Path.Combine(s, p.Name + ".ytyp");
            if (!File.Exists(file)) continue;
            var list = o.Items[p].ToList();
            if (p == current) list.AddRange(items);
            else list.AddRange(OwnItems(File.ReadAllBytes(file), p.Name));
            foreach (var i in list) JenkIndex.Ensure((string)i.Element("name"));
            Put(sessionDir, p.Name + ".ytyp", WithArchetypes(File.ReadAllBytes(file), p.Name, list), backupDir);
        }
        var groups = OwnMap.LoadHides(sessionDir);
        foreach (var n in LoadPlans(sessionDir).Select(p => p.Name).Concat(o.Hides.Keys).Distinct().ToList()) if (o.Hides.TryGetValue(n, out var l) && l.Count > 0) groups[n] = l; else groups.Remove(n);
        OwnMap.SaveHides(sessionDir, groups);
        Directory.CreateDirectory(Dir(sessionDir));
        File.WriteAllText(Path.Combine(Dir(sessionDir), "stand.json"), JsonSerializer.Serialize(new State { Files = o.Files.ToDictionary(k => k.Key, k => Hash(k.Value)) }, Json));
    }

    /// <summary>Tür, Stufen und obere Etagen eines anderen Plans bleiben, wie sie sind.</summary>
    static IEnumerable<XElement> OwnItems(byte[] ytyp, string plan)
    {
        var own = new[] { "_door", "_door2", "_stufen" }.Concat(Enumerable.Range(2, MaxFloors - 1).Select(k => $"_e{k}")).Concat(Enumerable.Range(1, MaxExtras).Select(k => $"_r{k}")).Select(x => plan + x).ToHashSet();
        foreach (var n in own) JenkIndex.Ensure(n);
        var y = new YtypFile(); y.Load(ytyp);
        return XDocument.Parse(MetaXml.GetXml(y, out _)).Root.Element("archetypes").Elements("Item").Where(i => own.Contains((string)i.Element("name") ?? "")).ToList();
    }

    static void Check(Ctx c, Plan p)
    {
        var r = p.Room;
        SizeToGtaDoor(c, p.Door, p.DoorType);
        if (p.Door.W < 0.5f || p.Door.W > 4 || p.Door.H < 1.5f || p.Door.H > 4) throw new UserError("Die Tür ist zu klein oder zu groß.");
        if (r.Height < 1.8f || r.Back - r.Front < 0.8f || r.Left + r.Right < 0.8f) throw new UserError("Der Raum ist zu klein.");
        if (p.Door.H > r.Height) throw new UserError($"Die Tür ({p.Door.H:0.00} m) ist höher als der Raum ({r.Height:0.00} m).");
        r.Left = Math.Max(r.Left, p.Door.W / 2 + 0.02f); r.Right = Math.Max(r.Right, p.Door.W / 2 + 0.02f); r.Front = Math.Max(r.Front, 0.03f);
        CheckFloors(p);
        CheckRooms(c, p);
    }

    static (string name, Vector3 min, Vector3 size)? GtaDoor(Ctx c, string type)
    {
        if (string.IsNullOrEmpty(type) || type is "original" or "keine") return null;
        var cat = Props.Load(c.Props);
        if (cat == null || !cat.Archetypes.TryGetValue(type, out var a) || a.BbMin == null) throw new UserError($"Die Tür „{type}“ gibt es in GTA nicht.");
        return (type.ToLowerInvariant(), new Vector3(a.BbMin), new Vector3(a.BbMax) - new Vector3(a.BbMin));
    }

    /// <summary>Ein Türflügel aus GTA: Modell, Größe, Anschlag (-1 = links, 1 = rechts, von außen gesehen) und ob das Modell dafür umgedreht wird.</summary>
    record Leaf(string Name, Vector3 Min, Vector3 Size, int Side, bool Turn);

    static readonly (Regex from, string to)[] Partner =
    {
        (new(@"left"), "right"), (new(@"right"), "left"), (new(@"_l(?=\d*$|_)"), "_r"), (new(@"_r(?=\d*$|_)"), "_l"), (new(@"l$"), "r"), (new(@"r$"), "l"),
    };

    /// <summary>Gegenstück einer GTA-Tür für den zweiten Flügel („…_l“ ↔ „…_r“) in gleicher Größe; null, wenn es keins gibt.</summary>
    internal static string PartnerOf(Props.Catalog cat, string name)
    {
        if (!cat.Archetypes.TryGetValue(name, out var a) || a.BbMin == null) return null;
        foreach (var (from, to) in Partner)
        {
            var other = from.Replace(name, to, 1);
            if (other == name || !cat.Files.ContainsKey(other + ".ydr") || !cat.Archetypes.TryGetValue(other, out var b) || b.BbMin == null) continue;
            if (Math.Abs(b.BbMax[0] - b.BbMin[0] - a.BbMax[0] + a.BbMin[0]) < 0.12f && Math.Abs(b.BbMax[2] - b.BbMin[2] - a.BbMax[2] + a.BbMin[2]) < 0.1f) return other;
        }
        return null;
    }

    /// <summary>
    /// Flügel für eine GTA-Tür. Bei einer Doppeltür wird das passende Gegenstück genommen („…_l“ und „…_r“); gibt es keins, zweimal dasselbe Modell.
    /// Je nach Modell sitzt das Scharnier links oder rechts vom Türblatt – danach richtet sich, ob es umgedreht werden muss.
    /// </summary>
    static List<Leaf> GtaLeaves(Ctx c, string type, bool two, bool hingeRight)
    {
        if (GtaDoor(c, type) is not { } a) return new();
        int Own((string name, Vector3 min, Vector3 size) g) => g.min.X + g.size.X / 2 is var mid && mid < -0.15f ? 1 : -1;
        Leaf Place((string name, Vector3 min, Vector3 size) g, int side) => new(g.name, g.min, g.size, side, Own(g) != side);
        if (!two) return new() { Place(a, hingeRight ? 1 : -1) };
        var b = PartnerOf(Props.Load(c.Props), a.name) is { } other ? GtaDoor(c, other).Value : a;
        if (Own(a) == 1 && Own(b) == -1) (a, b) = (b, a);
        return new() { Place(a, -1), Place(b, 1) };
    }

    /// <summary>Öffnung so groß machen, wie die gewählte GTA-Tür (oder das Türpaar) es braucht.</summary>
    static void SizeToGtaDoor(Ctx c, Opening door, string type)
    {
        var l = GtaLeaves(c, type, door.Double, false);
        if (l.Count == 0) return;
        door.W = MathF.Round(l.Sum(x => x.Size.X) + (l.Count > 1 ? 0.03f : 0.02f), 3); door.H = MathF.Round(l.Max(x => x.Size.Z) + 0.01f, 3);
    }

    /// <summary>Lage des Interiors in der Welt: Mitte des Fußbodens, y nach innen.</summary>
    static Matrix Origin(Plan p) => Matrix.Translation((p.Room.Right - p.Room.Left) / 2, (p.Room.Front + p.Room.Back) / 2, 0) * Frame(p.Door.P, p.Door.D);
}
