using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Zusatz-Skins für Original-GTA-Waffen – die normale Waffe bleibt unverändert.
/// Gleicher Weg wie Rockstars eigene Skins (z. B. COMPONENT_HEAVYPISTOL_VARMOD_LUXE):
///  – Kopie von Modell, _hi, Texturen (+hi) und Magazinen unter eigenem Namen (w_pi_pistol_gold …)
///  – Komponente vom Typ CWeaponComponentVariantModelInfo (ExtraComponents = passende Magazine)
///  – Original-CWeaponInfo aus der GTA-Installation, ergänzt um die Komponente am Bone gun_root
///    (im fxmanifest als WEAPONINFO_FILE_PATCH)
/// Die drei Metas heißen immer gleich (gtatool_skins_*.meta), daran werden die Skins beim erneuten Öffnen erkannt.
/// </summary>
public static class WeaponSkins
{
    public const string WeaponsFile = "gtatool_skins_weapons.meta";
    public const string ComponentsFile = "gtatool_skins_components.meta";
    public const string ArchetypesFile = "gtatool_skins_archetypes.meta";
    public const string LuaFile = "gtatool_skins.lua";
    const string VariantType = "CWeaponComponentVariantModelInfo";

    // Größte Werte, die in den GTA-Metas vorkommen – mehr Plätze hat das Spiel nicht sicher.
    const int MaxAttachPoints = 7, MaxComponents = 12, MaxExtra = 7;

    public static bool IsSkinWeapons(string rel) => Path.GetFileName(rel).Equals(WeaponsFile, StringComparison.OrdinalIgnoreCase);

    static readonly string[] NoSkinGroups =
        { "GROUP_THROWN", "GROUP_PETROLCAN", "GROUP_FIREEXTINGUISHER", "GROUP_UNARMED", "GROUP_PARACHUTE", "GROUP_DIGISCANNER", "GROUP_NIGHTVISION" };

    // ------------------------------------------------------------------ Metas laden / anlegen

    class Docs
    {
        public string Dir;
        public XDocument Weapons, Components, Archetypes;
        /// <summary>Liste, in die neue CWeaponInfo kommen: die, in der schon welche stehen, sonst der zweite Block (wie in den GTA-Metas).</summary>
        public XElement WeaponList
        {
            get
            {
                var lists = Weapons.Root!.Element("Infos")!.Elements("Item").Select(i => i.Element("Infos")).Where(i => i != null).ToList();
                return lists.FirstOrDefault(l => l.Elements("Item").Any(x => (string)x.Attribute("type") == "CWeaponInfo")) ?? lists[Math.Min(1, lists.Count - 1)];
            }
        }
        public XElement ComponentList => Components.Root!.Element("Infos");
        public XElement ArchetypeList => Archetypes.Root!.Element("InitDatas");
        public IEnumerable<XElement> WeaponItems => Weapons.Descendants("Item").Where(x => (string)x.Attribute("type") == "CWeaponInfo");
        public IEnumerable<XElement> SkinItems => ComponentList.Elements("Item").Where(x => (string)x.Attribute("type") == VariantType);
    }

    static XDocument EmptyWeapons() => XDocument.Parse("""
<CWeaponInfoBlob>
  <SlotNavigateOrder>
    <Item><WeaponSlots /></Item>
    <Item><WeaponSlots /></Item>
  </SlotNavigateOrder>
  <SlotBestOrder><WeaponSlots /></SlotBestOrder>
  <TintSpecValues />
  <FiringPatternAliases />
  <UpperBodyFixupExpressionData />
  <AimingInfos />
  <Infos>
    <Item><Infos /></Item>
    <Item><Infos /></Item>
    <Item><Infos /></Item>
    <Item><Infos /></Item>
  </Infos>
  <VehicleWeaponInfos />
  <Name>GTA Tool - Weapon Skins</Name>
</CWeaponInfoBlob>
""");
    static XDocument EmptyComponents() => XDocument.Parse("<CWeaponComponentInfoBlob><Data /><Infos /><InfoBlobName>GTA Tool - Weapon Skins</InfoBlobName></CWeaponComponentInfoBlob>");
    static XDocument EmptyArchetypes() => XDocument.Parse("<CWeaponModelInfo__InitDataList><InitDatas /></CWeaponModelInfo__InitDataList>");

    static List<string> Find(string sessionDir, string name)
    {
        var data = Path.Combine(sessionDir, "data");
        return Directory.Exists(data)
            ? Directory.GetFiles(data, name, SearchOption.AllDirectories).OrderBy(x => x.Length).ThenBy(x => x, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
    }

    static Docs LoadDocs(string sessionDir)
    {
        var w = Find(sessionDir, WeaponsFile).FirstOrDefault();
        var c = Find(sessionDir, ComponentsFile).FirstOrDefault();
        var a = Find(sessionDir, ArchetypesFile).FirstOrDefault();
        return new Docs
        {
            Dir = Path.GetDirectoryName(w ?? c ?? a) ?? Path.Combine(sessionDir, "data", "skins"),
            Weapons = w != null ? MetaData.LoadXml(w) : EmptyWeapons(),
            Components = c != null ? MetaData.LoadXml(c) : EmptyComponents(),
            Archetypes = a != null ? MetaData.LoadXml(a) : EmptyArchetypes(),
        };
    }

    static void SaveDocs(string sessionDir, Docs d, string backupDir)
    {
        Directory.CreateDirectory(d.Dir);
        var index = Session.LoadIndex(sessionDir);
        bool any = d.SkinItems.Any();
        foreach (var (name, doc) in new[] { (WeaponsFile, d.Weapons), (ComponentsFile, d.Components), (ArchetypesFile, d.Archetypes) })
        {
            var f = Find(sessionDir, name).FirstOrDefault() ?? Path.Combine(d.Dir, name);
            Session.Backup(f, backupDir);
            var rel = Path.GetRelativePath(sessionDir, f).Replace('\\', '/');
            if (!any)
            {
                if (File.Exists(f)) File.Delete(f);
                index.RemoveAll(e => Same(e.File, rel));
                continue;
            }
            Weapons.SaveXml(doc, f);
            if (!index.Any(e => Same(e.File, rel)))
                index.Add(new Session.IndexEntry { File = rel, Origin = "gta-skin/" + name, Source = "gta" });
        }
        Session.SaveIndex(sessionDir, index);
    }

    /// <summary>
    /// Mehrere Skin-Resources zusammen geöffnet → zu einem Satz Metas vereinen. Zwei Dateien, die dieselbe Waffe ändern,
    /// würden sich im Spiel gegenseitig überschreiben (es gäbe nur die Skins der zuletzt geladenen).
    /// </summary>
    public static bool Consolidate(string sessionDir)
    {
        var ws = Find(sessionDir, WeaponsFile);
        var cs = Find(sessionDir, ComponentsFile);
        var ars = Find(sessionDir, ArchetypesFile);
        if (ws.Count < 2 && cs.Count < 2 && ars.Count < 2) return false;
        var d = LoadDocs(sessionDir);
        foreach (var f in cs.Skip(1))
            foreach (var it in MetaData.LoadXml(f).Root!.Element("Infos")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                if (!d.ComponentList.Elements("Item").Any(x => Same(Weapons.Val(x, "Name"), Weapons.Val(it, "Name")))) d.ComponentList.Add(new XElement(it));
        foreach (var f in ars.Skip(1))
            foreach (var it in MetaData.LoadXml(f).Root!.Element("InitDatas")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                if (!d.ArchetypeList.Elements("Item").Any(x => Same(Weapons.Val(x, "modelName"), Weapons.Val(it, "modelName")))) d.ArchetypeList.Add(new XElement(it));
        var skins = SkinNames(d);
        foreach (var f in ws.Skip(1))
            foreach (var it in MetaData.LoadXml(f).Descendants("Item").Where(x => (string)x.Attribute("type") == "CWeaponInfo").ToList())
            {
                var have = d.WeaponItems.FirstOrDefault(x => Same(Weapons.Val(x, "Name"), Weapons.Val(it, "Name")));
                if (have == null) { d.WeaponList.Add(new XElement(it)); continue; }
                foreach (var n in ComponentNames(it).Where(skins.Contains).ToList())
                    if (!ComponentNames(have).Contains(n, StringComparer.OrdinalIgnoreCase)) AddComponent(have, n);
            }
        // Erst das vereinte Ergebnis sichern, dann die überzähligen Dateien entfernen
        SaveDocs(sessionDir, d, null);
        var index = Session.LoadIndex(sessionDir);
        foreach (var f in ws.Skip(1).Concat(cs.Skip(1)).Concat(ars.Skip(1)))
        {
            File.Delete(f);
            var rel = Path.GetRelativePath(sessionDir, f).Replace('\\', '/');
            index.RemoveAll(e => Same(e.File, rel));
        }
        Session.SaveIndex(sessionDir, index);
        return true;
    }

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static HashSet<string> SkinNames(Docs d) => d.SkinItems.Select(x => Weapons.Val(x, "Name")).Where(n => n != null).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ Befestigungspunkte

    static IEnumerable<string> ComponentNames(XElement weapon) =>
        (weapon.Element("AttachPoints")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            .SelectMany(p => p.Element("Components")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            .Select(c => Weapons.Val(c, "Name")).Where(n => n != null);

    static int CompCount(XElement point) => point.Element("Components")?.Elements("Item").Count() ?? 0;
    static bool IsRoot(XElement point) => Same(Weapons.Val(point, "AttachBone"), "gun_root");

    static int FreeSlots(XElement weapon)
    {
        var points = weapon.Element("AttachPoints")?.Elements("Item").ToList() ?? new List<XElement>();
        return Math.Max(0, MaxAttachPoints - points.Count) * MaxComponents
               + points.Where(IsRoot).Sum(p => Math.Max(0, MaxComponents - CompCount(p)));
    }

    static void AddComponent(XElement weapon, string component)
    {
        var item = new XElement("Item", new XElement("Name", component), new XElement("Default", new XAttribute("value", "false")));
        var aps = weapon.Element("AttachPoints");
        if (aps == null) weapon.Add(aps = new XElement("AttachPoints"));
        var root = aps.Elements("Item").FirstOrDefault(p => IsRoot(p) && CompCount(p) < MaxComponents);
        if (root != null)
        {
            var list = root.Element("Components");
            if (list == null) root.Add(list = new XElement("Components"));
            list.Add(item);
            return;
        }
        if (aps.Elements("Item").Count() >= MaxAttachPoints)
            throw new UserError($"{Weapons.Val(weapon, "Name")} hat keinen freien Platz mehr für einen weiteren Skin (Grenze von GTA).");
        aps.Add(new XElement("Item", new XElement("AttachBone", "gun_root"), new XElement("Components", item)));
    }

    // ------------------------------------------------------------------ Auskunft

    static List<string> WeaponsOf(Weapons.GtaCatalog cat, string model) =>
        cat.Infos.Keys.Where(n => n.StartsWith("WEAPON_") && Same(cat.Infos[n].Model, model)).OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).ToList();

    // (Schlagringe zählen als „unbewaffnet“, haben von GTA aber selbst Skins am gun_root)
    static bool NoSkins(XElement weapon) => NoSkinGroups.Contains(Weapons.Val(weapon, "Group") ?? "", StringComparer.OrdinalIgnoreCase)
        && !(weapon.Element("AttachPoints")?.Elements("Item").Any(IsRoot) ?? false);

    /// <summary>Ist ein Zusatz-Skin für dieses GTA-Modell möglich? Welche Waffen und Magazine gehören dazu?</summary>
    public static object Info(string sessionDir, string cacheFile, string model)
    {
        var cat = Weapons.LoadGta(cacheFile) ?? throw new UserError("Die GTA-Waffen wurden noch nicht eingelesen.");
        model = model.ToLowerInvariant();
        object No(string reason) => new { possible = false, reason };
        var names = WeaponsOf(cat, model);
        if (names.Count == 0) return No("Das ist ein Einzelteil (Magazin, Aufsatz) und keine Waffe. Zusatz-Skins gehen nur für ganze Waffen – Magazine werden dabei automatisch mitgenommen.");
        var d = !string.IsNullOrEmpty(sessionDir) && Directory.Exists(sessionDir) ? LoadDocs(sessionDir) : null;
        var items = names.Select(n => d?.WeaponItems.FirstOrDefault(x => Same(Weapons.Val(x, "Name"), n)) ?? XElement.Parse(cat.Infos[n].Xml)).ToList();
        if (items.Any(NoSkins)) return No("Für Wurfwaffen und Geräte unterstützt GTA keine Zusatz-Skins. Du kannst das Original aber ersetzen (Replace).");
        var free = items.Min(FreeSlots);
        if (free < 1) return No("Diese Waffe hat keinen freien Platz mehr für einen weiteren Skin (Grenze von GTA).");
        return new { possible = true, weapons = names, free, magazines = Magazines(cat, items).Select(m => m.model.ToLowerInvariant()).Distinct().Count() };
    }

    static List<(string comp, string model)> Magazines(Weapons.GtaCatalog cat, IEnumerable<XElement> weapons)
    {
        var res = new List<(string, string)>();
        foreach (var n in weapons.SelectMany(ComponentNames).Distinct(StringComparer.OrdinalIgnoreCase))
            if (cat.Components.TryGetValue(n, out var c) && c.Type == "CWeaponComponentClipInfo" && !string.IsNullOrEmpty(c.Model)) res.Add((n, c.Model));
        return res.Take(MaxExtra).ToList();
    }

    // ------------------------------------------------------------------ Anlegen

    static string Id(string text)
    {
        var s = text.Trim().ToLowerInvariant().Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss");
        s = Regex.Replace(s, "[^a-z0-9]+", "_").Trim('_');
        return s.Length > 24 ? s[..24].Trim('_') : s;
    }

    public static object Create(string sessionDir, string gtaPath, string propsCache, string cacheFile, string cacheDir,
        string model, string label, bool withMagazines, string backupDir)
    {
        var cat = Weapons.LoadGta(cacheFile) ?? throw new UserError("Die GTA-Waffen wurden noch nicht eingelesen.");
        model = model.ToLowerInvariant();
        label = (label ?? "").Trim();
        if (label.Length > 40) throw new UserError("Der Name ist zu lang (max. 40 Zeichen).");
        var id = Id(label);
        if (id.Length == 0) throw new UserError("Bitte einen Namen mit Buchstaben oder Zahlen eingeben, z. B. „Gold“.");
        if (id is "aus" or "off") throw new UserError("Dieser Name ist reserviert („/skin aus“ = Original-Waffe). Bitte einen anderen wählen.");
        var names = WeaponsOf(cat, model);
        if (names.Count == 0) throw new UserError("Zu diesem Modell gibt es keine GTA-Waffe.");

        var d = LoadDocs(sessionDir);
        var skinModel = $"{model}_{id}";
        var component = $"COMPONENT_{names[0]["WEAPON_".Length..]}_SKIN_{id.ToUpperInvariant()}";
        var stream = Path.Combine(sessionDir, "stream");
        if (SkinNames(d).Contains(component) || File.Exists(Path.Combine(stream, skinModel + ".ydr")))
            throw new UserError($"Den Skin „{label}“ gibt es für diese Waffe schon.");
        var gtaFiles = Props.Load(propsCache)?.Files;
        if (gtaFiles != null && (gtaFiles.ContainsKey(skinModel + ".ydr") || gtaFiles.ContainsKey(skinModel + ".ytd")))
            throw new UserError($"GTA hat schon eigene Dateien namens {skinModel}. Bitte einen anderen Namen wählen, z. B. „Mein {label}“.");

        // ---- Waffen-Einträge ergänzen (erst alles im Speicher, damit bei Fehlern nichts Halbes liegen bleibt)
        var items = new List<XElement>();
        foreach (var n in names)
        {
            var it = d.WeaponItems.FirstOrDefault(x => Same(Weapons.Val(x, "Name"), n));
            if (it == null)
            {
                // Hat das Paket selbst geänderte Werte für diese Waffe, bleiben sie erhalten
                it = new XElement(Weapons.FindWeaponInfo(sessionDir, n) ?? XElement.Parse(cat.Infos[n].Xml));
                d.WeaponList.Add(it);
                it = d.WeaponItems.First(x => Same(Weapons.Val(x, "Name"), n));
            }
            if (NoSkins(it)) throw new UserError("Für Wurfwaffen und Geräte unterstützt GTA keine Zusatz-Skins.");
            AddComponent(it, component);
            items.Add(it);
        }

        // ---- Modelle + Texturen kopieren
        Program.Progress("Waffe wird kopiert …", 10);
        var newFiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        CopyModel(gtaPath, propsCache, cat, model, skinModel, cacheDir, newFiles, true);
        d.ArchetypeList.Add(Archetype(skinModel, 500));

        var extra = new XElement("ExtraComponents");
        if (withMagazines)
        {
            var done = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (comp, mag) in Magazines(cat, items))
            {
                var magModel = mag.ToLowerInvariant();
                if (!done.TryGetValue(magModel, out var nm))
                {
                    Program.Progress($"Magazin {magModel} wird kopiert …", 60);
                    nm = $"{magModel}_{id}";
                    // schon von einem anderen Skin mit demselben Namen angelegt (gemeinsames Magazin) → mitbenutzen
                    if (!File.Exists(Path.Combine(stream, nm + ".ydr")))
                    {
                        try { CopyModel(gtaPath, propsCache, cat, magModel, nm, cacheDir, newFiles, false); d.ArchetypeList.Add(Archetype(nm, 50)); }
                        catch (UserError ex) { warnings.Add($"Magazin {magModel} bleibt im Original: {ex.Message}"); nm = null; }
                    }
                    done[magModel] = nm;
                }
                if (nm != null) extra.Add(new XElement("Item", new XElement("ComponentName", comp), new XElement("ComponentModel", nm)));
            }
        }

        var key = "WCT_GT_" + JenkHash.GenHash(component.ToLowerInvariant()).ToString("X8");
        XElement V(string n, string v) => new(n, new XAttribute("value", v));
        XElement Null(string n) => new(n, new XAttribute("type", "NULL"));
        d.ComponentList.Add(new XElement("Item", new XAttribute("type", VariantType),
            new XElement("Name", component), new XElement("Model", skinModel), new XElement("LocName", key), new XElement("LocDesc", "WCD_INVALID"),
            new XElement("AttachBone"), Null("AccuracyModifier"), Null("DamageModifier"), V("bShownOnWheel", "false"), V("CreateObject", "false"),
            V("HudDamage", "0"), V("HudSpeed", "0"), V("HudCapacity", "0"), V("HudAccuracy", "0"), V("HudRange", "0"), V("TintIndexOverride", "0"), extra));

        // ---- Schreiben
        Directory.CreateDirectory(stream);
        var index = Session.LoadIndex(sessionDir);
        foreach (var (name, bytes) in newFiles)
        {
            File.WriteAllBytes(Path.Combine(stream, name), bytes);
            index.RemoveAll(e => Same(e.File, "stream/" + name));
            index.Add(new Session.IndexEntry { File = "stream/" + name, Origin = "gta-skin/" + name, Source = "gta" });
        }
        Session.SaveIndex(sessionDir, index);
        SaveDocs(sessionDir, d, backupDir);
        VehicleConvert.SetLabel(sessionDir, key, label);
        Program.Progress("Fertig.", 100);
        return new { component, model = skinModel, weapons = names, files = newFiles.Count, warnings };
    }

    static XElement Archetype(string model, int lod) => new("Item", new XElement("modelName", model), new XElement("txdName", model),
        new XElement("ptfxAssetName", "null"), new XElement("lodDist", new XAttribute("value", lod)));

    static void CopyModel(string gtaPath, string propsCache, Weapons.GtaCatalog cat, string model, string newName, string cacheDir, Dictionary<string, byte[]> output, bool needsRoot)
    {
        var files = Weapons.GtaFiles(gtaPath, propsCache, model, Path.Combine(cacheDir, Session.SafeName(model)), cat);
        if (files.Ydr == null) throw new UserError($"Das Modell {model}.ydr wurde in der GTA-Installation nicht gefunden.");
        if (files.Ytd == null && files.YtdHi == null) throw new UserError($"Zu {model} wurde keine Texturdatei gefunden.");
        var tints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // Farbtextur → Tönungs-Palette
        foreach (var (src, target) in new[] { (files.Ydr, newName), (files.Hi, newName + "_hi") })
        {
            if (src == null) continue;
            var y = new YdrFile();
            y.Load(File.ReadAllBytes(src));
            if (y.Drawable == null) throw new UserError($"{Path.GetFileName(src)} konnte nicht gelesen werden.");
            if (needsRoot && src == files.Ydr && !(y.Drawable.Skeleton?.Bones?.Items?.Any(b => Same(b?.Name, "gun_root")) ?? false))
                throw new UserError("Dieses Waffenmodell hat keinen Befestigungspunkt „gun_root“ – ein Zusatz-Skin ist hier nicht möglich.");
            foreach (var sh in y.Drawable.ShaderGroup?.Shaders?.data_items ?? Array.Empty<ShaderFX>())
                if (WeaponTint.Names(sh) is { diff: { } dn, pal: { } pn }) tints[dn] = pn;
            y.Drawable.Name = target + ".#dr";
            output[target + ".ydr"] = y.Save();
        }
        var main = Textures.Open(files.Ytd ?? files.YtdHi);
        var pals = Textures.TexList(main);   // die Palette liegt nur in der normalen Texturdatei
        output[newName + ".ytd"] = BakeTints(main, pals, tints);
        if (files.YtdHi != null) output[newName + "+hi.ytd"] = BakeTints(Textures.Open(files.YtdHi), pals, tints);
    }

    /// <summary>
    /// Standard-Tönung fest in die Farbtexturen einrechnen (wie bei Rockstars Skins): Die Textur sieht dann so aus wie die Waffe im Spiel
    /// und lässt sich normal bearbeiten. Waffen-Tönungen (Tints) färben den Skin dadurch nicht um.
    /// </summary>
    static byte[] BakeTints(Textures.Container c, List<Texture> palettes, Dictionary<string, string> tints)
    {
        var list = Textures.TexList(c);
        bool changed = false;
        var tmp = Textures.TempDir();
        try
        {
            foreach (var (diff, pal) in tints)
            {
                var t = list.FirstOrDefault(x => Same(x.Name, diff));
                var p = palettes.FirstOrDefault(x => Same(x.Name, pal));
                if (t == null || p == null) continue;
                var px = Textures.FullPixels(t, tmp);
                if (!WeaponTint.Bake(px, p)) continue;
                var png = Path.Combine(tmp, Guid.NewGuid().ToString("N")[..8] + ".png");
                File.WriteAllBytes(png, Png.EncodeBgra(px, t.Width, t.Height));
                list[list.IndexOf(t)] = Textures.BuildTexture(png, t.Name, TextureFormat.D3DFMT_DXT1, keepFormatFromDds: false);
                changed = true;
            }
        }
        finally { Textures.TryDelete(tmp); }
        if (!changed) return File.ReadAllBytes(c.File);
        c.Dict.BuildFromTextureList(list);
        return c.Save();
    }

    // ------------------------------------------------------------------ Umbenennen / Löschen

    public static object SetLabel(string sessionDir, string component, string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) throw new UserError("Bitte einen Namen eingeben.");
        if (text.Length > 40) throw new UserError("Der Name ist zu lang (max. 40 Zeichen).");
        VehicleConvert.SetLabel(sessionDir, Weapons.Val(FindSkin(LoadDocs(sessionDir), component), "LocName"), text);
        return new { text };
    }

    static XElement FindSkin(Docs d, string component) =>
        d.SkinItems.FirstOrDefault(x => Same(Weapons.Val(x, "Name"), component)) ?? throw new UserError("Der Skin wurde nicht gefunden.");

    /// <summary>Alle Modelle eines Skins: Waffe zuerst, danach die Magazine.</summary>
    static List<string> ModelsOf(XElement skin) =>
        new[] { Weapons.Val(skin, "Model") }
            .Concat((skin.Element("ExtraComponents")?.Elements("Item") ?? Enumerable.Empty<XElement>()).Select(x => Weapons.Val(x, "ComponentModel")))
            .Where(m => m != null).Select(m => m.ToLowerInvariant()).Distinct().ToList();

    public static object Delete(string sessionDir, string component, string backupDir)
    {
        var d = LoadDocs(sessionDir);
        var skin = FindSkin(d, component);
        var models = ModelsOf(skin);
        skin.Remove();
        var keep = d.SkinItems.SelectMany(ModelsOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        models.RemoveAll(keep.Contains);
        var own = SkinNames(d);
        foreach (var w in d.WeaponItems.ToList())
        {
            foreach (var c in (w.Element("AttachPoints")?.Descendants("Item") ?? Enumerable.Empty<XElement>()).Where(c => Same(Weapons.Val(c, "Name"), component)).ToList())
            {
                var point = c.Parent!.Parent!;
                c.Remove();
                if (CompCount(point) == 0) point.Remove();
            }
            // Waffe ohne eigenen Skin → Original gar nicht mehr anfassen
            if (!ComponentNames(w).Any(own.Contains)) w.Remove();
        }
        foreach (var a in d.ArchetypeList.Elements("Item").Where(a => models.Contains(Weapons.Val(a, "modelName") ?? "", StringComparer.OrdinalIgnoreCase)).ToList()) a.Remove();
        var index = Session.LoadIndex(sessionDir);
        int n = 0;
        foreach (var f in models.SelectMany(m => new[] { m + ".ydr", m + "_hi.ydr", m + ".ytd", m + "+hi.ytd" }))
        {
            var full = Path.Combine(sessionDir, "stream", f);
            index.RemoveAll(e => Same(e.File, "stream/" + f));
            if (!File.Exists(full)) continue;
            Session.Backup(full, backupDir);
            File.Delete(full);
            n++;
        }
        Session.SaveIndex(sessionDir, index);
        SaveDocs(sessionDir, d, backupDir);
        return new { deleted = n };
    }

    // ------------------------------------------------------------------ Liste (Analyse, Export)

    public class Skin
    {
        public string Component { get; set; }
        public string LabelKey { get; set; }
        public string Label { get; set; }
        public string Command { get; set; }          // /skin <command>
        public string Model { get; set; }
        public List<string> Magazines { get; set; } = new();
        public List<string> Weapons { get; set; } = new();
    }

    public static List<Skin> List(string sessionDir, Func<string, string> labelText)
    {
        var res = new List<Skin>();
        if (Find(sessionDir, ComponentsFile).Count == 0) return res;
        var d = LoadDocs(sessionDir);
        foreach (var it in d.SkinItems)
        {
            var name = Weapons.Val(it, "Name");
            var models = ModelsOf(it);
            if (name == null || models.Count == 0) continue;
            var key = Weapons.Val(it, "LocName");
            var i = name.LastIndexOf("_SKIN_", StringComparison.OrdinalIgnoreCase);
            var cmd = (i >= 0 ? name[(i + 6)..] : name.Replace("COMPONENT_", "")).ToLowerInvariant();
            res.Add(new Skin
            {
                Component = name, LabelKey = key, Label = labelText(key) ?? cmd, Command = cmd,
                Model = models[0], Magazines = models.Skip(1).ToList(),
                Weapons = d.WeaponItems.Where(w => ComponentNames(w).Contains(name, StringComparer.OrdinalIgnoreCase)).Select(w => Weapons.Val(w, "Name")).ToList(),
            });
        }
        return res;
    }

    static string Lua(string s) => (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", " ").Replace("\n", " ");

    /// <summary>client/gtatool_skins.lua: Anzeigenamen, Skin-Liste, Exports und (auf Wunsch) der Befehl /skin.</summary>
    public static string BuildLua(List<Skin> skins, bool command)
    {
        var sb = new StringBuilder();
        void Line(string s = "") => sb.Append(s).Append('\n');
        Line("-- Automatisch erzeugt vom GTA Tool (wird bei jedem Export neu geschrieben)");
        Line("-- Zusatz-Skins für Original-Waffen. Aus eigenen Scripts (Client):");
        Line("--   exports['<resource>']:setSkin('WEAPON_PISTOL', 'gold')   Skin anlegen, nil = Original");
        Line("--   exports['<resource>']:getSkins('WEAPON_PISTOL')          Liste der Skins");
        Line();
        Line($"local COMMAND = {(command ? "true" : "false")}   -- Befehl /skin für alle Spieler");
        Line();
        Line("local SKINS = {");
        foreach (var s in skins)
            foreach (var w in s.Weapons)
                Line($"    {{ weapon = '{Lua(w)}', name = '{Lua(s.Command)}', label = '{Lua(s.Label)}', component = '{Lua(s.Component)}' }},");
        Line("}");
        Line();
        foreach (var s in skins.Where(s => !string.IsNullOrEmpty(s.LabelKey))) Line($"AddTextEntry('{Lua(s.LabelKey)}', '{Lua(s.Label)}')");
        Line();
        sb.Append(LuaBody.Replace("\r\n", "\n")).Append('\n');
        return sb.ToString();
    }

    const string LuaBody = """
-- Hashes kommen je nach Quelle mit oder ohne Vorzeichen an
local function u32(hash) return hash & 0xFFFFFFFF end

local function toHash(weapon)
    return type(weapon) == 'string' and joaat(weapon:upper()) or weapon
end

local function skinsFor(weapon)
    local list = {}
    for _, s in ipairs(SKINS) do
        if u32(joaat(s.weapon)) == u32(weapon) then list[#list + 1] = s end
    end
    return list
end

local function loadSkinModel(component)
    local model = GetWeaponComponentTypeModel(component)
    if not model or model == 0 then return nil end
    RequestModel(model)
    local untilTime = GetGameTimer() + 5000
    while not HasModelLoaded(model) and GetGameTimer() < untilTime do Wait(0) end
    return model
end

-- Skin anlegen (name) oder entfernen (nil)
local function applySkin(weapon, name)
    weapon = toHash(weapon)
    local ped = PlayerPedId()
    if not HasPedGotWeapon(ped, weapon, false) then return false end
    local list = skinsFor(weapon)
    local target
    for _, s in ipairs(list) do
        if s.name == name then target = s end
    end
    if name and not target then return false end
    for _, s in ipairs(list) do
        local c = joaat(s.component)
        if s ~= target and HasPedGotWeaponComponent(ped, weapon, c) then RemoveWeaponComponentFromPed(ped, weapon, c) end
    end
    if target then
        local c = joaat(target.component)
        if not HasPedGotWeaponComponent(ped, weapon, c) then
            local model = loadSkinModel(c)
            GiveWeaponComponentToPed(ped, weapon, c)
            if model then SetModelAsNoLongerNeeded(model) end
        end
    end
    return true
end

exports('setSkin', function(weapon, name) return applySkin(weapon, name and tostring(name):lower() or nil) end)
exports('getSkins', function(weapon) return skinsFor(toHash(weapon)) end)

if COMMAND then
    local function key(weapon) return 'skin_' .. u32(weapon) end

    local function say(text)
        TriggerEvent('chat:addMessage', { args = { 'Waffen-Skin', text } })
        print(text)
    end

    -- /skin          zeigt die Skins der Waffe in der Hand
    -- /skin <name>   legt den Skin an
    -- /skin aus      wieder die Original-Waffe
    RegisterCommand('skin', function(_, args)
        local weapon = GetSelectedPedWeapon(PlayerPedId())
        local list = skinsFor(weapon)
        if #list == 0 then say('Für diese Waffe gibt es keine Zusatz-Skins.') return end
        local name = args[1] and args[1]:lower()
        if not name then
            local names = {}
            for _, s in ipairs(list) do names[#names + 1] = ('%s (%s)'):format(s.name, s.label) end
            say('Skins: ' .. table.concat(names, ', ') .. ' – /skin <name> oder /skin aus')
        elseif name == 'aus' or name == 'off' then
            SetResourceKvp(key(weapon), '')
            applySkin(weapon, nil)
        elseif applySkin(weapon, name) then
            SetResourceKvp(key(weapon), name)
        else
            say(('Der Skin „%s“ wurde nicht gefunden.'):format(name))
        end
    end, false)

    -- Gewählten Skin merken: Inventare nehmen die Waffe weg und geben sie ohne Skin zurück
    CreateThread(function()
        while true do
            Wait(500)
            local weapon = GetSelectedPedWeapon(PlayerPedId())
            if #skinsFor(weapon) > 0 then
                local saved = GetResourceKvpString(key(weapon))
                if saved and saved ~= '' then applySkin(weapon, saved) end
            end
        end
    end)
end
""";
}
