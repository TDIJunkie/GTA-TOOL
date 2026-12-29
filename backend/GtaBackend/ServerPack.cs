using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Autopacks, die auf dem Server liegen: Autos auflisten, ohne das Pack zu laden, nur die Dateien der gewählten Autos holen und
/// Änderungen beim Export wieder genau an ihren Platz im Pack setzen.
/// Das Laden selbst macht die Oberfläche (app/serverpack.js). Hier wird nur gesagt, welche Dateien als Nächstes gebraucht werden
/// („need“), bis alles da ist. Grundlage ist die Dateiliste des Servers und ein Spiegel-Ordner mit den schon geholten Dateien.
/// Grundregel beim Zurückschreiben: Es wird nur angefasst, was sich seit dem Laden geändert hat. In gemeinsamen Metas werden einzelne
/// Einträge in die aktuelle Fassung vom Server eingesetzt, nie die ganze Datei ersetzt.
/// </summary>
public static class ServerPack
{
    const string StateName = "serverpack.json", PlanName = "serverpack-plan.json";
    const long MaxMeta = 8 * 1048576;
    static readonly StringComparer Ic = StringComparer.OrdinalIgnoreCase;
    static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Datei auf dem Server. Rel = Platz im Spiegel-Ordner (beginnt mit dem Namen des gewählten Ordners), Rp = voller Pfad auf dem Server.</summary>
    public class Remote
    {
        public string Rel { get; set; }
        public string Rp { get; set; }
        public long Size { get; set; }
        public string Time { get; set; }
    }

    // ------------------------------------------------------------------ Merkzettel in der Sitzung

    public class Resource
    {
        public string Server { get; set; }
        public string ServerName { get; set; }
        public string Remote { get; set; }   // Ordner der Resource auf dem Server
        public string Name { get; set; }
        public string Prefix { get; set; }   // Anfang der Herkunft in index.json
    }
    public class Car
    {
        public string Res { get; set; }
        public string Stream { get; set; }   // Ordner des Modells auf dem Server
        public string Data { get; set; }     // Ordner der vehicles.meta auf dem Server
    }
    public class Known
    {
        public string Res { get; set; }
        public string Rp { get; set; }
        public long Size { get; set; }
        public string Time { get; set; }
        public string Md5 { get; set; }      // Inhalt in der Sitzung beim Laden
        public string File { get; set; }     // Name in der Sitzung beim Laden
        public List<string> Shared { get; set; } = new();   // nicht geladene Autos, die diese Datei auch benutzen
    }
    public class State
    {
        public Dictionary<string, Resource> Resources { get; set; } = new();
        public Dictionary<string, Car> Cars { get; set; } = new(Ic);
        public Dictionary<string, Known> Files { get; set; } = new(Ic);                          // Herkunft → Datei
        public Dictionary<string, Dictionary<string, string>> Entries { get; set; } = new(Ic);   // Herkunft → „Liste|Name“ → Inhalt
        public Dictionary<string, string> Rest { get; set; } = new(Ic);                          // Herkunft → alles außerhalb der Listen
        public Dictionary<string, string> Labels { get; set; } = new(Ic);
    }

    static State Load(string sessionDir)
    {
        var f = Path.Combine(sessionDir ?? "", StateName);
        if (string.IsNullOrEmpty(sessionDir) || !File.Exists(f)) return null;
        var s = JsonSerializer.Deserialize<State>(File.ReadAllText(f)) ?? new();
        s.Cars = new(s.Cars, Ic); s.Files = new(s.Files, Ic); s.Entries = new(s.Entries, Ic); s.Rest = new(s.Rest, Ic); s.Labels = new(s.Labels, Ic);
        return s;
    }
    static void Save(string sessionDir, State s) => File.WriteAllText(Path.Combine(sessionDir, StateName), JsonSerializer.Serialize(s));

    /// <summary>Beim Dazulegen zu einer offenen Sitzung auch die Merkzettel zusammenführen.</summary>
    internal static void MergeState(string from, string sessionDir)
    {
        if (Load(from) is not { } add) return;
        var s = Load(sessionDir) ?? new State();
        foreach (var (k, v) in add.Resources) s.Resources[k] = v;
        foreach (var (k, v) in add.Cars) s.Cars[k] = v;
        foreach (var (k, v) in add.Files) s.Files[k] = v;
        foreach (var (k, v) in add.Rest) s.Rest[k] = v;
        foreach (var (k, v) in add.Entries)
        {
            if (!s.Entries.TryGetValue(k, out var e)) s.Entries[k] = e = new();
            foreach (var (n, x) in v) e[n] = x;
        }
        // Ein zuerst allein geladenes Auto kann eine Datei mit dem jetzt dazugeladenen teilen
        foreach (var f in s.Files.Values) f.Shared.RemoveAll(s.Cars.ContainsKey);
        Save(sessionDir, s);
    }

    // ------------------------------------------------------------------ Meta-Einträge

    static readonly Dictionary<string, (string list, string key, string text)[]> Lists = new()
    {
        ["CVehicleModelInfo__InitDataList"] = new[] { ("InitDatas", "modelName", "Fahrzeugdaten"), ("txdRelationships", "child", "Textur-Verknüpfung") },
        ["CVehicleModelInfoVariation"] = new[] { ("variationData", "modelName", "Farben und Ausstattung") },
        ["CVehicleModelInfoVarGlobal"] = new[] { ("Kits", "kitName", "Tuning"), ("Sirens", "id", "Blaulicht"), ("Lights", "id", "Scheinwerfer") },
        ["CHandlingDataMgr"] = new[] { ("HandlingData", "handlingName", "Fahrverhalten") },
    };

    static XElement Child(XElement e, string name) => e?.Elements().FirstOrDefault(x => Eq(x.Name.LocalName, name));
    static List<XElement> Items(XElement e, string list) => Child(e, list)?.Elements().Where(x => x.Name.LocalName == "Item").ToList() ?? new();
    static string Val(XElement e, string name) => VehicleConvert.GetVal(e, name);

    class Entry
    {
        public string List, Key, Text;   // Key = Name wie in der Datei
        public string Id;                // „Liste|name“ (klein), bei doppelten Namen „…#2“
        public XElement El;
        public string Where;             // Herkunft, Spiegel-Pfad oder Sitzungsdatei
    }

    static List<Entry> EntriesOf(XDocument doc, string where)
    {
        var res = new List<Entry>();
        if (!Lists.TryGetValue(doc?.Root?.Name.LocalName ?? "", out var lists)) return res;
        var seen = new Dictionary<string, int>();
        foreach (var (list, key, text) in lists)
            foreach (var it in Items(doc.Root, list))
            {
                var k = Val(it, key);
                if (string.IsNullOrEmpty(k)) continue;
                var id = $"{list}|{k.ToLowerInvariant()}";
                seen[id] = seen.TryGetValue(id, out var n) ? n + 1 : 1;
                res.Add(new Entry { List = list, Key = k, Text = text, Id = seen[id] > 1 ? $"{id}#{seen[id]}" : id, El = it, Where = where });
            }
        return res;
    }

    /// <summary>Einheitliche Schreibweise zum Vergleichen (Einrückung und „&lt;a/&gt;“ statt „&lt;a&gt;&lt;/a&gt;“ sind keine Änderung).</summary>
    static string Canon(XElement e, HashSet<string> without = null)
    {
        var sb = new StringBuilder();
        void Walk(XElement x, bool top)
        {
            sb.Append('<').Append(x.Name.LocalName);
            foreach (var a in x.Attributes().Where(a => !a.IsNamespaceDeclaration)) sb.Append(' ').Append(a.Name.LocalName).Append('=').Append(a.Value.Trim());
            sb.Append('>');
            foreach (var n in x.Nodes())
                if (n is XElement c) { if (!top || without == null || !without.Contains(c.Name.LocalName)) Walk(c, false); }
                else if (n is XText t) sb.Append(string.Join(" ", t.Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)));
            sb.Append('/');
        }
        Walk(e, true);
        return sb.ToString();
    }
    static string RestOf(XDocument doc) => Lists.TryGetValue(doc.Root?.Name.LocalName ?? "", out var l) ? Canon(doc.Root, l.Select(x => x.list).ToHashSet(Ic)) : null;

    static XDocument ReadMeta(string file)
    {
        var data = File.ReadAllBytes(file);
        if (data.Length > 4 && data[0] == 'R' && data[1] == 'B' && data[2] == 'F' && data[3] == '0')
        {
            var rbf = new RbfFile(); rbf.Load(data);
            return MetaData.ParseXml(RbfXml.GetXml(rbf));
        }
        return MetaData.LoadXml(file);
    }
    static XDocument TryMeta(string file) { try { return ReadMeta(file); } catch { return null; } }

    /// <summary>Textur-Verknüpfungen (Kind → Eltern). Manche Packs verknüpfen ein Auto mehrfach, dann zählen alle.</summary>
    static ILookup<string, string> ParentsOf(IEnumerable<Entry> entries) => entries.Where(e => e.List == "txdRelationships").ToLookup(e => e.Key, e => Val(e.El, "parent"), Ic);
    static HashSet<string> Chain(string txd, ILookup<string, string> parents)
    {
        var seen = new HashSet<string>(Ic); var todo = new Queue<string>(new[] { txd });
        while (todo.TryDequeue(out var t)) if (!string.IsNullOrEmpty(t) && seen.Add(t)) foreach (var p in parents[t]) todo.Enqueue(p);
        return seen;
    }
    static List<string> KitsOf(XElement variation) => Items(variation, "kits").Select(k => k.Value.Trim()).Where(k => k.Length > 0).ToList();
    static IEnumerable<string> PartsOf(XElement kit) => Items(kit, "visibleMods").Concat(Items(kit, "linkMods")).Select(m => Val(m, "modelName")?.ToLowerInvariant()).Where(n => !string.IsNullOrEmpty(n));

    // ------------------------------------------------------------------ Dateiliste

    static List<Remote> ReadList(string listFile) => JsonSerializer.Deserialize<List<Remote>>(File.ReadAllText(listFile), Program.JsonOpts) ?? new();
    static string Dir(string p) { var i = p.LastIndexOf('/'); return i < 0 ? "" : p[..i]; }
    static string Name(string p) => p[(p.LastIndexOf('/') + 1)..];
    static bool IsManifest(string rel) => Name(rel).ToLowerInvariant() is "fxmanifest.lua" or "__resource.lua";
    static bool IsMeta(Remote f)
    {
        var n = Name(f.Rel).ToLowerInvariant();
        return f.Size is > 0 and <= MaxMeta && (n.EndsWith(".meta") || n.EndsWith(".xml") && !n.StartsWith("content") && !n.StartsWith("setup2"));
    }
    static bool IsNames(Remote f)
    {
        var n = Name(f.Rel).ToLowerInvariant();
        return f.Size is > 0 and <= 524288 && (n.EndsWith(".lua") && !IsManifest(n) || n.EndsWith(".gxt2"));
    }
    static bool CarMetaName(string rel) { var n = Name(rel).ToLowerInvariant(); return n.Contains("vehicle") && !Regex.IsMatch(n, "layout|handling|carcols|variation|modcols|weapon"); }

    /// <summary>Ordner mit fxmanifest.lua, tiefste zuerst.</summary>
    static List<string> Roots(List<Remote> all) => all.Where(f => IsManifest(f.Rel)).Select(f => Dir(f.Rel)).Distinct().OrderByDescending(r => r.Length).ToList();
    static string RootOf(string rel, List<string> roots) => roots.FirstOrDefault(r => rel.StartsWith(r + "/", StringComparison.Ordinal));

    static readonly Dictionary<string, Regex> Globs = new();
    /// <summary>Platzhalter aus einer fxmanifest.lua („data/**/*.meta“) auf einen Pfad anwenden.</summary>
    static bool Glob(string pattern, string path)
    {
        if (!Globs.TryGetValue(pattern, out var rx))
        {
            var p = Regex.Escape(pattern.Replace('\\', '/').TrimStart('.', '/')).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
            Globs[pattern] = rx = new Regex($"^{p}$", RegexOptions.IgnoreCase);
        }
        return rx.IsMatch(path);
    }
    static readonly Regex DataFile = new(@"data_file\s*\(?\s*['""]([A-Z_0-9]+)['""]\s*\)?\s*\(?\s*['""]([^'""]+)['""]", RegexOptions.IgnoreCase);

    static string At(string dir, Remote f) => Path.Combine(dir, f.Rel.Replace('/', Path.DirectorySeparatorChar));
    static object Need(IEnumerable<Remote> files) => new { need = files.Select(f => f.Rel).Distinct().ToList() };

    static string Stem(string name) => Regex.Replace(Path.GetFileNameWithoutExtension(name).ToLowerInvariant(), @"(_hi|\+hi)$", "");
    /// <summary>Der längste passende Fahrzeugname entscheidet: „police2_x“ gehört zu police2, nicht zu police.</summary>
    static string Owner(string stem, HashSet<string> models)
    {
        if (models.Contains(stem)) return stem;
        for (int i = stem.Length - 1; i > 0; i--) if (stem[i] is '_' or '+' && models.Contains(stem[..i])) return stem[..i];
        return null;
    }
    static bool IsStream(string rel) => Session.StreamExt.Contains(Path.GetExtension(rel));

    /// <summary>Fahrzeuge ohne vehicles.meta (ersetzen GTA-Autos): am Dateinamen erkennen.</summary>
    static HashSet<string> ModelsByName(List<Remote> all)
    {
        var yft = all.Where(f => f.Rel.EndsWith(".yft", StringComparison.OrdinalIgnoreCase)).Select(f => Path.GetFileNameWithoutExtension(f.Rel).ToLowerInvariant()).ToHashSet();
        var ytd = all.Where(f => f.Rel.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase)).Select(f => Path.GetFileNameWithoutExtension(f.Rel).ToLowerInvariant()).ToHashSet();
        var main = yft.Where(y => !y.EndsWith("_hi")).ToHashSet();
        bool Part(string y) { for (int i = y.Length - 1; i > 0; i--) if (y[i] == '_' && main.Contains(y[..i])) return true; return false; }
        return main.Where(y => !Part(y) && (ytd.Contains(y) || ytd.Contains(y + "+hi") || !y.Contains('_') || yft.Contains(y + "_hi"))).ToHashSet(Ic);
    }

    // ------------------------------------------------------------------ 1. Autos auflisten

    public static object Scan(string dir, string listFile, string work)
    {
        var all = ReadList(listFile);
        bool Here(Remote f) => File.Exists(At(dir, f));
        var missing = all.Where(f => IsManifest(f.Rel) && !Here(f)).ToList();
        if (missing.Count > 0) return Need(missing);
        var roots = Roots(all);
        // vehicles.meta heißt nicht immer so: die fxmanifest.lua sagt es genau
        var patterns = all.Where(f => IsManifest(f.Rel)).ToDictionary(f => f, f => { try { return DataFile.Matches(File.ReadAllText(At(dir, f))).Where(m => Eq(m.Groups[1].Value, "VEHICLE_METADATA_FILE")).Select(m => m.Groups[2].Value).ToList(); } catch { return new(); } })
            .GroupBy(x => Dir(x.Key.Rel)).ToDictionary(g => g.Key, g => g.SelectMany(x => x.Value).Distinct().ToList());
        bool Named(Remote f) => RootOf(f.Rel, roots) is { } r && patterns.TryGetValue(r, out var p) && p.Any(x => Glob(x, f.Rel[(r.Length + 1)..]));
        var cars = all.Where(f => IsMeta(f) && (CarMetaName(f.Rel) || Named(f))).ToList();
        missing = cars.Concat(all.Where(IsNames)).Where(f => !Here(f)).ToList();
        if (missing.Count > 0) return Need(missing);

        Program.Progress("Fahrzeuge werden gesucht …");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        var index = new List<Session.IndexEntry>();
        foreach (var f in all.Where(f => IsMeta(f) && Here(f))) Take(f, dir, work, index, new());
        foreach (var f in all.Where(IsNames)) TakeNames(f, dir, work, index);
        Session.SaveIndex(work, index);
        var md = MetaData.Read(work, new());
        if (md.Vehicles.Count == 0)
        {
            missing = all.Where(f => IsMeta(f) && !Here(f)).ToList();
            if (missing.Count > 0) return Need(missing);
        }
        bool replace = md.Vehicles.Count == 0;
        var models = replace ? ModelsByName(all) : md.Vehicles.Select(v => v.Model).ToHashSet(Ic);
        var info = md.Vehicles.GroupBy(v => v.Model, Ic).ToDictionary(g => g.Key, g => g.First(), Ic);
        var own = all.Where(f => IsStream(f.Rel)).GroupBy(f => Owner(Stem(Name(f.Rel)), models) ?? "").ToDictionary(g => g.Key, g => g.ToList(), Ic);
        var vehicles = models.Select(m =>
        {
            var files = own.TryGetValue(m, out var l) ? l : new();
            var main = files.FirstOrDefault(f => Eq(Name(f.Rel), m + ".yft"));
            return new
            {
                model = m, displayName = info.TryGetValue(m, out var v) ? v.DisplayName : m, size = files.Sum(f => f.Size), files = files.Count,
                parts = files.Count(f => f.Rel.EndsWith(".yft", StringComparison.OrdinalIgnoreCase) && !Path.GetFileNameWithoutExtension(f.Rel).EndsWith("_hi", StringComparison.OrdinalIgnoreCase) && f != main),
                hasModel = main != null, resource = main != null && RootOf(main.Rel, roots) is { } r ? Name(r) : null,
            };
        }).OrderBy(v => v.displayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var packed = all.Where(f => Path.GetExtension(f.Rel).ToLowerInvariant() is ".rpf" or ".zip" or ".rar" or ".7z").Select(f => Name(f.Rel)).ToList();
        return new { need = Array.Empty<string>(), vehicles, replace, resources = roots.Count, files = all.Count, bytes = all.Sum(f => f.Size), packed };
    }

    static int Take(Remote f, string dir, string sessionDir, List<Session.IndexEntry> index, List<string> warnings, byte[] data = null)
        => Session.Take(Name(f.Rel), () => data ?? File.ReadAllBytes(At(dir, f)), f.Rel, Session.SafeName(f.Rel.Split('/')[0]), sessionDir, index, warnings);

    /// <summary>Anzeigenamen: Skripte mit AddTextEntry und Textdateien. Ohne fxmanifest, damit die Sitzung nicht als ganze Resource gilt.</summary>
    static void TakeNames(Remote f, string dir, string sessionDir, List<Session.IndexEntry> index)
    {
        var src = At(dir, f);
        if (!File.Exists(src)) return;
        if (f.Rel.EndsWith(".gxt2", StringComparison.OrdinalIgnoreCase)) { Take(f, dir, sessionDir, index, new()); return; }
        if (!File.ReadAllText(src).Contains("AddTextEntry")) return;
        var to = Path.Combine(sessionDir, "original", Session.SafeName(f.Rel.Split('/')[0]), f.Rel[(f.Rel.IndexOf('/') + 1)..].Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(src, to, true);
    }

    /// <summary>Was die 3D-Vorschau eines Autos braucht (nur Hauptmodell und Texturen).</summary>
    public static object Peek(string dir, string listFile, string work, string model)
    {
        var all = ReadList(listFile); var md = MetaData.Read(work, new());
        var v = md.Vehicles.FirstOrDefault(x => Eq(x.Model, model));
        Remote Find(string name) => all.FirstOrDefault(f => Eq(Name(f.Rel), name));
        var yft = Find(model + ".yft") ?? throw new UserError($"Im Pack fehlt die Modelldatei {model}.yft.");
        var ytds = new[] { model, v?.TxdName }.Concat(md.TxdParents(v?.TxdName ?? model)).Where(t => t != null).Distinct(Ic).Select(t => Find(t + ".ytd")).Where(f => f != null).ToList();
        return new { file = yft.Rel, ytds = ytds.Select(f => f.Rel).ToList(), need = ytds.Append(yft).Where(f => !File.Exists(At(dir, f))).Select(f => f.Rel).ToList(), bytes = ytds.Append(yft).Sum(f => f.Size) };
    }

    // ------------------------------------------------------------------ 2. Dateien der gewählten Autos

    static (HashSet<string> handling, HashSet<string> kits, HashSet<string> audio)? gtaNames;
    /// <summary>Namen, die GTA selbst mitbringt. Die stehen nicht im Pack und müssen dort nicht gesucht werden.</summary>
    static (HashSet<string> handling, HashSet<string> kits, HashSet<string> audio) GtaNames(string vanillaCache)
    {
        if (gtaNames is { } g) return g;
        var kits = new HashSet<string>(Ic) { "0_default_modkit" }; var audio = new HashSet<string>(Ic);
        if (string.IsNullOrEmpty(vanillaCache) || Vanilla.Load(vanillaCache) is not { } van) return (new(Ic), kits, audio);
        foreach (var v in van.Vehicles.Values)
        {
            audio.Add(v.Model);
            if (Regex.Match(v.InitData ?? "", @"<audioNameHash>([^<]+)<") is { Success: true } m) audio.Add(m.Groups[1].Value.Trim());
            foreach (Match k in Regex.Matches(v.Variation ?? "", @"<Item>\s*([^<\s]+_modkit)\s*</Item>", RegexOptions.IgnoreCase)) kits.Add(k.Groups[1].Value);
        }
        gtaNames = (van.Handling.Keys.ToHashSet(Ic), kits, audio);
        return gtaNames.Value;
    }

    class Pick
    {
        public List<Remote> Need = new(), Stream = new(), Audio = new();
        public List<(Remote file, XDocument doc)> Metas = new();     // alle geholten Metas
        public HashSet<Remote> Near = new();                         // Metas direkt beim Auto
        public HashSet<string> Models = new(Ic), Txds = new(Ic), Handling = new(Ic), Kits = new(Ic), Sirens = new(Ic), Lights = new(Ic);
        public HashSet<string> AllModels = new(Ic);
        public List<string> Roots;
        public List<Remote> All;
    }

    static string SoundName(string name) => PackPick.SoundName(name);
    static bool IsSoundConfig(string rel) { var n = Name(rel).ToLowerInvariant(); return !n.EndsWith(".awc") && Regex.IsMatch(n, @"\.dat\d+|\.rel$|\.nametable$"); }

    static Pick Look(string dir, string listFile, List<string> keep, string vanillaCache)
    {
        var p = new Pick { All = ReadList(listFile) };
        p.Roots = Roots(p.All);
        bool Here(Remote f) => File.Exists(At(dir, f));
        var metaFiles = p.All.Where(IsMeta).ToList();
        foreach (var f in metaFiles.Where(Here)) if (TryMeta(At(dir, f)) is { } doc) p.Metas.Add((f, doc));
        var entries = p.Metas.SelectMany(m => EntriesOf(m.doc, m.file.Rel)).ToList();
        var init = entries.Where(e => e.List == "InitDatas").GroupBy(e => e.Key, Ic).ToDictionary(g => g.Key, g => g.First(), Ic);
        p.AllModels = init.Count > 0 ? init.Keys.ToHashSet(Ic) : ModelsByName(p.All);
        p.Models = keep.Where(p.AllModels.Contains).ToHashSet(Ic);
        if (p.Models.Count == 0) throw new UserError("Bitte mindestens ein Fahrzeug auswählen.");
        var (gtaHandling, gtaKits, gtaAudio) = GtaNames(vanillaCache);

        // ---- Metas: erst die im Ordner des Autos und die mit seinem Namen, nur wenn etwas fehlt alle der Resource
        string Home(string m) => init.TryGetValue(m, out var e) ? e.Where : p.All.FirstOrDefault(f => Eq(Name(f.Rel), m + ".yft"))?.Rel;
        var myRoots = p.Models.Select(m => Home(m) is { } h ? RootOf(h, p.Roots) : null).Where(r => r != null).ToHashSet();
        foreach (var m in p.Models)
        {
            var home = Home(m); var root = home == null ? null : RootOf(home, p.Roots);
            var named = new Regex($@"(^|[^a-z0-9]){Regex.Escape(m)}([^a-z0-9]|$)", RegexOptions.IgnoreCase);
            foreach (var f in metaFiles.Where(f => RootOf(f.Rel, p.Roots) == root))
                if (init.ContainsKey(m) && Dir(f.Rel) == Dir(home) || named.IsMatch(root == null ? f.Rel : f.Rel[root.Length..])) p.Near.Add(f);
        }
        p.Need = p.Near.Where(f => !Here(f)).ToList();
        if (p.Need.Count > 0) return p;

        bool complete = true;
        foreach (var m in p.Models)
        {
            p.Txds.Add(m);
            if (init.TryGetValue(m, out var i))
            {
                if (Val(i.El, "txdName") is { Length: > 0 } t) p.Txds.Add(t);
                if (Val(i.El, "handlingId") is { Length: > 0 } h) p.Handling.Add(h);
            }
            var vari = entries.Where(e => e.List == "variationData" && Eq(e.Key, m)).ToList();
            if (vari.Count == 0) complete = false;
            foreach (var x in vari)
            {
                foreach (var k in KitsOf(x.El)) p.Kits.Add(k);
                if (Val(x.El, "sirenSettings") is { Length: > 0 } s and not "0") p.Sirens.Add(s);
                if (Val(x.El, "lightSettings") is { Length: > 0 } l and not "0") p.Lights.Add(l);
            }
        }
        bool Has(string list, string key) => entries.Any(e => e.List == list && Eq(e.Key, key));
        complete = complete && p.Handling.All(h => gtaHandling.Contains(h) || Has("HandlingData", h)) && p.Kits.All(k => gtaKits.Contains(k) || Has("Kits", k));
        if (!complete)
        {
            p.Need = metaFiles.Where(f => !Here(f) && RootOf(f.Rel, p.Roots) is { } r && myRoots.Contains(r)).ToList();
            if (p.Need.Count > 0) return p;
        }

        // ---- Modelle und Texturen
        var parents = ParentsOf(entries);
        foreach (var t in p.Txds.ToList()) p.Txds.UnionWith(Chain(t, parents));
        var parts = entries.Where(e => e.List == "Kits" && p.Kits.Contains(e.Key)).SelectMany(e => PartsOf(e.El)).ToHashSet(Ic);
        foreach (var g in p.All.Where(f => IsStream(f.Rel)).GroupBy(f => Name(f.Rel), Ic))
        {
            var stem = Stem(g.Key);
            if (!p.Txds.Contains(stem) && !parts.Contains(stem) && !(Owner(stem, p.AllModels) is { } o && p.Models.Contains(o))) continue;
            // Gleicher Name mehrfach: die Datei aus der Resource des Autos nehmen
            p.Stream.Add(g.LastOrDefault(f => RootOf(f.Rel, p.Roots) is { } r && myRoots.Contains(r)) ?? g.Last());
        }

        // ---- Motorsound: Einstellungen über den Namen finden, Aufnahmen über die Einstellungen
        var sounds = p.Models.Select(m => init.TryGetValue(m, out var i) ? Val(i.El, "audioNameHash") : null).Where(s => !string.IsNullOrEmpty(s) && !gtaAudio.Contains(s)).ToHashSet(Ic);
        var configs = p.All.Where(f => IsSoundConfig(f.Rel) && f.Size <= 4 * 1048576 && RootOf(f.Rel, p.Roots) is { } r && myRoots.Contains(r)).ToList();
        var names = sounds.Concat(p.Models).Select(SoundName).ToHashSet(Ic);
        List<Remote> Mine() => configs.Where(f => names.Contains(SoundName(Name(f.Rel)))).ToList();
        var lost = sounds.Where(s => !Mine().Any(f => Eq(SoundName(Name(f.Rel)), SoundName(s)))).ToList();
        if (lost.Count > 0)
        {
            // Der Sound steht in einer Datei mit anderem Namen
            var games = configs.Where(f => Regex.IsMatch(Name(f.Rel), @"\.dat151(\.rel)?$", RegexOptions.IgnoreCase)).ToList();
            p.Need = games.Where(f => !Here(f)).ToList();
            if (p.Need.Count > 0) { p.Need.AddRange(p.Stream.Where(f => !Here(f))); return p; }
            foreach (var s in lost)
            {
                var hash = BitConverter.GetBytes(JenkHash.GenHash(s.ToLowerInvariant()));
                foreach (var f in games.Where(f => File.ReadAllBytes(At(dir, f)).AsSpan().IndexOf(hash) >= 0)) names.Add(SoundName(Name(f.Rel)));
            }
        }
        p.Audio = Mine();
        p.Need = p.Audio.Concat(p.Stream).Where(f => !Here(f)).ToList();
        if (p.Need.Any(p.Audio.Contains)) return p;
        var bytes = p.Audio.Select(f => File.ReadAllBytes(At(dir, f))).ToList();
        foreach (var f in p.All.Where(f => f.Rel.EndsWith(".awc", StringComparison.OrdinalIgnoreCase) && RootOf(f.Rel, p.Roots) is { } r && myRoots.Contains(r)))
        {
            var pack = Name(Dir(f.Rel)); var hash = BitConverter.GetBytes(JenkHash.GenHash($"{pack}/{Path.GetFileNameWithoutExtension(f.Rel)}".ToLowerInvariant()));
            if (names.Contains(SoundName(pack)) || names.Contains(SoundName(Name(f.Rel))) || bytes.Any(b => b.AsSpan().IndexOf(hash) >= 0)) p.Audio.Add(f);
        }
        p.Need = p.Audio.Concat(p.Stream).Where(f => !Here(f)).ToList();
        return p;
    }

    /// <summary>Welche Dateien fehlen noch, um die gewählten Autos zu öffnen?</summary>
    public static object Plan(string dir, string listFile, List<string> keep, string vanillaCache) => Need(Look(dir, listFile, keep, vanillaCache).Need);

    // ------------------------------------------------------------------ 3. Sitzung bauen

    public static object Build(string dir, string listFile, List<string> keep, string vanillaCache, string sessionDir, string server, string serverName)
    {
        var p = Look(dir, listFile, keep, vanillaCache);
        if (p.Need.Count > 0) throw new UserError($"Es fehlen noch {p.Need.Count} Dateien vom Server. Bitte noch einmal versuchen.");
        Program.Progress("Auswahl wird geöffnet …");
        Directory.CreateDirectory(sessionDir);
        var index = new List<Session.IndexEntry>(); var warnings = new List<string>();
        bool Mine(Entry e) => e.List switch
        {
            "InitDatas" or "variationData" => p.Models.Contains(e.Key),
            "txdRelationships" => p.Txds.Contains(e.Key),
            "HandlingData" => p.Handling.Contains(e.Key),
            "Kits" => p.Kits.Contains(e.Key),
            "Sirens" => p.Sirens.Contains(e.Key),
            "Lights" => p.Lights.Contains(e.Key),
            _ => true,
        };
        foreach (var (f, doc) in p.Metas)
        {
            bool near = p.Near.Contains(f), known = Lists.ContainsKey(doc.Root?.Name.LocalName ?? "");
            if (!known) { if (near) Take(f, dir, sessionDir, index, warnings); continue; }
            var entries = EntriesOf(doc, f.Rel); var other = entries.Where(e => !Mine(e)).ToList();
            if (entries.Count == other.Count && (entries.Count > 0 || !near)) continue;   // nichts für die gewählten Autos
            if (other.Count == 0) { Take(f, dir, sessionDir, index, warnings); continue; }
            foreach (var e in other) e.El.Remove();
            Take(f, dir, sessionDir, index, warnings, Bytes(doc));
        }
        foreach (var f in p.Near.Where(f => p.Metas.All(m => m.file != f)))
        {
            Take(f, dir, sessionDir, index, warnings);
            warnings.Add($"{Name(f.Rel)} ist fehlerhaft und lässt sich nicht lesen. Die Datei bleibt im Pack, wie sie ist.");
        }
        var roots = p.Stream.Concat(p.Near).Select(f => RootOf(f.Rel, p.Roots)).Where(r => r != null).ToHashSet();
        foreach (var f in p.All.Where(f => IsNames(f) && RootOf(f.Rel, p.Roots) is { } r && roots.Contains(r))) TakeNames(f, dir, sessionDir, index);
        foreach (var f in p.Stream.Concat(p.Audio)) Take(f, dir, sessionDir, index, warnings);
        Session.SaveIndex(sessionDir, index);

        // ---- Merkzettel: woher kommt was, und wie sah es beim Laden aus
        var st = new State(); var byRel = p.All.GroupBy(f => f.Rel, Ic).ToDictionary(g => g.Key, g => g.Last(), Ic);
        string ResKey(string rel)
        {
            if (RootOf(rel, p.Roots) is not { } root) return null;
            var man = p.All.First(f => IsManifest(f.Rel) && Dir(f.Rel) == root); var key = $"{server}|{Dir(man.Rp)}";
            st.Resources.TryAdd(key, new Resource { Server = server, ServerName = serverName, Remote = Dir(man.Rp), Name = Name(Dir(man.Rp)), Prefix = root });
            return key;
        }
        var users = new Dictionary<string, HashSet<string>>(Ic);   // Texturname → alle Autos, die ihn benutzen
        void Uses(string txd, string model) { if (string.IsNullOrEmpty(txd)) return; if (!users.TryGetValue(txd, out var u)) users[txd] = u = new(Ic); u.Add(model); }
        // Die Autos des Packs noch einmal frisch lesen (oben wurde ausgedünnt)
        var fresh = p.Metas.Select(m => TryMeta(At(dir, m.file))).Where(d => d != null).SelectMany(d => EntriesOf(d, null)).ToList();
        var up = ParentsOf(fresh);
        foreach (var e in fresh.Where(e => e.List == "InitDatas")) foreach (var t in Chain(Val(e.El, "txdName") ?? e.Key, up)) Uses(t, e.Key);
        var kitUsers = fresh.Where(e => e.List == "variationData").SelectMany(e => KitsOf(e.El).Select(k => (k, e.Key))).ToLookup(x => x.k, x => x.Key, Ic);
        foreach (var k in fresh.Where(e => e.List == "Kits")) foreach (var part in PartsOf(k.El)) foreach (var m in kitUsers[k.Key]) Uses(part, m);
        var known2 = new Dictionary<string, Known>(Ic);
        foreach (var e in index)
        {
            if (!byRel.TryGetValue(e.Origin ?? "", out var f) || ResKey(f.Rel) is not { } key) continue;
            known2[e.Origin] = new Known { Res = key, Rp = f.Rp, Size = f.Size, Time = f.Time, Shared = IsStream(f.Rel) && users.TryGetValue(Stem(Name(f.Rel)), out var u) ? u.Where(m => !p.Models.Contains(m)).OrderBy(m => m).ToList() : new() };
        }
        Baseline(sessionDir, st, known2, null);
        st.Labels = VehicleConvert.LoadLabels(sessionDir);
        Save(sessionDir, st);
        return new { warnings, files = index.Count, bytes = known2.Values.Sum(k => k.Size) };
    }

    static byte[] Bytes(XDocument doc)
    {
        var tmp = Path.GetTempFileName();
        try { VehicleConvert.SaveXml(doc, tmp); return File.ReadAllBytes(tmp); } finally { File.Delete(tmp); }
    }

    static string Md5(string file) { using var s = File.OpenRead(file); return System.Convert.ToHexString(MD5.HashData(s)); }

    /// <summary>Den jetzigen Stand der Sitzung als „so liegt es auf dem Server“ merken. skip = Einträge, die nicht im Pack sind.</summary>
    static void Baseline(string sessionDir, State st, Dictionary<string, Known> files, HashSet<string> skip)
    {
        foreach (var e in Session.LoadIndex(sessionDir))
        {
            var full = Path.Combine(sessionDir, e.File);
            if (e.Origin == null || !files.TryGetValue(e.Origin, out var k) || !File.Exists(full)) continue;
            k.Md5 = Md5(full); k.File = Name(e.File);
            st.Files[e.Origin] = k;
            if (!e.File.StartsWith("data/", StringComparison.OrdinalIgnoreCase)) continue;
            var doc = TryMeta(full);
            st.Entries.Remove(e.Origin); st.Rest.Remove(e.Origin);
            if (doc == null || !Lists.ContainsKey(doc.Root?.Name.LocalName ?? "")) continue;
            st.Entries[e.Origin] = EntriesOf(doc, e.Origin).Where(x => skip == null || !skip.Contains($"{e.Origin}|{x.Id}")).ToDictionary(x => x.Id, x => Canon(x.El));
            st.Rest[e.Origin] = RestOf(doc);
        }
        var origin = Session.LoadIndex(sessionDir).GroupBy(e => e.File, Ic).ToDictionary(g => g.Key, g => g.First().Origin, Ic);
        foreach (var v in Session.Vehicles(sessionDir))
        {
            var main = v.File != null && origin.TryGetValue(v.File, out var o) && o != null && st.Files.TryGetValue(o, out var k) ? k : null;
            var meta = st.Entries.FirstOrDefault(x => x.Value.ContainsKey($"InitDatas|{v.Model.ToLowerInvariant()}")).Key;
            var mk = meta != null ? st.Files[meta] : null;
            if ((main ?? mk) is not { } any) continue;
            var remote = st.Resources[any.Res].Remote;
            st.Cars[v.Model] = new Car { Res = any.Res, Stream = main != null ? Dir(main.Rp) : remote + "/stream", Data = mk != null ? Dir(mk.Rp) : remote + "/data" };
        }
    }

    // ------------------------------------------------------------------ 4. Was hat sich geändert?

    class Op
    {
        public string Res, File, Origin;       // Sitzungsdatei (null = gelöscht), Herkunft (null = neu)
        public string Rp;                      // Platz auf dem Server, sobald bekannt
        public string Kind;                    // geändert | neu | gelöscht | umbenannt
        public string OldRp;                   // bei „umbenannt“: bisheriger Platz
        public bool Meta, Whole;               // Whole = ganze Datei statt einzelner Einträge
        public List<(Entry now, string old, string id)> Entries = new();   // now null = Eintrag entfernt
        public Known Known;
        public XDocument Doc;
    }
    class Diff
    {
        public List<Op> Ops = new();
        public Dictionary<string, string> Labels = new(Ic);
        public List<string> Foreign = new(), Warnings = new();
        public Dictionary<string, List<string>> Cars = new();     // Resource → Autos in der Sitzung
        public Dictionary<string, string> Old = new(Ic);          // neuer Name → alter Name
        public HashSet<string> Skipped = new();                   // Einträge fremder Autos in Pack-Dateien
        public string Main;                                        // Resource für Dateien ohne eindeutiges Auto
        public Dictionary<string, Car> Place = new(Ic);
    }

    static Diff Compare(string sessionDir, State st, List<string> include)
    {
        var d = new Diff(); var index = Session.LoadIndex(sessionDir).GroupBy(e => e.File, Ic).ToDictionary(g => g.Key, g => g.First(), Ic);
        string OriginOf(string file) => file != null && index.TryGetValue(file, out var e) && e.Origin != null && st.Files.ContainsKey(e.Origin) ? e.Origin : null;
        var cars = Session.Vehicles(sessionDir);

        // ---- Autos: aus dem Pack, umbenannt oder von woanders
        foreach (var v in cars)
        {
            var o = OriginOf(v.File);
            if (o != null)
            {
                var k = st.Files[o]; var old = Stem(k.File);
                var place = st.Cars.TryGetValue(old, out var c) ? c : new Car { Res = k.Res, Stream = Dir(k.Rp), Data = st.Resources[k.Res].Remote + "/data" };
                d.Place[v.Model] = place;
                if (!Eq(old, v.Model)) d.Old[v.Model] = old;
            }
            else if (st.Cars.TryGetValue(v.Model, out var c)) d.Place[v.Model] = c;
        }
        var main = d.Place.Values.FirstOrDefault() ?? st.Cars.Values.FirstOrDefault();
        d.Main = main?.Res;
        foreach (var v in cars.Where(v => !d.Place.ContainsKey(v.Model)))
        {
            d.Foreign.Add(v.Model);
            if (include.Contains(v.Model, Ic) && main != null) d.Place[v.Model] = main;
        }
        foreach (var (m, c) in d.Place) { if (!d.Cars.TryGetValue(c.Res, out var l)) d.Cars[c.Res] = l = new(); l.Add(m); }
        bool outside = d.Foreign.Any(m => !d.Place.ContainsKey(m));
        /* Gehört etwas zu diesen Autos ins Pack – und in welche Resource? null = nein */
        Car PlaceOf(IEnumerable<string> owners)
        {
            var l = owners.Where(o => o != null).ToList();
            if (l.Count == 0) return outside ? null : main;
            return l.Select(o => d.Place.TryGetValue(o, out var c) ? c : null).FirstOrDefault(c => c != null);
        }

        // ---- Modelle, Texturen, Sounds
        var users = new Dictionary<string, List<string>>(Ic);
        foreach (var v in cars)
            foreach (var f in new[] { v.File, v.HiFile }.Concat(v.Ytds).Concat(v.Parts.SelectMany(x => new[] { x.File, x.HiFile, x.Ytd })).Where(f => f != null))
            { if (!users.TryGetValue(f, out var u)) users[f] = u = new(); u.Add(v.Model); }
        var models = cars.Select(v => v.Model).ToHashSet(Ic); var seen = new HashSet<string>(Ic);
        foreach (var part in new[] { "stream", "audio" })
        {
            var root = Path.Combine(sessionDir, part);
            if (!Directory.Exists(root)) continue;
            foreach (var full in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f, Ic))
            {
                var file = Path.GetRelativePath(sessionDir, full).Replace('\\', '/'); var o = OriginOf(file);
                if (o != null)
                {
                    seen.Add(o); var k = st.Files[o];
                    if (!Eq(Name(file), k.File)) d.Ops.Add(new Op { Res = k.Res, File = file, Origin = o, Kind = "umbenannt", Known = k, OldRp = k.Rp, Rp = $"{Dir(k.Rp)}/{Name(file)}" });
                    else if (Md5(full) != k.Md5) d.Ops.Add(new Op { Res = k.Res, File = file, Origin = o, Kind = "geändert", Known = k, Rp = k.Rp });
                    continue;
                }
                var owners = users.TryGetValue(file, out var u) ? u : part == "stream" ? new List<string> { Owner(Stem(Name(file)), models) } : cars.Where(v => Eq(SoundName(v.AudioName ?? ""), SoundName(Name(file))) || Eq(SoundName(v.AudioName ?? ""), SoundName(Name(Dir(file))))).Select(v => v.Model).ToList();
                if (PlaceOf(owners) is not { } at) continue;
                // „audio/quelle/sfx/dlc_x/y.awc“ → „sfx/dlc_x/y.awc“
                var rp = part == "stream" ? $"{at.Stream}/{Name(file)}" : $"{st.Resources[at.Res].Remote}/{string.Join('/', file.Split('/').Skip(2))}";
                d.Ops.Add(new Op { Res = at.Res, File = file, Kind = "neu", Rp = rp });
            }
        }
        foreach (var (o, k) in st.Files.Where(x => IsStream(x.Key) && !seen.Contains(x.Key))) d.Ops.Add(new Op { Res = k.Res, Origin = o, Kind = "gelöscht", Known = k, Rp = k.Rp });

        // ---- Metas
        var docs = new List<(string file, string origin, XDocument doc)>(); var data = Path.Combine(sessionDir, "data");
        if (Directory.Exists(data))
            foreach (var full in Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".meta" or ".xml").OrderBy(f => f, Ic))
            { var file = Path.GetRelativePath(sessionDir, full).Replace('\\', '/'); docs.Add((file, OriginOf(file), TryMeta(full))); }
        var vari = docs.Where(x => x.doc != null).SelectMany(x => EntriesOf(x.doc, x.file)).Where(e => e.List == "variationData").ToList();
        IEnumerable<string> OwnersOf(Entry e) => e.List switch
        {
            "InitDatas" or "variationData" => new[] { e.Key },
            "txdRelationships" => cars.Where(v => Eq(v.TxdName, e.Key) || Eq(v.Model, e.Key)).Select(v => v.Model),
            "HandlingData" => cars.Where(v => Eq(v.HandlingId, e.Key)).Select(v => v.Model),
            "Kits" => vari.Where(v => KitsOf(v.El).Contains(e.Key, Ic)).Select(v => v.Key),
            "Sirens" => vari.Where(v => Eq(Val(v.El, "sirenSettings"), e.Key)).Select(v => v.Key),
            "Lights" => vari.Where(v => Eq(Val(v.El, "lightSettings"), e.Key)).Select(v => v.Key),
            _ => Array.Empty<string>(),
        };
        foreach (var (file, o, doc) in docs)
        {
            var full = Path.Combine(sessionDir, file); bool lists = doc != null && Lists.ContainsKey(doc.Root?.Name.LocalName ?? "");
            if (!lists)
            {
                if (o != null) { if (Md5(full) != st.Files[o].Md5) d.Ops.Add(new Op { Res = st.Files[o].Res, File = file, Origin = o, Kind = "geändert", Meta = true, Whole = true, Known = st.Files[o], Rp = st.Files[o].Rp }); continue; }
                // Zusätzliche Meta eines dazugeladenen Autos: gehört zu dem Auto, dessen vehicles.meta im selben Ordner liegt
                var near = docs.Where(x => x.doc != null && Dir(x.file) == Dir(file)).SelectMany(x => EntriesOf(x.doc, x.file)).Where(e => e.List == "InitDatas").Select(e => e.Key).ToList();
                if (PlaceOf(near) is { } at) d.Ops.Add(new Op { Res = at.Res, File = file, Kind = "neu", Meta = true, Whole = true, Rp = $"{at.Data}/{Name(file)}" });
                continue;
            }
            var before = o != null && st.Entries.TryGetValue(o, out var b) ? b : new(); var now = EntriesOf(doc, file);
            var ops = new List<(Entry, string, string)>(); Car target = null;
            foreach (var e in now)
            {
                before.TryGetValue(e.Id, out var old);
                if (old != null && old == Canon(e.El)) continue;
                if (old == null && PlaceOf(OwnersOf(e)) is not { } at) { d.Skipped.Add($"{o ?? file}|{e.Id}"); continue; }
                else if (old == null) target ??= PlaceOf(OwnersOf(e));
                ops.Add((e, old, e.Id));
            }
            foreach (var (id, old) in before) if (now.All(e => e.Id != id)) ops.Add((null, old, id));
            if (o != null && st.Rest.TryGetValue(o, out var rest) && rest != RestOf(doc)) d.Warnings.Add($"In {Name(st.Files[o].Rp)} wurde auch etwas außerhalb der Fahrzeug-Einträge geändert. Das wird nicht ins Pack übernommen.");
            if (ops.Count == 0) continue;
            var res = o != null ? st.Files[o].Res : target.Res;
            d.Ops.Add(new Op { Res = res, File = file, Origin = o, Kind = o != null ? "geändert" : "neu", Meta = true, Entries = ops, Known = o != null ? st.Files[o] : null, Rp = o != null ? st.Files[o].Rp : $"{target.Data}/{Name(file)}", Doc = doc });
        }
        foreach (var (o, before) in st.Entries.Where(x => x.Value.Count > 0 && docs.All(y => !Eq(y.origin, x.Key))))
            d.Ops.Add(new Op { Res = st.Files[o].Res, Origin = o, Kind = "geändert", Meta = true, Entries = before.Select(x => ((Entry)null, x.Value, x.Key)).ToList(), Known = st.Files[o], Rp = st.Files[o].Rp });
        // Namen von Autos, die nicht ins Pack sollen, bleiben draußen
        var lines = outside ? docs.Where(x => x.doc != null).SelectMany(x => EntriesOf(x.doc, x.file)).ToLookup(e => OwnersOf(e).ToList() is { Count: > 0 } own && own.All(m => !d.Place.ContainsKey(m)), e => e.El) : null;
        HashSet<string> Words(bool away) => lines == null ? new() : lines[away].SelectMany(e => e.Descendants()).Where(e => !e.HasElements).Select(e => e.Value.Trim()).ToHashSet(Ic);
        var theirs = Words(true); var ours = Words(false);
        bool Away(string key) => theirs.Contains(key) && !ours.Contains(key);
        foreach (var (k, v) in VehicleConvert.LoadLabels(sessionDir)) if ((!st.Labels.TryGetValue(k, out var old) || old != v) && !Away(k)) d.Labels[k] = v;
        return d;
    }

    static string EntryText(string id)
    {
        var p = id.Split('|', 2); var label = Lists.Values.SelectMany(x => x).First(x => x.list == p[0]).text;
        return $"{label} ({p[1].ToUpperInvariant()})";
    }

    /// <summary>Für den Export-Dialog: aus welchen Packs auf dem Server stammen die offenen Autos, und was ist geändert?</summary>
    public static object Info(string sessionDir, List<string> include)
    {
        if (Load(sessionDir) is not { } st || st.Resources.Count == 0) return new { packs = Array.Empty<object>() };
        var d = Compare(sessionDir, st, include);
        var packs = st.Resources.Where(r => d.Cars.ContainsKey(r.Key) || d.Ops.Any(o => o.Res == r.Key)).Select(r => new
        {
            key = r.Key, server = r.Value.Server, serverName = r.Value.ServerName, name = r.Value.Name, remote = r.Value.Remote,
            cars = d.Cars.TryGetValue(r.Key, out var c) ? c.Select(m => new { model = m, old = d.Old.TryGetValue(m, out var o) ? o : null, isNew = d.Foreign.Contains(m, Ic) }).ToList() : new(),
            changes = d.Ops.Where(o => o.Res == r.Key).Select(o => new
            {
                name = o.Kind == "umbenannt" ? $"{Name(o.OldRp)} → {Name(o.Rp)}" : Name(o.Rp), what = o.Meta && !o.Whole ? "Einträge" : o.Kind,
                info = o.Entries.Count > 0 ? string.Join(", ", o.Entries.Select(e => EntryText(e.id) + (e.now == null ? " entfernt" : "")).Distinct().Take(6)) : o.Known?.Shared.Count > 0 && o.Kind != "gelöscht" ? $"benutzen auch: {string.Join(", ", o.Known.Shared.Take(4))}" : null,
            }).Concat(d.Labels.Count > 0 && r.Key == d.Main ? new[] { new { name = "Anzeigenamen", what = "geändert", info = (string)null } } : Array.Empty<object>().Select(_ => new { name = "", what = "", info = (string)null })).ToList(),
        }).ToList();
        return new { packs, foreign = d.Foreign, warnings = d.Warnings };
    }

    // ------------------------------------------------------------------ 5. Zurück ins Pack

    static readonly string[] RiskyLists = { "Kits", "Sirens", "Lights", "HandlingData", "txdRelationships" };

    /// <summary>Dateien, die für das Zurückschreiben in der allerneusten Fassung vom Server gebraucht werden.</summary>
    public static object Touch(string sessionDir, string res, List<string> include, string listFile)
    {
        var st = Load(sessionDir) ?? throw new UserError("Das geöffnete Auto stammt nicht aus einem Pack auf dem Server.");
        var all = ReadList(listFile); var d = Compare(sessionDir, st, include);
        var rps = d.Ops.Where(o => o.Res == res && o.Meta).Select(o => o.Rp).ToHashSet();
        return Need(all.Where(f => rps.Contains(f.Rp) || IsManifest(f.Rel) || Eq(Name(f.Rel), VehicleConvert.NamesFile)));
    }

    /// <summary>
    /// Baut in outDir\&lt;Name&gt; nur die geänderten Dateien der Resource. Liefert „need“, solange aktuelle Metas vom Server fehlen,
    /// sonst was hochzuladen (puts) und zu löschen (dels) ist.
    /// </summary>
    public static object Back(string sessionDir, string res, List<string> include, string dir, string listFile, string outDir, List<string> own)
    {
        var st = Load(sessionDir) ?? throw new UserError("Das geöffnete Auto stammt nicht aus einem Pack auf dem Server.");
        if (!st.Resources.TryGetValue(res, out var r)) throw new UserError("Dieses Pack gehört nicht zur offenen Auswahl.");
        var all = ReadList(listFile).Where(f => f.Rp.StartsWith(r.Remote + "/", StringComparison.Ordinal)).ToList();
        bool Here(Remote f) => File.Exists(At(dir, f));
        // Seit dem Laden von jemand anderem geändert?
        bool Foreign(Remote now, Known then) => (now.Size != then.Size || now.Time != then.Time) && !own.Contains($"{now.Rp}|{now.Size}|{now.Time}");
        string InRes(string rp) => rp[(r.Remote.Length + 1)..];
        Remote Find(string rp) => all.FirstOrDefault(f => f.Rp == rp) ?? all.FirstOrDefault(f => Eq(f.Rp, rp));
        var manifest = all.FirstOrDefault(f => Eq(InRes(f.Rp), "fxmanifest.lua")) ?? all.FirstOrDefault(f => Eq(InRes(f.Rp), "__resource.lua"))
            ?? throw new UserError($"Das Pack {r.Name} liegt nicht mehr unter {r.Remote} auf dem Server. Es wurde nichts verändert.");
        var warnings = new List<string>();

        var d = Compare(sessionDir, st, include); var ops = d.Ops.Where(o => o.Res == res).ToList();
        bool labels = d.Labels.Count > 0 && res == d.Main;
        if (ops.Count == 0 && !labels) return new { nothing = true };

        // ---- Tuning, Blaulicht, gelöschte Dateien: betrifft das auch andere Autos im Pack? Dafür alle Metas der Resource ansehen
        List<(Remote file, XDocument doc)> metas = null; var others = new Others();
        if (ops.Any(o => o.Kind is "gelöscht" or "umbenannt" || o.Entries.Any(e => RiskyLists.Contains(e.id.Split('|')[0]))))
        {
            var miss = all.Where(f => IsMeta(f) && !Here(f)).ToList();
            if (miss.Count > 0) return Need(miss);
            metas = all.Where(IsMeta).Select(f => (f, TryMeta(At(dir, f)))).Where(x => x.Item2 != null).ToList();
            others = Others.Read(metas, st, res, r);
            if (FixNumbers(sessionDir, ops, others, warnings)) { d = Compare(sessionDir, st, include); ops = d.Ops.Where(o => o.Res == res).ToList(); }
        }
        warnings.AddRange(d.Warnings);
        var need = ops.Where(o => o.Meta).Select(o => Find(o.Rp)).Append(manifest).Append(labels ? all.FirstOrDefault(f => Eq(Name(f.Rel), VehicleConvert.NamesFile)) : null).Where(f => f != null && !Here(f)).ToList();
        if (need.Count > 0) return Need(need);

        // ---- Zusammenbauen
        var folder = Path.Combine(outDir, ExportMerge.ResName(r.Name));
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var puts = new Dictionary<string, (string rel, string rp, bool isNew)>(Ic); var dels = new List<(string rp, string rel)>();
        var origins = new Dictionary<string, Home>(Ic);   // Sitzungsdatei → Platz im Pack
        Home HomeOf(Op o, string rp) => new() { Origin = o.Kind == "geändert" ? o.Origin : r.Prefix + "/" + InRes(rp), Rp = rp };
        var addFiles = new List<string>(); var addData = new List<string>();
        string Put(string rp, Action<string> write)
        {
            var hit = Find(rp); rp = hit?.Rp ?? rp; var rel = InRes(rp); var to = Path.Combine(folder, string.Join(Path.DirectorySeparatorChar, rel.Split('/').Select(SafeLocal)));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!); write(to);
            puts[rp] = (Path.GetRelativePath(folder, to).Replace('\\', '/'), rp, hit == null); return rp;
        }
        void Del(Op o, string rp)
        {
            var stem = Stem(Name(rp)); var also = (o.Known?.Shared ?? new()).Concat(others.Files.TryGetValue(stem, out var u) ? u : new()).Distinct(Ic).ToList();
            if (also.Count > 0) { warnings.Add($"{Name(rp)} bleibt im Pack, weil {string.Join(", ", also.Take(4))} die Datei auch {(also.Count == 1 ? "benutzt" : "benutzen")}."); return; }
            if (Find(rp) is { } f) dels.Add((f.Rp, InRes(f.Rp)));
        }
        foreach (var o in ops.Where(o => !o.Meta))
        {
            if (o.Kind == "gelöscht") { Del(o, o.Rp); continue; }
            // Neue Datei, deren Namen es im Pack schon gibt: an deren Platz, sonst läge sie doppelt im Pack
            if (o.Kind != "geändert" && IsStream(o.File) && Find(o.Rp) == null && all.FirstOrDefault(f => IsStream(f.Rel) && Eq(Name(f.Rel), Name(o.File))) is { } twin) o.Rp = twin.Rp;
            var rp = Put(o.Rp, to => File.Copy(Path.Combine(sessionDir, o.File), to, true));
            origins[o.File] = HomeOf(o, rp);
            if (o.Kind == "umbenannt") Del(o, o.OldRp);
            if (o.Known is { } k)
            {
                if (o.Kind == "geändert" && Find(o.Rp) is { } cur && Foreign(cur, k)) warnings.Add($"{Name(o.Rp)} wurde auf dem Server geändert, seit du das Auto geladen hast. Deine Fassung hat sie ersetzt, die andere liegt in der Sicherung.");
                if (o.Kind == "geändert" && k.Shared.Count > 0) warnings.Add($"{Name(o.Rp)} benutzen auch {string.Join(", ", k.Shared.Take(5))}{(k.Shared.Count > 5 ? " …" : "")}. Deine Änderung sieht man dort ebenfalls.");
            }
            if (o.Kind == "neu" && o.File.StartsWith("audio/")) FiveMExport.AudioEntries(InRes(rp), addFiles, addData);
        }
        foreach (var o in ops.Where(o => o.Meta))
        {
            var cur = Find(o.Rp);
            if (o.Whole)
            {
                if (o.Kind == "neu" && cur != null) o.Rp = Free(o.Rp, d.Cars[res][0], rp => Find(rp) != null || puts.ContainsKey(rp));
                else if (cur != null && o.Known is { } k && Foreign(cur, k)) { warnings.Add($"{Name(o.Rp)} wurde inzwischen auf dem Server geändert und deshalb nicht überschrieben."); continue; }
                origins[o.File] = HomeOf(o, Put(o.Rp, to => File.Copy(Path.Combine(sessionDir, o.File), to, true)));
            }
            else
            {
                XDocument doc;
                if (cur == null)
                {
                    if (o.Entries.All(e => e.now == null)) continue;   // Datei gibt es auf dem Server nicht mehr, nichts zu entfernen
                    doc = new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement(o.Doc.Root!.Name));
                }
                else
                {
                    try { doc = ReadMeta(At(dir, cur)); } catch (Exception ex) { throw new UserError($"{Name(o.Rp)} auf dem Server ist fehlerhaft und lässt sich nicht ergänzen ({ex.Message}). Es wurde nichts verändert."); }
                    if (o.Doc != null && doc.Root!.Name.LocalName != o.Doc.Root!.Name.LocalName) { o.Rp = Free(o.Rp, d.Cars[res][0], rp => Find(rp) != null || puts.ContainsKey(rp)); doc = new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement(o.Doc.Root.Name)); }
                }
                if (!Insert(doc, o, others)) continue;
                var rp = Put(o.Rp, to => VehicleConvert.SaveXml(doc, to));
                if (o.File != null) origins[o.File] = HomeOf(o, rp);
            }
            if (Find(o.Rp) == null)
            {
                var rel = InRes(o.Rp); var type = FiveMExport.DataFiles.FirstOrDefault(x => x.kind == MetaData.MetaKind(Path.Combine(sessionDir, o.File))).dataFile;
                addFiles.Add(rel); if (type != null) addData.Add($"data_file '{type}' '{rel}'");
            }
        }

        // ---- Im Tool vergebene Namen
        if (labels)
        {
            var old = all.FirstOrDefault(f => Eq(Name(f.Rel), VehicleConvert.NamesFile)); var rp = old?.Rp ?? $"{r.Remote}/client/{VehicleConvert.NamesFile}";
            Put(rp, to => VehicleConvert.WriteNamesFile(to, old != null ? At(dir, old) : null, d.Labels));
            if (old == null) addData.Add($"client_script '{InRes(rp)}'");
        }

        // ---- fxmanifest.lua nur, wenn neue Dateien noch nicht erfasst sind
        var text = File.ReadAllText(At(dir, manifest)); var quoted = Regex.Matches(text, @"['""]([^'""\r\n]+)['""]").Select(m => m.Groups[1].Value).ToList();
        addFiles = addFiles.Distinct().Where(f => !quoted.Any(q => Glob(q, f.Replace("*", "x")))).ToList();
        addData = addData.Distinct().Where(l =>
        {
            var m = DataFile.Match(l);
            if (!m.Success) return !quoted.Any(q => Glob(q, Regex.Match(l, "'([^']+)'").Groups[1].Value));
            return !DataFile.Matches(text).Any(x => Eq(x.Groups[1].Value, m.Groups[1].Value) && Glob(x.Groups[2].Value, m.Groups[2].Value));
        }).ToList();
        if (addFiles.Count + addData.Count > 0)
        {
            var sb = new StringBuilder(text.TrimEnd()); sb.AppendLine().AppendLine().AppendLine("-- ergänzt vom GTA Tool");
            if (addFiles.Count > 0) { sb.AppendLine("files {"); foreach (var f in addFiles) sb.AppendLine($"    '{f}',"); sb.AppendLine("}"); }
            foreach (var l in addData) sb.AppendLine(l);
            Put(manifest.Rp, to => File.WriteAllText(to, sb.ToString(), new UTF8Encoding(false)));
            var n = addFiles.Count + addData.Count;
            warnings.Add(n == 1 ? "In der fxmanifest.lua des Packs wurde 1 Eintrag für neue Dateien ergänzt." : $"In der fxmanifest.lua des Packs wurden {n} Einträge für neue Dateien ergänzt.");
            if (all.Any(f => f.Rel.EndsWith(".fxap", StringComparison.OrdinalIgnoreCase))) warnings.Add("Achtung: Das Pack ist mit Escrow geschützt. Eine geänderte fxmanifest.lua kann dort Probleme machen.");
        }
        dels.RemoveAll(x => puts.ContainsKey(x.rp));
        File.WriteAllText(Path.Combine(sessionDir, PlanName), JsonSerializer.Serialize(new PlanNote { Res = res, Origins = origins, Skipped = d.Skipped.ToList(), Gone = ops.Where(o => o.Kind is "gelöscht" or "umbenannt").Select(o => o.Origin).ToList(), Labels = labels ? d.Labels : new() }));
        // Reihenfolge beim Hochladen: Modelle und Texturen, dann Metas, die fxmanifest.lua zuletzt
        int Rank(string rp) => IsManifest(rp) ? 2 : IsStream(rp) || rp.EndsWith(".awc", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        return new
        {
            need = Array.Empty<string>(), folder, name = r.Name, remote = r.Remote, server = r.Server, serverName = r.ServerName, cars = d.Cars.TryGetValue(res, out var cl) ? cl : new(), warnings,
            puts = puts.Values.OrderBy(p => Rank(p.rp)).ThenBy(p => p.rp, StringComparer.Ordinal).Select(p => new { p.rel, p.rp, p.isNew }).ToList(), dels = dels.Distinct().Select(x => new { x.rp, x.rel }).ToList(),
        };
    }

    class Home { public string Origin { get; set; } public string Rp { get; set; } }
    class PlanNote
    {
        public string Res { get; set; }
        public Dictionary<string, Home> Origins { get; set; } = new();
        public List<string> Skipped { get; set; } = new();
        public List<string> Gone { get; set; } = new();
        public Dictionary<string, string> Labels { get; set; } = new();
    }

    static string SafeLocal(string n) => Regex.Replace(Regex.Replace(n, @"[<>:""|?*\\]", "_"), @"[. ]+$", "_");

    static string Free(string rp, string model, Func<string, bool> taken)
    {
        var ext = Path.GetExtension(rp); var stem = rp[..^ext.Length]; var res = $"{stem}_{model}{ext}";
        for (int n = 2; taken(res); n++) res = $"{stem}_{model}_{n}{ext}";
        return res;
    }

    /// <summary>Geänderte Einträge in die aktuelle Meta vom Server setzen. false = es gab doch nichts zu tun.</summary>
    static bool Insert(XDocument doc, Op o, Others others)
    {
        bool done = false; var cur = EntriesOf(doc, null).ToDictionary(e => e.Id);
        foreach (var (now, old, id) in o.Entries.OrderBy(e => e.now == null ? 0 : 1))
        {
            cur.TryGetValue(id, out var hit);
            if (now == null)
            {
                // Entfernen – außer ein anderes Auto im Pack braucht den Eintrag noch
                if (hit == null || hit.El.Parent == null || others.Uses(hit.List, hit.Key)) continue;
                hit.El.Remove(); done = true; continue;
            }
            if (hit?.El.Parent != null) { if (Canon(hit.El) == Canon(now.El)) continue; hit.El.ReplaceWith(new XElement(now.El)); done = true; continue; }
            var list = Child(doc.Root, now.List);
            if (list == null) doc.Root!.Add(list = new XElement(now.El.Parent!.Name, now.El.Parent.Attributes()));
            list.Add(new XElement(now.El)); done = true;
        }
        return done;
    }

    /// <summary>Was die nicht geladenen Autos des Packs benutzen.</summary>
    class Others
    {
        public HashSet<string> Kits = new(Ic), KitNames = new(Ic), Sirens = new(Ic), Lights = new(Ic), Handling = new(Ic), Txds = new(Ic);
        public HashSet<string> KitIds = new(), SirenIds = new(), LightIds = new();   // vergebene Nummern
        public Dictionary<string, List<string>> Files = new(Ic);                       // Modell- und Texturname → Autos

        public bool Uses(string list, string key) => list switch { "Kits" => Kits.Contains(key), "Sirens" => Sirens.Contains(key), "Lights" => Lights.Contains(key), "HandlingData" => Handling.Contains(key), "txdRelationships" => Txds.Contains(key), _ => false };

        public static Others Read(List<(Remote file, XDocument doc)> metas, State st, string res, Resource r)
        {
            var o = new Others(); var mine = st.Cars.Where(c => c.Value.Res == res).Select(c => c.Key).ToHashSet(Ic);
            var all = new List<Entry>();
            foreach (var (f, doc) in metas)
            {
                var origin = r.Prefix + "/" + f.Rp[(r.Remote.Length + 1)..]; st.Entries.TryGetValue(origin, out var known);
                foreach (var e in EntriesOf(doc, origin))
                {
                    all.Add(e);
                    if (known != null && known.ContainsKey(e.Id)) continue;
                    if (e.List == "Kits") { o.KitNames.Add(e.Key); o.KitIds.Add(Val(e.El, "id") ?? ""); }
                    if (e.List == "Sirens") o.SirenIds.Add(e.Key);
                    if (e.List == "Lights") o.LightIds.Add(e.Key);
                }
            }
            void Add(string name, string model) { if (string.IsNullOrEmpty(name)) return; if (!o.Files.TryGetValue(name, out var l)) o.Files[name] = l = new(); if (!l.Contains(model, Ic)) l.Add(model); }
            foreach (var e in all.Where(e => e.List == "variationData" && !mine.Contains(e.Key)))
            {
                foreach (var k in KitsOf(e.El)) o.Kits.Add(k);
                if (Val(e.El, "sirenSettings") is { } s and not ("" or "0")) o.Sirens.Add(s);
                if (Val(e.El, "lightSettings") is { } l and not ("" or "0")) o.Lights.Add(l);
            }
            foreach (var e in all.Where(e => e.List == "InitDatas" && !mine.Contains(e.Key)))
            {
                Add(e.Key, e.Key); if (Val(e.El, "handlingId") is { } h) o.Handling.Add(h);
                if (Val(e.El, "txdName") is { } t) { o.Txds.Add(t); Add(t, e.Key); }
            }
            foreach (var e in all.Where(e => e.List == "txdRelationships" && o.Txds.Contains(e.Key))) Add(Val(e.El, "parent"), e.Key);
            foreach (var e in all.Where(e => e.List == "Kits" && o.Kits.Contains(e.Key))) foreach (var p in PartsOf(e.El)) Add(p, e.Key);
            return o;
        }
    }

    /// <summary>
    /// Die Nummern für Tuning, Blaulicht und Scheinwerfer müssen im ganzen Pack eindeutig sein. Beim Bearbeiten kennt das Tool nur die
    /// geladenen Autos. Deshalb hier: neue Einträge mit schon vergebener Nummer bekommen eine freie, und ein geänderter Eintrag, den auch
    /// andere Autos benutzen, wird zur eigenen Kopie – sonst änderte sich deren Blaulicht mit. true = Sitzung wurde angepasst.
    /// </summary>
    static bool FixNumbers(string sessionDir, List<Op> ops, Others others, List<string> warnings)
    {
        var todo = new List<(string list, string key, string text)>();
        foreach (var o in ops) foreach (var (now, old, _) in o.Entries)
            {
                if (now == null) continue;
                bool clash = now.List switch
                {
                    "Kits" => old != null ? others.Kits.Contains(now.Key) : others.KitNames.Contains(now.Key) || others.KitIds.Contains(Val(now.El, "id") ?? ""),
                    "Sirens" => old != null ? others.Sirens.Contains(now.Key) : others.SirenIds.Contains(now.Key) || others.Sirens.Contains(now.Key),
                    "Lights" => old != null ? others.Lights.Contains(now.Key) : others.LightIds.Contains(now.Key) || others.Lights.Contains(now.Key),
                    _ => false,
                };
                if (clash) todo.Add((now.List, now.Key, now.Text));
                else if (old != null && now.List == "HandlingData" && others.Handling.Contains(now.Key)) warnings.Add($"Das Fahrverhalten {now.Key} benutzen auch andere Autos im Pack. Deine Änderung gilt dort ebenfalls.");
            }
        if (todo.Count == 0) return false;
        var docs = Directory.EnumerateFiles(Path.Combine(sessionDir, "data"), "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".meta" or ".xml").Select(f => (f, doc: TryMeta(f))).Where(x => x.doc != null).ToList();
        var entries = docs.SelectMany(x => EntriesOf(x.doc, x.f)).ToList(); var changed = new HashSet<string>();
        foreach (var (list, key, text) in todo.Distinct())
        {
            var hits = entries.Where(e => e.List == list && Eq(e.Key, key)).ToList(); var cars = new List<string>();
            if (list == "Kits")
            {
                var used = others.KitIds.Concat(entries.Where(e => e.List == "Kits").Select(e => Val(e.El, "id") ?? "")).ToHashSet();
                var owner = entries.FirstOrDefault(e => e.List == "variationData" && KitsOf(e.El).Contains(key, Ic))?.Key ?? "auto";
                int id = 2000 + (int)(JenkHash.GenHash(owner.ToLowerInvariant()) % 60000); while (used.Contains(id.ToString())) id++;
                var name = $"{id}_{owner.ToLowerInvariant()}_modkit";
                foreach (var h in hits) { VehicleConvert.SetVal(h.El, "kitName", name); Number(h.El, "id", id); changed.Add(h.Where); }
                foreach (var v in entries.Where(e => e.List == "variationData"))
                    foreach (var k in Items(v.El, "kits").Where(k => Eq(k.Value.Trim(), key))) { k.Value = name; changed.Add(v.Where); cars.Add(v.Key); }
            }
            else
            {
                var (ids, field) = list == "Sirens" ? (others.SirenIds.Concat(others.Sirens), "sirenSettings") : (others.LightIds.Concat(others.Lights), "lightSettings");
                var used = ids.Concat(entries.Where(e => e.List == list).Select(e => Val(e.El, "id") ?? "")).ToHashSet();
                int id = Enumerable.Range(100, 155).Concat(Enumerable.Range(30, 70)).FirstOrDefault(n => !used.Contains(n.ToString()));
                if (id == 0) { warnings.Add($"{text}: Im Pack sind alle Nummern vergeben. Die Nummer {key} ist jetzt doppelt."); continue; }
                foreach (var h in hits) { Number(h.El, "id", id); changed.Add(h.Where); }
                foreach (var v in entries.Where(e => e.List == "variationData" && Eq(Val(e.El, field), key))) { Number(v.El, field, id); changed.Add(v.Where); cars.Add(v.Key); }
            }
            if (cars.Count > 0) warnings.Add($"{text} von {string.Join(", ", cars.Distinct(Ic))}: Die Nummer war im Pack schon vergeben und wurde angepasst. Andere Autos bleiben unverändert.");
        }
        foreach (var (f, doc) in docs) if (changed.Contains(f)) VehicleConvert.SaveXml(doc, f);
        return changed.Count > 0;
    }

    static void Number(XElement item, string name, int value)
    {
        var el = Child(item, name); if (el == null) item.Add(el = new XElement(name));
        el.RemoveAll(); el.SetAttributeValue("value", value);
    }

    /// <summary>Nach dem Hochladen: der jetzige Stand gilt als Stand auf dem Server. Der nächste Export überträgt nur neue Änderungen.</summary>
    public static object Done(string sessionDir, string stamps)
    {
        var note = Path.Combine(sessionDir, PlanName); var st = Load(sessionDir);
        if (st == null || !File.Exists(note)) return new { ok = false };
        var plan = JsonSerializer.Deserialize<PlanNote>(File.ReadAllText(note)); var r = st.Resources[plan.Res];
        var times = JsonSerializer.Deserialize<List<Remote>>(stamps, Program.JsonOpts).ToDictionary(x => x.Rp, x => x);
        var index = Session.LoadIndex(sessionDir);
        var files = st.Files.Where(x => x.Value.Res == plan.Res && !plan.Gone.Contains(x.Key, Ic)).ToDictionary(x => x.Key, x => x.Value, Ic);
        foreach (var (file, home) in plan.Origins)
        {
            var (origin, rp) = (home.Origin, home.Rp); times.TryGetValue(rp, out var t);
            var e = index.FirstOrDefault(x => Eq(x.File, file));
            if (e == null) index.Add(e = new Session.IndexEntry { File = file, Source = Session.SafeName(r.Name) });
            e.Origin = origin;
            files[origin] = new Known { Res = plan.Res, Rp = rp, Size = t?.Size ?? 0, Time = t?.Time, Shared = files.TryGetValue(origin, out var k) ? k.Shared : new() };
        }
        // Wurde eine neue Meta auf dem Server in eine vorhandene eingefügt, gilt das auch hier: je Datei im Pack genau eine in der Sitzung
        var skip = plan.Skipped.Select(s => plan.Origins.Where(x => s.StartsWith(x.Key + "|", StringComparison.OrdinalIgnoreCase)).Select(x => x.Value.Origin + s[x.Key.Length..]).FirstOrDefault() ?? s).ToHashSet();
        foreach (var twins in index.Where(e => e.File.StartsWith("data/", StringComparison.OrdinalIgnoreCase) && e.Origin != null && files.ContainsKey(e.Origin)).GroupBy(e => e.Origin, Ic).Where(g => g.Count() > 1).ToList())
        {
            var into = twins.FirstOrDefault(e => !plan.Origins.ContainsKey(e.File)) ?? twins.First(); var file = Path.Combine(sessionDir, into.File);
            if (TryMeta(file) is not { } doc) continue;
            foreach (var e in twins.Where(e => e != into).ToList())
            {
                var part = Path.Combine(sessionDir, e.File);
                if (TryMeta(part) is not { } add) continue;
                foreach (var x in EntriesOf(add, null))
                {
                    var list = Child(doc.Root, x.List);
                    if (list == null) doc.Root!.Add(list = new XElement(x.El.Parent!.Name, x.El.Parent.Attributes()));
                    list.Add(new XElement(x.El));
                }
                File.Delete(part); index.Remove(e);
            }
            VehicleConvert.SaveXml(doc, file);
        }
        Session.SaveIndex(sessionDir, index);
        foreach (var o in st.Files.Where(x => x.Value.Res == plan.Res).Select(x => x.Key).ToList()) { st.Files.Remove(o); st.Entries.Remove(o); st.Rest.Remove(o); }
        foreach (var m in st.Cars.Where(c => c.Value.Res == plan.Res).Select(c => c.Key).ToList()) st.Cars.Remove(m);
        Baseline(sessionDir, st, files, skip);
        foreach (var (k, v) in plan.Labels) st.Labels[k] = v;
        Save(sessionDir, st);
        File.Delete(note);
        return new { ok = true };
    }
}
