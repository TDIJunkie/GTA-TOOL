using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Original-Fahrzeuge direkt aus der GTA-Installation ins Vehicle Studio holen.
///  – Katalog: wo liegt welches Modell (samt Texturen und Tuningteilen), Anzeigenamen, Tuning-Kits (einmal einlesen, dann gemerkt)
///  – Load: in die Sitzung auspacken – als eigenes Fahrzeug (Addon) oder unter dem Original-Namen (ersetzt das GTA-Auto)
/// Texturen, die sich mehrere GTA-Fahrzeuge teilen, liegen nur zum Anzeigen in „geteilt“ und werden nie mit exportiert.
/// </summary>
public static class GtaVehicles
{
    public class Catalog
    {
        public int Version { get; set; }
        public string GtaPath { get; set; }
        public string Stamp { get; set; }
        public Dictionary<string, string[]> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);  // „sultan.yft“ → Archiv, Pfad
        public Dictionary<string, string> Labels { get; set; } = new(StringComparer.OrdinalIgnoreCase);   // Schlüssel → Text
        public Dictionary<string, string> Kits { get; set; } = new(StringComparer.OrdinalIgnoreCase);     // Kit-Name → XML
        public Dictionary<int, string> Sirens { get; set; } = new();                                      // Blinkmuster-Nummer → XML
    }

    const int Version = 2;
    public const string SharedDir = "geteilt";
    static Catalog cached;

    static Catalog Load(string cacheFile, string gtaPath)
    {
        if (cached != null && cached.GtaPath == gtaPath) return cached;
        if (!File.Exists(cacheFile)) return null;
        try
        {
            using var gz = new GZipStream(File.OpenRead(cacheFile), CompressionMode.Decompress);
            var c = JsonSerializer.Deserialize<Catalog>(gz, Program.JsonOpts);
            if (c == null || c.Version != Version || c.GtaPath != gtaPath) return null;
            c.Files = new(c.Files, StringComparer.OrdinalIgnoreCase);
            c.Labels = new(c.Labels, StringComparer.OrdinalIgnoreCase);
            c.Kits = new(c.Kits, StringComparer.OrdinalIgnoreCase);
            return cached = c;
        }
        catch { return null; }
    }

    static string Kid(XElement e, string name) => VehicleConvert.GetVal(e, name);

    // ------------------------------------------------------------------ Katalog

    static readonly Regex Patch = new(@"^patchday(\d+)", RegexOptions.IgnoreCase);

    /// <summary>Spiel-Archive in der Reihenfolge, in der GTA sie lädt (späteres gewinnt) – nach der „order“ in setup2.xml.</summary>
    static List<string> Ordered(string gtaPath)
    {
        int Order(string archive)
        {
            archive = Path.Combine(Path.GetDirectoryName(archive)!, "dlc.rpf");
            var name = Path.GetFileName(Path.GetDirectoryName(archive)) ?? "";
            try
            {
                var rpf = Props.Archive(archive);
                var fe = rpf.AllEntries?.OfType<RpfFileEntry>().FirstOrDefault(e => e.Name.Equals("setup2.xml", StringComparison.OrdinalIgnoreCase));
                if (fe != null && Regex.Match(Encoding.UTF8.GetString(rpf.ExtractFile(fe)), @"<order\s+value\s*=\s*""(-?\d+)""") is { Success: true } m) return int.Parse(m.Groups[1].Value);
            }
            catch (Exception ex) { Program.Log($"Fahrzeuge {name}: {ex.Message}"); }
            return Patch.Match(name) is { Success: true } p ? int.Parse(p.Groups[1].Value) : 0;
        }
        // Große DLCs bestehen aus mehreren Archiven (dlc.rpf, dlc1.rpf …)
        var all = Props.GameArchives(gtaPath).SelectMany(a => Path.GetFileName(a).Equals("dlc.rpf", StringComparison.OrdinalIgnoreCase)
            ? Directory.GetFiles(Path.GetDirectoryName(a)!, "dlc*.rpf").OrderBy(x => x.Length).ThenBy(x => x, StringComparer.OrdinalIgnoreCase) : (IEnumerable<string>)new[] { a }).ToList();
        bool Dlc(string a) => a.Contains("dlcpacks", StringComparison.OrdinalIgnoreCase);
        var dlc = all.Where(Dlc).Select(a => (a, o: Order(a))).OrderBy(x => x.o).ThenBy(x => Path.GetDirectoryName(x.a), StringComparer.OrdinalIgnoreCase).ThenBy(x => x.a.Length).Select(x => x.a);
        return all.Where(a => !Dlc(a) && Path.GetFileName(a).StartsWith("x64", StringComparison.OrdinalIgnoreCase)).Concat(dlc)
            .Concat(all.Where(a => !Dlc(a) && !Path.GetFileName(a).StartsWith("x64", StringComparison.OrdinalIgnoreCase))).ToList();
    }

    static Catalog Build(string gtaPath, string cacheFile, Vanilla.Index van)
    {
        Freemode.RequireGta(gtaPath);
        var c = new Catalog { Version = Version, GtaPath = gtaPath, Stamp = van.Stamp };
        // Gesuchte Namen: Modell, Texturdatei, gemeinsame Texturen
        var want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keys = new Dictionary<uint, string>();
        void Key(string k) { if (!string.IsNullOrWhiteSpace(k)) keys[JenkHash.GenHash(k.ToLowerInvariant())] = k; }
        foreach (var e in van.Vehicles.Values)
        {
            want.Add(e.Model);
            if (Kid(XElement.Parse(e.InitData), "txdName") is { } t) want.Add(t);
            foreach (var p in e.TxdParents) want.Add(p);
            Key(e.GameName); Key(e.Make);
        }
        foreach (var n in new[] { "vehshare", "vehshare_worn", "vehshare_truck", "vehshare_army" }) want.Add(n);
        var kits = new List<(RpfFile owner, RpfFileEntry fe)>();
        var texts = new List<(RpfFile owner, RpfFileEntry fe, bool de)>();
        var archives = Ordered(gtaPath);
        int i = 0;
        foreach (var a in archives)
        {
            Program.Progress($"GTA-Fahrzeuge werden gesucht ({++i}/{archives.Count}) …", (int)(80.0 * i / archives.Count));
            RpfFile rpf;
            try { rpf = Props.Archive(a); } catch (Exception ex) { Program.Log($"Fahrzeuge {a}: {ex.Message}"); continue; }
            var rel = Path.GetRelativePath(gtaPath, a);
            foreach (var (owner, fe) in Props.Walk(rpf))
            {
                var n = fe.Name.ToLowerInvariant();
                if (n.EndsWith(".yft") || n.EndsWith(".ytd"))
                {
                    var stem = n[..^4];
                    if (stem.EndsWith("_hi") || stem.EndsWith("+hi")) stem = stem[..^3];
                    if (!want.Contains(stem) && !fe.Path.Contains("_mods.rpf", StringComparison.OrdinalIgnoreCase)) continue;
                    if (n.EndsWith(".yft") && fe.Path.Contains("\\peds", StringComparison.OrdinalIgnoreCase)) continue;
                    c.Files[n] = new[] { rel, fe.Path.Replace('\\', '/') };
                    JenkIndex.Ensure(stem);
                }
                else if (n is "carcols.ymt" or "carcols.meta") kits.Add((owner, fe));
                else if (n.EndsWith(".gxt2"))
                {
                    var p = fe.Path.ToLowerInvariant();
                    if (p.Contains("american")) texts.Add((owner, fe, false));
                    else if (p.Contains("german")) texts.Add((owner, fe, true));
                }
            }
        }
        // Tuning-Kits
        i = 0;
        foreach (var e in van.Vehicles.Keys) for (int id = 0; id < 1000; id++) JenkIndex.Ensure($"{id}_{e}_modkit");
        foreach (var (owner, fe) in kits)
        {
            Program.Progress($"Tuningteile werden gelesen ({++i}/{kits.Count}) …", 80 + (int)(12.0 * i / kits.Count));
            try
            {
                var xml = MetaText(owner.ExtractFile(fe), fe);
                if (string.IsNullOrEmpty(xml) || !xml.Contains("<Kits") && !xml.Contains("<Sirens")) continue;
                var root = MetaData.ParseXml(xml).Root;
                foreach (var s in root?.Element("Sirens")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                    if (int.TryParse(s.Element("id")?.Attribute("value")?.Value, out var sid) && sid > 0) c.Sirens[sid] = s.ToString(SaveOptions.DisableFormatting);
                foreach (var k in root?.Element("Kits")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                {
                    var name = Kid(k, "kitName");
                    if (string.IsNullOrEmpty(name)) continue;
                    c.Kits[name] = k.ToString(SaveOptions.DisableFormatting);
                    foreach (var m in k.Descendants("modShopLabel")) Key(m.Value.Trim());
                }
            }
            catch (Exception ex) { Program.Log($"Kits {fe.Path}: {ex.Message}"); }
        }
        // Anzeigenamen: Deutsch vor Englisch (Eigennamen sind gleich)
        Program.Progress("Fahrzeugnamen werden gelesen …", 94);
        var de = new Dictionary<uint, string>(); var en = new Dictionary<uint, string>();
        foreach (var (owner, fe, isDe) in texts)
        {
            try
            {
                var g = new Gxt2File();
                g.Load(owner.ExtractFile(fe), fe);
                foreach (var e in g.TextEntries ?? Array.Empty<Gxt2Entry>()) if (keys.ContainsKey(e.Hash) && !string.IsNullOrWhiteSpace(e.Text)) (isDe ? de : en)[e.Hash] = e.Text;
            }
            catch (Exception ex) { Program.Log($"Namen {fe.Path}: {ex.Message}"); }
        }
        foreach (var (h, k) in keys) if (de.TryGetValue(h, out var t) || en.TryGetValue(h, out t)) c.Labels[k] = t;
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        using (var gz = new GZipStream(File.Create(cacheFile), CompressionLevel.Fastest)) JsonSerializer.Serialize(gz, c, Program.JsonOpts);
        Program.Progress("Fertig.", 100);
        return cached = c;
    }

    /// <summary>Blinkmuster aus GTA. Ohne build: nur, wenn der Katalog schon eingelesen ist.</summary>
    internal static Dictionary<int, string> Sirens(string gtaPath, string cacheFile, string vanillaCache, bool build)
    {
        if (string.IsNullOrEmpty(gtaPath) || string.IsNullOrEmpty(cacheFile)) return new();
        return Ensure(gtaPath, cacheFile, vanillaCache, build).c?.Sirens ?? new();
    }

    static (Vanilla.Index van, Catalog c) Ensure(string gtaPath, string cacheFile, string vanillaCache, bool build)
    {
        var van = Vanilla.Load(vanillaCache, gtaPath);
        var c = van == null ? null : Load(cacheFile, gtaPath);
        if (van != null && c != null && !Vanilla.Outdated(van, gtaPath) && c.Stamp == van.Stamp) return (van, c);
        if (!build) return (null, null);
        if (van == null || Vanilla.Outdated(van, gtaPath)) { Vanilla.Build(gtaPath, vanillaCache); van = Vanilla.Load(vanillaCache, gtaPath); }
        return (van, Build(gtaPath, cacheFile, van));
    }

    internal static string MetaText(byte[] data, RpfFileEntry fe)
    {
        if (data == null || data.Length < 16) return null;
        if (data[0] == 'P' && data[1] == 'S' && data[2] == 'I' && data[3] == 'N') { var y = new YmtFile(); y.Load(data, fe); return MetaXml.GetXml(y, out _); }
        if (data[0] == 'R' && data[1] == 'B' && data[2] == 'F') { var r = new RbfFile(); r.Load(data); return RbfXml.GetXml(r); }
        return Encoding.UTF8.GetString(data);
    }

    static readonly Dictionary<string, string> Classes = new()
    {
        ["VC_SUPER"] = "Supersportwagen", ["VC_SPORT"] = "Sportwagen", ["VC_SPORT_CLASSIC"] = "Sport-Klassiker", ["VC_MUSCLE"] = "Muscle-Cars", ["VC_COUPE"] = "Coupés",
        ["VC_SEDAN"] = "Limousinen", ["VC_COMPACT"] = "Kleinwagen", ["VC_COMPACTS"] = "Kleinwagen", ["VC_SUV"] = "SUVs", ["VC_OFF_ROAD"] = "Geländewagen", ["VC_VAN"] = "Vans",
        ["VC_EMERGENCY"] = "Einsatzfahrzeuge", ["VC_SERVICE"] = "Service", ["VC_COMMERCIAL"] = "Lkw", ["VC_INDUSTRIAL"] = "Industrie", ["VC_UTILITY"] = "Nutzfahrzeuge",
        ["VC_MOTORCYCLE"] = "Motorräder", ["VC_CYCLE"] = "Fahrräder", ["VC_BOAT"] = "Boote", ["VC_HELICOPTER"] = "Hubschrauber", ["VC_PLANE"] = "Flugzeuge",
        ["VC_MILITARY"] = "Militär", ["VC_OPEN_WHEEL"] = "Formelwagen", ["VC_RAIL"] = "Züge",
    };

    static string Label(Catalog c, string key) =>
        !string.IsNullOrWhiteSpace(key) && !key.Equals("null", StringComparison.OrdinalIgnoreCase) && c.Labels.TryGetValue(key, out var t) ? t : null;

    /// <summary>Gemeinsame Texturdateien eines Fahrzeugs. vehicles_worn_interior baut z. B. selbst wieder auf vehshare_worn auf.</summary>
    static List<string> SharedOf(IEnumerable<string> parents)
    {
        var res = parents.ToList();
        foreach (var kind in new[] { "worn", "truck", "army" })
            if (res.Any(p => p.Contains(kind, StringComparison.OrdinalIgnoreCase))) res.Add("vehshare_" + kind);
        res.Add("vehshare");
        return res.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Liste aller GTA-Fahrzeuge für die Auswahl. Ohne build: nur, wenn schon eingelesen.</summary>
    public static object List(string gtaPath, string cacheFile, string vanillaCache, bool build)
    {
        var (van, c) = Ensure(gtaPath, cacheFile, vanillaCache, build);
        if (c == null) return new { built = false, vehicles = Array.Empty<object>() };
        return new
        {
            built = true,
            vehicles = van.Vehicles.Values.Where(e => c.Files.ContainsKey(e.Model + ".yft")).Select(e =>
            {
                var init = XElement.Parse(e.InitData);
                var kit = KitsOf(c, e).ToList();
                return new
                {
                    model = e.Model, name = Label(c, e.GameName) ?? e.Model, make = Label(c, e.Make),
                    group = Classes.TryGetValue(Kid(init, "vehicleClass") ?? "", out var g) ? g : "Sonstige",
                    liveries = kit.Sum(k => k.Descendants("type").Count(t => t.Value.Trim() == "VMT_LIVERY_MOD")),
                    signs = (Kid(init, "flags") ?? "").Contains("FLAG_HAS_LIVERY"),
                    parts = kit.SelectMany(PartNames).Distinct().Count(p => c.Files.ContainsKey(p + ".yft")),
                };
            }).OrderBy(v => v.name, StringComparer.CurrentCultureIgnoreCase).ToList(),
        };
    }

    static IEnumerable<XElement> KitsOf(Catalog c, Vanilla.Entry e)
    {
        if (e.Variation == null) yield break;
        foreach (var k in XElement.Parse(e.Variation).Element("kits")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            if (!k.Value.Contains("default_modkit", StringComparison.OrdinalIgnoreCase) && c.Kits.TryGetValue(k.Value.Trim(), out var xml)) yield return XElement.Parse(xml);
    }

    static IEnumerable<string> PartNames(XElement kit) =>
        kit.Descendants("modelName").Select(x => x.Value.Trim())
            .Concat(kit.Descendants("linkedModels").Elements("Item").Select(x => x.Value.Trim()))
            .Where(n => n.Length > 0).Select(n => n.ToLowerInvariant()).Distinct();

    // ------------------------------------------------------------------ Fahrzeug holen

    static byte[] Get(Catalog c, string gtaPath, string file)
    {
        if (!c.Files.TryGetValue(file, out var at)) return null;
        var (owner, fe) = Props.Find(Path.Combine(gtaPath, at[0]), at[1]);
        return fe == null ? null : Freemode.Extract(owner, fe);
    }

    /// <summary>Original-Fahrzeug nur zum Ansehen in einen Ordner holen (Modell, Texturen und die gemeinsamen GTA-Texturen).</summary>
    public static object Fetch(string dir, string gtaPath, string cacheFile, string vanillaCache, string model)
    {
        Freemode.RequireGta(gtaPath);
        var van = Vanilla.Load(vanillaCache, gtaPath);
        var c = Load(cacheFile, gtaPath);
        if (van == null || c == null) throw new UserError("Die GTA-Fahrzeuge sind noch nicht eingelesen.");
        model = (model ?? "").Trim().ToLowerInvariant();
        if (!van.Vehicles.TryGetValue(model, out var e)) throw new UserError($"„{model}“ ist kein GTA-Fahrzeug.");
        string Put(string sub, string name)
        {
            var f = Path.Combine(dir, sub, name);
            if (File.Exists(f)) return f;
            if (Get(c, gtaPath, name) is not { } d) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllBytes(f, d);
            return f;
        }
        var txd = (Kid(XElement.Parse(e.InitData), "txdName") ?? model).ToLowerInvariant();
        var file = Put("stream", model + "_hi.yft") ?? Put("stream", model + ".yft") ?? throw new UserError($"„{model}“ konnte nicht aus GTA gelesen werden.");
        var ytds = new[] { txd + "+hi.ytd", txd + ".ytd" }.Select(n => Put("stream", n)).Where(f => f != null).ToList();
        foreach (var p in SharedOf(e.TxdParents)) foreach (var n in new[] { p.ToLowerInvariant() + ".ytd", p.ToLowerInvariant() + "+hi.ytd" }) Put(SharedDir, n);
        return new { file, ytds };
    }

    public static object Load(string sessionDir, string gtaPath, string cacheFile, string vanillaCache, string model, string newModel, string displayName, bool withParts, string backupDir)
    {
        Freemode.RequireGta(gtaPath);
        var van = Vanilla.Load(vanillaCache, gtaPath);
        var c = Load(cacheFile, gtaPath);
        if (van == null || c == null) throw new UserError("Die GTA-Fahrzeuge sind noch nicht eingelesen.");
        model = (model ?? "").Trim().ToLowerInvariant();
        if (!van.Vehicles.TryGetValue(model, out var e)) throw new UserError($"„{model}“ ist kein GTA-Fahrzeug.");
        bool addon = !string.IsNullOrWhiteSpace(newModel);
        var stream = Path.Combine(sessionDir, "stream");
        Directory.CreateDirectory(stream);
        if (File.Exists(Path.Combine(stream, model + ".yft"))) throw new UserError($"„{model}“ ist schon geöffnet.");
        if (addon) VehicleConvert.CheckNewName(sessionDir, van, model, newModel.Trim().ToLowerInvariant());

        var init = XElement.Parse(e.InitData);
        var txd = (Kid(init, "txdName") ?? model).ToLowerInvariant();
        var written = new List<string>();
        void Put(string from, string to, bool must = false)
        {
            var data = Get(c, gtaPath, from);
            if (data == null) { if (must) throw new UserError($"{from} konnte nicht aus GTA gelesen werden."); return; }
            File.WriteAllBytes(Path.Combine(stream, to), data);
            written.Add(to);
        }
        withParts &= addon; // ohne eigenes Tuning-Kit wären die Teile nirgends zugeordnet
        Program.Progress("Fahrzeug wird aus GTA geholt …", 10);
        try
        {
            Put(model + ".yft", model + ".yft", true);
            Put(model + "_hi.yft", model + "_hi.yft");
            // Eigenes Fahrzeug: Texturdatei heißt wie das Fahrzeug. Ersetzen: Name bleibt, wie GTA ihn erwartet.
            var ytd = addon || txd == "null" ? model : txd;
            Put(txd + ".ytd", ytd + ".ytd");
            Put(txd + "+hi.ytd", ytd + "+hi.ytd");
            // Gemeinsame GTA-Texturen nur zum Anzeigen
            var shared = Path.Combine(sessionDir, SharedDir);
            Directory.CreateDirectory(shared);
            foreach (var p in SharedOf(e.TxdParents))
                foreach (var n in new[] { p.ToLowerInvariant() + ".ytd", p.ToLowerInvariant() + "+hi.ytd" })
                    if (!File.Exists(Path.Combine(shared, n)) && Get(c, gtaPath, n) is { } d) File.WriteAllBytes(Path.Combine(shared, n), d);
            if (!File.Exists(Path.Combine(stream, ytd + ".ytd"))) { Textures.CreateYtd(Path.Combine(stream, ytd + ".ytd")); written.Add(ytd + ".ytd"); }

            var kits = withParts ? KitsOf(c, e).ToList() : new List<XElement>();
            if (withParts)
            {
                var names = kits.SelectMany(PartNames).Distinct().Where(p => c.Files.ContainsKey(p + ".yft")).ToList();
                for (int i = 0; i < names.Count; i++)
                {
                    Program.Progress($"Tuningteile werden geholt ({i + 1}/{names.Count}) …", 15 + (int)(70.0 * i / names.Count));
                    foreach (var x in new[] { ".yft", "_hi.yft", ".ytd" }) if (!File.Exists(Path.Combine(stream, names[i] + x))) Put(names[i] + x, names[i] + x);
                }
            }
            var index = Session.LoadIndex(sessionDir);
            foreach (var w in written) index.Add(new Session.IndexEntry { File = "stream/" + w, Origin = "GTA V", Source = $"GTA V ({Label(c, e.GameName) ?? model})" });
            Session.SaveIndex(sessionDir, index);

            Program.Progress("Fahrzeugdaten werden angelegt …", 90);
            object model2;
            string final = model;
            var notes = new List<string>();
            if (addon)
            {
                final = newModel.Trim().ToLowerInvariant();
                VehicleConvert.ReplaceToAddon(sessionDir, vanillaCache, model, final, string.IsNullOrWhiteSpace(displayName) ? Label(c, e.GameName) ?? final : displayName, null, true, backupDir);
                if (Label(c, e.Make) is { } mk) VehicleConvert.SetLabel(sessionDir, e.Make, mk);
                if (kits.Count > 0) OwnKits(sessionDir, c, kits, model, final);
                model2 = Session.Analyze(sessionDir);
            }
            else
            {
                // Ersetzen: gleicher Name. Die Fahrzeugdaten kommen dazu, sobald eine Einstellung sie braucht (EnsureMeta).
                if (KitsOf(c, e).Any(k => k.Descendants("type").Any(t => t.Value.Trim() == "VMT_LIVERY_MOD")))
                    notes.Add("Dieses Auto hat in GTA schon Folien als Tuningteil. Eigene Folien dazu gehen nur, wenn du es als eigenes Fahrzeug mit Tuningteilen lädst.");
                if (ytd != model) EnsureMeta(sessionDir, vanillaCache, model);
                model2 = Session.Analyze(sessionDir);
            }
            return new { model = final, files = written.Count, parts = written.Count(w => w.EndsWith(".yft")) - 1, notes, model2 };
        }
        catch
        {
            foreach (var w in written) try { File.Delete(Path.Combine(stream, w)); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Tuning-Kit des Originals als eigenes Kit übernehmen: eigene Nummer, eigene Teile-Namen.
    /// So bleiben die GTA-Teile unberührt, wenn du am neuen Fahrzeug etwas änderst.
    /// </summary>
    static void OwnKits(string sessionDir, Catalog c, List<XElement> kits, string old, string now)
    {
        var stream = Path.Combine(sessionDir, "stream");
        string New(string n) => n.StartsWith(old + "_", StringComparison.OrdinalIgnoreCase) ? now + n[old.Length..] : n.StartsWith(old, StringComparison.OrdinalIgnoreCase) ? now + "_" + n[old.Length..].TrimStart('_') : $"{now}_{n}";
        var index = Session.LoadIndex(sessionDir);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in kits.SelectMany(PartNames).Distinct())
        {
            if (!File.Exists(Path.Combine(stream, n + ".yft"))) continue;
            map[n] = New(n);
            foreach (var x in new[] { ".yft", "_hi.yft", ".ytd" })
            {
                var from = Path.Combine(stream, n + x);
                if (!File.Exists(from)) continue;
                File.Move(from, Path.Combine(stream, map[n] + x), true);
                foreach (var ie in index.Where(ie => ie.File.Equals($"stream/{n}{x}", StringComparison.OrdinalIgnoreCase))) ie.File = $"stream/{map[n]}{x}";
            }
        }
        var file = Path.Combine(sessionDir, "data", now, "carcols.meta");
        index.Add(new Session.IndexEntry { File = $"data/{now}/carcols.meta", Origin = "erzeugt (GTA-Original)", Source = now });
        Session.SaveIndex(sessionDir, index);

        var ids = new List<(string name, int id)>();
        var root = new XElement("Kits");
        foreach (var src in kits)
        {
            var k = new XElement(src);
            foreach (var x in k.DescendantsAndSelf()) x.Attribute("itemType")?.Remove();
            int id = FreeKit(sessionDir, now, ids.Select(x => x.id));
            var name = $"{id}_{now}_modkit";
            ids.Add((name, id));
            VehicleConvert.SetVal(k, "kitName", name);
            k.Element("id")?.SetAttributeValue("value", id);
            foreach (var mn in k.Descendants("modelName")) if (map.TryGetValue(mn.Value.Trim(), out var nn)) mn.Value = nn;
            foreach (var li in k.Descendants("linkedModels").Elements("Item").ToList())
                if (map.TryGetValue(li.Value.Trim(), out var nn)) li.Value = nn;
                else if (li.Value.TrimStart().StartsWith("hash_", StringComparison.OrdinalIgnoreCase)) li.Remove();
            // Teile ohne bekannten Namen kann das Spiel aus einer Textdatei nicht wiederfinden
            foreach (var it in k.Elements("visibleMods").Elements("Item").Concat(k.Elements("linkMods").Elements("Item")).Where(m => (m.Element("modelName")?.Value ?? "").StartsWith("hash_", StringComparison.OrdinalIgnoreCase)).ToList()) it.Remove();
            foreach (var it in k.Descendants("identifier").Where(m => m.Value.StartsWith("hash_", StringComparison.OrdinalIgnoreCase))) it.Value = "";
            foreach (var l in k.Descendants("modShopLabel")) if (Label(c, l.Value.Trim()) is { } t) VehicleConvert.SetLabel(sessionDir, l.Value.Trim(), t);
            root.Add(k);
        }
        VehicleConvert.SaveXml(new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement("CVehicleModelInfoVarGlobal", root)), file);
        var vf = Path.Combine(sessionDir, "data", now, "carvariations.meta");
        if (File.Exists(vf))
        {
            var doc = MetaData.LoadXml(vf);
            foreach (var ke in doc.Descendants("kits").ToList()) { ke.RemoveNodes(); foreach (var (n, _) in ids) ke.Add(new XElement("Item", n)); }
            VehicleConvert.SaveXml(doc, vf);
        }
    }

    /// <summary>Ein Original-Kit aus GTA (null, wenn die GTA-Fahrzeuge noch nicht eingelesen sind).</summary>
    internal static XElement KitXml(string gtaPath, string cacheFile, string name)
    {
        try { return Load(cacheFile, gtaPath)?.Kits.TryGetValue(name, out var x) == true ? XElement.Parse(x) : null; } catch { return null; }
    }

    /// <summary>Freie Kit-Nummer: hoch genug, dass sie GTA nicht benutzt, und je Fahrzeugname eine andere.</summary>
    internal static int FreeKit(string sessionDir, string model, IEnumerable<int> taken)
    {
        var used = new HashSet<int>(taken);
        var data = Path.Combine(sessionDir, "data");
        if (Directory.Exists(data))
            foreach (var f in Directory.GetFiles(data, "*.meta", SearchOption.AllDirectories))
                try { foreach (var k in MetaData.LoadXml(f).Root?.Element("Kits")?.Elements("Item") ?? Enumerable.Empty<XElement>()) used.Add((int?)k.Element("id")?.Attribute("value") ?? 0); } catch { }
        int id = 2000 + (int)(JenkHash.GenHash(model) % 60000);
        while (used.Contains(id)) id++;
        return id;
    }

    /// <summary>
    /// Fahrzeug ohne eigene Fahrzeugdaten (ersetzt ein GTA-Auto): die Original-Einträge aus GTA unter demselben Namen dazulegen,
    /// damit Einstellungen wie „hat Folien“ oder das Blaulicht möglich sind. false = kein GTA-Fahrzeug.
    /// </summary>
    public static bool EnsureMeta(string sessionDir, string vanillaCache, string model)
    {
        model = model.ToLowerInvariant();
        if (MetaData.Read(sessionDir, new List<string>()).Vehicles.Any(v => v.Model == model)) return true;
        if (Vanilla.Load(vanillaCache) is not { } van || !van.Vehicles.TryGetValue(model, out var e)) return false;
        VehicleConvert.WriteMetas(sessionDir, van, e, XElement.Parse(e.InitData), model, "erzeugt (GTA-Original)");
        var gn = e.GameName;
        if (cached != null && Label(cached, gn) is { } t) VehicleConvert.SetLabel(sessionDir, gn, t);
        if (cached != null && Label(cached, e.Make) is { } mk) VehicleConvert.SetLabel(sessionDir, e.Make, mk);
        return true;
    }
}
