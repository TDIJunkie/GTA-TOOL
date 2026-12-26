using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Felgen Studio. Eine Felge ist eine .ydr (1 m Durchmesser, Achse X, Außenseite −X) mit dem Shader vehicle_tire
/// und ein Eintrag in carcols.meta (&lt;Wheels&gt;, je Kategorie eine Liste). Die Form rechnet die Oberfläche (wheelgen.js),
/// hier wird gelesen, geschrieben und exportiert. felgen.json merkt sich die Regler, damit man später weiterbauen kann.
/// </summary>
public static class Wheels
{
    const int Floats = 18;   // wie WheelGen.FLOATS: Position 3, Normale 3, UV0 2, UV1 2, Farbe 4, Tangente 4
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    internal static readonly string[] Categories =
    {
        "Sport", "Muscle", "Lowrider", "SUV", "Gelände", "Tuner", "Motorrad", "High End",
        "Benny's Original", "Benny's Spezial", "Formel (Open Wheel)", "Straße", "Rennstrecke",
    };

    static string Stream(string s) => Path.Combine(s, "stream");
    static string NotesFile(string s) => Path.Combine(s, "felgen.json");
    static string WorkDir(string s, string name) => Path.Combine(s, "felgen", name);

    // ================================================================ Lesen

    static float F(string s) => float.TryParse(s, NumberStyles.Float, Inv, out var v) && float.IsFinite(v) ? v : 0f;
    static readonly Dictionary<string, (int at, int n)> Slots = new()
    {
        ["Position"] = (0, 3), ["Normal"] = (3, 3), ["TexCoord0"] = (6, 2), ["TexCoord1"] = (8, 2), ["Colour0"] = (10, 4), ["Tangent"] = (14, 4),
    };
    static readonly Dictionary<string, int> Width = new()
    {
        ["Position"] = 3, ["Normal"] = 3, ["Colour0"] = 4, ["Colour1"] = 4, ["Tangent"] = 4, ["Binormal"] = 4, ["BlendWeights"] = 4, ["BlendIndices"] = 4,
        ["TexCoord0"] = 2, ["TexCoord1"] = 2, ["TexCoord2"] = 2, ["TexCoord3"] = 2, ["TexCoord4"] = 2, ["TexCoord5"] = 2, ["TexCoord6"] = 2, ["TexCoord7"] = 2,
    };

    /// <summary>Vorlagen liegen als quelle.felge im Paket (als .ydr würden sie beim nächsten Öffnen mit eingelesen). Fürs Lesen kurz umbenennen.</summary>
    static T AsYdr<T>(string file, Func<string, T> use)
    {
        if (file.EndsWith(".ydr", StringComparison.OrdinalIgnoreCase)) return use(file);
        if (!File.Exists(file)) throw new UserError("Die Vorlage dieser Felge fehlt.");
        var tmp = Textures.TempDir();
        try { var t = Path.Combine(tmp, "vorlage.ydr"); File.Copy(file, t); return use(t); }
        finally { Textures.TryDelete(tmp); }
    }

    static YdrFile LoadYdr(string file)
    {
        if (!File.Exists(file)) throw new UserError($"Datei nicht gefunden: {Path.GetFileName(file)}");
        var data = File.ReadAllBytes(file);
        if (data.Length < 4 || data[0] != 'R' || data[1] != 'S' || data[2] != 'C' || data[3] != '7')
            throw new UserError($"{Path.GetFileName(file)} ist verschlüsselt (Escrow) und kann nicht bearbeitet werden.");
        var ydr = new YdrFile();
        ydr.Load(data);
        if (ydr.Drawable == null) throw new UserError($"{Path.GetFileName(file)} konnte nicht gelesen werden.");
        return ydr;
    }

    /// <summary>Felgen mit freiem Namen erkennen: Reifen-Shader und rund 1 m Durchmesser.</summary>
    static bool LooksLikeWheel(string file)
    {
        try
        {
            var d = LoadYdr(file).Drawable;
            if (d.BoundingBoxMax.Z - d.BoundingBoxMin.Z is < 0.8f or > 1.3f) return false;
            return d.ShaderGroup?.Shaders?.data_items?.Any(s => s != null && (s.Name.Hash == JenkHash.GenHash("vehicle_tire") || s.FileName.Hash == JenkHash.GenHash("vehicle_tire.sps"))) == true;
        }
        catch { return false; }
    }

    static string TexOf(XElement shader, string param) =>
        (string)shader.Element("Parameters")?.Elements("Item").FirstOrDefault(i => ((string)i.Attribute("name")) == param)?.Element("Name");

    /// <summary>Felge zerlegen: Materialien, Punkte und Dreiecke je Detailstufe, Texturen als PNG für die Vorschau.</summary>
    public static object Read(string file, List<string> ytds, string outDir) => AsYdr(file, f => ReadYdr(f, Path.GetFileNameWithoutExtension(file).ToLowerInvariant(), ytds, outDir));

    static object ReadYdr(string file, string name, List<string> ytds, string outDir)
    {
        var ydr = LoadYdr(file);
        var tmp = Textures.TempDir();
        XElement root;
        try { root = XDocument.Parse(YdrXml.GetXml(ydr, tmp)).Root; }
        finally { Textures.TryDelete(tmp); }
        var mats = root.Element("ShaderGroup")?.Element("Shaders")?.Elements("Item").Select(s =>
        {
            var p = s.Element("Parameters")?.Elements("Item").FirstOrDefault(i => (string)i.Attribute("name") == "matDiffuseColor");
            return new
            {
                xml = s.ToString(SaveOptions.DisableFormatting), shader = (string)s.Element("Name"),
                diffuse = TexOf(s, "DiffuseSampler"), bump = TexOf(s, "BumpSampler"), spec = TexOf(s, "SpecSampler"), dirt = TexOf(s, "DirtSampler"),
                paint = (int)F((string)p?.Attribute("y") ?? "5"),
            };
        }).ToList() ?? new();
        var lods = new List<object>();
        foreach (var level in new[] { "High", "Medium", "Low", "VeryLow" })
        {
            var list = new List<object>();
            foreach (var g in root.Element("DrawableModels" + level)?.Elements("Item").SelectMany(m => m.Element("Geometries")?.Elements("Item") ?? Enumerable.Empty<XElement>()) ?? Enumerable.Empty<XElement>())
            {
                var vb = g.Element("VertexBuffer");
                var names = vb?.Element("Layout")?.Elements().Select(e => e.Name.LocalName).ToList();
                var text = (string)vb?.Element("Data") ?? (string)vb?.Element("Data2");
                var idx = (string)g.Element("IndexBuffer")?.Element("Data");
                if (names == null || text == null || idx == null || names.Any(n => !Width.ContainsKey(n))) continue;
                var tok = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                int stride = names.Sum(n => Width[n]), count = tok.Length / stride;
                var v = new float[count * Floats];
                for (int k = 0; k < count; k++)
                {
                    int at = k * stride, o = k * Floats;
                    v[o + 10] = v[o + 11] = v[o + 12] = v[o + 13] = 255; v[o + 17] = 1;
                    foreach (var n in names)
                    {
                        if (Slots.TryGetValue(n, out var s)) for (int j = 0; j < s.n; j++) v[o + s.at + j] = F(tok[at + j]);
                        at += Width[n];
                    }
                }
                var ids = idx.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
                list.Add(new { mat = (int)F((string)g.Element("ShaderIndex")?.Attribute("value")), layout = string.Join(" ", names), v = B64(v), i = B64(ids) });
            }
            if (list.Count > 0) lods.Add(list);
        }
        if (lods.Count == 0) throw new UserError("In der Datei ist kein lesbares Modell.");

        // Texturen: eingebettete zuerst, dann die gemeinsamen Fahrzeug-Texturen von GTA
        var need = mats.SelectMany(m => new[] { m.diffuse, m.bump, m.spec }).Where(x => !string.IsNullOrEmpty(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var embedded = new List<object>();
        Directory.CreateDirectory(outDir);
        void Take(string f, bool own)
        {
            if (string.IsNullOrEmpty(f) || !File.Exists(f)) return;
            var c = Textures.Open(f);
            var all = Textures.TexList(c);
            var get = all.Where(t => (own || need.Contains(t.Name)) && !images.ContainsKey(t.Name)).ToList();
            if (get.Count > 0) Textures.Export(f, get.Select(t => t.Name).ToList(), outDir, "png");
            foreach (var t in get)
            {
                var png = Path.Combine(outDir, Textures.Safe(t.Name) + ".png");
                if (File.Exists(png)) images[t.Name] = png;
                if (own) embedded.Add(new { name = t.Name, width = t.Width, height = t.Height });
            }
        }
        Take(file, true);
        foreach (var y in ytds) Take(y, false);
        return new { mats, lods, images, embedded, name };
    }

    static string B64(float[] a) { var b = new byte[a.Length * 4]; Buffer.BlockCopy(a, 0, b, 0, b.Length); return Convert.ToBase64String(b); }
    static string B64(int[] a) { var b = new byte[a.Length * 4]; Buffer.BlockCopy(a, 0, b, 0, b.Length); return Convert.ToBase64String(b); }
    static float[] Fl(string s) { var b = Convert.FromBase64String(s); var a = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, a, 0, b.Length); return a; }
    static int[] In(string s) { var b = Convert.FromBase64String(s); var a = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, a, 0, b.Length); return a; }

    // ================================================================ Schreiben

    const string DefaultLayout = "Position Normal Colour0 TexCoord0 TexCoord1 Tangent";

    /// <summary>Material wie bei den GTA-Felgen. paint 4 = Felgenfarbe aus dem Spiel, 5 = Farbe der Textur.</summary>
    static string TireShader(string diffuse, string bump, string spec, string dirt, int paint, float shine)
    {
        string T(string p, string t) => $"<Item name=\"{p}\" type=\"Texture\"><Name>{System.Security.SecurityElement.Escape(t)}</Name></Item>";
        string V(string p, string x, string y = "0", string z = "0", string w = "0") => $"<Item name=\"{p}\" type=\"Vector\" x=\"{x}\" y=\"{y}\" z=\"{z}\" w=\"{w}\" />";
        string A(string p) => $"<Item name=\"{p}\" type=\"Array\">" + string.Concat(Enumerable.Repeat("<Value x=\"0\" y=\"0\" z=\"0\" w=\"0\" />", 4)) + "</Item>";
        return "<Item><Name>vehicle_tire</Name><FileName>vehicle_tire.sps</FileName><RenderBucket value=\"0\" /><Parameters>"
            + T("DiffuseSampler", diffuse) + T("DirtSampler", dirt ?? "vehicle_generic_tyrewall_dirt") + T("BumpSampler", bump ?? "vehicle_generic_tyrewall_normal") + T("SpecSampler", spec ?? "vehicle_generic_tyrewall_spec")
            + V("envEffTexTileUV", "8") + V("envEffScale", "1", "0.001") + V("envEffThickness", "25") + V("reflectivePower", shine.ToString("0.###", Inv))
            + V("specular2Color_DirLerp", "0", "0.5") + V("dirtColor", "0.231372", "0.223529", "0.203921") + V("dirtLevelMod", "1", "1", "1", "1")
            + V("matDiffuseColor", "2", paint.ToString(), paint.ToString()) + A("matWheelWorldViewProj") + A("matWheelWorld")
            + V("tyreDeformParams2", "0.262", "1495.05") + V("tyreDeformParams", "0", "0", "0", "1") + "</Parameters></Item>";
    }

    static string N(float v) => (float.IsFinite(v) ? v : 0f).ToString("0.######", Inv);

    /// <summary>Aus der Beschreibung der Oberfläche (JSON-Datei) die fertige .ydr schreiben.</summary>
    public static object Build(string sessionDir, string name, string specFile, string backupDir)
    {
        name = CheckName(name);
        var spec = JsonNode.Parse(File.ReadAllText(specFile))!.AsObject();
        var mats = spec["mats"]!.AsArray().Select(x => x!.AsObject()).ToList();
        var lods = spec["lods"]!.AsArray().Select(l => l!.AsArray().Select(g => g!.AsObject()).ToList()).Where(l => l.Count > 0).ToList();
        if (lods.Count == 0) throw new UserError("Die Felge ist leer.");
        string S(JsonObject o, string k) => (string)o[k];

        var sb = new StringBuilder(4 << 20);
        var min = new[] { 1e9f, 1e9f, 1e9f }; var max = new[] { -1e9f, -1e9f, -1e9f }; float rad = 0;
        int tris = 0, verts = 0;
        string Geo(JsonObject g)
        {
            var v = Fl(S(g, "v")); var ids = In(S(g, "i"));
            int n = v.Length / Floats;
            if (n == 0 || ids.Length < 3) return "";
            if (n > 65000) throw new UserError($"Ein Teil der Felge hat {n:N0} Punkte – mehr als 65.000 gehen in GTA nicht. Bitte das 3D-Modell vereinfachen.");
            var layout = (S(g, "layout") ?? DefaultLayout).Split(' ');
            var a = new[] { 1e9f, 1e9f, 1e9f }; var b = new[] { -1e9f, -1e9f, -1e9f };
            var o = new StringBuilder(n * 120);
            for (int k = 0; k < n; k++)
            {
                int at = k * Floats;
                for (int j = 0; j < 3; j++) { a[j] = Math.Min(a[j], v[at + j]); b[j] = Math.Max(b[j], v[at + j]); }
                rad = Math.Max(rad, MathF.Sqrt(v[at] * v[at] + v[at + 1] * v[at + 1] + v[at + 2] * v[at + 2]));
                foreach (var l in layout)
                {
                    if (l == "Colour0") for (int j = 0; j < 4; j++) o.Append((int)Math.Clamp(v[at + 10 + j], 0, 255)).Append(' ');
                    else if (Slots.TryGetValue(l, out var s)) for (int j = 0; j < s.n; j++) o.Append(N(v[at + s.at + j])).Append(' ');
                    else for (int j = 0; j < Width[l]; j++) o.Append("0 ");
                }
                o.Append('\n');
            }
            for (int j = 0; j < 3; j++) { min[j] = Math.Min(min[j], a[j]); max[j] = Math.Max(max[j], b[j]); }
            tris += ids.Length / 3; verts += n;
            string Box(string t, float[] c) => $"<{t} x=\"{N(c[0])}\" y=\"{N(c[1])}\" z=\"{N(c[2])}\" w=\"{N(c[0])}\" />";
            return $"<Item><ShaderIndex value=\"{(int)g["mat"]!}\" />{Box("BoundingBoxMin", a)}{Box("BoundingBoxMax", b)}<VertexBuffer><Flags value=\"0\" /><Layout type=\"GTAV1\">"
                + string.Concat(layout.Select(l => $"<{l} />")) + $"</Layout><Data>\n{o}</Data></VertexBuffer><IndexBuffer><Data>{string.Join(' ', ids)}</Data></IndexBuffer></Item>";
        }
        var models = new StringBuilder();
        var levels = new[] { "High", "Medium", "Low" };
        int highTris = 0;
        for (int l = 0; l < Math.Min(3, lods.Count); l++)
        {
            models.Append($"<DrawableModels{levels[l]}><Item><RenderMask value=\"255\" /><Flags value=\"0\" /><HasSkin value=\"0\" /><BoneIndex value=\"0\" /><Unknown1 value=\"0\" /><Geometries>");
            foreach (var g in lods[l]) models.Append(Geo(g));
            models.Append($"</Geometries></Item></DrawableModels{levels[l]}>");
            if (l == 0) highTris = tris;
        }
        string V3(string t, float[] c) => $"<{t} x=\"{N(c[0])}\" y=\"{N(c[1])}\" z=\"{N(c[2])}\" />";
        sb.Append($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><Drawable><Name>{name}.#dr</Name><BoundingSphereCenter x=\"0\" y=\"0\" z=\"0\" /><BoundingSphereRadius value=\"{N(rad)}\" />")
          .Append(V3("BoundingBoxMin", min)).Append(V3("BoundingBoxMax", max))
          .Append($"<LodDistHigh value=\"{(lods.Count > 1 ? 5 : 9998)}\" /><LodDistMed value=\"15\" /><LodDistLow value=\"9998\" /><LodDistVlow value=\"9998\" />")
          .Append($"<FlagsHigh value=\"1\" /><FlagsMed value=\"{(lods.Count > 1 ? 1 : 0)}\" /><FlagsLow value=\"{(lods.Count > 2 ? 1 : 0)}\" /><FlagsVlow value=\"0\" /><ShaderGroup><Shaders>");
        foreach (var m in mats)
        {
            if (S(m, "xml") is { } raw)
            {
                // Vorhandenes Material: alles behalten, nur Lackierung und getauschte Texturen ändern
                var x = XElement.Parse(raw);
                foreach (var p in x.Element("Parameters")!.Elements("Item"))
                {
                    var pn = (string)p.Attribute("name");
                    if (pn == "matDiffuseColor" && m["paint"] != null) { p.SetAttributeValue("y", (int)m["paint"]!); p.SetAttributeValue("z", (int)m["paint"]!); }
                    var key = pn switch { "DiffuseSampler" => "diffuse", "BumpSampler" => "bump", "SpecSampler" => "spec", "DirtSampler" => "dirt", _ => null };
                    if (key != null && S(m, key) is { Length: > 0 } t) { if (p.Element("Name") is { } ne) ne.Value = t; else p.Add(new XElement("Name", t)); }
                }
                sb.Append(x.ToString(SaveOptions.DisableFormatting));
            }
            else sb.Append(TireShader(S(m, "diffuse"), S(m, "bump"), S(m, "spec"), S(m, "dirt"), m["paint"] == null ? 5 : (int)m["paint"]!, m["shine"] == null ? 0.45f : (float)m["shine"]!));
        }
        sb.Append("</Shaders></ShaderGroup>").Append(models).Append("<Lights /></Drawable>");
        var ydr = XmlYdr.GetYdr(sb.ToString());

        // Texturen einbetten
        var list = new List<Texture>();
        foreach (var t in spec["textures"]?.AsArray() ?? new JsonArray())
        {
            var to = t!.AsObject(); var tn = S(to, "name").ToLowerInvariant();
            if (list.Any(x => x.Name.Equals(tn, StringComparison.OrdinalIgnoreCase))) continue;
            if (S(to, "from") is { } src)
            {
                var tex = AsYdr(src, q => Textures.TexList(Textures.Open(q))).FirstOrDefault(x => x.Name.Equals(tn, StringComparison.OrdinalIgnoreCase));
                if (tex != null) list.Add(tex);
            }
            else list.Add(Textures.BuildTexture(S(to, "png"), tn, (bool?)to["alpha"] == true ? TextureFormat.D3DFMT_DXT5 : TextureFormat.D3DFMT_DXT1, false));
        }
        var sg = ydr.Drawable.ShaderGroup;
        if (list.Count > 0) { sg.TextureDictionary = new TextureDictionary(); sg.TextureDictionary.BuildFromTextureList(list); }
        foreach (var sh in sg.Shaders?.data_items ?? Array.Empty<ShaderFX>())
            foreach (var p in sh?.ParametersList?.Parameters ?? Array.Empty<ShaderParameter>())
                if (p.Data is TextureBase tb && list.FirstOrDefault(x => x.Name.Equals(tb.Name, StringComparison.OrdinalIgnoreCase)) is { } own) p.Data = own;

        Directory.CreateDirectory(Stream(sessionDir));
        var file = Path.Combine(Stream(sessionDir), name + ".ydr");
        var bytes = ydr.Save();
        LoadCheck(bytes, highTris);
        if (File.Exists(file)) Session.Backup(file, backupDir);
        File.WriteAllBytes(file, bytes);
        return new { file = $"stream/{name}.ydr", size = bytes.Length, triangles = highTris, points = verts, textures = list.Count };
    }

    /// <summary>Sofort zurücklesen: lieber hier ein Fehler als eine kaputte Felge im Spiel.</summary>
    static void LoadCheck(byte[] bytes, int tris)
    {
        var y = new YdrFile();
        y.Load(bytes);
        var n = (y.Drawable?.DrawableModels?.High ?? Array.Empty<DrawableModel>()).SelectMany(m => m.Geometries ?? Array.Empty<DrawableGeometry>()).Sum(g => (long)g.IndicesCount / 3);
        if (n != tris) throw new UserError("Die Felge konnte nicht richtig gespeichert werden.");
    }

    // ================================================================ GTA-Felgen

    public class GtaWheel
    {
        public string Name { get; set; }
        public string Label { get; set; }
        public int Cat { get; set; }
        public float Radius { get; set; }
        public bool Rear { get; set; }
        public string Variation { get; set; }
        public string Archive { get; set; }
        public string Path { get; set; }
    }
    public class GtaCatalog
    {
        public string GtaPath { get; set; }
        public List<GtaWheel> Items { get; set; } = new();
        public List<string[]> Shared { get; set; } = new();   // vehshare.ytd: Archiv, Pfad
    }
    static GtaCatalog catalog;
    static GtaCatalog Load(string cacheFile)
    {
        if (catalog != null) return catalog;
        try { return catalog = File.Exists(cacheFile) ? JsonSerializer.Deserialize<GtaCatalog>(File.ReadAllText(cacheFile), Program.JsonOpts) : null; } catch { return null; }
    }

    static readonly Regex WheelFile = new(@"wheels\w*_mods\.rpf\\(wheel_[\w]+)\.ydr$", RegexOptions.IgnoreCase);

    public static object Catalog(string gtaPath, string cacheFile, bool build)
    {
        var c = Load(cacheFile);
        if (c != null && string.Equals(c.GtaPath, gtaPath, StringComparison.OrdinalIgnoreCase)) return new { built = true, items = c.Items, categories = Categories };
        if (!build) return new { built = false, items = Array.Empty<object>(), categories = Categories };
        Freemode.RequireGta(gtaPath);
        c = new GtaCatalog { GtaPath = gtaPath };
        var files = new Dictionary<string, (string archive, string path)>(StringComparer.OrdinalIgnoreCase);
        var de = new Dictionary<uint, string>(); var en = new Dictionary<uint, string>();
        var info = new Dictionary<uint, (int cat, string label, float rad, bool rear, uint var)>();
        var archives = Props.GameArchives(gtaPath);
        int i = 0;
        foreach (var a in archives)
        {
            Program.Progress($"GTA-Felgen werden gesucht ({++i}/{archives.Count}) …", (int)(95.0 * i / archives.Count));
            RpfFile rpf;
            try { rpf = Props.Archive(a); } catch { continue; }
            foreach (var (owner, fe) in Props.Walk(rpf))
            {
                var n = fe.Name.ToLowerInvariant();
                try
                {
                    if (WheelFile.Match(fe.Path) is { Success: true } m) files[m.Groups[1].Value.ToLowerInvariant()] = (a, fe.Path.Replace('\\', '/'));
                    else if (n == "vehshare.ytd") c.Shared.Add(new[] { a, fe.Path.Replace('\\', '/') });
                    else if (n is "carcols.ymt" or "carcols.meta") Collect(owner.ExtractFile(fe), fe, info);
                    else if (n.EndsWith(".gxt2"))
                    {
                        var p = fe.Path.ToLowerInvariant();
                        var target = p.Contains("german") ? de : p.Contains("american") ? en : null;
                        if (target == null) continue;
                        var g = new Gxt2File();
                        g.Load(owner.ExtractFile(fe), fe);
                        foreach (var e in g.TextEntries ?? Array.Empty<Gxt2Entry>()) target[e.Hash] = e.Text;
                    }
                }
                catch (Exception ex) { Program.Log($"Felgen {fe.Path}: {ex.Message}"); }
            }
        }
        var byHash = files.Keys.ToDictionary(k => JenkHash.GenHash(k), k => k);
        string Text(string l)
        {
            var h = JenkHash.GenHash((l ?? "").ToLowerInvariant());
            return de.TryGetValue(h, out var t) && !string.IsNullOrWhiteSpace(t) ? t : en.TryGetValue(h, out t) && !string.IsNullOrWhiteSpace(t) ? t : null;
        }
        foreach (var (h, x) in info)
        {
            if (!byHash.TryGetValue(h, out var n)) continue;
            c.Items.Add(new GtaWheel { Name = n, Label = Text(x.label) ?? x.label, Cat = x.cat, Radius = x.rad, Rear = x.rear, Archive = files[n].archive, Path = files[n].path, Variation = x.var != 0 && byHash.TryGetValue(x.var, out var vn) ? vn : null });
        }
        if (c.Items.Count == 0) throw new UserError("In deiner GTA-Installation wurden keine Felgen gefunden.");
        c.Items = c.Items.OrderBy(x => x.Cat).ThenBy(x => x.Label, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Name).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        File.WriteAllText(cacheFile, JsonSerializer.Serialize(c, Program.JsonOpts));
        catalog = c;
        Program.Progress("Fertig.", 100);
        return new { built = true, items = c.Items, categories = Categories };
    }

    static uint HashOf(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        s = s.Trim();
        if (s.StartsWith("hash_", StringComparison.OrdinalIgnoreCase) && uint.TryParse(s[5..], NumberStyles.HexNumber, null, out var h)) return h;
        return JenkHash.GenHash(s.ToLowerInvariant());
    }

    static void Collect(byte[] data, RpfFileEntry fe, Dictionary<uint, (int cat, string label, float rad, bool rear, uint var)> info)
    {
        if (data == null || data.Length < 16) return;
        string xml;
        if (data[0] == 'P' && data[1] == 'S' && data[2] == 'I' && data[3] == 'N') { var y = new YmtFile(); y.Load(data, fe); xml = MetaXml.GetXml(y, out _); }
        else if (data[0] == 'R' && data[1] == 'B' && data[2] == 'F') { var r = new RbfFile(); r.Load(data); xml = RbfXml.GetXml(r); }
        else xml = Encoding.UTF8.GetString(data);
        if (string.IsNullOrEmpty(xml) || !xml.Contains("<Wheels")) return;
        foreach (var (cat, it) in Entries(MetaData.ParseXml(xml)))
            info[HashOf((string)it.Element("wheelName"))] = (cat, ((string)it.Element("modShopLabel"))?.Trim(), F((string)it.Element("rimRadius")?.Attribute("value")), ((string)it.Element("rear")?.Attribute("value")) == "true", HashOf((string)it.Element("wheelVariation")));
    }

    static IEnumerable<(int cat, XElement item)> Entries(XDocument d)
    {
        int k = 0;
        foreach (var c in d?.Root?.Element("Wheels")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            foreach (var it in c.Elements("Item")) if (!string.IsNullOrWhiteSpace((string)it.Element("wheelName"))) yield return (k, it);
            k++;
        }
    }

    /// <summary>GTA-Felge und die gemeinsamen Reifen-Texturen auspacken (bleibt im Zwischenspeicher).</summary>
    public static object Fetch(string gtaPath, string cacheFile, string cacheDir, string name)
    {
        Directory.CreateDirectory(cacheDir);
        var share = Path.Combine(cacheDir, "vehshare.ytd");
        var c = Load(cacheFile);
        if (c != null && !File.Exists(share) && c.Shared.Count > 0 && Keys.Loaded)
        {
            // die größte Fassung enthält alle Texturen
            byte[] best = null;
            foreach (var s in c.Shared) { try { var (o, fe) = Props.Find(s[0], s[1]); var d = fe == null ? null : Freemode.Extract(o, fe); if (d != null && d.Length > (best?.Length ?? 0)) best = d; } catch { /* nächste */ } }
            if (best != null) Put(share, best);
        }
        string file = null;
        if (!string.IsNullOrEmpty(name))
        {
            var w = c?.Items.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new UserError($"Die GTA-Felge „{name}“ wurde nicht gefunden.");
            file = Path.Combine(cacheDir, w.Name + ".ydr");
            if (!File.Exists(file))
            {
                Freemode.RequireGta(gtaPath);
                var (o, fe) = Props.Find(w.Archive, w.Path);
                var d = fe == null ? null : Freemode.Extract(o, fe);
                Put(file, d ?? throw new UserError($"Die GTA-Felge „{name}“ konnte nicht gelesen werden."));
            }
        }
        return new { file, share = File.Exists(share) ? share : null };
    }

    /// <summary>Erst vollständig schreiben, dann umbenennen – so bleibt nie eine halbe Datei im Zwischenspeicher.</summary>
    static void Put(string file, byte[] data)
    {
        var part = $"{file}.{Environment.ProcessId}.tmp";
        File.WriteAllBytes(part, data);
        File.Move(part, file, true);
    }

    // ================================================================ Paket

    static JsonObject Notes(string s)
    {
        var f = NotesFile(s);
        if (!File.Exists(f) && Session.FindOriginal(s)?.Dir is { } dir && File.Exists(Path.Combine(dir, "felgen.json")))
        {
            // Mit diesem Tool gebautes Paket: Regler, Vorlagen und Bilder wieder mitnehmen
            File.Copy(Path.Combine(dir, "felgen.json"), f);
            if (Directory.Exists(Path.Combine(dir, "felgen"))) CopyDir(Path.Combine(dir, "felgen"), Path.Combine(s, "felgen"));
        }
        try { return File.Exists(f) ? JsonNode.Parse(File.ReadAllText(f)) as JsonObject ?? new() : new(); } catch { return new(); }
    }
    static void SaveNotes(string s, JsonObject n) => File.WriteAllText(NotesFile(s), n.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
    static void CopyDir(string a, string b)
    {
        foreach (var f in Directory.EnumerateFiles(a, "*", SearchOption.AllDirectories))
        {
            var t = Path.Combine(b, Path.GetRelativePath(a, f));
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            File.Copy(f, t, true);
        }
    }

    static string CheckName(string name)
    {
        name = Regex.Replace((name ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9_]+", "_").Trim('_');
        if (name.Length == 0) throw new UserError("Bitte einen Namen für die Felge eingeben.");
        if (name.Length > 40) throw new UserError("Der Name ist zu lang (höchstens 40 Zeichen).");
        return name;
    }

    static IEnumerable<(string file, XDocument doc)> Metas(string s)
    {
        var d = Path.Combine(s, "data");
        if (!Directory.Exists(d)) yield break;
        foreach (var f in Directory.GetFiles(d, "*", SearchOption.AllDirectories).OrderBy(x => x))
        {
            XDocument x = null;
            try { if (f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) x = MetaData.LoadXml(f); } catch { /* defekte Datei */ }
            if (x?.Root?.Name.LocalName == "CVehicleModelInfoVarGlobal") yield return (f, x);
        }
    }

    public static object Analyze(string sessionDir, string cacheFile)
    {
        var notes = Notes(sessionDir);
        var gta = Load(cacheFile)?.Items.ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase) ?? new(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var entries = new Dictionary<string, (int cat, string label, float rad, bool rear)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, doc) in Metas(sessionDir))
            foreach (var (cat, it) in Entries(doc))
                entries.TryAdd(((string)it.Element("wheelName")).Trim(), (cat, ((string)it.Element("modShopLabel"))?.Trim(), F((string)it.Element("rimRadius")?.Attribute("value")), ((string)it.Element("rear")?.Attribute("value")) == "true"));
        var wheels = new List<object>();
        var ydrs = Directory.Exists(Stream(sessionDir)) ? Directory.GetFiles(Stream(sessionDir), "*.ydr").OrderBy(x => x).ToList() : new List<string>();
        foreach (var f in ydrs)
        {
            var n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
            var note = notes[n] as JsonObject;
            var known = entries.TryGetValue(n, out var e);
            if (!known && note == null && !n.Contains("wheel") && !gta.ContainsKey(n) && !LooksLikeWheel(f)) { warnings.Add($"{n}.ydr ist keine Felge und bleibt unverändert im Paket."); continue; }
            gta.TryGetValue(n, out var orig);
            wheels.Add(new
            {
                name = n, file = $"stream/{n}.ydr", size = new FileInfo(f).Length, encrypted = Session.IsEncrypted(sessionDir, $"stream/{n}.ydr"),
                label = (string)note?["label"] ?? (known ? e.label : orig?.Label) ?? n, cat = known ? e.cat : orig?.Cat ?? 0, radius = known ? e.rad : orig?.Radius ?? 0,
                addon = known, replaces = !known && (orig != null || (gta.Count == 0 && Regex.IsMatch(n, "^wheel"))) ? n : null, note,
            });
        }
        foreach (var k in entries.Keys.Where(k => !ydrs.Any(f => Path.GetFileNameWithoutExtension(f).Equals(k, StringComparison.OrdinalIgnoreCase))))
            warnings.Add($"Für „{k}“ steht ein Eintrag in der carcols.meta, aber das Modell fehlt.");
        return new { wheels, warnings, categories = Categories };
    }

    /// <summary>Eintrag in der carcols.meta setzen (cat ≥ 0) oder entfernen (cat &lt; 0).</summary>
    static void SetEntry(string s, string name, int cat, string label, float radius, string backupDir)
    {
        string target = null; XDocument tdoc = null;
        foreach (var (f, doc) in Metas(s))
        {
            var mine = Entries(doc).Where(x => ((string)x.item.Element("wheelName")).Trim().Equals(name, StringComparison.OrdinalIgnoreCase)).Select(x => x.item).ToList();
            if (mine.Count == 0) continue;
            mine.ForEach(x => x.Remove());
            Session.Backup(f, backupDir);
            doc.Save(f);
            (target, tdoc) = (f, doc);
        }
        if (cat < 0) return;
        // Hat das Paket schon eine Felgenliste, kommt der Eintrag dort hinein – eine zweite Datei könnte sie beim Zusammenführen überschreiben
        if (tdoc == null) foreach (var (f, doc) in Metas(s)) if (doc.Root!.Element("Wheels") != null) { Session.Backup(f, backupDir); (target, tdoc) = (f, doc); break; }
        if (tdoc == null)
        {
            target = Path.Combine(s, "data", "felgen", "carcols.meta");
            tdoc = File.Exists(target) ? MetaData.LoadXml(target) : new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement("CVehicleModelInfoVarGlobal", new XElement("Wheels")));
        }
        var w = tdoc.Root!.Element("Wheels");
        if (w == null) tdoc.Root.Add(w = new XElement("Wheels"));
        while (w.Elements("Item").Count() < Categories.Length) w.Add(new XElement("Item"));
        XElement It(bool rear) => new("Item", new XElement("wheelName", name), new XElement("wheelVariation"), new XElement("modShopLabel", label),
            new XElement("rimRadius", new XAttribute("value", radius.ToString("0.000000", Inv))), new XElement("rear", new XAttribute("value", rear ? "true" : "false")));
        var c = w.Elements("Item").ElementAt(cat);
        c.Add(It(false));
        if (cat == 6) c.Add(It(true));   // Motorräder: Vorder- und Hinterrad sind getrennte Listen
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var wr = XmlWriter.Create(target, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) });
        tdoc.Save(wr);
    }

    static string LabelKey(string name) => "GT_" + name.ToUpperInvariant();

    /// <summary>Name, Kategorie, Radius und Regler speichern. replace = GTA-Felge ersetzen (dann kein Eintrag nötig).</summary>
    public static object Save(string sessionDir, string name, string label, int cat, float radius, bool replace, string recipe, string backupDir)
    {
        name = CheckName(name);
        cat = Math.Clamp(cat, 0, Categories.Length - 1);
        SetEntry(sessionDir, name, replace ? -1 : cat, LabelKey(name), Math.Clamp(radius, 0.2f, 0.47f), backupDir);
        var n = Notes(sessionDir);
        var note = n[name] as JsonObject ?? new JsonObject();
        note["label"] = string.IsNullOrWhiteSpace(label) ? name : label.Trim();
        note["cat"] = cat;
        if (!string.IsNullOrEmpty(recipe)) note["recipe"] = JsonNode.Parse(recipe);
        n[name] = note.Parent == null ? note : note.DeepClone();
        SaveNotes(sessionDir, n);
        return new { name };
    }

    /// <summary>Datei (Vorlage, Bild, 3D-Modell) in den Arbeitsordner der Felge legen, damit sie mit dem Paket erhalten bleibt.</summary>
    public static object Keep(string sessionDir, string name, string file, string asName)
    {
        name = CheckName(name);
        if (!File.Exists(file)) throw new UserError($"Datei nicht gefunden: {Path.GetFileName(file)}");
        var dir = WorkDir(sessionDir, name);
        Directory.CreateDirectory(dir);
        if (string.IsNullOrEmpty(asName)) asName = Path.GetFileName(file);
        var ext = new string(Path.GetExtension(asName).ToLowerInvariant().Where(c => c == '.' || char.IsAsciiLetterOrDigit(c)).ToArray());
        var t = Path.Combine(dir, Textures.Safe(Path.GetFileNameWithoutExtension(asName)) + ext);
        if (!Path.GetFullPath(t).Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)) File.Copy(file, t, true);
        return new { file = Path.GetRelativePath(sessionDir, t).Replace('\\', '/') };
    }

    static bool Exists(string s, string name) => File.Exists(Path.Combine(Stream(s), name + ".ydr"));

    public static object Free(string sessionDir, string name)
    {
        name = CheckName(name);
        var n = name;
        for (int k = 2; Exists(sessionDir, n); k++) n = $"{name}_{k}";
        return new { name = n };
    }

    public static object Rename(string sessionDir, string name, string newName, string backupDir)
    {
        newName = CheckName(newName);
        if (newName == name) return new { name };
        if (Exists(sessionDir, newName)) throw new UserError($"„{newName}“ gibt es in diesem Paket schon.");
        string s = Stream(sessionDir), from = Path.Combine(s, name + ".ydr");
        Session.Backup(from, backupDir);
        File.Move(from, Path.Combine(s, newName + ".ydr"));
        var e = Metas(sessionDir).SelectMany(m => Entries(m.doc)).FirstOrDefault(x => ((string)x.item.Element("wheelName")).Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
        if (e.item != null)
        {
            var rad = F((string)e.item.Element("rimRadius")?.Attribute("value")); var lab = ((string)e.item.Element("modShopLabel"))?.Trim();
            SetEntry(sessionDir, name, -1, null, 0, backupDir);
            SetEntry(sessionDir, newName, e.cat, lab == LabelKey(name) ? LabelKey(newName) : lab, rad, backupDir);
        }
        var n = Notes(sessionDir);
        if (n[name] is { } note)
        {
            var txt = note.ToJsonString().Replace($"felgen/{name}/", $"felgen/{newName}/");
            n.Remove(name); n[newName] = JsonNode.Parse(txt);
            if (Directory.Exists(WorkDir(sessionDir, name))) { Textures.TryDelete(WorkDir(sessionDir, newName)); Directory.Move(WorkDir(sessionDir, name), WorkDir(sessionDir, newName)); }
        }
        SaveNotes(sessionDir, n);
        return new { name = newName };
    }

    public static object Delete(string sessionDir, string name, string backupDir)
    {
        var f = Path.Combine(Stream(sessionDir), name + ".ydr");
        if (File.Exists(f)) { Session.Backup(f, backupDir); File.Delete(f); }
        SetEntry(sessionDir, name, -1, null, 0, backupDir);
        var n = Notes(sessionDir);
        n.Remove(name);
        SaveNotes(sessionDir, n);
        Textures.TryDelete(WorkDir(sessionDir, name));
        return new { ok = true };
    }

    // ================================================================ Export

    internal const string LuaFile = "felgen.lua";

    public static object Export(string sessionDir, string outDir, string resourceName, bool testCommand)
    {
        var res = Path.Combine(outDir, ExportMerge.ResName(string.IsNullOrWhiteSpace(resourceName) ? "felgen" : resourceName));
        var r = FiveMExport.Export(sessionDir, outDir, Path.GetFileName(res));
        var warnings = (List<string>)r.GetType().GetProperty("warnings")?.GetValue(r) ?? new List<string>();
        var notes = Notes(sessionDir);
        // Anzeigenamen und Einträge
        var rows = new List<(string name, string key, string text, int cat)>();
        foreach (var (_, doc) in Metas(sessionDir))
            foreach (var (cat, it) in Entries(doc))
            {
                var n = ((string)it.Element("wheelName")).Trim().ToLowerInvariant();
                if (rows.Any(x => x.name == n)) continue;
                rows.Add((n, ((string)it.Element("modShopLabel"))?.Trim() ?? "", (string)(notes[n] as JsonObject)?["label"] ?? n, cat));
            }
        var replaced = Directory.GetFiles(Stream(sessionDir), "*.ydr").Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()).Where(n => rows.All(x => x.name != n)).OrderBy(x => x).ToList();
        var fx = Path.Combine(res, "fxmanifest.lua");
        var own = rows.Where(x => notes[x.name] != null).ToList();
        if (own.Count > 0 || (testCommand && rows.Count > 0))
        {
            string Q(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", " ").Replace("~", "") + "'";
            var lua = new StringBuilder("-- Namen der Felgen im Tuning-Menü (erstellt mit dem GTA Tool)\nlocal felgen = {\n");
            foreach (var x in rows) lua.Append($"    {{ name = {Q(x.name)}, label = {Q(x.key)}, text = {Q(x.text)}, typ = {x.cat}, eigen = {(notes[x.name] != null ? "true" : "false")} }},\n");
            lua.Append("}\n\nCreateThread(function()\n    for _, f in ipairs(felgen) do\n        if f.eigen then AddTextEntry(f.label, f.text) end\n    end\nend)\n");
            if (testCommand) lua.Append(TestLua);
            File.WriteAllText(Path.Combine(res, LuaFile), lua.ToString(), new UTF8Encoding(false));
            File.AppendAllText(fx, $"\nclient_script '{LuaFile}'\n");
        }
        // Damit man die Felgen später im Tool weiter bearbeiten kann (wird nicht an die Spieler geschickt)
        var names = Directory.GetFiles(Stream(sessionDir), "*.ydr").Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()).ToHashSet();
        foreach (var k in notes.Select(x => x.Key).ToList()) if (!names.Contains(k)) notes.Remove(k);
        if (notes.Count > 0)
        {
            File.WriteAllText(Path.Combine(res, "felgen.json"), notes.ToJsonString());
            foreach (var k in notes.Select(x => x.Key)) if (Directory.Exists(WorkDir(sessionDir, k))) CopyDir(WorkDir(sessionDir, k), Path.Combine(res, "felgen", k));
        }
        var rd = new StringBuilder();
        rd.AppendLine($"Resource „{Path.GetFileName(res)}“ – erstellt mit dem GTA Tool am {DateTime.Now:dd.MM.yyyy HH:mm}").AppendLine();
        rd.AppendLine("Installation:").AppendLine($"  1. Den Ordner „{Path.GetFileName(res)}“ in den resources-Ordner des Servers kopieren.").AppendLine($"  2. In der server.cfg eintragen:  ensure {Path.GetFileName(res)}").AppendLine();
        if (rows.Count > 0)
        {
            rd.AppendLine("Zusätzliche Felgen (im Tuning-Menü unter der Kategorie):");
            foreach (var g in rows.GroupBy(x => x.cat).OrderBy(g => g.Key)) { rd.AppendLine($"  {(g.Key < Categories.Length ? Categories[g.Key] : "Kategorie " + g.Key)}"); foreach (var x in g) rd.AppendLine($"    {x.text}  ({x.name})"); }
            rd.AppendLine();
        }
        if (replaced.Count > 0) { rd.AppendLine("Ersetzte GTA-Felgen:"); foreach (var x in replaced) rd.AppendLine($"  {x}"); rd.AppendLine(); }
        if (testCommand && rows.Count > 0) rd.AppendLine("Test im Spiel: ins Auto setzen, dann F8-Konsole oder Chat:").AppendLine("  /felge           nächste Felge aus diesem Paket").AppendLine("  /felge <name>    bestimmte Felge");
        File.WriteAllText(Path.Combine(res, "LIESMICH.txt"), rd.ToString(), new UTF8Encoding(true));
        return new { folder = res, files = names.Count, added = rows.Count, replaced = replaced.Count, warnings };
    }

    const string TestLua = """

-- Test-Befehl:  /felge  = nächste Felge,  /felge <name>  = bestimmte Felge
local nr = 0
local function anbauen(f)
    local auto = GetVehiclePedIsIn(PlayerPedId(), false)
    if auto == 0 then print('Bitte zuerst in ein Fahrzeug setzen.') return end
    SetVehicleModKit(auto, 0)
    SetVehicleWheelType(auto, f.typ)
    for i = 0, GetNumVehicleMods(auto, 23) - 1 do
        if GetModTextLabel(auto, 23, i) == f.label then
            SetVehicleMod(auto, 23, i, false)
            if f.typ == 6 then SetVehicleMod(auto, 24, i, false) end
            print(('Felge „%s“ (%s) angebaut.'):format(f.text, f.name))
            return
        end
    end
    print(('Felge „%s“ wurde nicht gefunden. Läuft die Resource und passt das Fahrzeug (Motorrad/Auto)?'):format(f.name))
end

RegisterCommand('felge', function(_, args)
    if args[1] then
        for _, f in ipairs(felgen) do if f.name == args[1]:lower() then anbauen(f) return end end
        print('Diese Felge gibt es in dem Paket nicht.')
        return
    end
    nr = nr % #felgen + 1
    anbauen(felgen[nr])
end, false)
""";
}
