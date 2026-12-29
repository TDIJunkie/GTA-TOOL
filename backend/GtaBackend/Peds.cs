using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Ped Studio: eigene Figuren (NPCs und Spieler-Modelle).
///  – Vorlage ist jede menschliche Figur aus GTA. Sie liegt dort entweder in einer Datei (name.ydd + name.ytd) oder in Einzelteilen
///    (name/head_000_r.ydd …). Einzelteile bleiben Einzelteile: „neu^head_000_r.ydd“ und IsStreamedGfx = true.
///  – Unter eigenem Namen (peds.meta + Dateien) oder unter dem Originalnamen (ersetzt sie im ganzen Spiel)
///  – Heruntergeladene Figuren werden an der peds.meta und den Dateinamen erkannt
/// Aussehen (Teil und Textur je Körperstelle) und feste NPC-Plätze stehen in figuren.json und kommen mit in die Resource.
/// </summary>
public static class Peds
{
    public const string NotesName = "figuren.json", NpcFile = "gta_tool_npcs.lua";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly string[] Comps = { "head", "berd", "hair", "uppr", "lowr", "hand", "feet", "teef", "accs", "task", "decl", "jbib" };
    static readonly string[] Anchors = { "head", "eyes", "ears", "mouth", "lhand", "rhand", "lwrist", "rwrist", "hip", "lfoot", "rfoot", "ph_l_hand", "ph_r_hand" };
    static readonly Dictionary<string, int> AnchorBone = new() { ["head"] = 31086, ["eyes"] = 31086, ["ears"] = 31086, ["mouth"] = 31086, ["lhand"] = 18905, ["rhand"] = 57005, ["lwrist"] = 18905, ["rwrist"] = 57005, ["hip"] = 11816 };

    // ------------------------------------------------------------------ Verzeichnis der GTA-Figuren

    public class Entry
    {
        public string Name { get; set; }
        public Dictionary<string, Props.FileRef> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);   // Dateiname → Ort
        public string Meta { get; set; }
        public string Type { get; set; }
        public bool Split { get; set; }
    }
    class Catalog { public string Stamp { get; set; } public Dictionary<string, Entry> Peds { get; set; } = new(StringComparer.OrdinalIgnoreCase); }
    static Catalog catalog;
    const string Version = "3|";

    static readonly Regex NoPerson = new(@"^(mp_[mf]_freemode_01|a_c_|slod_|strm_|freemode)", RegexOptions.IgnoreCase);

    static Catalog Load(string cacheFile, MapCheck.Game game, bool build)
    {
        var found = MapCheck.Archives(game); var stamp = found == null ? null : Version + found.Value.stamp;
        if (catalog != null && (stamp == null || catalog.Stamp == stamp)) return catalog;
        try { if (File.Exists(cacheFile) && JsonSerializer.Deserialize<Catalog>(File.ReadAllText(cacheFile)) is { Peds.Count: > 0 } c && (stamp == null || c.Stamp == stamp)) return catalog = c; } catch (Exception ex) { Program.Log($"Figuren: {ex.Message}"); }
        if (!build) return null;
        Freemode.RequireGta(game.Gta);
        if (found == null) throw new UserError("In deinem GTA-V-Ordner wurden keine Spieldateien gefunden.");
        return catalog = Build(cacheFile, game.Gta, found.Value.files, stamp);
    }

    static Catalog Build(string cacheFile, string gta, List<string> files, string stamp)
    {
        var res = new Catalog { Stamp = stamp }; var all = new List<(string rel, RpfFile rpf)>(); int i = 0;
        foreach (var f in files)
        {
            Program.Progress($"Figuren von GTA werden gesucht ({++i}/{files.Count}) …", (int)(80.0 * i / files.Count));
            RpfFile r; try { r = Props.Archive(f); } catch (Exception ex) { Program.Log($"Figuren {f}: {ex.Message}"); continue; }
            all.Add((Path.GetRelativePath(gta, f), r));
            foreach (var (owner, fe) in Props.Walk(r).Where(x => Regex.IsMatch(x.fe.Name, @"^peds\.(ymt|meta)$", RegexOptions.IgnoreCase)))
                try
                {
                    var d = XDocument.Parse(GtaVehicles.MetaText(owner.ExtractFile(fe), fe).TrimStart('\uFEFF'));
                    foreach (var it in d.Descendants("InitDatas").Elements("Item"))
                    {
                        var n = VehicleConvert.GetVal(it, "Name")?.ToLowerInvariant(); var type = VehicleConvert.GetVal(it, "Pedtype") ?? "";
                        if (string.IsNullOrEmpty(n) || NoPerson.IsMatch(n) || type.Equals("animal", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!res.Peds.TryGetValue(n, out var e)) res.Peds[n] = e = new Entry { Name = n };
                        e.Meta = it.ToString(); e.Type = type.ToUpperInvariant(); e.Split = VehicleConvert.GetVal(it, "IsStreamedGfx") == "true";
                    }
                }
                catch (Exception ex) { Program.Log($"{fe.Path}: {ex.Message}"); }
        }
        Clear(res, all.Select(x => x.rpf).ToList());
        i = 0;
        foreach (var (rel, r) in all)
        {
            Program.Progress("Modelle der Figuren werden gesucht …", 80 + (int)(20.0 * ++i / all.Count));
            foreach (var (_, fe) in Props.Walk(r))
            {
                var ext = Path.GetExtension(fe.Name).ToLowerInvariant();
                if (ext is not (".yft" or ".ydd" or ".ytd" or ".ymt")) continue;
                var b = Path.GetFileNameWithoutExtension(fe.Name).ToLowerInvariant();
                var plain = b.EndsWith("_p") ? b[..^2] : b;
                var at = new Props.FileRef { A = rel, P = fe.Path };
                if (res.Peds.TryGetValue(plain, out var e)) { e.Files[fe.Name.ToLowerInvariant()] = at; continue; }
                if (ext is ".yft" or ".ymt") continue;
                var dir = Path.GetFileName(Path.GetDirectoryName(fe.Path.Replace('/', '\\')) ?? "").ToLowerInvariant(); var ped = dir.EndsWith("_p") ? dir[..^2] : dir;
                if (res.Peds.TryGetValue(ped, out e)) e.Files[$"{dir}^{fe.Name.ToLowerInvariant()}"] = at;
            }
        }
        foreach (var n in res.Peds.Keys.ToList())
        {
            var e = res.Peds[n]; bool one = e.Files.ContainsKey(n + ".ydd"), parts = e.Files.Keys.Any(k => k.StartsWith(n + "^"));
            if (!e.Files.ContainsKey(n + ".yft") || (!one && !parts)) { res.Peds.Remove(n); continue; }
            e.Split = parts && (e.Split || !one);
            // Nur die Form behalten, die das Spiel benutzt
            foreach (var k in e.Files.Keys.Where(k => e.Split ? k == n + ".ydd" || k == n + ".ytd" : k.StartsWith(n + "^")).ToList()) e.Files.Remove(k);
        }
        if (res.Peds.Count == 0) throw new UserError("In deiner GTA-Installation wurden keine Figuren gefunden.");
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        File.WriteAllText(cacheFile, JsonSerializer.Serialize(res));
        return res;
    }

    static readonly Regex HashText = new("hash_([0-9A-F]{8})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// In den Binärdateien von GTA stehen viele Namen nur als Prüfsumme. In einer peds.meta (Text) braucht das Spiel den Klartext:
    /// Er steht in anderen Textdateien des Spiels oder ist ein Dateiname. Was offen bleibt, ist im Eintrag weiter „hash_…“.
    /// </summary>
    static void Clear(Catalog c, List<RpfFile> all)
    {
        var want = c.Peds.Values.SelectMany(e => HashText.Matches(e.Meta).Select(m => Convert.ToUInt32(m.Groups[1].Value, 16))).ToHashSet(); var hit = new Dictionary<uint, string>();
        if (want.Count == 0) return;
        void Try(string w) { var h = JenkHash.GenHash(w.ToLowerInvariant()); if (want.Contains(h)) hit.TryAdd(h, w); }
        foreach (var w in KnownNames) Try(w);
        int i = 0;
        foreach (var r in all)
        {
            Program.Progress("Namen werden zugeordnet …", 80 + (int)(10.0 * ++i / all.Count));
            foreach (var (owner, fe) in Props.Walk(r))
            {
                var n = Path.GetFileNameWithoutExtension(fe.Name); if (n.Length > 2) Try(n);
                if (fe is not RpfBinaryFileEntry || !Regex.IsMatch(fe.Name, @"\.(meta|xml|ymt|dat|txt)$", RegexOptions.IgnoreCase) || !Regex.IsMatch(fe.Path, "ped|clip_sets|relation|combat|personal|decision|capsule|motion|task|health|brawl|weapon|vfx|audio|scenario|ambient|perception|damage|navcap|move", RegexOptions.IgnoreCase) || fe.GetFileSize() > 12_000_000) continue;
                try { foreach (Match m in Regex.Matches(GtaVehicles.MetaText(owner.ExtractFile(fe), fe) ?? "", @"[A-Za-z][A-Za-z0-9_@.\-]{2,63}")) Try(m.Value); } catch (Exception ex) { Program.Log($"{fe.Path}: {ex.Message}"); }
            }
        }
        // Stimmen heißen wie die Figur mit einer Endung (S_M_Y_COP_01_R2PVG): alle vorkommenden Endungen durchprobieren
        var ends = c.Peds.Values.Select(e => Regex.Match(e.Meta, "<PedVoiceGroup>([A-Za-z0-9_]+)</").Groups[1].Value).Where(v => v.Length > 0).ToList();
        var tails = ends.SelectMany(v => Enumerable.Range(1, 4).Select(k => v.Split('_') is var p && p.Length > k ? "_" + string.Join("_", p[^k..]) : null)).Where(x => x != null && Regex.IsMatch(x, "VG$|FULL", RegexOptions.IgnoreCase))
            .GroupBy(x => x.ToUpperInvariant()).OrderByDescending(g => g.Count()).Take(400).Select(g => g.Key).ToList();
        foreach (var n in c.Peds.Keys.SelectMany(n => new[] { n, Regex.Replace(n, @"_\d+$", ""), Regex.Replace(n, "^(ig|cs|csb|u_m_y|u_m_m|u_f_y|u_f_m|s_m_y|s_m_m)_", "") }).Distinct()) foreach (var x in tails) Try(n.ToUpperInvariant() + x);
        foreach (var e in c.Peds.Values) e.Meta = HashText.Replace(e.Meta, m => hit.GetValueOrDefault(Convert.ToUInt32(m.Groups[1].Value, 16), m.Value));
        Program.Log($"Figuren: {want.Count} Prüfsummen, {want.Count - hit.Count} ohne Namen");
    }
    static readonly string[] KnownNames = { "null", "none" };

    static readonly (string part, string label)[] Words =
    {
        ("cop", "Polizist"), ("hwaycop", "Autobahnpolizist"), ("sheriff", "Sheriff"), ("ranger", "Ranger"), ("swat", "SWAT"), ("fbisuit", "FIB-Agent"), ("fibsec", "FIB-Sicherheit"), ("fiboffice", "FIB-Büro"), ("ciasec", "IAA-Sicherheit"), ("security", "Sicherheitsdienst"), ("prisguard", "Gefängniswärter"),
        ("fireman", "Feuerwehrmann"), ("paramedic", "Sanitäter"), ("doctor", "Arzt"), ("scrubs", "Krankenschwester"), ("autopsy", "Gerichtsmedizin"), ("marine", "Soldat"), ("blackops", "Spezialeinheit"), ("armoured", "Geldtransport"), ("pilot", "Pilot"), ("airhostess", "Stewardess"), ("airworker", "Flughafenarbeiter"),
        ("barman", "Barkeeper"), ("bartender", "Barkeeperin"), ("bouncer", "Türsteher"), ("doorman", "Portier"), ("valet", "Parkservice"), ("waiter", "Kellner"), ("chef", "Koch"), ("busker", "Straßenmusiker"), ("linecook", "Imbisskoch"), ("shop_low", "Verkäuferin"), ("shop_mid", "Verkäuferin"), ("shop_high", "Verkäuferin schick"), ("ammucity", "Waffenverkäufer"), ("ammucountry", "Waffenverkäufer Land"), ("hairdress", "Friseur"), ("autoshop", "Mechaniker"), ("lsmetro", "Busfahrer"), ("trucker", "Trucker"), ("postal", "Postbote"), ("ups", "Paketbote"), ("garbage", "Müllmann"), ("gardener", "Gärtner"), ("construct", "Bauarbeiter"), ("dockwork", "Hafenarbeiter"), ("factory", "Fabrikarbeiter"), ("janitor", "Hausmeister"), ("maid", "Zimmermädchen"), ("winclean", "Fensterputzer"), ("prisoner", "Häftling"), ("prismuscl", "Häftling muskulös"), ("baywatch", "Rettungsschwimmer"), ("stripper", "Tänzerin"), ("hooker", "Prostituierte"), ("mime", "Pantomime"), ("clown", "Clown"), ("robber", "Räuber"), ("dealer", "Dealer"), ("strvend", "Straßenverkäufer"), ("strpunk", "Punk"), ("lifeinvad", "Lifeinvader"), ("highsec", "Bodyguard"), ("devinsec", "Bodyguard"), ("lathandy", "Handwerker"), ("migrant", "Erntehelfer"), ("priest", "Priester"), ("chemsec", "Laborwache"), ("scientist", "Wissenschaftler"), ("strperf", "Straßenkünstler"), ("gentransport", "Transporteur"), ("grip", "Kameracrew"), ("sweatshop", "Näherin"), ("fatbla", "kräftig"),
        ("ballas", "Ballas"), ("famca", "Families"), ("famdnf", "Families"), ("famfor", "Families"), ("families", "Families"), ("vagos", "Vagos"), ("azteca", "Aztecas"), ("lost", "The Lost MC"), ("mexgoon", "Mexikanische Gang"), ("mexboss", "Mexikanischer Boss"), ("mexgang", "Mexikanische Gang"), ("salvaboss", "Salva-Boss"), ("salvagoon", "Salva"), ("korean", "Koreanische Gang"), ("korlieut", "Koreanische Gang"), ("korboss", "Koreanischer Boss"), ("armgoon", "Armenische Mafia"), ("armboss", "Armenischer Boss"), ("armlieut", "Armenische Mafia"), ("chigoon", "Triaden"), ("chiboss", "Triaden-Boss"), ("chicold", "Triaden"), ("pologoon", "Polnische Gang"), ("strpunk", "Punk"),
        ("business", "Business"), ("bevhills", "Beverly Hills"), ("beach", "Strand"), ("tourist", "Tourist"), ("hipster", "Hipster"), ("hiker", "Wanderer"), ("golfer", "Golfer"), ("fitness", "Fitness"), ("yoga", "Yoga"), ("runner", "Jogger"), ("cyclist", "Radfahrer"), ("roadcyc", "Rennradfahrer"), ("dhill", "Downhill-Biker"), ("skater", "Skater"), ("surfer", "Surfer"), ("tennis", "Tennis"), ("farmer", "Farmer"), ("hillbilly", "Hinterwäldler"), ("rurmeth", "Junkie Land"), ("methhead", "Junkie"), ("tramp", "Obdachloser"), ("trampbeac", "Obdachloser Strand"), ("salton", "Landbewohner"), ("skidrow", "Obdachloser"), ("genstreet", "Straße"), ("soucent", "South Central"), ("eastsa", "East LS"), ("downtown", "Innenstadt"), ("ktown", "Koreatown"), ("vinewood", "Vinewood"), ("genhot", "Schick"), ("clubcust", "Clubgast"), ("epsilon", "Epsilon"), ("juggalo", "Juggalo"), ("polynesian", "Polynesier"), ("stbla", "Straße"), ("stwhi", "Straße"), ("stlat", "Straße"), ("mexthug", "Mexikanischer Schläger"), ("mexlabor", "Tagelöhner"), ("mexcntry", "Mexikaner Land"), ("musclbeac", "Muskelstrand"), ("paparazzi", "Paparazzi"), ("prolhost", "Prologue"), ("socenlat", "South Central"), ("og_boss", "Gang-Boss"), ("jetski", "Jetski"), ("motox", "Motocross"), ("indian", "Inderin"), ("ktown", "Koreatown"), ("gay", "Partygast"), ("acult", "Sekte"), ("breakdance", "Breakdancer"), ("bodybuild", "Bodybuilderin"), ("latino", "Latino"), ("busicas", "Business lässig"), ("bikinislut", "Bikini"),
    };

    static string Label(string name)
    {
        var m = Regex.Match(name, @"^(?:[agsu]|ig|cs|csb|mp|player|hc)_(?:([mf])_)?(?:([ymo])_)?(.+?)(?:_(\d+))?$");
        var core = m.Success ? m.Groups[3].Value : name;
        var hit = Words.Where(w => core.StartsWith(w.part, StringComparison.OrdinalIgnoreCase)).OrderByDescending(w => w.part.Length).FirstOrDefault();
        var text = hit.label ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(core.Replace('_', ' '));
        var num = m.Success && m.Groups[4].Success && int.Parse(m.Groups[4].Value) > 1 ? $" {int.Parse(m.Groups[4].Value)}" : "";
        if (m.Success && m.Groups[1].Value == "f") text = Regex.Replace(Regex.Replace(text, "ist$", "istin"), "(Golf|Skat|Surf|Farm|Jogg|Bahnfahr|Radfahr|Trucker)er$", "$1erin");
        return text + num;
    }

    static string Group(string n, string type) =>
n.StartsWith("cs_") ? "Zwischenszenen"
        : Regex.IsMatch(type, "^(COP|SWAT|ARMY|FIREMAN|MEDIC)$") || Regex.IsMatch(n, "^(s|csb|mp|u|ig)_(.*_)?(hway|snow)?(cop|sheriff|swat|marine|blackops|fireman|paramedic|ranger|fib|cia|prisguard|security|armoured|armymech)") ? "Einsatzkräfte & Wachen"
        : n.StartsWith("g_") ? "Gangs" : n.StartsWith("a_") ? "Passanten" : n.StartsWith("s_") ? "Berufe" : Regex.IsMatch(n, "^(mp_|hc_)") ? "GTA Online" : n.StartsWith("u_") ? "Besondere" : "Story-Figuren";

    public static object List(string cacheFile, MapCheck.Game game, bool build)
    {
        var c = Load(cacheFile, game, build);
        if (c == null) return new { built = false };
        return new
        {
            built = true,
            peds = c.Peds.Values.OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => new { name = e.Name, label = Label(e.Name), group = Group(e.Name, e.Type ?? ""), sex = Sex(e.Name, e.Type), age = Regex.Match(e.Name, "^[agsu]_[mf]_([ymo])_").Groups[1].Value, split = e.Split }).ToList(),
        };
    }
    static string Sex(string n, string type) => Regex.Match(n, "^(?:[agsu]|mp|hc)_([mf])_").Groups[1].Value is { Length: 1 } s ? s : (type ?? "").Contains("FEMALE") ? "f" : (type ?? "").Contains("MALE") ? "m" : "";

    static Entry Find(string cacheFile, MapCheck.Game game, string name) => Load(cacheFile, game, true).Peds.GetValueOrDefault((name ?? "").ToLowerInvariant()) ?? throw new UserError($"Die Figur „{name}“ gibt es in deiner GTA-Installation nicht.");

    /// <summary>Alle Dateien einer GTA-Figur in den Zwischenspeicher holen.</summary>
    static string Fetch(string gta, string cacheDir, Entry e)
    {
        var dir = Path.Combine(cacheDir, e.Name); Directory.CreateDirectory(dir); int i = 0;
        foreach (var (file, at) in e.Files)
        {
            var target = Path.Combine(dir, file); i++;
            if (File.Exists(target)) continue;
            if (i % 8 == 1) Program.Progress($"{Label(e.Name)} wird aus GTA gelesen …", (int)(100.0 * i / e.Files.Count));
            var hit = Props.Find(Path.Combine(gta, at.A), at.P.Replace('\\', '/'));
            var data = hit.fe == null ? null : Freemode.Extract(hit.owner, hit.fe);
            if (data == null) { if (file.EndsWith(".yft") || file.EndsWith(".ydd")) throw new UserError($"{file} konnte nicht aus GTA gelesen werden."); continue; }
            var part = $"{target}.{Environment.ProcessId}.tmp"; File.WriteAllBytes(part, data); File.Move(part, target, true);
        }
        return dir;
    }

    // ------------------------------------------------------------------ Angaben des Tools

    public class Look { public Dictionary<string, int[]> Comps { get; set; } = new(); public Dictionary<string, int[]> Props { get; set; } = new(); }
    public class Npc { public string Ped { get; set; } public float[] Pos { get; set; } public string Scene { get; set; } public bool Safe { get; set; } = true; }
    class Note { public string Label { get; set; } public string Base { get; set; } public Look Look { get; set; } }
    class Notes { public Dictionary<string, Note> Peds { get; set; } = new(StringComparer.OrdinalIgnoreCase); public List<Npc> Npcs { get; set; } = new(); }

    static string NotesFile(string s) => Path.Combine(s, NotesName);
    static Notes Read(string s)
    {
        foreach (var f in new[] { NotesFile(s), Session.FindOriginal(s) is { } o ? Path.Combine(o.Dir, NotesName) : null }.Where(f => f != null && File.Exists(f)))
            try { var n = JsonSerializer.Deserialize<Notes>(File.ReadAllText(f), Program.JsonOpts) ?? new(); n.Peds = new(n.Peds ?? new(), StringComparer.OrdinalIgnoreCase); n.Npcs ??= new(); return n; } catch (Exception ex) { Program.Log($"{f}: {ex.Message}"); }
        return new();
    }
    static void Write(string s, Notes n) => File.WriteAllText(NotesFile(s), JsonSerializer.Serialize(n, Program.JsonOpts));

    // ------------------------------------------------------------------ Aufbau einer Figur

    public class Tex { public int Index { get; set; } public string Name { get; set; } public string File { get; set; } }
    public class Piece { public string Comp { get; set; } public int Index { get; set; } public string Name { get; set; } public string File { get; set; } public List<Tex> Textures { get; set; } = new(); internal uint Hash; }

    static readonly Lazy<Dictionary<uint, (string comp, int idx, string name, bool prop)>> Names = new(() =>
    {
        var res = new Dictionary<uint, (string, int, string, bool)>();
        foreach (var c in Comps) for (int i = 0; i < 130; i++) foreach (var x in new[] { "u", "r", "m" }) { var n = $"{c}_{i:000}_{x}"; res[JenkHash.GenHash(n)] = (c, i, n, false); }
        foreach (var c in Anchors) for (int i = 0; i < 60; i++) { var n = $"p_{c}_{i:000}"; res[JenkHash.GenHash(n)] = (c, i, n, true); }
        return res;
    });
    static readonly Regex TexName = new(@"^(?<p>p_)?(?<c>[a-z_]+?)_diff_(?<i>\d{3})_(?<l>[a-z])(?:_\w+)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Teile und Texturen aus den Dateien im Ordner. prefix: Name der Figur.</summary>
    static (List<Piece> parts, List<Piece> props) Pieces(string dir, string name, Func<string, string> rel)
    {
        var res = new List<Piece>(); var props = new List<Piece>(); var tex = new List<(bool prop, string comp, int idx, Tex t)>();
        if (!Directory.Exists(dir)) return (res, props);
        foreach (var f in Directory.GetFiles(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var b = Path.GetFileNameWithoutExtension(f).ToLowerInvariant(); var ext = Path.GetExtension(f).ToLowerInvariant(); var cut = b.IndexOf('^');
            var owner = cut < 0 ? b : b[..cut]; if (owner != name && owner != name + "_p") continue;
            if (ext == ".ydd")
                try
                {
                    var y = new YddFile(); y.Load(File.ReadAllBytes(f));
                    foreach (var h in y.DrawableDict?.Hashes ?? Array.Empty<uint>())
                    {
                        // In Einzeldateien steht im Modell oft nur eine fremde Prüfsumme, der Name steckt im Dateinamen
                        if (!Names.Value.TryGetValue(h, out var n) && !(cut >= 0 && Names.Value.TryGetValue(JenkHash.GenHash(b[(cut + 1)..]), out n))) continue;
                        (n.prop ? props : res).Add(new Piece { Comp = n.comp, Index = n.idx, Name = n.name, File = rel(f), Hash = h });
                    }
                }
                catch (Exception ex) { Program.Log($"{f}: {ex.Message}"); }
            else if (ext == ".ytd")
            {
                var list = cut >= 0 ? new List<string> { b[(cut + 1)..] } : TexNames(f);
                foreach (var t in list) if (TexName.Match(t) is { Success: true } m) tex.Add((m.Groups["p"].Success, m.Groups["c"].Value.ToLowerInvariant(), int.Parse(m.Groups["i"].Value), new Tex { Index = char.ToLowerInvariant(m.Groups["l"].Value[0]) - 'a', Name = t, File = rel(f) }));
            }
        }
        foreach (var (list, prop) in new[] { (res, false), (props, true) })
            foreach (var p in list) p.Textures = tex.Where(t => t.prop == prop && t.comp == p.Comp && t.idx == p.Index).Select(t => t.t).GroupBy(t => t.Index).Select(g => g.First()).OrderBy(t => t.Index).ToList();
        return (Sort(res, Comps), Sort(props, Anchors));
        static List<Piece> Sort(List<Piece> l, string[] order) => l.GroupBy(p => (p.Comp, p.Index)).Select(g => g.First()).OrderBy(p => Array.IndexOf(order, p.Comp)).ThenBy(p => p.Index).ToList();
    }
    static List<string> TexNames(string f)
    {
        try { var y = new YtdFile(); y.Load(File.ReadAllBytes(f)); return (y.TextureDict?.Textures?.data_items ?? Array.Empty<Texture>()).Where(t => t?.Name != null).Select(t => t.Name).ToList(); } catch { return new(); }
    }

    /// <summary>Erstes Teil je Körperstelle, ohne Hüte und Brillen.</summary>
    static Look Default(List<Piece> parts) => new() { Comps = parts.GroupBy(p => p.Comp).ToDictionary(g => g.Key, g => new[] { g.Min(p => p.Index), 0 }) };

    static object Rig(string dir, string name, List<Piece> parts, List<Piece> props, Look look, string outFile)
    {
        look ??= Default(parts); var only = new HashSet<uint>(); var swap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var rigid = new Dictionary<uint, int>(); var files = new List<string>();
        void Use(Piece p, int[] w, int bone)
        {
            only.Add(p.Hash); if (bone != 0) rigid[p.Hash] = bone; if (!files.Contains(p.File)) files.Add(p.File);
            var t = p.Textures.FirstOrDefault(t => t.Index == (w.Length > 1 ? w[1] : 0)) ?? p.Textures.FirstOrDefault(); if (t == null) return;
            foreach (var o in p.Textures) swap[o.Name] = t.Name;
        }
        foreach (var (c, w) in look.Comps) if (w[0] >= 0 && parts.FirstOrDefault(p => p.Comp == c && p.Index == w[0]) is { } p) Use(p, w, 0);
        foreach (var (c, w) in look.Props) if (w[0] >= 0 && props.FirstOrDefault(p => p.Comp == c && p.Index == w[0]) is { } p) Use(p, w, AnchorBone.GetValueOrDefault(c, 31086));
        string P(string f) => Path.IsPathRooted(f) ? f : Path.Combine(dir, f);
        var ytds = parts.Concat(props).SelectMany(p => p.Textures).Where(t => swap.ContainsValue(t.Name)).Select(t => t.File).Concat(Loose(dir, name)).Distinct().Select(P).ToList();
        return Model3D.ExportRig(P(name + ".yft"), files.Select(P).ToList(), files.Select(_ => "").Concat(ytds).ToList(), outFile, only, swap, rigid);
    }
    /// <summary>Gemeinsame Texturdatei einer Figur in einem Stück (Normal- und Glanzkarten liegen auch darin).</summary>
    static IEnumerable<string> Loose(string dir, string name) => new[] { name + ".ytd", name + "_p.ytd" }.Select(f => Path.Combine(dir, f)).Where(File.Exists);

    /// <summary>GTA-Figur für das Auswahlbild. Die geholten Dateien (mehrere MB je Figur) werden danach wieder gelöscht.</summary>
    public static object Preview(string gta, string cacheFile, string cacheDir, MapCheck.Game game, string name, string outFile)
    {
        var e = Find(cacheFile, game, name); var dir = Fetch(gta, cacheDir, e); var (parts, props) = Pieces(dir, e.Name, f => f);
        try { Rig(dir, e.Name, parts, props, null, outFile); } finally { Textures.TryDelete(dir); }
        return new { name = e.Name, label = Label(e.Name), parts = parts.Count, textures = parts.Sum(p => p.Textures.Count), props = props.Count };
    }

    public static object RigOf(string sessionDir, string name, string look, string outFile)
    {
        var s = Path.Combine(sessionDir, "stream");
        if (Session.IsEncrypted(sessionDir, $"stream/{name}.yft")) throw new UserError("Die Figur ist verschlüsselt (Escrow) und kann nicht angezeigt werden.");
        var (parts, props) = Pieces(s, name, f => f);
        if (parts.Count == 0) throw new UserError("Das Modell (.ydd) fehlt oder ist nicht lesbar.");
        return Rig(s, name, parts, props, string.IsNullOrEmpty(look) ? null : JsonSerializer.Deserialize<Look>(look, Program.JsonOpts), outFile);
    }

    // ------------------------------------------------------------------ Sitzung

    static string Rel(string s, string f) => Path.GetRelativePath(s, f).Replace('\\', '/');
    static readonly string[] Keys = { "Pedtype", "MovementClipSet", "RelationshipGroup", "Personality", "CombatInfo" };

    static List<string> PedNames(string s)
    {
        var dir = Path.Combine(s, "stream"); if (!Directory.Exists(dir)) return new();
        var all = Directory.GetFiles(dir).Select(f => Path.GetFileName(f).ToLowerInvariant()).ToList();
        return all.Where(f => f.EndsWith(".yft")).Select(f => f[..^4]).Where(n => all.Any(f => f == n + ".ydd" || (f.StartsWith(n + "^") && f.EndsWith(".ydd")))).OrderBy(x => x).ToList();
    }

    public static object Analyze(string sessionDir, string cacheFile, string animDir, MapCheck.Game game)
    {
        Directory.CreateDirectory(Path.Combine(sessionDir, "stream"));
        var notes = Read(sessionDir); var c = Load(cacheFile, game, false); var warnings = new List<string>(); var list = new List<object>();
        foreach (var n in PedNames(sessionDir))
            try { list.Add(One(sessionDir, n, notes, c, animDir, game)); } catch (Exception ex) { warnings.Add($"{n}: {ex.Message}"); Program.Log(ex.ToString()); }
        return new { peds = list, npcs = notes.Npcs, warnings };
    }

    static object One(string s, string name, Notes notes, Catalog cat, string animDir, MapCheck.Game game)
    {
        var note = notes.Peds.GetValueOrDefault(name) ?? new(); var item = Animals.FindMeta(s, name).item; var gta = cat?.Peds.GetValueOrDefault(name); var problems = new List<string>();
        var mode = item != null ? "addon" : gta != null ? "replace" : "nometa";
        var meta = item ?? (gta?.Meta == null ? null : XElement.Parse(gta.Meta));
        var stream = Path.Combine(s, "stream"); bool closed = Session.IsEncrypted(s, $"stream/{name}.yft");
        var (parts, props) = closed ? (new(), new()) : Pieces(stream, name, f => Rel(s, f));
        bool ymt = File.Exists(Path.Combine(stream, name + ".ymt")) || Directory.EnumerateFiles(s, name + ".ymt", SearchOption.AllDirectories).Any();
        if (mode == "nometa") problems.Add("Der Eintrag in der peds.meta fehlt. Ohne ihn kennt das Spiel diese Figur nicht. Bitte „Einstellungen ergänzen“.");
        if (meta != null && (VehicleConvert.GetVal(meta, "Pedtype") ?? "").Equals("animal", StringComparison.OrdinalIgnoreCase)) problems.Add("Das ist ein Tier. Dafür gibt es das Animal Studio.");
        if (!ymt && mode != "replace") problems.Add("Die Teile-Liste (.ymt) fehlt. Ohne sie bleibt die Figur im Spiel oft unsichtbar.");
        if (!closed && parts.Count == 0) problems.Add("In den Modellen wurden keine Körperteile erkannt.");
        if (mode == "addon" && VehicleConvert.GetVal(item, "IsStreamedGfx") is { } st && (st == "true") != Directory.EnumerateFiles(stream, name + "^*.ydd").Any())
            problems.Add("„IsStreamedGfx“ in der peds.meta passt nicht zu den Dateien. Die Figur wäre im Spiel unsichtbar. „Einstellungen ergänzen“ behebt das.");
        // Bewegung für die Vorschau
        var dict = meta == null ? null : VehicleConvert.GetVal(meta, "ClipDictionaryName"); string anim = null; var clips = new List<object>();
        foreach (var d in new[] { dict, "move_m@generic" }.Where(d => !string.IsNullOrEmpty(d)).Distinct())
        {
            var local = $"stream/{d.ToLowerInvariant()}.ycd"; anim = File.Exists(Path.Combine(s, local)) ? local : Animals.EnsureDict(game.Gta, animDir, d);
            if (anim == null) continue;
            var all = Animations.Load(Path.IsPathRooted(anim) ? anim : Path.Combine(s, anim)).ClipMapEntries.Where(x => x?.Clip != null).Select(x => x.Clip).ToList();
            foreach (var (n, t) in new[] { ("idle", "Stehen"), ("walk", "Laufen"), ("run", "Rennen") })
                if (all.FirstOrDefault(x => Animations.ShortName(x.Name).Equals(n, StringComparison.OrdinalIgnoreCase)) is { } clip) clips.Add(new { id = clip.Hash.Hash.ToString(Inv), name = t });
            if (clips.Count > 0) break;
        }
        var size = Directory.GetFiles(stream).Where(f => { var b = Path.GetFileName(f).ToLowerInvariant(); return b.StartsWith(name + ".") || b.StartsWith(name + "^") || b.StartsWith(name + "_p.") || b.StartsWith(name + "_p^"); }).Sum(f => new FileInfo(f).Length);
        return new
        {
            name, label = note.Label ?? (gta != null ? Label(name) : name), mode, baseName = note.Base, encrypted = closed, size, parts, props, look = note.Look ?? Default(parts), fixedLook = note.Look != null, anim, clips, problems,
            settings = meta == null ? null : Keys.ToDictionary(k => char.ToLowerInvariant(k[0]) + k[1..], k => VehicleConvert.GetVal(meta, k) ?? ""),
        };
    }

    static string CheckName(string sessionDir, string cacheFile, MapCheck.Game game, string name)
    {
        name = (name ?? "").Trim().ToLowerInvariant();
        if (!Regex.IsMatch(name, @"^[a-z][a-z0-9_]{2,39}$") || name.EndsWith("_p")) throw new UserError("Bitte einen Namen mit 3–40 Zeichen eingeben: nur Kleinbuchstaben, Zahlen und _ (vorne ein Buchstabe, hinten nicht _p).");
        if (Load(cacheFile, game, false)?.Peds.ContainsKey(name) == true) throw new UserError($"„{name}“ heißt schon eine Figur in GTA. Bitte einen eigenen Namen wählen, z. B. {name}_neu.");
        if (File.Exists(Path.Combine(sessionDir, "stream", name + ".yft"))) throw new UserError($"„{name}“ gibt es in diesem Paket schon.");
        return name;
    }

    /// <summary>GTA-Figur ins Paket holen: unter neuem Namen oder (name leer) als Ersatz für das Original.</summary>
    public static object New(string sessionDir, string cacheFile, string cacheDir, MapCheck.Game game, string template, string name, string label)
    {
        var e = Find(cacheFile, game, template); bool replace = string.IsNullOrWhiteSpace(name);
        name = replace ? e.Name : CheckName(sessionDir, cacheFile, game, name);
        var stream = Path.Combine(sessionDir, "stream"); Directory.CreateDirectory(stream);
        if (File.Exists(Path.Combine(stream, name + ".yft"))) throw new UserError($"„{Label(name)}“ ist schon geöffnet.");
        var dir = Fetch(game.Gta, cacheDir, e);
        foreach (var f in Directory.GetFiles(dir).Where(f => e.Files.ContainsKey(Path.GetFileName(f)))) File.Copy(f, Path.Combine(stream, name + Path.GetFileName(f)[e.Name.Length..]), true);
        string hint = null;
        if (!replace) { AnimalShape.RenameYft(Path.Combine(stream, name + ".yft"), name); hint = AddMeta(sessionDir, name, e); }
        var n = Read(sessionDir); n.Peds[name] = new Note { Label = string.IsNullOrWhiteSpace(label) ? (replace ? Label(e.Name) : name) : label.Trim(), Base = e.Name }; Write(sessionDir, n);
        return new { name, hint };
    }

    static readonly Dictionary<string, string> Open = new() { ["PedVoiceGroup"] = "Stimme", ["Personality"] = "Wesen", ["MovementClipSet"] = "Gangart", ["ExpressionSetName"] = "Mimik", ["ExpressionName"] = "Mimik", ["FacialClipsetGroupName"] = "Mimik", ["DefaultGestureClipSet"] = "Gesten", ["DecisionMakerName"] = "Reaktionen" };

    /// <summary>Angaben ohne bekannten Klartext durch die einer gewöhnlichen GTA-Figur ersetzen. Ergebnis: was ersetzt wurde.</summary>
    static List<string> FillOpen(XElement item, string name, string type)
    {
        var res = new List<string>(); XElement other = null;
        foreach (var x in item.Descendants().Where(x => !x.HasElements && HashText.IsMatch(x.Value)).ToList())
        {
            var k = x.Name.LocalName; res.Add(Open.GetValueOrDefault(k, "Bewegung"));
            if (k == "Item") { x.Remove(); continue; }
            other ??= Similar(name, type) is { } m ? XElement.Parse(m) : new XElement("Item");
            x.Value = other.Element(k)?.Value is { } v && !HashText.IsMatch(v) ? v : k == "MovementClipSet" ? (Sex(name, type) == "f" ? "move_f@generic" : "move_m@generic") : "null";
        }
        return res.Distinct().ToList();
    }

    /// <summary>Vollständig bekannte Figur der gleichen Sorte (z. B. g_m_y_ = junges Gangmitglied), sonst ein gewöhnlicher Passant.</summary>
    static string Similar(string name, string type)
    {
        string First(string prefix) => prefix.Length == 0 ? null : catalog?.Peds.Values.Where(e => e.Name.StartsWith(prefix) && !HashText.IsMatch(e.Meta)).OrderBy(e => e.Name, StringComparer.Ordinal).FirstOrDefault()?.Meta;
        return First(Regex.Match(name, "^[a-z]+_[mf]_[ymo]_").Value) ?? First(Sex(name, type) == "f" ? "a_f_y_b" : "a_m_y_b");
    }

    static string AddMeta(string s, string name, Entry e)
    {
        var item = XElement.Parse(e.Meta); var open = FillOpen(item, e.Name, e.Type); var stream = Path.Combine(s, "stream");
        VehicleConvert.SetVal(item, "Name", name);
        bool props = File.Exists(Path.Combine(stream, name + "_p.ydd")) || Directory.EnumerateFiles(stream, name + "_p^*.ydd").Any();
        VehicleConvert.SetVal(item, "PropsName", props ? name + "_p" : "null");
        item.Element("IsStreamedGfx")?.SetAttributeValue("value", Directory.EnumerateFiles(stream, name + "^*.ydd").Any() ? "true" : "false");
        var (file, doc) = Animals.Metas(s, Animals.IsPedMeta).FirstOrDefault();
        if (doc == null)
        {
            file = Path.Combine(s, "data", "peds.meta"); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            doc = new XDocument(new XElement("CPedModelInfo__InitDataList", new XElement("residentTxd", "comp_peds_generic"), new XElement("residentAnims"), new XElement("InitDatas"), new XElement("txdRelationships"), new XElement("multiTxdRelationships")));
        }
        var list = doc.Root!.Element("InitDatas"); if (list == null) doc.Root.Add(list = new XElement("InitDatas"));
        list.Add(item); VehicleConvert.SaveXml(doc, file);
        return open.Count == 0 ? null : $"Nicht alle Einstellungen dieser GTA-Figur sind im Klartext bekannt. Ersetzt durch Standardwerte: {string.Join(", ", open)}.";
    }

    /// <summary>Fehlende oder unpassende Einstellungen einer heruntergeladenen Figur ergänzen.</summary>
    public static object Complete(string sessionDir, string cacheFile, string cacheDir, MapCheck.Game game, string name, string template)
    {
        var (f, d, it) = Animals.FindMeta(sessionDir, name); var e = Find(cacheFile, game, template); string hint = null; var stream = Path.Combine(sessionDir, "stream");
        if (it == null) hint = AddMeta(sessionDir, name, e);
        else { it.Element("IsStreamedGfx")?.SetAttributeValue("value", Directory.EnumerateFiles(stream, name + "^*.ydd").Any() ? "true" : "false"); VehicleConvert.SaveXml(d, f); }
        if (!Directory.EnumerateFiles(sessionDir, name + ".ymt", SearchOption.AllDirectories).Any())
        {
            var from = Path.Combine(Fetch(game.Gta, cacheDir, e), e.Name + ".ymt");
            if (File.Exists(from)) { File.Copy(from, Path.Combine(stream, name + ".ymt")); hint = (hint == null ? "" : hint + " ") + $"Die Teile-Liste (.ymt) wurde von „{Label(e.Name)}“ übernommen. Sie passt nur, wenn die Figur genauso aufgebaut ist."; }
        }
        return new { name, hint };
    }

    public static object Save(string sessionDir, string name, string label, string look, string npcs)
    {
        var n = Read(sessionDir);
        if (!string.IsNullOrEmpty(name))
        {
            if (!n.Peds.TryGetValue(name, out var p)) n.Peds[name] = p = new Note();
            if (!string.IsNullOrWhiteSpace(label)) p.Label = label.Trim();
            if (look == "null") p.Look = null; else if (!string.IsNullOrEmpty(look)) p.Look = JsonSerializer.Deserialize<Look>(look, Program.JsonOpts);
        }
        if (!string.IsNullOrEmpty(npcs)) n.Npcs = JsonSerializer.Deserialize<List<Npc>>(npcs, Program.JsonOpts) ?? new();
        Write(sessionDir, n); return true;
    }

    static IEnumerable<string> FilesOf(string s, string name) => Directory.EnumerateFiles(s, "*", SearchOption.AllDirectories).Where(f => !Rel(s, f).StartsWith("original/") && !Rel(s, f).StartsWith("backup/"))
        .Where(f => { var b = Path.GetFileName(f).ToLowerInvariant(); return b == name + ".yft" || b == name + ".ydd" || b == name + ".ytd" || b == name + ".ymt" || b == name + "_p.ydd" || b == name + "_p.ytd" || ((b.StartsWith(name + "^") || b.StartsWith(name + "_p^")) && Path.GetExtension(b) is ".ydd" or ".ytd" && b.StartsWith(name)); });

    public static object Rename(string sessionDir, string cacheFile, MapCheck.Game game, string name, string newName, string backupDir)
    {
        var (f, d, it) = Animals.FindMeta(sessionDir, name);
        if (it == null) throw new UserError("Eine ersetzte GTA-Figur muss ihren Namen behalten. Für einen eigenen Namen bitte „Neue Figur“ benutzen.");
        if (Session.IsEncrypted(sessionDir, $"stream/{name}.yft")) throw new UserError("Die Figur ist verschlüsselt (Escrow) und kann nicht umbenannt werden.");
        newName = CheckName(sessionDir, cacheFile, game, newName);
        var yft = Path.Combine(sessionDir, "stream", name + ".yft"); Session.Backup(yft, backupDir); AnimalShape.RenameYft(yft, newName);
        foreach (var x in FilesOf(sessionDir, name).ToList()) File.Move(x, Path.Combine(Path.GetDirectoryName(x)!, newName + Path.GetFileName(x)[name.Length..]));
        VehicleConvert.SetVal(it, "Name", newName);
        if (string.Equals(VehicleConvert.GetVal(it, "PropsName"), name + "_p", StringComparison.OrdinalIgnoreCase)) VehicleConvert.SetVal(it, "PropsName", newName + "_p");
        VehicleConvert.SaveXml(d, f);
        var n = Read(sessionDir); if (n.Peds.Remove(name, out var note)) n.Peds[newName] = note; foreach (var x in n.Npcs.Where(x => x.Ped == name)) x.Ped = newName; Write(sessionDir, n);
        return new { name = newName };
    }

    public static object Delete(string sessionDir, string name, string backupDir)
    {
        foreach (var f in FilesOf(sessionDir, name).ToList()) { Session.Backup(f, backupDir); File.Delete(f); }
        var (mf, d, it) = Animals.FindMeta(sessionDir, name); if (it != null) { it.Remove(); VehicleConvert.SaveXml(d, mf); }
        var n = Read(sessionDir); n.Peds.Remove(name); n.Npcs.RemoveAll(x => x.Ped == name); Write(sessionDir, n);
        return new { name };
    }

    /// <summary>Verhalten (wer ist Freund, wer Feind, wie wird gekämpft) und Gangart von einer anderen GTA-Figur übernehmen.</summary>
    public static object Behaviour(string sessionDir, string cacheFile, MapCheck.Game game, string name, string like, string walk)
    {
        var (f, d, it) = Animals.FindMeta(sessionDir, name);
        if (it == null) throw new UserError("Diese Figur hat keinen eigenen Eintrag in der peds.meta. Ihr Verhalten kommt aus GTA.");
        void Copy(string from, params string[] keys) { var e = Find(cacheFile, game, from); var src = XElement.Parse(e.Meta); FillOpen(src, e.Name, e.Type); foreach (var k in keys) if (src.Element(k) is { } v && it.Element(k) is { } old) old.ReplaceWith(new XElement(v)); }
        if (!string.IsNullOrEmpty(like)) Copy(like, "Pedtype", "RelationshipGroup", "DecisionMakerName", "Personality", "CombatInfo", "DefaultBrawlingStyle", "DefaultUnarmedWeapon", "DefaultGestureClipSet", "DefaultVisemeClipSet");
        if (!string.IsNullOrEmpty(walk)) Copy(walk, "ClipDictionaryName", "MovementClipSet", "StrafeClipSet", "MovementToStrafeClipSet");
        VehicleConvert.SaveXml(d, f); return new { name };
    }

    /// <summary>Ein einzelnes Teil als eigene Datei zum Bemalen im Live-Editor (Figuren in einem Stück enthalten alle Teile auf einmal).</summary>
    public static object PieceFile(string sessionDir, string name, string piece)
    {
        var (parts, props) = Pieces(Path.Combine(sessionDir, "stream"), name, f => Rel(sessionDir, f));
        var p = parts.Concat(props).FirstOrDefault(x => x.Name == piece) ?? throw new UserError("Dieses Teil gibt es nicht mehr.");
        if (p.File.Contains('^')) return new { file = p.File, ytds = p.Textures.Select(t => t.File).Distinct().ToList() };
        var y = new YddFile(); y.Load(File.ReadAllBytes(Path.Combine(sessionDir, p.File)));
        if (!y.Dict.TryGetValue(p.Hash, out var d)) throw new UserError("Dieses Teil ist nicht lesbar.");
        var file = Path.Combine(sessionDir, "vorschau", $"{name}-{piece}.ydr"); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new YdrFile { Drawable = d }.Save());
        return new { file = Rel(sessionDir, file), ytds = p.Textures.Select(t => t.File).Distinct().ToList() };
    }

    // ------------------------------------------------------------------ Export

    static string LuaLook(Look l)
    {
        if (l == null) return "nil";
        var c = l.Comps.Select(x => (i: Array.IndexOf(Comps, x.Key), x.Value)).Where(x => x.i >= 0 && x.Value.Length > 1 && x.Value[0] >= 0).OrderBy(x => x.i).Select(x => $"[{x.i}] = {{ {x.Value[0]}, {x.Value[1]} }}");
        var p = l.Props.Select(x => (i: Array.IndexOf(new[] { "head", "eyes", "ears", "mouth", "lhand", "rhand", "lwrist", "rwrist", "hip" }, x.Key), x.Value)).Where(x => x.i >= 0 && x.Value.Length > 1 && x.Value[0] >= 0).OrderBy(x => x.i).Select(x => $"[{x.i}] = {{ {x.Value[0]}, {x.Value[1]} }}");
        return $"{{ teile = {{ {string.Join(", ", c)} }}, extras = {{ {string.Join(", ", p)} }} }}";
    }

    public static object Export(string sessionDir, string cacheFile, MapCheck.Game game, string outDir, string resourceName, bool testCommand)
    {
        var safe = ExportMerge.ResName(string.IsNullOrWhiteSpace(resourceName) ? "figuren" : resourceName); var names = PedNames(sessionDir); var notes = Read(sessionDir); var cat = Load(cacheFile, game, false);
        if (names.Count == 0) throw new UserError("Es gibt keine Figur zum Exportieren.");
        var bad = names.FirstOrDefault(n => Animals.FindMeta(sessionDir, n).item == null && cat?.Peds.ContainsKey(n) != true);
        if (bad != null) throw new UserError($"„{bad}“ hat noch keinen Eintrag in der peds.meta. Bitte bei der Figur auf „Einstellungen ergänzen“ klicken.");
        var root = Path.Combine(outDir, safe);
        if (Directory.Exists(root))
        {
            if (Directory.EnumerateFileSystemEntries(root).Any() && !File.Exists(Path.Combine(root, "fxmanifest.lua"))) throw new UserError($"Der Ordner {root} existiert schon und ist keine FiveM-Resource. Bitte einen anderen Namen wählen.");
            Directory.Delete(root, true);
        }
        var stream = Path.Combine(root, "stream"); Directory.CreateDirectory(stream); var warnings = new List<string>(); int files = 0; var utf8 = new UTF8Encoding(false);
        void Put(string from, string to) { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(from, to, true); files++; if (new FileInfo(from).Length > 16 * 1024 * 1024) warnings.Add($"{Path.GetFileName(from)} ist größer als 16 MB. FiveM lädt solche Dateien oft nicht zuverlässig."); }
        foreach (var f in Directory.GetFiles(Path.Combine(sessionDir, "stream"))) Put(f, Path.Combine(stream, Path.GetFileName(f).ToLowerInvariant()));
        foreach (var n in names.Where(n => !File.Exists(Path.Combine(stream, n + ".ymt"))))
            if (FilesOf(sessionDir, n).FirstOrDefault(f => f.EndsWith(".ymt", StringComparison.OrdinalIgnoreCase)) is { } y) Put(y, Path.Combine(stream, n + ".ymt")); else if (Animals.FindMeta(sessionDir, n).item != null) warnings.Add($"{n}: Die Teile-Liste (.ymt) fehlt.");
        var fx = new StringBuilder("fx_version 'cerulean'\ngame 'gta5'\nlua54 'yes'\n\ndescription 'Figuren – erstellt mit dem GTA Tool'\n"); int i = 0; var data = new List<string>();
        foreach (var (f, d) in Animals.Metas(sessionDir, Animals.IsPedMeta)) if (d.Descendants("InitDatas").Elements().Any()) { var rel = $"data/peds{(i++ == 0 ? "" : i.ToString(Inv))}.meta"; Put(f, Path.Combine(root, rel)); data.Add(rel); }
        if (data.Count > 0) { fx.Append("\nfiles {\n"); foreach (var r in data) fx.Append($"    '{r}',\n"); fx.Append("}\n\n"); foreach (var r in data) fx.Append($"data_file 'PED_METADATA_FILE' '{r}'\n"); }
        string LookOf(string n) => LuaLook(notes.Peds.GetValueOrDefault(n)?.Look);
        var npcs = notes.Npcs.Where(x => names.Contains(x.Ped) && x.Pos is { Length: 4 }).ToList();
        if (npcs.Count > 0 || Session.FindOriginal(sessionDir) is { } o && File.Exists(Path.Combine(o.Dir, NpcFile)))
        {
            static string Q(string s) => string.IsNullOrEmpty(s) ? "nil" : $"'{Regex.Replace(s, "[^A-Za-z0-9_]", "")}'";
            File.WriteAllText(Path.Combine(root, NpcFile), NpcLua.Replace("--NPCS--", string.Concat(npcs.Select(x => FormattableString.Invariant($"    {{ modell = '{x.Ped}', pos = vector4({x.Pos[0]:0.00}, {x.Pos[1]:0.00}, {x.Pos[2]:0.00}, {x.Pos[3]:0.0}), szene = {Q(x.Scene)}, sicher = {(x.Safe ? "true" : "false")}, aussehen = {LookOf(x.Ped)} }},\n")))).TrimStart(), utf8);
            fx.Append($"\nclient_script '{NpcFile}'\n");
        }
        if (testCommand) { fx.Append("\nclient_script 'client.lua'\n"); File.WriteAllText(Path.Combine(root, "client.lua"), TestLua.Replace("--FIGUREN--", string.Concat(names.Select(n => $"    ['{n}'] = {{ aussehen = {LookOf(n)} }},\n"))), utf8); }
        File.WriteAllText(Path.Combine(root, "fxmanifest.lua"), fx.ToString(), utf8);
        notes.Peds = notes.Peds.Where(x => names.Contains(x.Key.ToLowerInvariant())).ToDictionary(x => x.Key, x => x.Value); notes.Npcs = npcs;
        File.WriteAllText(Path.Combine(root, NotesName), JsonSerializer.Serialize(notes, Program.JsonOpts), utf8);
        var first = names[0]; var rd = new StringBuilder($"Resource „{safe}“ – erstellt mit dem GTA Tool am {DateTime.Now:dd.MM.yyyy HH:mm}\n\nInstallation:\n  1. Den Ordner „{safe}“ in den resources-Ordner des Servers kopieren.\n  2. In der server.cfg eintragen:  ensure {safe}\n\nEnthaltene Figuren:\n");
        foreach (var n in names) rd.Append($"  {notes.Peds.GetValueOrDefault(n)?.Label ?? n}  –  Modellname: {n}{(Animals.FindMeta(sessionDir, n).item == null ? "  (ersetzt die GTA-Figur überall)" : "")}\n");
        if (npcs.Count > 0) rd.Append($"\nFeste NPCs: {npcs.Count}. Plätze und Verhalten stehen oben in {NpcFile}.\n");
        if (testCommand) rd.Append("\nTest im Spiel (Chat). Die Befehle kann jeder Spieler nutzen, im Live-Betrieb die client.lua entfernen:\n  /figur <name>     Figur vor dir erscheinen lassen\n  /figurweg         alle Test-Figuren entfernen\n  /ichbin <name>    selbst zu dieser Figur werden\n  /ichbin zurueck   wieder das vorherige Modell (Kleidung danach über dein Skin-Script neu laden)\n  /figurhier        eigenen Platz anzeigen (für feste NPCs im GTA Tool)\n");
        rd.Append($"\nAls Spieler-Modell im eigenen Script:\n  local model = joaat('{first}')\n  RequestModel(model) while not HasModelLoaded(model) do Wait(0) end\n  SetPlayerModel(PlayerId(), model)\n  SetModelAsNoLongerNeeded(model)\n");
        File.WriteAllText(Path.Combine(root, "LIESMICH.txt"), rd.ToString().Replace("\n", "\r\n"), new UTF8Encoding(true));
        return new { folder = root, files, names, npcs = npcs.Count, warnings };
    }

    const string LookLua = """
local function anziehen(ped, a)
    if not a then return end
    for teil, w in pairs(a.teile) do SetPedComponentVariation(ped, teil, w[1], w[2], 0) end
    ClearAllPedProps(ped)
    for platz, w in pairs(a.extras) do SetPedPropIndex(ped, platz, w[1], w[2], true) end
end

local function laden(model)
    if not IsModelInCdimage(model) or not IsModelAPed(model) then return false end
    RequestModel(model)
    local ende = GetGameTimer() + 10000
    while not HasModelLoaded(model) do
        if GetGameTimer() > ende then return false end
        Wait(0)
    end
    return true
end
""";

    const string NpcLua = "-- Feste NPCs (erstellt mit dem GTA Tool). pos = x, y, z (Boden), Blickrichtung\n" + "local NPCS = {\n--NPCS--}\n\n" + LookLua + """


local function hinstellen(n)
    local model = joaat(n.modell)
    if not laden(model) then return end
    n.ped = CreatePed(4, model, n.pos.x, n.pos.y, n.pos.z, n.pos.w, false, false)
    SetModelAsNoLongerNeeded(model)
    anziehen(n.ped, n.aussehen)
    SetEntityHeading(n.ped, n.pos.w)
    FreezeEntityPosition(n.ped, true)
    if n.sicher then
        SetEntityInvincible(n.ped, true)
        SetBlockingOfNonTemporaryEvents(n.ped, true)
    end
    if n.szene then TaskStartScenarioInPlace(n.ped, n.szene, 0, true) end
end

local function entfernen(n)
    if n.ped and DoesEntityExist(n.ped) then DeleteEntity(n.ped) end
    n.ped = nil
end

-- Nur in der Nähe vorhanden, das spart Leistung
CreateThread(function()
    while true do
        local ich = GetEntityCoords(PlayerPedId())
        for _, n in ipairs(NPCS) do
            local weit = #(ich - n.pos.xyz)
            if weit < 80.0 and not (n.ped and DoesEntityExist(n.ped)) then hinstellen(n)
            elseif weit > 100.0 and n.ped then entfernen(n) end
        end
        Wait(1000)
    end
end)

AddEventHandler('onResourceStop', function(res)
    if res ~= GetCurrentResourceName() then return end
    for _, n in ipairs(NPCS) do entfernen(n) end
end)

""";

    const string TestLua = "-- Test-Befehle für Figuren (erstellt mit dem GTA Tool). Kann im Live-Betrieb entfernt werden.\n" + "local FIGUREN = {\n--FIGUREN--}\nlocal da, vorher = {}, nil\n\n" + LookLua + """


local function sag(text) TriggerEvent('chat:addMessage', { args = { 'Figuren', text } }) end
local function namen() local l = {} for n in pairs(FIGUREN) do l[#l + 1] = n end table.sort(l) return table.concat(l, ', ') end

RegisterCommand('figur', function(_, args)
    local name = (args[1] or next(FIGUREN)):lower()
    local model = joaat(name)
    if not laden(model) then return sag(('„%s“ kennt das Spiel nicht. Vorhanden: %s'):format(name, namen())) end
    local ich = PlayerPedId()
    local p = GetOffsetFromEntityInWorldCoords(ich, 0.0, 2.0, 0.0)
    local ok, boden = GetGroundZFor_3dCoord(p.x, p.y, p.z + 1.0, false)
    local ped = CreatePed(4, model, p.x, p.y, ok and boden or p.z - 1.0, GetEntityHeading(ich) + 180.0, true, false)
    SetModelAsNoLongerNeeded(model)
    SetEntityAsMissionEntity(ped, true, true)
    SetBlockingOfNonTemporaryEvents(ped, true)
    if FIGUREN[name] then anziehen(ped, FIGUREN[name].aussehen) end
    da[#da + 1] = ped
end, false)

local function weg()
    for _, ped in ipairs(da) do if DoesEntityExist(ped) then DeleteEntity(ped) end end
    da = {}
end
RegisterCommand('figurweg', weg, false)

RegisterCommand('ichbin', function(_, args)
    local name = (args[1] or next(FIGUREN)):lower()
    local model = name == 'zurueck' and vorher or joaat(name)
    if not laden(model) then return sag(('„%s“ kennt das Spiel nicht. Vorhanden: %s'):format(name, namen())) end
    if name ~= 'zurueck' then vorher = vorher or GetEntityModel(PlayerPedId()) end
    SetPlayerModel(PlayerId(), model)
    SetModelAsNoLongerNeeded(model)
    if name == 'zurueck' then
        vorher = nil
        SetPedDefaultComponentVariation(PlayerPedId())
    elseif FIGUREN[name] then anziehen(PlayerPedId(), FIGUREN[name].aussehen) end
end, false)

-- Platz und Blickrichtung zum Einfügen ins GTA Tool (fester NPC)
RegisterCommand('figurhier', function()
    local ich = PlayerPedId()
    local p = GetEntityCoords(ich)
    local text = ('vector4(%.2f, %.2f, %.2f, %.1f)'):format(p.x, p.y, p.z - 1.0, GetEntityHeading(ich))
    sag(text)
    print(text)
end, false)

AddEventHandler('onResourceStop', function(res) if res == GetCurrentResourceName() then weg() end end)

""";
}
