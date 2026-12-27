using System.Text.RegularExpressions;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Einsatzfahrzeuge: Blaulicht (Sirenen) und Extras eines Fahrzeugs.
///  - Blaulicht-Punkte sind Bones „siren1“ … „siren20“ im Modell (dazu optional „siren_glass1“ … als leuchtendes Glas).
///  - Die Lichter selbst (Farbe, Blinkmuster) stehen in carcols.meta unter &lt;Sirens&gt;, verknüpft über
///    &lt;sirenSettings value="ID"/&gt; in carvariations.meta.
///  - Einsatzfahrzeug-Verhalten (Sirene, Polizei-KI) über vehicles.meta: vehicleClass VC_EMERGENCY + Flags.
///  - Extras sind Bones „extra_1“ … „extra_14“ mit eigenen Teilen (Fragment-Kinder) – im Spiel an-/abschaltbar.
/// </summary>
public static partial class Emergency
{
    static readonly Regex SirenRx = new(@"^siren(\d+)$", RegexOptions.IgnoreCase);
    static readonly Regex GlassRx = new(@"^siren_glass(\d+)$", RegexOptions.IgnoreCase);
    static readonly Regex ExtraRx = new(@"^extra_(\d+|ten)$", RegexOptions.IgnoreCase);   // Extra 10 heißt bei GTA „extra_ten“
    static int ExtraNo(string name) { var g = ExtraRx.Match(name).Groups[1].Value; return g.Equals("ten", StringComparison.OrdinalIgnoreCase) ? 10 : int.Parse(g); }

    public class BoneInfo { public int Index; public string Name; public ushort Tag; public int Parent; public Vector3 Pos; }

    public static List<BoneInfo> Bones(YftFile yft)
    {
        var sk = yft.Fragment?.Drawable?.Skeleton;
        var bones = sk?.Bones?.Items ?? Array.Empty<Bone>();
        var abs = new Matrix[bones.Length];
        var list = new List<BoneInfo>();
        for (int i = 0; i < bones.Length; i++)
        {
            var b = bones[i];
            var q = b.Rotation; q.Normalize();
            var m = Matrix.Scaling(b.Scale) * Matrix.RotationQuaternion(q) * Matrix.Translation(b.Translation);
            abs[i] = b.ParentIndex >= 0 && b.ParentIndex < i ? m * abs[b.ParentIndex] : m;
            list.Add(new BoneInfo { Index = i, Name = b.Name, Tag = b.Tag, Parent = b.ParentIndex, Pos = abs[i].TranslationVector });
        }
        return list;
    }

    static YftFile LoadYft(string file)
    {
        var y = new YftFile();
        y.Load(File.ReadAllBytes(file));
        return y;
    }

    /// <summary>Was hat das Modell: Blaulicht-Punkte, leuchtende Gläser, Extras (mit/ohne eigenes Teil).</summary>
    public static object ModelInfo(string yftFile)
    {
        var yft = LoadYft(yftFile);
        var bones = Bones(yft);
        var children = yft.Fragment?.PhysicsLODGroup?.PhysicsLOD1?.Children?.data_items ?? Array.Empty<FragPhysTypeChild>();
        int ModelsAt(ushort tag) => children.Where(c => c.BoneTag == tag).Sum(c => c.Drawable1?.AllModels?.Length ?? 0);
        int MainModelsAt(int boneIndex) => (yft.Fragment?.Drawable?.DrawableModels?.High ?? Array.Empty<DrawableModel>())
            .Count(m => (int)((m.SkeletonBinding >> 24) & 0xFF) == boneIndex && ((m.SkeletonBinding >> 8) & 0xFF) == 0);
        float[] P(Vector3 v) => new[] { (float)Math.Round(v.X, 3), (float)Math.Round(v.Y, 3), (float)Math.Round(v.Z, 3) };

        var sirens = bones.Where(b => SirenRx.IsMatch(b.Name ?? "")).OrderBy(b => int.Parse(SirenRx.Match(b.Name).Groups[1].Value))
            .Select(b => new { name = b.Name, number = int.Parse(SirenRx.Match(b.Name).Groups[1].Value), tag = b.Tag, pos = P(b.Pos) }).ToList();
        var glass = bones.Where(b => GlassRx.IsMatch(b.Name ?? "")).Select(b => new { name = b.Name, tag = b.Tag, models = ModelsAt(b.Tag) + MainModelsAt(b.Index) }).ToList();
        var extras = bones.Where(b => ExtraRx.IsMatch(b.Name ?? "")).OrderBy(b => ExtraNo(b.Name))
            .Select(b => new { name = b.Name, number = ExtraNo(b.Name), tag = b.Tag, pos = P(b.Pos), switchable = children.Any(c => c.BoneTag == b.Tag) }).ToList();
        return new
        {
            sirens, glass, extras,
            box = new[] { P(yft.Fragment.Drawable.BoundingBoxMin), P(yft.Fragment.Drawable.BoundingBoxMax) },
            bones = bones.Select(b => new { b.Index, b.Name, b.Tag, b.Parent, pos = P(b.Pos) }).ToList(),
        };
    }

    // ================================================================== Metas (vehicles / carvariations / carcols)

    public class Settings
    {
        public string Kind { get; set; } = "keep";          // keep | civil | police | sheriff | ambulance | fire | utility
        public bool? Lights { get; set; }                   // null = Blaulicht nicht anfassen
        public SirenPattern Siren { get; set; }             // null = Blinkmuster nicht anfassen
        public string SirenSound { get; set; } = "keep";    // keep | POLICE | POLICE3 | SHERIFF | FBI | AMBULANCE | FIRETRUK
        public int SirenId { get; set; }                    // 0 = automatisch
        public string ExtrasMode { get; set; } = "keep";    // keep | random | all | fixed
        public List<int> ExtrasOn { get; set; } = new();
    }

    const string TagPrefix = "gtatool";
    static readonly string[] ManagedFlags = { "FLAG_LAW_ENFORCEMENT", "FLAG_EMERGENCY_SERVICE", "FLAG_REPORT_CRIME_IF_STANDING_ON" };

    class Hit { public string File; public System.Xml.Linq.XDocument Doc; public System.Xml.Linq.XElement Item; }

    static IEnumerable<string> MetaFiles(string sessionDir)
    {
        var d = Path.Combine(sessionDir, "data");
        if (!Directory.Exists(d)) return Enumerable.Empty<string>();
        return Directory.GetFiles(d, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f);
    }

    static List<(string file, System.Xml.Linq.XDocument doc)> Docs(string sessionDir, string root)
    {
        var list = new List<(string, System.Xml.Linq.XDocument)>();
        foreach (var f in MetaFiles(sessionDir))
        {
            try
            {
                var doc = MetaData.LoadXml(f);
                if (doc.Root?.Name.LocalName == root) list.Add((f, doc));
            }
            catch { /* fehlerhafte Datei – meldet die Analyse */ }
        }
        return list;
    }

    static System.Xml.Linq.XElement El(System.Xml.Linq.XElement e, string name) =>
        e?.Elements().FirstOrDefault(x => x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));

    static IEnumerable<System.Xml.Linq.XElement> Items(System.Xml.Linq.XElement root, string list) =>
        El(root, list)?.Elements().Where(x => x.Name.LocalName == "Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>();

    static Hit FindModel(List<(string file, System.Xml.Linq.XDocument doc)> docs, string list, string model)
    {
        foreach (var (f, doc) in docs)
        {
            var it = Items(doc.Root, list).FirstOrDefault(i => VehicleConvert.GetVal(i, "modelName")?.Equals(model, StringComparison.OrdinalIgnoreCase) == true);
            if (it != null) return new Hit { File = f, Doc = doc, Item = it };
        }
        return null;
    }

    static int AttrInt(System.Xml.Linq.XElement item, string name)
    {
        var v = El(item, name)?.Attribute("value")?.Value ?? El(item, name)?.Value;
        return int.TryParse(v?.Trim(), out var n) ? n : 0;
    }

    static void SetAttr(System.Xml.Linq.XElement item, string name, string value, string after = null)
    {
        var el = El(item, name);
        if (el == null)
        {
            el = new System.Xml.Linq.XElement(name);
            var anchor = after != null ? El(item, after) : null;
            if (anchor != null) anchor.AddAfterSelf(el); else item.Add(el);
        }
        el.RemoveNodes();
        el.SetAttributeValue("value", value);
    }

    static List<string> Flags(System.Xml.Linq.XElement veh) =>
        (VehicleConvert.GetVal(veh, "flags") ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();

    static string StateFile(string sessionDir) => Path.Combine(sessionDir, "einsatz.json");

    static Dictionary<string, Dictionary<string, string>> LoadState(string sessionDir)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(StateFile(sessionDir))) ?? new(); }
        catch { return new(); }
    }

    static string ModelFile(string sessionDir, string model)
    {
        foreach (var n in new[] { model + "_hi.yft", model + ".yft" })
        {
            var p = Path.Combine(sessionDir, "stream", n);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Alles zu Blaulicht/Extras eines Fahrzeugs für die Oberfläche.</summary>
    public static object Info(string sessionDir, string model, string gtaPath = null, string cacheFile = null, string vanillaCache = null)
    {
        model = model.ToLowerInvariant();
        var vehDocs = Docs(sessionDir, "CVehicleModelInfo__InitDataList");
        var veh = FindModel(vehDocs, "InitDatas", model);
        var varDocs = Docs(sessionDir, "CVehicleModelInfoVariation");
        var vari = FindModel(varDocs, "variationData", model);
        var colDocs = Docs(sessionDir, "CVehicleModelInfoVarGlobal");
        int sirenId = vari != null ? AttrInt(vari.Item, "sirenSettings") : 0;
        System.Xml.Linq.XElement siren = null;
        System.Xml.Linq.XElement Entry(int id) => id <= 0 ? null : colDocs.SelectMany(d => Items(d.doc.Root, "Sirens")).FirstOrDefault(s => AttrInt(s, "id") == id);
        siren = Entry(sirenId);
        // Nummer ohne eigenen Eintrag: GTA-Muster (nur nachsehen, wenn der Katalog schon da ist)
        bool fromGta = false;
        if (siren == null && sirenId > 0 && cacheFile != null && GtaVehicles.Sirens(gtaPath, cacheFile, vanillaCache, false).TryGetValue(sirenId, out var gx)) { siren = System.Xml.Linq.XElement.Parse(gx); fromGta = true; }
        var state = LoadState(sessionDir);
        state.TryGetValue(model, out var st);
        // ausgeschaltetes, aber aufgehobenes Muster
        var offEntry = sirenId == 0 && st != null && st.TryGetValue("sirenOff", out var offTxt) && int.TryParse(offTxt, out var offId) ? Entry(offId) : null;
        var sirenName = (siren ?? offEntry) is { } se ? VehicleConvert.GetVal(se, "name") : null;
        var ours = sirenName != null && sirenName.StartsWith(TagPrefix + "|");
        var parts = ours ? sirenName.Split('|') : Array.Empty<string>();

        var flags = veh != null ? Flags(veh.Item) : new List<string>();
        var cls = veh != null ? VehicleConvert.GetVal(veh.Item, "vehicleClass") : null;
        string kind = st != null && st.TryGetValue("kind", out var k) ? k
            : flags.Contains("FLAG_LAW_ENFORCEMENT") ? "police"
            : flags.Contains("FLAG_EMERGENCY_SERVICE") ? "ambulance"
            : "civil";
        var req = (veh != null ? VehicleConvert.GetVal(veh.Item, "requiredExtras") : null) ?? "";
        var reqList = Regex.Matches(req, @"EXTRA_(\d+)", RegexOptions.IgnoreCase).Select(m => int.Parse(m.Groups[1].Value)).ToList();
        string extrasMode = flags.Contains("FLAG_EXTRAS_ALL") ? "all" : reqList.Count > 0 ? "fixed" : "random";

        object modelInfo = null;
        string modelError = null;
        var yft = ModelFile(sessionDir, model);
        if (yft != null)
        {
            try { modelInfo = ModelInfo(yft); }
            catch (Exception ex) { modelError = ex.Message; }
        }
        else modelError = "Modell nicht gefunden.";
        return new
        {
            model,
            hasMeta = veh != null,
            hasVariation = vari != null,
            vehicleClass = cls,
            flags,
            audio = veh != null ? VehicleConvert.GetVal(veh.Item, "audioNameHash") : null,
            origAudio = st != null && st.TryGetValue("origAudio", out var oa) ? oa : null,
            sirenId,
            sirenDefined = siren != null,
            sirenGta = sirenId is > 0 and <= 20 && (fromGta || siren == null) ? GtaNames.GetValueOrDefault(sirenId, $"Nummer {sirenId}") : null,
            siren = ReadPattern(siren ?? offEntry),
            sirenOff = offEntry != null,
            sirenOurs = ours,
            sirenName,
            kind,
            lights = sirenId > 0,
            colors = parts.Length > 1 ? parts[1] : null,
            pattern = parts.Length > 2 ? parts[2] : null,
            wigwag = parts.Length > 3 && parts[3] == "wigwag",
            extrasMode,
            extrasOn = reqList,
            modelInfo,
            modelError,
        };
    }

    static System.Xml.Linq.XElement V(string name, object value) =>
        new(name, new System.Xml.Linq.XAttribute("value", value is bool b ? (b ? "true" : "false") : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)));

    static System.Xml.Linq.XElement NewVariation(string model)
    {
        var liveries = new System.Xml.Linq.XElement("liveries");
        for (int i = 0; i < 32; i++) liveries.Add(new System.Xml.Linq.XElement("Item", new System.Xml.Linq.XAttribute("value", "false")));
        return new System.Xml.Linq.XElement("Item",
            new System.Xml.Linq.XElement("modelName", model),
            new System.Xml.Linq.XElement("colors", new System.Xml.Linq.XElement("Item",
                new System.Xml.Linq.XElement("indices", new System.Xml.Linq.XAttribute("content", "char_array"), "0 0 0 0 0 0"),
                liveries)),
            new System.Xml.Linq.XElement("kits", new System.Xml.Linq.XElement("Item", "0_default_modkit")),
            new System.Xml.Linq.XElement("windowsWithExposedEdges"),
            new System.Xml.Linq.XElement("plateProbabilities", new System.Xml.Linq.XElement("Probabilities")),
            V("lightSettings", 1),
            V("sirenSettings", 0));
    }

    /// <summary>Einsatzfahrzeug einstellen: Typ (Flags/Klasse), Blaulicht (carcols + carvariations), Sirenen-Ton, Extras.</summary>
    public static object Apply(string sessionDir, string model, Settings s, string backupDir, string gtaPath = null, string cacheFile = null, string vanillaCache = null)
    {
        model = model.ToLowerInvariant();
        s ??= new Settings();
        var vehDocs = Docs(sessionDir, "CVehicleModelInfo__InitDataList");
        var veh = FindModel(vehDocs, "InitDatas", model)
            ?? throw new UserError($"Für „{model}“ gibt es keine vehicles.meta. Replace-Fahrzeuge bitte zuerst „In Addon umwandeln“.");
        var dir = Path.GetDirectoryName(veh.File)!;
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var state = LoadState(sessionDir);
        if (!state.TryGetValue(model, out var st)) state[model] = st = new Dictionary<string, string>();

        // ---- Fahrzeugtyp: Klasse + Flags
        var cls = VehicleConvert.GetVal(veh.Item, "vehicleClass");
        if (!st.ContainsKey("origClass") && cls != null && cls != "VC_EMERGENCY") st["origClass"] = cls;
        var flags = Flags(veh.Item);
        var before = string.Join(" ", flags) + "|" + cls;
        if (s.Kind != "keep")
        {
            flags.RemoveAll(f => ManagedFlags.Contains(f));
            switch (s.Kind)
            {
                case "police":
                case "sheriff":
                    flags.AddRange(ManagedFlags);
                    cls = "VC_EMERGENCY";
                    break;
                case "ambulance":
                case "fire":
                    flags.Add("FLAG_EMERGENCY_SERVICE");
                    cls = "VC_EMERGENCY";
                    break;
                default: // civil, utility
                    if (cls == "VC_EMERGENCY") cls = st.TryGetValue("origClass", out var oc) ? oc : "VC_SEDAN";
                    break;
            }
            st["kind"] = s.Kind;
        }
        // ---- Extras beim Spawnen
        var req = new List<int>();
        if (s.ExtrasMode != "keep")
        {
            flags.Remove("FLAG_EXTRAS_ALL");
            flags.Remove("FLAG_EXTRAS_REQUIRE");
            if (s.ExtrasMode == "all") flags.Add("FLAG_EXTRAS_ALL");
            if (s.ExtrasMode == "fixed") req = (s.ExtrasOn ?? new()).Where(n => n is >= 1 and <= 14).Distinct().OrderBy(n => n).ToList();
            if (s.ExtrasMode is "all" or "fixed" && !flags.Contains("FLAG_EXTRAS_STRONG")) flags.Add("FLAG_EXTRAS_STRONG"); // Lichtbalken fällt nicht ab
            var want = string.Join(" ", req.Select(n => $"EXTRA_{n}"));
            var had = Regex.Matches(VehicleConvert.GetVal(veh.Item, "requiredExtras") ?? "", @"EXTRA_\d+", RegexOptions.IgnoreCase).Select(m => m.Value.ToUpperInvariant()).OrderBy(x => x);
            if (!had.SequenceEqual(req.Select(n => $"EXTRA_{n}").OrderBy(x => x)))
            {
                VehicleConvert.SetVal(veh.Item, "requiredExtras", want, "flags");
                changed.Add(veh.File);
            }
        }
        flags = flags.Distinct().ToList();
        if (string.Join(" ", flags) + "|" + cls != before)
        {
            VehicleConvert.SetVal(veh.Item, "flags", string.Join(" ", flags));
            if (cls != null) VehicleConvert.SetVal(veh.Item, "vehicleClass", cls);
            changed.Add(veh.File);
        }
        // ---- Sirenen-Ton (gehört in GTA zum Fahrzeug-Sound: ändert auch den Motorsound)
        if (!string.IsNullOrEmpty(s.SirenSound) && s.SirenSound != "keep")
        {
            var cur = VehicleConvert.GetVal(veh.Item, "audioNameHash") ?? "";
            if (!st.ContainsKey("origAudio")) st["origAudio"] = cur;
            var target = s.SirenSound == "orig" ? st["origAudio"] : s.SirenSound.ToUpperInvariant();
            if (!target.Equals(cur, StringComparison.OrdinalIgnoreCase))
            {
                VehicleConvert.SetVal(veh.Item, "audioNameHash", target, "handlingId");
                changed.Add(veh.File);
            }
        }

        // ---- Blaulicht: carvariations (sirenSettings) + carcols (Sirens)
        var varDocs = Docs(sessionDir, "CVehicleModelInfoVariation");
        var vari = FindModel(varDocs, "variationData", model);
        var colDocs = Docs(sessionDir, "CVehicleModelInfoVarGlobal");
        int current = vari != null ? AttrInt(vari.Item, "sirenSettings") : 0;
        System.Xml.Linq.XElement Own(int id) => id <= 0 ? null : colDocs.SelectMany(d => Items(d.doc.Root, "Sirens")).FirstOrDefault(x => AttrInt(x, "id") == id);
        int Users(int id) => varDocs.SelectMany(d => Items(d.doc.Root, "variationData")).Count(v => AttrInt(v, "sirenSettings") == id);

        bool lights = s.Lights == true;
        bool rebuild = lights && s.Siren != null, lightsKnown = s.Lights == false || rebuild;
        int offId = st.TryGetValue("sirenOff", out var offTxt) && int.TryParse(offTxt, out var o0) && Own(o0) != null ? o0 : 0;
        int newId = 0;
        System.Xml.Linq.XElement entry = null;
        if (lights && !rebuild)
        {
            // eingeschaltet, Muster unverändert: vorhandenes behalten bzw. das ausgeschaltete zurückholen
            newId = current > 0 ? current : offId;
            if (newId == 0) throw new UserError("Es ist noch kein Blinkmuster ausgewählt.");
        }
        if (rebuild)
        {
            var from = s.Siren.Base ?? "new";
            entry = from == "keep" ? Own(current > 0 ? current : offId) : null;
            int gta = from.StartsWith("gta:") && int.TryParse(from[4..], out var gn) ? gn : from == "keep" && entry == null ? current : 0;
            if (gta > 0) entry = GtaVehicles.Sirens(gtaPath, cacheFile, vanillaCache, true).TryGetValue(gta, out var gx) ? System.Xml.Linq.XElement.Parse(gx) : throw new UserError($"Das GTA-Muster {gta} wurde nicht gefunden.");
            bool keepName = gta == 0 && entry != null && string.IsNullOrEmpty(s.Siren.Preset);
            entry = entry != null ? new System.Xml.Linq.XElement(entry) : NewSiren();
            WritePattern(entry, s.Siren);
            if (!keepName) VehicleConvert.SetVal(entry, "name", $"{TagPrefix}|{(string.IsNullOrEmpty(s.Siren.Preset) ? "-|eigen|-" : s.Siren.Preset)}|{model}");
            var used = new HashSet<int>(colDocs.SelectMany(d => Items(d.doc.Root, "Sirens")).Select(x => AttrInt(x, "id")));
            if (s.SirenId is > 0 and < 256) newId = s.SirenId;
            else if (current > 0 && Own(current) != null && Users(current) <= 1) newId = current;
            else if (current == 0 && offId > 0 && Users(offId) == 0) newId = offId;
            else
            {
                newId = 100 + (int)(JenkHash.GenHash(model) % 155);
                while (used.Contains(newId)) newId = newId >= 254 ? 100 : newId + 1;
            }
            if (newId <= 20) warnings.Add($"Die Muster-Nummer {newId} benutzt GTA selbst – besser ab 100 wählen.");
            SetAttr(entry, "id", newId.ToString());
        }

        // alten eigenen Eintrag entfernen (nur wenn ihn kein anderes Fahrzeug benutzt)
        string targetCarcols = null;
        foreach (var id in (lightsKnown ? new[] { current, newId } : Array.Empty<int>()).Where(i => i > 0).Distinct())
        {
            if (id == current && Users(current) > 1 && id != newId) continue;
            // Ausschalten wirft das Muster nicht weg – es kommt beim Einschalten zurück
            if (!lights) { if (Own(id) != null) st["sirenOff"] = id.ToString(); continue; }
            foreach (var (f, doc) in colDocs)
                foreach (var it in Items(doc.Root, "Sirens").Where(x => AttrInt(x, "id") == id).ToList())
                {
                    targetCarcols ??= f;
                    it.Remove();
                    changed.Add(f);
                }
        }

        if (lights) st.Remove("sirenOff");
        if (rebuild)
        {
            var mi = ModelFile(sessionDir, model);
            try { if (mi != null && !Bones(LoadYft(mi)).Any(b => SirenRx.IsMatch(b.Name ?? ""))) warnings.Add("Das Modell hat noch keine Blaulicht-Punkte. Das Muster ist gespeichert, leuchtet aber erst, wenn du unten Punkte setzt."); }
            catch (Exception ex) { warnings.Add($"Modell nicht lesbar: {ex.Message}"); }

            // Ziel-Datei: bisherige, sonst eine carcols im Ordner des Fahrzeugs, sonst neue carcols.meta
            targetCarcols ??= colDocs.Select(d => d.file).FirstOrDefault(f => Path.GetDirectoryName(f)!.Equals(dir, StringComparison.OrdinalIgnoreCase));
            System.Xml.Linq.XDocument cdoc;
            if (targetCarcols != null) cdoc = colDocs.First(d => d.file == targetCarcols).doc;
            else
            {
                targetCarcols = Path.Combine(dir, File.Exists(Path.Combine(dir, "carcols.meta")) ? $"carcols_{model}.meta" : "carcols.meta");
                cdoc = new System.Xml.Linq.XDocument(new System.Xml.Linq.XDeclaration("1.0", "UTF-8", null),
                    new System.Xml.Linq.XElement("CVehicleModelInfoVarGlobal"));
                colDocs.Add((targetCarcols, cdoc));
            }
            var list = El(cdoc.Root, "Sirens");
            if (list == null)
            {
                list = new System.Xml.Linq.XElement("Sirens", new System.Xml.Linq.XAttribute("itemType", "CSirenSettings"));
                cdoc.Root.Add(list);
            }
            list.Add(entry);
            changed.Add(targetCarcols);
        }

        int finalId = lights ? newId : s.Lights == false ? 0 : current;
        if (vari == null && finalId > 0)
        {
            // Fahrzeug ohne carvariations → Eintrag anlegen
            var vfile = varDocs.Select(d => d.file).FirstOrDefault(f => Path.GetDirectoryName(f)!.Equals(dir, StringComparison.OrdinalIgnoreCase));
            System.Xml.Linq.XDocument vdoc;
            if (vfile != null) vdoc = varDocs.First(d => d.file == vfile).doc;
            else
            {
                vfile = Path.Combine(dir, "carvariations.meta");
                vdoc = new System.Xml.Linq.XDocument(new System.Xml.Linq.XDeclaration("1.0", "UTF-8", null),
                    new System.Xml.Linq.XElement("CVehicleModelInfoVariation", new System.Xml.Linq.XElement("variationData")));
                varDocs.Add((vfile, vdoc));
            }
            var vd = El(vdoc.Root, "variationData") ?? new System.Xml.Linq.XElement("variationData");
            if (vd.Parent == null) vdoc.Root.Add(vd);
            var item = NewVariation(model);
            vd.Add(item);
            vari = new Hit { File = vfile, Doc = vdoc, Item = item };
        }
        if (vari != null && AttrInt(vari.Item, "sirenSettings") != finalId)
        {
            SetAttr(vari.Item, "sirenSettings", finalId.ToString(), "lightSettings");
            changed.Add(vari.File);
        }

        // ---- speichern
        foreach (var f in changed)
        {
            var doc = f == veh.File ? veh.Doc
                : vari != null && f == vari.File ? vari.Doc
                : colDocs.Where(d => d.file == f).Select(d => d.doc).FirstOrDefault()
                  ?? varDocs.Where(d => d.file == f).Select(d => d.doc).First();
            if (File.Exists(f)) Session.Backup(f, backupDir);
            VehicleConvert.SaveXml(doc, f);
        }
        File.WriteAllText(StateFile(sessionDir), System.Text.Json.JsonSerializer.Serialize(state));
        return new { changed = changed.Select(f => Path.GetRelativePath(sessionDir, f).Replace('\\', '/')).ToList(), warnings, sirenId = finalId, info = Info(sessionDir, model, gtaPath, cacheFile, vanillaCache) };
    }
}
