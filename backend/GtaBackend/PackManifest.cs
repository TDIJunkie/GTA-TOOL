using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// stream/_manifest.ymf: meldet Interiors beim Spiel an. Fehlt die Datei, kennt GTA die Karte mit dem Interior nicht als Innenraum,
/// findet beim Laden keinen CInteriorProxy und stürzt ab. Deshalb wird sie bei jedem Export mit Interior geschrieben.
///   imapDependencies_2   Karte → .ytyp ihrer Objekte; Karten mit Interior tragen INTERIOR_DATA
///   itypDependencies_2   .ytyp des Interiors → .ytyp der Objekte darin
///   Interiors            Interior → Kollision (.ybn) in dessen eigenem Raum
/// Bringt eine geöffnete Resource schon eine _manifest.ymf mit, bleiben deren Einträge und fehlende kommen dazu.
/// </summary>
public static class PackManifest
{
    public const string FileName = "_manifest.ymf";
    const string Interior = "INTERIOR_DATA", Maps2 = "imapDependencies_2", Types2 = "itypDependencies_2", Inner = "Interiors", Deps = "itypDepArray";
    static readonly (string name, string type, string key, string list)[] Sections =
    {
        ("MapDataGroups", "CMapDataGroup", null, null), ("HDTxdBindingArray", "CHDTxdAssetBinding", null, null), ("imapDependencies", "CImapDependency", null, null),
        (Maps2, "CImapDependencies", "imapName", Deps), (Types2, "CItypDependencies", "itypName", Deps), (Inner, "CInteriorBoundsFiles", "Name", "Bounds"),
    };

    // ------------------------------------------------------------------ Lesen und Schreiben

    class Doc { public string File; public XElement Root; public bool Dirty; }

    static uint H(string s)
    {
        s = (s ?? "").Trim();
        if (s.Length == 0) return 0;
        return s.StartsWith("hash_", StringComparison.OrdinalIgnoreCase) && uint.TryParse(s.AsSpan(5), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : JenkHash.GenHash(s);
    }

    static XElement Empty() => new("CPackFileMetaData", Sections.Select(s => new XElement(s.name, new XAttribute("itemType", s.type))));

    /// <summary>_manifest.ymf in jeder üblichen Form lesen: binär (PSO), Binär-XML (RBF) oder als XML-Text gespeichert.</summary>
    internal static XElement Parse(byte[] data)
    {
        int i = data.Length > 2 && data[0] == 0xEF && data[1] == 0xBB ? 3 : 0;
        while (i < data.Length && char.IsWhiteSpace((char)data[i])) i++;
        bool text = i < data.Length && data[i] == '<';
        XElement root;
        if (text) root = XDocument.Load(new MemoryStream(data, i, data.Length - i)).Root;
        else
        {
            var y = new YmfFile();
            y.Load(data, new RpfBinaryFileEntry());
            var xml = y.Pso != null ? PsoXml.GetXml(y.Pso) : y.Rbf != null ? RbfXml.GetXml(y.Rbf) : throw new InvalidDataException("unbekanntes Format");
            root = XDocument.Parse(xml).Root;
        }
        if (root == null || !root.Name.LocalName.Equals("CPackFileMetaData", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("kein CPackFileMetaData");
        var res = Empty();
        foreach (var (name, _, key, list) in Sections)
            foreach (var item in root.Elements(name).Elements("Item"))
            {
                var x = new XElement(item);
                if (text) Tidy(x, name);
                if (key != null && x.Element(list) == null) x.Add(new XElement(list));
                res.Element(name)!.Add(x);
            }
        return res;
    }

    /// <summary>Von Hand geschriebenes XML: GTA vergleicht Namen klein geschrieben, CodeWalker nimmt sie beim Umwandeln so, wie sie dastehen.</summary>
    static void Tidy(XElement item, string section)
    {
        foreach (var list in item.Elements().Where(e => e.Name.LocalName is Deps or "Bounds" or "WeatherTypes" && !e.HasElements && e.Value.Trim().Length > 0).ToList())
        {
            var names = list.Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            list.Value = "";
            foreach (var n in names) list.Add(new XElement("Item", n));
        }
        if (item.Element("manifestFlags") is { } f)
        {
            bool on = f.Value.Contains(Interior, StringComparison.OrdinalIgnoreCase) || ((string)f.Attribute("value") ?? f.Value).Trim() == "1";
            f.ReplaceWith(on ? new XElement("manifestFlags", Interior) : new XElement("manifestFlags"));
        }
        if (section == "HDTxdBindingArray") return;     // echte Texte, keine Namens-Hashes
        foreach (var e in item.Descendants().Where(e => !e.HasElements && e.Name.LocalName != "manifestFlags" && e.Value.Trim().Length > 0)) e.Value = e.Value.Trim().ToLowerInvariant();
    }

    internal static byte[] Bytes(XElement root)
    {
        var doc = new XmlDocument();
        doc.LoadXml("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + root);
        return XmlPso.GetPso(doc).Save();
    }

    static string Key(XElement e, string child) => H((string)e.Element(child)).ToString("X8");
    static bool IsInterior(XElement e) => ((string)e.Element("manifestFlags") ?? "").Contains(Interior);
    static string Names(IEnumerable<uint> l) => string.Join(",", l.Where(h => h != 0).Select(h => h.ToString("X8")));

    /// <summary>Geschriebene Datei mit YmfFile zurücklesen und mit dem Soll vergleichen. null = alles gleich.</summary>
    internal static string Compare(XElement want, byte[] data)
    {
        var y = new YmfFile();
        y.Load(data, new RpfBinaryFileEntry());
        if (y.Pso == null) return "die Datei ist nicht lesbar";
        List<string> Want(string section, string key, string list) => want.Element(section)!.Elements("Item").Select(e => Key(e, key) + (key == "Name" ? "" : IsInterior(e) ? "+" : "-") + Names(e.Element(list)!.Elements("Item").Select(i => H(i.Value)))).ToList();
        // YmfFile liest manifestFlags an der falschen Stelle (immer 0), die Kennzeichnung kommt daher aus der XML-Ansicht derselben Datei
        var xml = Parse(data);
        List<bool> Flags(string section) => xml.Element(section)!.Elements("Item").Select(IsInterior).ToList();
        List<bool> fm = Flags(Maps2), ft = Flags(Types2);
        var maps = (y.imapDependencies2 ?? Array.Empty<YmfImapDependency2>()).Select((d, i) => d.Dep.imapName.Hash.ToString("X8") + (fm.ElementAtOrDefault(i) ? "+" : "-") + Names((d.itypDepArray ?? Array.Empty<MetaHash>()).Select(h => h.Hash)));
        var types = (y.itypDependencies2 ?? Array.Empty<YmfItypDependency2>()).Select((d, i) => d.Dep.itypName.Hash.ToString("X8") + (ft.ElementAtOrDefault(i) ? "+" : "-") + Names((d.itypDepArray ?? Array.Empty<MetaHash>()).Select(h => h.Hash)));
        var inner = (y.Interiors ?? Array.Empty<YmfInterior>()).Select(d => d.Interior.Name.Hash.ToString("X8") + Names((d.Bounds ?? Array.Empty<MetaHash>()).Select(h => h.Hash)));
        if (!Want(Maps2, "imapName", Deps).SequenceEqual(maps)) return "die Karten (imapDependencies_2) stimmen nicht";
        if (!Want(Types2, "itypName", Deps).SequenceEqual(types)) return "die Definitionen (itypDependencies_2) stimmen nicht";
        if (!Want(Inner, "Name", "Bounds").SequenceEqual(inner)) return "die Interiors stimmen nicht";
        foreach (var (section, count) in new[] { ("MapDataGroups", y.MapDataGroups?.Length ?? 0), ("HDTxdBindingArray", y.HDTxdAssetBindings?.Length ?? 0), ("imapDependencies", y.imapDependencies?.Length ?? 0) })
            if (want.Element(section)!.Elements("Item").Count() != count) return $"in {section} fehlen Einträge";
        return null;
    }

    // ------------------------------------------------------------------ Schon vorhandene Dateien

    static string Folder(string sessionDir) => Path.Combine(sessionDir, "manifest");

    /// <summary>Beim Öffnen merken – auch aus einzelnen Dateien, .rpf-Archiven und mehreren Resources.</summary>
    internal static void Keep(string sessionDir, string origin, byte[] data)
    {
        Directory.CreateDirectory(Folder(sessionDir));
        File.WriteAllBytes(Path.Combine(Folder(sessionDir), Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(origin.ToLowerInvariant())))[..16] + ".ymf"), data);
    }

    internal static bool HasKept(string sessionDir) => Directory.Exists(Folder(sessionDir)) && Directory.EnumerateFiles(Folder(sessionDir), "*.ymf").Any();

    /// <summary>Einträge aus einer anderen Datei übernehmen, soweit sie noch fehlen.</summary>
    static bool Union(List<Doc> docs, Doc to, XElement other)
    {
        bool changed = false;
        foreach (var (name, _, key, list) in Sections)
            foreach (var item in other.Element(name)!.Elements("Item"))
            {
                var have = docs.SelectMany(d => d.Root.Element(name)!.Elements("Item").Select(e => (d, e)));
                if (key == null) { if (have.Any(x => XNode.DeepEquals(x.e, item))) continue; }
                else if (have.FirstOrDefault(x => Key(x.e, key) == Key(item, key)) is { e: not null } hit)
                {
                    if (key != "Name" && IsInterior(item) && !IsInterior(hit.e)) { SetInterior(hit.e); hit.d.Dirty = changed = true; }
                    foreach (var n in item.Element(list)!.Elements("Item")) if (AddName(hit.e.Element(list), n.Value)) hit.d.Dirty = changed = true;
                    continue;
                }
                to.Root.Element(name)!.Add(new XElement(item));
                to.Dirty = changed = true;
            }
        return changed;
    }

    static void SetInterior(XElement item)
    {
        var f = new XElement("manifestFlags", Interior);
        if (item.Element("manifestFlags") is { } old) old.ReplaceWith(f); else item.Elements().First().AddAfterSelf(f);
    }

    static bool AddName(XElement list, string name)
    {
        if (H(name) == 0 || list.Elements("Item").Any(e => H(e.Value) == H(name))) return false;
        list.Add(new XElement("Item", name));
        return true;
    }

    // ------------------------------------------------------------------ Schreiben

    /// <summary>
    /// _manifest.ymf der fertigen Resource anlegen oder ergänzen. Ist schon alles drin, bleibt die Datei Byte für Byte gleich.
    /// Liefert „neu“, „ergänzt“ oder null.
    /// </summary>
    internal static string Write(MloPack.Pack pack, string sessionDir, MapCheck.Game game, List<string> warnings)
    {
        var docs = new List<Doc>(); var closed = new List<string>();
        foreach (var f in Directory.EnumerateFiles(pack.Dir, "*.ymf", SearchOption.AllDirectories).OrderBy(f => f.Count(c => c is '\\' or '/')).ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
            try { docs.Add(new Doc { File = f, Root = Parse(File.ReadAllBytes(f)) }); } catch (Exception ex) { closed.Add(f); Program.Log($"{f}: {ex.Message}"); }
        var kept = HasKept(sessionDir) ? Directory.GetFiles(Folder(sessionDir), "*.ymf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList() : new();
        if (pack.Mlos.Count == 0 && !pack.Maps.Any(m => m.Y.CMloInstanceDefs?.Length > 0 || MapEdit.IsMap(m.Name)) && (docs.Count > 0 || closed.Count > 0 || kept.Count == 0)) return null;
        Program.Progress("_manifest.ymf wird vorbereitet …");

        // Nicht lesbar (z. B. mit Escrow verschlüsselt): eine zweite Datei darf es nicht geben
        if (docs.Count == 0 && closed.Count > 0)
        {
            var file = Path.GetFileName(closed[0]);
            if (pack.Mlos.FirstOrDefault(m => m.Type.Own && m.Tool) is { } own)
                throw new UserError($"Export abgebrochen: Die {file} dieser Resource ist verschlüsselt oder beschädigt. Das Interior „{own.Name}“ lässt sich darin nicht anmelden, und ohne Anmeldung stürzt GTA ab. Bitte das Interior als eigene Resource exportieren.");
            warnings.Add($"Die {file} dieser Resource ist verschlüsselt oder nicht lesbar. Sie wurde unverändert übernommen.");
            return null;
        }

        bool isNew = docs.Count == 0;
        if (isNew)
        {
            byte[] only = null;
            var first = new Doc { File = Path.Combine(pack.Dir, "stream", FileName), Root = Empty() };
            docs.Add(first);
            foreach (var f in kept)
                try { var data = File.ReadAllBytes(f); Union(docs, first, Parse(data)); only = kept.Count == 1 ? data : null; }
                catch (Exception ex) { warnings.Add($"Eine {FileName} aus den geöffneten Dateien ist nicht lesbar. Ihre Einträge fehlen im Export."); Program.Log($"{f}: {ex.Message}"); }
            if (only != null) { Directory.CreateDirectory(Path.GetDirectoryName(first.File)!); File.WriteAllBytes(first.File, only); first.Dirty = false; }
        }
        // Dazugeöffnete Dateien, deren Einträge hier noch fehlen
        var target = docs.FirstOrDefault(d => Path.GetFileName(d.File).Equals(FileName, StringComparison.OrdinalIgnoreCase)) ?? docs[0];
        if (!isNew) foreach (var f in kept) try { Union(docs, target, Parse(File.ReadAllBytes(f))); } catch { /* unlesbar: die Datei selbst ist oben schon erfasst */ }

        foreach (var d in docs) if (Rename(d.Root, pack)) d.Dirty = true;
        Fill(docs, target, pack, game, warnings);

        bool wrote = false;
        foreach (var d in docs.Where(d => d.Dirty))
        {
            var bytes = Bytes(d.Root);
            Directory.CreateDirectory(Path.GetDirectoryName(d.File)!);
            File.WriteAllBytes(d.File, bytes);
            if (Compare(d.Root, File.ReadAllBytes(d.File)) is { } wrong) throw new UserError($"Export abgebrochen: Die {FileName} ließ sich nicht richtig schreiben, {wrong}.");
            wrote = true;
        }
        return !wrote ? null : isNew && kept.Count == 0 ? "neu" : "ergänzt";
    }

    /// <summary>Einträge für Dateien, die das Tool beim Öffnen umbenannt hat, auf den neuen Namen umschreiben.</summary>
    static bool Rename(XElement root, MloPack.Pack pack)
    {
        bool changed = false;
        foreach (var m in pack.Mlos.Where(m => m.Tool))
        {
            string to = m.Name + MloPack.MapSuffix, from = m.Name + "_milo", col = m.Name + "_col";
            var maps = root.Element(Maps2)!.Elements("Item").ToList();
            if (pack.HasMap(to) && !pack.HasMap(from) && maps.All(e => Key(e, "imapName") != H(to).ToString("X8")) && maps.FirstOrDefault(e => H((string)e.Element("imapName")) == H(from)) is { } old) { old.Element("imapName")!.Value = to; changed = true; }
            if (pack.Collision(m.Name) == null || pack.Collision(col) != null) continue;
            foreach (var b in root.Element(Inner)!.Elements("Item").SelectMany(e => e.Element("Bounds")!.Elements("Item")).Where(b => H(b.Value) == H(col)).ToList())
            {
                if (b.Parent!.Elements("Item").Any(x => H(x.Value) == H(m.Name))) b.Remove(); else b.Value = m.Name;
                changed = true;
            }
        }
        return changed;
    }

    static void Fill(List<Doc> docs, Doc target, MloPack.Pack pack, MapCheck.Game game, List<string> warnings)
    {
        bool unknown = false;
        // .ytyp-Dateien zu Objekten: erst im Paket, dann im Spiel
        List<string> TypesOf(IEnumerable<uint> archetypes, string self)
        {
            var res = new List<string>();
            foreach (var h in archetypes.Distinct())
            {
                if (!pack.TypeOf.TryGetValue(h, out var t))
                {
                    var all = GameTypes(game);
                    if (all == null) { unknown = true; continue; }
                    if (!all.TryGetValue(h, out t)) continue;
                }
                if (t != self && !res.Contains(t)) res.Add(t);
            }
            // eigene Definitionen zuerst, dann die des Spiels
            return res.OrderBy(t => pack.Types.Any(y => y.Name == t) ? 0 : 1).ThenBy(t => t, StringComparer.Ordinal).ToList();
        }
        XElement Find(string section, string key, string name, out Doc doc)
        {
            foreach (var d in docs) if (d.Root.Element(section)!.Elements("Item").FirstOrDefault(e => H((string)e.Element(key)) == H(name)) is { } e) { doc = d; return e; }
            doc = target; return null;
        }
        void Need(string section, string key, string name, bool interior, bool complete, Func<List<string>> deps)
        {
            var e = Find(section, key, name, out var doc);
            if (e == null)
            {
                doc.Root.Element(section)!.Add(new XElement("Item", new XElement(key, name), interior ? new XElement("manifestFlags", Interior) : new XElement("manifestFlags"), new XElement(Deps, deps().Select(d => new XElement("Item", d)))));
                doc.Dirty = true;
                return;
            }
            if (interior && !IsInterior(e)) { SetInterior(e); doc.Dirty = complete = true; }
            if (complete) foreach (var d in deps()) if (AddName(e.Element(Deps), d)) doc.Dirty = true;
        }

        static bool HasInterior(MloPack.MapInfo m) => m.Y.CMloInstanceDefs?.Length > 0;
        foreach (var m in pack.Maps.OrderBy(m => HasInterior(m) ? 0 : 1).ThenBy(m => m.Name, StringComparer.Ordinal))
        {
            // Karten ohne Interior aus einer fremden Resource liefen auch bisher ohne Eintrag
            if (!HasInterior(m) && !m.Own && !m.Name.EndsWith(OwnMap.Suffix) && !MapEdit.IsMap(m.Name)) continue;
            // Die Definition des Interiors selbst muss immer dabeistehen, sonst fehlt sie beim Laden der Karte
            bool all = m.Own || MapEdit.IsMap(m.Name) || Find(Maps2, "imapName", m.Name, out _) is { } e && pack.Mlos.Where(i => i.Placed.Any(x => x.map == m)).Any(i => e.Element(Deps)!.Elements("Item").All(d => H(d.Value) != H(i.Type.Name)));
            Need(Maps2, "imapName", m.Name, HasInterior(m), all, () => TypesOf((m.Y.AllEntities ?? Array.Empty<YmapEntityDef>()).Select(e => e._CEntityDef.archetypeName.Hash), null));
        }
        foreach (var t in pack.Mlos.GroupBy(m => m.Type).OrderBy(g => g.Key.Name, StringComparer.Ordinal))
            Need(Types2, "itypName", t.Key.Name, true, t.Key.Own, () => TypesOf(t.SelectMany(m => (m.M.entities ?? Array.Empty<MCEntityDef>()).Concat((m.M.entitySets ?? Array.Empty<MCMloEntitySet>()).SelectMany(s => s.Entities ?? Array.Empty<MCEntityDef>()))).Select(e => e._Data.archetypeName.Hash), t.Key.Name));
        foreach (var m in pack.Mlos.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            var e = Find(Inner, "Name", m.Name, out var doc);
            if (e != null && !m.Tool) continue;
            // Kollision so benannt wie das Interior, wie bei GTA. Liegt sie in Weltkoordinaten, gehört sie nicht zum Interior.
            var file = pack.Collision(m.Name);
            if (file == null || MloPack.IsLocal(file, m) != true) continue;
            if (e == null) { e = new XElement("Item", new XElement("Name", m.Name), new XElement("Bounds")); doc.Root.Element(Inner)!.Add(e); doc.Dirty = true; }
            if (AddName(e.Element("Bounds"), m.Name)) doc.Dirty = true;
        }
        if (unknown) warnings.Add($"{(pack.Mlos.Count > 0 ? "Das Interior" : "Die Karte")} benutzt Original-Objekte von GTA. In der {FileName} fehlen ihre Definitionen, weil der GTA-V-Ordner nicht eingestellt ist. Einzelne Möbel können dadurch später oder gar nicht erscheinen.");
    }

    // ------------------------------------------------------------------ Prüfung vor dem Export

    /// <summary>Angemeldete Karten und Interiors aus allen .ymf der Resource. sealed: nicht lesbare Datei dabei.</summary>
    internal static (HashSet<uint> maps, Dictionary<uint, List<uint>> interiors, bool closed) Registered(string res)
    {
        var maps = new HashSet<uint>(); var inner = new Dictionary<uint, List<uint>>(); bool closed = false;
        foreach (var f in Directory.EnumerateFiles(res, "*.ymf", SearchOption.AllDirectories))
        {
            XElement r;
            try { r = Parse(File.ReadAllBytes(f)); } catch { closed = true; continue; }
            foreach (var e in r.Element(Maps2)!.Elements("Item").Where(IsInterior)) maps.Add(H((string)e.Element("imapName")));
            foreach (var e in r.Element(Inner)!.Elements("Item"))
            {
                var h = H((string)e.Element("Name"));
                if (!inner.TryGetValue(h, out var l)) inner[h] = l = new();
                l.AddRange(e.Element("Bounds")!.Elements("Item").Select(b => H(b.Value)).Where(b => b != 0));
            }
        }
        return (maps, inner, closed);
    }

    // ------------------------------------------------------------------ Welches Objekt steht in welcher .ytyp des Spiels?

    class TypeFile { public string Stamp { get; set; } public Dictionary<string, List<uint>> Types { get; set; } = new(); }
    static (string stamp, Dictionary<uint, string> map) types;

    static Dictionary<uint, string> GameTypes(MapCheck.Game g)
    {
        if (MapCheck.Archives(g) is not { } a) return null;
        if (types.stamp == a.stamp) return types.map;
        var cache = string.IsNullOrEmpty(g.World) ? null : Path.Combine(Path.GetDirectoryName(g.World)!, "gta-ytyps.json");
        TypeFile file = null;
        try { if (cache != null && File.Exists(cache) && JsonSerializer.Deserialize<TypeFile>(File.ReadAllText(cache)) is { Types.Count: > 0 } have && have.Stamp == a.stamp) file = have; } catch { }
        if (file == null)
        {
            // Spätere Archive überschreiben frühere, wie im Spiel
            var owner = new Dictionary<uint, string>();
            int i = 0, bad = 0;
            foreach (var path in a.files)
            {
                Program.Progress($"Objekt-Definitionen von GTA werden gelesen ({++i}/{a.files.Count}) …", (int)(100.0 * i / a.files.Count));
                RpfFile rpf; try { rpf = Props.Archive(path); } catch (Exception ex) { Program.Log($"Definitionen {path}: {ex.Message}"); bad++; continue; }
                foreach (var (o, fe) in Props.Walk(rpf).Where(x => x.fe.Name.EndsWith(".ytyp", StringComparison.OrdinalIgnoreCase)))
                    try
                    {
                        var y = new YtypFile(); y.Load(o.ExtractFile(fe), fe);
                        var n = MloPack.Base(fe.Name);
                        foreach (var t in y.AllArchetypes ?? Array.Empty<Archetype>()) owner[t._BaseArchetypeDef.name.Hash] = n;
                    }
                    catch (Exception ex) { Program.Log($"{fe.Path}: {ex.Message}"); }
            }
            if (owner.Count == 0) return null;
            file = new TypeFile { Stamp = a.stamp, Types = owner.GroupBy(x => x.Value).OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Select(y => y.Key).ToList()) };
            if (bad == 0 && cache != null) try { Directory.CreateDirectory(Path.GetDirectoryName(cache)!); File.WriteAllText(cache, JsonSerializer.Serialize(file)); } catch (Exception ex) { Program.Log($"Definitionen: {ex.Message}"); }
        }
        var map = new Dictionary<uint, string>();
        foreach (var (n, l) in file.Types) { JenkIndex.Ensure(n); foreach (var h in l) map[h] = n; }
        types = (a.stamp, map);
        return map;
    }
}
