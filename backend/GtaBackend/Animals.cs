using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Animal Studio: Tiere sind in GTA „Peds“ (.yft = Skelett, .ydd = Modell, .ytd = Texturen, .ymt = Teile/Varianten),
/// dazu ein Eintrag in der peds.meta und ein Clip-Dictionary mit idle, walk, gallop … .
///  – Neues Tier: Kopie eines GTA-Tieres unter eigenem Namen (tiere.json enthält die Einstellungen im Klartext)
///  – Eigene Animationen: Kopie des Clip-Dictionarys + Eintrag in der clip_sets.xml, fehlende Clips liefert weiter das GTA-Tier
///  – Heruntergeladene Tiere: aus peds.meta und Dateinamen erkannt
/// </summary>
public static class Animals
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------------ GTA-Tiere (Vorlagen)

    public class Template
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public string Group { get; set; }
        public string Kind { get; set; }        // quad, bird, fish, ape
        public string Dict { get; set; }
        public List<string> Archives { get; set; } = new();
        public string Meta { get; set; }
        public string ClipSet { get; set; }
        public string Getup { get; set; }
        public string Dead { get; set; }
    }

    static List<Template> templates;
    public static List<Template> All
    {
        get
        {
            if (templates != null) return templates;
            using var st = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("GtaBackend.tiere.json");
            return templates = JsonSerializer.Deserialize<List<Template>>(st, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
    }
    static Template Find(string id) => All.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static object Templates() => All.Select(t => new { id = t.Id, label = t.Label, group = t.Group, kind = t.Kind }).ToList();

    /// <summary>Vorlage aus GTA holen (einmalig, danach aus dem Zwischenspeicher).</summary>
    public static object Fetch(string gtaPath, string cacheDir, string id)
    {
        var t = Find(id) ?? throw new UserError("Dieses GTA-Tier ist nicht bekannt.");
        var d = EnsureTemplate(gtaPath, cacheDir, t);
        var (min, max, tris) = AnimalShape.Size(new[] { Path.Combine(d, t.Id + ".ydd") });
        return new { id = t.Id, dir = d, yft = Path.Combine(d, t.Id + ".yft"), ydd = Path.Combine(d, t.Id + ".ydd"), ytd = Path.Combine(d, t.Id + ".ytd"),
            anim = EnsureDict(gtaPath, cacheDir, t.Dict), length = max.Y - min.Y, height = max.Z - min.Z, triangles = tris };
    }

    static string EnsureTemplate(string gtaPath, string cacheDir, Template t)
    {
        var dir = Path.Combine(cacheDir, t.Id);
        if (new[] { ".yft", ".ydd", ".ytd", ".ymt" }.All(x => File.Exists(Path.Combine(dir, t.Id + x)))) return dir;
        Freemode.RequireGta(gtaPath);
        Program.Progress($"{t.Label} wird aus GTA gelesen …", 10);
        var teile = Path.Combine(dir, "teile");
        Textures.TryDelete(dir);
        Directory.CreateDirectory(teile);
        var rx = new Regex($@"[\\/]{Regex.Escape(t.Id)}(?:\.(yft|ydd|ytd|ymt)|[\\/]([^\\/]+\.(?:ydd|ytd)))$", RegexOptions.IgnoreCase);
        foreach (var a in t.Archives)
        {
            var file = Path.Combine(gtaPath, a);
            if (!File.Exists(file)) continue;
            foreach (var (owner, fe) in Freemode.Walk(Freemode.Archive(file)))
            {
                var m = rx.Match(fe.Path);
                if (!m.Success) continue;
                var data = Freemode.Extract(owner, fe);
                if (data == null) continue;
                File.WriteAllBytes(m.Groups[1].Success ? Path.Combine(dir, $"{t.Id}.{m.Groups[1].Value.ToLowerInvariant()}") : Path.Combine(teile, m.Groups[2].Value.ToLowerInvariant()), data);
            }
        }
        if (!File.Exists(Path.Combine(dir, t.Id + ".yft"))) throw new UserError($"„{t.Label}“ ({t.Id}) wurde in deiner GTA-Installation nicht gefunden.");
        // Hunde & Co. liegen in Einzelteilen → zu einer Datei zusammenlegen (wie bei den neueren GTA-Tieren)
        if (!File.Exists(Path.Combine(dir, t.Id + ".ydd"))) AnimalShape.MergeModels(Directory.GetFiles(teile, "*.ydd").OrderBy(x => x).ToList(), Path.Combine(dir, t.Id + ".ydd"));
        if (!File.Exists(Path.Combine(dir, t.Id + ".ytd"))) AnimalShape.MergeTextures(Directory.GetFiles(teile, "*.ytd").OrderBy(x => x).ToList(), Path.Combine(dir, t.Id + ".ytd"));
        return dir;
    }

    static readonly HashSet<string> notFound = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Animations-Datei aus GTA (neueste Fassung). null = gibt es dort nicht.</summary>
    internal static string EnsureDict(string gtaPath, string cacheDir, string dict)
    {
        if (string.IsNullOrWhiteSpace(dict) || dict.Equals("null", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(dict, @"^[\w@.\-]+$")) return null;
        dict = dict.ToLowerInvariant();
        var file = Path.Combine(cacheDir, "animationen", dict + ".ycd");
        if (File.Exists(file)) return file;
        if (notFound.Contains(dict) || string.IsNullOrEmpty(gtaPath) || !File.Exists(Path.Combine(gtaPath, "GTA5.exe")) || !Keys.Loaded) return null;
        Program.Progress($"Animationen „{dict}“ werden aus GTA gelesen …", 40);
        var dlc = Path.Combine(gtaPath, "update", "x64", "dlcpacks");
        int Num(string p) => int.TryParse(Regex.Match(p, @"patchday(\d+)", RegexOptions.IgnoreCase).Groups[1].Value, out var n) ? n : 0;
        var packs = Directory.Exists(dlc) ? Directory.GetDirectories(dlc).Select(d => Path.Combine(d, "dlc.rpf")).Where(File.Exists).ToList() : new List<string>();
        var patches = packs.Where(p => Num(p) > 0).OrderByDescending(Num).ToList();
        // Neueste zuerst: Patches überschreiben das Grundspiel, alles andere nur, wenn der Name sonst nirgends vorkommt
        byte[] Look(string rpf)
        {
            if (!File.Exists(rpf)) return null;
            foreach (var (owner, fe) in Freemode.Walk(Freemode.Archive(rpf)))
                if (fe.Name.Equals(dict + ".ycd", StringComparison.OrdinalIgnoreCase)) return Freemode.Extract(owner, fe);
            return null;
        }
        byte[] data = null;
        foreach (var rpf in patches.Append(Path.Combine(gtaPath, "x64c.rpf")).Append(Path.Combine(gtaPath, "update", "update.rpf")).Concat(packs.Except(patches)))
        {
            try { data = Look(rpf); } catch (Exception ex) { Program.Log($"{rpf}: {ex.Message}"); }
            if (data != null) break;
        }
        if (data == null) { notFound.Add(dict); return null; }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, data);
        return file;
    }

    // ------------------------------------------------------------------ Sitzung lesen

    public class Animal
    {
        public string Name { get; set; }
        public string Label { get; set; }
        public string Kind { get; set; } = "quad";
        public string Mode { get; set; }                 // addon (eigener Name), replace (GTA-Tier), nometa (Einstellungen fehlen)
        public string Base { get; set; }                 // ähnlichstes GTA-Tier
        public string BaseLabel { get; set; }
        public string Yft { get; set; }
        public string Ymt { get; set; }
        public List<string> Models { get; set; } = new();
        public List<string> Ytds { get; set; } = new();
        public bool Encrypted { get; set; }
        public long Size { get; set; }
        public float Length { get; set; }
        public float Height { get; set; }
        public float Width { get; set; }
        public int Triangles { get; set; }
        public float Scale { get; set; } = 1;
        public string Meta { get; set; }                 // Datei der peds.meta
        public string ClipSet { get; set; }
        public string Dict { get; set; }
        public string AnimFile { get; set; }             // Sitzungsdatei oder Zwischenspeicher
        public bool OwnAnims { get; set; }
        public List<object> Clips { get; set; } = new();
        public Dictionary<string, object> Roles { get; set; } = new();
        public Dictionary<string, string> Settings { get; set; }
        public int Coats { get; set; } = 1;              // Fellfarben
        public string Body { get; set; }                 // Modelldatei mit dem Körper (für den Live-Editor)
        public List<string> Problems { get; set; } = new();
    }

    static readonly Dictionary<string, string[]> IdleNames = new() { ["*"] = new[] { "idle", "standidle" } };
    static readonly Dictionary<string, string[]> WalkNames = new() { ["*"] = new[] { "walk" }, ["fish"] = new[] { "swim", "glide", "walk" } };
    static readonly Dictionary<string, string[]> RunNames = new()
    {
        ["*"] = new[] { "gallop", "run", "canter", "sprint", "trot" },
        ["fish"] = new[] { "accelerate", "swim" }, ["bird"] = new[] { "flapping", "run", "gallop" },
    };

    static string StreamDir(string s) => Path.Combine(s, "stream");
    static string Rel(string s, string f) => Path.GetRelativePath(s, f).Replace('\\', '/');
    static IEnumerable<string> DataFiles(string s) => Directory.Exists(Path.Combine(s, "data")) ? Directory.GetFiles(Path.Combine(s, "data"), "*", SearchOption.AllDirectories) : Array.Empty<string>();

    static XDocument TryXml(string f) { try { return MetaData.LoadXml(f); } catch { return null; } }
    internal static bool IsPedMeta(XDocument d) => d?.Root?.Name.LocalName == "CPedModelInfo__InitDataList";
    static bool IsClipSets(XDocument d) => d?.Root?.Name.LocalName == "fwClipSetManager";

    internal static IEnumerable<(string file, XDocument doc)> Metas(string s, Func<XDocument, bool> want)
    {
        foreach (var f in DataFiles(s).Where(f => f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            var d = TryXml(f);
            if (want(d)) yield return (f, d);
        }
    }

    internal static (string file, XDocument doc, XElement item) FindMeta(string s, string name)
    {
        foreach (var (f, d) in Metas(s, IsPedMeta))
            foreach (var it in d.Descendants("Item"))
                if (string.Equals(VehicleConvert.GetVal(it, "Name"), name, StringComparison.OrdinalIgnoreCase)) return (f, d, it);
        return default;
    }

    static (string file, XDocument doc, XElement item) FindClipSet(string s, string key)
    {
        if (string.IsNullOrEmpty(key)) return default;
        foreach (var (f, d) in Metas(s, IsClipSets))
        {
            var it = d.Root!.Element("clipSets")?.Elements("Item").FirstOrDefault(i => string.Equals(i.Attribute("key")?.Value, key, StringComparison.OrdinalIgnoreCase));
            if (it != null) return (f, d, it);
        }
        return default;
    }

    // Angaben, die nicht in GTA-Dateien stehen (Anzeigename, Größe)
    class Note { public string Label { get; set; } public float Scale { get; set; } = 1; public string Base { get; set; } }
    static string NotesFile(string s) => Path.Combine(s, "tiere.json");
    static Dictionary<string, Note> Notes(string s)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Note>>(File.ReadAllText(NotesFile(s))); } catch { return new(); }
    }
    static void SetNote(string s, string name, Note n)
    {
        var all = Notes(s);
        if (n == null) all.Remove(name); else all[name] = n;
        File.WriteAllText(NotesFile(s), JsonSerializer.Serialize(all));
    }

    static readonly string[] Editable = { "PedCapsuleName", "RelationshipGroup", "DecisionMakerName", "Personality", "CombatInfo", "AnimalAudioObject", "DefaultBrawlingStyle", "DefaultUnarmedWeapon" };

    static List<string> PedNames(string s)
    {
        var stream = StreamDir(s);
        if (!Directory.Exists(stream)) return new();
        var yft = Directory.GetFiles(stream, "*.yft").Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()).ToList();
        var ydd = Directory.GetFiles(stream, "*.ydd").Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()).ToList();
        var metas = Metas(s, IsPedMeta).SelectMany(x => x.doc.Descendants("Item").Select(i => VehicleConvert.GetVal(i, "Name")?.ToLowerInvariant())).Where(x => x != null).ToHashSet();
        return yft.Where(n => ydd.Contains(n) || metas.Contains(n) || Find(n) != null || ydd.Any(y => y.StartsWith(n + "^"))).Distinct().OrderBy(x => x).ToList();
    }

    public static object Analyze(string sessionDir, string gtaPath, string cacheDir)
    {
        Directory.CreateDirectory(StreamDir(sessionDir));
        var warnings = new List<string>();
        var list = new List<Animal>();
        foreach (var n in PedNames(sessionDir))
        {
            try { list.Add(Read(sessionDir, n, gtaPath, cacheDir)); }
            catch (Exception ex) { warnings.Add($"{n}: {ex.Message}"); Program.Log(ex.ToString()); }
        }
        var used = list.SelectMany(a => a.Models.Concat(a.Ytds).Append(a.Yft).Append(a.Ymt).Append(a.AnimFile)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var other = Directory.GetFiles(StreamDir(sessionDir)).Select(f => Rel(sessionDir, f)).Where(f => !used.Contains(f)).OrderBy(x => x).ToList();
        return new { animals = list, other, warnings };
    }

    static Animal Read(string s, string name, string gtaPath, string cacheDir)
    {
        var stream = StreamDir(s);
        var a = new Animal { Name = name, Yft = $"stream/{name}.yft" };
        var note = Notes(s).GetValueOrDefault(name);
        var gta = Find(name);
        bool Mine(string f) { var n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant(); return n == name || n.StartsWith(name + "^"); }
        a.Models = Directory.GetFiles(stream, "*.ydd").Where(Mine).Select(f => Rel(s, f)).OrderBy(x => x).ToList();
        a.Ytds = Directory.GetFiles(stream, "*.ytd").Where(Mine).Select(f => Rel(s, f)).OrderBy(x => x).ToList();
        a.Ymt = DataFiles(s).Concat(Directory.GetFiles(stream)).Where(f => Path.GetFileName(f).Equals(name + ".ymt", StringComparison.OrdinalIgnoreCase)).Select(f => Rel(s, f)).FirstOrDefault();
        a.Encrypted = a.Models.Append(a.Yft).Any(f => Session.IsEncrypted(s, f));
        a.Size = a.Models.Concat(a.Ytds).Append(a.Yft).Sum(f => Session.Size(s, f));

        var (mf, _, item) = FindMeta(s, name);
        if (item != null)
        {
            a.Mode = "addon";
            a.Meta = Rel(s, mf);
            a.ClipSet = VehicleConvert.GetVal(item, "MovementClipSet");
            a.Dict = VehicleConvert.GetVal(item, "ClipDictionaryName");
            a.Settings = Editable.ToDictionary(k => char.ToLowerInvariant(k[0]) + k[1..], k => VehicleConvert.GetVal(item, k) ?? "");
        }
        else if (gta != null)
        {
            a.Mode = "replace";
            a.ClipSet = gta.ClipSet; a.Dict = gta.Dict;
        }
        else
        {
            a.Mode = "nometa";
            a.Problems.Add("Der Eintrag in der peds.meta fehlt – ohne ihn kennt das Spiel dieses Tier nicht. Bitte „Einstellungen ergänzen“.");
        }
        // Passendes GTA-Tier: gemerkt, gleicher Name, gleiche Bewegungen oder gleicher Gesichts-Ausdruck
        var expr = item == null ? null : VehicleConvert.GetVal(item, "ExpressionName");
        // Eigene Clip-Sets nennen in fallbackId das GTA-Tier, von dem sie abstammen
        var set = FindClipSet(s, a.ClipSet).item;
        var from = set?.Element("fallbackId")?.Value?.Trim() is { Length: > 0 } fb ? fb : a.ClipSet;
        var same = All.Where(t => t.ClipSet.Equals(from, StringComparison.OrdinalIgnoreCase)).ToList();
        if (same.Count == 0) same = All.Where(t => t.Dict.Equals(a.Dict, StringComparison.OrdinalIgnoreCase)).ToList();
        if (same.Count == 0) same = All;
        var tpl = Find(note?.Base ?? "") ?? gta ?? same.FirstOrDefault(t => t.Id.Equals(expr, StringComparison.OrdinalIgnoreCase)) ?? (same == All ? null : same[0]);
        a.Base = tpl?.Id; a.BaseLabel = tpl?.Label;
        a.Kind = tpl?.Kind ?? "quad";
        var type = item == null ? "animal" : VehicleConvert.GetVal(item, "Pedtype") ?? "";
        // Der Schimpanse gilt in GTA selbst als Person
        if (a.Kind != "ape" && !type.Equals("animal", StringComparison.OrdinalIgnoreCase)) a.Problems.Add($"Laut peds.meta ist das kein Tier, sondern „{type}“ (Person). Dafür gibt es das Ped Studio (Figuren).");
        a.Label = note?.Label ?? gta?.Label ?? name;
        a.Scale = note?.Scale ?? 1;

        // Animationen: eigene Clip-Sets des Pakets gehen vor
        var own = set?.Element("clipDictionaryName")?.Value?.Trim();
        if (!string.IsNullOrEmpty(own)) a.Dict = own;
        if (a.Mode == "nometa") a.Dict = null;
        if (!string.IsNullOrEmpty(a.Dict))
        {
            a.Dict = a.Dict.ToLowerInvariant();
            var local = $"stream/{a.Dict}.ycd";
            if (File.Exists(Path.Combine(s, local))) { a.AnimFile = local; a.OwnAnims = true; }
            else
            {
                var dict = tpl != null && tpl.Kind == "ape" && a.ClipSet.Equals(tpl.ClipSet, StringComparison.OrdinalIgnoreCase) ? tpl.Dict : a.Dict;
                a.AnimFile = EnsureDict(gtaPath, cacheDir, dict);
                if (a.AnimFile != null) a.Dict = dict;
            }
        }
        if (a.AnimFile != null)
        {
            try
            {
                var clips = Animations.Load(Path.IsPathRooted(a.AnimFile) ? a.AnimFile : Path.Combine(s, a.AnimFile)).ClipMapEntries
                    .Where(c => c?.Clip != null).Select(c => c.Clip).OrderBy(c => Animations.ShortName(c.Name), StringComparer.OrdinalIgnoreCase).ToList();
                a.Clips = clips.Select(Animations.ClipInfo).ToList();
                object Pick(Dictionary<string, string[]> names)
                {
                    foreach (var n in names.GetValueOrDefault(a.Kind) ?? names["*"])
                    {
                        var c = clips.FirstOrDefault(x => Animations.ShortName(x.Name).Equals(n, StringComparison.OrdinalIgnoreCase));
                        if (c != null) return new { id = c.Hash.Hash.ToString(Inv), name = n, duration = Animations.ClipDuration(c) };
                    }
                    return null;
                }
                a.Roles["idle"] = Pick(IdleNames); a.Roles["walk"] = Pick(WalkNames); a.Roles["run"] = Pick(RunNames);
                foreach (var (k, t) in new[] { ("idle", "Stehen (idle)"), ("walk", a.Kind == "fish" ? "Schwimmen (swim)" : "Laufen (walk)"), ("run", a.Kind == "bird" ? "Fliegen (flapping)" : a.Kind == "fish" ? "Schnell schwimmen (accelerate)" : "Rennen (gallop/run)") })
                    if (a.Roles[k] == null) a.Problems.Add($"Die Animation „{t}“ fehlt in {a.Dict}.ycd.");
            }
            catch (Exception ex) { a.Problems.Add($"Animationen: {ex.Message}"); }
        }
        else if (a.Mode != "nometa") a.Problems.Add($"Die Animations-Datei „{a.Dict}“ liegt weder im Paket noch in deiner GTA-Installation. Lauf-, Renn- und Steh-Animation können so nicht geprüft werden.");

        if (a.Models.Count == 0) a.Problems.Add("Das Modell (.ydd) fehlt.");
        else if (!a.Encrypted)
        {
            var (min, max, tris) = AnimalShape.Size(a.Models.Select(f => Path.Combine(s, f)));
            a.Width = max.X - min.X; a.Length = max.Y - min.Y; a.Height = max.Z - min.Z; a.Triangles = tris;
        }
        a.Body = a.Models.FirstOrDefault(f => f.Contains("^head", StringComparison.OrdinalIgnoreCase)) ?? a.Models.FirstOrDefault();
        a.Coats = CoatCount(s, a);
        if (a.Ytds.Count == 0) a.Problems.Add("Die Texturdatei (.ytd) fehlt.");
        if (a.Ymt == null && a.Mode != "replace") a.Problems.Add("Die Teile-Liste (.ymt) fehlt – ohne sie bleibt das Tier im Spiel oft unsichtbar.");
        return a;
    }

    // ------------------------------------------------------------------ Neues Tier

    static string CheckName(string sessionDir, string name)
    {
        name = (name ?? "").Trim().ToLowerInvariant();
        if (!Regex.IsMatch(name, @"^[a-z][a-z0-9_]{2,39}$")) throw new UserError("Bitte einen Namen mit 3–40 Zeichen eingeben: nur Kleinbuchstaben, Zahlen und _ (vorne ein Buchstabe).");
        if (Find(name) != null) throw new UserError($"„{name}“ heißt schon ein GTA-Tier. Bitte einen eigenen Namen wählen, z. B. {name}_neu.");
        if (File.Exists(Path.Combine(StreamDir(sessionDir), name + ".yft"))) throw new UserError($"„{name}“ gibt es in diesem Paket schon.");
        return name;
    }

    public static object New(string sessionDir, string gtaPath, string cacheDir, string template, string name, string label, float scale, string backupDir)
    {
        var t = Find(template) ?? throw new UserError("Bitte ein GTA-Tier als Vorlage wählen.");
        name = CheckName(sessionDir, name);
        CheckScale(scale);
        var dir = EnsureTemplate(gtaPath, cacheDir, t);
        var stream = StreamDir(sessionDir);
        Directory.CreateDirectory(stream);
        foreach (var x in new[] { ".yft", ".ydd", ".ytd", ".ymt" }) File.Copy(Path.Combine(dir, t.Id + x), Path.Combine(stream, name + x), true);
        AnimalShape.RenameYft(Path.Combine(stream, name + ".yft"), name);
        AddMeta(sessionDir, name, t);
        SetNote(sessionDir, name, new Note { Label = string.IsNullOrWhiteSpace(label) ? name : label.Trim(), Base = t.Id });
        if (Math.Abs(scale - 1) > 0.001f) Scale(sessionDir, gtaPath, cacheDir, name, scale, backupDir);
        return new { name };
    }

    /// <summary>GTA-Tier unter seinem Originalnamen bearbeiten: ersetzt es im ganzen Spiel.</summary>
    public static object EditOriginal(string sessionDir, string gtaPath, string cacheDir, string template)
    {
        var t = Find(template) ?? throw new UserError("Bitte ein GTA-Tier wählen.");
        var dir = EnsureTemplate(gtaPath, cacheDir, t);
        var stream = StreamDir(sessionDir);
        Directory.CreateDirectory(stream);
        if (File.Exists(Path.Combine(stream, t.Id + ".yft"))) throw new UserError($"„{t.Label}“ ist schon geöffnet.");
        File.Copy(Path.Combine(dir, t.Id + ".yft"), Path.Combine(stream, t.Id + ".yft"));
        var teile = Path.Combine(dir, "teile");
        var parts = Directory.Exists(teile) ? Directory.GetFiles(teile) : Array.Empty<string>();
        // In Einzelteilen gestreamte Tiere müssen auch als Ersatz Einzelteile bleiben: „a_c_husky^head_000_r.ydd“
        if (parts.Length > 0) foreach (var p in parts) File.Copy(p, Path.Combine(stream, $"{t.Id}^{Path.GetFileName(p)}"), true);
        else foreach (var x in new[] { ".ydd", ".ytd" }) File.Copy(Path.Combine(dir, t.Id + x), Path.Combine(stream, t.Id + x), true);
        SetNote(sessionDir, t.Id, new Note { Label = t.Label, Base = t.Id });
        return new { name = t.Id };
    }

    static void AddMeta(string s, string name, Template t)
    {
        var item = XElement.Parse(t.Meta);
        VehicleConvert.SetVal(item, "Name", name);
        item.Element("IsStreamedGfx")?.SetAttributeValue("value", "false");   // alles in einer Datei
        var (file, doc) = Metas(s, IsPedMeta).FirstOrDefault();
        if (doc == null)
        {
            file = Path.Combine(s, "data", "peds.meta");
            doc = new XDocument(new XElement("CPedModelInfo__InitDataList", new XElement("residentTxd", "comp_peds_generic"), new XElement("residentAnims"),
                new XElement("InitDatas"), new XElement("txdRelationships"), new XElement("multiTxdRelationships")));
        }
        var list = doc.Root!.Element("InitDatas");
        if (list == null) { list = new XElement("InitDatas"); doc.Root.Add(list); }
        list.Add(item);
        VehicleConvert.SaveXml(doc, file);
    }

    /// <summary>Heruntergeladenes Tier ohne peds.meta: Einstellungen eines GTA-Tieres übernehmen.</summary>
    public static object Complete(string sessionDir, string gtaPath, string cacheDir, string name, string template)
    {
        var t = Find(template) ?? throw new UserError("Bitte wählen, wie welches GTA-Tier es sich verhalten soll.");
        if (FindMeta(sessionDir, name).item == null) AddMeta(sessionDir, name, t);
        bool split = Directory.GetFiles(StreamDir(sessionDir), name + "^*.ydd").Length > 0;
        if (split)
        {
            var (f, d, it) = FindMeta(sessionDir, name);
            it.Element("IsStreamedGfx")?.SetAttributeValue("value", "true");
            VehicleConvert.SaveXml(d, f);
        }
        var n = Notes(sessionDir).GetValueOrDefault(name) ?? new Note { Label = name };
        n.Base = t.Id;
        SetNote(sessionDir, name, n);
        string hint = null;
        if (!DataFiles(sessionDir).Concat(Directory.GetFiles(StreamDir(sessionDir))).Any(f => Path.GetFileName(f).Equals(name + ".ymt", StringComparison.OrdinalIgnoreCase)))
        {
            File.Copy(Path.Combine(EnsureTemplate(gtaPath, cacheDir, t), t.Id + ".ymt"), Path.Combine(StreamDir(sessionDir), name + ".ymt"));
            hint = $"Die Teile-Liste (.ymt) wurde von „{t.Label}“ übernommen. Sie passt nur, wenn das Modell genauso aufgebaut ist.";
        }
        return new { name, hint };
    }

    // ------------------------------------------------------------------ Eigene Animationen

    static string OwnDictName(string name) => $"creatures@{name}@move";

    /// <summary>Animationen des GTA-Tieres als eigene, bearbeitbare Datei ins Paket legen.</summary>
    public static object OwnAnims(string sessionDir, string gtaPath, string cacheDir, string name)
    {
        var a = Read(sessionDir, name, gtaPath, cacheDir);
        if (a.OwnAnims) return new { file = a.AnimFile };
        if (a.Mode == "nometa") throw new UserError("Bitte zuerst die Einstellungen ergänzen (peds.meta).");
        if (a.AnimFile == null) throw new UserError($"Die Animationen „{a.Dict}“ konnten nicht aus GTA gelesen werden. Bitte in den Einstellungen den GTA-V-Ordner prüfen.");
        if (a.Mode == "replace")
        {
            // Ersatz: gleiche Datei unter gleichem Namen
            File.Copy(a.AnimFile, Path.Combine(StreamDir(sessionDir), a.Dict + ".ycd"), true);
            return new { file = $"stream/{a.Dict}.ycd" };
        }
        var dict = OwnDictName(name);
        File.Copy(a.AnimFile, Path.Combine(StreamDir(sessionDir), dict + ".ycd"), true);
        AddClipSet(sessionDir, name, dict, a.ClipSet, Find(a.Base ?? ""));
        var (f, d, it) = FindMeta(sessionDir, name);
        VehicleConvert.SetVal(it, "ClipDictionaryName", dict);
        VehicleConvert.SetVal(it, "MovementClipSet", name);
        VehicleConvert.SaveXml(d, f);
        return new { file = $"stream/{dict}.ycd" };
    }

    static readonly (string role, Dictionary<string, string[]> names)[] RoleNames = { ("idle", IdleNames), ("walk", WalkNames), ("run", RunNames) };

    /// <summary>Fehlende Steh-, Lauf- oder Renn-Animation vom passenden GTA-Tier ergänzen.</summary>
    public static object FillAnims(string sessionDir, string gtaPath, string cacheDir, string name, string backupDir)
    {
        var a = Read(sessionDir, name, gtaPath, cacheDir);
        var t = Find(a.Base ?? "") ?? throw new UserError("Bitte zuerst bei „Verhalten“ oder „Einstellungen ergänzen“ ein passendes GTA-Tier wählen.");
        var src = EnsureDict(gtaPath, cacheDir, t.Dict) ?? throw new UserError($"Die Animationen von „{t.Label}“ konnten nicht aus GTA gelesen werden.");
        var added = new List<string>();
        if (a.AnimFile == null)
        {
            // gar keine Animations-Datei gefunden: die des GTA-Tieres komplett übernehmen
            if (string.IsNullOrEmpty(a.Dict)) throw new UserError("Bitte zuerst die Einstellungen ergänzen (peds.meta).");
            File.Copy(src, Path.Combine(StreamDir(sessionDir), a.Dict + ".ycd"), true);
            return new { added = new[] { "alle" }, from = t.Label };
        }
        var own = Str(OwnAnims(sessionDir, gtaPath, cacheDir, name), "file");
        var tmp = "stream/vorlage_" + Guid.NewGuid().ToString("N")[..6] + ".ycd";
        File.Copy(src, Path.Combine(sessionDir, tmp));
        try
        {
            var clips = Animations.Load(src).ClipMapEntries.Where(c => c?.Clip != null).Select(c => c.Clip).ToList();
            foreach (var (role, names) in RoleNames.Where(x => a.Roles[x.role] == null))
            {
                var c = (names.GetValueOrDefault(t.Kind) ?? names["*"]).Select(n => clips.FirstOrDefault(x => Animations.ShortName(x.Name).Equals(n, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(x => x != null);
                if (c == null) continue;
                var n = Animations.ShortName(c.Name);
                Animations.CopyClip(sessionDir, tmp, c.Hash.Hash.ToString(Inv), own, n, backupDir);
                added.Add(n);
            }
        }
        finally { File.Delete(Path.Combine(sessionDir, tmp)); }
        return new { added, from = t.Label };
    }

    // ------------------------------------------------------------------ Fellfarben

    // GTA legt Varianten als head_diff_000_a_whi, _b_whi, _c_whi … ab und würfelt beim Erscheinen eine aus
    static readonly Regex Coat = new(@"^(?<teil>.+_diff_\d{3}_)(?<v>[a-z])(?<rest>_\w+)?$", RegexOptions.IgnoreCase);

    static List<(string file, Textures.Container c, Texture tex, Match m)> Coats(string s, Animal a) =>
        a.Ytds.Select(f => Path.Combine(s, f)).SelectMany(f => { var c = Textures.Open(f); return Textures.TexList(c).Select(t => (f, c, t, Coat.Match(t.Name ?? ""))); })
            .Where(x => x.Item4.Success).ToList();

    static int CoatCount(string s, Animal a)
    {
        try { return Math.Max(1, Coats(s, a).GroupBy(x => x.m.Groups["teil"].Value.ToLowerInvariant()).Select(g => g.Count()).DefaultIfEmpty(1).Max()); }
        catch (Exception ex) { Program.Log($"Fellfarben: {ex.Message}"); return 1; }
    }

    /// <summary>Aussehen der ersten Fellfarbe auf alle anderen übertragen (sonst erscheint zufällig ein altes Fell).</summary>
    public static object SameCoat(string sessionDir, string name, string backupDir)
    {
        var a = Read(sessionDir, name, null, Path.Combine(sessionDir, "-"));
        var all = Coats(sessionDir, a);
        var changed = new List<string>();
        var write = new Dictionary<string, (Textures.Container c, List<Texture> list)>();
        foreach (var g in all.GroupBy(x => x.m.Groups["teil"].Value.ToLowerInvariant()))
        {
            var first = g.OrderBy(x => x.m.Groups["v"].Value.ToLowerInvariant()).First();
            foreach (var o in g.Where(x => x.tex != first.tex))
            {
                if (!write.TryGetValue(o.file, out var w)) write[o.file] = w = (o.c, Textures.TexList(o.c));
                // Frisch einlesen: jede Datei braucht ihr eigenes Textur-Objekt
                var copy = Textures.TexList(Textures.Open(first.file)).First(t => t.Name == first.tex.Name);
                copy.Name = o.tex.Name;
                copy.NameHash = JenkHash.GenHash(copy.Name.ToLowerInvariant());
                w.list[w.list.FindIndex(t => t.Name == o.tex.Name)] = copy;
                changed.Add(copy.Name);
            }
        }
        foreach (var (_, w) in write) Textures.Write(w.c, w.list, backupDir);
        return new { changed };
    }

    /// <summary>3D-Modell mit Skelett für die Vorschau.</summary>
    public static object Rig(string sessionDir, string name, string outFile)
    {
        var a = Read(sessionDir, name, null, Path.Combine(sessionDir, "-"));
        if (a.Encrypted) throw new UserError("Das Tier ist verschlüsselt (Escrow) und kann nicht angezeigt werden.");
        if (a.Models.Count == 0) throw new UserError("Das Modell (.ydd) fehlt.");
        string P(string f) => Path.Combine(sessionDir, f);
        return Model3D.ExportRig(P(a.Yft), a.Models.Select(P).ToList(), a.Models.Select(_ => "").Concat(a.Ytds.Select(P)).ToList(), outFile);
    }

    static void AddClipSet(string s, string key, string dict, string fallback, Template t)
    {
        var (file, doc) = Metas(s, IsClipSets).FirstOrDefault();
        if (doc == null)
        {
            file = Path.Combine(s, "data", "clip_sets.xml");
            doc = new XDocument(new XElement("fwClipSetManager", new XElement("clipSets"), new XElement("clipDictionaryMetadatas")));
        }
        XElement List(string n) { var e = doc.Root!.Element(n); if (e == null) { e = new XElement(n); doc.Root.Add(e); } return e; }
        List("clipSets").Elements("Item").Where(i => string.Equals(i.Attribute("key")?.Value, key, StringComparison.OrdinalIgnoreCase)).Remove();
        bool getup = t?.Dead != null;
        // Clips, die in der eigenen Datei fehlen, holt das Spiel beim GTA-Tier (fallbackId)
        var set = new XElement("Item", new XAttribute("type", getup ? "fwClipSetWithGetup" : "fwClipSet"), new XAttribute("key", key),
            new XElement("fallbackId", fallback), new XElement("clipDictionaryName", dict), new XElement("clipItems"), new XElement("moveNetworkFlags"));
        if (getup) set.Add(new XElement("GetupSet", t.Getup ?? ""), new XElement("DeadBlendOutSet", t.Dead),
            new XElement("AllowAnimatedDeadFall", new XAttribute("value", "false")), new XElement("AnimatedDeadFallSet"));
        List("clipSets").Add(set);
        var md = List("clipDictionaryMetadatas");
        md.Elements("Item").Where(i => string.Equals(i.Attribute("key")?.Value, dict, StringComparison.OrdinalIgnoreCase)).Remove();
        md.Add(new XElement("Item", new XAttribute("key", dict), new XElement("streamingPolicy", "SP_STREAMING"), new XElement("memoryGroup", "MG_Creature"), new XElement("streamingPriority", "SP_Medium")));
        VehicleConvert.SaveXml(doc, file);
    }

    // ------------------------------------------------------------------ Bearbeiten

    static void CheckScale(float k)
    {
        if (!(k >= 0.2f && k <= 5f)) throw new UserError("Die Größe muss zwischen 20 % und 500 % liegen.");
    }

    public static object Scale(string sessionDir, string gtaPath, string cacheDir, string name, float factor, string backupDir)
    {
        CheckScale(factor);
        var a = Read(sessionDir, name, gtaPath, cacheDir);
        if (a.Encrypted) throw new UserError("Das Tier ist verschlüsselt (Escrow) und kann nicht bearbeitet werden.");
        if (a.Mode == "replace") throw new UserError("Die Größe geht nur bei eigenen Tieren, weil sich beim Ersetzen mehrere GTA-Tiere dieselben Animationen teilen. Bitte „Neues Tier“ mit diesem Tier als Vorlage anlegen.");
        Program.Progress("Animationen werden angepasst …", 20);
        var anim = Str(OwnAnims(sessionDir, gtaPath, cacheDir, name), "file");
        var files = a.Models.Append(a.Yft).Append(anim).Select(f => Path.Combine(sessionDir, f)).ToList();
        foreach (var f in files) Session.Backup(f, backupDir);
        // Erst alles in Kopien rechnen: schlägt ein Teil fehl, bleibt das Tier, wie es war
        var tmp = Path.Combine(sessionDir, "groesse-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            foreach (var f in files)
            {
                var c = Path.Combine(tmp, Path.GetFileName(f));
                File.Copy(f, c);
                if (f.EndsWith(".ycd")) AnimalShape.ScaleAnimations(c, factor);
                else if (f.EndsWith(".yft")) { Program.Progress("Skelett wird angepasst …", 50); AnimalShape.ScaleSkeleton(c, factor, Path.Combine(tmp, "yft")); }
                else { Program.Progress("Modell wird angepasst …", 80); AnimalShape.ScaleModel(c, factor); }
            }
            foreach (var f in files) File.Copy(Path.Combine(tmp, Path.GetFileName(f)), f, true);
        }
        finally { Textures.TryDelete(tmp); }
        var n = Notes(sessionDir).GetValueOrDefault(name) ?? new Note { Label = a.Label, Base = a.Base };
        n.Scale *= factor;
        SetNote(sessionDir, name, n);
        return new { name, scale = n.Scale };
    }

    static string Str(object o, string prop) => (string)o.GetType().GetProperty(prop)!.GetValue(o);

    public static object Rename(string sessionDir, string name, string newName, string label, string backupDir)
    {
        var note = Notes(sessionDir).GetValueOrDefault(name) ?? new Note();
        if (!string.IsNullOrWhiteSpace(label)) note.Label = label.Trim();
        newName = (newName ?? "").Trim().ToLowerInvariant();
        if (newName == name || newName == "") { SetNote(sessionDir, name, note); return new { name }; }
        if (Find(name) != null && FindMeta(sessionDir, name).item == null) throw new UserError("Ein ersetztes GTA-Tier muss seinen Namen behalten. Für einen eigenen Namen bitte „Neues Tier“ verwenden.");
        newName = CheckName(sessionDir, newName);
        var stream = StreamDir(sessionDir);
        if (Session.IsEncrypted(sessionDir, $"stream/{name}.yft")) throw new UserError("Das Tier ist verschlüsselt (Escrow) und kann nicht umbenannt werden.");
        Session.Backup(Path.Combine(stream, name + ".yft"), backupDir);
        AnimalShape.RenameYft(Path.Combine(stream, name + ".yft"), newName);
        foreach (var f in Directory.GetFiles(stream).Concat(DataFiles(sessionDir).Where(f => f.EndsWith(".ymt", StringComparison.OrdinalIgnoreCase))))
        {
            var n = Path.GetFileName(f);
            if (n.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase) || n.StartsWith(name + "^", StringComparison.OrdinalIgnoreCase))
                File.Move(f, Path.Combine(Path.GetDirectoryName(f)!, newName + n[name.Length..]));
        }
        var (mf, md, item) = FindMeta(sessionDir, name);
        if (item != null)
        {
            VehicleConvert.SetVal(item, "Name", newName);
            var (cf, cd, set) = FindClipSet(sessionDir, name);
            var old = set?.Element("clipDictionaryName")?.Value?.Trim();
            if (set != null && string.Equals(old, OwnDictName(name), StringComparison.OrdinalIgnoreCase))
            {
                var dict = OwnDictName(newName);
                set.SetAttributeValue("key", newName);
                set.Element("clipDictionaryName")!.Value = dict;
                cd.Root!.Element("clipDictionaryMetadatas")?.Elements("Item").FirstOrDefault(i => string.Equals(i.Attribute("key")?.Value, old, StringComparison.OrdinalIgnoreCase))?.SetAttributeValue("key", dict);
                VehicleConvert.SaveXml(cd, cf);
                var ycd = Path.Combine(stream, OwnDictName(name) + ".ycd");
                if (File.Exists(ycd)) File.Move(ycd, Path.Combine(stream, dict + ".ycd"));
                VehicleConvert.SetVal(item, "MovementClipSet", newName);
                VehicleConvert.SetVal(item, "ClipDictionaryName", dict);
            }
            VehicleConvert.SaveXml(md, mf);
        }
        SetNote(sessionDir, name, null);
        SetNote(sessionDir, newName, note);
        return new { name = newName };
    }

    public static object Delete(string sessionDir, string name, string backupDir)
    {
        var stream = StreamDir(sessionDir);
        foreach (var f in Directory.GetFiles(stream).Concat(DataFiles(sessionDir).Where(f => f.EndsWith(".ymt", StringComparison.OrdinalIgnoreCase))).ToList())
        {
            var n = Path.GetFileName(f);
            if (!n.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase) && !n.StartsWith(name + "^", StringComparison.OrdinalIgnoreCase) && !n.Equals(OwnDictName(name) + ".ycd", StringComparison.OrdinalIgnoreCase)) continue;
            Session.Backup(f, backupDir);
            File.Delete(f);
        }
        var (mf, md, item) = FindMeta(sessionDir, name);
        if (item != null) { item.Remove(); VehicleConvert.SaveXml(md, mf); }
        var (cf, cd, set) = FindClipSet(sessionDir, name);
        if (set != null)
        {
            set.Remove();
            cd.Root!.Element("clipDictionaryMetadatas")?.Elements("Item").Where(i => string.Equals(i.Attribute("key")?.Value, OwnDictName(name), StringComparison.OrdinalIgnoreCase)).Remove();
            VehicleConvert.SaveXml(cd, cf);
        }
        SetNote(sessionDir, name, null);
        return new { name };
    }

    /// <summary>Verhalten, Kampf, Geräusche und Kollisionsgröße von einem GTA-Tier übernehmen – Aussehen und Animationen bleiben.</summary>
    public static object Behaviour(string sessionDir, string name, string template, string capsule)
    {
        var (f, d, it) = FindMeta(sessionDir, name);
        if (it == null) throw new UserError("Dieses Tier hat keinen eigenen Eintrag in der peds.meta – sein Verhalten kommt aus GTA.");
        void Copy(Template t, params string[] keys)
        {
            var src = XElement.Parse(t.Meta);
            foreach (var k in keys) if (VehicleConvert.GetVal(src, k) is { } v) VehicleConvert.SetVal(it, k, v);
        }
        if (!string.IsNullOrEmpty(template))
            Copy(Find(template) ?? throw new UserError("Unbekanntes GTA-Tier."), "RelationshipGroup", "DecisionMakerName", "Personality", "CombatInfo", "AnimalAudioObject", "DefaultBrawlingStyle", "DefaultUnarmedWeapon", "TaskDataName", "PerceptionInfo", "VfxInfoName");
        if (!string.IsNullOrEmpty(capsule)) Copy(Find(capsule) ?? throw new UserError("Unbekanntes GTA-Tier."), "PedCapsuleName");
        VehicleConvert.SaveXml(d, f);
        return new { name };
    }

    // ------------------------------------------------------------------ Blender

    public static object PrepareBlender(string sessionDir, string name, string workDir)
    {
        var a = Read(sessionDir, name, null, Path.Combine(sessionDir, "-"));
        if (a.Encrypted) throw new UserError("Das Tier ist verschlüsselt (Escrow) und kann nicht bearbeitet werden.");
        if (a.Models.Count == 0) throw new UserError("Das Modell (.ydd) fehlt.");
        Textures.TryDelete(workDir);
        var tex = Path.Combine(workDir, name);
        Directory.CreateDirectory(tex);
        var ydd = Path.Combine(workDir, name + ".ydd");
        AnimalShape.MergeModels(a.Models.Select(f => Path.Combine(sessionDir, f)).ToList(), ydd);
        var yft = Path.Combine(workDir, name + ".yft");
        File.Copy(Path.Combine(sessionDir, a.Yft), yft, true);
        int n = BlenderTextures.Provide(sessionDir, a.Ytds, tex, ydd);
        return new { ydd, yft, textures = n };
    }

    public static object ApplyBlender(string sessionDir, string name, string exportDir, bool own, string backupDir)
    {
        var a = Read(sessionDir, name, null, Path.Combine(sessionDir, "-"));
        var f = Directory.Exists(exportDir) ? Directory.GetFiles(exportDir, "*.ydd", SearchOption.AllDirectories).FirstOrDefault(x => Path.GetFileNameWithoutExtension(x).Equals(name, StringComparison.OrdinalIgnoreCase)) : null;
        if (f == null) throw new UserError($"Blender hat keine {name}.ydd exportiert.");
        var targets = a.Models.Select(m => Path.Combine(sessionDir, m)).ToList();
        CheckParts(f, targets);
        var pics = new BlenderTextures(sessionDir, exportDir, a.Ytds, backupDir);
        foreach (var t in targets) pics.Remember(t);
        if (targets.Count == 1) { Session.Backup(targets[0], backupDir); File.Copy(f, targets[0], true); }
        else targets = AnimalShape.SplitModels(f, targets, backupDir);
        pics.Apply(targets);
        // Eigenes Modell = neue UVs: die übrigen Fellfarben des GTA-Tieres passen nicht mehr darauf
        if (own) SameCoat(sessionDir, name, backupDir);
        try { File.Delete(f); } catch { }
        return new { applied = targets.Select(Path.GetFileName).ToList(), textures = pics.Textures, changed = pics.Changed, warnings = pics.Warnings };
    }

    /// <summary>Die Teile-Liste (.ymt) nennt head, uppr, lowr … – fehlt eines im Modell, stürzt das Spiel leicht ab.</summary>
    static void CheckParts(string exported, List<string> old)
    {
        static HashSet<uint> Hashes(string f) { var y = new YddFile(); y.Load(File.ReadAllBytes(f)); return (y.DrawableDict?.Hashes ?? Array.Empty<uint>()).ToHashSet(); }
        var now = Hashes(exported);
        var missing = old.SelectMany(Hashes).Distinct().Where(h => !now.Contains(h)).ToList();
        if (missing.Count == 0) return;
        var names = new[] { "head", "berd", "hair", "uppr", "lowr", "hand", "feet", "teef", "accs", "task", "decl", "jbib" }
            .SelectMany(c => Enumerable.Range(0, 4).SelectMany(i => new[] { "u", "r" }.Select(x => $"{c}_{i:000}_{x}"))).ToDictionary(n => JenkHash.GenHash(n));
        throw new UserError("In Blender fehlen Teile des Tieres: " + string.Join(", ", missing.Select(h => names.GetValueOrDefault(h, $"hash_{h:X8}")))
            + ". Bitte rückgängig machen – Teile dürfen klein oder leer aussehen, aber nicht gelöscht oder umbenannt werden.");
    }

    // ------------------------------------------------------------------ FiveM-Export

    public static object Export(string sessionDir, string gtaPath, string cacheDir, string outDir, string resourceName, bool testCommand)
    {
        var safe = ExportMerge.ResName(string.IsNullOrWhiteSpace(resourceName) ? "tiere" : resourceName);
        var animals = PedNames(sessionDir).Select(n => Read(sessionDir, n, gtaPath, cacheDir)).ToList();
        if (animals.Count == 0) throw new UserError("Es gibt kein Tier zum Exportieren.");
        var bad = animals.Where(a => a.Mode == "nometa").ToList();
        if (bad.Count > 0) throw new UserError($"„{bad[0].Name}“ hat noch keinen Eintrag in der peds.meta. Bitte beim Tier auf „Einstellungen ergänzen“ klicken.");
        // Jedes Tier braucht mindestens Stehen, Laufen und Rennen
        var stiff = animals.Where(a => a.Mode == "addon" && a.AnimFile != null && a.Roles.Values.Any(r => r == null)).ToList();
        if (stiff.Count > 0) throw new UserError($"„{stiff[0].Label}“: {string.Join(" ", stiff[0].Problems.Where(p => p.StartsWith("Die Animation „")))} Jedes Tier braucht mindestens eine Steh-, eine Lauf- und eine Renn-Animation.");

        var root = Path.Combine(outDir, safe);
        if (Directory.Exists(root))
        {
            if (Directory.EnumerateFileSystemEntries(root).Any() && !File.Exists(Path.Combine(root, "fxmanifest.lua")))
                throw new UserError($"Der Ordner {root} existiert schon und ist keine FiveM-Resource. Bitte einen anderen Namen wählen.");
            Directory.Delete(root, true);
        }
        var stream = Path.Combine(root, "stream");
        Directory.CreateDirectory(stream);
        var warnings = animals.SelectMany(a => a.Problems.Select(p => $"{a.Label}: {p}")).ToList();
        int files = 0;
        void Put(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, true);
            files++;
            if (new FileInfo(from).Length > 16 * 1024 * 1024) warnings.Add($"{Path.GetFileName(from)} ist größer als 16 MB – FiveM lädt solche Dateien oft nicht zuverlässig.");
        }
        foreach (var f in Directory.GetFiles(StreamDir(sessionDir))) Put(f, Path.Combine(stream, Path.GetFileName(f).ToLowerInvariant()));
        foreach (var a in animals.Where(a => a.Ymt != null && !a.Ymt.StartsWith("stream/"))) Put(Path.Combine(sessionDir, a.Ymt), Path.Combine(stream, a.Name + ".ymt"));

        var data = new List<(string rel, string type)>();
        void Meta(IEnumerable<string> list, string baseName, string ext, string type)
        {
            int i = 0;
            foreach (var f in list) { var rel = $"data/{baseName}{(i++ == 0 ? "" : i.ToString(Inv))}{ext}"; Put(f, Path.Combine(root, rel)); data.Add((rel, type)); }
        }
        // Clip-Sets zuerst: die peds.meta verweist darauf
        Meta(Metas(sessionDir, IsClipSets).Select(x => x.file), "clip_sets", ".xml", "CLIP_SETS_FILE");
        Meta(Metas(sessionDir, IsPedMeta).Where(x => x.doc.Descendants("InitDatas").Elements().Any()).Select(x => x.file), "peds", ".meta", "PED_METADATA_FILE");

        var fx = new StringBuilder("fx_version 'cerulean'\ngame 'gta5'\nlua54 'yes'\n\ndescription 'Tiere – erstellt mit dem GTA Tool'\n");
        if (data.Count > 0)
        {
            fx.Append("\nfiles {\n");
            foreach (var (rel, _) in data) fx.Append($"    '{rel}',\n");
            fx.Append("}\n\n");
            foreach (var (rel, type) in data) fx.Append($"data_file '{type}' '{rel}'\n");
        }
        if (testCommand)
        {
            fx.Append("\nclient_script 'client.lua'\n");
            var names = string.Join(", ", animals.Select(a => $"'{a.Name}'"));
            var clips = string.Join("\n", animals.Where(a => a.AnimFile != null).Select(a =>
                $"    ['{a.Name}'] = {{ dict = '{a.Dict}', {string.Join(", ", a.Roles.Where(r => r.Value != null).Select(r => $"{r.Key} = '{Str(r.Value, "name")}'"))} }},"));
            File.WriteAllText(Path.Combine(root, "client.lua"), Lua.Replace("--NAMEN--", names).Replace("--CLIPS--", clips), new UTF8Encoding(false));
        }
        File.WriteAllText(Path.Combine(root, "fxmanifest.lua"), fx.ToString(), new UTF8Encoding(false));

        var r = new StringBuilder();
        r.AppendLine($"Resource „{safe}“ – erstellt mit dem GTA Tool am {DateTime.Now:dd.MM.yyyy HH:mm}").AppendLine();
        r.AppendLine("Installation:");
        r.AppendLine($"  1. Den Ordner „{safe}“ in den resources-Ordner des Servers kopieren.");
        r.AppendLine($"  2. In der server.cfg eintragen:  ensure {safe}").AppendLine();
        r.AppendLine("Enthaltene Tiere:");
        foreach (var a in animals) r.AppendLine($"  {a.Label}  –  Spawn-Name: {a.Name}{(a.Mode == "replace" ? "  (ersetzt das GTA-Tier überall)" : "")}");
        if (testCommand)
        {
            r.AppendLine().AppendLine("Test im Spiel (Chat):");
            r.AppendLine("  /tier <name> [Fell]   Tier vor dir erscheinen lassen (Fell: Nummer ab 1, sonst Zufall)");
            r.AppendLine("  /tierfolgen           es folgt dir (Laufen und Rennen testen)");
            r.AppendLine("  /tierfrei             es läuft frei herum");
            r.AppendLine("  /tieranim idle|walk|run   Animation einzeln abspielen");
            r.AppendLine("  /tierweg              alle Test-Tiere entfernen");
        }
        r.AppendLine().AppendLine("Im eigenen Script:");
        r.AppendLine($"  local model = joaat('{animals[0].Name}')");
        r.AppendLine("  RequestModel(model) while not HasModelLoaded(model) do Wait(0) end");
        r.AppendLine("  local tier = CreatePed(28, model, x, y, z, heading, true, false)");
        File.WriteAllText(Path.Combine(root, "LIESMICH.txt"), r.ToString(), new UTF8Encoding(true));
        return new { folder = root, files, animals = animals.Count, names = animals.Select(a => a.Name).ToList(), ownAnims = animals.Count(a => a.OwnAnims), warnings = warnings.Distinct().ToList() };
    }

    const string Lua = """
-- Test-Befehle für Tiere (erstellt mit dem GTA Tool). Kann im Live-Betrieb entfernt werden.
local TIERE = { --NAMEN-- }
local CLIPS = {
--CLIPS--
}
local tiere = {}

local function sag(text)
    TriggerEvent('chat:addMessage', { args = { 'Tiere', text } })
    print(text)
end

local function letztes()
    for i = #tiere, 1, -1 do
        if DoesEntityExist(tiere[i].ped) then return tiere[i] end
    end
end

RegisterCommand('tier', function(_, args)
    local name = (args[1] or TIERE[1]):lower()
    local model = joaat(name)
    if not IsModelInCdimage(model) or not IsModelAPed(model) then
        sag(('„%s“ kennt das Spiel nicht. Vorhanden: %s'):format(name, table.concat(TIERE, ', ')))
        return
    end
    RequestModel(model)
    local ende = GetGameTimer() + 10000
    while not HasModelLoaded(model) do
        if GetGameTimer() > ende then sag(('„%s“ konnte nicht geladen werden.'):format(name)) return end
        Wait(0)
    end
    local ich = PlayerPedId()
    local p = GetOffsetFromEntityInWorldCoords(ich, 0.0, 3.0, 0.0)
    local ok, boden = GetGroundZFor_3dCoord(p.x, p.y, p.z + 1.0, false)
    local ped = CreatePed(28, model, p.x, p.y, ok and boden or p.z, GetEntityHeading(ich) + 90.0, true, false)
    SetModelAsNoLongerNeeded(model)
    SetEntityAsMissionEntity(ped, true, true)
    SetBlockingOfNonTemporaryEvents(ped, true)
    local fell = tonumber(args[2])
    if fell then SetPedComponentVariation(ped, 0, 0, math.floor(fell) - 1, 0) end
    tiere[#tiere + 1] = { ped = ped, name = name }
end, false)

RegisterCommand('tierfolgen', function()
    local t = letztes()
    if not t then return sag('Zuerst /tier eingeben.') end
    ClearPedTasks(t.ped)
    TaskFollowToOffsetOfEntity(t.ped, PlayerPedId(), 0.0, -1.5, 0.0, 3.0, -1, 2.0, true)
end, false)

RegisterCommand('tierfrei', function()
    local t = letztes()
    if not t then return sag('Zuerst /tier eingeben.') end
    ClearPedTasks(t.ped)
    TaskWanderStandard(t.ped, 10.0, 10)
end, false)

RegisterCommand('tieranim', function(_, args)
    local t = letztes()
    if not t then return sag('Zuerst /tier eingeben.') end
    local c = CLIPS[t.name]
    local clip = c and (c[args[1] or 'idle'] or args[1])
    if not clip then return sag('Benutzung: /tieranim idle | walk | run') end
    RequestAnimDict(c.dict)
    local ende = GetGameTimer() + 5000
    while not HasAnimDictLoaded(c.dict) do
        if GetGameTimer() > ende then sag(('Animations-Datei „%s“ wurde nicht gefunden.'):format(c.dict)) return end
        Wait(0)
    end
    TaskPlayAnim(t.ped, c.dict, clip, 8.0, -8.0, -1, 1, 0.0, false, false, false)
end, false)

local function weg()
    for _, t in ipairs(tiere) do
        if DoesEntityExist(t.ped) then DeleteEntity(t.ped) end
    end
    tiere = {}
end
RegisterCommand('tierweg', weg, false)
AddEventHandler('onResourceStop', function(res) if res == GetCurrentResourceName() then weg() end end)
""";
}
