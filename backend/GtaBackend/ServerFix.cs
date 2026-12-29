using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Reparaturen für den Server-Check. Jede Änderung liegt vorher als Kopie im Ordner „GTA-Tool-Sicherung“ neben „resources“
/// (nicht darin, sonst würde FiveM die Kopien mitladen) und lässt sich komplett zurücknehmen.
/// </summary>
public static class ServerFix
{
    class Step { public string File { get; set; } public string Copy { get; set; } public string Kind { get; set; } }   // changed | moved | created
    class Log { public string Root { get; set; } public string Title { get; set; } public string Time { get; set; } public List<Step> Steps { get; set; } = new(); }

    /// <summary>Eine Reparatur mit Sicherung. Geht etwas schief, wird alles bisher Geänderte zurückgeholt.</summary>
    class Job
    {
        public readonly string Root, Dir;
        public readonly Log L;
        public Job(string root, string title)
        {
            Root = Path.GetFullPath(root);
            var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var dir = Path.Combine(BackupRoot(Root), stamp);
            for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(BackupRoot(Root), $"{stamp}_{i}");
            Dir = dir;
            L = new Log { Root = Root, Title = title, Time = DateTime.Now.ToString("dd.MM.yyyy HH:mm") };
        }
        string Inside(string file)
        {
            var f = Path.GetFullPath(file);
            if (!f.StartsWith(Root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new UserError("Die Datei liegt nicht im geprüften Ordner.");
            return f;
        }
        string Copy(string f)
        {
            var rel = Path.GetRelativePath(Root, f);
            var to = Path.Combine(Dir, "dateien", rel);
            if (!File.Exists(to)) { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(f, to); }
            return Path.Combine("dateien", rel);
        }
        void Note(Step s) { L.Steps.Add(s); Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "liste.json"), JsonSerializer.Serialize(L)); }
        public void Write(string file, byte[] data)
        {
            var f = Inside(file);
            if (File.Exists(f)) { var c = Copy(f); if (!L.Steps.Any(s => s.File == f)) Note(new Step { File = f, Copy = c, Kind = "changed" }); }
            else Note(new Step { File = f, Kind = "created" });
            // Erst daneben schreiben, dann austauschen – bei vollem Datenträger bleibt das Original ganz
            var tmp = f + ".neu";
            try { File.WriteAllBytes(tmp, data); File.Move(tmp, f, true); } finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        public void Remove(string file)
        {
            var f = Inside(file);
            if (!File.Exists(f)) return;
            Note(new Step { File = f, Copy = Copy(f), Kind = "moved" });
            File.Delete(f);
        }
        public object Done(object extra = null) => new { backup = L.Steps.Count > 0 ? Dir : null, files = L.Steps.Count, extra };
        public T Try<T>(Func<T> work)
        {
            try { return work(); }
            catch { if (L.Steps.Count > 0) try { Back(Dir, L); Directory.Delete(Dir, true); } catch (Exception ex) { Program.Log($"[check] zurückholen: {ex.Message}"); } throw; }
        }
    }

    static string BackupRoot(string root)
    {
        // oberster Ordner „resources“ im Pfad – die Sicherung kommt daneben
        string at = null;
        for (var d = new DirectoryInfo(root); d != null; d = d.Parent) if (d.Name.Equals("resources", StringComparison.OrdinalIgnoreCase)) at = d.Parent?.FullName;
        return Path.Combine(at ?? Directory.GetParent(root)?.FullName ?? root, ServerCheck.BackupName);
    }

    // ------------------------------------------------------------------ Texturen verkleinern

    static double Phys(byte[] rsc) => ServerCheck.MemSize(BitConverter.ToUInt32(rsc, 12)) / 1048576.0;

    static bool Raw(Texture t) => t.Format is TextureFormat.D3DFMT_A8R8G8B8 or TextureFormat.D3DFMT_X8R8G8B8 or TextureFormat.D3DFMT_A8B8G8R8;

    /// <summary>Erste Größenstufe weglassen: halbe Kantenlänge, ohne die Textur neu zu berechnen. Alles andere an der Textur bleibt.</summary>
    static bool Halve(Texture t)
    {
        int first = t.Stride * t.Height;
        if (t.Levels > 1 && t.Data.FullData.Length > first && t.Width >= 8 && t.Height >= 8 && t.Width % 2 == 0 && t.Height % 2 == 0)
        {
            t.Data.FullData = t.Data.FullData[first..];
            t.Width /= 2; t.Height /= 2; t.Stride /= 2; t.Levels--;
            return true;
        }
        return Rebuild(t, t.Format, Math.Max(4, t.Width / 2 / 4 * 4), Math.Max(4, t.Height / 2 / 4 * 4));
    }

    static bool Rebuild(Texture t, TextureFormat format, int w, int h)
    {
        var tmp = Textures.TempDir();
        try
        {
            var dds = Path.Combine(tmp, "t.dds");
            File.WriteAllBytes(dds, Textures.DdsFile(t));
            var n = Textures.BuildTexture(dds, t.Name, format, keepFormatFromDds: false, pow2: false, size: (w, h));
            if (n.Data.FullData.Length >= t.Data.FullData.Length) return false;
            (t.Width, t.Height, t.Stride, t.Levels, t.Format, t.Data) = (n.Width, n.Height, n.Stride, n.Levels, n.Format, n.Data);
            return true;
        }
        finally { Textures.TryDelete(tmp); }
    }

    static bool HasAlpha(Texture t)
    {
        try { var (px, _, _) = Textures.PixelsMax(t, 512); for (int i = 3; i < px.Length; i += 4) if (px[i] < 250) return true; return false; } catch { return true; }
    }

    /// <summary>Texturen einer Datei verkleinern, bis sie höchstens targetMb Grafikspeicher braucht. Immer die größte Textur zuerst.</summary>
    static (byte[] data, double before, double after, List<string> changed) ShrinkFile(string file, double targetMb)
    {
        var head = ServerCheck.Header(file);
        double before = head.phys / 1048576.0;
        double limit = targetMb;
        byte[] best = null; var names = new List<string>(); double after = before;
        for (int round = 0; round < 6; round++)
        {
            var c = Textures.Open(file);
            var list = Textures.TexList(c).Where(t => t.Data?.FullData?.Length > 0).ToList();
            if (list.Count == 0) throw new UserError("In der Datei stecken keine Texturen. Sie lässt sich hier nicht verkleinern.");
            var was = list.ToDictionary(t => t, t => $"{t.Width}×{t.Height}");
            long total = list.Sum(t => (long)t.Data.FullData.Length);
            // Was nicht Textur ist (Modell-Daten im Grafikspeicher), bleibt in jedem Fall
            double rest = Math.Max(0, before - total / 1048576.0) * (c.Ytd != null ? 0 : 1);
            long goal = (long)(Math.Max(0.5, limit - rest) * 1048576);
            var stuck = new HashSet<Texture>();
            // Unkomprimierte Texturen zuerst: das spart am meisten und man sieht es kaum
            foreach (var t in list.Where(t => Raw(t) && t.Width >= 256 && t.Height >= 256 && t.Width % 4 == 0 && t.Height % 4 == 0).OrderByDescending(t => t.Data.FullData.Length).ToList())
            {
                if (list.Sum(x => (long)x.Data.FullData.Length) <= goal) break;
                Rebuild(t, HasAlpha(t) ? TextureFormat.D3DFMT_DXT5 : TextureFormat.D3DFMT_DXT1, t.Width, t.Height);
            }
            while (list.Sum(x => (long)x.Data.FullData.Length) > goal)
            {
                var t = list.Where(x => !stuck.Contains(x) && Math.Max(x.Width, x.Height) > 256).OrderByDescending(x => x.Data.FullData.Length).FirstOrDefault();
                if (t == null) break;
                if (!Halve(t)) stuck.Add(t);
            }
            var full = Textures.TexList(c);
            c.Dict.BuildFromTextureList(full);
            best = c.Save();
            after = Phys(best);
            names = was.Where(k => k.Value != $"{k.Key.Width}×{k.Key.Height}").Select(k => $"{k.Key.Name}: {k.Value} → {k.Key.Width}×{k.Key.Height}").ToList();
            if (after <= targetMb) break;
            limit *= Math.Min(0.92, targetMb / after);
        }
        if (after >= before) throw new UserError("Diese Datei lässt sich nicht weiter verkleinern.");
        return (best, before, after, names);
    }

    static void Verify(string name, byte[] data, string original)
    {
        var tmp = Textures.TempDir();
        try
        {
            var f = Path.Combine(tmp, name);
            File.WriteAllBytes(f, data);
            var a = Textures.TexList(Textures.Open(original)).Select(t => t.Name).ToList();
            var b = Textures.TexList(Textures.Open(f));
            if (!a.OrderBy(x => x).SequenceEqual(b.Select(t => t.Name).OrderBy(x => x)) || b.Any(t => t.Data?.FullData == null || t.Data.FullData.Length == 0))
                throw new UserError("Die verkleinerte Datei wäre fehlerhaft. Das Original bleibt unverändert.");
        }
        finally { Textures.TryDelete(tmp); }
    }

    public static object Shrink(string root, List<string> files, double targetMb)
    {
        if (targetMb is < 4 or > 64) targetMb = 16;
        var job = new Job(root, files.Count == 1 ? $"Texturen verkleinert: {Path.GetFileName(files[0])}" : $"Texturen in {files.Count} Dateien verkleinert");
        var ok = new List<object>(); var failed = new List<object>();
        int i = 0;
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            Program.Progress($"{name} wird verkleinert ({++i}/{files.Count}) …", (int)(100.0 * (i - 1) / files.Count));
            try
            {
                var (data, before, after, changed) = ShrinkFile(file, targetMb);
                Verify(name, data, file);
                job.Write(file, data);
                ok.Add(new { file, name, before = Math.Round(before, 1), after = Math.Round(after, 1), changed, reached = after <= targetMb });
            }
            catch (Exception ex) { failed.Add(new { file, name, error = ex.Message }); if (ex is not UserError) Program.Log($"[check] {ex}"); }
        }
        if (ok.Count == 0 && failed.Count > 0) throw new UserError(files.Count == 1 ? $"{Path.GetFileName(files[0])}: {((dynamic)failed[0]).error}" : "Keine der Dateien ließ sich verkleinern.");
        return job.Done(new { ok, failed });
    }

    /// <summary>Dateien eines fertigen Exports, deren Texturen mehr als targetMb Grafikspeicher brauchen.</summary>
    public static object Big(string folder, double targetMb)
    {
        var list = new List<(string file, double mb)>();
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            if (Path.GetExtension(f).ToLowerInvariant() is not (".ytd" or ".ydr" or ".ydd" or ".yft")) continue;
            var h = ServerCheck.Header(f);
            if (h.magic != "RSC7" || h.phys <= targetMb * 1048576) continue;   // verschlüsselte Dateien (FXAP) bleiben, wie sie sind
            // Liegt es am Modell und nicht an den Texturen, hilft Verkleinern nicht
            try { if (Textures.TexList(Textures.Open(f)).Sum(t => (long)(t.Data?.FullData?.Length ?? 0)) < h.phys / 4) continue; } catch { continue; }
            list.Add((f, Math.Round(h.phys / 1048576.0, 1)));
        }
        return new { files = list.OrderByDescending(x => x.mb).Select(x => new { x.file, name = Path.GetFileName(x.file), x.mb }).ToList() };
    }

    /// <summary>Texturen in einem gerade erstellten Export verkleinern. Der Export ist eine Kopie, die geöffneten Dateien bleiben unverändert.</summary>
    public static object ShrinkExport(string folder, List<string> files, double targetMb)
    {
        var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        var ok = new List<object>(); var failed = new List<object>();
        int i = 0;
        foreach (var f in files.Select(Path.GetFullPath))
        {
            var name = Path.GetFileName(f);
            if (!f.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new UserError("Die Datei gehört nicht zu diesem Export.");
            Program.Progress($"{name} wird verkleinert ({++i} von {files.Count}) …", (int)(100.0 * (i - 1) / files.Count));
            try
            {
                var (data, before, after, changed) = ShrinkFile(f, targetMb);
                Verify(name, data, f);
                var tmp = f + ".neu";
                try { File.WriteAllBytes(tmp, data); File.Move(tmp, f, true); } finally { if (File.Exists(tmp)) File.Delete(tmp); }
                ok.Add(new { name, before = Math.Round(before, 1), after = Math.Round(after, 1), changed, reached = after <= targetMb });
            }
            catch (Exception ex) { failed.Add(new { name, error = ex.Message }); if (ex is not UserError) Program.Log($"[export] {ex}"); }
        }
        return new { ok, failed };
    }

    // ------------------------------------------------------------------ Dateien herausnehmen

    public static object Remove(string root, List<string> files)
    {
        var job = new Job(root, files.Count == 1 ? $"Entfernt: {Path.GetFileName(files[0])}" : $"{files.Count} Dateien entfernt");
        return job.Try(() => { foreach (var f in files) job.Remove(f); return job.Done(); });
    }

    // ------------------------------------------------------------------ fxmanifest.lua ergänzen

    public static object Manifest(string root, string res, List<(string what, List<string> list)> todo)
    {
        var job = new Job(root, $"fxmanifest.lua ergänzt: {Path.GetFileName(res.TrimEnd('\\', '/'))}");
        return job.Try(() =>
        {
            var file = new[] { "fxmanifest.lua", "__resource.lua" }.Select(n => Path.Combine(res, n)).FirstOrDefault(File.Exists) ?? Path.Combine(res, "fxmanifest.lua");
            bool bom = false; string text = "";
            if (File.Exists(file)) { var b = File.ReadAllBytes(file); bom = b.Length > 2 && b[0] == 0xEF && b[1] == 0xBB; text = new UTF8Encoding(false).GetString(b, bom ? 3 : 0, b.Length - (bom ? 3 : 0)); if (text.Contains('\uFFFD')) throw new UserError("Die fxmanifest.lua enthält unlesbare Zeichen. Bitte zuerst in einem Texteditor als UTF-8 speichern."); }
            string nl = text.Contains("\r\n") || text.Length == 0 ? "\r\n" : "\n";
            var add = new StringBuilder(); var top = "";
            static string Q(string s) => "'" + s.Replace("\\", "/").Replace("'", "\\'") + "'";
            foreach (var (what, list) in todo)
                switch (what)
                {
                    case "create":
                        top = $"fx_version 'cerulean'{nl}game 'gta5'{nl}{nl}";
                        var stream = Path.Combine(res, "stream");
                        if (Directory.EnumerateFiles(stream, "*.ymap", SearchOption.AllDirectories).Any()) add.Append($"this_is_a_map 'yes'{nl}");
                        foreach (var y in Directory.EnumerateFiles(stream, "*.ytyp", SearchOption.AllDirectories)) add.Append($"data_file 'DLC_ITYP_REQUEST' {Q(ServerCheck.Rel(res, y))}{nl}");
                        break;
                    case "fxversion": top = $"fx_version 'cerulean'{nl}" + (Regex.IsMatch(ServerCheck.Manifest.Parse(text).Text, @"\bgames?\b\s*[\('""{]") ? "" : $"game 'gta5'{nl}"); break;
                    case "map": add.Append($"this_is_a_map 'yes'{nl}"); break;
                    case "ytyp": foreach (var y in list) add.Append($"data_file 'DLC_ITYP_REQUEST' {Q(y)}{nl}"); break;
                    case "files": add.Append($"files {{{nl}" + string.Concat(list.Select(f => $"    {Q(f)},{nl}")) + $"}}{nl}"); break;
                }
            var next = top + text + (add.Length > 0 ? (text.Length > 0 ? (text.EndsWith('\n') ? "" : nl) + $"{nl}-- ergänzt vom GTA Tool (Server-Check){nl}" : "") + add : "");
            job.Write(file, new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(next)).ToArray());
            return job.Done(new { file });
        });
    }

    // ------------------------------------------------------------------ doppelte Tuning- und Blaulicht-Nummern

    static string Block(string text, string tag, Func<string, string> change)
    {
        var m = Regex.Match(text, $@"<{tag}\b[^>]*>.*?</{tag}>", RegexOptions.Singleline);
        return m.Success ? text[..m.Index] + change(m.Value) + text[(m.Index + m.Length)..] : text;
    }

    /// <summary>Alle bis auf die erste Datei bekommen eine freie Nummer – in carcols.meta und passend dazu in carvariations.meta.</summary>
    public static object Renumber(string root, string kind, string id, List<string> files)
    {
        bool kit = kind == "kit";
        var metas = Directory.EnumerateFiles(root, "*.meta", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Where(f => !f.Contains(ServerCheck.BackupName) && new FileInfo(f).Length < 40 << 20).Select(f => (f, t: File.ReadAllText(f)))
            .Where(x => x.t.Contains("CVehicleModelInfoVar")).ToDictionary(x => Path.GetFullPath(x.f), x => x.t, StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<int>();
        foreach (var t in metas.Values) Block(t, kit ? "Kits" : "Sirens", b => { foreach (Match m in Regex.Matches(b, @"<id\s+value\s*=\s*""(\d+)""")) used.Add(int.Parse(m.Groups[1].Value)); return b; });
        var job = new Job(root, $"{(kit ? "Tuning" : "Blaulicht")}-Nummer {id} neu vergeben");
        return job.Try(() =>
        {
            var changed = new List<object>();
            foreach (var file in files.Skip(1).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var res = ResOf(file, root);
                var own = metas.Where(m => m.Key.StartsWith(res + "\\", StringComparison.OrdinalIgnoreCase)).Select(m => m.Key).ToList();
                // Tuning: hohe Nummern sind bei GTA frei. Blaulicht: GTA kennt nur Nummern bis 255.
                int next = kit ? 2000 : 40, max = kit ? 65000 : 255;
                while (used.Contains(next)) next++;
                if (next > max) throw new UserError("Es ist keine freie Nummer mehr übrig.");
                string oldName = null, newName = null; int hits = 0, refs = 0;
                var text = Block(metas[file], kit ? "Kits" : "Sirens", b =>
                {
                    if (!kit) return Regex.Replace(b, $@"(<id\s+value\s*=\s*""){id}("")", m => { hits++; return m.Groups[1].Value + next + m.Groups[2].Value; });
                    return Regex.Replace(b, $@"(<kitName>\s*)([^<]*?)(\s*</kitName>\s*<id\s+value\s*=\s*""){id}("")", m =>
                    {
                        hits++; oldName = m.Groups[2].Value;
                        newName = Regex.IsMatch(oldName, @"^\d+_") ? Regex.Replace(oldName, @"^\d+", next.ToString()) : $"{next}_{oldName}";
                        return m.Groups[1].Value + newName + m.Groups[3].Value + next + m.Groups[4].Value;
                    });
                });
                if (hits != 1) throw new UserError($"In {Path.GetFileName(file)} ({Path.GetFileName(res)}) lässt sich die Nummer nicht eindeutig ändern. Bitte von Hand anpassen – es wurde nichts verändert.");
                metas[file] = text;
                foreach (var f in own)
                {
                    var t = kit ? Regex.Replace(metas[f], $@"(<Item>\s*){Regex.Escape(oldName)}(\s*</Item>)", m => { refs++; return m.Groups[1].Value + newName + m.Groups[2].Value; }, RegexOptions.IgnoreCase)
                        : Regex.Replace(metas[f], $@"(<sirenSettings\s+value\s*=\s*""){id}("")", m => { refs++; return m.Groups[1].Value + next + m.Groups[2].Value; });
                    bool dirty = t != metas[f] || f.Equals(file, StringComparison.OrdinalIgnoreCase);
                    metas[f] = t;
                    if (!dirty) continue;
                    MetaData.ParseXml(t);
                    var raw = File.ReadAllBytes(f);
                    job.Write(f, new UTF8Encoding(raw.Length > 2 && raw[0] == 0xEF && raw[1] == 0xBB).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(t)).ToArray());
                }
                if (refs == 0) throw new UserError($"In {Path.GetFileName(res)} benutzt kein Fahrzeug die Nummer {id}. Bitte von Hand prüfen – es wurde nichts verändert.");
                used.Add(next);
                changed.Add(new { res = Path.GetFileName(res), number = next });
            }
            return job.Done(new { changed });
        });
    }

    static string ResOf(string file, string root)
    {
        for (var d = Directory.GetParent(file); d != null && d.FullName.Length >= Path.GetFullPath(root).TrimEnd('\\').Length; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "fxmanifest.lua")) || File.Exists(Path.Combine(d.FullName, "__resource.lua"))) return d.FullName;
        throw new UserError("Die Resource zu dieser Datei wurde nicht gefunden.");
    }

    // ------------------------------------------------------------------ Rückgängig

    static void Back(string dir, Log l)
    {
        foreach (var s in Enumerable.Reverse(l.Steps))
        {
            if (s.Kind == "created") { if (File.Exists(s.File)) File.Delete(s.File); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(s.File)!);
            File.Copy(Path.Combine(dir, s.Copy), s.File, true);
        }
    }

    public static object Backups(string root)
    {
        var at = BackupRoot(root);
        var list = new List<object>();
        if (Directory.Exists(at))
            foreach (var d in Directory.GetDirectories(at).OrderByDescending(x => x))
                try
                {
                    var l = JsonSerializer.Deserialize<Log>(File.ReadAllText(Path.Combine(d, "liste.json")));
                    if (l.Root.Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) list.Add(new { dir = d, title = l.Title, time = l.Time, files = l.Steps.Count });
                }
                catch { }
        return new { folder = at, list };
    }

    public static object Undo(string dir)
    {
        if (Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(dir))) != ServerCheck.BackupName) throw new UserError("Das ist keine Sicherung des Server-Checks.");
        var l = JsonSerializer.Deserialize<Log>(File.ReadAllText(Path.Combine(dir, "liste.json")));
        foreach (var s in l.Steps.Where(s => s.Kind != "created")) if (!File.Exists(Path.Combine(dir, s.Copy))) throw new UserError("Die Sicherung ist unvollständig. Es wurde nichts verändert.");
        Back(dir, l);
        Directory.Delete(dir, true);
        return new { files = l.Steps.Count, title = l.Title };
    }
}
