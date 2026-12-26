using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Prüfung jeder Resource vor dem Export und Schutz vor umgeschriebenen Original-Karten:
///  – vollständige Namensliste aller Karten (.ymap) des Spiels
///  – eigene Karten, Anmeldung der Interiors (_manifest.ymf) und ihre Kollision
///  – frühere Exporte dieses Tools (mit umgeschriebenen Original-Karten) in das neue Verfahren umwandeln
/// </summary>
public static class MapCheck
{
    public class Game { public string Gta; public string World; public string Props; }

    // ------------------------------------------------------------------ Namensliste

    class NameFile { public string Stamp { get; set; } public Dictionary<string, List<string>> Maps { get; set; } = new(); }

    static NameFile names;

    /// <summary>„hei_ap1_01.ymap“ und „ap1_01.ymap“ sind zwei Fassungen derselben Karte.</summary>
    static string Norm(string file)
    {
        var n = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
        return n.StartsWith("hei_") ? n[4..] : n;
    }

    /// <summary>Alle Archive des Spiels in Lade-Reihenfolge und ein Kennzeichen, das sich mit jedem GTA-Update ändert. null = kein GTA-Ordner.</summary>
    internal static (List<string> files, string stamp)? Archives(Game g)
    {
        if (string.IsNullOrEmpty(g?.Gta) || !File.Exists(Path.Combine(g.Gta, "GTA5.exe")) || !Keys.Loaded) return null;
        var main = Props.GameArchives(g.Gta);
        // Einige DLCs haben neben der dlc.rpf noch dlc1.rpf, dlc2.rpf … – zuerst, damit bei gleichen Namen die übliche Reihenfolge gilt
        var dlc = Path.Combine(g.Gta, "update", "x64", "dlcpacks");
        var all = (Directory.Exists(dlc) ? Directory.GetFiles(dlc, "*.rpf", SearchOption.AllDirectories) : Array.Empty<string>())
            .Append(Path.Combine(g.Gta, "common.rpf")).Where(f => File.Exists(f) && !main.Contains(f, StringComparer.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Concat(main).ToList();
        var stamp = System.Convert.ToHexString(SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("|", all.Select(f => new FileInfo(f)).Select(f => $"{Path.GetRelativePath(g.Gta, f.FullName)}:{f.Length}:{f.LastWriteTimeUtc.Ticks}")))));
        return (all, stamp);
    }

    /// <summary>Alle Karten aus sämtlichen Archiven des Spiels (Name ohne „hei_“ → Fundstellen). Wird nur nach einem GTA-Update neu gesucht.</summary>
    static Dictionary<string, List<string>> Names(Game g)
    {
        if (Archives(g) is not { } found) return null;
        var (all, stamp) = found;
        if (names?.Stamp == stamp) return names.Maps;
        var cache = string.IsNullOrEmpty(g.World) ? null : Path.Combine(Path.GetDirectoryName(g.World)!, "gta-karten.json");
        try { if (cache != null && File.Exists(cache) && JsonSerializer.Deserialize<NameFile>(File.ReadAllText(cache)) is { Maps.Count: > 0 } have && have.Stamp == stamp) return (names = have).Maps; } catch { }
        var res = new NameFile { Stamp = stamp };
        int i = 0, bad = 0;
        foreach (var a in all)
        {
            Program.Progress($"Namen der GTA-Karten werden gesammelt ({++i}/{all.Count}) …", (int)(100.0 * i / all.Count));
            RpfFile rpf; try { rpf = Props.Archive(a); } catch (Exception ex) { Program.Log($"Karten {a}: {ex.Message}"); bad++; continue; }
            foreach (var (_, fe) in Props.Walk(rpf))
                if (fe.Name.EndsWith(".ymap", StringComparison.OrdinalIgnoreCase))
                {
                    if (!res.Maps.TryGetValue(Norm(fe.Name), out var l)) res.Maps[Norm(fe.Name)] = l = new();
                    l.Add(Path.GetRelativePath(g.Gta, a).Replace('\\', '/') + "|" + fe.Path.Replace('\\', '/'));
                }
        }
        if (res.Maps.Count == 0) return null;
        // Unvollständig gelesen: benutzen, aber nicht merken
        if (bad == 0 && cache != null) try { Directory.CreateDirectory(Path.GetDirectoryName(cache)!); File.WriteAllText(cache, JsonSerializer.Serialize(res)); } catch (Exception ex) { Program.Log($"Karten: {ex.Message}"); }
        return (names = res).Maps;
    }

    /// <summary>Heißt die Datei wie eine Karte des Spiels? null = ohne GTA-Ordner nicht feststellbar.</summary>
    public static bool? IsOriginalName(Game g, string file) => Names(g)?.ContainsKey(Norm(file));

    static string HashOf(string file) => System.Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(file)));

    static YmapFile Load(string file) => Mlo.LoadYmap(file);

    static string NameOf(uint h, IReadOnlyDictionary<uint, string> own = null) => own != null && own.TryGetValue(h, out var n) ? n : (Props.NameOf(h) ?? JenkIndex.TryGetString(h)) is { Length: > 0 } s ? s : $"0x{h:X8}";

    static string At(Vector3 p) => FormattableString.Invariant($"x {p.X:0.0}, y {p.Y:0.0}, z {p.Z:0.0}");

    // ------------------------------------------------------------------ Prüfung vor dem Export

    static readonly Regex Request = new(@"data_file\s*\(?\s*['""]DLC_ITYP_REQUEST['""]\s*\)?\s*\(?\s*['""]([^'""]+)['""]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Fertige Resource prüfen, bevor sie an ihren Platz kommt. Fehler brechen den Export ab, fremde Karten gehen unverändert durch.</summary>
    public static void Run(string res, string sessionDir, Game g, List<string> warnings)
    {
        var maps = Directory.EnumerateFiles(res, "*.ymap", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        var pack = MloPack.Read(res, Session.LoadIndex(sessionDir));
        if (maps.Count == 0 && pack.Mlos.Count == 0) return;
        Program.Progress("Karten-Dateien werden geprüft …");
        var index = Session.LoadIndex(sessionDir).GroupBy(e => e.File, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.Last(), StringComparer.OrdinalIgnoreCase);
        var known = Names(g);
        if (g != null && !string.IsNullOrEmpty(g.Props)) Props.Load(g.Props);
        var errors = new List<string>();
        var foreign = new List<string>();
        var own = new List<string>();
        foreach (var f in maps)
        {
            var name = Path.GetFileName(f);
            index.TryGetValue("stream/" + name.ToLowerInvariant(), out var from);
            if (known != null && known.ContainsKey(Norm(name)))
            {
                if (from == null) errors.Add($"{name} heißt wie eine Original-Karte von GTA. Original-Karten exportiert das Tool nicht, sie würden die Karte des Spiels ersetzen.");
                else if (from.Hash != null && from.Hash != HashOf(f)) errors.Add($"{name} ist eine Original-Karte von GTA und wurde im Tool verändert. Original-Karten exportiert das Tool nicht, sie würden die Karte des Spiels ersetzen.");
                else if (Compare(f, sessionDir, g) is { Ours: true }) errors.Add($"{name} ist eine Original-Karte, die eine ältere Fassung des GTA Tools umgeschrieben hat. Bitte die Resource im MLO Studio öffnen und dort umwandeln lassen.");
                else foreign.Add(name);
            }
            else if (from == null) own.Add(f);
        }
        if (foreign.Count > 0) warnings.Add($"Diese Resource bringt schon geänderte Original-Karten von GTA mit: {string.Join(", ", foreign.Take(6))}{(foreign.Count > 6 ? $" und {foreign.Count - 6} weitere" : "")}. Sie wurden unverändert übernommen.");
        if (own.Count > 0)
        {
            if (known == null) warnings.Add("Ob eine Karte wie eine Original-Karte heißt, konnte nicht geprüft werden: Bitte in den Einstellungen den GTA-V-Ordner angeben.");
            CheckOwn(res, own, errors, warnings);
        }
        CheckInteriors(pack, errors, warnings);
        if (errors.Count > 0) throw new UserError("Export abgebrochen – so würde die Karte im Spiel Probleme machen:\n" + string.Join("\n", errors.Take(6).Select(e => "• " + e)) + (errors.Count > 6 ? $"\n… und {errors.Count - 6} weitere Fehler" : ""));
    }

    /// <summary>
    /// Ohne Anmeldung in der _manifest.ymf stürzt GTA beim Laden eines Interiors ab, und die Kollision muss im Raum des Interiors liegen.
    /// Dateien aus einer geöffneten fremden Resource führen höchstens zu einer Warnung.
    /// </summary>
    static void CheckInteriors(MloPack.Pack pack, List<string> errors, List<string> warnings)
    {
        var (maps, interiors, closed) = PackManifest.Registered(pack.Dir);
        var odd = new List<string>();
        foreach (var m in pack.Maps)
        {
            var file = Path.GetFileName(m.File); uint h = JenkHash.GenHash(m.Name);
            if (m.Y.CMloInstanceDefs?.Length > 0 && !maps.Contains(h))
            {
                var what = $"{file} enthält ein Interior, steht aber nicht mit INTERIOR_DATA in der {PackManifest.FileName}. Ohne diesen Eintrag stürzt GTA beim Laden ab.";
                if (closed && !m.Own) { if (!warnings.Any(w => w.Contains("nicht lesbar"))) warnings.Add($"Ob {file} in der {PackManifest.FileName} angemeldet ist, ließ sich nicht prüfen."); }
                else errors.Add(what);
            }
            if (m.Y._CMapData.name.Hash == h) continue;
            if (m.Own) errors.Add($"{file}: Der Kartenname in der Datei passt nicht zum Dateinamen. GTA findet die Karte so nicht.");
            else odd.Add(file);
        }
        if (odd.Count > 0) warnings.Add($"Bei {string.Join(", ", odd.Take(4))}{(odd.Count > 4 ? $" und {odd.Count - 4} weiteren Karten" : "")} aus der geöffneten Resource passt der Kartenname in der Datei nicht zum Dateinamen. {(odd.Count == 1 ? "Sie wurde" : "Sie wurden")} unverändert übernommen.");
        foreach (var m in pack.Mlos)
        {
            void Bad(string text) { if (m.Tool) errors.Add(text); else warnings.Add(text); }
            interiors.TryGetValue(m.Hash, out var bounds);
            if (m.Tool && !closed && bounds is not { Count: > 0 })
            {
                var col = pack.Collision(m.Name);
                errors.Add($"Interior „{m.Name}“: " + (col == null ? $"Die Kollision {m.Name}.ybn fehlt im Paket."
                    : MloPack.IsLocal(col, m) == false ? $"{m.Name}.ybn liegt an der Kartenposition. GTA erwartet diese Kollision im Raum des Interiors (Mitte nahe 0, 0, 0)."
                    : $"Die Kollision {m.Name}.ybn ist nicht in der {PackManifest.FileName} eingetragen."));
                continue;
            }
            foreach (var b in bounds ?? new())
            {
                var n = b == m.Hash ? m.Name : JenkIndex.TryGetString(b) is { Length: > 0 } s ? s : $"0x{b:X8}";
                if (!pack.Collisions.TryGetValue(b, out var f)) { Bad($"Interior „{m.Name}“: Die Kollision {n}.ybn steht in der {PackManifest.FileName}, fehlt aber im Paket."); continue; }
                if (MloPack.IsLocal(f, m) == false) Bad($"Interior „{m.Name}“: {Path.GetFileName(f)} liegt an der Kartenposition. GTA erwartet diese Kollision im Raum des Interiors (Mitte nahe 0, 0, 0).");
            }
        }
    }

    static void CheckOwn(string res, List<string> maps, List<string> errors, List<string> warnings)
    {
        // Alle Definitionen der Resource und welche davon im fxmanifest angemeldet sind
        var where = new Dictionary<uint, List<string>>();
        var label = new Dictionary<uint, string>();
        foreach (var f in Directory.EnumerateFiles(res, "*.*", SearchOption.AllDirectories))
            if (Path.GetExtension(f).ToLowerInvariant() is ".ydr" or ".ydd" or ".yft" or ".ytyp") { var n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant(); label[JenkHash.GenHash(n)] = n; }
        foreach (var f in Directory.EnumerateFiles(res, "*.ytyp", SearchOption.AllDirectories))
            try { foreach (var a in Mlo.LoadYtyp(f).AllArchetypes ?? Array.Empty<Archetype>()) { var h = a._BaseArchetypeDef.name.Hash; if (!where.TryGetValue(h, out var l)) where[h] = l = new(); l.Add(Path.GetRelativePath(res, f).Replace('\\', '/')); } }
            catch (Exception ex) { warnings.Add($"{Path.GetFileName(f)} konnte nicht gelesen werden ({ex.Message})."); }
        var manifest = new[] { "fxmanifest.lua", "__resource.lua" }.Select(n => Path.Combine(res, n)).FirstOrDefault(File.Exists);
        var asked = manifest == null ? new() : Request.Matches(Regex.Replace(File.ReadAllText(manifest), @"^\s*--.*$", "", RegexOptions.Multiline)).Select(m => Glob(m.Groups[1].Value)).ToList();
        bool catalog = Props.HasCatalog;
        foreach (var f in maps)
        {
            var file = Path.GetFileName(f);
            YmapFile y;
            try { y = Load(f); } catch (Exception ex) { errors.Add($"{file} ist nicht lesbar ({ex.Message})."); continue; }
            foreach (var e in y.AllEntities ?? Array.Empty<YmapEntityDef>())
            {
                var d = e._CEntityDef;
                var what = $"{file}: Objekt „{NameOf(d.archetypeName.Hash, label)}“ ({At(d.position)})";
                if (d.parentIndex >= 0 && y._CMapData.parent.Hash == 0) errors.Add($"{what} hängt an einem übergeordneten Objekt (parentIndex {d.parentIndex}), die Karte hat aber keine übergeordnete Karte.");
                else if (d.lodLevel == rage__eLodType.LODTYPES_DEPTH_HD && d.parentIndex < 0) errors.Add($"{what} ist als Teil eines LOD-Baums eingetragen (lodLevel HD), hat aber kein übergeordnetes Objekt.");
                if (where.TryGetValue(d.archetypeName.Hash, out var ytyps))
                {
                    if (!ytyps.Any(t => asked.Any(a => a.IsMatch(t)))) errors.Add($"{what} braucht {Path.GetFileName(ytyps[0])}. Die Datei fehlt als DLC_ITYP_REQUEST im fxmanifest.");
                }
                else if (Props.NameOf(d.archetypeName.Hash) == null)
                {
                    if (catalog) errors.Add($"{what} steht in keiner .ytyp dieser Resource und ist auch kein GTA-Objekt.");
                    else warnings.Add($"{what} steht in keiner .ytyp dieser Resource. Ob es ein GTA-Objekt ist, ließ sich nicht prüfen (Objekt-Katalog fehlt).");
                }
            }
        }
    }

    /// <summary>Pfad aus dem fxmanifest, auch mit Platzhaltern wie stream/**/*.ytyp.</summary>
    static Regex Glob(string p) => new("^" + Regex.Escape(p.Replace('\\', '/').TrimStart('.', '/')).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*", "[^/]*") + "$", RegexOptions.IgnoreCase);

    // ------------------------------------------------------------------ Frühere Exporte umwandeln

    class Change { public YmapEntityDef Old, New; public bool Hidden; }

    class Diff
    {
        public string File, Name;
        public List<Change> Replaced = new(), Hidden = new(), Moved = new(), Added = new();
        public int Other;                 // Änderungen, die sich nicht umwandeln lassen (LOD-Modelle, Interiors, nur gedreht)
        public bool Ours;                 // von einer älteren Fassung dieses Tools geschrieben
        public int Count => Replaced.Count + Hidden.Count + Moved.Count + Added.Count + Other;
    }

    static readonly Regex OwnPart = new(@"^(?<plan>.+)_a\d+$", RegexOptions.Compiled);

    /// <summary>Lesbare Namen der Objekte, die das Paket selbst mitbringt.</summary>
    static Dictionary<uint, string> PackNames(string sessionDir)
    {
        var s = Path.Combine(sessionDir, "stream");
        var models = Directory.Exists(s) ? Directory.GetFiles(s).Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()).Distinct().GroupBy(n => JenkHash.GenHash(n)).ToDictionary(x => x.Key, x => x.First()) : new();
        var res = new Dictionary<uint, string>();
        if (Directory.Exists(s))
            foreach (var f in Directory.GetFiles(s, "*.ytyp"))
                try { foreach (var a in Mlo.LoadYtyp(f).AllArchetypes ?? Array.Empty<Archetype>()) { var h = a._BaseArchetypeDef.name.Hash; res[h] = models.TryGetValue(h, out var n) ? n : NameOf(h); } } catch { }
        return res;
    }

    static bool ToolMade(string sessionDir)
    {
        var o = Session.FindOriginal(sessionDir);
        if (o == null) return false;
        return new[] { "fxmanifest.lua", "__resource.lua" }.Select(n => Path.Combine(o.Dir, n)).Any(f => File.Exists(f) && Regex.IsMatch(File.ReadAllText(f), @"^\s*author\s*\(?\s*['""]GTA Tool['""]", RegexOptions.Multiline));
    }

    /// <summary>Karte aus dem Paket mit dem GTA-Original vergleichen (bei mehreren Fassungen mit der ähnlichsten). null = keine Original-Karte.</summary>
    static Diff Compare(string file, string sessionDir, Game g)
    {
        var name = Path.GetFileName(file).ToLowerInvariant();
        if (Names(g) is not { } all || !all.TryGetValue(Norm(name), out var spots)) return null;
        YmapFile mine; try { mine = Load(file); } catch { return null; }
        var pack = PackNames(sessionDir);
        Diff best = null;
        foreach (var at in spots.Where(x => x.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)))
        {
            var i = at.IndexOf('|');
            YmapFile orig;
            try { var (data, fe) = World.ReadEntry(g.Gta, at[..i], at[(i + 1)..]); if (data == null) continue; orig = new YmapFile(); orig.Load(data, fe); } catch { continue; }
            var d = Compare(orig, mine);
            if (best == null || d.Count < best.Count) best = d;
        }
        if (best == null) return null;
        best.File = file; best.Name = name;
        // Fingerabdruck: nur eigene Teile („<name>_a1“) an gleicher Stelle und genau 150 m tiefer gesetzte Objekte
        bool print = best.Replaced.Count + best.Hidden.Count > 0 && best.Moved.Count + best.Added.Count + best.Other == 0
            && best.Replaced.All(c => pack.TryGetValue(c.New._CEntityDef.archetypeName.Hash, out var n) && OwnPart.IsMatch(n)) && best.Hidden.All(c => c.New != null && Math.Abs(c.Old.Position.Z - c.New.Position.Z - 150) < 0.01f);
        best.Ours = print || (best.Other == 0 && ToolMade(sessionDir));
        return best;
    }

    static Diff Compare(YmapFile orig, YmapFile mine)
    {
        var res = new Diff();
        static string Key(YmapEntityDef e) => FormattableString.Invariant($"{e._CEntityDef.archetypeName.Hash:X8}|{e.Position.X:0.00}|{e.Position.Y:0.00}|{e.Position.Z:0.00}");
        static bool SameTurn(YmapEntityDef a, YmapEntityDef b) => (a._CEntityDef.rotation - b._CEntityDef.rotation).Length() < 1e-3f && Math.Abs(a._CEntityDef.scaleXY - b._CEntityDef.scaleXY) + Math.Abs(a._CEntityDef.scaleZ - b._CEntityDef.scaleZ) < 1e-3f;
        YmapEntityDef[] A = orig.AllEntities ?? Array.Empty<YmapEntityDef>(), B = mine.AllEntities ?? Array.Empty<YmapEntityDef>();
        var pool = B.GroupBy(Key).ToDictionary(x => x.Key, x => x.ToList());
        var left = new List<YmapEntityDef>();
        foreach (var a in A)
        {
            if (pool.TryGetValue(Key(a), out var l) && l.FirstOrDefault(b => SameTurn(a, b)) is { } hit) l.Remove(hit); else left.Add(a);
        }
        var rest = pool.Values.SelectMany(l => l).ToList();
        foreach (var a in left)
        {
            var d = a._CEntityDef;
            // Dasselbe Objekt in der geänderten Karte: gleicher Platz in der Liste (und noch etwas gemeinsam), sonst gleiche Kennung
            var b = rest.FirstOrDefault(x => x.Index == a.Index && x.IsMlo == a.IsMlo && (x._CEntityDef.guid == d.guid || (x.Position - a.Position).Length() < 0.01f || x._CEntityDef.archetypeName.Hash == d.archetypeName.Hash && A.Length == B.Length))
                ?? (d.guid != 0 ? rest.FirstOrDefault(x => x._CEntityDef.guid == d.guid && x.IsMlo == a.IsMlo) : null);
            if (b != null) rest.Remove(b);
            bool hd = !a.IsMlo && World.IsHd(d);
            if (!hd) { res.Other++; continue; }
            var ch = new Change { Old = a, New = b };
            bool same = b != null && b._CEntityDef.archetypeName.Hash == d.archetypeName.Hash;
            if (b == null || (same && a.Position.Z - b.Position.Z > 50)) res.Hidden.Add(ch);
            else if (!same) res.Replaced.Add(ch);
            else if ((a.Position - b.Position).Length() < 0.1f) res.Other++;          // nur gedreht: Alt und Neu ließen sich beim Ausblenden nicht unterscheiden
            else res.Moved.Add(ch);
        }
        foreach (var b in rest) if (b.IsMlo || !World.IsHd(b._CEntityDef)) res.Other++; else res.Added.Add(new Change { New = b });
        return res;
    }

    static List<Diff> OldMaps(string sessionDir, Game g)
    {
        var s = Path.Combine(sessionDir, "stream");
        var res = new List<Diff>();
        if (!Directory.Exists(s) || !Directory.EnumerateFiles(s, "*.ymap").Any()) return res;
        var known = Names(g);
        if (known == null) return res;
        if (!string.IsNullOrEmpty(g.Props)) Props.Load(g.Props);
        foreach (var f in Directory.GetFiles(s, "*.ymap").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            if (known.ContainsKey(Norm(f)) && Compare(f, sessionDir, g) is { Ours: true } d) res.Add(d);
        return res;
    }

    /// <summary>Umgeschriebene Original-Karten aus früheren Exporten dieses Tools suchen (nichts wird geändert).</summary>
    public static object FindOld(string sessionDir, Game g)
    {
        var list = OldMaps(sessionDir, g);
        var pack = PackNames(sessionDir);
        var (add, hide) = Collect(list, pack);
        return new
        {
            files = list.Select(d => d.Name).ToList(),
            objects = add.Select(a => new { name = NameOf(a.item.D.archetypeName.Hash, pack), pos = new[] { a.item.D.position.X, a.item.D.position.Y, a.item.D.position.Z } }).ToList(),
            hidden = hide.Select(h => new { name = h.hide.Name, pos = new[] { h.hide.X, h.hide.Y, h.hide.Z } }).ToList(),
        };
    }

    /// <summary>Alle Änderungen einmal je Stelle: Die normale und die hei_-Fassung einer Karte enthalten dasselbe Objekt.</summary>
    static (List<(string plan, OwnMap.Item item)> add, List<(string plan, OwnMap.Hide hide)> hide) Collect(List<Diff> list, Dictionary<uint, string> pack)
    {
        var add = new Dictionary<string, (string, OwnMap.Item)>();
        var hide = new Dictionary<string, (string, OwnMap.Hide)>();
        foreach (var d in list.OrderByDescending(d => d.Name.StartsWith("hei_")))
            foreach (var c in d.Replaced.Concat(d.Moved).Concat(d.Added).Concat(d.Hidden))
            {
                string plan = c.New != null && pack.TryGetValue(c.New._CEntityDef.archetypeName.Hash, out var n) && OwnPart.Match(n) is { Success: true } m ? m.Groups["plan"].Value : "";
                if (c.Old != null)
                {
                    var h = OwnMap.HideOf(c.Old._CEntityDef, NameOf(c.Old._CEntityDef.archetypeName.Hash));
                    // Verschobenes Objekt gleich daneben: nicht mit ausblenden
                    if (d.Moved.Contains(c)) h.R = Math.Min(2, (c.Old.Position - c.New.Position).Length() * 0.45f);
                    hide.TryAdd(h.Key, (plan, h));
                }
                if (c.New == null || d.Hidden.Contains(c)) continue;
                var e = c.New._CEntityDef;
                add.TryAdd(FormattableString.Invariant($"{e.archetypeName.Hash:X8}|{e.position.X:0.0}|{e.position.Y:0.0}|{e.position.Z:0.0}"), (plan, new OwnMap.Item { D = e, Ext = c.New.Extensions }));
            }
        return (add.Values.ToList(), hide.Values.ToList());
    }

    /// <summary>Umgeschriebene Original-Karten durch eine eigene Karte und das Ausblende-Skript ersetzen. Die alten Dateien landen in den Sicherungen.</summary>
    public static object Convert(string sessionDir, Game g, string backupDir)
    {
        var list = OldMaps(sessionDir, g);
        if (list.Count == 0) throw new UserError("In dieser Resource stecken keine umgeschriebenen Original-Karten.");
        var pack = PackNames(sessionDir);
        var (add, hide) = Collect(list, pack);
        var s = Path.Combine(sessionDir, "stream");
        var plans = add.Select(a => a.plan).Concat(hide.Select(h => h.plan)).Where(p => p.Length > 0).Distinct().ToList();
        // Weggeräumte Kleinteile gehören zu keinem eigenen Teil: beim (einzigen oder ersten) Bauwerk mitführen
        var rest = plans.FirstOrDefault() ?? Session.SafeName(Session.FindOriginal(sessionDir)?.Name ?? "karte");
        string Plan(string p) => p.Length > 0 ? p : rest;
        var size = OwnMap.Sizes(sessionDir);
        var files = new List<string>();
        foreach (var x in add.GroupBy(a => Plan(a.plan)))
        {
            var name = x.Key + OwnMap.Suffix; var f = Path.Combine(s, name + ".ymap");
            var items = x.Select(a => a.item).ToList();
            if (File.Exists(f)) { items.InsertRange(0, (Load(f).AllEntities ?? Array.Empty<YmapEntityDef>()).Select(e => new OwnMap.Item { D = e._CEntityDef, Ext = e.Extensions })); Session.Backup(f, backupDir); }
            File.WriteAllBytes(f, OwnMap.Build(name, items, size));
            JenkIndex.Ensure(name);
            files.Add(name + ".ymap");
        }
        var groups = OwnMap.LoadHides(sessionDir);
        foreach (var x in hide.GroupBy(h => Plan(h.plan)))
        {
            if (!groups.TryGetValue(x.Key, out var l)) groups[x.Key] = l = new();
            l.AddRange(x.Select(h => h.hide).Where(h => l.All(k => k.Key != h.Key)));
        }
        OwnMap.SaveHides(sessionDir, groups);
        foreach (var d in list) { Session.Backup(d.File, backupDir); File.Delete(d.File); }
        // Platzierungen aus denselben Exporten hatten keinen Kartennamen und einen leeren Objektbereich
        foreach (var p in plans)
        {
            var f = Path.Combine(s, p + MloPack.MapSuffix + ".ymap");
            if (!File.Exists(f)) continue;
            var y = Load(f);
            if (y._CMapData.name.Hash != 0) continue;
            OwnMap.SetExtents(y, size);
            var bytes = y.Save();
            Session.Backup(f, backupDir); File.WriteAllBytes(f, bytes);
        }
        return new { removed = list.Select(d => d.Name).ToList(), files, objects = add.Count, hidden = hide.Count };
    }
}
