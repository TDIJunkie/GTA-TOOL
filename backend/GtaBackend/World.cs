using System.Text.Json;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// GTA-Welt rund um eine Position laden (zum genauen Platzieren von Interiors):
///  – Index aller YMAPs mit HD-Objekten (Bereich je YMAP), einmalig gebaut und als JSON gespeichert
///  – Umgebung: HD-Objekte (Gelände, Gebäude, Straßen, Props) im Umkreis mit Position, Ausrichtung, Größe
///  – Modelle als GLB mit kleinen Texturen (Cache)
/// </summary>
public static class World
{
    public class YmapRef
    {
        public string A { get; set; }      // Archiv (relativ zum GTA-Ordner)
        public string P { get; set; }      // Pfad im Archiv
        public float[] Min { get; set; }   // Bereich der HD-Objekte (x, y)
        public float[] Max { get; set; }
    }

    /// <summary>Kollisionsdatei der Karte mit ihrem Bereich in der Welt.</summary>
    public class ColRef
    {
        public string A { get; set; }
        public string P { get; set; }
        public float[] Min { get; set; }
        public float[] Max { get; set; }
    }

    /// <summary>Häuser, Wohnwagen, Container … auf der Karte, aus denen sich ein begehbares Interior machen lässt.</summary>
    public class Spot
    {
        public string N { get; set; }      // Archetyp
        public string K { get; set; }      // Art: haus | wohnwagen | container | huette
        public float[] P { get; set; }     // Mitte (x, y, z)
    }

    /// <summary>Eigenes GTA-Interior: Platz in der Welt und Größe aller Räume zusammen.</summary>
    public class Interior
    {
        public string N { get; set; }
        public float[] P { get; set; }
        public float[] R { get; set; }     // Drehung (x, y, z, w)
        public float[] Min { get; set; }
        public float[] Max { get; set; }
    }

    public class WorldIndex
    {
        public List<YmapRef> Maps { get; set; } = new();
        public List<ColRef> Cols { get; set; } = new();
        public List<Spot> Spots { get; set; } = new();
        public List<Interior> Interiors { get; set; } = new();
        public string Houses { get; set; }      // Stand der Häuserliste, mit der die Fundstellen gesucht wurden
    }

    static WorldIndex index;

    static RpfFile Archive(string path) => Props.Archive(path);
    static IEnumerable<(RpfFile owner, RpfFileEntry fe)> Walk(RpfFile f) => Props.Walk(f);

    static void RequireGta(string gtaPath)
    {
        if (string.IsNullOrEmpty(gtaPath) || !File.Exists(Path.Combine(gtaPath, "GTA5.exe")))
            throw new UserError("Für die 3D-Umgebung wird der GTA-V-Ordner gebraucht (Einstellungen).");
        if (!Keys.Loaded) throw new UserError("Die GTA-Schlüssel sind nicht geladen.");
    }

    internal static bool IsHd(CEntityDef d) => d.lodLevel == rage__eLodType.LODTYPES_DEPTH_HD || d.lodLevel == rage__eLodType.LODTYPES_DEPTH_ORPHANHD;

    public static object Status(string cacheFile)
    {
        var i = LoadIndex(cacheFile);
        return new { built = i != null, ymaps = i?.Maps.Count ?? 0 };
    }

    internal static WorldIndex LoadIndex(string cacheFile)
    {
        if (index != null) return index;
        if (!File.Exists(cacheFile)) return null;
        try { index = JsonSerializer.Deserialize<WorldIndex>(File.ReadAllText(cacheFile)); } catch { index = null; }
        // Neue Häuserliste (Update des Tools) → Karte einmal neu einlesen
        if (index != null && index.Houses != WalkIn.HouseVersion) index = null;
        return index;
    }

    static (WorldIndex of, HashSet<string> names) mapNames;

    internal static bool HasMap(string cacheFile, string file)
    {
        var i = LoadIndex(cacheFile);
        if (i == null) return false;
        if (mapNames.of != i) mapNames = (i, i.Maps.Select(m => m.P[(m.P.LastIndexOf('/') + 1)..]).ToHashSet(StringComparer.OrdinalIgnoreCase));
        return mapNames.names.Contains(file);
    }

    /// <summary>Index aller YMAPs mit HD-Objekten. Spätere Archive (DLCs, update.rpf) ersetzen gleichnamige frühere.</summary>
    public static object BuildIndex(string gtaPath, string cacheFile, string propsCache)
    {
        RequireGta(gtaPath);
        var catalog = Props.Load(propsCache);
        var archives = Props.GameArchives(gtaPath);
        var byName = new Dictionary<string, YmapRef>(StringComparer.OrdinalIgnoreCase);
        var spots = new Dictionary<string, List<Spot>>(StringComparer.OrdinalIgnoreCase);   // je YMAP
        var cols = new Dictionary<uint, ColRef>();
        var areas = new Dictionary<uint, (Vector3 min, Vector3 max)>();
        var mlos = new Dictionary<string, List<(uint hash, Interior i)>>(StringComparer.OrdinalIgnoreCase);        // je YMAP
        var rooms = new Dictionary<uint, (Vector3 min, Vector3 max)>();
        int ai = 0;
        foreach (var a in archives)
        {
            ai++;
            Program.Progress($"GTA-Welt wird eingelesen ({ai}/{archives.Count}) …", (int)(95.0 * ai / archives.Count));
            RpfFile rpf;
            try { rpf = Archive(a); } catch (Exception ex) { Program.Log($"Welt {a}: {ex.Message}"); continue; }
            foreach (var (owner, fe) in Walk(rpf))
            {
                if (fe.Name.EndsWith(".ybn", StringComparison.OrdinalIgnoreCase))
                {
                    cols[JenkHash.GenHash(Path.GetFileNameWithoutExtension(fe.Name).ToLowerInvariant())] = new ColRef { A = Path.GetRelativePath(gtaPath, a), P = fe.Path.Replace('\\', '/') };
                    continue;
                }
                if (fe.Name.EndsWith("_cache_y.dat", StringComparison.OrdinalIgnoreCase))
                {
                    // Bereiche aller Kollisionsdateien – GTA führt sie in dieser Liste selbst
                    try { var c = new CacheDatFile(); c.Load(owner.ExtractFile(fe), fe); foreach (var b in c.AllBoundsStoreItems ?? Array.Empty<BoundsStoreItem>()) areas[b.Name.Hash] = (b.Min, b.Max); }
                    catch (Exception ex) { Program.Log($"Welt {fe.Name}: {ex.Message}"); }
                    continue;
                }
                if (fe.Name.EndsWith(".ytyp", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var yt = new YtypFile(); yt.Load(owner.ExtractFile(fe), fe);
                        foreach (var m in (yt.AllArchetypes ?? Array.Empty<Archetype>()).OfType<MloArchetype>())
                        {
                            var inner = (m.rooms ?? Array.Empty<MCMloRoomDef>()).Skip(1).Select(r => r._Data).Where(r => r.bbMax.X > r.bbMin.X).ToList();   // Raum 0 = draußen
                            if (inner.Count > 0) rooms[m.Hash.Hash] = (inner.Select(r => r.bbMin).Aggregate(Vector3.Min), inner.Select(r => r.bbMax).Aggregate(Vector3.Max));
                        }
                    }
                    catch { /* kaputte Datei überspringen */ }
                    continue;
                }
                if (!fe.Name.EndsWith(".ymap", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var data = owner.ExtractFile(fe);
                    if (data == null) continue;
                    var ym = new YmapFile();
                    ym.Load(data, fe);
                    float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                    int n = 0;
                    var here = new List<Spot>();
                    var inside = new List<(uint, Interior)>();
                    foreach (var e in ym.AllEntities ?? Array.Empty<YmapEntityDef>())
                    {
                        if (e.IsMlo) inside.Add((e._CEntityDef.archetypeName.Hash, new Interior { N = RoomName(fe.Name), P = new[] { e.Position.X, e.Position.Y, e.Position.Z }, R = new[] { e.Orientation.X, e.Orientation.Y, e.Orientation.Z, e.Orientation.W } }));
                        if (e.IsMlo || !IsHd(e._CEntityDef)) continue;
                        var p = e.Position;
                        minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
                        n++;
                        if (catalog != null && WalkIn.SpotOf(catalog, e) is { } spot) here.Add(spot);
                    }
                    var key = fe.Name.ToLowerInvariant();
                    spots[key] = here;
                    mlos[key] = inside;
                    if (n == 0) { byName.Remove(key); continue; }
                    byName[key] = new YmapRef { A = Path.GetRelativePath(gtaPath, a), P = fe.Path.Replace('\\', '/'), Min = new[] { minX, minY }, Max = new[] { maxX, maxY } };
                }
                catch { /* kaputte/verschlüsselte YMAP überspringen */ }
            }
        }
        foreach (var (h, c) in cols) if (areas.TryGetValue(h, out var r)) { c.Min = new[] { r.min.X, r.min.Y, r.min.Z }; c.Max = new[] { r.max.X, r.max.Y, r.max.Z }; }
        index = new WorldIndex
        {
            Houses = WalkIn.HouseVersion,
            Interiors = mlos.Values.SelectMany(l => l).Where(m => rooms.ContainsKey(m.hash)).Select(m =>
            {
                var (min, max) = rooms[m.hash];
                m.i.Min = new[] { min.X, min.Y, min.Z }; m.i.Max = new[] { max.X, max.Y, max.Z };
                return m.i;
            }).ToList(),
            Maps = byName.Values.ToList(), Cols = cols.Values.Where(c => c.Min != null).ToList(),
            Spots = spots.Values.SelectMany(l => l).GroupBy(p => (MathF.Round(p.P[0] / 2), MathF.Round(p.P[1] / 2), MathF.Round(p.P[2] / 2))).Select(g => g.First()).ToList(),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        File.WriteAllText(cacheFile, JsonSerializer.Serialize(index));
        Program.Progress("Fertig.", 100);
        return new { ymaps = index.Maps.Count, cols = index.Cols.Count, noArea = cols.Count - index.Cols.Count, spots = index.Spots.Count };
    }

    /// <summary>Datei aus einem Spiel-Archiv: entpackter Inhalt und Eintrag.</summary>
    internal static (byte[] data, RpfFileEntry fe) ReadEntry(string gtaPath, string archive, string path)
    {
        var hit = Props.Find(Path.Combine(gtaPath, archive), path);
        return hit.fe == null ? (null, null) : (hit.owner.ExtractFile(hit.fe), hit.fe);
    }

    static readonly Dictionary<string, YmapFile> Recent = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>YMAP des Spiels (nur zum Lesen). Zuletzt benutzte bleiben im Speicher.</summary>
    static YmapFile LoadYmap(string gtaPath, YmapRef r)
    {
        var key = r.A + "|" + r.P;
        if (Recent.TryGetValue(key, out var have)) return have;
        if (Recent.Count >= 150) Recent.Clear();
        return Recent[key] = ReadYmap(gtaPath, r);
    }

    static YmapFile ReadYmap(string gtaPath, YmapRef r)
    {
        var (data, fe) = ReadEntry(gtaPath, r.A, r.P);
        if (data == null) return null;
        var ym = new YmapFile();
        ym.Load(data, fe);
        return ym;
    }

    /// <summary>YMAPs mit HD-Objekten im Rechteck (mit Rand, weil nur die Mittelpunkte im Index stehen).</summary>
    internal static IEnumerable<(YmapRef r, YmapFile ym)> MapsAt(string gtaPath, string cacheFile, float x, float y, float margin)
    {
        var idx = LoadIndex(cacheFile) ?? throw new UserError("Die GTA-Welt wurde noch nicht eingelesen.");
        foreach (var r in idx.Maps.Where(r => r.Max[0] >= x - margin && r.Min[0] <= x + margin && r.Max[1] >= y - margin && r.Min[1] <= y + margin))
        {
            YmapFile ym = null;
            try { ym = LoadYmap(gtaPath, r); } catch { }
            if (ym != null) yield return (r, ym);
        }
    }

    // Im Interior selbst steht nur eine Prüfsumme, der lesbare Name steckt im Dateinamen: „ss1_11_interior_v_rockclub_milo_.ymap“ → „v_rockclub“
    static string RoomName(string file) => System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(file).ToLowerInvariant(), @"^.*interior_(placement_)?|^\d+_|_milo_*\d*$", "");

    internal static IEnumerable<Interior> InteriorsAt(string cacheFile, Vector3 at, float radius) =>
        (LoadIndex(cacheFile)?.Interiors ?? new()).Where(i => (new Vector3(i.P) - at).Length() < radius);

    /// <summary>HD-Objekte im Umkreis (Weltkoordinaten, tatsächliche Ausrichtung).</summary>
    public static object Area(string gtaPath, string cacheFile, string propsCache, float x, float y, float radius, int max)
    {
        RequireGta(gtaPath);
        var idx = LoadIndex(cacheFile) ?? throw new UserError("Die GTA-Welt wurde noch nicht eingelesen.");
        Props.Load(propsCache);
        radius = Math.Clamp(radius, 20, 400);
        var hits = idx.Maps.Where(r => r.Max[0] >= x - radius - 150 && r.Min[0] <= x + radius + 150 && r.Max[1] >= y - radius - 150 && r.Min[1] <= y + radius + 150).ToList();
        var ents = new List<(float dist, object o, string name)>();
        var seen = new HashSet<string>();
        int i = 0;
        foreach (var r in hits)
        {
            i++;
            Program.Progress($"Umgebung wird geladen ({i}/{hits.Count}) …", (int)(80.0 * i / Math.Max(1, hits.Count)));
            YmapFile ym;
            try { ym = LoadYmap(gtaPath, r); } catch { continue; }
            if (ym == null) continue;
            foreach (var e in ym.AllEntities ?? Array.Empty<YmapEntityDef>())
            {
                if (e.IsMlo || !IsHd(e._CEntityDef)) continue;
                var p = e.Position;
                float d = MathF.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
                if (d > radius + 60) continue;   // große Objekte (Gelände) etwas weiter
                var h = e._CEntityDef.archetypeName.Hash;
                var name = Props.NameOf(h) ?? JenkIndex.TryGetString(h);
                if (string.IsNullOrEmpty(name)) continue;
                if (!seen.Add($"{h}|{MathF.Round(p.X, 1)}|{MathF.Round(p.Y, 1)}|{MathF.Round(p.Z, 1)}")) continue; // gleiche Stelle aus mehreren YMAPs
                var q = e.Orientation;
                ents.Add((d, new
                {
                    id = $"w{ents.Count}", name = name.ToLowerInvariant(),
                    position = new[] { p.X, p.Y, p.Z }, rotation = new[] { q.X, q.Y, q.Z, q.W },
                    scale = new[] { e._CEntityDef.scaleXY, e._CEntityDef.scaleZ },
                }, name.ToLowerInvariant()));
            }
        }
        var list = ents.OrderBy(t => t.dist).Take(Math.Clamp(max, 50, 4000)).ToList();
        return new
        {
            entities = list.Select(t => t.o).ToList(),
            archetypes = list.Select(t => t.name).Distinct().ToList(),
            ymaps = hits.Count,
            total = ents.Count,
        };
    }

    /// <summary>GLB eines GTA-Objekts für die Umgebungsansicht (kleine Texturen; Modell-Pakete .ydd werden übersprungen).</summary>
    public static object ArchGlb(string gtaPath, string propsCache, string propsDir, string name, string outFile)
    {
        if (File.Exists(outFile)) return new { file = outFile, cached = true };
        var (model, ytds) = Props.Extract(gtaPath, propsCache, name, Path.Combine(propsDir, Session.SafeName(name)));
        if (model == null || model.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase)) throw new UserError($"{name}: kein einzelnes Modell.");
        var old = Model3D.TextureLimit;
        Model3D.TextureLimit = 128;
        try { return Model3D.Export(model, ytds, outFile); }
        finally { Model3D.TextureLimit = old; }
    }
}
