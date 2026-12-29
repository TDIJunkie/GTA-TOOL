using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Nur einzelne Fahrzeuge oder Kleidungsstücke aus einem Pack behalten. Das Pack wird erst in einen eigenen Sitzungsordner
/// gelesen (Auswahl-Ordner), hier ausgedünnt und dann übernommen oder zu einer offenen Sitzung dazugelegt.
/// Grundregel: Entfernt wird nur, was eindeutig zu einem nicht gewählten Teil gehört. Gemeinsam Benutztes bleibt.
/// </summary>
public static class PackPick
{
    static readonly StringComparer Ic = StringComparer.OrdinalIgnoreCase;

    static string Val(XElement e, string name) => VehicleConvert.GetVal(e, name);
    static XElement Child(XElement e, string name) => e?.Elements().FirstOrDefault(x => x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
    static List<XElement> Items(XElement e, string list) => Child(e, list)?.Elements().Where(x => x.Name.LocalName == "Item").ToList() ?? new();

    // ------------------------------------------------------------------ Fahrzeuge

    public static object KeepVehicles(string sessionDir, List<string> keep)
    {
        var all = Session.Vehicles(sessionDir);
        var want = keep.ToHashSet(Ic);
        var stay = all.Where(v => want.Contains(v.Model)).ToList();
        var go = all.Where(v => !want.Contains(v.Model)).ToList();
        if (stay.Count == 0) throw new UserError("Bitte mindestens ein Fahrzeug auswählen.");
        if (go.Count == 0) return Done(sessionDir, new(), new());

        var docs = Docs(sessionDir);
        IEnumerable<XElement> All(string root, string list) => docs.Where(d => d.doc.Root?.Name.LocalName == root).SelectMany(d => Items(d.doc.Root, list));

        // Tuning-Kits: welche Teile gehören zu welchem Kit (auch linkMods, die nur zusammen mit einem anderen Teil erscheinen)
        var stayKits = stay.SelectMany(v => v.Kits).ToHashSet(Ic);
        var goKits = go.SelectMany(v => v.Kits).Where(k => !stayKits.Contains(k)).ToHashSet(Ic);
        HashSet<string> PartsOf(HashSet<string> kits) => All("CVehicleModelInfoVarGlobal", "Kits").Where(k => kits.Contains(Val(k, "kitName") ?? ""))
            .SelectMany(k => Items(k, "visibleMods").Concat(Items(k, "linkMods"))).Select(m => Val(m, "modelName")).Where(n => !string.IsNullOrEmpty(n)).ToHashSet(Ic);
        var stayParts = PartsOf(stayKits);
        var goParts = PartsOf(goKits);

        // ---- Modelle und Texturen
        static IEnumerable<string> FilesOf(Session.VehicleInfo v) =>
            new[] { v.File, v.HiFile }.Concat(v.Ytds).Concat(v.Parts.SelectMany(p => new[] { p.File, p.HiFile, p.Ytd })).Where(f => f != null);
        var needed = stay.SelectMany(FilesOf).ToHashSet(Ic);
        var others = go.SelectMany(FilesOf).ToHashSet(Ic);
        var stream = Path.Combine(sessionDir, "stream");
        var removed = new List<string>();
        foreach (var f in Directory.Exists(stream) ? Directory.GetFiles(stream) : Array.Empty<string>())
        {
            var rel = "stream/" + Path.GetFileName(f);
            if (needed.Contains(rel)) continue;
            var stem = Regex.Replace(Path.GetFileNameWithoutExtension(f), @"(_hi|\+hi)$", "", RegexOptions.IgnoreCase);
            if (stayParts.Contains(stem)) continue;
            // Der längste passende Fahrzeugname entscheidet: „police2_x“ gehört zu police2, nicht zu police
            var owner = all.Where(v => stem.Equals(v.Model, StringComparison.OrdinalIgnoreCase) || stem.StartsWith(v.Model + "_", StringComparison.OrdinalIgnoreCase) || stem.StartsWith(v.Model + "+", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(v => v.Model.Length).FirstOrDefault();
            if (owner != null && want.Contains(owner.Model)) continue;
            if (owner == null && !others.Contains(rel) && !goParts.Contains(stem)) continue;
            File.Delete(f);
            removed.Add(rel);
        }

        // ---- Metas
        HashSet<string> Only(Func<Session.VehicleInfo, IEnumerable<string>> pick)
        {
            var s = stay.SelectMany(pick).Where(x => !string.IsNullOrEmpty(x)).ToHashSet(Ic);
            return go.SelectMany(pick).Where(x => !string.IsNullOrEmpty(x) && !s.Contains(x)).ToHashSet(Ic);
        }
        var goModels = Only(v => new[] { v.Model });
        var goTxds = Only(v => new[] { v.Model, v.TxdName });
        var goHandling = Only(v => new[] { v.HandlingId });
        // Blaulicht-Muster (sirenSettings) der gewählten Autos bleiben, die der anderen gehen mit
        var variations = All("CVehicleModelInfoVariation", "variationData").ToList();
        HashSet<string> SirensOf(bool stays) => variations.Where(x => goModels.Contains(Val(x, "modelName") ?? "") != stays).Select(x => Val(x, "sirenSettings")).Where(s => s is not (null or "" or "0")).ToHashSet();
        var goSirens = SirensOf(false); goSirens.ExceptWith(SirensOf(true));

        foreach (var (file, doc) in docs)
        {
            var root = doc.Root;
            var drop = new List<XElement>();
            void Drop(string list, Func<XElement, bool> which) => drop.AddRange(Items(root, list).Where(which));
            string[] lists;
            switch (root?.Name.LocalName)
            {
                case "CVehicleModelInfo__InitDataList":
                    Drop("InitDatas", x => goModels.Contains(Val(x, "modelName") ?? ""));
                    Drop("txdRelationships", x => goTxds.Contains(Val(x, "child") ?? ""));
                    lists = new[] { "InitDatas", "txdRelationships" }; break;
                case "CVehicleModelInfoVariation":
                    Drop("variationData", x => goModels.Contains(Val(x, "modelName") ?? ""));
                    lists = new[] { "variationData" }; break;
                case "CVehicleModelInfoVarGlobal":
                    Drop("Kits", x => goKits.Contains(Val(x, "kitName") ?? ""));
                    Drop("Sirens", x => goSirens.Contains(Val(x, "id") ?? ""));
                    lists = new[] { "Kits", "Sirens", "Lights", "Wheels", "Colors", "GlobalVariationData", "XenonLightColors", "VehiclePlates", "WindowColors" }; break;
                case "CHandlingDataMgr":
                    Drop("HandlingData", x => goHandling.Contains(Val(x, "handlingName") ?? ""));
                    lists = new[] { "HandlingData" }; break;
                default: continue;
            }
            if (drop.Count == 0) continue;
            foreach (var x in drop) x.Remove();
            // Nichts mehr drin → Datei weg
            if (lists.All(l => Child(root, l) is not { } c || !c.HasElements)) { File.Delete(file); removed.Add(Path.GetRelativePath(sessionDir, file).Replace('\\', '/')); }
            else VehicleConvert.SaveXml(doc, file);
        }

        RemoveAudio(sessionDir, Only(v => new[] { v.AudioName, v.Model }), stay.SelectMany(v => new[] { v.AudioName, v.Model }).Where(x => !string.IsNullOrEmpty(x)).ToHashSet(Ic), removed);
        return Done(sessionDir, removed, DropOriginal(sessionDir));
    }

    static List<(string file, XDocument doc)> Docs(string sessionDir)
    {
        var list = new List<(string, XDocument)>();
        var dir = Path.Combine(sessionDir, "data");
        if (!Directory.Exists(dir)) return list;
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".meta" or ".xml"))
            try { list.Add((f, MetaData.LoadXml(f))); } catch { /* fehlerhafte Datei: bleibt, wie sie ist (Hinweis kommt beim Einlesen) */ }
        return list;
    }

    /// <summary>„dlc_meinauto“, „meinauto_game.dat151.rel“ → „meinauto“</summary>
    internal static string SoundName(string name)
    {
        var n = Regex.Replace(name.ToLowerInvariant(), @"\.dat\d+.*$|\.awc$", "");
        n = Regex.Replace(n, @"_(game|sounds|amp|mix|curves|speech)$", "");
        return Regex.Replace(n, @"^dlc_", "");
    }

    static void RemoveAudio(string sessionDir, HashSet<string> go, HashSet<string> stay, List<string> removed)
    {
        var dir = Path.Combine(sessionDir, "audio");
        if (!Directory.Exists(dir)) return;
        bool Foreign(string name) { var n = SoundName(name); return go.Contains(n) && !stay.Contains(n); }
        var configs = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "audioconfig").ToList();
        var left = configs.Where(f => !Foreign(Path.GetFileName(f))).Select(File.ReadAllBytes).ToList();
        foreach (var f in configs.Where(f => Foreign(Path.GetFileName(f)))) { File.Delete(f); removed.Add(Path.GetRelativePath(sessionDir, f).Replace('\\', '/')); }
        foreach (var pack in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).Where(d => Path.GetFileName(Path.GetDirectoryName(d)) == "sfx").ToList())
        {
            var name = Path.GetFileName(pack);
            foreach (var awc in Directory.GetFiles(pack, "*.awc"))
            {
                if (!Foreign(name) && !Foreign(Path.GetFileName(awc))) continue;
                if (stay.Contains(SoundName(Path.GetFileName(awc)))) continue;
                // Benutzt eine verbleibende Sound-Datei diese Aufnahme noch? Dort steht der Hash von „ordner/datei“.
                var hash = BitConverter.GetBytes(JenkHash.GenHash($"{name}/{Path.GetFileNameWithoutExtension(awc)}".ToLowerInvariant()));
                if (left.Any(b => b.AsSpan().IndexOf(hash) >= 0)) continue;
                File.Delete(awc); removed.Add(Path.GetRelativePath(sessionDir, awc).Replace('\\', '/'));
            }
            if (!Directory.EnumerateFileSystemEntries(pack).Any()) Directory.Delete(pack);
        }
    }

    // ------------------------------------------------------------------ Kleidung

    public static object KeepClothing(string sessionDir, List<string> keep)
    {
        var want = keep.ToHashSet();
        var all = Clothing.Items(sessionDir);
        var stay = all.Where(i => want.Contains(i.Id)).ToList();
        if (stay.Count == 0) throw new UserError("Bitte mindestens ein Kleidungsstück auswählen.");
        static IEnumerable<string> FilesOf(Clothing.Item i) => i.Textures.Select(t => t.File).Append(i.File);
        var needed = stay.SelectMany(FilesOf).ToHashSet(Ic);
        var removed = new List<string>();
        foreach (var f in all.Where(i => !want.Contains(i.Id)).SelectMany(FilesOf).Distinct(Ic).Where(f => !needed.Contains(f)))
        {
            File.Delete(Path.Combine(sessionDir, f));
            removed.Add(f);
        }
        return Done(sessionDir, removed, removed.Count > 0 ? DropOriginal(sessionDir) : new());
    }

    // ------------------------------------------------------------------ Gemeinsames

    /// <summary>
    /// Mit einer Auswahl wird keine Original-Resource wiederhergestellt: sonst hieße der Export wie das ganze Pack und würde es
    /// auf dem Server durch die paar gewählten Teile ersetzen. Gibt die Skripte zurück, die dadurch nicht mitkommen.
    /// </summary>
    static List<string> DropOriginal(string sessionDir)
    {
        var dir = Path.Combine(sessionDir, "original");
        var scripts = new List<string>();
        if (Directory.Exists(dir))
        {
            scripts = Directory.EnumerateFiles(dir, "*.lua", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!)
                .Where(n => n.ToLowerInvariant() is not ("fxmanifest.lua" or "__resource.lua" or "vehicle_names.lua" or "names.lua")).Distinct(Ic).ToList();
            Directory.Delete(dir, true);
        }
        File.Delete(Path.Combine(sessionDir, "originals.json"));
        return scripts;
    }

    static object Done(string sessionDir, List<string> removed, List<string> scripts)
    {
        if (removed.Count > 0)
        {
            var gone = removed.ToHashSet(Ic);
            Session.SaveIndex(sessionDir, Session.LoadIndex(sessionDir).Where(e => !gone.Contains(e.File)).ToList());
        }
        return new { removed, scripts };
    }

    /// <summary>Welche Listen einer Meta-Datei Einträge je Fahrzeug, Kit oder Muster enthalten – und woran man gleiche Einträge erkennt.</summary>
    static readonly Dictionary<string, (string list, string key)[]> Lists = new()
    {
        ["CVehicleModelInfo__InitDataList"] = new[] { ("InitDatas", "modelName"), ("txdRelationships", "child") },
        ["CVehicleModelInfoVariation"] = new[] { ("variationData", "modelName") },
        ["CVehicleModelInfoVarGlobal"] = new[] { ("Kits", "kitName"), ("Sirens", "id") },
        ["CHandlingDataMgr"] = new[] { ("HandlingData", "handlingName") },
    };

    /// <summary>
    /// Ausgewähltes zu einer schon offenen Sitzung dazulegen (wie „Hinzufügen“, nur aus dem Auswahl-Ordner).
    /// Viele Packs haben eine gemeinsame vehicles.meta für alle Autos. Kommt ein zweites Auto aus demselben Pack dazu, werden
    /// deshalb die Einträge zusammengeführt statt die Datei ersetzt. Schon geöffnete Autos bleiben mit allen Änderungen, wie sie
    /// sind – nur ein Auto, das noch einmal geladen wird, ersetzt das offene.
    /// </summary>
    public static object Merge(string from, string sessionDir)
    {
        Directory.CreateDirectory(sessionDir);
        var index = Session.LoadIndex(sessionDir);
        var fresh = Session.LoadIndex(from);
        var warnings = new List<string>();
        static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // Autos, die offen bleiben (werden nicht noch einmal geladen), und was sie benutzen
        var again = Session.Vehicles(from).Select(v => v.Model).ToHashSet(Ic);
        bool cars = again.Count > 0;   // sonst einzelne Dateien (neue handling.meta, neue Textur …): die ersetzen die offene Fassung
        var staying = Session.Vehicles(sessionDir).Where(v => !again.Contains(v.Model)).ToList();
        var inUse = staying.SelectMany(v => new[] { v.File, v.HiFile }.Concat(v.Ytds).Concat(v.Parts.SelectMany(p => new[] { p.File, p.HiFile, p.Ytd }))).Where(f => f != null).ToHashSet(Ic);

        var mine = Docs(sessionDir).ToDictionary(d => Path.GetRelativePath(sessionDir, d.file).Replace('\\', '/'), d => d.doc, Ic);
        var theirs = Docs(from).ToDictionary(d => Path.GetRelativePath(from, d.file).Replace('\\', '/'), d => d.doc, Ic);
        var changed = new HashSet<string>(Ic);   // geänderte eigene Metas
        var cut = new HashSet<string>(Ic);       // Metas aus dem Pack, aus denen etwas entfernt wurde
        var stayNames = staying.Select(v => v.Model).ToHashSet(Ic);
        var usedKeys = new Dictionary<string, HashSet<string>>
        {
            ["Kits"] = staying.SelectMany(v => v.Kits).ToHashSet(Ic),
            ["HandlingData"] = staying.Select(v => v.HandlingId).Where(x => x != null).ToHashSet(Ic),
            ["Sirens"] = mine.Values.Where(d => d.Root?.Name.LocalName == "CVehicleModelInfoVariation").SelectMany(d => Items(d.Root, "variationData"))
                .Where(x => stayNames.Contains(Val(x, "modelName") ?? "")).Select(x => Val(x, "sirenSettings")).Where(x => x != null).ToHashSet(Ic),
        };
        Session.IndexEntry Twin(Session.IndexEntry e) => index.FirstOrDefault(x => Eq(x.Origin, e.Origin) && Eq(x.Source, e.Source) && Eq(Path.GetFileName(x.File), Path.GetFileName(e.File)));

        foreach (var e in fresh)
        {
            if (!theirs.TryGetValue(e.File, out var doc) || !Lists.TryGetValue(doc.Root?.Name.LocalName ?? "", out var lists)) continue;
            var twin = Twin(e);
            foreach (var (list, key) in lists)
                foreach (var item in Items(doc.Root, list))
                {
                    var k = Val(item, key);
                    if (string.IsNullOrEmpty(k)) continue;
                    foreach (var (rel, own) in mine)
                    {
                        if (own.Root?.Name.LocalName != doc.Root.Name.LocalName) continue;
                        foreach (var old in Items(own.Root, list).Where(x => Eq(Val(x, key), k)))
                        {
                            // Handling, Kit oder Blaulicht-Muster, das ein offenes Auto benutzt: dessen Fassung (mit Änderungen) behalten
                            if (cars && usedKeys.TryGetValue(list, out var used) && used.Contains(k))
                            {
                                if (item.Parent != null && (XNode.DeepEquals(item, old) || twin != null && Eq(twin.File, rel))) { item.Remove(); cut.Add(e.File); }
                            }
                            else { old.Remove(); changed.Add(rel); }
                        }
                    }
                }
        }

        foreach (var e in fresh)
        {
            var src = Path.Combine(from, e.File);
            if (!File.Exists(src)) continue;
            var twin = Twin(e);
            var rel = e.File;
            if (rel.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
            {
                if (theirs.TryGetValue(e.File, out var doc) && Lists.TryGetValue(doc.Root?.Name.LocalName ?? "", out var lists))
                {
                    if (twin != null && mine.TryGetValue(twin.File, out var own) && own.Root?.Name.LocalName == doc.Root.Name.LocalName)
                    {
                        // Dieselbe Datei aus demselben Pack: Einträge anhängen
                        foreach (var (list, _) in lists)
                        {
                            var items = Items(doc.Root, list);
                            if (items.Count == 0) continue;
                            var target = Child(own.Root, list);
                            if (target == null) own.Root.Add(target = new XElement(Child(doc.Root, list).Name));
                            foreach (var item in items) target.Add(new XElement(item));
                            changed.Add(twin.File);
                        }
                        continue;
                    }
                    if (cut.Contains(e.File))
                    {
                        if (lists.All(l => Items(doc.Root, l.list).Count == 0)) continue;
                        VehicleConvert.SaveXml(doc, src);
                    }
                }
                rel = Session.MetaTarget(e.Source, Path.GetFileName(rel), e.Origin, index);
            }
            else if (cars && twin != null && staying.Count > 0 && (inUse.Contains(rel) || rel.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))) continue;   // gemeinsam benutzte Textur oder Sound-Datei: offene Fassung behalten

            var to = Path.Combine(sessionDir, rel);
            var before = index.FirstOrDefault(x => Eq(x.File, rel));
            if (before != null)
            {
                if (rel.StartsWith("stream/") && twin == null && File.Exists(to) && new FileInfo(to).Length != new FileInfo(src).Length)
                    warnings.Add($"{Path.GetFileName(rel)} kommt doppelt (in unterschiedlichen Versionen) vor – die zuletzt geladene wird verwendet.");
                index.Remove(before);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(src, to, true);
            index.Add(new Session.IndexEntry { File = rel, Origin = e.Origin, Source = e.Source, Hash = e.Hash });
            changed.Remove(rel);
        }
        foreach (var rel in changed)
        {
            var doc = mine[rel];
            // leer gewordene Datei (alle Einträge ersetzt) entfernen, sofern sonst nichts darin steht
            if (doc.Root.Elements().All(x => !x.HasElements)) { File.Delete(Path.Combine(sessionDir, rel)); index.RemoveAll(x => Eq(x.File, rel)); }
            else VehicleConvert.SaveXml(doc, Path.Combine(sessionDir, rel));
        }
        Session.SaveIndex(sessionDir, index);

        // Original-Resource und _manifest.ymf mitnehmen
        foreach (var part in new[] { "original", "manifest" })
        {
            var dir = Path.Combine(from, part);
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var t = Path.Combine(sessionDir, part, Path.GetRelativePath(dir, f));
                Directory.CreateDirectory(Path.GetDirectoryName(t)!);
                File.Copy(f, t, true);
            }
        }
        static Dictionary<string, string> Read(string f) { try { return File.Exists(f) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(f)) ?? new() : new(); } catch { return new(); } }
        var add = Read(Path.Combine(from, "originals.json"));
        if (add.Count > 0)
        {
            var list = Read(Path.Combine(sessionDir, "originals.json"));
            foreach (var (k, v) in add) list[k] = v;
            File.WriteAllText(Path.Combine(sessionDir, "originals.json"), JsonSerializer.Serialize(list));
        }
        ServerPack.MergeState(from, sessionDir);
        return new { warnings };
    }
}
