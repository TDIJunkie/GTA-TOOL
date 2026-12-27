using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GtaBackend;

/// <summary>
/// Server-Check: durchsucht einen Ordner mit Resources nach Problemen (liest nur). Reparaturen stehen in ServerFix.cs.
/// Grenzwerte und Größenberechnung wie im FiveM-Server (ResourceStreamComponent.cpp: Meldung ab 16, 32, 48 und 64 MiB).
/// </summary>
public static class ServerCheck
{
    public const string BackupName = "GTA-Tool-Sicherung";
    const double MiB = 1024 * 1024;

    // ------------------------------------------------------------------ Ergebnis

    public class Hit
    {
        public string Res { get; set; }                 // Pfad der Resource ab dem geprüften Ordner
        public string File { get; set; }                // Pfad der Datei ab dem geprüften Ordner
        public long Size { get; set; }
        public string Modified { get; set; }
        public bool Started { get; set; } = true;
        public string Info { get; set; }
    }

    public class Finding
    {
        public string Id { get; set; }
        public string Kind { get; set; }
        public string Level { get; set; }               // err | warn | info
        public string Title { get; set; }
        public string Text { get; set; }
        public string Fix { get; set; }                 // shrink | pick | remove | manifest | kit | siren
        public List<Hit> Files { get; set; } = new();
        public Dictionary<string, string> Data { get; set; } = new();
    }

    internal class Res
    {
        public string Dir, Rel, Name;
        public bool HasManifest, Started = true;
        public string ManifestFile;
        public Manifest M;
        public List<FileInfo> Files = new();
        public IEnumerable<FileInfo> Stream => Files.Where(f => InStream(Dir, f.FullName));
    }

    internal static bool InStream(string res, string file)
    {
        var r = Path.GetRelativePath(res, file).Replace('\\', '/');
        return r.StartsWith("stream/", StringComparison.OrdinalIgnoreCase) && !r.Contains(".stream_raw", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ fxmanifest.lua

    internal class Manifest
    {
        public string Text;                              // ohne Kommentare
        public List<string> Scripts = new(), Files = new(), Deps = new();
        public List<(string type, string path)> Data = new();
        public bool IsMap;

        public bool Covers(string rel) => Files.Any(p => Match(p, rel));
        public static bool Match(string pattern, string rel)
        {
            pattern = Clean(pattern);
            if (!IsGlob(pattern)) return pattern.Equals(rel, StringComparison.OrdinalIgnoreCase);
            var sb = new StringBuilder("^");
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '/') { i++; sb.Append("(.*/)?"); } else sb.Append(".*");
                }
                else if (c == '*') sb.Append("[^/]*");
                else if (c == '?') sb.Append("[^/]");
                else if (c == '{') sb.Append("(");
                else if (c == '}') sb.Append(")");
                else if (c == ',') sb.Append("|");
                else sb.Append(Regex.Escape(c.ToString()));
            }
            try { return Regex.IsMatch(rel, sb + "$", RegexOptions.IgnoreCase); } catch (ArgumentException) { return true; }
        }
        public static bool IsGlob(string p) => p.IndexOfAny(new[] { '*', '?', '{' }) >= 0;
        public static string Clean(string p) { p = p.Replace('\\', '/').Trim(); while (p.StartsWith("./")) p = p[2..]; return p.TrimStart('/'); }

        public static Manifest Parse(string raw)
        {
            var t = Strip(raw);
            var m = new Manifest { Text = t };
            const string str = @"(?:'([^'\n]*)'|""([^""\n]*)"")";
            foreach (Match x in Regex.Matches(t, @"\b(client_scripts?|server_scripts?|shared_scripts?|files?|ui_page|loadscreen|dependency|dependencies|this_is_a_map)\s*\(?\s*(?:\{([^}]*)\}|" + str + ")", RegexOptions.IgnoreCase))
            {
                var body = x.Groups[2].Success ? Regex.Matches(x.Groups[2].Value, str).Select(s => s.Groups[1].Success ? s.Groups[1].Value : s.Groups[2].Value).ToList()
                    : new List<string> { x.Groups[3].Success ? x.Groups[3].Value : x.Groups[4].Value };
                switch (x.Groups[1].Value.ToLowerInvariant())
                {
                    case "file": case "files": m.Files.AddRange(body); break;
                    case "dependency": case "dependencies": m.Deps.AddRange(body); break;
                    case "this_is_a_map": m.IsMap = true; break;
                    default: m.Scripts.AddRange(body); break;
                }
            }
            foreach (Match x in Regex.Matches(t, @"\bdata_file\s*\(?\s*" + str + @"\s*\)?\s*\(?\s*" + str, RegexOptions.IgnoreCase))
                m.Data.Add(((x.Groups[1].Value + x.Groups[2].Value).ToUpperInvariant(), x.Groups[3].Value + x.Groups[4].Value));
            return m;
        }

        /// <summary>Lua-Kommentare entfernen, Texte in Anführungszeichen bleiben.</summary>
        static string Strip(string s)
        {
            var o = new StringBuilder();
            char q = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (q != 0) { o.Append(c); if (c == '\\' && i + 1 < s.Length) o.Append(s[++i]); else if (c == q || c == '\n') q = '\0'; continue; }
                if (c is '\'' or '"') { q = c; o.Append(c); continue; }
                if (c == '-' && i + 1 < s.Length && s[i + 1] == '-')
                {
                    int end;
                    if (string.CompareOrdinal(s, i + 2, "[[", 0, 2) == 0) { end = s.IndexOf("]]", i + 4, StringComparison.Ordinal); i = end < 0 ? s.Length : end + 1; }
                    else { end = s.IndexOf('\n', i); i = end < 0 ? s.Length : end - 1; }
                    o.Append(' ');
                    continue;
                }
                o.Append(c);
            }
            return o.ToString();
        }
    }

    // ------------------------------------------------------------------ Resources suchen

    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "cache", "$RECYCLE.BIN", "System Volume Information", BackupName };
    static bool Skipped(DirectoryInfo d) => d.Name.StartsWith('.') || Skip.Contains(d.Name) || (d.Attributes & FileAttributes.ReparsePoint) != 0;

    static List<DirectoryInfo> SubDirs(DirectoryInfo d) { try { return d.GetDirectories().Where(x => !Skipped(x)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList(); } catch { return new(); } }

    static string ManifestOf(string dir) => new[] { "fxmanifest.lua", "__resource.lua" }.Select(n => Path.Combine(dir, n)).FirstOrDefault(File.Exists);

    /// <summary>Wählt jemand den Server-Ordner statt „resources“, den richtigen Ordner darunter finden. Mehrere = auswählen lassen.</summary>
    static List<string> Roots(string root)
    {
        if (ManifestOf(root) != null || Path.GetFileName(root.TrimEnd('\\', '/')).Equals("resources", StringComparison.OrdinalIgnoreCase)) return new() { root };
        var found = new List<string>();
        void Look(DirectoryInfo d, int depth)
        {
            foreach (var s in SubDirs(d))
            {
                if (ManifestOf(s.FullName) != null) continue;
                if (s.Name.Equals("resources", StringComparison.OrdinalIgnoreCase) && HasResources(s, 0)) found.Add(s.FullName);
                else if (depth < 3 && !s.Name.StartsWith('[') && !s.Name.Equals("citizen", StringComparison.OrdinalIgnoreCase)) Look(s, depth + 1);
            }
        }
        Look(new DirectoryInfo(root), 0);
        return found.Count > 0 ? found : new() { root };
    }

    /// <summary>Viele Programme haben einen Ordner „resources“ – gemeint ist nur einer mit FiveM-Resources darin.</summary>
    static bool HasResources(DirectoryInfo d, int depth) => SubDirs(d).Any(s => ManifestOf(s.FullName) != null || depth < 3 && s.Name.StartsWith('[') && HasResources(s, depth + 1));

    static void Collect(DirectoryInfo d, string root, bool server, List<Res> list, List<Finding> bad)
    {
        var man = ManifestOf(d.FullName);
        var subs = SubDirs(d);
        // Sammelordner (z. B. Downloads), in dem zufällig auch eine fxmanifest.lua liegt: die Ordner darin prüfen
        if (man != null && d.FullName == root && subs.Count(s => ManifestOf(s.FullName) != null) > 1) man = null;
        bool lone = man == null && d.FullName != root && subs.Any(s => s.Name.Equals("stream", StringComparison.OrdinalIgnoreCase));
        if (man != null || lone)
        {
            var r = new Res { Dir = d.FullName, Rel = Rel(root, d.FullName), Name = d.Name, HasManifest = man != null, ManifestFile = man };
            if (r.Rel == ".") r.Rel = d.Name;
            try { r.M = Manifest.Parse(man != null ? File.ReadAllText(man) : ""); } catch { r.M = new Manifest { Text = "" }; }
            Gather(d, r.Files);
            list.Add(r);
            return;
        }
        foreach (var s in subs)
        {
            // FiveM sucht nur in Ordnern mit [Klammern] weiter
            if (server && !s.Name.StartsWith('[') && ManifestOf(s.FullName) == null && !SubDirs(s).Any(x => x.Name.Equals("stream", StringComparison.OrdinalIgnoreCase)))
            {
                var hidden = SubDirs(s).Where(x => ManifestOf(x.FullName) != null).ToList();
                if (hidden.Count > 0)
                {
                    bad.Add(new Finding
                    {
                        Kind = "hidden", Level = "warn", Title = $"{s.Name}: FiveM findet diesen Ordner nicht",
                        Text = hidden.Count == 1
                            ? $"Die Resource „{hidden[0].Name}“ liegt einen Ordner zu tief. Verschiebe sie eine Ebene nach oben – oder schreibe den Ordnernamen in eckige Klammern: [{s.Name}]."
                            : $"In diesem Ordner liegen {hidden.Count} Resources. Damit FiveM sie findet, muss der Ordnername in eckigen Klammern stehen: [{s.Name}].",
                        Files = hidden.Select(x => new Hit { Res = Rel(root, x.FullName), File = Rel(root, x.FullName) }).ToList(),
                    });
                    continue;
                }
            }
            Collect(s, root, server, list, bad);
        }
    }

    static void Gather(DirectoryInfo d, List<FileInfo> files)
    {
        try { files.AddRange(d.GetFiles()); } catch { }
        foreach (var s in SubDirs(d)) Gather(s, files);
    }

    internal static string Rel(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    // ------------------------------------------------------------------ server.cfg (nur Start-Zeilen, sonst nichts)

    static (HashSet<string> started, string file)? ReadCfg(string root, List<Res> all, List<Finding> list)
    {
        string cfg = null;
        for (var d = new DirectoryInfo(root); d != null && cfg == null; d = d.Parent)
        {
            var f = Path.Combine(d.FullName, "server.cfg");
            if (File.Exists(f)) cfg = f;
            if (d.Name.Equals("resources", StringComparison.OrdinalIgnoreCase)) { f = Path.Combine(d.Parent?.FullName ?? "", "server.cfg"); if (File.Exists(f)) cfg ??= f; break; }
        }
        if (cfg == null) return null;
        var on = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        void Read(string file)
        {
            if (!File.Exists(file) || !seen.Add(Path.GetFullPath(file))) return;
            foreach (var line in File.ReadLines(file))
            {
                var m = Regex.Match(line, @"^\s*(ensure|start|stop|exec)\s+(""[^""]*""|[^\s#;]+)", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var cmd = m.Groups[1].Value.ToLowerInvariant();
                var what = m.Groups[2].Value.Trim('"');
                if (cmd == "exec") { Read(Path.Combine(Path.GetDirectoryName(cfg)!, what)); continue; }
                var hits = what.StartsWith('[')
                    ? all.Where(r => r.Rel.Split('/').SkipLast(1).Contains(what, StringComparer.OrdinalIgnoreCase)).Select(r => r.Name).ToList()
                    : all.Where(r => r.Name.Equals(what, StringComparison.OrdinalIgnoreCase)).Select(r => r.Name).ToList();
                if (cmd == "stop") { foreach (var h in hits) on.Remove(h); continue; }
                foreach (var h in hits) on.Add(h);
                if (hits.Count == 0 && !what.StartsWith('[')) missing.Add(what);
            }
        }
        Read(cfg);
        // Abhängigkeiten startet FiveM mit
        for (bool more = true; more;)
        {
            more = false;
            foreach (var r in all.Where(r => on.Contains(r.Name)))
                foreach (var dep in r.M.Deps) if (all.Any(x => x.Name.Equals(dep, StringComparison.OrdinalIgnoreCase)) && on.Add(dep)) more = true;
        }
        // Diese Resources bringt FiveM selbst mit
        var builtin = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chat", "monitor", "webpack", "yarn", "sessionmanager", "mapmanager", "spawnmanager", "hardcap", "rconlog", "baseevents", "basic-gamemode", "fivem", "playernames", "money", "player-data", "ped-money-drops", "runcode", "example-loadscreen", "chat-theme-gtao", "fivem-map-hipster", "fivem-map-skater", "sessionmanager-rdr3", "redm-map-one" };
        missing = missing.Distinct(StringComparer.OrdinalIgnoreCase).Where(m => !builtin.Contains(m)).ToList();
        foreach (var m in missing)
            list.Add(new Finding { Kind = "cfg", Level = "warn", Title = $"{m}: wird gestartet, ist aber nicht da", Text = $"In der server.cfg steht „ensure {m}“, eine Resource mit diesem Namen gibt es aber nicht. Prüfe die Schreibweise oder lösche die Zeile." });
        return (on, cfg);
    }

    // ------------------------------------------------------------------ Dateien prüfen

    static readonly Dictionary<string, int[]> Versions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".ytd"] = new[] { 13 }, [".ydr"] = new[] { 165 }, [".ydd"] = new[] { 165 }, [".yft"] = new[] { 162 }, [".ybn"] = new[] { 43 }, [".ycd"] = new[] { 46 },
        [".ymap"] = new[] { 2 }, [".ytyp"] = new[] { 2 },
    };
    static readonly HashSet<string> GtaExt = new(StringComparer.OrdinalIgnoreCase) { ".ytd", ".ydr", ".ydd", ".yft", ".ybn", ".ycd", ".ymap", ".ytyp", ".ymt", ".ymf", ".ynv", ".ynd", ".ypt", ".yld", ".yed", ".ywr", ".yvr", ".yfd", ".gfx" };

    internal static uint MemSize(uint flags)
    {
        uint sum = ((flags >> 27) & 1) + (((flags >> 26) & 1) << 1) + (((flags >> 25) & 1) << 2) + (((flags >> 24) & 1) << 3) + (((flags >> 17) & 0x7F) << 4)
            + (((flags >> 11) & 0x3F) << 5) + (((flags >> 7) & 0xF) << 6) + (((flags >> 5) & 3) << 7) + (((flags >> 4) & 1) << 8);
        return (0x200u << (int)(flags & 0xF)) * sum;
    }

    internal static (string magic, int version, uint virt, uint phys) Header(string file)
    {
        var b = new byte[16];
        using var f = File.OpenRead(file);
        int n = f.ReadAtLeast(b, 16, false);
        var magic = Encoding.Latin1.GetString(b, 0, Math.Min(n, 4));
        return n < 16 ? (magic, 0, 0, 0) : (magic, BitConverter.ToInt32(b, 4), MemSize(BitConverter.ToUInt32(b, 8)), MemSize(BitConverter.ToUInt32(b, 12)));
    }

    /// <summary>null = in Ordnung, sonst der Grund auf Deutsch.</summary>
    static string Broken(FileInfo f, (string magic, int version, uint virt, uint phys) h, bool deep)
    {
        var ext = f.Extension.ToLowerInvariant();
        if (f.Length == 0) return "Die Datei ist leer (0 Byte) – vermutlich wurde ein Upload oder Download abgebrochen.";
        if (h.magic == "FXAP") return null;
        if (f.Length < 400 && File.ReadAllText(f.FullName).StartsWith("version https://git-lfs")) return "Das ist nur ein Platzhalter von GitHub (Git LFS), nicht die echte Datei. Lade die Resource noch einmal als fertiges Paket herunter.";
        if (!Versions.TryGetValue(ext, out var want)) return null;
        if (h.magic != "RSC7")
        {
            if (h.magic.StartsWith('<') || h.magic.StartsWith("\u00EF\u00BB\u00BF")) return "Das ist eine Textdatei (XML) mit falscher Endung. Sie muss erst in eine GTA-Datei umgewandelt werden.";
            if (ext is ".ymap" or ".ytyp" && h.magic is "PSIN" or "RBF0") return null;
            if (h.magic.All(c => c == '\0')) return "Die Datei enthält nur Nullen – sie wurde beim Kopieren beschädigt.";
            return "Die Datei hat keinen gültigen GTA-Dateikopf. Sie ist beschädigt oder gar keine GTA-Datei.";
        }
        if (!want.Contains(h.version)) return $"Der Inhalt passt nicht zur Endung {ext} (Kennung {h.version} statt {want[0]}). Wahrscheinlich wurde die Datei falsch umbenannt.";
        if (!deep) return null;
        long total = 0, need = (long)h.virt + h.phys;
        try
        {
            using var s = File.OpenRead(f.FullName);
            s.Position = 16;
            using var z = new DeflateStream(s, CompressionMode.Decompress);
            var buf = new byte[1 << 17];
            for (int n; total < need && (n = z.Read(buf, 0, buf.Length)) > 0;) total += n;
        }
        catch (InvalidDataException) { return "Der Inhalt lässt sich nicht entpacken – die Datei ist beschädigt."; }
        // Einige Programme lassen leere Seiten am Ende weg – nur melden, wenn deutlich etwas fehlt
        return total < need / 2 ? $"Die Datei ist unvollständig: Es sind nur {total / MiB:0.0} von {need / MiB:0.0} MB vorhanden." : null;
    }

    /// <summary>Namen der Objektlisten aus GTA (vom Interior-Bereich gesammelt); leer, wenn es die Liste noch nicht gibt.</summary>
    static HashSet<string> GtaYtyps(string vanillaCache)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var f = string.IsNullOrEmpty(vanillaCache) ? null : Path.Combine(Path.GetDirectoryName(vanillaCache)!, "gta-ytyps.json");
        try { if (f != null && File.Exists(f)) foreach (Match m in Regex.Matches(File.ReadAllText(f), @"""([^""]+)""\s*:\s*\[")) set.Add(m.Groups[1].Value); } catch (IOException) { }
        return set;
    }

    static string Hash(string file) { using var s = File.OpenRead(file); return Convert.ToHexString(SHA1.HashData(s)); }

    // ------------------------------------------------------------------ Prüfung

    class Def { public Res R; public string File, Name, Extra; public string Key; }

    public static object Scan(string root, bool deep, string cancelFile, MapCheck.Game game, string vanillaCache)
    {
        if (!Directory.Exists(root)) throw new UserError("Der Ordner wurde nicht gefunden.");
        var roots = Roots(Path.GetFullPath(root));
        if (roots.Count > 1) return new { choose = roots };
        root = roots[0].TrimEnd('\\', '/');
        if (root.EndsWith(':')) root += "\\";
        void Check() { if (!string.IsNullOrEmpty(cancelFile) && File.Exists(cancelFile)) throw new UserError("Abgebrochen."); }

        Program.Progress("Resources werden gesucht …", 1);
        var list = new List<Finding>();
        var all = new List<Res>();
        bool server = root.Replace('\\', '/').Split('/').Any(p => p.Equals("resources", StringComparison.OrdinalIgnoreCase));
        Collect(new DirectoryInfo(root), root, server, all, list);
        if (all.Count == 0) throw new UserError("In diesem Ordner wurden keine Resources gefunden. Wähle den Ordner „resources“ deines Servers oder eine einzelne Resource (Ordner mit fxmanifest.lua).");
        var cfg = ReadCfg(root, all, list);
        if (cfg != null) foreach (var r in all) r.Started = r.HasManifest && cfg.Value.started.Contains(r.Name);
        // Nichts davon erkannt (z. B. nur ein Teil des Servers gewählt): Start-Angabe weglassen statt alles als „aus“ zu melden
        bool known = cfg != null && all.Any(r => r.Started);
        if (!known) foreach (var r in all) r.Started = true;
        Check();

        Hit HitOf(Res r, string file, string info = null)
        {
            var f = new FileInfo(file);
            return new Hit { Res = r.Rel, File = Rel(root, file) is var x && x == "." ? r.Rel : x, Size = f.Exists ? f.Length : 0, Modified = f.Exists ? f.LastWriteTime.ToString("dd.MM.yyyy HH:mm") : null, Started = r.Started, Info = info };
        }
        // Betrifft es nur Resources, die gar nicht gestartet werden, ist es höchstens ein Hinweis
        string Lv(string level, IEnumerable<Res> who) => who.All(r => !r.Started) ? "info" : level;

        // ---- Stream-Dateien
        var streams = all.SelectMany(r => r.Stream.Where(f => GtaExt.Contains(f.Extension)).Select(f => (r, f))).ToList();
        var found = new ConcurrentBag<Finding>();
        int done = 0, locked = 0;
        long bytes = streams.Sum(s => s.f.Length), did = 0;
        Parallel.ForEach(streams, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) }, (s, state) =>
        {
            if (state.IsStopped) return;
            var (r, f) = s;
            try
            {
                var h = f.Length >= 16 ? Header(f.FullName) : ("", 0, 0u, 0u);
                if (h.Item1 == "FXAP") Interlocked.Increment(ref locked);
                else if (h.Item1 == "RSC8")
                    found.Add(new Finding { Kind = "gen9", Level = Lv("err", new[] { r }), Title = f.Name, Text = "Diese Datei ist für GTA V Enhanced gemacht. FiveM benutzt GTA V Legacy und kann sie nicht laden. Besorge dir die Legacy-Fassung.", Fix = "remove", Files = { HitOf(r, f.FullName) } });
                else if (Broken(f, h, deep) is { } why)
                    found.Add(new Finding { Kind = "broken", Level = Lv("err", new[] { r }), Title = f.Name, Text = why, Fix = "remove", Files = { HitOf(r, f.FullName) } });
                else if (h.Item1 == "RSC7")
                {
                    var (_, _, virt, phys) = h;
                    if (Math.Max(virt, phys) > 16 * MiB)
                    {
                        bool tex = phys > 16 * MiB && f.Extension.ToLowerInvariant() is ".ytd" or ".ydr" or ".yft" or ".ydd" && phys > 16 * MiB;
                        double mb = Math.Max(virt, phys) / MiB;
                        found.Add(new Finding
                        {
                            Kind = "size", Level = Lv(mb > 48 ? "err" : mb > 32 ? "warn" : "info", new[] { r }), Title = f.Name, Fix = tex ? "shrink" : null,
                            Text = tex ? $"Braucht {phys / MiB:0.0} MB Grafikspeicher, empfohlen sind höchstens 16 MB."
                                : $"Braucht {mb:0.0} MB Speicher, empfohlen sind höchstens 16 MB. Das liegt am Modell, nicht an den Texturen – es müsste in Blender vereinfacht oder aufgeteilt werden.",
                            Files = { HitOf(r, f.FullName, $"{mb:0.0} MB im Spiel") }, Data = { ["mb"] = mb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) },
                        });
                    }
                }
            }
            catch (IOException ex) { Program.Log($"[check] {f.Name}: {ex.Message}"); }
            catch (UnauthorizedAccessException ex) { Program.Log($"[check] {f.Name}: {ex.Message}"); }
            var b = Interlocked.Add(ref did, f.Length);
            if (Interlocked.Increment(ref done) % 40 == 0)
            {
                if (!string.IsNullOrEmpty(cancelFile) && File.Exists(cancelFile)) { state.Stop(); return; }
                Program.Progress($"Dateien werden geprüft ({done}/{streams.Count}) …", 3 + (int)(75 * b / Math.Max(1, bytes)));
            }
        });
        Check();
        list.AddRange(found.OrderBy(f => f.Title, StringComparer.OrdinalIgnoreCase));

        // ---- gleicher Dateiname mehrfach. _manifest.ymf gehört in jede Karte und wird von FiveM je Resource geladen.
        Program.Progress("Doppelte Dateien werden gesucht …", 80);
        foreach (var g in streams.Where(s => !s.f.Name.Equals("_manifest.ymf", StringComparison.OrdinalIgnoreCase)).GroupBy(s => s.f.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            Check();
            var on = g.Where(x => x.r.Started).ToList();
            bool same = g.Select(x => x.f.Length).Distinct().Count() == 1 && g.Select(x => Hash(x.f.FullName)).Distinct().Count() == 1;
            bool live = on.Count > 1;
            bool map = g.Key.EndsWith(".ymap", StringComparison.OrdinalIgnoreCase) || g.Key.EndsWith(".ybn", StringComparison.OrdinalIgnoreCase);
            list.Add(new Finding
            {
                Kind = same ? "same" : "dup", Level = !live ? "info" : same ? "info" : "warn", Title = g.Key, Fix = "pick",
                Text = (same ? "Alle Fassungen sind genau gleich. Eine reicht." : map
                    ? "Mehrere Karten ändern dieselbe Stelle. Es wird nur eine Fassung geladen – in der anderen können Wände, Böden oder Objekte fehlen."
                    : "Die Dateien heißen gleich, sind aber verschieden. FiveM benutzt nur eine davon, die andere sieht im Spiel falsch aus oder fehlt.")
                    + (live ? "" : " Zurzeit wird höchstens eine dieser Resources gestartet, deshalb stört es im Moment nicht."),
                Files = g.OrderByDescending(x => x.r.Started).ThenByDescending(x => x.f.LastWriteTimeUtc).Select(x => HitOf(x.r, x.f.FullName)).ToList(),
                Data = { ["live"] = live ? "1" : "" },
            });
        }

        // ---- gleicher Resource-Name
        foreach (var g in all.Where(r => r.HasManifest).GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            list.Add(new Finding { Kind = "resname", Level = Lv("err", g), Title = g.Key, Text = "Es gibt mehrere Resources mit diesem Namen. FiveM lädt nur eine davon, und welche das ist, ist Zufall. Lösche die alte oder benenne sie um.", Files = g.Select(r => HitOf(r, r.Dir)).ToList() });

        Program.Progress("Einstellungen und Metas werden geprüft …", 86);
        var vehicles = new List<Def>(); var weapons = new List<Def>(); var peds = new List<Def>(); var handling = new List<Def>(); var kits = new List<Def>(); var sirens = new List<Def>();
        var gtaYtyps = GtaYtyps(vanillaCache);
        foreach (var r in all) { Check(); CheckResource(r, root, list, HitOf, Lv, vehicles, weapons, peds, handling, kits, sirens, gtaYtyps); }

        void Doubles(List<Def> defs, string kind, string level, string title, string text)
        {
            foreach (var g in defs.GroupBy(d => d.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                if (kind == "handling" && g.Select(d => d.Extra).Distinct().Count() == 1) continue;   // gleiche Werte stören nicht
                bool live = g.Where(d => d.R.Started).Count() > 1;
                var f = new Finding { Kind = kind, Level = live ? level : "info", Title = string.Format(title, g.First().Name), Text = text, Files = g.Select(d => HitOf(d.R, d.File, kind is "kit" or "siren" ? d.Extra : null)).ToList(), Data = { ["name"] = g.First().Name, ["live"] = live ? "1" : "" } };
                if (kind is "kit" or "siren") { f.Fix = kind; f.Data["id"] = g.Key; }
                list.Add(f);
            }
        }
        Doubles(vehicles, "spawn", "err", "Fahrzeug „{0}“", "Dieser Spawn-Name ist mehrfach vergeben. Es kommt nur eines der Fahrzeuge ins Spiel, oft mit falschen Teilen oder falschem Fahrverhalten. Benenne eines im Bereich Fahrzeuge um (Spawn-Name ändern) oder entferne es.");
        Doubles(weapons, "spawn", "err", "Waffe „{0}“", "Diese Waffe ist mehrfach eingetragen. Nur ein Eintrag gilt. Entferne eine der Resources oder benenne eine Waffe um.");
        Doubles(peds, "spawn", "err", "Figur „{0}“", "Diese Figur oder dieses Tier ist mehrfach eingetragen. Nur ein Eintrag gilt.");
        Doubles(handling, "handling", "warn", "Fahrverhalten „{0}“", "Mehrere Fahrzeuge benutzen denselben Handling-Namen mit verschiedenen Werten. Es gilt nur einer davon, deshalb fährt sich eines anders als gedacht.");
        Doubles(kits.GroupBy(k => (k.R, k.Key, k.Name)).Select(g => g.First()).ToList(), "kit", "warn", "Tuning-Nummer {0}", "Mehrere Fahrzeuge benutzen dieselbe Tuning-Nummer (Modkit-ID). Dann zeigt der Tuner falsche oder gar keine Teile an.");
        Doubles(sirens.GroupBy(k => (k.R, k.Key)).Select(g => g.First()).ToList(), "siren", "warn", "Blaulicht-Nummer {0}", "Mehrere Fahrzeuge benutzen dieselbe Blaulicht-Nummer (Sirenen-ID). Dann blinkt es am falschen Platz oder in der falschen Farbe.");

        // ---- Fahrzeug eingetragen, aber kein Modell da
        var models = streams.Where(s => s.f.Extension.Equals(".yft", StringComparison.OrdinalIgnoreCase)).Select(s => Path.GetFileNameWithoutExtension(s.f.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var gta = string.IsNullOrEmpty(vanillaCache) ? null : Vanilla.Load(vanillaCache);
        if (gta != null)
            foreach (var v in vehicles.Where(v => !models.Contains(v.Name) && !gta.Vehicles.ContainsKey(v.Name)))
                list.Add(new Finding { Kind = "model", Level = Lv("err", new[] { v.R }), Title = $"Fahrzeug „{v.Name}“", Text = $"Das Fahrzeug ist eingetragen, aber die Modelldatei {v.Name}.yft fehlt. Es lässt sich nicht spawnen.", Files = { HitOf(v.R, v.File) } });

        // Ist eine ganze Resource doppelt, sind alle ihre Dateien doppelt – das eine Problem reicht als Meldung
        var twice = list.Where(f => f.Kind == "resname").Select(f => f.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        static string Last(string p) => p.Split('/')[^1];
        list.RemoveAll(f => f.Kind is "dup" or "same" or "spawn" or "handling" or "kit" or "siren" && f.Files.Select(h => h.Res).Distinct().Count() > 1 && f.Files.Select(h => Last(h.Res)).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 && twice.Contains(Last(f.Files[0].Res)));

        int id = 0;
        foreach (var f in list) f.Id = (++id).ToString();
        Program.Progress("Fertig.", 100);
        var order = new Dictionary<string, int> { ["err"] = 0, ["warn"] = 1, ["info"] = 2 };
        return new
        {
            root,
            findings = list.OrderBy(f => order[f.Level]).ToList(),
            resources = all.Count,
            started = known ? all.Count(r => r.Started) : (int?)null,
            cfg = known ? Path.GetFileName(cfg!.Value.file) : null,
            files = streams.Count,
            bytes,
            locked,
            deep,
            gta = gta != null,
            names = all.Select(r => new { rel = r.Rel, name = r.Name, dir = r.Dir, started = r.Started }).ToList(),
        };
    }

    // ------------------------------------------------------------------ eine Resource: Manifest und Metas

    static void CheckResource(Res r, string root, List<Finding> list, Func<Res, string, string, Hit> hit, Func<string, IEnumerable<Res>, string> lv,
        List<Def> vehicles, List<Def> weapons, List<Def> peds, List<Def> handling, List<Def> kits, List<Def> sirens, HashSet<string> gtaYtyps)
    {
        var me = new[] { r };
        void Add(string kind, string level, string title, string text, string fix = null, Dictionary<string, string> data = null, IEnumerable<string> files = null) => list.Add(new Finding
        {
            Kind = kind, Level = lv(level, me), Title = title, Text = text, Fix = fix, Data = data ?? new(),
            Files = (files ?? new[] { r.ManifestFile ?? r.Dir }).Select(f => hit(r, f, null)).ToList(),
        });
        var rels = r.Files.ToDictionary(f => Rel(r.Dir, f.FullName), f => f, StringComparer.OrdinalIgnoreCase);
        var streamNames = r.Stream.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var maps = r.Stream.Where(f => f.Extension.Equals(".ymap", StringComparison.OrdinalIgnoreCase)).ToList();
        var ytyps = r.Stream.Where(f => f.Extension.Equals(".ytyp", StringComparison.OrdinalIgnoreCase)).ToList();

        if (!r.HasManifest)
        {
            list.Add(new Finding
            {
                Kind = "manifest", Level = "warn", Title = $"{r.Name}: fxmanifest.lua fehlt", Fix = "manifest", Data = { ["what"] = "create", ["res"] = r.Dir },
                Text = "Ohne diese Datei erkennt FiveM den Ordner nicht als Resource und lädt nichts daraus.", Files = { hit(r, r.Dir, null) },
            });
            return;
        }
        if (Path.GetFileName(r.ManifestFile) == "fxmanifest.lua" && !Regex.IsMatch(r.M.Text, @"\bfx_version\b"))
            Add("manifest", "err", $"{r.Name}: fx_version fehlt", "In der fxmanifest.lua fehlt die Zeile fx_version. FiveM startet die Resource dann nicht.", "manifest", new() { ["what"] = "fxversion", ["res"] = r.Dir });

        // Dateien, die im Manifest stehen, aber fehlen
        var gone = r.M.Scripts.Concat(r.M.Files).Select(Manifest.Clean)
            .Where(p => p.Length > 0 && !p.StartsWith('@') && !p.Contains("://") && !Manifest.IsGlob(p) && !rels.ContainsKey(p) && !File.Exists(Path.Combine(r.Dir, p)) && !Directory.Exists(Path.Combine(r.Dir, p)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (gone.Count > 0)
            Add("missing", "warn", $"{r.Name}: {(gone.Count == 1 ? "eine Datei fehlt" : gone.Count + " Dateien fehlen")}", "Diese Dateien stehen in der fxmanifest.lua, sind aber nicht im Ordner: " + string.Join(", ", gone.Take(8)) + (gone.Count > 8 ? $" und {gone.Count - 8} weitere" : "") + ".");

        // Metas: angemeldet, vorhanden, für Spieler freigegeben
        var notSent = new List<string>();
        var metas = new List<(string type, FileInfo f)>();
        foreach (var (type, raw) in r.M.Data)
        {
            var p = Manifest.Clean(raw);
            if (type == "DLC_ITYP_REQUEST" || type.StartsWith("AUDIO_") || p.StartsWith('@')) continue;
            var hits = Manifest.IsGlob(p) ? rels.Where(x => Manifest.Match(p, x.Key)).ToList() : rels.Where(x => x.Key.Equals(p, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0 && !Manifest.IsGlob(p) && !gone.Contains(p, StringComparer.OrdinalIgnoreCase) && Path.HasExtension(p) && !streamNames.Contains(Path.GetFileName(p)))
                Add("missing", "warn", $"{r.Name}: {Path.GetFileName(p)} fehlt", $"In der fxmanifest.lua ist „{p}“ als {type} eingetragen, die Datei gibt es aber nicht.");
            foreach (var (rel, f) in hits)
            {
                metas.Add((type, f));
                if (!InStream(r.Dir, f.FullName) && !r.M.Covers(rel)) notSent.Add(rel);
            }
        }
        notSent = notSent.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (notSent.Count > 0)
            Add("manifest", "err", $"{r.Name}: Dateien werden nicht mitgeschickt", "Diese Dateien sind angemeldet, stehen aber nicht unter files. Die Spieler bekommen sie deshalb nicht: " + string.Join(", ", notSent) + ".", "manifest", new() { ["what"] = "files", ["res"] = r.Dir, ["list"] = string.Join("\n", notSent) });

        // Karten und Objektlisten
        var asked = r.M.Data.Where(d => d.type == "DLC_ITYP_REQUEST").Select(d => Manifest.Clean(d.path)).ToList();
        var silent = ytyps.Where(y => !asked.Any(a => Manifest.Match(a, Rel(r.Dir, y.FullName)) || Manifest.Match(Path.GetFileName(a), y.Name))).Select(y => Rel(r.Dir, y.FullName)).ToList();
        // Mit _manifest.ymf holt sich das Spiel die Listen über die Karten selbst; Ersatz für eine GTA-Liste braucht keine Anmeldung
        silent.RemoveAll(y => gtaYtyps.Contains(Path.GetFileNameWithoutExtension(y)));
        if (silent.Count > 0 && !streamNames.Contains("_manifest.ymf"))
            Add("manifest", maps.Count > 0 ? "info" : "warn", $"{r.Name}: Objektliste nicht angemeldet", "Ohne diese Anmeldung kennt das Spiel die eigenen Objekte meistens nicht, sie bleiben dann unsichtbar: " + string.Join(", ", silent.Select(Path.GetFileName)) + ". Siehst du im Spiel alle Objekte, musst du nichts ändern.", "manifest", new() { ["what"] = "ytyp", ["res"] = r.Dir, ["list"] = string.Join("\n", silent) });
        if (maps.Count > 0 && !r.M.IsMap)
            Add("manifest", "warn", $"{r.Name}: nicht als Karte angemeldet", "Die Resource enthält Karten-Dateien (.ymap), es fehlt aber die Zeile this_is_a_map 'yes'. Die Karte erscheint dann oft nicht.", "manifest", new() { ["what"] = "map", ["res"] = r.Dir });

        // Inhalt der Metas
        foreach (var (type, f) in metas.GroupBy(m => (m.type, m.f.FullName.ToLowerInvariant())).Select(g => g.First()))
        {
            if (f.Extension.ToLowerInvariant() is not (".meta" or ".xml") || f.Length == 0 || f.Length > 40 * MiB) { if (f.Length == 0) Add("meta", "err", f.Name, "Die Datei ist leer.", files: new[] { f.FullName }); continue; }
            string text;
            try { text = File.ReadAllText(f.FullName); } catch (IOException) { continue; }
            if (text.StartsWith("FXAP") || text.StartsWith("PSIN") || text.StartsWith("RBF0")) continue;
            XElement x;
            try { x = MetaData.ParseXml(text).Root; }
            catch (System.Xml.XmlException ex)
            {
                Add("meta", "err", f.Name, $"Die Datei hat einen Schreibfehler in Zeile {ex.LineNumber}. Das Spiel lädt sie dann gar nicht oder nur zum Teil. Oft fehlt dort ein schließendes Zeichen wie „>“ oder ein Ende wie „</Item>“.", files: new[] { f.FullName });
                continue;
            }
            if (x == null) continue;
            Def D(string key, string name, string extra = null) => new() { R = r, File = f.FullName, Key = key, Name = name, Extra = extra };
            static string V(XElement e, string n) => e?.Element(n) is { } c ? (c.Attribute("value")?.Value ?? c.Value).Trim() : null;
            switch (type)
            {
                case "VEHICLE_METADATA_FILE":
                    foreach (var i in x.Element("InitDatas")?.Elements("Item") ?? Enumerable.Empty<XElement>()) if (V(i, "modelName") is { Length: > 0 } n) vehicles.Add(D(n, n));
                    break;
                case "PED_METADATA_FILE":
                    foreach (var i in x.Element("InitDatas")?.Elements("Item") ?? Enumerable.Empty<XElement>()) if (V(i, "Name") is { Length: > 0 } n) peds.Add(D(n, n));
                    break;
                case "WEAPONINFO_FILE": case "WEAPONINFO_FILE_PATCH":
                    foreach (var i in x.Descendants("Item").Where(i => (string)i.Attribute("type") == "CWeaponInfo")) if (V(i, "Name") is { Length: > 0 } n) weapons.Add(D(n, n));
                    break;
                case "HANDLING_FILE":
                    foreach (var i in x.Element("HandlingData")?.Elements("Item") ?? Enumerable.Empty<XElement>()) if (V(i, "handlingName") is { Length: > 0 } n) handling.Add(D(n, n, Regex.Replace(i.ToString(SaveOptions.DisableFormatting), @"\s+", "")));
                    break;
                case "CARCOLS_FILE":
                    foreach (var i in x.Element("Kits")?.Elements("Item") ?? Enumerable.Empty<XElement>()) if (V(i, "id") is { Length: > 0 } n && n != "0") kits.Add(D(n, n, V(i, "kitName")));
                    foreach (var i in x.Element("Sirens")?.Elements("Item") ?? Enumerable.Empty<XElement>()) if (V(i, "id") is { Length: > 0 } n && n != "0") sirens.Add(D(n, n, V(i, "name")));
                    break;
            }
        }
    }
}
