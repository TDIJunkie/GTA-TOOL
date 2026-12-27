using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Licht-, Auspuff-, Neon- und Sitzpunkte eines Fahrzeugs.
/// GTA setzt Lichtkegel, Auspuffflammen, Neon und Insassen an unsichtbare Punkte (Bones) – fehlen sie oder liegen
/// sie falsch, leuchtet z. B. nur ein Kegel in der Automitte.
/// </summary>
public static partial class VehicleEdit
{
    /// <param name="Glass">Licht-Nummer im Farbkanal (Alpha) der Lampengläser; 0 = keine.</param>
    record PointDef(string Name, string Label, string Group, int Side, int Glass);

    static readonly PointDef[] PointDefs =
    {
        new("headlight_l", "Scheinwerfer links", "light", -1, 1), new("headlight_r", "Scheinwerfer rechts", "light", 1, 2),
        new("indicator_lf", "Blinker vorne links", "light", -1, 5), new("indicator_rf", "Blinker vorne rechts", "light", 1, 6),
        new("extralight_1", "Zusatzlicht vorne links", "light", -1, 14), new("extralight_2", "Zusatzlicht vorne rechts", "light", 1, 15),
        new("taillight_l", "Rücklicht links", "light", -1, 3), new("taillight_r", "Rücklicht rechts", "light", 1, 4),
        new("brakelight_l", "Bremslicht links", "light", -1, 9), new("brakelight_r", "Bremslicht rechts", "light", 1, 10),
        new("brakelight_m", "Bremslicht Mitte", "light", 0, 11),
        new("reversinglight_l", "Rückfahrlicht links", "light", -1, 12), new("reversinglight_r", "Rückfahrlicht rechts", "light", 1, 13),
        new("indicator_lr", "Blinker hinten links", "light", -1, 7), new("indicator_rr", "Blinker hinten rechts", "light", 1, 8),
        new("extralight_3", "Zusatzlicht hinten links", "light", -1, 16), new("extralight_4", "Zusatzlicht hinten rechts", "light", 1, 17),
        new("platelight", "Kennzeichenlicht", "light", 0, 0), new("interiorlight", "Innenraumlicht", "light", 0, 0),
        new("exhaust", "Auspuff 1", "exhaust", 0, 0), new("exhaust_2", "Auspuff 2", "exhaust", 0, 0),
        new("exhaust_3", "Auspuff 3", "exhaust", 0, 0), new("exhaust_4", "Auspuff 4", "exhaust", 0, 0),
        new("neon_l", "Neon links", "neon", -1, 0), new("neon_r", "Neon rechts", "neon", 1, 0),
        new("neon_f", "Neon vorne", "neon", 0, 0), new("neon_b", "Neon hinten", "neon", 0, 0),
        new("seat_dside_f", "Fahrer", "seat", 0, 0), new("seat_pside_f", "Beifahrer", "seat", 0, 0),
        new("seat_dside_r", "Hinten links", "seat", 0, 0), new("seat_pside_r", "Hinten rechts", "seat", 0, 0),
    };

    static float[] R3(Vector3 v) => new[] { MathF.Round(v.X, 3), MathF.Round(v.Y, 3), MathF.Round(v.Z, 3) };

    /// <summary>Flächenmitte der Lampengläser je Licht-Nummer (Shader vehicle_lightsemissive, Nummer im Alpha der Vertexfarbe).</summary>
    static (Dictionary<int, Vector3> glass, Vector3 min, Vector3 max) LampGlass(Doc d, List<BoneData> bones)
    {
        var hash = "hash_" + JenkHash.GenHash("vehicle_lightsemissive.sps").ToString("X8");
        var hash2 = "hash_" + JenkHash.GenHash("vehicle_lightsemissive").ToString("X8");
        var lamp = (d.Drawable.Element("ShaderGroup")?.Element("Shaders")?.Elements("Item") ?? Enumerable.Empty<XElement>()).Select(s =>
        {
            foreach (var n in new[] { "Name", "FileName" })
            {
                var v = (string)s.Element(n) ?? "";
                if (v.StartsWith("vehicle_lightsemissive", StringComparison.OrdinalIgnoreCase) || v.Equals(hash, StringComparison.OrdinalIgnoreCase) || v.Equals(hash2, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }).ToList();
        var sum = new Dictionary<int, (Vector3 c, float a)>();
        Vector3 mn = new(float.MaxValue), mx = new(float.MinValue);
        foreach (var m in AllModelLists(d.Drawable).Take(1).SelectMany(l => l.Elements("Item")))
        {
            bool skin = GetInt(m, "HasSkin") > 0;
            int mb = GetInt(m, "BoneIndex");
            var mat = !skin && mb >= 0 && mb < bones.Count ? bones[mb].Abs : Matrix.Identity;
            foreach (var g in m.Element("Geometries")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            {
                if (g.Element("BoundingBoxMin") != null)
                {
                    var a = Vector3.TransformCoordinate(GetV3(g.Element("BoundingBoxMin")), mat); var b = Vector3.TransformCoordinate(GetV3(g.Element("BoundingBoxMax")), mat);
                    mn = Vector3.Min(mn, Vector3.Min(a, b)); mx = Vector3.Max(mx, Vector3.Max(a, b));
                }
                int si = GetInt(g, "ShaderIndex");
                if (si >= lamp.Count || !lamp[si]) continue;
                var vb = g.Element("VertexBuffer");
                var names = LayoutNames(vb);
                int ip = names.IndexOf("Position"), ic = names.IndexOf("Colour0");
                if (ip < 0 || ic < 0) continue;
                var verts = ReadVerts(vb);
                var pos = verts.Select(v => Vector3.TransformCoordinate(Comp3(v[ip]), mat)).ToArray();
                var id = verts.Select(v => ic < v.Length && v[ic].Length > 3 ? (int)P(v[ic][3]) : 0).ToArray();
                var idx = ReadIndices(g);
                for (int t = 0; t + 2 < idx.Count; t += 3)
                {
                    int k = id[idx[t]];
                    if (k < 1 || k > 17) continue;
                    Vector3 a = pos[idx[t]], b = pos[idx[t + 1]], c = pos[idx[t + 2]];
                    float area = Vector3.Cross(b - a, c - a).Length() / 2;
                    if (!(area > 1e-9f)) continue;
                    sum.TryGetValue(k, out var s);
                    sum[k] = (s.c + (a + b + c) / 3 * area, s.a + area);
                }
            }
        }
        if (mn.X > mx.X) { mn = new(-1, -2.4f, -0.5f); mx = new(1, 2.4f, 1); }
        return (sum.ToDictionary(x => x.Key, x => x.Value.c / x.Value.a), mn, mx);
    }

    public static object Points(string sessionDir, string model)
    {
        model = model.ToLowerInvariant();
        var file = ModelFile(sessionDir, model, false) ?? throw new UserError($"{model}.yft wurde nicht gefunden.");
        var d = Load(file, Path.Combine(sessionDir, "bearbeiten", model + "_punkte"));
        try
        {
            var bones = ReadBones(d);
            var (glass, mn, mx) = LampGlass(d, bones);
            Vector3? At(string n) { int i = FindBone(bones, n); return i < 0 ? null : bones[i].Abs.TranslationVector; }
            string Partner(PointDef p) => p.Side == 0 ? null : PointDefs.First(q => q.Glass == p.Glass + (p.Side < 0 ? 1 : -1) && q.Group == "light" && q.Side == -p.Side).Name;

            var list = new List<object>();
            var issues = new List<object>();
            var defs = PointDefs.ToList();
            // weitere Sitze/Auspuffe, die nur dieses Modell hat
            foreach (var b in bones)
            {
                var n = b.Name.ToLowerInvariant();
                if (defs.Any(p => p.Name == n)) continue;
                if (Regex.IsMatch(n, @"^exhaust_\d+$")) defs.Add(new(n, "Auspuff " + n[8..], "exhaust", 0, 0));
                else if (Regex.IsMatch(n, @"^seat_\w+$") && !n.Contains("_teil")) defs.Add(new(n, "Sitz " + n[5..], "seat", 0, 0));
            }
            foreach (var p in defs)
            {
                var pos = At(p.Name);
                Vector3? hint = null;
                bool guess = false;
                if (p.Glass > 0 && glass.TryGetValue(p.Glass, out var gl)) hint = gl;
                var partner = p.Group == "light" ? Partner(p) : p.Name == "neon_l" ? "neon_r" : p.Name == "neon_r" ? "neon_l" : null;
                if (hint == null && partner != null)
                {
                    var q = PointDefs.First(x => x.Name == partner);
                    if (q.Glass > 0 && glass.TryGetValue(q.Glass, out var g2)) hint = new Vector3(-g2.X, g2.Y, g2.Z);
                    else if (At(partner) is Vector3 pp && Math.Abs(pp.X) > 0.05f && Math.Sign(pp.X) == q.Side) hint = new Vector3(-pp.X, pp.Y, pp.Z);
                }
                if (hint == null)
                {
                    // grobe Schätzung aus den Fahrzeugmaßen
                    float w = mx.X, z = mn.Z + (mx.Z - mn.Z) * 0.42f;
                    bool front = p.Name.StartsWith("headlight") || p.Name.EndsWith("f") || p.Name is "extralight_1" or "extralight_2" or "neon_f";
                    hint = p.Group switch
                    {
                        "exhaust" => At("exhaust") is Vector3 e && p.Name != "exhaust" ? new Vector3(Math.Abs(e.X) > 0.08f ? -e.X : e.X + 0.12f, e.Y, e.Z) : new Vector3(-w * 0.55f, mn.Y + 0.08f, mn.Z + 0.22f),
                        "neon" => p.Side != 0 ? new Vector3(p.Side * w * 0.78f, 0, mn.Z + 0.12f) : new Vector3(0, front ? mx.Y * 0.85f : mn.Y * 0.8f, mn.Z + 0.12f),
                        "seat" => null,
                        _ => p.Name == "interiorlight" ? new Vector3(0, 0, mx.Z - 0.12f)
                            : p.Side == 0 ? new Vector3(0, mn.Y + 0.05f, z) : new Vector3(p.Side * w * 0.7f, front ? mx.Y - 0.12f : mn.Y + 0.08f, z),
                    };
                    guess = hint != null;
                }
                list.Add(new { name = p.Name, label = p.Label, group = p.Group, side = p.Side, partner, pos = pos is Vector3 v ? R3(v) : null, hint = hint is Vector3 h ? R3(h) : null, guess, glass = p.Glass > 0 && glass.ContainsKey(p.Glass) });

                if (p.Group != "light" || p.Side == 0) continue;
                bool head = p.Name.StartsWith("headlight");
                bool lampThere = glass.ContainsKey(p.Glass);
                if (pos is not Vector3 at)
                {
                    if (head || lampThere) issues.Add(new { name = p.Name, kind = "missing", text = $"{p.Label}: Der Lichtpunkt fehlt" + (head ? " – im Spiel fehlt dieser Lichtkegel oder er sitzt falsch." : ".") });
                }
                else if (Math.Abs(at.X) < 0.05f && (!lampThere || Math.Abs(glass[p.Glass].X) > 0.09f)) issues.Add(new { name = p.Name, kind = "center", text = $"{p.Label}: Der Lichtpunkt sitzt in der Automitte." });
                else if (Math.Sign(at.X) != p.Side && Math.Abs(at.X) >= 0.05f) issues.Add(new { name = p.Name, kind = "side", text = $"{p.Label}: Der Lichtpunkt sitzt auf der falschen Seite." });
                else if (lampThere && Vector3.Distance(at, glass[p.Glass]) is var dist && dist > 0.35f) issues.Add(new { name = p.Name, kind = "off", text = $"{p.Label}: Der Lichtpunkt sitzt {dist * 100:0} cm neben der Lampe." });
                else if (head && at.Y < (mn.Y + mx.Y) / 2) issues.Add(new { name = p.Name, kind = "off", text = $"{p.Label}: Der Lichtpunkt sitzt in der hinteren Autohälfte." });
            }
            return new { model, points = list, issues, min = R3(mn), max = R3(mx), glassFound = glass.Count };
        }
        finally { Textures.TryDelete(d.Dir); }
    }

    public class PointEdit { public string Name { get; set; } public float[] Pos { get; set; } }

    /// <summary>Hängt am Bone ein Teil des Autos (Netz oder Kollision)? Dann darf er selbst nicht verschoben werden.</summary>
    static bool CarriesPart(Doc d, int index, ushort tag) =>
        AllModelLists(d.Drawable).SelectMany(l => l.Elements("Item")).Any(m => GetInt(m, "HasSkin") == 0 && GetInt(m, "BoneIndex") == index)
        || (d.Lod1?.Element("Children")?.Elements("Item").Any(c => GetInt(c, "BoneTag") == tag) ?? false);

    /// <summary>Teil und Punkt trennen: der alte Bone behält das Teil unter neuem Namen, der GTA-Name wird frei.</summary>
    static void DetachPart(Doc d, int index, string name, ushort tag)
    {
        var bones = ReadBones(d);
        var nn = name + "_teil";
        for (int i = 2; FindBone(bones, nn) >= 0; i++) nn = $"{name}_teil{i}";
        var nt = BoneTag(nn);
        var b = d.Bones[index];
        b.Element("Name").Value = nn;
        SetVal(b, "Tag", nt);
        foreach (var c in d.Lod1?.Element("Children")?.Elements("Item") ?? Enumerable.Empty<XElement>()) if (GetInt(c, "BoneTag") == tag) SetVal(c, "BoneTag", nt);
        foreach (var g in d.Lod1?.Element("Groups")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            if (((string)g.Element("Name") ?? "").Equals(name, StringComparison.OrdinalIgnoreCase)) g.Element("Name").Value = nn;
        foreach (var j in d.Drawable.Element("Joints")?.Elements().SelectMany(e => e.Elements("Item")) ?? Enumerable.Empty<XElement>()) if (GetInt(j, "BoneId", -1) == tag) SetVal(j, "BoneId", nt);
        foreach (var l in d.Frag.Element("Lights")?.Elements("Item") ?? Enumerable.Empty<XElement>()) if (GetInt(l, "BoneId", -1) == tag) SetVal(l, "BoneId", nt);
    }

    static void MoveBone(Doc d, int index, Vector3 pos)
    {
        var bones = ReadBones(d);
        var b = bones[index];
        var parentAbs = b.Parent >= 0 && b.Parent < bones.Count ? bones[b.Parent].Abs : Matrix.Identity;
        d.Bones[index].Element("Translation").ReplaceWith(V3("Translation", Vector3.TransformCoordinate(pos, Matrix.Invert(parentAbs))));
        // Was am Punkt hängt, bleibt an seinem Platz
        var moved = b.Abs; moved.TranslationVector = pos;
        var inv = Matrix.Invert(moved);
        for (int i = 0; i < bones.Count; i++)
            if (bones[i].Parent == index) d.Bones[i].Element("Translation").ReplaceWith(V3("Translation", Vector3.TransformCoordinate(bones[i].Abs.TranslationVector, inv)));
        var bt = d.Frag.Element("BoneTransforms")?.Elements("Item").ElementAtOrDefault(index);
        if (bt != null)
        {
            var rows = bt.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).Where(r => r.Length == 4).ToArray();
            if (rows.Length == 3)
            {
                rows[0][3] = F(pos.X); rows[1][3] = F(pos.Y); rows[2][3] = F(pos.Z);
                bt.Value = "\n" + string.Join("\n", rows.Select(r => string.Join(" ", r))) + "\n";
            }
        }
    }

    /// <summary>Punkte verschieben, anlegen (Pos gesetzt) oder entfernen (Pos leer) – in .yft und _hi.yft.</summary>
    public static object SetPoints(string sessionDir, string model, List<PointEdit> edits, string backupDir)
    {
        if (edits == null || edits.Count == 0) throw new UserError("Keine Änderung angegeben.");
        foreach (var e in edits)
        {
            e.Name = (e.Name ?? "").ToLowerInvariant();
            if (!PointDefs.Any(p => p.Name == e.Name) && !Regex.IsMatch(e.Name, @"^(exhaust_\d+|seat_\w+|siren([1-9]|1\d|20))$")) throw new UserError($"Unbekannter Punkt „{e.Name}“.");
            if (e.Pos != null && (e.Pos.Length != 3 || e.Pos.Any(x => !float.IsFinite(x) || Math.Abs(x) > 60))) throw new UserError($"Die Position von „{e.Name}“ ist ungültig.");
            if (e.Pos == null && Regex.IsMatch(e.Name, "^seat_")) throw new UserError("Sitze können verschoben, aber nicht entfernt werden.");
        }
        var split = new HashSet<string>();
        var applied = ForBoth(sessionDir, model.ToLowerInvariant(), backupDir, (d, hi) =>
        {
            foreach (var e in edits)
            {
                var bones = ReadBones(d);
                int i = FindBone(bones, e.Name);
                if (i >= 0 && CarriesPart(d, i, bones[i].Tag))
                {
                    int parent = bones[i].Parent;
                    DetachPart(d, i, bones[i].Name, bones[i].Tag);
                    split.Add(e.Name);
                    if (e.Pos != null)
                    {
                        var rot = new XElement(d.Bones[i].Element("Rotation"));
                        int n = AddBone(d, e.Name, Math.Max(0, parent), new Vector3(e.Pos[0], e.Pos[1], e.Pos[2]), false);
                        d.Bones[n].Element("Rotation").ReplaceWith(rot);   // z. B. Neigung des Motorradsitzes behalten
                    }
                    continue;
                }
                if (e.Pos == null)
                {
                    if (i < 0) continue;
                    if (bones.Any(b => b.Parent == i)) DetachPart(d, i, bones[i].Name, bones[i].Tag);   // Kinder behalten
                    else RemoveBones(d, b => b.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase));
                    continue;
                }
                var pos = new Vector3(e.Pos[0], e.Pos[1], e.Pos[2]);
                if (i >= 0) MoveBone(d, i, pos);
                else AddBone(d, e.Name, Math.Max(0, FindBone(bones, "chassis")), pos, false);
            }
        });
        return new { applied, count = edits.Count, split = split.ToList() };
    }
}

/// <summary>Aussehen der Scheinwerfer (Farbe, Reichweite, Breite) – Eintrag „Lights“ in der carcols.meta.</summary>
public static partial class Emergency
{
    public class LampSettings
    {
        public string Color { get; set; } = "FFFFCC";     // RRGGBB
        public float Intensity { get; set; } = 1;
        public float Range { get; set; } = 35;
        public float Cone { get; set; } = 60;
        public float Glow { get; set; } = 2;              // Leuchtfleck auf der Lampe
        public string Pattern { get; set; } = "VehicleLight_car_standardmodern";
    }

    // Von GTA belegte Licht-Nummern: Grundspiel und alle DLCs bis mp2025_02
    const int FirstFreeLight = 214, LastLight = 254;
    static readonly CultureInfo Num = CultureInfo.InvariantCulture;
    static float FloatOf(XElement item, string name, float def) =>
        float.TryParse(El(item, name)?.Attribute("value")?.Value, NumberStyles.Float, Num, out var f) ? f : def;

    static LampSettings ReadLamp(XElement light)
    {
        var h = El(light, "headLight");
        if (h == null) return null;
        var col = Regex.Match(El(h, "color")?.Attribute("value")?.Value ?? "", "([0-9a-fA-F]{6})$").Groups[1].Value.ToUpperInvariant();
        return new LampSettings
        {
            Color = col.Length == 6 ? col : "FFFFCC", Intensity = FloatOf(h, "intensity", 1), Range = FloatOf(h, "falloffMax", 35), Cone = FloatOf(h, "outerConeAngle", 60),
            Glow = FloatOf(El(light, "headLightCorona"), "intensity", 2), Pattern = El(h, "textureName")?.Value.Trim() ?? "",
        };
    }

    public static object LampInfo(string sessionDir, string model)
    {
        var vari = FindModel(Docs(sessionDir, "CVehicleModelInfoVariation"), "variationData", model);
        var veh = FindModel(Docs(sessionDir, "CVehicleModelInfo__InitDataList"), "InitDatas", model);
        int id = vari != null ? AttrInt(vari.Item, "lightSettings") : 0;
        var own = id > 0 ? Docs(sessionDir, "CVehicleModelInfoVarGlobal").SelectMany(d => Items(d.doc.Root, "Lights")).FirstOrDefault(l => AttrInt(l, "id") == id) : null;
        return new { hasMeta = veh != null, id, own = own != null, settings = own != null ? ReadLamp(own) : null };
    }

    static XElement Lamp(string name, double intensity, double range, double exp, double inner, double outer, string color, string tex = null) =>
        new(name, V("intensity", intensity), V("falloffMax", range), V("falloffExponent", exp), V("innerConeAngle", inner), V("outerConeAngle", outer),
            V("emmissiveBoost", false), V("color", color), tex == null ? new XElement("textureName") : new XElement("textureName", tex), V("mirrorTexture", tex == null));
    static XElement Corona(string name, double size, double far, double i, double iFar, string color, int n = 1, int dist = 128, int distFar = 255, double y = 0, double z = 0) =>
        new(name, V("size", size), V("size_far", far), V("intensity", i), V("intensity_far", iFar), V("color", color), V("numCoronas", n), V("distBetweenCoronas", dist), V("distBetweenCoronas_far", distFar),
            V("xRotation", 0), V("yRotation", y), V("zRotation", z), V("zBias", 0.25), V("pullCoronaIn", false));

    /// <summary>GTA-übliche Werte (moderner Pkw) als Grundlage, wenn das Auto keinen eigenen Eintrag mitbringt.</summary>
    static XElement DefaultLights() => new("Item", V("id", 0),
        Lamp("indicator", 0.375, 2.5, 8, 20, 50, "0xFFFF8000"), Corona("rearIndicatorCorona", 0, 0, 0, 0, "0x00000000"), Corona("frontIndicatorCorona", 0, 0, 0, 0, "0x00000000"),
        Lamp("tailLight", 0.25, 4, 16, 45, 90, "0xFFFF0000"), Corona("tailLightCorona", 0.5, 2.7, 5, 1, "0xFFFF1E05", 2, 32, 14), Corona("tailLightMiddleCorona", 0.5, 2.7, 5, 1, "0xFFFF1E05", 7, 40, 24),
        Lamp("headLight", 1, 35, 16, 0, 60, "0xFFFFFFCC", "VehicleLight_car_standardmodern"), Corona("headLightCorona", 0.1, 4, 2, 1, "0xFFFFFFFF", 2, 42, 1, 4.2, 2.25),
        Lamp("reversingLight", 0.5, 4, 32, 45, 90, "0xFFFFFFFF"), Corona("reversingLightCorona", 0.8, 2, 1.5, 1, "0x00F7F7F7"),
        new XElement("name", ""));

    public static object ApplyLamp(string sessionDir, string model, LampSettings s, string backupDir)
    {
        model = model.ToLowerInvariant();
        if (!Regex.IsMatch(s.Color ?? "", "^[0-9a-fA-F]{6}$")) throw new UserError("Die Lichtfarbe ist ungültig.");
        if (!string.IsNullOrEmpty(s.Pattern) && !Regex.IsMatch(s.Pattern, @"^\w+$")) throw new UserError("Das Lichtmuster ist ungültig.");
        var veh = FindModel(Docs(sessionDir, "CVehicleModelInfo__InitDataList"), "InitDatas", model)
            ?? throw new UserError("Dieses Fahrzeug hat keine eigenen Meta-Dateien (Replace) – bitte zuerst in ein Addon umwandeln.");
        var dir = Path.GetDirectoryName(veh.File)!;
        var varDocs = Docs(sessionDir, "CVehicleModelInfoVariation");
        var vari = FindModel(varDocs, "variationData", model);
        var colDocs = Docs(sessionDir, "CVehicleModelInfoVarGlobal");
        var all = colDocs.SelectMany(c => Items(c.doc.Root, "Lights").Select(l => (c.file, c.doc, item: l))).ToList();
        int id = vari != null ? AttrInt(vari.Item, "lightSettings") : 0;
        var cur = all.FirstOrDefault(x => id > 0 && AttrInt(x.item, "id") == id);
        bool shared = varDocs.SelectMany(v => Items(v.doc.Root, "variationData")).Count(i => AttrInt(i, "lightSettings") == id) > 1;

        var item = cur.item != null ? new XElement(cur.item) : DefaultLights();
        string N(double v) => Math.Round(v, 4).ToString("0.0###", Num);
        var h = El(item, "headLight");
        if (h == null) { item.Add(h = new XElement(El(DefaultLights(), "headLight"))); }
        SetAttr(h, "intensity", N(Math.Clamp(s.Intensity, 0, 20)));
        SetAttr(h, "falloffMax", N(Math.Clamp(s.Range, 1, 200)));
        SetAttr(h, "outerConeAngle", N(Math.Clamp(s.Cone, 5, 89)));
        if (FloatOf(h, "innerConeAngle", 0) >= s.Cone) SetAttr(h, "innerConeAngle", "0.0");
        SetAttr(h, "color", "0xFF" + s.Color.ToUpperInvariant());
        var tex = El(h, "textureName");
        if (tex == null) h.Add(tex = new XElement("textureName"));
        tex.Value = s.Pattern ?? "";
        var co = El(item, "headLightCorona");
        if (co != null) { SetAttr(co, "intensity", N(Math.Clamp(s.Glow, 0, 50))); SetAttr(co, "color", "0xFF" + s.Color.ToUpperInvariant()); }

        var changed = new List<(string file, XDocument doc)>();
        string file; XDocument cdoc;
        if (cur.item != null && !shared)
        {
            (file, cdoc) = (cur.file, cur.doc);
            cur.item.ReplaceWith(item);
        }
        else
        {
            var used = new HashSet<int>(all.Select(x => AttrInt(x.item, "id")).Concat(varDocs.SelectMany(v => Items(v.doc.Root, "variationData")).Select(i => AttrInt(i, "lightSettings"))));
            // Startnummer aus dem Namen, damit zwei einzeln gebaute Autos selten dieselbe Nummer bekommen
            int span = LastLight - FirstFreeLight + 1, start = (int)(JenkHash.GenHash(model) % (uint)span);
            id = Enumerable.Range(0, span).Select(k => FirstFreeLight + (start + k) % span).FirstOrDefault(k => !used.Contains(k));
            if (id == 0) throw new UserError($"Alle freien Licht-Nummern ({FirstFreeLight}–{LastLight}) sind in diesem Pack schon vergeben.");
            SetAttr(item, "id", id.ToString());
            if (El(item, "name") is XElement nm) nm.Value = $"{TagPrefix}_{model}"; else item.Add(new XElement("name", $"{TagPrefix}_{model}"));
            var target = colDocs.FirstOrDefault(c => Path.GetDirectoryName(c.file)!.Equals(dir, StringComparison.OrdinalIgnoreCase));
            if (target.file != null) (file, cdoc) = target;
            else
            {
                file = Path.Combine(dir, File.Exists(Path.Combine(dir, "carcols.meta")) ? $"carcols_{model}.meta" : "carcols.meta");
                cdoc = new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement("CVehicleModelInfoVarGlobal"));
            }
            var list = El(cdoc.Root, "Lights");
            if (list == null) cdoc.Root.Add(list = new XElement("Lights"));
            list.Add(item);
        }
        changed.Add((file, cdoc));

        if (vari == null)
        {
            var hit = varDocs.FirstOrDefault(v => Path.GetDirectoryName(v.file)!.Equals(dir, StringComparison.OrdinalIgnoreCase));
            var vfile = hit.file ?? Path.Combine(dir, File.Exists(Path.Combine(dir, "carvariations.meta")) ? $"carvariations_{model}.meta" : "carvariations.meta");
            var vdoc = hit.doc ?? new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement("CVehicleModelInfoVariation", new XElement("variationData")));
            var vd = El(vdoc.Root, "variationData");
            if (vd == null) vdoc.Root.Add(vd = new XElement("variationData"));
            var vi = NewVariation(model);
            vd.Add(vi);
            vari = new Hit { File = vfile, Doc = vdoc, Item = vi };
        }
        if (AttrInt(vari.Item, "lightSettings") != id)
        {
            SetAttr(vari.Item, "lightSettings", id.ToString());
            changed.Add((vari.File, vari.Doc));
        }
        foreach (var (f, doc) in changed)
        {
            if (File.Exists(f)) Session.Backup(f, backupDir);
            VehicleConvert.SaveXml(doc, f);
        }
        return new { changed = changed.Select(c => Path.GetRelativePath(sessionDir, c.file).Replace('\\', '/')).ToList(), info = LampInfo(sessionDir, model) };
    }
}
