using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Materialien auf einen Shader mit Normal-/Glanz-/Höhen-Map umstellen – ohne Blender.
/// Die Vorlagen (Parameter-Reihenfolge, Standardwerte, Vertex-Format je Shader) stammen aus den Original-GTA-Modellen
/// (einmalig mit <see cref="Harvest"/> ausgelesen und als shader_templates.json mitgeliefert).
/// Fehlende Vertex-Daten (z. B. Tangenten für Normal-Maps) werden berechnet.
/// </summary>
public static class ShaderUpgrade
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public class Param
    {
        public uint H { get; set; }          // Parameter-Hash
        public int T { get; set; }           // 0 = Textur, 1 = Vektor, >1 = Array (Anzahl)
        public float[] V { get; set; }       // Vektor oder Array (je 4 Werte)
    }

    public class Template
    {
        public string Name { get; set; }
        public uint Hash { get; set; }
        public uint File { get; set; }
        public int Bucket { get; set; }
        public List<Param> Params { get; set; } = new();
        public uint Flags { get; set; }       // Vertex-Komponenten
        public ulong Types { get; set; }      // Vertex-Formate
        public int Count { get; set; }        // wie oft in GTA gefunden
    }

    // ================================================================== Vorlagen aus GTA auslesen (Entwicklung)

    /// <summary>Alle Shader-Vorlagen aus den GTA-Archiven sammeln (je Shader die häufigste Vertex-Variante).</summary>
    public static object Harvest(string gtaPath, string outFile, int maxMinutes)
    {
        var names = ShaderNames();
        var found = new Dictionary<uint, Template>();
        var layouts = new Dictionary<uint, Dictionary<(uint, ulong), int>>();
        var until = DateTime.Now.AddMinutes(Math.Max(1, maxMinutes));
        int files = 0;
        foreach (var a in Props.GameArchives(gtaPath))
        {
            if (DateTime.Now > until) break;
            RpfFile rpf;
            try { rpf = Props.Archive(a); } catch { continue; }
            foreach (var (owner, fe) in Props.Walk(rpf))
            {
                if (DateTime.Now > until) break;
                var n = fe.Name.ToLowerInvariant();
                if (!(n.EndsWith(".ydr") || n.EndsWith(".yft") || n.EndsWith(".ydd"))) continue;
                try
                {
                    var data = owner.ExtractFile(fe);
                    if (data == null) continue;
                    var drawables = new List<DrawableBase>();
                    if (n.EndsWith(".ydr")) { var y = new YdrFile(); y.Load(data, fe); if (y.Drawable != null) drawables.Add(y.Drawable); }
                    else if (n.EndsWith(".yft")) { var y = new YftFile(); y.Load(data, fe); if (y.Fragment?.Drawable != null) drawables.Add(y.Fragment.Drawable); }
                    else { var y = new YddFile(); y.Load(data, fe); if (y.Drawables != null) drawables.AddRange(y.Drawables); }
                    files++;
                    foreach (var d in drawables) Collect(d, found, layouts, names);
                }
                catch { }
                if (files % 500 == 0) Program.Progress($"{Path.GetFileName(a)}: {files} Dateien, {found.Count} Shader …");
            }
        }
        foreach (var (h, t) in found)
            if (layouts.TryGetValue(h, out var l) && l.Count > 0)
            {
                var best = l.OrderByDescending(x => x.Value).First().Key;
                t.Flags = best.Item1; t.Types = best.Item2;
            }
        var list = found.Values.OrderBy(t => t.Name ?? "~" + t.Hash.ToString("X8")).ToList();
        File.WriteAllText(outFile, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = false }));
        return new { files, shaders = list.Count, named = list.Count(t => t.Name != null), missing = names.Values.Where(x => !list.Any(t => t.Name == x)).ToList() };
    }

    static void Collect(DrawableBase d, Dictionary<uint, Template> found, Dictionary<uint, Dictionary<(uint, ulong), int>> layouts, Dictionary<uint, string> names)
    {
        var shaders = d.ShaderGroup?.Shaders?.data_items;
        if (shaders == null) return;
        foreach (var sh in shaders)
        {
            if (sh?.ParametersList?.Parameters == null) continue;
            uint h = sh.Name.Hash;
            if (found.TryGetValue(h, out var ex)) { ex.Count++; continue; }
            var t = new Template { Hash = h, File = sh.FileName.Hash, Bucket = sh.RenderBucket, Name = names.TryGetValue(h, out var nm) ? nm : null, Count = 1 };
            var ps = sh.ParametersList.Parameters; var hs = sh.ParametersList.Hashes;
            for (int i = 0; i < ps.Length; i++)
            {
                var p = new Param { H = (uint)hs[i], T = ps[i].DataType };
                if (ps[i].Data is Vector4 v) p.V = new[] { v.X, v.Y, v.Z, v.W };
                else if (ps[i].Data is Vector4[] arr) p.V = arr.SelectMany(x => new[] { x.X, x.Y, x.Z, x.W }).ToArray();
                t.Params.Add(p);
            }
            found[h] = t;
        }
        foreach (var m in d.AllModels ?? Array.Empty<DrawableModel>())
            foreach (var g in m?.Geometries ?? Array.Empty<DrawableGeometry>())
            {
                if (g?.VertexData?.Info == null || g.ShaderID >= shaders.Length) continue;
                var sh = shaders[g.ShaderID];
                if (sh == null) continue;
                if (!layouts.TryGetValue(sh.Name.Hash, out var l)) layouts[sh.Name.Hash] = l = new();
                var key = (g.VertexData.Info.Flags, (ulong)g.VertexData.Info.Types);
                l[key] = l.TryGetValue(key, out var c) ? c + 1 : 1;
            }
    }

    /// <summary>Hash → Shader-Name (aus der Shader-Liste von CodeWalker).</summary>
    static Dictionary<uint, string> ShaderNames()
    {
        var res = new Dictionary<uint, string>();
        var path = Path.Combine(AppContext.BaseDirectory, "ShadersGen9Conversion.xml");
        if (!System.IO.File.Exists(path)) return res;
        foreach (var n in XDocument.Load(path).Root.Elements("Item").Select(e => (string)e.Element("Name")).Where(x => !string.IsNullOrEmpty(x)))
            res[JenkHash.GenHash(n.ToLowerInvariant())] = n;
        return res;
    }

    // ================================================================== Vorlagen laden

    static List<Template> templates;
    internal static List<Template> Templates()
    {
        if (templates != null) return templates;
        using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("GtaBackend.shader_templates.json");
        templates = st == null ? new List<Template>() : JsonSerializer.Deserialize<List<Template>>(st) ?? new List<Template>();
        return templates;
    }

    internal static uint H(string s) => JenkHash.GenHash(s.ToLowerInvariant());
    public static readonly uint Diffuse = H("DiffuseSampler"), Bump = H("BumpSampler"), Spec = H("SpecSampler"), Height = H("HeightSampler");

    static Dictionary<uint, string> nameByHash;
    /// <summary>Shader-Name zum Hash (nur Shader, die in den Vorlagen vorkommen), sonst null.</summary>
    internal static string NameOf(uint hash)
    {
        nameByHash ??= Templates().Where(t => t.Name != null).GroupBy(t => t.Hash).ToDictionary(g => g.Key, g => g.First().Name);
        return nameByHash.GetValueOrDefault(hash);
    }

    // Familien, in die nur gewechselt wird, wenn das Material schon dazugehört
    static readonly HashSet<string> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        "vehicle", "weapon", "ped", "cloth", "trees", "terrain", "grass", "water", "glass", "cutout", "mirror", "decal",
        "parallax", "cable", "clouds", "sky", "minimap", "radar", "ptfx", "silhouettelayer", "distance", "albedo", "blend",
        "batch", "tnt", "um", "wrinkle", "palette", "dpm", "cubemap", "reflect", "detail", "wet", "lod", "fur", "enveff",
    };
    // Diese Modelle funktionieren nur mit Shadern ihrer eigenen Familie (Knochen, Tönung, Lack …) – nie auf einen Welt-Shader wechseln
    static readonly string[] Bound = { "vehicle", "weapon", "ped", "cloth" };
    static readonly HashSet<string> Neutral = new(StringComparer.OrdinalIgnoreCase) { "default", "normal", "spec", "diffspec", "pxm" };

    /// <summary>Passenden Ziel-Shader wählen: hat alle benötigten Map-Plätze und ist dem jetzigen Shader möglichst ähnlich.</summary>
    static Template Pick(uint curHash, HashSet<uint> curParams, HashSet<uint> need)
    {
        var names = Templates().Where(t => t.Name != null).ToDictionary(t => t.Hash, t => t.Name);
        names.TryGetValue(curHash, out var curName);
        var curTok = (curName ?? "default").Split('_').Where(x => !Neutral.Contains(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Template best = null; int bestScore = int.MaxValue;
        foreach (var t in Templates())
        {
            if (t.Name == null || t.Flags == 0) continue;
            var tp = t.Params.Select(p => p.H).ToHashSet();
            if (!tp.Contains(Diffuse) || !need.All(tp.Contains)) continue;
            var tok = t.Name.Split('_').ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (tok.Any(x => Families.Contains(x) && !curTok.Contains(x))) continue;
            if (Bound.Any(x => curTok.Contains(x) && !tok.Contains(x))) continue;
            int score = 0;
            score += 100 * curTok.Count(x => !tok.Contains(x));                       // Eigenschaft ginge verloren (z. B. emissive)
            score += 10 * tok.Count(x => !curTok.Contains(x) && !Neutral.Contains(x)); // zusätzliche Eigenschaft
            score += 5 * curParams.Count(h => !tp.Contains(h));
            score += tp.Count(h => !curParams.Contains(h));
            if (score < bestScore || (score == bestScore && t.Count > best.Count)) { best = t; bestScore = score; }
        }
        return best;
    }

    // ================================================================== Modell umstellen

    internal class ModelDoc
    {
        public string File, Ext, Dir;
        public XDocument X;
    }

    internal static ModelDoc LoadDoc(string file, string dir)
    {
        var data = System.IO.File.ReadAllBytes(file);
        var ext = Path.GetExtension(file).ToLowerInvariant();
        Textures.TryDelete(dir);
        Directory.CreateDirectory(dir);
        string xml;
        switch (ext)
        {
            case ".ydr": { var y = new YdrFile(); y.Load(data); xml = YdrXml.GetXml(y, dir); break; }
            case ".yft": { var y = new YftFile(); y.Load(data); xml = YftXml.GetXml(y, dir); break; }
            case ".ydd": { var y = new YddFile(); y.Load(data); xml = YddXml.GetXml(y, dir); break; }
            default: throw new UserError("Nur .ydr, .yft und .ydd können umgestellt werden.");
        }
        var d = new ModelDoc { File = file, Ext = ext, Dir = dir, X = XDocument.Parse(xml) };
        FixParamNames(d.X);
        return d;
    }

    internal static byte[] SaveDoc(ModelDoc d)
    {
        var xml = d.X.ToString();
        byte[] bytes = d.Ext switch
        {
            ".ydr" => XmlYdr.GetYdr(xml, d.Dir).Save(),
            ".yft" => XmlYft.GetYft(xml, d.Dir).Save(),
            _ => XmlYdd.GetYdd(xml, d.Dir).Save(),
        };
        if (bytes == null || bytes.Length < 16) throw new UserError("Das Modell konnte nicht gespeichert werden.");
        return bytes;
    }

    /// <summary>CodeWalker schreibt unbekannte Parameter als Zahl – beim Einlesen ginge der Hash verloren. Als hash_XXXXXXXX schreiben.</summary>
    internal static void FixParamNames(XDocument x)
    {
        foreach (var it in x.Descendants("Parameters").Elements("Item"))
        {
            var n = (string)it.Attribute("name");
            if (n != null && n.Length > 0 && n.All(char.IsDigit) && uint.TryParse(n, out var h))
                it.SetAttributeValue("name", "hash_" + h.ToString("X8"));
        }
    }

    internal static uint ParamHash(XElement it) => NameHash((string)it.Attribute("name"));

    internal static uint NameHash(string n) => string.IsNullOrEmpty(n) ? 0 : n.StartsWith("hash_", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt32(n[5..], 16) : H(n);

    /// <summary>
    /// Materialien mit einer der Farbtexturen auf einen Shader mit den benötigten Map-Plätzen umstellen.
    /// Liefert je umgestelltem Material „alt → neu“ und die Liste nicht möglicher Fälle.
    /// </summary>
    public static (List<string> changed, List<string> failed) Upgrade(string file, ICollection<string> diffNames, HashSet<uint> need, string backupDir)
    {
        var changed = new List<string>(); var failed = new List<string>();
        if (Templates().Count == 0) { failed.Add("Shader-Vorlagen fehlen"); return (changed, failed); }
        var d = LoadDoc(file, Path.Combine(Textures.TempDir(), "shader_" + Guid.NewGuid().ToString("N")[..8]));
        try
        {
            var names = Templates().Where(t => t.Name != null).ToDictionary(t => t.Hash, t => t.Name);
            foreach (var sg in d.X.Descendants("ShaderGroup").ToList())
            {
                var drawable = sg.Parent;
                var shaders = sg.Element("Shaders")?.Elements("Item").ToList() ?? new List<XElement>();
                for (int i = 0; i < shaders.Count; i++)
                {
                    var sh = shaders[i];
                    var ps = sh.Element("Parameters")?.Elements("Item").ToList() ?? new List<XElement>();
                    var diff = ps.FirstOrDefault(p => ParamHash(p) == Diffuse)?.Element("Name")?.Value;
                    if (diff == null || !diffNames.Contains(diff, StringComparer.OrdinalIgnoreCase)) continue;
                    var cur = ps.Select(ParamHash).ToHashSet();
                    if (need.All(cur.Contains)) continue;
                    var curHash = NameHash(sh.Element("Name")?.Value);
                    var want = need.Union(cur.Where(c => c == Bump || c == Spec || c == Height)).ToHashSet();
                    var t = Pick(curHash, cur, want);
                    var curLabel = names.TryGetValue(curHash, out var cn) ? cn : sh.Element("Name")?.Value;
                    if (t == null && want.Contains(Height) && !cur.Contains(Height))
                    {
                        // Höhen-Maps gibt es nur für wenige Materialien → wenigstens Normal- und Glanz-Map ermöglichen
                        want.Remove(Height);
                        if (want.All(cur.Contains)) { failed.Add($"{diff} ({curLabel})"); continue; }
                        t = Pick(curHash, cur, want);
                    }
                    if (t == null) { failed.Add($"{diff} ({curLabel})"); continue; }

                    // ---- Shader neu aufbauen: Reihenfolge und Standardwerte aus der GTA-Vorlage, vorhandene Werte übernehmen
                    var byHash = ps.GroupBy(ParamHash).ToDictionary(g => g.Key, g => g.First());
                    var np = new XElement("Parameters");
                    foreach (var p in t.Params)
                    {
                        var hn = "hash_" + p.H.ToString("X8");
                        if (byHash.TryGetValue(p.H, out var old)) { var c = new XElement(old); c.SetAttributeValue("name", hn); np.Add(c); continue; }
                        if (p.T == 0) { np.Add(new XElement("Item", new XAttribute("name", hn), new XAttribute("type", "Texture"))); continue; }
                        var v = Defaults(p);
                        if (p.T == 1)
                            np.Add(new XElement("Item", new XAttribute("name", hn), new XAttribute("type", "Vector"),
                                new XAttribute("x", F(v[0])), new XAttribute("y", F(v[1])), new XAttribute("z", F(v[2])), new XAttribute("w", F(v[3]))));
                        else
                        {
                            var a = new XElement("Item", new XAttribute("name", hn), new XAttribute("type", "Array"));
                            for (int k = 0; k + 3 < v.Length; k += 4)
                                a.Add(new XElement("Value", new XAttribute("x", F(v[k])), new XAttribute("y", F(v[k + 1])), new XAttribute("z", F(v[k + 2])), new XAttribute("w", F(v[k + 3]))));
                            np.Add(a);
                        }
                    }
                    sh.Element("Name").Value = t.Name;
                    sh.Element("FileName").Value = t.Name + ".sps";
                    sh.Element("RenderBucket")?.SetAttributeValue("value", t.Bucket);
                    sh.Element("Parameters")?.Remove();
                    sh.Add(np);

                    // ---- Geometrien mit diesem Material: fehlende Vertex-Daten ergänzen
                    foreach (var g in Geometries(drawable).Where(g => (int?)g.Element("ShaderIndex")?.Attribute("value") == i))
                        FixVertices(g, t);
                    changed.Add($"{diff}: {curLabel} → {t.Name}");
                }
            }
            if (changed.Count > 0)
            {
                var bytes = SaveDoc(d);
                Session.Backup(file, backupDir);
                System.IO.File.WriteAllBytes(file, bytes);
            }
            return (changed, failed);
        }
        finally { Textures.TryDelete(d.Dir); }
    }

    static IEnumerable<XElement> Geometries(XElement drawable)
    {
        foreach (var lod in new[] { "DrawableModelsHigh", "DrawableModelsMedium", "DrawableModelsLow", "DrawableModelsVeryLow" })
            foreach (var m in drawable.Element(lod)?.Elements("Item") ?? Enumerable.Empty<XElement>())
                foreach (var g in m.Element("Geometries")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                    yield return g;
    }

    /// <summary>Werte für Parameter, die das Material bisher nicht hatte (vernünftige Glanz-/Relief-Standards).</summary>
    internal static float[] Defaults(Param p)
    {
        if (p.H == H("specularIntensityMult")) return new[] { 1f, 0, 0, 0 };
        if (p.H == H("specularFalloffMult")) return new[] { 100f, 0, 0, 0 };
        if (p.H == H("specularFresnel")) return new[] { 0.97f, 0, 0, 0 };
        if (p.H == H("specMapIntMask")) return new[] { 1f, 0, 0, 0 };
        if (p.H == H("bumpiness")) return new[] { 1f, 0, 0, 0 };
        return p.V ?? new float[] { 0, 0, 0, 0 };
    }

    static string F(float f) => f.ToString("0.#######", Inv);

    // ------------------------------------------------------------------ Vertex-Daten

    static int Count(int type) => type switch { 2 => 1, 1 or 5 => 2, 6 => 3, 0 => 0, _ => 4 };

    internal static void FixVertices(XElement geom, Template t)
    {
        var vb = geom.Element("VertexBuffer");
        var layout = vb?.Element("Layout");
        if (layout == null) return;
        uint oldFlags = 0;
        foreach (var e in layout.Elements())
            if (Enum.TryParse<VertexSemantics>(e.Name.LocalName, out var sem)) oldFlags |= 1u << (int)sem;
        ulong oldTypes = (ulong)CodeWalker.Xml.GetEnumValue<VertexDeclarationTypes>((string)layout.Attribute("type"));
        var tFlags = t.Flags & ~((1u << 1) | (1u << 2)); // Gewichte/Knochen nie ergänzen
        uint newFlags = oldFlags | tFlags;
        if (newFlags == oldFlags) return;
        ulong newTypes = 0;
        for (int k = 0; k < 16; k++)
        {
            ulong src = ((oldFlags >> k) & 1) == 1 ? oldTypes : t.Types;
            newTypes |= src & (0xFUL << (k * 4));
        }
        int Ty(ulong types, int k) => (int)((types >> (k * 4)) & 0xF);
        var oldBits = Enumerable.Range(0, 16).Where(k => ((oldFlags >> k) & 1) == 1).ToList();
        uint added = newFlags & ~oldFlags;
        var idx = Indices(geom);

        foreach (var dataEl in new[] { vb.Element("Data"), vb.Element("Data2") }.Where(x => x != null))
        {
            var rows = dataEl.Value.Split('\n').Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
            // Komponenten je Zeile (durch 3 Leerzeichen getrennt) in Bit-Reihenfolge
            var comps = rows.Select(r => r.Split("   ")).ToList();
            float[] Vals(string[] c, int bit)
            {
                int i = oldBits.IndexOf(bit);
                return i < 0 || i >= c.Length ? null : c[i].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, Inv)).ToArray();
            }

            Vector4[] tangents = null;
            if (((added >> 14) & 1) == 1 || ((added >> 15) & 1) == 1)
                tangents = Tangents(comps.Select(c => Vals(c, 0)).ToArray(), comps.Select(c => Vals(c, 3)).ToArray(), comps.Select(c => Vals(c, 6)).ToArray(), idx);

            var sb = new System.Text.StringBuilder();
            for (int v = 0; v < comps.Count; v++)
            {
                var outC = new List<string>();
                for (int k = 0; k < 16; k++)
                {
                    if (((newFlags >> k) & 1) == 0) continue;
                    if (((oldFlags >> k) & 1) == 1) { outC.Add(comps[v][oldBits.IndexOf(k)]); continue; }
                    int ty = Ty(newTypes, k), n = Count(ty);
                    float[] val;
                    if (k == 14) { var tg = tangents[v]; val = new[] { tg.X, tg.Y, tg.Z, tg.W }; }
                    else if (k == 15)
                    {
                        var nn = Vals(comps[v], 3) ?? new float[] { 0, 0, 1 };
                        var tg = tangents[v];
                        var b = Vector3.Cross(new Vector3(nn[0], nn[1], nn[2]), new Vector3(tg.X, tg.Y, tg.Z)) * tg.W;
                        val = new[] { b.X, b.Y, b.Z, 0f };
                    }
                    else if (k == 4 || k == 5) val = new float[] { 255, 255, 255, 255 };
                    else if (k >= 6 && k <= 13) val = Vals(comps[v], 6) ?? new float[] { 0, 0 };
                    else if (k == 3) val = new float[] { 0, 0, 1, 0 };
                    else val = new float[] { 0, 0, 0, 0 };
                    bool ints = ty == 8 || ty == 9;
                    outC.Add(string.Join(" ", Enumerable.Range(0, n).Select(i => i < val.Length
                        ? (ints ? ((int)Math.Clamp(Math.Round(val[i]), 0, 255)).ToString(Inv) : F(val[i]))
                        : "0")));
                }
                sb.Append(string.Join("   ", outC)).Append('\n');
            }
            dataEl.Value = sb.ToString();
        }
        // Layout neu schreiben
        layout.RemoveNodes();
        for (int k = 0; k < 16; k++) if (((newFlags >> k) & 1) == 1) layout.Add(new XElement(((VertexSemantics)k).ToString()));
        var typeName = Enum.IsDefined(typeof(VertexDeclarationTypes), newTypes) ? ((VertexDeclarationTypes)newTypes).ToString() : newTypes.ToString(Inv);
        layout.SetAttributeValue("type", typeName);
    }

    static int[] Indices(XElement geom)
    {
        var txt = geom.Element("IndexBuffer")?.Element("Data")?.Value ?? "";
        return txt.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(s => int.Parse(s, Inv)).ToArray();
    }

    static Vector4[] Tangents(float[][] pos, float[][] nrm, float[][] uv, int[] idx)
    {
        int n = pos.Length;
        var tan = new Vector3[n]; var bit = new Vector3[n];
        Vector3 P(int i) => pos[i] == null ? Vector3.Zero : new Vector3(pos[i][0], pos[i][1], pos[i][2]);
        Vector2 U(int i) => uv[i] == null ? Vector2.Zero : new Vector2(uv[i][0], uv[i][1]);
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int a = idx[t], b = idx[t + 1], c = idx[t + 2];
            if (a >= n || b >= n || c >= n) continue;
            var e1 = P(b) - P(a); var e2 = P(c) - P(a);
            var d1 = U(b) - U(a); var d2 = U(c) - U(a);
            float r = d1.X * d2.Y - d2.X * d1.Y;
            if (Math.Abs(r) < 1e-12f) continue;
            r = 1f / r;
            var sdir = (e1 * d2.Y - e2 * d1.Y) * r;
            var tdir = (e2 * d1.X - e1 * d2.X) * r;
            tan[a] += sdir; tan[b] += sdir; tan[c] += sdir;
            bit[a] += tdir; bit[b] += tdir; bit[c] += tdir;
        }
        var res = new Vector4[n];
        for (int i = 0; i < n; i++)
        {
            var nn = nrm[i] == null ? Vector3.UnitZ : new Vector3(nrm[i][0], nrm[i][1], nrm[i][2]);
            if (nn.LengthSquared() < 1e-8f) nn = Vector3.UnitZ;
            nn.Normalize();
            var t = tan[i] - nn * Vector3.Dot(nn, tan[i]);
            if (t.LengthSquared() < 1e-10f)
            {
                var helper = Math.Abs(nn.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
                t = Vector3.Cross(helper, nn);
            }
            t.Normalize();
            float w = Vector3.Dot(Vector3.Cross(nn, t), bit[i]) < 0 ? -1f : 1f;
            res[i] = new Vector4(t, w);
        }
        return res;
    }
}
