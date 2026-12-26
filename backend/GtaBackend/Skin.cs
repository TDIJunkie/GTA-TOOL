using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Gemeinsames für Tattoo Studio und Hair Studio: Liste aller Original-Tattoos, Bärte, Augenbrauen und Haaransätze,
/// Körper als Rohdaten (mit beiden UV-Kanälen), Frisuren formen, Overlay-Dateien lesen und schreiben.
///
/// Tattoos („Decorations“) liegen auf dem zweiten UV-Kanal: u 1…2 läuft um den Körper, v wählt den Bereich
/// (Oberkörper 0…−1, Kopf −2…−3, linker Arm −4…−5, rechter Arm −6…−7, linkes Bein −8…−9, rechtes Bein −10…−11).
/// uvPos = Mitte (y nach oben), scale = halbe Größe, rotation in Grad gegen den Uhrzeigersinn, negative Breite = gespiegelt.
/// </summary>
public static class Skin
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly UTF8Encoding Utf8 = new(false);
    public static readonly string[] Zones = { "ZONE_TORSO", "ZONE_HEAD", "ZONE_LEFT_ARM", "ZONE_RIGHT_ARM", "ZONE_LEFT_LEG", "ZONE_RIGHT_LEG" };

    public class Preset
    {
        public string Coll { get; set; }
        public string Name { get; set; }
        public string Txd { get; set; }
        public string Tex { get; set; }
        public string Zone { get; set; }
        public string Type { get; set; }
        public string Gender { get; set; }     // m, f oder leer
        public float X { get; set; }
        public float Y { get; set; }
        public float W { get; set; }
        public float H { get; set; }
        public float R { get; set; }
        public string Dlc { get; set; }
    }

    class Catalog
    {
        public int Version { get; set; }
        public List<Preset> Presets { get; set; } = new();
        public Dictionary<string, List<string>> Faces { get; set; } = new();
        public Dictionary<string, string> Files { get; set; } = new();   // Texturwörterbuch → „archiv::eintrag“
    }
    const int CatalogVersion = 1;
    static Catalog catalog;

    static float F(XElement e, string attr) => float.TryParse(e?.Attribute(attr)?.Value, NumberStyles.Float, Inv, out var f) && float.IsFinite(f) ? f : 0;
    static string T(XElement e, string name) => e.Element(name)?.Value.Trim() ?? "";

    /// <summary>Overlay-Datei (PedDecorationCollection) lesen. Der Dateiname ist der Name der Sammlung.</summary>
    public static List<Preset> ParseOverlays(string xml, string coll)
    {
        var list = new List<Preset>();
        XDocument doc;
        try { doc = XDocument.Parse(xml.TrimStart('\uFEFF', ' ', '\r', '\n')); } catch (Exception ex) { throw new UserError($"{coll}.xml ist beschädigt: {ex.Message}"); }
        if (doc.Root?.Name.LocalName != "PedDecorationCollection") return list;
        foreach (var i in doc.Root.Element("presets")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            var name = T(i, "nameHash"); var txd = T(i, "txdHash");
            if (name.Length == 0 || txd.Length == 0) continue;
            var g = T(i, "gender").ToUpperInvariant();
            list.Add(new Preset
            {
                Coll = coll, Name = name, Txd = txd, Tex = T(i, "txtHash"), Zone = T(i, "zone"), Type = T(i, "type"),
                Gender = g.EndsWith("FEMALE") ? "f" : g.EndsWith("MALE") ? "m" : "",
                X = F(i.Element("uvPos"), "x"), Y = F(i.Element("uvPos"), "y"), W = F(i.Element("scale"), "x"), H = F(i.Element("scale"), "y"), R = F(i.Element("rotation"), "value"),
            });
        }
        return list;
    }

    // ================================================================ Katalog aus der GTA-Installation

    static Catalog Load(string cacheFile)
    {
        if (catalog != null) return catalog;
        if (!File.Exists(cacheFile)) return null;
        try { var c = JsonSerializer.Deserialize<Catalog>(File.ReadAllText(cacheFile), Program.JsonOpts); if (c?.Version == CatalogVersion) return catalog = c; } catch { /* neu einlesen */ }
        return null;
    }

    public static object GtaCatalog(string gtaPath, string cacheFile)
    {
        var c = Load(cacheFile) ?? Build(gtaPath, cacheFile);
        return new { presets = c.Presets.Where(p => c.Files.ContainsKey(p.Txd.ToLowerInvariant())).ToList(), faces = c.Faces };
    }

    /// <summary>Was ist dieses Texturwörterbuch im Original? tattoo, beard, brow, scalp oder null (kein GTA-Name).</summary>
    public static string GtaKind(string cacheFile, string txd)
    {
        if (Regex.IsMatch(txd, "faov_beard", RegexOptions.IgnoreCase)) return "beard";
        if (Regex.IsMatch(txd, "faov_eyebrow", RegexOptions.IgnoreCase)) return "brow";
        var c = Load(cacheFile); if (c == null || !c.Files.ContainsKey(txd.ToLowerInvariant())) return null;
        var p = c.Presets.FirstOrDefault(x => x.Txd.Equals(txd, StringComparison.OrdinalIgnoreCase)); if (p == null) return null;
        return p.Zone == "ZONE_HEAD" && Math.Abs(p.W) >= 0.55f && Math.Abs(p.H) >= 0.45f ? "scalp" : "tattoo";
    }

    static Catalog Build(string gtaPath, string cacheFile)
    {
        Freemode.RequireGta(gtaPath);
        // Spätere Archive ersetzen frühere (Patches)
        var archives = new List<string> { "common.rpf", "x64v.rpf" };
        var dlc = Path.Combine(gtaPath, "update", "x64", "dlcpacks");
        if (Directory.Exists(dlc)) archives.AddRange(Directory.GetDirectories(dlc).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).Select(d => Path.GetRelativePath(gtaPath, Path.Combine(d, "dlc.rpf"))));
        archives.Add(Path.Combine("update", "update.rpf"));
        var c = new Catalog { Version = CatalogVersion };
        var colls = new Dictionary<string, List<Preset>>(StringComparer.OrdinalIgnoreCase);
        int n = 0;
        foreach (var a in archives)
        {
            Program.Progress($"GTA-Tattoos und -Bärte werden gelesen ({++n}/{archives.Count}) …", (int)(95.0 * n / archives.Count));
            var full = Path.Combine(gtaPath, a);
            if (!File.Exists(full)) continue;
            RpfFile rpf;
            try { rpf = Freemode.Archive(full); } catch (Exception ex) { Program.Log($"Overlays {a}: {ex.Message}"); continue; }
            foreach (var (owner, fe) in Freemode.Walk(rpf))
            {
                var path = fe.Path.Replace('\\', '/'); var name = fe.Name.ToLowerInvariant();
                if (name.EndsWith(".ytd") && path.Contains("overlay_txds", StringComparison.OrdinalIgnoreCase)) { c.Files[name[..^4]] = $"{a}::{path}"; continue; }
                if (name.EndsWith("_overlays.xml") && name != "singleplayer_overlays.xml")
                {
                    var coll = Path.GetFileNameWithoutExtension(fe.Name);
                    var pack = Regex.Match(a, @"dlcpacks[\\/]([^\\/]+)").Groups[1].Value;
                    try
                    {
                        var list = ParseOverlays(Encoding.UTF8.GetString(Freemode.Extract(owner, fe)), coll);
                        foreach (var p in list) p.Dlc = pack.Length > 0 ? pack : coll.Replace("_overlays", "", StringComparison.OrdinalIgnoreCase);
                        if (list.Count > 0) colls[coll] = list;
                    }
                    catch (Exception ex) { Program.Log($"{path}: {ex.Message}"); }
                }
                else if (name == "facial_overlays.meta")
                {
                    try
                    {
                        var doc = XDocument.Parse(Encoding.UTF8.GetString(Freemode.Extract(owner, fe)).TrimStart('\uFEFF', ' ', '\r', '\n'));
                        foreach (var g in doc.Root!.Elements()) c.Faces[g.Name.LocalName] = g.Elements("Item").Select(x => x.Value.Trim()).ToList();
                    }
                    catch (Exception ex) { Program.Log($"{path}: {ex.Message}"); }
                }
            }
        }
        c.Presets = colls.Values.SelectMany(x => x).Where(p => p.Type is "TYPE_TATTOO" or "TYPE_BADGE").ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        File.WriteAllText(cacheFile, JsonSerializer.Serialize(c, Program.JsonOpts));
        Program.Progress("Fertig.", 100);
        return catalog = c;
    }

    static readonly Dictionary<string, Dictionary<string, (RpfFile, RpfFileEntry)>> entries = new(StringComparer.OrdinalIgnoreCase);
    static byte[] Raw(string gtaPath, string where)
    {
        var i = where.IndexOf("::", StringComparison.Ordinal); var a = where[..i];
        if (!entries.TryGetValue(a, out var map))
        {
            map = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (o, e) in Freemode.Walk(Freemode.Archive(Path.Combine(gtaPath, a)))) if (e.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase)) map[e.Path.Replace('\\', '/')] = (o, e);
            entries[a] = map;
        }
        return map.TryGetValue(where[(i + 2)..], out var hit) ? Freemode.Extract(hit.Item1, hit.Item2) : null;
    }

    /// <summary>Bilder der angegebenen Original-Overlays (Name des Texturwörterbuchs) als PNG in den Zwischenspeicher holen.</summary>
    public static object GtaImages(string gtaPath, string cacheFile, string cacheDir, List<string> names)
    {
        var c = Load(cacheFile) ?? Build(gtaPath, cacheFile);
        Directory.CreateDirectory(cacheDir);
        var files = new Dictionary<string, string>();
        foreach (var n in names.Select(x => x.ToLowerInvariant()).Distinct())
        {
            if (n.Any(x => !char.IsAsciiLetterOrDigit(x) && x != '_' && x != '-')) continue;
            var png = Path.Combine(cacheDir, n + ".png");
            if (!File.Exists(png))
            {
                if (!c.Files.TryGetValue(n, out var where)) continue;
                Freemode.RequireGta(gtaPath);
                try
                {
                    var data = Raw(gtaPath, where); if (data == null) continue;
                    var ytd = new YtdFile(); ytd.Load(data);
                    var t = Main(ytd, n); if (t == null) continue;
                    WritePng(t, png);
                }
                catch (Exception ex) { Program.Log($"Overlay {n}: {ex.Message}"); continue; }
            }
            files[n] = png;
        }
        return new { files };
    }

    /// <summary>Das Farbbild eines Overlays. Bärte und Augenbrauen haben daneben oft noch Relief (_n) und Glanz (_s).</summary>
    static Texture Main(YtdFile ytd, string name)
    {
        var all = ytd.TextureDict?.Textures?.data_items; if (all == null || all.Length == 0) return null;
        return all.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault(t => !System.Text.RegularExpressions.Regex.IsMatch(t.Name, "_(n|nm|nrm|normal|s|spec)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) ?? all[0];
    }

    /// <summary>Original durch ein eigenes Bild ersetzen. Relief und Glanz des Originals würden nicht mehr passen und werden deshalb glatt.</summary>
    internal static void WriteReplace(string gtaPath, string cacheFile, string image, string name, string file)
    {
        YtdFile old = null;
        if (Load(cacheFile) is { } c && c.Files.TryGetValue(name, out var where) && Directory.Exists(gtaPath) && Raw(gtaPath, where) is { } data) { old = new YtdFile(); old.Load(data); }
        var all = old?.TextureDict?.Textures?.data_items; if (all == null || all.Length < 2) { WriteYtd(image, all?.Length == 1 ? all[0].Name : name, file); return; }
        var main = Main(old, name); var list = new List<Texture>(); var tmp = Textures.TempDir();
        try
        {
            foreach (var t in all)
            {
                if (t == main) { list.Add(Textures.BuildTexture(image, t.Name, TextureFormat.D3DFMT_DXT5, false)); continue; }
                var px = Textures.FullPixels(t, tmp); var flat = new byte[64 * 64 * 4]; for (int i = 0; i < flat.Length; i++) flat[i] = px[i % 4];
                var png = Path.Combine(tmp, $"glatt_{list.Count}.png"); File.WriteAllBytes(png, Png.EncodeBgra(flat, 64, 64)); list.Add(Textures.BuildTexture(png, t.Name, TextureFormat.D3DFMT_DXT5, false));
            }
            var d = new TextureDictionary(); d.BuildFromTextureList(list); var bytes = new YtdFile { TextureDict = d }.Save(); var back = new YtdFile(); back.Load(bytes);
            if (back.TextureDict?.Textures?.data_items?.Length != all.Length) throw new UserError($"{Path.GetFileName(file)} konnte nicht erstellt werden.");
            File.WriteAllBytes(file, bytes);
        }
        finally { Textures.TryDelete(tmp); }
    }

    internal static void WritePng(Texture t, string file)
    {
        var tmp = Textures.TempDir();
        try { var px = Textures.FullPixels(t, tmp); File.WriteAllBytes(file, Png.EncodeBgra(px, t.Width, t.Height)); }
        finally { Textures.TryDelete(tmp); }
    }

    // ================================================================ Modelle als Rohdaten

    /// <summary>
    /// Höchste Detailstufe als Rohdaten: je Teil Position, Normale (three-Achsen), UV 0 und UV 1 in derselben Reihenfolge wie in der Datei.
    /// So lassen sich Änderungen punktgenau in die Datei zurückschreiben.
    /// </summary>
    static List<object> WriteMesh(Stream s, YddFile ydd)
    {
        var parts = new List<object>();
        using var w = new BinaryWriter(s, Encoding.UTF8, true);
        foreach (var g in Top(ydd))
        {
            var vd = g.VertexData; int n = vd.VertexCount; var flags = vd.Info.Flags;
            bool n0 = (flags & (1u << 3)) != 0, u0 = (flags & (1u << 6)) != 0, u1 = (flags & (1u << 7)) != 0;
            long at = s.Position;
            static float Ok(float f) => float.IsFinite(f) ? f : 0;
            for (int v = 0; v < n; v++) { var p = Model3D.Read(vd, v, 0); w.Write(Ok(p.X)); w.Write(Ok(p.Z)); w.Write(-Ok(p.Y)); }
            for (int v = 0; v < n; v++) { var p = n0 ? Model3D.Read(vd, v, 3) : Vector4.UnitZ; w.Write(Ok(p.X)); w.Write(Ok(p.Z)); w.Write(-Ok(p.Y)); }
            for (int v = 0; v < n; v++) { var p = u0 ? Model3D.Read(vd, v, 6) : Vector4.Zero; w.Write(Ok(p.X)); w.Write(Ok(p.Y)); }
            if (u1) for (int v = 0; v < n; v++) { var p = Model3D.Read(vd, v, 7); w.Write(Ok(p.X)); w.Write(Ok(p.Y)); }
            bool c0 = (flags & (1u << 4)) != 0;
            if (c0) for (int v = 0; v < n; v++) { var p = Model3D.Read(vd, v, 4); w.Write(Ok(p.X)); w.Write(Ok(p.Y)); w.Write(Ok(p.Z)); w.Write(Ok(p.W)); }
            foreach (var i in g.IndexBuffer.Indices) w.Write((uint)i);
            parts.Add(new { at, verts = n, idx = g.IndexBuffer.Indices.Length, uv1 = u1, col = c0, tex = DiffuseName(g.Shader), shader = g.Shader?.Name.ToString(), mask = (int)(ModelOf(ydd, g)?.RenderMaskFlags ?? 0), bucket = (int)(g.Shader?.RenderBucket ?? 0) });
        }
        return parts;
    }

    static DrawableModel ModelOf(YddFile ydd, DrawableGeometry g) => ydd.Drawables.Where(d => d != null).SelectMany(d => d.AllModels ?? Array.Empty<DrawableModel>()).FirstOrDefault(m => m?.Geometries != null && m.Geometries.Contains(g));

    static IEnumerable<DrawableGeometry> Top(YddFile ydd) =>
        (ydd.Drawables ?? Array.Empty<Drawable>()).Where(d => d != null).SelectMany(d => d.DrawableModels?.High ?? d.AllModels ?? Array.Empty<DrawableModel>())
            .Where(m => m?.Geometries != null).SelectMany(m => m.Geometries).Where(g => g?.VertexData?.VertexBytes != null && g.IndexBuffer?.Indices != null);

    static string DiffuseName(ShaderFX s)
    {
        var ps = s?.ParametersList?.Parameters; var hs = s?.ParametersList?.Hashes; if (ps == null || hs == null) return null;
        for (int i = 0; i < ps.Length && i < hs.Length; i++) if (hs[i].ToString().Equals("DiffuseSampler", StringComparison.OrdinalIgnoreCase) && ps[i]?.Data is TextureBase t) return t.Name;
        return null;
    }

    public static object MeshOf(string file, string outFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        using var s = File.Create(outFile);
        return new { parts = WriteMesh(s, Clothing.LoadYdd(file)) };
    }

    /// <summary>Körper für die Ansicht: Grundkörper mit freier Haut in Unterwäsche (Mann: Shorts, Frau: BH und Slip).</summary>
    public static object Body(string gtaPath, string clothesCache, string cacheDir, string ped)
    {
        if (!Freemode.Peds.Contains(ped)) throw new UserError("Unbekannter Körper.");
        bool f = ped == "mp_f_freemode_01";
        var want = new List<(string comp, int idx)> { ("head", f ? 21 : 0), ("uppr", 15), ("lowr", f ? 15 : 14), ("feet", 5) };
        if (f) want.Add(("jbib", 15));
        Directory.CreateDirectory(cacheDir);
        var bin = Path.Combine(cacheDir, ped + ".bin"); var info = Path.Combine(cacheDir, ped + ".json");
        if (!File.Exists(bin) || !File.Exists(info))
        {
            Freemode.RequireGta(gtaPath);
            if (!File.Exists(clothesCache)) Freemode.BuildCatalog(gtaPath, clothesCache);
            Program.Progress("Körper wird aus GTA geladen (einmalig) …", 30);
            var comps = new List<object>(); var tmp = Textures.TempDir();
            try
            {
                using (var s = File.Create(bin + ".neu"))
                    foreach (var (comp, idx) in want)
                    {
                        var (model, tex, _) = Freemode.ExtractItem(gtaPath, clothesCache, $"{ped}||{comp}|{idx}", Path.Combine(tmp, comp));
                        var parts = WriteMesh(s, Clothing.LoadYdd(model));
                        string png = null;
                        var y = tex.FirstOrDefault(t => t.EndsWith("_a_whi.ytd")) ?? tex.FirstOrDefault();
                        if (y != null) { png = $"{ped}_{comp}.png"; var d = new YtdFile(); d.Load(File.ReadAllBytes(y)); WritePng(d.TextureDict.Textures.data_items[0], Path.Combine(cacheDir, png)); }
                        comps.Add(new { comp, parts, tex = png });
                    }
                File.Move(bin + ".neu", bin, true);
                File.WriteAllText(info, JsonSerializer.Serialize(comps, Program.JsonOpts));
            }
            finally { Textures.TryDelete(tmp); if (File.Exists(bin + ".neu")) File.Delete(bin + ".neu"); }
        }
        return new { bin, dir = cacheDir, comps = JsonNode.Parse(File.ReadAllText(info)) };
    }

    // ================================================================ Frisur formen

    /// <summary>
    /// Neue Punkte der höchsten Detailstufe (three-Achsen, Reihenfolge wie bei MeshOf) und abgeschnittene Dreiecke in die Datei schreiben.
    /// Die gröberen Stufen folgen den nächstgelegenen Punkten.
    /// </summary>
    public static object Reshape(string file, string posFile, string cutFile, string backupDir)
    {
        var ydd = Clothing.LoadYdd(file); var top = Top(ydd).ToList();
        var raw = File.ReadAllBytes(posFile); var cut = File.Exists(cutFile) ? File.ReadAllBytes(cutFile) : Array.Empty<byte>();
        int need = top.Sum(g => g.VertexData.VertexCount) * 12, tris = top.Sum(g => g.IndexBuffer.Indices.Length / 3);
        if (raw.Length != need) throw new UserError("Die Frisur wurde inzwischen geändert. Bitte neu öffnen.");
        if (cut.Length != 0 && cut.Length != tris) throw new UserError("Die Frisur wurde inzwischen geändert. Bitte neu öffnen.");
        var old = new List<Vector3>(); var delta = new List<Vector3>(); var gone = new List<bool>();
        int o = 0, t0 = 0;
        foreach (var g in top)
        {
            var vd = g.VertexData; int off = vd.Info.GetComponentOffset(0), stride = vd.Info.Stride, first = old.Count;
            for (int v = 0; v < vd.VertexCount; v++, o += 12)
            {
                float x = BitConverter.ToSingle(raw, o), y = BitConverter.ToSingle(raw, o + 4), z = BitConverter.ToSingle(raw, o + 8);
                if (!float.IsFinite(x + y + z) || Math.Abs(x) + Math.Abs(y) + Math.Abs(z) > 20) throw new UserError("Die Form enthält ungültige Punkte.");
                var p = Model3D.Read(vd, v, 0); var a = new Vector3(p.X, p.Y, p.Z); var b = new Vector3(x, -z, y);
                old.Add(a); delta.Add(b - a); gone.Add(false); Put(vd, v * stride + off, b);
            }
            if (cut.Length > 0)
            {
                var ib = g.IndexBuffer.Indices; var used = new bool[vd.VertexCount]; var dead = new bool[vd.VertexCount];
                for (int t = 0; t < ib.Length / 3; t++)
                {
                    bool c = cut[t0 + t] != 0;
                    for (int k = 0; k < 3; k++) if (c) dead[ib[t * 3 + k]] = true; else used[ib[t * 3 + k]] = true;
                    if (c) ib[t * 3 + 1] = ib[t * 3 + 2] = ib[t * 3];   // Dreieck ohne Fläche: bleibt in der Datei, ist aber unsichtbar
                }
                for (int v = 0; v < dead.Length; v++) gone[first + v] = dead[v] && !used[v];
            }
            t0 += g.IndexBuffer.Indices.Length / 3; Bounds(g);
        }
        // gröbere Stufen
        const float cell = 0.03f; var grid = new Dictionary<(int, int, int), List<int>>();
        (int, int, int) Key(Vector3 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));
        for (int i = 0; i < old.Count; i++) { var k = Key(old[i]); if (!grid.TryGetValue(k, out var l)) grid[k] = l = new(); l.Add(i); }
        int Near(Vector3 p)
        {
            var (x, y, z) = Key(p); int best = -1; float bd = float.MaxValue;
            for (int r = 1; r <= 4 && best < 0; r++)
                for (int a = -r; a <= r; a++) for (int b = -r; b <= r; b++) for (int c = -r; c <= r; c++)
                    if (grid.TryGetValue((x + a, y + b, z + c), out var l)) foreach (var i in l) { var d = Vector3.DistanceSquared(old[i], p); if (d < bd) { bd = d; best = i; } }
            return best;
        }
        foreach (var g in Clothing.Geometries(ydd).Except(top).ToList())
        {
            var vd = g.VertexData; int off = vd.Info.GetComponentOffset(0), stride = vd.Info.Stride; var dead = new bool[vd.VertexCount];
            for (int v = 0; v < vd.VertexCount; v++)
            {
                var p = Model3D.Read(vd, v, 0); var a = new Vector3(p.X, p.Y, p.Z); int i = Near(a); if (i < 0) continue;
                Put(vd, v * stride + off, a + delta[i]); dead[v] = gone[i];
            }
            var ib = g.IndexBuffer?.Indices;
            if (ib != null) for (int t = 0; t + 2 < ib.Length; t += 3) if (dead[ib[t]] && dead[ib[t + 1]] && dead[ib[t + 2]]) ib[t + 1] = ib[t + 2] = ib[t];
            Bounds(g);
        }
        var bytes = ydd.Save();
        var back = new YddFile(); back.Load(bytes);
        if (Top(back).Sum(g => g.VertexData.VertexCount) * 12 != need) throw new UserError("Die Frisur konnte nicht gespeichert werden. Es wurde nichts verändert.");
        Session.Backup(file, backupDir); File.WriteAllBytes(file, bytes);
        return new { ok = true, moved = delta.Count(d => d.LengthSquared() > 1e-10f), removed = cut.Count(x => x != 0) };
    }

    static void Put(VertexData vd, int o, Vector3 p)
    {
        if (vd.Info.GetComponentType(0) != VertexComponentType.Float3) throw new UserError("Dieses Modell speichert seine Punkte in einem Format, das sich nicht formen lässt.");
        BitConverter.TryWriteBytes(new Span<byte>(vd.VertexBytes, o, 4), p.X); BitConverter.TryWriteBytes(new Span<byte>(vd.VertexBytes, o + 4, 4), p.Y); BitConverter.TryWriteBytes(new Span<byte>(vd.VertexBytes, o + 8, 4), p.Z);
    }
    static void Bounds(DrawableGeometry g)
    {
        var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue);
        for (int v = 0; v < g.VertexData.VertexCount; v++) { var p = Model3D.Read(g.VertexData, v, 0); var q = new Vector3(p.X, p.Y, p.Z); mn = Vector3.Min(mn, q); mx = Vector3.Max(mx, q); }
        g.AABB = new AABB_s { Min = new Vector4(mn, g.AABB.Min.W), Max = new Vector4(mx, g.AABB.Max.W) };
    }

    // ================================================================ Schreiben

    /// <summary>Ein Bild als .ytd mit genau einer Textur (Format und Mipmaps wie bei GTA).</summary>
    public static void WriteYtd(string image, string name, string file)
    {
        var t = Textures.BuildTexture(image, name, TextureFormat.D3DFMT_DXT5, false);
        var d = new TextureDictionary(); d.BuildFromTextureList(new List<Texture> { t });
        var bytes = new YtdFile { TextureDict = d }.Save();
        var back = new YtdFile(); back.Load(bytes);
        if (back.TextureDict?.Textures?.data_items?.Length != 1) throw new UserError($"{Path.GetFileName(file)} konnte nicht erstellt werden.");
        File.WriteAllBytes(file, bytes);
    }

    static string Esc(string s) => System.Security.SecurityElement.Escape(s ?? "");
    static string N(float v) => v.ToString("0.000000", Inv);

    public static string OverlayXml(IEnumerable<Preset> list)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<PedDecorationCollection>\r\n  <bRequiredForSync value=\"true\" />\r\n  <presets>\r\n");
        foreach (var p in list)
            sb.Append($"    <Item>\r\n      <uvPos x=\"{N(p.X)}\" y=\"{N(p.Y)}\" />\r\n      <scale x=\"{N(p.W)}\" y=\"{N(p.H)}\" />\r\n      <rotation value=\"{N(p.R)}\" />\r\n      <nameHash>{Esc(p.Name)}</nameHash>\r\n      <txdHash>{Esc(p.Txd)}</txdHash>\r\n      <txtHash>{Esc(p.Tex)}</txtHash>\r\n      <zone>{Esc(p.Zone)}</zone>\r\n      <type>{Esc(p.Type)}</type>\r\n      <faction>FM</faction>\r\n      <garment>All</garment>\r\n      <gender>{(p.Gender == "f" ? "GENDER_FEMALE" : p.Gender == "m" ? "GENDER_MALE" : "GENDER_DONTCARE")}</gender>\r\n      <award />\r\n      <awardLevel />\r\n    </Item>\r\n");
        return sb.Append("  </presets>\r\n</PedDecorationCollection>\r\n").ToString();
    }

    /// <summary>Körperstelle in den Worten von shop_tattoo.meta (Gruppe, Blickrichtung).</summary>
    static (string group, string facing) Place(Preset p, bool hair)
    {
        if (hair) return ("hairOverlay", "TATTOO_FRONT");
        float x = ((p.X % 1) + 1) % 1, y = p.Y; bool full = Math.Abs(p.H) > 0.3f;
        switch (p.Zone)
        {
            case "ZONE_HEAD": return y > 0.42f ? ("FACE", "TATTOO_FRONT") : x < 0.4f ? ("NECK_RIGHT_FULL", "TATTOO_FRONT_RIGHT") : x > 0.6f ? ("NECK_LEFT_FULL", "TATTOO_FRONT_LEFT") : ("NECK_FRONT", "TATTOO_FRONT");
            case "ZONE_TORSO":
                if (x < 0.5f) return (full ? "BACK_FULL" : y > 0.55f ? "BACK_UPPER" : "BACK_LOWER", "TATTOO_BACK");
                return y < 0.5f ? ("STOMACH_FULL", "TATTOO_STOMACH") : Math.Abs(p.W) > 0.16f ? ("CHEST_FULL", "TATTOO_CHEST") : (x < 0.737f ? "CHEST_RIGHT" : "CHEST_LEFT", "TATTOO_CHEST");
        }
        string side = p.Zone.Contains("LEFT") ? "LEFT" : "RIGHT", part = p.Zone.EndsWith("ARM") ? "ARM" : "LEG";
        if (part == "ARM" && y < 0.3f) return ($"HAND_{side}", $"TATTOO_{side}");
        return ($"{part}_{side}_{(full ? "FULL" : y > 0.55f ? "UPPER" : "LOWER")}_SLEEVE", $"TATTOO_{side}");
    }

    public static string ShopXml(string coll, IEnumerable<(Preset p, int cost, bool hair)> list)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<TattooShopItemArray>\r\n  <TattooShopItems>\r\n");
        foreach (var (p, cost, hair) in list)
        {
            var (group, facing) = Place(p, hair);
            sb.Append($"    <Item>\r\n      <id value=\"0\" />\r\n      <cost value=\"{Math.Clamp(cost, 0, 1000000)}\" />\r\n      <textLabel>{(hair ? "" : Esc(p.Name))}</textLabel>\r\n      <collection>{Esc(coll)}</collection>\r\n      <preset>{Esc(p.Name)}</preset>\r\n      <zone>{p.Zone.Replace("ZONE_", "PDZ_")}</zone>\r\n      <eFacing>{facing}</eFacing>\r\n      <updateGroup>{group}</updateGroup>\r\n      <eFaction>{(p.Gender == "f" ? "TATTOO_MP_FM_F" : "TATTOO_MP_FM")}</eFaction>\r\n      <lockHash />\r\n    </Item>\r\n");
        }
        return sb.Append("  </TattooShopItems>\r\n</TattooShopItemArray>\r\n").ToString();
    }

    public static string Collection(string name)
    {
        var n = Regex.Replace((name ?? "").Trim().ToLowerInvariant(), "[^a-z0-9_]+", "_").Trim('_');
        if (n.EndsWith("_overlays")) n = n[..^9];
        if (n.Length == 0) n = "meine_tattoos";
        if (char.IsDigit(n[0])) n = "t_" + n;
        return n + "_overlays";
    }
}
