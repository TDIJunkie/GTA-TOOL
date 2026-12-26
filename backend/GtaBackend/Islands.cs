using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Insel Studio. Die Form (Höhen, Bodenarten, Pflanzen) rechnet die Oberfläche (islandgen.js); hier entstehen daraus die GTA-Dateien:
///   &lt;name&gt;_g_X_Y.ydr   Gelände in Kacheln (Shader terrain_cb_w_4lyr, drei Detailstufen)
///   &lt;name&gt;_k_X_Y.ybn   Kollision in Weltkoordinaten; Bodenart und automatisches Gras stehen am Material
///   &lt;name&gt;_boden.ytd   vier Bodentexturen + Normalmaps
///   &lt;name&gt;.ytyp, &lt;name&gt;.ymap (Gelände), &lt;name&gt;_pflanzen_X_Y.ymap
/// insel.json merkt sich die Regler, damit man später weiterbauen kann. Original-Dateien von GTA werden nicht angefasst.
/// </summary>
public static class Islands
{
    public const string NotesName = "insel.json", LuaFile = "insel.lua";
    const int Chunk = 32, ColChunk = 64;
    const float TerrainLod = 3000;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string Stream(string s) => Path.Combine(s, "stream");
    static string N(float v) => v.ToString("0.#####", Inv);

    public class Mat { public int Type { get; set; } public int Proc { get; set; } }
    public class Plant { public string M { get; set; } public float X { get; set; } public float Y { get; set; } public float Z { get; set; } public float R { get; set; } public float S { get; set; } = 1; public float L { get; set; } }
    public class Layer { public string Id { get; set; } public string Png { get; set; } public string Normal { get; set; } }
    public class Spec
    {
        public string Name { get; set; }
        public int Count { get; set; }                 // Felder je Seite (Vielfaches von 32)
        public float Cell { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Heading { get; set; }
        public float Tile { get; set; } = 5;           // Meter je Wiederholung der Bodentextur
        public float Deep { get; set; } = -30;         // Tiefe am Rand
        public string Heights { get; set; }            // Dateien mit (Count+1)² Werten, Zeile 0 = Süden
        public string Blend { get; set; }              // je Punkt: Grün, Blau, Material
        public List<Mat> Mats { get; set; } = new();
        public List<Layer> Layers { get; set; } = new();
        public List<Plant> Plants { get; set; } = new();
    }

    // ================================================================ Bauen

    class Grid
    {
        public int N; public float Cell; public float[] H; public byte[] B;
        public float At(int i, int j) => H[Math.Clamp(j, 0, N) * (N + 1) + Math.Clamp(i, 0, N)];
        public Vector3 Pos(int i, int j) => new((i - N / 2) * Cell, (j - N / 2) * Cell, At(i, j));
        public Vector3 Normal(int i, int j)
        {
            int a = Math.Max(0, i - 1), b = Math.Min(N, i + 1), c = Math.Max(0, j - 1), d = Math.Min(N, j + 1);
            return Vector3.Normalize(new Vector3(-(At(b, j) - At(a, j)) / ((b - a) * Cell), -(At(i, d) - At(i, c)) / ((d - c) * Cell), 1));
        }
        public byte V(int i, int j, int k) => B[(j * (N + 1) + i) * 3 + k];
    }

    static string Shader(string name)
    {
        var sb = new StringBuilder("<Item><Name>terrain_cb_w_4lyr</Name><FileName>terrain_cb_w_4lyr.sps</FileName><RenderBucket value=\"0\" /><Parameters>");
        for (int i = 0; i < 4; i++)
            sb.Append($"<Item name=\"TextureSampler_layer{i}\" type=\"Texture\"><Name>{name}_b{i}</Name></Item><Item name=\"BumpSampler_layer{i}\" type=\"Texture\"><Name>{name}_b{i}_n</Name></Item>");
        void V(string p, string x, string y = "0", string z = "0", string w = "0") => sb.Append($"<Item name=\"{p}\" type=\"Vector\" x=\"{x}\" y=\"{y}\" z=\"{z}\" w=\"{w}\" />");
        V("materialWetnessMultiplier", "0.3", "0.6", "0.4", "0.6"); V("bumpSelfShadowAmount", "0.3"); V("bumpiness", "1"); V("specularIntensityMult", "0"); V("specularFalloffMult", "32");
        return sb.Append("</Parameters></Item>").ToString();
    }

    /// <summary>Eine Detailstufe einer Kachel. Am Rand hängt eine Schürze nach unten, damit zwischen verschiedenen Detailstufen keine Lücken entstehen.</summary>
    static string Lod(Grid g, int ci, int cj, int step, float tile, Vector3 origin, ref Vector3 mn, ref Vector3 mx)
    {
        int m = Chunk / step, side = m + 1;
        var data = new StringBuilder(side * side * 110); var ids = new List<int>();
        Vector3 a = new(float.MaxValue), b = new(float.MinValue);
        // UV bleibt über Kachelgrenzen hinweg gleich, aber mit kleinen Zahlen
        float ou = MathF.Floor(origin.X / tile), ov = MathF.Floor(-origin.Y / tile);
        int count = 0;
        int Vert(int i, int j, float drop)
        {
            var w = g.Pos(i, j); var p = new Vector3(w.X - origin.X, w.Y - origin.Y, w.Z - drop); var n = g.Normal(i, j);
            var t = Vector3.Normalize(new Vector3(1, 0, 0) - n * n.X);
            a = Vector3.Min(a, p); b = Vector3.Max(b, p);
            data.Append(N(p.X)).Append(' ').Append(N(p.Y)).Append(' ').Append(N(p.Z)).Append(' ')
                .Append(N(n.X)).Append(' ').Append(N(n.Y)).Append(' ').Append(N(n.Z)).Append(" 255 0 0 255 0 ").Append(g.V(i, j, 0)).Append(' ').Append(g.V(i, j, 1)).Append(" 0 ")
                .Append(N(w.X / tile - ou)).Append(' ').Append(N(-w.Y / tile - ov)).Append(' ')
                .Append(N(t.X)).Append(' ').Append(N(t.Y)).Append(' ').Append(N(t.Z)).Append(" 1\n");
            return count++;
        }
        for (int j = 0; j <= m; j++) for (int i = 0; i <= m; i++) Vert(ci + i * step, cj + j * step, 0);
        for (int j = 0; j < m; j++)
            for (int i = 0; i < m; i++)
            {
                int p = j * side + i;
                ids.AddRange(new[] { p, p + 1, p + side + 1, p, p + side + 1, p + side });
            }
        float skirt = 0.5f + step * g.Cell * 0.7f;
        void Edge(Func<int, (int i, int j)> at)
        {
            int last = -1, lastTop = -1;
            for (int k = 0; k <= m; k++)
            {
                var (i, j) = at(k); int top = j * side + i, low = Vert(ci + i * step, cj + j * step, skirt);
                if (last >= 0) ids.AddRange(new[] { lastTop, last, low, lastTop, low, top });
                last = low; lastTop = top;
            }
        }
        Edge(k => (k, 0)); Edge(k => (m, k)); Edge(k => (m - k, m)); Edge(k => (0, m - k));
        mn = Vector3.Min(mn, a); mx = Vector3.Max(mx, b);
        string Box(string t, Vector3 c) => $"<{t} x=\"{N(c.X)}\" y=\"{N(c.Y)}\" z=\"{N(c.Z)}\" w=\"{N(c.X)}\" />";
        return "<Item><RenderMask value=\"255\" /><Flags value=\"0\" /><HasSkin value=\"0\" /><BoneIndex value=\"0\" /><Unknown1 value=\"0\" /><Geometries><Item><ShaderIndex value=\"0\" />"
            + Box("BoundingBoxMin", a) + Box("BoundingBoxMax", b)
            + "<VertexBuffer><Flags value=\"0\" /><Layout type=\"GTAV1\"><Position /><Normal /><Colour0 /><Colour1 /><TexCoord0 /><Tangent /></Layout><Data>\n" + data
            + "</Data></VertexBuffer><IndexBuffer><Data>" + string.Join(' ', ids) + "</Data></IndexBuffer></Item></Geometries></Item>";
    }

    static (Vector3 mn, Vector3 mx) Tile(Grid g, Spec s, string name, int ci, int cj, Vector3 origin, string file)
    {
        Vector3 mn = new(float.MaxValue), mx = new(float.MinValue);
        // weit unter Wasser reicht grob
        float top = float.MinValue;
        for (int j = cj; j <= cj + Chunk; j++) for (int i = ci; i <= ci + Chunk; i++) top = Math.Max(top, g.At(i, j));
        bool coarse = top < -5;
        string hi = Lod(g, ci, cj, coarse ? 2 : 1, s.Tile, origin, ref mn, ref mx), med = Lod(g, ci, cj, coarse ? 4 : 2, s.Tile, origin, ref mn, ref mx), low = Lod(g, ci, cj, coarse ? 8 : 4, s.Tile, origin, ref mn, ref mx);
        var c = (mn + mx) / 2;
        string V3(string t, Vector3 v) => $"<{t} x=\"{N(v.X)}\" y=\"{N(v.Y)}\" z=\"{N(v.Z)}\" />";
        var xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><Drawable><Name>{name}.#dr</Name>{V3("BoundingSphereCenter", c)}<BoundingSphereRadius value=\"{N((mx - c).Length())}\" />{V3("BoundingBoxMin", mn)}{V3("BoundingBoxMax", mx)}"
            + "<LodDistHigh value=\"300\" /><LodDistMed value=\"800\" /><LodDistLow value=\"9998\" /><LodDistVlow value=\"9998\" /><FlagsHigh value=\"1\" /><FlagsMed value=\"1\" /><FlagsLow value=\"1\" /><FlagsVlow value=\"0\" />"
            + $"<ShaderGroup><Shaders>{Shader(s.Name)}</Shaders></ShaderGroup><DrawableModelsHigh>{hi}</DrawableModelsHigh><DrawableModelsMedium>{med}</DrawableModelsMedium><DrawableModelsLow>{low}</DrawableModelsLow><Lights /></Drawable>";
        File.WriteAllBytes(file, XmlYdr.GetYdr(xml).Save());
        return (mn, mx);
    }

    static float[] Floats(string f) { var b = File.ReadAllBytes(f); var a = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, a, 0, a.Length * 4); return a; }

    static bool Mine(string island, string file)
    {
        var n = Path.GetFileName(file);
        return Regex.IsMatch(n, "^" + Regex.Escape(island) + @"(\.(ytyp|ymap)|_boden\.ytd|_g_\d+_\d+\.ydr|_k_\d+_\d+\.ybn|_pflanzen_\d+_\d+\.ymap)$", RegexOptions.IgnoreCase);
    }

    static string Check(string name)
    {
        name = (name ?? "").Trim().ToLowerInvariant();
        if (!Regex.IsMatch(name, "^[a-z][a-z0-9_]{1,23}$")) throw new UserError("Der Name darf nur a–z, 0–9 und _ enthalten, muss mit einem Buchstaben anfangen und höchstens 24 Zeichen lang sein.");
        return name;
    }

    public static object Build(string sessionDir, string specFile, string propsCache)
    {
        Props.Load(propsCache);
        var s = JsonSerializer.Deserialize<Spec>(File.ReadAllText(specFile), Program.JsonOpts) ?? throw new UserError("Die Insel ist unvollständig angekommen.");
        s.Name = Check(s.Name);
        if (s.Count < Chunk || s.Count % Chunk != 0 || s.Count > 512 || !(s.Cell > 0.2f)) throw new UserError("Die Größe der Insel ist ungültig.");
        var g = new Grid { N = s.Count, Cell = s.Cell, H = Floats(s.Heights), B = File.ReadAllBytes(s.Blend) };
        int want = (s.Count + 1) * (s.Count + 1);
        if (g.H.Length != want || g.B.Length != want * 3 || g.H.Any(v => !float.IsFinite(v))) throw new UserError("Die Insel ist unvollständig angekommen.");
        if (s.Mats.Count == 0 || s.Layers.Count != 4) throw new UserError("Der Insel fehlen Bodenarten.");

        // Erst alles in einen Zwischenordner, dann austauschen: ein Fehler lässt die alte Fassung heil
        var stream = Stream(sessionDir); Directory.CreateDirectory(stream);
        var tmp = Path.Combine(sessionDir, "insel-bau-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(tmp);
        try
        {
            float rad = s.Heading * MathF.PI / 180, cos = MathF.Cos(rad), sin = MathF.Sin(rad);
            Vector3 World(Vector3 p) => new(s.X + p.X * cos - p.Y * sin, s.Y + p.X * sin + p.Y * cos, p.Z);
            var turn = Quaternion.Normalize(Quaternion.Invert(Quaternion.RotationAxis(Vector3.UnitZ, rad))).ToVector4();

            // Gelände
            var jobs = new List<(int x, int y)>();
            int tiles = s.Count / Chunk;
            for (int y = 0; y < tiles; y++)
                for (int x = 0; x < tiles; x++)
                {
                    float top = float.MinValue;
                    for (int j = y * Chunk; j <= (y + 1) * Chunk; j++) for (int i = x * Chunk; i <= (x + 1) * Chunk; i++) top = Math.Max(top, g.At(i, j));
                    if (top > s.Deep + 0.4f) jobs.Add((x, y));
                }
            if (jobs.Count == 0) throw new UserError("Die Insel liegt komplett unter Wasser.");
            var done = new (string name, Vector3 origin, Vector3 mn, Vector3 mx)[jobs.Count];
            JenkIndex.Ensure("terrain_cb_w_4lyr"); JenkIndex.Ensure("terrain_cb_w_4lyr.sps");
            int count = 0;
            Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)) }, k =>
            {
                var (x, y) = jobs[k]; var n = $"{s.Name}_g_{x}_{y}";
                var o = new Vector3((x * Chunk + Chunk / 2 - s.Count / 2) * s.Cell, (y * Chunk + Chunk / 2 - s.Count / 2) * s.Cell, 0);
                var (mn, mx) = Tile(g, s, n, x * Chunk, y * Chunk, o, Path.Combine(tmp, n + ".ydr"));
                done[k] = (n, o, mn, mx);
                Interlocked.Increment(ref count);
            });

            // Kollision
            int cols = 0;
            for (int y = 0; y < s.Count; y += ColChunk)
                for (int x = 0; x < s.Count; x += ColChunk)
                {
                    var mesh = new Collision.Mesh(); int x1 = Math.Min(s.Count, x + ColChunk), y1 = Math.Min(s.Count, y + ColChunk);
                    var map = new Dictionary<int, int>();
                    int At(int i, int j) { int key = j * (s.Count + 1) + i; if (!map.TryGetValue(key, out var v)) map[key] = v = mesh.Point(World(g.Pos(i, j))); return v; }
                    for (int cy = y; cy < y1; cy += Chunk)
                        for (int cx = x; cx < x1; cx += Chunk)
                        {
                            if (!jobs.Contains((cx / Chunk, cy / Chunk))) continue;
                            for (int j = cy; j < cy + Chunk; j++)
                                for (int i = cx; i < cx + Chunk; i++)
                                {
                                    var m = s.Mats[Math.Min(g.V(i, j, 2), s.Mats.Count - 1)];
                                    var bm = new BoundMaterial_s { Type = (byte)Math.Clamp(m.Type, 0, 255), ProceduralId = (byte)Math.Clamp(m.Proc, 0, 255) };
                                    int a = At(i, j), b = At(i + 1, j), c = At(i + 1, j + 1), d = At(i, j + 1);
                                    mesh.Triangle(a, b, c, bm); mesh.Triangle(a, c, d, bm);
                                }
                        }
                    if (mesh.Empty) continue;
                    var yb = new YbnFile();
                    var root = Collision.Combine(new List<Bounds> { mesh.Build(false) }, yb);
                    yb.Bounds = root; root.OwnerYbn = yb;
                    File.WriteAllBytes(Path.Combine(tmp, $"{s.Name}_k_{x / ColChunk}_{y / ColChunk}.ybn"), yb.Save());
                    cols++;
                }

            // Texturen
            var ytd = new YtdFile { TextureDict = new TextureDictionary() };
            var list = new List<Texture>();
            for (int i = 0; i < 4; i++)
            {
                list.Add(Textures.BuildTexture(s.Layers[i].Png, $"{s.Name}_b{i}", TextureFormat.D3DFMT_DXT1, false));
                list.Add(Textures.BuildTexture(s.Layers[i].Normal, $"{s.Name}_b{i}_n", TextureFormat.D3DFMT_DXT1, false));
            }
            ytd.TextureDict.BuildFromTextureList(list);
            File.WriteAllBytes(Path.Combine(tmp, s.Name + "_boden.ytd"), ytd.Save());

            // Definitionen und Karten
            var sizes = new Dictionary<uint, OwnMap.Size>();
            var typ = new YtypFile { NameHash = JenkHash.GenHash(s.Name), AllArchetypes = Array.Empty<Archetype>() };
            typ._CMapTypes = new CMapTypes { name = JenkHash.GenHash(s.Name) };
            var land = new List<OwnMap.Item>();
            foreach (var t in done)
            {
                var arch = typ.AddArchetype(); var bd = arch._BaseArchetypeDef;
                bd.name = bd.assetName = JenkHash.GenHash(t.name); bd.textureDictionary = JenkHash.GenHash(s.Name + "_boden");
                bd.assetType = rage__fwArchetypeDef__eAssetType.ASSET_TYPE_DRAWABLE; bd.lodDist = TerrainLod; bd.hdTextureDist = 100; bd.flags = 32;
                bd.bbMin = t.mn; bd.bbMax = t.mx; bd.bsCentre = (t.mn + t.mx) / 2; bd.bsRadius = (t.mx - t.mn).Length() / 2;
                arch._BaseArchetypeDef = bd; JenkIndex.Ensure(t.name);
                sizes[bd.name.Hash] = new OwnMap.Size(t.mn, t.mx, TerrainLod);
                land.Add(new OwnMap.Item { D = new CEntityDef { archetypeName = bd.name, position = World(t.origin), rotation = turn, scaleXY = 1, scaleZ = 1, lodDist = TerrainLod, ambientOcclusionMultiplier = 255, artificialAmbientOcclusion = 255 } });
            }
            File.WriteAllBytes(Path.Combine(tmp, s.Name + ".ytyp"), typ.Save());
            OwnMap.Size SizeOf(uint h) => sizes.TryGetValue(h, out var z) ? z : Props.BoxOf(h) is { } b ? new OwnMap.Size(b.min, b.max, 0) : null;
            File.WriteAllBytes(Path.Combine(tmp, s.Name + ".ymap"), OwnMap.Build(s.Name, land, SizeOf, TerrainLod));

            // Pflanzen in Feldern von 250 m, damit GTA immer nur die nahen lädt
            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase); int plants = 0;
            foreach (var grp in s.Plants.GroupBy(p => ((int)MathF.Floor(p.X / 250) + 8, (int)MathF.Floor(p.Y / 250) + 8)))
            {
                var items = new List<OwnMap.Item>();
                foreach (var p in grp)
                {
                    var h = JenkHash.GenHash(p.M.ToLowerInvariant());
                    if (Props.BoxOf(h) == null) { missing.Add(p.M); continue; }
                    JenkIndex.Ensure(p.M.ToLowerInvariant());
                    var q = Quaternion.Normalize(Quaternion.Invert(Quaternion.RotationAxis(Vector3.UnitZ, rad + p.R)));
                    items.Add(new OwnMap.Item { D = new CEntityDef { archetypeName = h, position = World(new Vector3(p.X, p.Y, p.Z)), rotation = q.ToVector4(), scaleXY = p.S, scaleZ = p.S, lodDist = p.L, ambientOcclusionMultiplier = 255, artificialAmbientOcclusion = 255 } });
                }
                if (items.Count == 0) continue;
                var n = $"{s.Name}_pflanzen_{grp.Key.Item1}_{grp.Key.Item2}";
                File.WriteAllBytes(Path.Combine(tmp, n + ".ymap"), OwnMap.Build(n, items, SizeOf, 20));
                plants += items.Count;
            }
            ReadBack(tmp, s.Name, jobs.Count);

            foreach (var f in Directory.GetFiles(stream).Where(f => Mine(s.Name, f))) File.Delete(f);
            long size = 0; int files = 0;
            foreach (var f in Directory.GetFiles(tmp)) { size += new FileInfo(f).Length; files++; File.Move(f, Path.Combine(stream, Path.GetFileName(f)), true); }
            return new { files, tiles = jobs.Count, collisions = cols, plants, size, missing = missing.OrderBy(x => x).ToList() };
        }
        finally { try { Directory.Delete(tmp, true); } catch { /* egal */ } }
    }

    /// <summary>Sofort zurücklesen: lieber hier ein Fehler als eine kaputte Insel im Spiel.</summary>
    static void ReadBack(string dir, string name, int tiles)
    {
        void Bad(string f) => throw new UserError($"{Path.GetFileName(f)} konnte nicht richtig gespeichert werden.");
        foreach (var f in Directory.GetFiles(dir, "*.ydr"))
        {
            var y = new YdrFile(); y.Load(File.ReadAllBytes(f)); var d = y.Drawable?.DrawableModels;
            if (d?.High?.Length != 1 || d.Med?.Length != 1 || d.Low?.Length != 1) Bad(f);
        }
        foreach (var f in Directory.GetFiles(dir, "*.ybn")) if (Collision.Load(f) is not BoundComposite { Children.data_items.Length: 1 }) Bad(f);
        var t = Mlo.LoadYtyp(Path.Combine(dir, name + ".ytyp"));
        if (t.AllArchetypes?.Length != tiles) Bad(name + ".ytyp");
    }

    // ================================================================ Regler, Name, Löschen

    static string NotesFile(string s) => Path.Combine(s, NotesName);
    static JsonObject Notes(string s)
    {
        var f = NotesFile(s);
        if (!File.Exists(f) && Session.FindOriginal(s)?.Dir is { } dir && File.Exists(Path.Combine(dir, NotesName)))
        {
            File.Copy(Path.Combine(dir, NotesName), f);
            if (Directory.Exists(Path.Combine(dir, "insel"))) foreach (var x in Directory.GetFiles(Path.Combine(dir, "insel"))) { Directory.CreateDirectory(Path.Combine(s, "insel")); File.Copy(x, Path.Combine(s, "insel", Path.GetFileName(x)), true); }
        }
        try { return File.Exists(f) ? JsonNode.Parse(File.ReadAllText(f)) as JsonObject ?? new() : new(); }
        catch { return new(); }
    }
    static void SaveNotes(string s, JsonObject n)
    {
        var f = NotesFile(s); File.WriteAllText(f + ".neu", n.ToJsonString()); File.Move(f + ".neu", f, true);
    }

    public static object Analyze(string sessionDir)
    {
        var notes = Notes(sessionDir); var warnings = new List<string>();
        var list = new List<object>();
        foreach (var (k, v) in notes)
        {
            if (v is not JsonObject) continue;
            list.Add(new { name = k, recipe = v, built = File.Exists(Path.Combine(Stream(sessionDir), k + ".ytyp")) });
        }
        if (list.Count == 0 && Directory.Exists(Stream(sessionDir)) && Directory.EnumerateFiles(Stream(sessionDir)).Any())
            warnings.Add("In dem Paket ist keine Insel aus dem Insel Studio. Bearbeiten lassen sich nur Inseln, die mit diesem Tool gebaut wurden (Datei insel.json im Paket).");
        return new { islands = list, warnings };
    }

    public static object Save(string sessionDir, string name, string recipe)
    {
        name = Check(name); var n = Notes(sessionDir);
        n[name] = JsonNode.Parse(recipe); SaveNotes(sessionDir, n);
        return new { name };
    }

    public static object Delete(string sessionDir, string name)
    {
        var n = Notes(sessionDir); n.Remove(name); SaveNotes(sessionDir, n);
        if (Directory.Exists(Stream(sessionDir))) foreach (var f in Directory.GetFiles(Stream(sessionDir)).Where(f => Mine(name, f))) File.Delete(f);
        return new { ok = true };
    }

    // ================================================================ Lage auf der Karte

    static (string gta, List<float[]> quads) water;
    static List<float[]> Water(string gtaPath)
    {
        if (water.gta == gtaPath && water.quads != null) return water.quads;
        var l = new List<float[]>();
        var rpf = new RpfFile(Path.Combine(gtaPath, "common.rpf"), "common.rpf"); rpf.ScanStructure(_ => { }, _ => { });
        var e = rpf.AllEntries.OfType<RpfFileEntry>().FirstOrDefault(x => x.Path.EndsWith(@"levels\gta5\water.xml", StringComparison.OrdinalIgnoreCase));
        if (e != null)
            foreach (var it in XDocument.Parse(Encoding.UTF8.GetString(rpf.ExtractFile(e)).TrimStart('\uFEFF')).Descendants("WaterQuads").Elements("Item"))
            {
                float V(string n) => float.Parse((string)it.Element(n)?.Attribute("value") ?? "0", Inv);
                if (Math.Abs(V("z")) < 0.05f) l.Add(new[] { V("minX"), V("maxX"), V("minY"), V("maxY") });
            }
        water = (gtaPath, l);
        return l;
    }

    /// <summary>Liegt der Kreis (Mitte, Radius) im Meer? Anteil Wasserfläche, Anteil Land und tiefster Meeresboden.</summary>
    public static object Site(string gtaPath, float x, float y, float radius)
    {
        var quads = Water(gtaPath); int all = 0, wet = 0, land = 0; float low = 0;
        for (int j = -8; j <= 8; j++)
            for (int i = -8; i <= 8; i++)
            {
                if (i * i + j * j > 64) continue;
                float px = x + i * radius / 8, py = y + j * radius / 8; all++;
                if (quads.Any(q => px >= q[0] && px <= q[1] && py >= q[2] && py <= q[3])) wet++;
                var (inside, mn, mx) = MapView.Heights(gtaPath, px, py);
                if (inside && mx > 6) land++;
                if (inside) low = Math.Min(low, mn);
            }
        return new { water = (float)wet / all, land = (float)land / all, floor = low, known = quads.Count > 0 };
    }

    // ================================================================ Export

    static string Lua(JsonObject notes)
    {
        var sb = new StringBuilder("-- Inseln aus dem GTA Tool: Blip auf der Karte und Test-Befehl\nlocal inseln = {\n");
        foreach (var (k, v) in notes)
        {
            if (v is not JsonObject o) continue;
            string label = ((string)o["label"] ?? k).Replace("\\", "").Replace("'", "\\'").Replace("\n", " ").Replace("~", "");
            var sp = o["spawn"] as JsonArray; if (sp == null || sp.Count < 3) continue;
            string F(int i) => ((float)sp[i]).ToString("0.00", Inv);
            sb.Append($"    {{ name = '{k}', text = '{label}', pos = vector3({F(0)}, {F(1)}, {F(2)}), blip = {((bool?)o["blip"] == false ? "false" : "true")} }},\n");
        }
        return sb.Append("}\n\n").Append(LuaBody).ToString();
    }

    const string LuaBody = """
CreateThread(function()
    for _, i in ipairs(inseln) do
        if i.blip then
            local b = AddBlipForCoord(i.pos.x, i.pos.y, i.pos.z)
            SetBlipSprite(b, 836)
            SetBlipScale(b, 0.9)
            SetBlipAsShortRange(b, true)
            BeginTextCommandSetBlipName('STRING')
            AddTextComponentSubstringPlayerName(i.text)
            EndTextCommandSetBlipName(b)
        end
    end
end)

""";
    const string LuaTest = """
-- Test-Befehl: /insel bringt dich auf die Insel, noch einmal /insel zurück. Für den echten Server diesen Teil löschen.
local vorher = nil
local unterwegs = false
local function reise(ziel)
    if unterwegs then return end
    unterwegs = true
    local ped = PlayerPedId()
    DoScreenFadeOut(400)
    while not IsScreenFadedOut() do Wait(0) end
    FreezeEntityPosition(ped, true)
    SetEntityCoordsNoOffset(ped, ziel.x, ziel.y, ziel.z + 1.2, false, false, false)
    local ende = GetGameTimer() + 10000
    while GetGameTimer() < ende do
        RequestCollisionAtCoord(ziel.x, ziel.y, ziel.z)
        if HasCollisionLoadedAroundEntity(ped) and GetGroundZFor_3dCoord(ziel.x, ziel.y, ziel.z + 5.0, false) then break end
        Wait(50)
    end
    Wait(500)
    FreezeEntityPosition(ped, false)
    DoScreenFadeIn(600)
    unterwegs = false
end

RegisterCommand('insel', function(_, args)
    local name = args[1] and args[1]:lower()
    if vorher and not name then
        local z = vorher
        vorher = nil
        reise(z)
        return
    end
    for _, i in ipairs(inseln) do
        if not name or i.name == name then
            vorher = vorher or GetEntityCoords(PlayerPedId())
            reise(i.pos)
            return
        end
    end
end, false)

""";

    public static object Export(string sessionDir, string outDir, string resourceName, bool testCommand)
    {
        var notes = Notes(sessionDir); var warnings = new List<string>();
        var names = notes.Where(x => x.Value is JsonObject).Select(x => x.Key).ToList();
        if (names.Count == 0) throw new UserError("Es ist keine Insel da, die exportiert werden kann.");
        foreach (var n in names) if (!File.Exists(Path.Combine(Stream(sessionDir), n + ".ytyp"))) throw new UserError($"Die Insel „{n}“ ist noch nicht gebaut.");
        var rn = ExportMerge.ResName(string.IsNullOrWhiteSpace(resourceName) ? "insel" : resourceName);
        var res = Path.Combine(outDir, rn);
        if (Directory.Exists(res) && Directory.EnumerateFileSystemEntries(res).Any())
        {
            if (!File.Exists(Path.Combine(res, "fxmanifest.lua"))) throw new UserError($"{res} existiert schon und ist keine FiveM-Resource.");
            Directory.Delete(res, true);
        }
        var stream = Path.Combine(res, "stream"); Directory.CreateDirectory(stream);
        int files = 0; long size = 0;
        foreach (var f in Directory.GetFiles(Stream(sessionDir)))
        {
            File.Copy(f, Path.Combine(stream, Path.GetFileName(f).ToLowerInvariant()), true); files++; size += new FileInfo(f).Length;
            if (new FileInfo(f).Length > 16 * 1024 * 1024) warnings.Add($"{Path.GetFileName(f)} ist größer als 16 MB.");
        }
        var fx = new StringBuilder("fx_version 'cerulean'\ngame 'gta5'\nlua54 'yes'\n\n");
        fx.Append($"description '{rn} – Insel, erstellt mit dem GTA Tool'\nversion '1.0.0'\n\nthis_is_a_map 'yes'\n\n");
        foreach (var y in Directory.GetFiles(stream, "*.ytyp").Select(Path.GetFileName).OrderBy(x => x)) fx.Append($"data_file 'DLC_ITYP_REQUEST' 'stream/{y}'\n");
        fx.Append($"\nclient_script '{LuaFile}'\n");
        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(res, "fxmanifest.lua"), fx.ToString(), utf8);
        File.WriteAllText(Path.Combine(res, LuaFile), Lua(notes) + (testCommand ? LuaTest : ""), utf8);
        File.WriteAllText(Path.Combine(res, NotesName), notes.ToJsonString(), utf8);
        if (Directory.Exists(Path.Combine(sessionDir, "insel")))
        {
            Directory.CreateDirectory(Path.Combine(res, "insel"));
            foreach (var f in Directory.GetFiles(Path.Combine(sessionDir, "insel"))) File.Copy(f, Path.Combine(res, "insel", Path.GetFileName(f)), true);
        }
        var rd = new StringBuilder($"Resource „{rn}“ – erstellt mit dem GTA Tool am {DateTime.Now:dd.MM.yyyy HH:mm}\n\nInstallation:\n  1. Den Ordner „{rn}“ in den resources-Ordner des Servers kopieren.\n  2. In der server.cfg eintragen:  ensure {rn}\n  3. Server neu starten und FiveM einmal ganz schließen und neu öffnen.\n\nInseln:\n");
        foreach (var n in names) { var o = (JsonObject)notes[n]; rd.Append($"  {(string)o["label"] ?? n}  ({n})\n"); }
        if (testCommand) rd.Append("\nTest im Spiel:\n  /insel           auf die Insel, noch einmal: zurück\n  /insel <name>    zu einer bestimmten Insel\n  Den Befehl kann jeder Spieler nutzen. Für den echten Server bitte den markierten Teil in insel.lua löschen.\n");
        rd.Append("\nWeiter bearbeiten: diesen Ordner im Insel Studio öffnen. insel.json und der Ordner insel gehören dazu und werden nicht an die Spieler geschickt.\n");
        File.WriteAllText(Path.Combine(res, "LIESMICH.txt"), rd.ToString().Replace("\n", "\r\n"), new UTF8Encoding(true));
        return new { folder = res, files, size, islands = names.Count, warnings };
    }
}
