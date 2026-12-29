using System.Text.Json;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Karten-Editor für draußen: Objekte frei auf der GTA-Karte aufstellen und Original-Objekte ausblenden.
/// Geöffnete eigene Karten (.ymap) werden Objekt für Objekt geändert, alles andere darin bleibt. Karten von GTA selbst,
/// Karten mit LOD-Baum und Karten mit Interior bleiben unverändert dabei. Neue Objekte kommen in eigene Karten.
/// </summary>
public static class MapEdit
{
    const string Group = "karte";
    /// <summary>Vom Karten-Editor angelegte Karte (auch aus einem früheren Export)?</summary>
    public static bool IsMap(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, @"_karte(_\d+)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    const uint Full = 1, Fixed = 32;            // volle Drehung (sonst zählt nur die Richtung) · steht fest
    const float Near = 400;                      // so nah an einer vorhandenen Karte kommt ein neues Objekt mit hinein
    static readonly string[] PropFiles = { ".ydr", ".ydd", ".yft", ".ytd", ".ytyp", ".ybn", ".ycd" };

    public class Obj
    {
        public string Name { get; set; }
        public float[] Pos { get; set; }
        public float[] Rot { get; set; }         // Lage in der Welt (x, y, z, w)
        public float[] Scale { get; set; }       // Breite/Tiefe, Höhe
        public bool Fix { get; set; }
        public float Lod { get; set; }           // 0 = automatisch
        public string Src { get; set; }          // geöffnete Karte, aus der es stammt
        public int Index { get; set; }
    }
    public class HideIn { public string Name { get; set; } public uint Model { get; set; } public float[] Pos { get; set; } public float R { get; set; } = 2; }
    public class State { public List<Obj> Objects { get; set; } = new(); public List<HideIn> Hides { get; set; } = new(); }

    static string Stream(string s) => Path.Combine(s, "stream");
    static string Kept(string s) => Path.Combine(s, "karte");                    // geöffnete Karten, wie sie waren
    static string MadeFile(string s) => Path.Combine(s, "karte-neu.json");       // beim letzten Export angelegte Karten
    static uint Hash(string name) => name.StartsWith("0x") && uint.TryParse(name.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var h) ? h : JenkHash.GenHash(name.ToLowerInvariant());

    /// <summary>Eigene Modelle im Paket: Name → gehört zu einem Interior?</summary>
    /// <summary>ready: nur Objekte, deren Modell wirklich dabei ist (eine .ytyp nennt oft mehr)</summary>
    static Dictionary<uint, string> Own(string sessionDir, bool ready = false)
    {
        var res = new Dictionary<uint, string>();
        if (!Directory.Exists(Stream(sessionDir))) return res;
        var files = new HashSet<uint>();
        foreach (var f in Directory.GetFiles(Stream(sessionDir)).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ydr" or ".yft" or ".ydd" or ".ytyp"))
        {
            var n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
            JenkIndex.Ensure(n);
            if (!f.EndsWith(".ytyp", StringComparison.OrdinalIgnoreCase)) files.Add(JenkHash.GenHash(n));
        }
        foreach (var f in Directory.GetFiles(Stream(sessionDir), "*.ytyp"))
            try
            {
                foreach (var a in Mlo.LoadYtyp(f).AllArchetypes ?? Array.Empty<Archetype>())
                {
                    if (a is MloArchetype) continue;
                    var h = a._BaseArchetypeDef.name.Hash;
                    if (ready && !files.Contains(h) && !files.Contains(a._BaseArchetypeDef.drawableDictionary.Hash)) continue;
                    res[h] = (JenkIndex.TryGetString(h) is { Length: > 0 } s ? s : $"0x{h:X8}").ToLowerInvariant();
                }
            }
            catch (Exception ex) { Program.Log($"Karte: {Path.GetFileName(f)}: {ex.Message}"); }
        return res;
    }

    static string NameOf(uint h, Dictionary<uint, string> own) => (own.TryGetValue(h, out var n) ? n : Props.NameOf(h) ?? (JenkIndex.TryGetString(h) is { Length: > 0 } s ? s : $"0x{h:X8}")).ToLowerInvariant();

    static string Why(YmapFile ym, string file, MapCheck.Game game)
    {
        if (MapCheck.IsOriginalName(game, file) == true) return "heißt wie eine Original-Karte von GTA";
        var all = ym.AllEntities ?? Array.Empty<YmapEntityDef>();
        if (all.Any(e => e.IsMlo)) return "enthält ein Interior (dafür gibt es das Interior Studio)";
        if (all.Any(e => e._CEntityDef.lodLevel != rage__eLodType.LODTYPES_DEPTH_ORPHANHD || e._CEntityDef.parentIndex >= 0 || e._CEntityDef.numChildren > 0)) return "ist mit Fernsicht-Modellen (LOD-Baum) verknüpft";
        if (all.Length == 0) return "enthält keine Objekte";
        return null;
    }

    // ------------------------------------------------------------------ Öffnen

    /// <summary>Nach session.open: Objekte aller eigenen Karten und ausgeblendete Original-Objekte einlesen.</summary>
    public static object Import(string sessionDir, MapCheck.Game game)
    {
        var warnings = new List<string>(); var maps = new List<object>(); var objects = new List<object>();
        Props.Load(game.Props);
        var own = Own(sessionDir);
        Directory.CreateDirectory(Kept(sessionDir));
        foreach (var f in Directory.Exists(Stream(sessionDir)) ? Directory.GetFiles(Stream(sessionDir), "*.ymap").OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray() : Array.Empty<string>())
        {
            var name = Path.GetFileName(f); YmapFile ym;
            try { ym = Mlo.LoadYmap(f); } catch (Exception ex) { warnings.Add($"{name} ist nicht lesbar und bleibt unverändert ({ex.Message})."); continue; }
            var why = Why(ym, f, game);
            maps.Add(new { file = name, count = ym.AllEntities?.Length ?? 0, edit = why == null, why });
            if (why != null) continue;
            File.Copy(f, Path.Combine(Kept(sessionDir), name), true);
            int i = 0;
            foreach (var e in ym.AllEntities)
            {
                var q = e.Orientation; var d = e._CEntityDef;
                objects.Add(new
                {
                    name = NameOf(d.archetypeName.Hash, own), pos = new[] { e.Position.X, e.Position.Y, e.Position.Z }, rot = new[] { q.X, q.Y, q.Z, q.W },
                    scale = new[] { d.scaleXY, d.scaleZ }, fix = (d.flags & Fixed) != 0, lod = Math.Max(0, d.lodDist), src = name, index = i++,
                });
            }
        }
        return new { maps, objects, hides = TakeHides(sessionDir), own = Own(sessionDir, true).Values.OrderBy(x => x).ToList(), warnings };
    }

    /// <summary>Ausgeblendete Objekte aus einem früheren Export übernehmen. Die Kopie des alten Skripts in der Sitzung wird geleert, sonst wären sie doppelt drin.</summary>
    static List<object> TakeHides(string sessionDir)
    {
        var list = new List<OwnMap.Hide>(); var opened = Path.Combine(sessionDir, "original");
        if (Directory.Exists(opened))
            foreach (var f in Directory.EnumerateFiles(opened, "*.lua", SearchOption.AllDirectories).Where(OwnMap.IsScript).ToList()) { list.AddRange(OwnMap.ReadScript(f)); OwnMap.Empty(f); }
        return list.GroupBy(h => h.Key).Select(g => g.First())
            .Select(h => (object)new { name = (h.Name ?? NameOf(h.Model, new())).ToLowerInvariant(), model = h.Model, pos = new[] { h.X, h.Y, h.Z }, r = h.R }).ToList();
    }

    /// <summary>Eigene Modelle dazunehmen (Ordner, ZIP oder einzelne .ydr): Dateien kommen ins Paket, fehlende Definitionen werden angelegt.</summary>
    public static object AddProps(string sessionDir, List<string> paths)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "GTATool", "karte-" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            Session.Open(paths, tmp);
            var from = Stream(tmp);
            var models = Directory.Exists(from) ? Directory.GetFiles(from).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ydr" or ".yft" or ".ydd").ToList() : new();
            if (models.Count == 0) throw new UserError("Darin sind keine Modelle (.ydr).");
            var closed = models.Where(f => Session.IsEncrypted(tmp, "stream/" + Path.GetFileName(f))).ToList();
            if (closed.Count > 0) throw new UserError($"{Path.GetFileName(closed[0])} ist verschlüsselt und kann nicht übernommen werden.");
            PropPack.EnsureArchetypes(tmp, "karte_" + Path.GetFileNameWithoutExtension(models[0]).ToLowerInvariant(), "");
            var have = Own(sessionDir, true); var add = Own(tmp, true);
            Directory.CreateDirectory(Stream(sessionDir));
            var twice = new List<string>();
            foreach (var f in Directory.GetFiles(from).Where(f => PropFiles.Contains(Path.GetExtension(f).ToLowerInvariant())))
            {
                var t = Path.Combine(Stream(sessionDir), Path.GetFileName(f).ToLowerInvariant());
                if (File.Exists(t)) { if (!File.ReadAllBytes(t).AsSpan().SequenceEqual(File.ReadAllBytes(f))) twice.Add(Path.GetFileName(f)); continue; }
                File.Copy(f, t);
            }
            var fresh = add.Where(x => !have.ContainsKey(x.Key)).Select(x => x.Value).OrderBy(x => x).ToList();
            var warnings = twice.Count == 0 ? new List<string>() : new() { $"Schon im Paket und nicht ersetzt: {string.Join(", ", twice.Take(5))}{(twice.Count > 5 ? " …" : "")}" };
            return new { added = fresh, own = Own(sessionDir, true).Values.OrderBy(x => x).ToList(), warnings };
        }
        finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { /* egal */ } }
    }

    // ------------------------------------------------------------------ Schreiben

    static float AutoLod(uint model, Func<uint, OwnMap.Size> size, float scale)
    {
        var s = size(model); var r = s == null ? 5 : (s.Max - s.Min).Length() / 2 * scale;
        return MathF.Round(Math.Clamp(60 + 30 * r, 80, 600) / 10) * 10;
    }

    static void Put(ref CEntityDef d, Obj o, Func<uint, OwnMap.Size> size)
    {
        var q = new Quaternion(o.Rot[0], o.Rot[1], o.Rot[2], o.Rot[3]);
        q = q.LengthSquared() < 1e-6f ? Quaternion.Identity : Quaternion.Normalize(q);
        d.position = new Vector3(o.Pos[0], o.Pos[1], o.Pos[2]);
        d.rotation = new Vector4(-q.X, -q.Y, -q.Z, q.W);                          // steht in der Karte umgekehrt
        d.scaleXY = o.Scale is { Length: 2 } ? o.Scale[0] : 1; d.scaleZ = o.Scale is { Length: 2 } ? o.Scale[1] : 1;
        d.lodDist = o.Lod > 0 ? o.Lod : AutoLod(d.archetypeName.Hash, size, Math.Max(d.scaleXY, d.scaleZ));
        d.flags = (d.flags & ~(Full | Fixed)) | (Math.Abs(q.X) + Math.Abs(q.Y) > 1e-4f ? Full : 0) | (o.Fix ? Fixed : 0);
    }

    static bool Same(YmapEntityDef e, Obj o)
    {
        var d = e._CEntityDef; var q = e.Orientation;
        return (e.Position - new Vector3(o.Pos[0], o.Pos[1], o.Pos[2])).Length() < 1e-3f && Math.Abs(q.X * o.Rot[0] + q.Y * o.Rot[1] + q.Z * o.Rot[2] + q.W * o.Rot[3]) > 1 - 1e-6f
            && (o.Scale == null || Math.Abs(d.scaleXY - o.Scale[0]) + Math.Abs(d.scaleZ - o.Scale[1]) < 1e-4f) && o.Fix == ((d.flags & Fixed) != 0) && Math.Abs(Math.Max(0, d.lodDist) - o.Lod) < 0.01f;
    }

    /// <summary>Karten der Sitzung für den Export neu schreiben. Ergebnis: Zahl der eigenen Karten.</summary>
    static int Write(string sessionDir, State st, string mapName, MapCheck.Game game)
    {
        var bad = st.Objects.FirstOrDefault(o => string.IsNullOrEmpty(o.Name) || o.Pos is not { Length: 3 } || o.Rot is not { Length: 4 } || o.Pos.Concat(o.Rot).Any(v => !float.IsFinite(v)));
        if (bad != null) throw new UserError($"Die Position von „{bad.Name}“ ist ungültig.");
        Props.Load(game.Props);
        var stream = Stream(sessionDir); Directory.CreateDirectory(stream);
        if (File.Exists(MadeFile(sessionDir)))
            foreach (var n in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(MadeFile(sessionDir))) ?? new()) File.Delete(Path.Combine(stream, Path.GetFileName(n)));
        var size = OwnMap.Sizes(sessionDir); int maps = 0;
        var fresh = st.Objects.Where(o => string.IsNullOrEmpty(o.Src)).ToList();
        foreach (var file in Directory.Exists(Kept(sessionDir)) ? Directory.GetFiles(Kept(sessionDir), "*.ymap") : Array.Empty<string>())
        {
            var target = Path.Combine(stream, Path.GetFileName(file)); var ym = Mlo.LoadYmap(file); var all = ym.AllEntities.ToArray();
            var mine = st.Objects.Where(o => Path.GetFileName(file).Equals(o.Src, StringComparison.OrdinalIgnoreCase)).GroupBy(o => o.Index).ToDictionary(g => g.Key, g => g.First());
            var add = fresh.Where(o => all.Any(e => (e.Position - new Vector3(o.Pos[0], o.Pos[1], o.Pos[2])).Length() < Near)).ToList();
            foreach (var o in add) fresh.Remove(o);
            bool changed = add.Count > 0;
            for (int i = all.Length - 1; i >= 0; i--)
            {
                if (!mine.TryGetValue(i, out var o)) { ym.RemoveEntity(all[i]); changed = true; continue; }
                if (Same(all[i], o)) continue;
                var d = all[i]._CEntityDef; Put(ref d, o, size);
                all[i]._CEntityDef = d; all[i].SetPosition(d.position); all[i].SetOrientationRaw(new Quaternion(d.rotation)); all[i].SetScale(new Vector3(d.scaleXY, d.scaleXY, d.scaleZ)); all[i]._CEntityDef = d; changed = true;
            }
            foreach (var o in add) ym.AddEntity(new YmapEntityDef(ym, ym.AllEntities?.Length ?? 0, ref Def(o, size, ym.Name).D[0]));
            if (!changed) { File.Copy(file, target, true); maps++; continue; }
            if ((ym.AllEntities?.Length ?? 0) == 0 && !(ym.CarGenerators?.Length > 0) && !(ym.GrassInstanceBatches?.Length > 0)) { File.Delete(target); continue; }
            OwnMap.SetExtents(ym, size);
            File.WriteAllBytes(target, ym.Save()); maps++;
        }
        // Neue Objekte: weit auseinander liegende Stellen bekommen eigene Karten, damit das Spiel nur lädt, was in der Nähe ist
        var made = new List<string>();
        foreach (var part in Places(fresh))
        {
            string name; int n = 0;
            do { n++; name = mapName + (n == 1 ? "" : "_" + n); } while (File.Exists(Path.Combine(stream, name + ".ymap")) || MapCheck.IsOriginalName(game, name + ".ymap") == true);
            File.WriteAllBytes(Path.Combine(stream, name + ".ymap"), OwnMap.Build(name, part.Select(o => new OwnMap.Item { D = Def(o, size, name).D[0] }), size, 0));
            made.Add(name + ".ymap"); maps++;
        }
        File.WriteAllText(MadeFile(sessionDir), JsonSerializer.Serialize(made));
        var hides = OwnMap.LoadHides(sessionDir);
        hides[Group] = st.Hides.Where(h => h.Pos is { Length: 3 }).Select(h => new OwnMap.Hide { X = h.Pos[0], Y = h.Pos[1], Z = h.Pos[2], Name = h.Name, R = h.R > 0 ? h.R : 2, Model = h.Model != 0 ? h.Model : Hash(h.Name) }).ToList();
        OwnMap.SaveHides(sessionDir, hides);
        return maps;
    }

    class DefBox { public CEntityDef[] D = new CEntityDef[1]; }
    static DefBox Def(Obj o, Func<uint, OwnMap.Size> size, string map)
    {
        var b = new DefBox();
        var d = new CEntityDef
        {
            archetypeName = Hash(o.Name), flags = 1572864, parentIndex = -1, lodLevel = rage__eLodType.LODTYPES_DEPTH_ORPHANHD, priorityLevel = rage__ePriorityLevel.PRI_REQUIRED,
            ambientOcclusionMultiplier = 255, artificialAmbientOcclusion = 255,
        };
        Put(ref d, o, size);
        d.guid = JenkHash.GenHash(FormattableString.Invariant($"{map}|{d.archetypeName.Hash:x8}|{d.position.X:0.00}|{d.position.Y:0.00}|{d.position.Z:0.00}"));
        b.D[0] = d; return b;
    }

    static List<List<Obj>> Places(List<Obj> list)
    {
        var res = new List<List<Obj>>();
        foreach (var o in list.OrderBy(o => o.Pos[0]))
        {
            var at = res.FirstOrDefault(g => Math.Abs(g[0].Pos[0] - o.Pos[0]) < Near && Math.Abs(g[0].Pos[1] - o.Pos[1]) < Near);
            if (at != null) at.Add(o); else res.Add(new() { o });
        }
        return res;
    }

    public static object Export(string sessionDir, string outDir, string resourceName, string json, MapCheck.Game game)
    {
        var st = JsonSerializer.Deserialize<State>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new State();
        if (st.Objects.Count == 0 && st.Hides.Count == 0) throw new UserError("Es steht noch nichts auf der Karte.");
        var orig = Session.FindOriginal(sessionDir);
        var name = System.Text.RegularExpressions.Regex.Replace(ExportMerge.ResName(orig?.Name ?? resourceName).ToLowerInvariant(), "[^a-z0-9_]", "_").Trim('_');
        var maps = Write(sessionDir, st, (name.Length > 0 ? name : "eigene") + "_karte", game);
        var r = ExportMerge.Run(sessionDir, outDir, resourceName, game, (o, n) => Mlo.Export(sessionDir, o, n, "Karte"));
        var node = JsonSerializer.SerializeToNode(r, r.GetType(), Program.JsonOpts)!.AsObject();
        node["maps"] = maps; node["objects"] = st.Objects.Count; node["hides"] = st.Hides.Count;
        return node;
    }
}
