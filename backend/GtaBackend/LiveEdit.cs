using System.Globalization;
using System.Text;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Live-Editor (Bilder direkt auf dem 3D-Modell platzieren) – der Teil, der die Dateien liest und schreibt:
/// – volle Pixel einer Textur an die Oberfläche geben und bearbeitete Pixel zurückschreiben
///   (gleiche Größe, gleiches Format; unveränderte 4×4-Blöcke bleiben bitgenau erhalten)
/// – „Aufkleber“: eigenes, hauchdünnes Teil, das sich auf die vorhandene Oberfläche legt (Lack ohne Folien-Platz,
///   gekachelte Wände, gespiegelte Texturen) – in allen Detailstufen und auch in der _hi-Fassung
/// </summary>
public static class LiveEdit
{
    const string StickerPrefix = "aufkleber_";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string F(float f) => f.ToString("0.#######", Inv);
    static float P(string s) => float.Parse(s, NumberStyles.Float, Inv);

    /// <summary>Farbtextur? (keine Normal-, Glanz- oder Paletten-Map)</summary>
    internal static bool IsColorName(string name)
    {
        var n = (name ?? "").ToLowerInvariant();
        return !n.EndsWith("_n") && !n.EndsWith("_s") && !n.Contains("_normal") && !n.Contains("_spec") && !n.EndsWith("_dpal") && !n.EndsWith("_pal");
    }

    /// <summary>Materialien, die nur über einer anderen Fläche liegen (Aufkleber, Schmutz, Embleme).</summary>
    internal static bool IsOverlayShader(string shader) =>
        shader != null && (shader.Contains("decal") || shader.Contains("badges") || shader.Contains("shadow_proxy"));

    // ================================================================== Pixel lesen

    internal static void SwapRb(byte[] px)
    {
        for (int i = 0; i + 3 < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
    }

    static Texture FindTex(List<Texture> list, string name) => string.IsNullOrEmpty(name)
        ? list.FirstOrDefault(t => IsColorName(t.Name)) ?? list.FirstOrDefault()
        : list.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Volle Pixel (RGBA, ohne Kopf) einer Textur in eine Datei schreiben. name leer = Farbtextur der Datei.
    /// Mit Palette (Waffen): zusätzlich eine Fassung mit eingerechneter Standard-Tönung.
    /// </summary>
    public static object Pixels(string file, string name, string outFile, string palFile, string palName, string tintFile)
    {
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return new { found = false };
        Textures.Container c;
        try { c = Textures.Open(file); } catch (UserError) { return new { found = false }; }
        var t = FindTex(Textures.TexList(c), name);
        if (t == null) return new { found = false };
        var tmp = Textures.TempDir();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
            var px = Textures.FullPixels(t, tmp);
            bool tinted = false;
            if (!string.IsNullOrEmpty(palName) && File.Exists(palFile))
            {
                var pal = FindTex(Textures.TexList(Textures.Open(palFile)), palName);
                var baked = (byte[])px.Clone();
                if (pal != null && WeaponTint.Bake(baked, pal)) { SwapRb(baked); File.WriteAllBytes(tintFile, baked); tinted = true; }
            }
            SwapRb(px);
            File.WriteAllBytes(outFile, px);
            return new { found = true, name = t.Name, width = (int)t.Width, height = (int)t.Height, format = Textures.FormatLabel(t.Format), tinted };
        }
        finally { Textures.TryDelete(tmp); }
    }

    /// <summary>Bilder, die der Browser nicht kennt (DDS, TGA, TIF …), als PNG bereitstellen.</summary>
    public static object ToPng(string image, string outDir)
    {
        if (!File.Exists(image)) throw new UserError($"Bild nicht gefunden: {Path.GetFileName(image)}");
        Directory.CreateDirectory(outDir);
        var src = Path.Combine(outDir, "bild" + Path.GetExtension(image).ToLowerInvariant());
        File.Copy(image, src, true);
        var res = Path.Combine(outDir, "png");
        Directory.CreateDirectory(res);
        Textures.Texconv(new[] { "-ft", "png", "-f", "R8G8B8A8_UNORM", "-m", "1", "-y", "-o", res, "--", src });
        var png = Path.Combine(res, "bild.png");
        if (!File.Exists(png)) throw new UserError("Das Bild konnte nicht gelesen werden.");
        return new { file = png };
    }

    // ================================================================== Übernehmen

    public class TexEdit
    {
        public string File { get; set; }
        public string Name { get; set; }
        public string Raw { get; set; }      // RGBA-Pixel ohne Kopf
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Bleed { get; set; }      // Folie: Farbe unter durchsichtigen Pixeln auffüllen (sonst dunkle Ränder)
    }

    public class Sticker
    {
        public string Raw { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public float[] Center { get; set; }  // GTA-Koordinaten im Modellraum
        public float[] Right { get; set; }
        public float[] Up { get; set; }
        public float[] Normal { get; set; }
        public float W { get; set; }
        public float H { get; set; }
        public float Depth { get; set; }
        public float MinDot { get; set; } = 0.15f;
        public bool PaintOnly { get; set; }   // nur auf Autolack (Scheiben, Lampen, Innenraum bleiben frei)
        public int SameAs { get; set; } = -1; // gleiches Bild wie Aufkleber Nr. … (andere Fahrzeugseite) – teilt sich Textur und Material
        internal string Name;
    }

    /// <summary>Alles in einem Schritt: Texturen ersetzen, dann Aufkleber einbauen.</summary>
    public static object Apply(List<TexEdit> textures, List<Sticker> stickers, List<string> models, string ytd, bool vehicle, string backupDir)
    {
        var files = new List<string>();
        int i = 0, total = (textures?.Count ?? 0) + (stickers?.Count > 0 ? models.Count : 0);
        foreach (var g in (textures ?? new()).GroupBy(t => t.File, StringComparer.OrdinalIgnoreCase))
        {
            var c = Textures.Open(g.Key);
            var list = Textures.TexList(c);
            bool any = false;
            foreach (var e in g)
            {
                Program.Progress($"Textur {e.Name} wird geschrieben …", (int)(90.0 * i++ / Math.Max(1, total)));
                var old = FindTex(list, e.Name) ?? throw new UserError($"Textur {e.Name} wurde in {Path.GetFileName(g.Key)} nicht gefunden.");
                var neu = Rebuild(old, e);
                if (neu == null) continue;
                list[list.IndexOf(old)] = neu;
                Textures.RelinkShaders(c, old, neu);
                any = true;
            }
            if (!any) continue;
            Textures.Write(c, list, backupDir);
            files.Add(g.Key);
        }
        int triangles = 0;
        if (stickers?.Count > 0) triangles = AddStickers(stickers, models, ytd, vehicle, backupDir, files);
        Program.Progress("Fertig.", 100);
        return new { files = files.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), triangles };
    }

    /// <summary>Neue Pixel in Format und Größe der alten Textur. null = nichts geändert.</summary>
    internal static Texture Rebuild(Texture old, TexEdit e)
    {
        int w = e.Width, h = e.Height;
        var px = File.ReadAllBytes(e.Raw);
        if (w < 4 || h < 4 || px.Length != w * h * 4) throw new UserError($"Textur {e.Name}: Bilddaten sind unvollständig.");
        SwapRb(px);
        var tmp = Textures.TempDir();
        try
        {
            bool same = w == old.Width && h == old.Height;
            int bw = (w + 3) / 4, bh = (h + 3) / 4;
            var changed = new bool[bw * bh];
            bool any = !same;
            if (same)
            {
                var before = Textures.FullPixels(old, tmp);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int k = (y * w + x) * 4;
                        if (px[k] == before[k] && px[k + 1] == before[k + 1] && px[k + 2] == before[k + 2] && px[k + 3] == before[k + 3]) continue;
                        changed[y / 4 * bw + x / 4] = true; any = true;
                    }
            }
            if (!any) return null;
            var fmt = old.Format;
            // DXT1 kennt nur „ganz oder gar nicht“ durchsichtig – weiche Kanten brauchen DXT5
            if (fmt == TextureFormat.D3DFMT_DXT1)
                for (int k = 3; k < px.Length; k += 4) if (px[k] is > 8 and < 247) { fmt = TextureFormat.D3DFMT_DXT5; break; }
            // A8 speichert nur Deckkraft (im Spiel immer schwarz) – sobald Farbe dazukommt, braucht es ein Farbformat
            if (fmt == TextureFormat.D3DFMT_A8)
                for (int k = 0; k < px.Length; k += 4) if (px[k + 3] > 8 && (px[k] > 8 || px[k + 1] > 8 || px[k + 2] > 8)) { fmt = TextureFormat.D3DFMT_DXT5; break; }
            if (e.Bleed) FillHiddenColor(px, w, h);
            var dds = Path.Combine(tmp, "neu.dds");
            WriteDds(dds, px, w, h);
            var neu = Textures.BuildTexture(dds, old.Name, fmt, keepFormatFromDds: false, pow2: !(same && w % 4 == 0 && h % 4 == 0));
            if (same && fmt == old.Format) KeepBlocks(old, neu, changed, bw, bh);
            return neu;
        }
        finally { Textures.TryDelete(tmp); }
    }

    /// <summary>Unveränderte Blöcke aus der alten Textur übernehmen – so verliert der Rest des Bildes keine Qualität.</summary>
    static void KeepBlocks(Texture old, Texture neu, bool[] changed, int bw, int bh)
    {
        int size = old.Format switch
        {
            TextureFormat.D3DFMT_DXT1 or TextureFormat.D3DFMT_ATI1 => 8,
            TextureFormat.D3DFMT_DXT3 or TextureFormat.D3DFMT_DXT5 or TextureFormat.D3DFMT_ATI2 or TextureFormat.D3DFMT_BC7 => 16,
            _ => 0,
        };
        var a = old.Data?.FullData; var b = neu.Data?.FullData;
        if (size == 0 || a == null || b == null || old.Width != neu.Width || old.Height != neu.Height) return;
        // Summentabelle der geänderten Blöcke
        var sum = new int[(bw + 1) * (bh + 1)];
        for (int y = 0; y < bh; y++)
            for (int x = 0; x < bw; x++)
                sum[(y + 1) * (bw + 1) + x + 1] = (changed[y * bw + x] ? 1 : 0) + sum[y * (bw + 1) + x + 1] + sum[(y + 1) * (bw + 1) + x] - sum[y * (bw + 1) + x];
        bool Dirty(int x0, int y0, int x1, int y1)
        {
            x0 = Math.Clamp(x0, 0, bw); x1 = Math.Clamp(x1, 0, bw); y0 = Math.Clamp(y0, 0, bh); y1 = Math.Clamp(y1, 0, bh);
            return sum[y1 * (bw + 1) + x1] - sum[y0 * (bw + 1) + x1] - sum[y1 * (bw + 1) + x0] + sum[y0 * (bw + 1) + x0] > 0;
        }
        long pos = 0;
        for (int l = 0; l < Math.Min(old.Levels, neu.Levels); l++)
        {
            int lw = Math.Max(1, old.Width >> l), lh = Math.Max(1, old.Height >> l);
            int lbw = (lw + 3) / 4, lbh = (lh + 3) / 4;
            int m = l == 0 ? 0 : 1; // kleinere Stufen mischen Nachbarpixel mit
            for (int y = 0; y < lbh; y++)
                for (int x = 0; x < lbw; x++)
                {
                    long o = pos + (y * (long)lbw + x) * size;
                    if (o + size > a.Length || o + size > b.Length) continue;
                    if (Dirty((x << l) - m, (y << l) - m, ((x + 1) << l) + m, ((y + 1) << l) + m)) continue;
                    Buffer.BlockCopy(a, (int)o, b, (int)o, size);
                }
            pos += (long)lbw * lbh * size;
        }
    }

    /// <summary>Unkomprimierte DDS (BGRA) für texconv schreiben.</summary>
    static void WriteDds(string file, byte[] bgra, int w, int h)
    {
        using var fs = File.Create(file);
        using var b = new BinaryWriter(fs);
        b.Write(0x20534444u); b.Write(124); b.Write(0x100F); b.Write(h); b.Write(w); b.Write(w * 4); b.Write(0); b.Write(1);
        for (int i = 0; i < 11; i++) b.Write(0);
        b.Write(32); b.Write(0x41); b.Write(0); b.Write(32);
        b.Write(0x00FF0000u); b.Write(0x0000FF00u); b.Write(0x000000FFu); b.Write(0xFF000000u);
        b.Write(0x1000); for (int i = 0; i < 4; i++) b.Write(0);
        b.Write(bgra);
    }

    /// <summary>
    /// Farbe unter ganz durchsichtigen Pixeln aus der sichtbaren Umgebung auffüllen (Bildpyramide).
    /// Die Durchsichtigkeit bleibt gleich – sonst entstehen durch Weichzeichnung dunkle Ränder um Logos.
    /// </summary>
    static void FillHiddenColor(byte[] px, int w, int h)
    {
        bool hole = false;
        for (int k = 3; k < px.Length; k += 4) if (px[k] == 0) { hole = true; break; }
        if (!hole) return;
        var levels = new List<(float[] c, int w, int h)>();
        var cur = new float[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            float a = px[i * 4 + 3] / 255f;
            cur[i * 4] = px[i * 4] * a; cur[i * 4 + 1] = px[i * 4 + 1] * a; cur[i * 4 + 2] = px[i * 4 + 2] * a; cur[i * 4 + 3] = a;
        }
        levels.Add((cur, w, h));
        while (levels[^1].w > 1 || levels[^1].h > 1)
        {
            var (s, sw, sh) = levels[^1];
            int nw = Math.Max(1, (sw + 1) / 2), nh = Math.Max(1, (sh + 1) / 2);
            var d = new float[nw * nh * 4];
            for (int y = 0; y < sh; y++)
                for (int x = 0; x < sw; x++)
                    for (int k = 0; k < 4; k++) d[(y / 2 * nw + x / 2) * 4 + k] += s[(y * sw + x) * 4 + k] * 0.25f;
            levels.Add((d, nw, nh));
        }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                if (px[o + 3] != 0) continue;
                for (int l = 1; l < levels.Count; l++)
                {
                    var (s, sw, _) = levels[l];
                    int i = ((y >> l) * sw + (x >> l)) * 4;
                    if (s[i + 3] <= 1e-6f) continue;
                    for (int k = 0; k < 3; k++) px[o + k] = (byte)Math.Clamp(s[i + k] / s[i + 3], 0, 255);
                    break;
                }
            }
    }

    // ================================================================== Aufkleber (eigenes Teil auf der Oberfläche)

    static XElement DrawableOf(ShaderUpgrade.ModelDoc d) => d.Ext == ".yft" ? d.X.Root?.Element("Drawable") : d.Ext == ".ydr" ? d.X.Root : null;

    static readonly string[] Lods = { "DrawableModelsHigh", "DrawableModelsMedium", "DrawableModelsLow" };

    static int GetInt(XElement parent, string name, int def = 0) => int.TryParse((string)parent?.Element(name)?.Attribute("value"), NumberStyles.Integer, Inv, out var v) ? v : def;

    static int AddStickers(List<Sticker> stickers, List<string> models, string ytd, bool vehicle, string backupDir, List<string> files)
    {
        var tmp = Textures.TempDir();
        try
        {
            // Bilder einmal als Textur bauen
            var tex = new List<Texture>();
            for (int si = 0; si < stickers.Count; si++)
            {
                var s = stickers[si];
                if (s.SameAs >= 0 && s.SameAs < si) { s.Name = stickers[s.SameAs].Name; continue; }
                s.Name = StickerPrefix + Guid.NewGuid().ToString("N")[..8];
                var px = File.ReadAllBytes(s.Raw);
                if (px.Length != s.Width * s.Height * 4) throw new UserError("Aufkleber: Bilddaten sind unvollständig.");
                SwapRb(px);
                FillHiddenColor(px, s.Width, s.Height);
                var dds = Path.Combine(tmp, s.Name + ".dds");
                WriteDds(dds, px, s.Width, s.Height);
                tex.Add(Textures.BuildTexture(dds, s.Name, TextureFormat.D3DFMT_DXT5, keepFormatFromDds: false));
            }
            bool inYtd = !string.IsNullOrEmpty(ytd) && File.Exists(ytd);
            var results = new List<(string file, byte[] bytes)>();
            int hitMain = 0, n = 0;
            foreach (var file in models)
            {
                Program.Progress($"Aufkleber werden in {Path.GetFileName(file)} eingebaut …", 50 + 40 * n++ / models.Count);
                var d = ShaderUpgrade.LoadDoc(file, Path.Combine(tmp, "modell_" + n));
                var drawable = DrawableOf(d) ?? throw new UserError("In dieses Modell können keine Aufkleber eingebaut werden.");
                int hit = 0;
                foreach (var g in stickers.GroupBy(x => x.Name))
                {
                    int t = g.Sum(x => AddSticker(drawable, x, vehicle));
                    if (t == 0 && n == 1) throw new UserError("Ein Aufkleber liegt auf keiner Fläche. Bitte näher ans Modell schieben oder „Rundung“ erhöhen.");
                    if (t > 0 && !inYtd) Embed(drawable, tex.First(x => x.Name == g.Key), d.Dir);
                    hit += t;
                }
                if (n == 1) hitMain = hit;
                if (hit > 0) results.Add((file, ShaderUpgrade.SaveDoc(d)));
            }
            // erst schreiben, wenn alles geklappt hat
            foreach (var (file, bytes) in results)
            {
                Session.Backup(file, backupDir);
                File.WriteAllBytes(file, bytes);
                files.Add(file);
            }
            if (inYtd)
            {
                var c = Textures.Open(ytd);
                var list = Textures.TexList(c);
                list.AddRange(tex);
                Textures.Write(c, list, backupDir);
                files.Add(ytd);
            }
            return hitMain;
        }
        finally { Textures.TryDelete(tmp); }
    }

    internal static void Embed(XElement drawable, Texture t, string dir)
    {
        var sg = drawable.Element("ShaderGroup") ?? throw new UserError("Das Modell hat keine Materialien.");
        var td = sg.Element("TextureDictionary");
        if (td == null) sg.AddFirst(td = new XElement("TextureDictionary"));
        var sb = new StringBuilder();
        t.WriteXml(sb, 0, dir);
        td.Add(XElement.Parse("<Item>" + sb + "</Item>"));
    }

    static XElement NewShader(string texture, bool vehicle) => NewShader(texture, vehicle, vehicle ? "vehicle_decal" : "decal");

    internal static XElement NewShader(string texture, bool vehicle, string name)
    {
        var t = ShaderUpgrade.Templates().FirstOrDefault(x => x.Name == name) ?? throw new UserError("Shader-Vorlagen fehlen.");
        var ps = new XElement("Parameters");
        foreach (var p in t.Params)
        {
            var hn = "hash_" + p.H.ToString("X8");
            if (p.T == 0)
            {
                var it = new XElement("Item", new XAttribute("name", hn), new XAttribute("type", "Texture"));
                if (p.H == ShaderUpgrade.Diffuse) it.Add(new XElement("Name", texture));
                else if (p.H == ShaderUpgrade.Spec && vehicle) it.Add(new XElement("Name", "vehicle_generic_smallspecmap")); // liegt in vehshare (immer geladen)
                ps.Add(it);
                continue;
            }
            // Fahrzeuge: (2,1,1,0) hieße „mit der Lackfarbe einfärben“ – Aufkleber behalten ihre eigenen Farben
            var v = p.H == ShaderUpgrade.H("matDiffuseColor") ? new[] { 1f, 1f, 1f, 1f } : p.V ?? new float[4];
            if (p.T == 1)
                ps.Add(new XElement("Item", new XAttribute("name", hn), new XAttribute("type", "Vector"),
                    new XAttribute("x", F(v[0])), new XAttribute("y", F(v[1])), new XAttribute("z", F(v[2])), new XAttribute("w", F(v[3]))));
            else
            {
                var a = new XElement("Item", new XAttribute("name", hn), new XAttribute("type", "Array"));
                for (int k = 0; k + 3 < v.Length; k += 4)
                    a.Add(new XElement("Value", new XAttribute("x", F(v[k])), new XAttribute("y", F(v[k + 1])), new XAttribute("z", F(v[k + 2])), new XAttribute("w", F(v[k + 3]))));
                ps.Add(a);
            }
        }
        return new XElement("Item", new XElement("Name", name), new XElement("FileName", name + ".sps"),
            new XElement("RenderBucket", new XAttribute("value", t.Bucket)), ps);
    }

    static string TextureOf(XElement shader) => shader.Element("Parameters")?.Elements("Item")
        .FirstOrDefault(p => ShaderUpgrade.ParamHash(p) == ShaderUpgrade.Diffuse)?.Element("Name")?.Value;

    static bool IsSticker(XElement shader) => TextureOf(shader)?.StartsWith(StickerPrefix, StringComparison.OrdinalIgnoreCase) == true;

    struct Cp { public float A, B, C, X, Y, Z; }

    /// <summary>
    /// Schneidet die Oberfläche innerhalb des Aufkleber-Kastens aus und legt sie als eigene Geometrie knapp darüber.
    /// Alle Vertex-Daten (Knochen, Gewichte, Helligkeit …) kommen von der Fläche darunter – ein Aufkleber auf der Tür geht mit der Tür auf.
    /// Liefert die Anzahl Dreiecke der höchsten Detailstufe.
    /// </summary>
    static int AddSticker(XElement drawable, Sticker s, bool vehicle)
    {
        var shaders = drawable.Element("ShaderGroup")?.Element("Shaders") ?? throw new UserError("Das Modell hat keine Materialien.");
        var items = shaders.Elements("Item").ToList();
        var skip = items.Select(x =>
        {
            var hash = ShaderUpgrade.NameHash(x.Element("Name")?.Value);
            return GetInt(x, "RenderBucket") == 2 || IsOverlayShader(ShaderUpgrade.NameOf(hash)) || (s.PaintOnly && !Model3D.PaintShaders.Contains(hash));
        }).ToList();
        // Übereinander liegende Aufkleber: jeder etwas weiter außen, damit nichts flimmert
        float offset = (vehicle ? 0.0015f : 0.002f) + 0.0004f * Math.Min(20, items.Count(IsSticker));
        var tmpl = ShaderUpgrade.Templates().First(x => x.Name == (vehicle ? "vehicle_decal" : "decal"));
        var bones = VehicleEdit.BoneMatrices(drawable);
        var center = new Vector3(s.Center); var r = new Vector3(s.Right); var u = new Vector3(s.Up); var nrm = new Vector3(s.Normal);
        float hw = s.W / 2, hh = s.H / 2, dep = Math.Max(0.005f, s.Depth);
        int have = items.FindIndex(x => string.Equals(TextureOf(x), s.Name, StringComparison.OrdinalIgnoreCase));
        int shaderIndex = have >= 0 ? have : items.Count, high = 0, total = 0;

        foreach (var lod in Lods)
        {
            foreach (var model in drawable.Element(lod)?.Elements("Item").ToList() ?? new List<XElement>())
            {
                bool skin = GetInt(model, "HasSkin") > 0;
                int mb = GetInt(model, "BoneIndex");
                var m = !skin && mb >= 0 && mb < bones.Count ? bones[mb] : Matrix.Identity;
                var fresh = new List<XElement>();
                foreach (var geo in model.Element("Geometries")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                {
                    int si = GetInt(geo, "ShaderIndex");
                    if (si < skip.Count && skip[si]) continue;
                    var g = Project(geo, m, center, r, u, nrm, hw, hh, dep, s.MinDot, offset, out int tris);
                    if (g == null) continue;
                    g.Element("ShaderIndex")?.SetAttributeValue("value", shaderIndex);
                    ShaderUpgrade.FixVertices(g, tmpl);
                    fresh.Add(g);
                    total += tris;
                    if (lod == Lods[0]) high += tris;
                }
                foreach (var g in fresh) model.Element("Geometries")!.Add(g);
            }
        }
        if (total > 0 && have < 0) shaders.Add(NewShader(s.Name, vehicle));
        return high > 0 ? high : total;
    }

    static XElement Project(XElement geo, Matrix m, Vector3 c, Vector3 r, Vector3 u, Vector3 n, float hw, float hh, float dep, float minDot, float offset, out int triangles)
    {
        triangles = 0;
        // schneller Vorab-Test über den Kasten der Geometrie (sonst müsste jeder Vertex aus dem Text gelesen werden)
        var bb0 = geo.Element("BoundingBoxMin"); var bb1 = geo.Element("BoundingBoxMax");
        if (bb0 != null && bb1 != null)
        {
            var a = VehicleEdit.GetV3(bb0); var b = VehicleEdit.GetV3(bb1);
            var mid = Vector3.TransformCoordinate((a + b) / 2, m);
            float rad = (b - a).Length() / 2 + new Vector3(hw, hh, dep).Length();
            if (rad > 0.01f && a != b && Vector3.Distance(mid, c) > rad * 1.05f + 0.05f) return null;
        }
        var vb = geo.Element("VertexBuffer");
        var names = VehicleEdit.LayoutNames(vb);
        int ip = names.IndexOf("Position"), inr = names.IndexOf("Normal"), iuv = names.IndexOf("TexCoord0");
        if (ip < 0) return null;
        var verts = VehicleEdit.ReadVerts(vb);
        var idx = VehicleEdit.ReadIndices(geo);
        var local = new Vector3[verts.Count];   // im Raum des Aufklebers (x rechts, y hoch, z heraus)
        var wn = new Vector3[verts.Count];
        for (int v = 0; v < verts.Count; v++)
        {
            var p = Vector3.TransformCoordinate(V3(verts[v][ip]), m) - c;
            local[v] = new Vector3(Vector3.Dot(p, r), Vector3.Dot(p, u), Vector3.Dot(p, n));
            if (inr >= 0 && inr < verts[v].Length) wn[v] = Vector3.TransformNormal(V3(verts[v][inr]), m);
        }
        var outV = new List<string[][]>();
        var outI = new List<int>();
        var whole = new Dictionary<int, int>();
        var poly = new List<Cp>(12); var next = new List<Cp>(12);
        for (int t = 0; t + 2 < idx.Count; t += 3)
        {
            int a = idx[t], b = idx[t + 1], d = idx[t + 2];
            if (a >= verts.Count || b >= verts.Count || d >= verts.Count) continue;
            Vector3 la = local[a], lb = local[b], ld = local[d];
            if (Math.Min(la.X, Math.Min(lb.X, ld.X)) > hw || Math.Max(la.X, Math.Max(lb.X, ld.X)) < -hw
                || Math.Min(la.Y, Math.Min(lb.Y, ld.Y)) > hh || Math.Max(la.Y, Math.Max(lb.Y, ld.Y)) < -hh
                || Math.Min(la.Z, Math.Min(lb.Z, ld.Z)) > dep || Math.Max(la.Z, Math.Max(lb.Z, ld.Z)) < -dep) continue;
            var face = Vector3.Cross(lb - la, ld - la);
            if (face.LengthSquared() < 1e-16f) continue;
            float facing;
            var avg = wn[a] + wn[b] + wn[d];
            if (avg.LengthSquared() > 1e-6f) facing = Vector3.Dot(Vector3.Normalize(avg), n); else facing = Vector3.Normalize(face).Z;
            if (facing <= minDot) continue;

            bool Inside(Vector3 q) => Math.Abs(q.X) <= hw && Math.Abs(q.Y) <= hh && Math.Abs(q.Z) <= dep;
            if (Inside(la) && Inside(lb) && Inside(ld))
            {
                foreach (var v in new[] { a, b, d })
                {
                    if (!whole.TryGetValue(v, out var o)) { whole[v] = o = outV.Count; outV.Add(Mix(verts[v], verts[v], verts[v], 1, 0, 0, local[v])); }
                    outI.Add(o);
                }
                triangles++;
                continue;
            }
            poly.Clear();
            poly.Add(new Cp { A = 1, X = la.X, Y = la.Y, Z = la.Z });
            poly.Add(new Cp { B = 1, X = lb.X, Y = lb.Y, Z = lb.Z });
            poly.Add(new Cp { C = 1, X = ld.X, Y = ld.Y, Z = ld.Z });
            for (int side = 0; side < 6 && poly.Count > 2; side++)
            {
                next.Clear();
                float Dist(Cp q) => side switch { 0 => hw - q.X, 1 => hw + q.X, 2 => hh - q.Y, 3 => hh + q.Y, 4 => dep - q.Z, _ => dep + q.Z };
                for (int k = 0; k < poly.Count; k++)
                {
                    var p = poly[k]; var q = poly[(k + 1) % poly.Count];
                    float dp = Dist(p), dq = Dist(q);
                    if (dp >= 0) next.Add(p);
                    if ((dp >= 0) == (dq >= 0)) continue;
                    float f = dp / (dp - dq);
                    next.Add(new Cp { A = p.A + (q.A - p.A) * f, B = p.B + (q.B - p.B) * f, C = p.C + (q.C - p.C) * f, X = p.X + (q.X - p.X) * f, Y = p.Y + (q.Y - p.Y) * f, Z = p.Z + (q.Z - p.Z) * f });
                }
                (poly, next) = (next, poly);
            }
            if (poly.Count < 3) continue;
            int first = outV.Count;
            foreach (var q in poly) outV.Add(Mix(verts[a], verts[b], verts[d], q.A, q.B, q.C, new Vector3(q.X, q.Y, q.Z)));
            for (int k = 1; k + 1 < poly.Count; k++) { outI.Add(first); outI.Add(first + k); outI.Add(first + k + 1); triangles++; }
        }
        if (outI.Count == 0) return null;
        if (outV.Count > 65000) throw new UserError("Der Aufkleber ist zu groß für diese sehr feine Oberfläche. Bitte kleiner machen.");

        // Vertex mischen: a, b, d nach Anteilen; q = Lage im Raum des Aufklebers
        string[][] Mix(string[][] va, string[][] vb2, string[][] vd, float fa, float fb, float fd, Vector3 q)
        {
            var res = new string[va.Length][];
            var near = fa >= fb && fa >= fd ? va : fb >= fd ? vb2 : vd;
            for (int k = 0; k < va.Length; k++)
            {
                var nm = k < names.Count ? names[k] : "";
                if (nm is "BlendWeights" or "BlendIndices") { res[k] = (string[])near[k].Clone(); continue; }
                if (k == iuv) { res[k] = new[] { F(q.X / (2 * hw) + 0.5f), F(0.5f - q.Y / (2 * hh)) }; continue; }
                bool colour = nm.StartsWith("Colour");
                var o = new string[va[k].Length];
                for (int i = 0; i < o.Length; i++)
                {
                    float v = P(va[k][i]) * fa + P(vb2[k][i]) * fb + P(vd[k][i]) * fd;
                    o[i] = colour ? ((int)Math.Clamp(Math.Round(v), 0, 255)).ToString(Inv) : F(v);
                }
                if (nm == "Colour0" && o.Length > 3) o[3] = "255"; // Alpha der Vertexfarbe = Deckkraft
                if ((nm is "Normal" or "Tangent" or "Binormal") && o.Length >= 3)
                {
                    var v = V3(o);
                    if (v.LengthSquared() > 1e-10f) { v.Normalize(); o[0] = F(v.X); o[1] = F(v.Y); o[2] = F(v.Z); }
                    if (o.Length > 3) o[3] = near[k][3];
                }
                res[k] = o;
            }
            // knapp über die Fläche heben
            var nn = inr >= 0 && inr < res.Length ? V3(res[inr]) : Vector3.Zero;
            if (nn.LengthSquared() < 1e-6f) nn = Vector3.TransformNormal(n, Matrix.Invert(m));
            nn.Normalize();
            var pp = V3(res[ip]) + nn * offset;
            res[ip][0] = F(pp.X); res[ip][1] = F(pp.Y); res[ip][2] = F(pp.Z);
            return res;
        }

        var g = new XElement(geo);
        VehicleEdit.WriteVerts(g.Element("VertexBuffer"), outV);
        g.Element("VertexBuffer")!.Element("Data2")?.Remove();
        VehicleEdit.WriteIndices(g, outI);
        var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue);
        foreach (var v in outV) { var p = V3(v[ip]); mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p); }
        g.Element("BoundingBoxMin")?.ReplaceWith(new XElement("BoundingBoxMin", new XAttribute("x", F(mn.X)), new XAttribute("y", F(mn.Y)), new XAttribute("z", F(mn.Z)), new XAttribute("w", F(mn.X))));
        g.Element("BoundingBoxMax")?.ReplaceWith(new XElement("BoundingBoxMax", new XAttribute("x", F(mx.X)), new XAttribute("y", F(mx.Y)), new XAttribute("z", F(mx.Z)), new XAttribute("w", F(mx.X))));
        return g;
    }

    static Vector3 V3(string[] c) => new(P(c[0]), P(c[1]), P(c[2]));

    // ------------------------------------------------------------------ vorhandene Aufkleber

    static IEnumerable<ShaderFX> Shaders(Textures.Container c) => c.ShaderGroups.SelectMany(g => g.Shaders?.data_items ?? Array.Empty<ShaderFX>()).Where(s => s != null);

    /// <summary>Aufkleber, die der Live-Editor in dieses Modell eingebaut hat (Name + Vorschaubild).</summary>
    public static object List(string file, List<string> ytds)
    {
        var res = new List<object>();
        if (!File.Exists(file)) return new { stickers = res };
        Textures.Container c;
        try { c = Textures.Open(file); } catch (UserError) { return new { stickers = res }; }
        var names = Shaders(c).Select(s => WeaponTint.Names(s).diff).Where(n => n != null && n.StartsWith(StickerPrefix, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        if (names.Count == 0) return new { stickers = res };
        var tex = Textures.TexList(c);
        foreach (var y in ytds) try { tex.AddRange(Textures.TexList(Textures.Open(y))); } catch (UserError) { }
        foreach (var n in names)
        {
            var t = tex.FirstOrDefault(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase));
            res.Add(new { name = n, thumb = t == null ? null : Textures.ThumbPublic(t, 96) });
        }
        return new { stickers = res };
    }

    /// <summary>Aufkleber wieder entfernen: Geometrie, Material und Textur.</summary>
    public static object Remove(List<string> models, List<string> names, List<string> ytds, string backupDir)
    {
        var bad = names.Where(n => n.StartsWith(StickerPrefix, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tmp = Textures.TempDir();
        var files = new List<string>();
        try
        {
            var results = new List<(string file, byte[] bytes)>();
            int n = 0;
            foreach (var file in models)
            {
                var d = ShaderUpgrade.LoadDoc(file, Path.Combine(tmp, "m" + n++));
                var drawable = DrawableOf(d);
                var shaders = drawable?.Element("ShaderGroup")?.Element("Shaders")?.Elements("Item").ToList();
                if (shaders == null) continue;
                var map = new int[shaders.Count];
                int k = 0;
                for (int i = 0; i < shaders.Count; i++) map[i] = TextureOf(shaders[i]) is { } t && bad.Contains(t) ? -1 : k++;
                if (k == shaders.Count) continue;
                foreach (var lod in new[] { "DrawableModelsHigh", "DrawableModelsMedium", "DrawableModelsLow", "DrawableModelsVeryLow" })
                    foreach (var g in drawable.Element(lod)?.Elements("Item").SelectMany(m => m.Element("Geometries")?.Elements("Item") ?? Enumerable.Empty<XElement>()).ToList() ?? new List<XElement>())
                    {
                        int si = GetInt(g, "ShaderIndex");
                        if (si >= map.Length) continue;
                        if (map[si] < 0) g.Remove(); else g.Element("ShaderIndex")!.SetAttributeValue("value", map[si]);
                    }
                for (int i = 0; i < shaders.Count; i++) if (map[i] < 0) shaders[i].Remove();
                var td = drawable.Element("ShaderGroup").Element("TextureDictionary");
                foreach (var it in td?.Elements("Item").Where(x => bad.Contains(x.Element("Name")?.Value ?? "")).ToList() ?? new List<XElement>()) it.Remove();
                if (td != null && !td.HasElements) td.Remove();
                results.Add((file, ShaderUpgrade.SaveDoc(d)));
            }
            foreach (var (file, bytes) in results) { Session.Backup(file, backupDir); File.WriteAllBytes(file, bytes); files.Add(file); }
            foreach (var y in ytds)
            {
                var c = Textures.Open(y);
                var list = Textures.TexList(c);
                if (list.RemoveAll(t => bad.Contains(t.Name ?? "")) == 0 || list.Count == 0) continue;
                Textures.Write(c, list, backupDir);
                files.Add(y);
            }
            return new { files };
        }
        finally { Textures.TryDelete(tmp); }
    }
}
