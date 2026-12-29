using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Tuning-Menü eines Fahrzeugs: Einträge (visibleMods der carcols.meta) zeigen, umbenennen, sortieren, entfernen
/// und eigene Teile einbauen. Die Reihenfolge im Spiel ist die Reihenfolge der Einträge derselben Art in der Datei.
/// </summary>
public static class Tuning
{
    // Arten, die man auswählen kann (Reihenfolge wie im Menü), mit Kurzname für neue Dateien und üblicher Aufhängung
    static readonly (string type, string shortName, string[] bones)[] Kinds =
    {
        ("VMT_SPOILER", "spoiler", new[] { "boot" }), ("VMT_BUMPER_F", "bumf", new[] { "bumper_f" }), ("VMT_BUMPER_R", "bumr", new[] { "bumper_r" }),
        ("VMT_SKIRT", "skirt", Array.Empty<string>()), ("VMT_EXHAUST", "exh", Array.Empty<string>()), ("VMT_GRILL", "grill", Array.Empty<string>()),
        ("VMT_BONNET", "bonnet", new[] { "bonnet" }), ("VMT_WING_L", "wingl", Array.Empty<string>()), ("VMT_WING_R", "wingr", Array.Empty<string>()),
        ("VMT_ROOF", "roof", Array.Empty<string>()), ("VMT_CHASSIS", "cage", Array.Empty<string>()), ("VMT_TRUNK", "trunk", new[] { "boot" }),
        ("VMT_PLTHOLDER", "plate", Array.Empty<string>()), ("VMT_INTERIOR1", "int", Array.Empty<string>()), ("VMT_SEATS", "seats", Array.Empty<string>()), ("VMT_STEERING", "steer", new[] { "steeringwheel" }),
    };
    static string Text(string type) => type != null && Session.ModTypeCategory.TryGetValue(type, out var t) ? t : type ?? "Unbekannt";

    static string Val(XElement e, string n) => VehicleConvert.GetVal(e, n);

    class Kit { public string File, Name; public XDocument Doc; public XElement El; public List<XElement> Mods => El.Element("visibleMods")?.Elements("Item").ToList() ?? new(); }

    static List<string> KitNames(string sessionDir, string model, out XElement vari, out string file, out XDocument doc)
    {
        vari = Livery.VehicleItem(Livery.Docs(sessionDir, "CVehicleModelInfoVariation"), "variationData", model, out file, out doc);
        return vari?.Element("kits")?.Elements("Item").Select(k => k.Value.Trim()).Where(k => k.Length > 0).ToList() ?? new();
    }

    static Kit Find(string sessionDir, string model)
    {
        var names = KitNames(sessionDir, model, out _, out _, out _);
        foreach (var (f, d) in Livery.Docs(sessionDir, "CVehicleModelInfoVarGlobal"))
            foreach (var k in d.Root.Element("Kits")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                if (Val(k, "kitName") is { } n && names.Contains(n, StringComparer.OrdinalIgnoreCase)) return new Kit { File = f, Doc = d, El = k, Name = n };
        return null;
    }

    static XElement Entry(Kit kit, int index, string name)
    {
        var m = kit?.Mods;
        if (m == null || index < 0 || index >= m.Count || !string.Equals(Val(m[index], "modelName"), name, StringComparison.OrdinalIgnoreCase))
            throw new UserError("Der Eintrag hat sich inzwischen geändert. Bitte noch einmal versuchen.");
        return m[index];
    }

    public static object List(string sessionDir, string model)
    {
        model = model.ToLowerInvariant();
        var kit = Find(sessionDir, model); var labels = VehicleConvert.ScriptLabels(sessionDir); foreach (var (k, v) in VehicleConvert.LoadLabels(sessionDir)) labels[k] = v; var stream = Path.Combine(sessionDir, "stream");
        List<object> bones = new();
        var car = Path.Combine(stream, model + ".yft");
        if (File.Exists(car) && !Session.IsEncrypted(sessionDir, $"stream/{model}.yft"))
        {
            var y = new YftFile(); y.Load(File.ReadAllBytes(car));
            var sk = y.Fragment?.Drawable?.Skeleton; var items = sk?.Bones?.Items ?? Array.Empty<Bone>(); var abs = Pose(items);
            for (int i = 0; i < items.Length; i++) bones.Add(new { name = items[i].Name, pos = new[] { abs[i].TranslationVector.X, abs[i].TranslationVector.Y, abs[i].TranslationVector.Z } });
        }
        var shared = kit == null ? new List<string>() : Livery.Docs(sessionDir, "CVehicleModelInfoVariation").SelectMany(d => d.doc.Root.Element("variationData")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            .Where(v => v.Element("kits")?.Elements("Item").Any(k => k.Value.Trim().Equals(kit.Name, StringComparison.OrdinalIgnoreCase)) == true).Select(v => Val(v, "modelName")?.ToLowerInvariant()).Where(m => m != null && m != model).Distinct().ToList();
        var groups = new List<(string type, List<object> items)>();
        int at = 0;
        foreach (var it in kit?.Mods ?? new())
        {
            var type = Val(it, "type"); var name = Val(it, "modelName")?.ToLowerInvariant() ?? ""; var key = Val(it, "modShopLabel");
            var g = groups.FirstOrDefault(x => x.type == type); if (g.items == null) groups.Add(g = (type, new()));
            var file = File.Exists(Path.Combine(stream, name + ".yft")) ? $"stream/{name}.yft" : null;
            g.items.Add(new
            {
                index = at++, name, key, label = key != null && labels.TryGetValue(key, out var t) ? t : null, bone = Val(it, "bone"), type, file,
                hiFile = File.Exists(Path.Combine(stream, name + "_hi.yft")) ? $"stream/{name}_hi.yft" : null, ytd = File.Exists(Path.Combine(stream, name + ".ytd")) ? $"stream/{name}.ytd" : null,
                off = Items(it, "turnOffBones"), linked = Items(it, "linkedModels"),
            });
        }
        return new
        {
            kit = kit?.Name, shared, modelInfo = new { bones }, groups = groups.Select(g => new { g.type, label = Text(g.type), g.items }).ToList(),
            kinds = Kinds.Select(k => new { k.type, label = Text(k.type), k.bones }).ToList(),
            upgrades = kit?.El.Element("statMods")?.Elements("Item").Select(i => Val(i, "type")).Where(t => t != "VMT_HORN").Distinct().Count() ?? 0,
        };
    }

    static List<string> Items(XElement it, string list) => it.Element(list)?.Elements("Item").Select(x => x.Value.Trim()).Where(x => x.Length > 0).ToList() ?? new();

    static Matrix[] Pose(Bone[] b)
    {
        var res = new Matrix[b.Length];
        for (int i = 0; i < b.Length; i++)
        {
            res[i] = Matrix.Scaling(b[i].Scale) * Matrix.RotationQuaternion(b[i].Rotation) * Matrix.Translation(b[i].Translation);
            if (b[i].ParentIndex >= 0 && b[i].ParentIndex < i) res[i] *= res[b[i].ParentIndex];
        }
        return res;
    }

    static void Write(Kit kit, string backupDir) { Session.Backup(kit.File, backupDir); VehicleConvert.SaveXml(kit.Doc, kit.File); }

    static void SetList(XElement it, string name, IEnumerable<string> values, string after)
    {
        var e = it.Element(name);
        if (e == null) { e = new XElement(name); if (it.Element(after) is { } a) a.AddAfterSelf(e); else it.Add(e); }
        e.ReplaceNodes(values.Select(v => new XElement("Item", v)));
    }

    /// <summary>Name, Art, Aufhängung und ausgeblendete Originalteile ändern. null = so lassen.</summary>
    public static object Set(string sessionDir, string model, int index, string name, string label, string type, List<string> off, string backupDir)
    {
        var kit = Find(sessionDir, model); var it = Entry(kit, index, name);
        if (label != null)
        {
            label = label.Trim();
            if (label.Length is 0 or > 60) throw new UserError("Der Name muss 1 bis 60 Zeichen lang sein.");
            // Immer ein eigener Schlüssel: GTAs Texte (MNU_…) benutzen auch andere Autos
            var key = "GT_" + Regex.Replace(name.ToUpperInvariant(), "[^A-Z0-9_]", "_");
            VehicleConvert.SetVal(it, "modShopLabel", key, "modelName");
            VehicleConvert.SetLabel(sessionDir, key, label);
        }
        if (type != null)
        {
            if (!Kinds.Any(k => k.type == type) && type != Val(it, "type")) throw new UserError("Diese Art gibt es nicht.");
            VehicleConvert.SetVal(it, "type", type);
        }
        if (off != null) SetList(it, "turnOffBones", off, "linkedModels");
        Write(kit, backupDir);
        return new { ok = true };
    }

    /// <summary>Im Menü nach oben oder unten: Platz mit dem nächsten Eintrag derselben Art tauschen.</summary>
    public static object Move(string sessionDir, string model, int index, string name, int dir, string backupDir)
    {
        var kit = Find(sessionDir, model); var it = Entry(kit, index, name); var type = Val(it, "type"); var mods = kit.Mods;
        int j = index + Math.Sign(dir);
        while (j >= 0 && j < mods.Count && Val(mods[j], "type") != type) j += Math.Sign(dir);
        if (j < 0 || j >= mods.Count) return new { index };
        var other = mods[j]; var a = new XElement(it); var b = new XElement(other);
        it.ReplaceWith(b); other.ReplaceWith(a);
        Write(kit, backupDir);
        return new { index = j };
    }

    public static object Remove(string sessionDir, string model, int index, string name, string backupDir)
    {
        var kit = Find(sessionDir, model); var it = Entry(kit, index, name);
        var linked = Items(it, "linkedModels").Select(x => x.ToLowerInvariant()).ToList();
        it.Remove();
        // Verknüpfte Modelle, die sonst niemand benutzt, gehen mit
        var still = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var links = kit.El.Element("linkMods")?.Elements("Item").ToList() ?? new();
        foreach (var m in kit.Mods) { still.Add(Val(m, "modelName") ?? ""); foreach (var l in Items(m, "linkedModels")) still.Add(l); }
        foreach (var l in links.Where(l => linked.Contains((Val(l, "modelName") ?? "").ToLowerInvariant()) && !still.Contains(Val(l, "modelName")))) l.Remove();
        var inUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (f, d) in Livery.Docs(sessionDir, "CVehicleModelInfoVarGlobal"))
            foreach (var n in (f == kit.File ? kit.Doc : d).Descendants("modelName").Concat((f == kit.File ? kit.Doc : d).Descendants("linkedModels").Elements("Item"))) inUse.Add(n.Value.Trim());
        Write(kit, backupDir);
        var gone = new List<string>();
        foreach (var n in linked.Prepend(name.ToLowerInvariant()).Where(n => !inUse.Contains(n)))
            foreach (var x in new[] { ".yft", "_hi.yft", ".ytd" })
            {
                var f = Path.Combine(sessionDir, "stream", n + x);
                if (!File.Exists(f)) continue;
                Session.Backup(f, backupDir); File.Delete(f); gone.Add(n + x);
            }
        return new { removed = gone };
    }

    // ------------------------------------------------------------------ Eigene Teile

    public class NewPart
    {
        public string File { get; set; }
        public List<string> Ytds { get; set; }
        public float[] Pos { get; set; }
        public float[] Rot { get; set; }
        public string Type { get; set; }
        public string Label { get; set; }
        public string Bone { get; set; }
        public List<string> Off { get; set; }
    }

    public static object Add(string sessionDir, string model, List<NewPart> parts, string gtaPath, string cacheFile, string backupDir)
    {
        model = model.ToLowerInvariant();
        if (parts == null || parts.Count == 0) throw new UserError("Keine Teile angegeben.");
        var stream = Path.Combine(sessionDir, "stream"); var car = Path.Combine(stream, model + ".yft");
        if (!File.Exists(car)) throw new UserError($"{model}.yft wurde nicht gefunden.");
        if (Session.IsEncrypted(sessionDir, $"stream/{model}.yft")) throw new UserError($"{model}.yft ist verschlüsselt (Escrow) und kann nicht getunt werden.");
        var y = new YftFile(); y.Load(File.ReadAllBytes(car));
        var bones = y.Fragment?.Drawable?.Skeleton?.Bones?.Items ?? throw new UserError("Das Auto hat kein Skelett, an dem Teile hängen könnten."); var pose = Pose(bones);
        var work = Path.Combine(sessionDir, "bearbeiten", "tuning"); var made = new List<(string name, byte[] bytes, XElement item, string label)>(); var warnings = new List<string>();
        try
        {
            int n = 0;
            foreach (var p in parts)
            {
                Program.Progress($"Teil {++n} von {parts.Count} wird gebaut …");
                var kind = Kinds.FirstOrDefault(k => k.type == p.Type); if (kind.type == null) throw new UserError("Bitte für jedes Teil eine Art wählen.");
                var label = (p.Label ?? "").Trim(); if (label.Length is 0 or > 60) throw new UserError("Bitte jedem Teil einen Namen geben (höchstens 60 Zeichen).");
                int num = 1; string name; do name = $"{model}_{kind.shortName}_{num++}"; while (File.Exists(Path.Combine(stream, name + ".yft")) || made.Any(m => m.name == name));
                int b = Array.FindIndex(bones, x => x.Name.Equals(p.Bone ?? "", StringComparison.OrdinalIgnoreCase));
                if (b < 0) b = Array.FindIndex(bones, x => x.Name.Equals("chassis", StringComparison.OrdinalIgnoreCase)); if (b < 0) b = 0;
                var bytes = VehicleEdit.TuningPart(p.File, p.Ytds ?? new(), p.Pos, p.Rot, Matrix.Invert(pose[b]), name, Path.Combine(work, n.ToString()), warnings);
                made.Add((name, bytes, NewItem(name, p.Type, bones[b].Name, p.Off ?? new()), label));
            }
            var kit = Find(sessionDir, model) ?? Create(sessionDir, model, gtaPath, cacheFile, backupDir);
            var vis = kit.El.Element("visibleMods"); if (vis == null) { vis = new XElement("visibleMods"); if (kit.El.Element("kitType") is { } kt) kt.AddAfterSelf(vis); else kit.El.Add(vis); }
            var index = Session.LoadIndex(sessionDir);
            foreach (var (name, bytes, item, label) in made)
            {
                File.WriteAllBytes(Path.Combine(stream, name + ".yft"), bytes);
                var last = vis.Elements("Item").LastOrDefault(i => Val(i, "type") == Val(item, "type"));
                if (last != null) last.AddAfterSelf(item); else vis.Add(item);
                VehicleConvert.SetLabel(sessionDir, Val(item, "modShopLabel"), label);
                index.Add(new Session.IndexEntry { File = $"stream/{name}.yft", Origin = "erzeugt (Tuningteil)", Source = model });
            }
            Session.SaveIndex(sessionDir, index);
            Write(kit, backupDir);
        }
        finally { Textures.TryDelete(work); }
        return new { added = made.Select(m => m.name).ToList(), warnings = warnings.Distinct().ToList() };
    }

    static XElement NewItem(string name, string type, string bone, List<string> off)
    {
        XElement V(string n, object v) => new(n, new XAttribute("value", v));
        return new XElement("Item", new XElement("modelName", name), new XElement("modShopLabel", "GT_" + name.ToUpperInvariant()), new XElement("linkedModels"),
            new XElement("turnOffBones", off.Select(o => new XElement("Item", o))), new XElement("type", type), new XElement("bone", bone), new XElement("collisionBone", bone), new XElement("cameraPos", "VMCP_DEFAULT"),
            V("audioApply", "1"), V("weight", 0), V("turnOffExtra", "false"), V("disableBonnetCamera", "false"), V("allowBonnetSlide", "true"), V("weaponSlot", -1), V("weaponSlotSecondary", -1),
            V("disableProjectileDriveby", "false"), V("disableDriveby", "false"), V("disableDrivebySeat", -1), V("disableDrivebySeatSecondary", -1));
    }

    /// <summary>
    /// Auto ohne eigenes Tuning-Kit: neues anlegen. Motor, Bremsen, Getriebe, Panzerung, Fahrwerk und Hupen kommen aus GTAs Standard-Kit,
    /// sonst gäbe es die mit dem neuen Kit nicht mehr zu kaufen.
    /// </summary>
    static Kit Create(string sessionDir, string model, string gtaPath, string cacheFile, string backupDir)
    {
        var old = KitNames(sessionDir, model, out var vari, out var vFile, out var vDoc);
        if (vari == null) throw new UserError("Für dieses Fahrzeug fehlt der Eintrag in der carvariations.meta. Wandle es zuerst in ein Addon um.");
        int id = GtaVehicles.FreeKit(sessionDir, model, Array.Empty<int>()); var name = $"{id}_{model}_modkit";
        var src = GtaVehicles.KitXml(gtaPath, cacheFile, old.FirstOrDefault() ?? "0_default_modkit") ?? GtaVehicles.KitXml(gtaPath, cacheFile, "0_default_modkit");
        var stats = src?.Element("statMods") is { } s ? new XElement(s) : DefaultStats();
        foreach (var x in stats.DescendantsAndSelf()) x.Attribute("itemType")?.Remove();
        foreach (var i in stats.Descendants("identifier").Where(m => m.Value.StartsWith("hash_", StringComparison.OrdinalIgnoreCase))) i.Value = "";
        var el = new XElement("Item", new XElement("kitName", name), new XElement("id", new XAttribute("value", id)), new XElement("kitType", "MKT_SPORT"),
            new XElement("visibleMods"), new XElement("linkMods"), stats, new XElement("slotNames"), new XElement("liveryNames"), new XElement("livery2Names"));
        var docs = Livery.Docs(sessionDir, "CVehicleModelInfoVarGlobal"); var dir = Path.GetDirectoryName(vFile)!;
        // In die carcols im selben Ordner wie die carvariations, sonst eine neue
        var hit = docs.FirstOrDefault(d => Path.GetDirectoryName(d.file) == dir);
        if (hit.doc == null)
        {
            hit = (Path.Combine(dir, "carcols.meta"), new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement("CVehicleModelInfoVarGlobal", new XElement("Kits"))));
            var index = Session.LoadIndex(sessionDir); var rel = Path.GetRelativePath(sessionDir, hit.file).Replace('\\', '/');
            if (!index.Any(e => e.File.Equals(rel, StringComparison.OrdinalIgnoreCase))) { index.Add(new Session.IndexEntry { File = rel, Origin = "erzeugt (Tuning)", Source = model }); Session.SaveIndex(sessionDir, index); }
        }
        var kits = hit.doc.Root.Element("Kits"); if (kits == null) hit.doc.Root.AddFirst(kits = new XElement("Kits"));
        kits.Add(el);
        // Das Standard-Kit durch das eigene ersetzen
        var list = vari.Element("kits"); if (list == null) vari.Add(list = new XElement("kits"));
        list.ReplaceNodes(new XElement("Item", name));
        Session.Backup(vFile, backupDir); VehicleConvert.SaveXml(vDoc, vFile);
        return new Kit { File = hit.file, Doc = hit.doc, El = el, Name = name };
    }

    static XElement DefaultStats()
    {
        var r = new XElement("statMods");
        void Add(string type, params (int mod, int weight)[] steps) { foreach (var (mod, w) in steps) r.Add(new XElement("Item", new XElement("identifier"), new XElement("modifier", new XAttribute("value", mod)), new XElement("audioApply", new XAttribute("value", "1")), new XElement("weight", new XAttribute("value", w)), new XElement("type", type))); }
        Add("VMT_ENGINE", (50, 20), (100, 20), (150, 20), (200, 20)); Add("VMT_BRAKES", (25, 5), (50, 5), (100, 5)); Add("VMT_GEARBOX", (25, 5), (50, 5), (100, 5));
        Add("VMT_ARMOUR", (20, 0), (40, 10), (60, 20), (80, 30), (100, 40)); Add("VMT_SUSPENSION", (5, 0), (10, 0), (15, 0), (20, 0));
        return r;
    }
}
