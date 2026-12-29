using System.Text;
using System.Text.Json;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Wandelt eine .yft (Fahrzeug oder Tuningteil) in eine GLB-Datei für die 3D-Vorschau um.
/// – höchste LOD-Stufe, Teile an ihren Bone-Positionen, Räder an allen Radpositionen
/// – Texturen aus eingebetteten Texturen und den angegebenen .ytd-Dateien (max. 1024 px)
/// – GTA (Z oben) → glTF (Y oben)
/// </summary>
public static class Model3D
{
    /// <summary>Maximale Texturgröße in GLBs (Umgebungsansicht: klein).</summary>
    public static int TextureLimit = 1024;

    static readonly HashSet<ushort> WheelFront = new() { 27922, 26418 };
    static readonly HashSet<ushort> WheelRear = new() { 29921, 29922, 29923, 27902, 5857, 5858, 5859, 26398 };
    static readonly HashSet<ushort> WheelRight = new() { 26418, 5857, 5858, 5859, 26398 };

    static uint H(string s) => JenkHash.GenHash(s.ToLowerInvariant());
    static readonly uint DiffuseSampler = H("DiffuseSampler");
    static readonly uint BumpSamplerH = H("BumpSampler"), SpecSamplerH = H("SpecSampler");
    static readonly uint PlateBgSampler = H("platebgsampler");
    internal static readonly HashSet<uint> PaintShaders = new(new[] {
        "vehicle_paint1", "vehicle_paint1_enveff", "vehicle_paint2", "vehicle_paint2_enveff", "vehicle_paint3", "vehicle_paint3_enveff",
        "vehicle_paint3_lvr", "vehicle_paint4", "vehicle_paint4_emissive", "vehicle_paint4_enveff", "vehicle_paint5_enveff",
        "vehicle_paint6", "vehicle_paint6_enveff", "vehicle_paint7", "vehicle_paint7_enveff", "vehicle_paint8", "vehicle_paint9" }.Select(H));
    static readonly HashSet<uint> GlassShaders = new(new[] { "vehicle_vehglass", "vehicle_vehglass_inner", "glass", "glass_pv", "glass_env" }.Select(H));
    static readonly HashSet<uint> AlphaShaders = new(new[] {
        "vehicle_decal", "vehicle_decal2", "vehicle_badges", "vehicle_cutout", "vehicle_emissive_alpha", "vehicle_lightsemissive",
        "vehicle_mesh2_enveff", "vehicle_blurredrotor", "vehicle_blurredrotor_emissive", "decal", "cutout" }.Select(H));
    static readonly HashSet<uint> TireShaders = new(new[] { "vehicle_tire", "vehicle_tire_emissive" }.Select(H));

    // ------------------------------------------------------------------ Aufbau

    class Prim
    {
        public List<float> Pos = new(), Nrm = new(), Uv = new(), Uv2 = new();
        public List<uint> Idx = new();
        public int Material;
        public List<ushort> Joints;     // nur Rig (Skin): 4 Bone-Indizes je Vertex
        public List<float> Weights;     // nur Rig: 4 Gewichte je Vertex
        public bool Child;              // gehört zu einem Kind-Modell (Rad …), nicht zum Hauptmodell
    }

    class Mat
    {
        public string Name;
        public int Texture = -1;   // Index in Images
        public int TexCoord = 0;   // UV-Kanal der Textur (Folie: 1)
        public int Normal = -1;    // Normal-Map (Index in Images)
        public int Detail = -1;    // Lack: Farbtextur, die mit der Lackfarbe malgenommen wird
        public float[] Fixed;      // Lack mit fester Farbe (im Spiel nicht umfärbbar)
        public bool Tint;          // kein Lack-Material, nimmt aber die Wagenfarbe an (Türkanten …)
        public string Area;        // Kennung der Fläche (Lackierbar machen)
        public int Rough = -1;     // aus der GTA-Glanz-Map erzeugte Roughness-Textur
        public float[] Color = { 0.8f, 0.8f, 0.8f, 1f };
        public string Alpha = "OPAQUE";
        public float Metallic = 0f, Roughness = 0.6f;
        public bool DoubleSided;
        // Live-Editor: welche Textur (Name + Quelldatei) liegt auf dieser Fläche?
        public string SrcTex;      // Texturname
        public int SrcFile = -1;   // Index in Builder.Sources (-1 = nicht vorhanden)
        public int SrcW, SrcH;
        public string Kind, Shader;
        public string Palette;     // Waffen: Tönungs-Palette
        public int PaletteFile = -1;
        public bool Decal;         // Aufkleber-/Schmutz-Material (liegt über einer anderen Fläche)
    }

    class Builder
    {
        public List<Prim> Prims = new();
        public List<Mat> Mats = new();
        public List<byte[]> Images = new();
        public Dictionary<string, int> MatIndex = new();
        public Dictionary<string, int> ImgIndex = new();
        public Dictionary<string, Texture> TexByName = new(StringComparer.OrdinalIgnoreCase);
        public Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);
        public int Triangles;
        public int Missing;
        public string Livery;      // null = Standard (Folie aus dem Modell), "-" = keine, sonst Texturname
        public Texture FallbackDiffuse; // Kleidung: Textur der gewählten Variante
        public string LiveryShown;
        public Bone[] RigBones;         // Rig: Skelett (GTA-Raum), Wurzel wird nach Y-oben gedreht
        public Matrix[] RigAbs;         // Rig: absolute Grundpose je Bone
        public List<string> Sources = new();                                              // Dateien, aus denen Texturen kommen
        public Dictionary<string, int> TexSource = new(StringComparer.OrdinalIgnoreCase); // Texturname → Index in Sources
        public bool Areas;              // jede Fläche als eigenes Material (Lackierbar machen: Flächen anklicken)
        public bool ChildPart;          // gerade werden Kind-Modelle (Räder …) angehängt

        /// <summary>Texturen einer Datei bekannt machen (die erste Datei mit einem Namen gewinnt).</summary>
        public void AddTextures(TextureDictionary td, string file, Action<Texture> each = null)
        {
            foreach (var t in td?.Textures?.data_items ?? Array.Empty<Texture>())
            {
                if (t == null || string.IsNullOrEmpty(t.Name)) continue;
                if (TexByName.TryAdd(t.Name, t))
                {
                    int i = Sources.IndexOf(file);
                    if (i < 0) { i = Sources.Count; Sources.Add(file); }
                    TexSource[t.Name] = i;
                }
                each?.Invoke(t);
            }
        }
    }

    // ------------------------------------------------------------------ Rig (bewegliches Modell für Animationen)

    /// <summary>
    /// Freemode-Körper mit Skelett als Skin-GLB: Bones als Knoten (Name, extras.tag), Meshes mit JOINTS_0/WEIGHTS_0.
    /// Alles bleibt im GTA-Raum; ein Wurzelknoten „GTA“ dreht Z-oben → Y-oben. So passen die YCD-Werte direkt.
    /// </summary>
    /// <summary>only: nur diese Modelle aus den Dateien · swap: Textur durch eine andere ersetzen · rigid: Modell hängt fest an diesem Knochen (Hut, Brille)</summary>
    public static object ExportRig(string skeletonYft, List<string> models, List<string> ytds, string outFile, HashSet<uint> only = null, Dictionary<string, string> swap = null, Dictionary<uint, int> rigid = null)
    {
        if (!File.Exists(skeletonYft)) throw new UserError("Das Skelett (.yft) wurde nicht gefunden.");
        var yft = new YftFile();
        yft.Load(File.ReadAllBytes(skeletonYft));
        var bones = yft.Fragment?.Drawable?.Skeleton?.Bones?.Items ?? throw new UserError("Die YFT enthält kein Skelett.");
        int n = bones.Length;
        var local = new Matrix[n];
        for (int i = 0; i < n; i++)
        {
            var bn = bones[i];
            var q = bn.Rotation; if (q.LengthSquared() < 1e-8f) q = Quaternion.Identity; q.Normalize();
            var s = bn.Scale; if (s.LengthSquared() < 1e-8f) s = Vector3.One;
            local[i] = Matrix.Scaling(s) * Matrix.RotationQuaternion(q) * Matrix.Translation(bn.Translation);
        }
        var abs = new Matrix[n];
        var done = new bool[n];
        Matrix Abs(int i, int depth)
        {
            if (done[i]) return abs[i];
            int p = bones[i].ParentIndex;
            abs[i] = (p >= 0 && p < n && p != i && depth < 256) ? local[i] * Abs(p, depth + 1) : local[i];
            done[i] = true;
            return abs[i];
        }
        for (int i = 0; i < n; i++) Abs(i, 0);

        var b = new Builder { RigBones = bones, RigAbs = abs };
        void AddTextures(string yt)
        {
            if (!string.IsNullOrEmpty(yt) && File.Exists(yt))
            {
                try
                {
                    var ytd = new YtdFile();
                    ytd.Load(File.ReadAllBytes(yt));
                    foreach (var t in ytd.TextureDict?.Textures?.data_items ?? Array.Empty<Texture>())
                        if (t != null && !string.IsNullOrEmpty(t.Name)) b.TexByName.TryAdd(t.Name, t);
                }
                catch (Exception ex) { Program.Log($"Rig-Textur {yt}: {ex.Message}"); }
            }
        }
        // Texturdateien ohne eigenes Modell (z. B. Einzelteile bei Hunden) gelten für alle Modelle
        for (int k = models.Count; k < ytds.Count; k++) AddTextures(ytds[k]);
        if (swap != null)
        {
            var now = swap.Where(x => b.TexByName.ContainsKey(x.Value)).Select(x => (x.Key, tex: b.TexByName[x.Value])).ToList();
            foreach (var (from, tex) in now) b.TexByName[from] = tex;
        }
        for (int k = 0; k < models.Count; k++)
        {
            var mf = models[k];
            if (!File.Exists(mf)) continue;
            AddTextures(k < ytds.Count ? ytds[k] : null);
            try
            {
                var ydd = new YddFile();
                ydd.Load(File.ReadAllBytes(mf));
                var ids = ydd.DrawableDict?.Hashes; int at = -1;
                foreach (var d in ydd.Drawables ?? Array.Empty<Drawable>())
                {
                    at++;
                    if (d == null) continue;
                    var id = ids != null && at < ids.Length ? ids[at] : 0;
                    if (only != null && !only.Contains(id)) continue;
                    int hang = rigid != null && rigid.TryGetValue(id, out var tag) ? Array.FindIndex(bones, x => x.Tag == tag) : -1;
                    foreach (var t in d.ShaderGroup?.TextureDictionary?.Textures?.data_items ?? Array.Empty<Texture>())
                        if (t != null && !string.IsNullOrEmpty(t.Name)) b.TexByName.TryAdd(t.Name, t);
                    var ms = d.DrawableModels?.High;
                    if (ms == null || ms.Length == 0) ms = d.AllModels;
                    foreach (var model in ms ?? Array.Empty<DrawableModel>())
                    {
                        if (model?.Geometries == null) continue;
                        bool skin = ((model.SkeletonBinding >> 8) & 0xFF) > 0;
                        int bone = (int)((model.SkeletonBinding >> 24) & 0xFF);
                        if (hang >= 0) { skin = false; bone = hang; }
                        foreach (var g in model.Geometries)
                        {
                            try { AddGeometryRig(b, g, d, skin, bone); }
                            catch (Exception ex) { Program.Log($"Rig-Geometrie übersprungen: {ex.Message}"); }
                        }
                    }
                }
            }
            catch (Exception ex) { Program.Log($"Rig {mf}: {ex.Message}"); }
        }
        if (b.Prims.Count == 0) throw new UserError("Der Körper enthält keine darstellbare Geometrie.");
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        File.WriteAllBytes(outFile, WriteGlb(b));
        return new { file = outFile, triangles = b.Triangles, bones = n };
    }

    static void AddGeometryRig(Builder b, DrawableGeometry g, DrawableBase d, bool skin, int rigidBone)
    {
        var vd = g.VertexData;
        var idx = g.IndexBuffer?.Indices;
        if (vd?.Info == null || vd.VertexBytes == null || idx == null || idx.Length < 3) return;
        var flags = vd.Info.Flags;
        bool hasN = (flags & (1u << 3)) != 0, hasUv = (flags & (1u << 6)) != 0;
        bool hasW = (flags & (1u << 1)) != 0, hasI = (flags & (1u << 2)) != 0;
        int nb = b.RigBones.Length;
        if (rigidBone < 0 || rigidBone >= nb) rigidBone = 0;
        var m = skin ? Matrix.Identity : b.RigAbs[rigidBone];

        var shader = g.Shader;
        if (shader == null && d.ShaderGroup?.Shaders?.data_items is { } sh && g.ShaderID < sh.Length) shader = sh[g.ShaderID];
        var p = new Prim { Material = MaterialFor(b, shader), Uv2 = null, Joints = new List<ushort>(), Weights = new List<float>() };
        int n = vd.VertexCount;
        for (int v = 0; v < n; v++)
        {
            var pos = Read(vd, v, 0);
            var wp = Vector3.TransformCoordinate(new Vector3(Fin(pos.X), Fin(pos.Y), Fin(pos.Z)), m);
            p.Pos.Add(Fin(wp.X)); p.Pos.Add(Fin(wp.Y)); p.Pos.Add(Fin(wp.Z));
            if (hasN)
            {
                var nr = Read(vd, v, 3);
                var wn = Vector3.TransformNormal(new Vector3(Fin(nr.X), Fin(nr.Y), Fin(nr.Z)), m);
                if (wn.LengthSquared() > 1e-8f && float.IsFinite(wn.LengthSquared())) wn.Normalize(); else wn = Vector3.UnitZ;
                p.Nrm.Add(wn.X); p.Nrm.Add(wn.Y); p.Nrm.Add(wn.Z);
            }
            if (hasUv)
            {
                var uv = Read(vd, v, 6);
                p.Uv.Add(Fin(uv.X)); p.Uv.Add(Fin(uv.Y));
            }
            if (skin && hasI)
            {
                var bi = RawBytes4(vd, v, 2);
                var bw = hasW ? RawBytes4(vd, v, 1) : new byte[] { 255, 0, 0, 0 };
                float sum = bw[0] + bw[1] + bw[2] + bw[3];
                for (int k = 0; k < 4; k++)
                {
                    int local = bi[k];
                    int boneIdx = g.BoneIds != null && local < g.BoneIds.Length ? g.BoneIds[local] : local;
                    if (boneIdx < 0 || boneIdx >= nb) boneIdx = 0;
                    float w = sum > 0 ? bw[k] / sum : (k == 0 ? 1f : 0f);
                    p.Joints.Add((ushort)(w > 0 ? boneIdx : 0));
                    p.Weights.Add(w);
                }
            }
            else
            {
                p.Joints.Add((ushort)rigidBone); p.Joints.Add(0); p.Joints.Add(0); p.Joints.Add(0);
                p.Weights.Add(1f); p.Weights.Add(0f); p.Weights.Add(0f); p.Weights.Add(0f);
            }
        }
        int tris = idx.Length / 3;
        for (int t = 0; t < tris; t++)
        {
            uint a = idx[t * 3], c1 = idx[t * 3 + 1], c2 = idx[t * 3 + 2];
            if (a >= n || c1 >= n || c2 >= n) continue;
            p.Idx.Add(a); p.Idx.Add(c1); p.Idx.Add(c2);
        }
        if (p.Idx.Count == 0) return;
        if (!hasN) p.Nrm = null;
        if (!hasUv) p.Uv = null;
        b.Triangles += p.Idx.Count / 3;
        b.Prims.Add(p);
    }

    /// <summary>Platz eines Rades am Auto (GTA-Achsen). width/radius = Maße des Originalrads.</summary>
    public class WheelSpot { public float[] pos { get; set; } public bool right { get; set; } public float radius { get; set; } public float width { get; set; } }

    /// <summary>Fahrzeug ohne Räder und dazu, wo die Räder sitzen – damit das Felgen Studio seine Felgen anbauen kann.</summary>
    public static object ExportCar(string file, List<string> ytds, string outFile)
    {
        var wheels = new List<WheelSpot>();
        var info = Export(file, ytds, outFile, wheels: wheels);
        if (wheels.Count == 0) throw new UserError("Dieses Fahrzeug hat keine Räder, die sich tauschen lassen.");
        // Manche Autos führen dasselbe Rad doppelt
        var spots = wheels.GroupBy(w => (MathF.Round(w.pos[0], 2), MathF.Round(w.pos[1], 2), MathF.Round(w.pos[2], 2))).Select(g => g.First()).ToList();
        return new { file = outFile, wheels = spots, info };
    }

    public static object Export(string file, List<string> ytds, string outFile, string attachYft = null, string attachBone = null, string livery = null, List<string> hideBones = null, bool variantTexture = false, bool areas = false, List<WheelSpot> wheels = null)
    {
        if (!File.Exists(file)) throw new UserError($"Modell nicht gefunden: {Path.GetFileName(file)}");
        var data = File.ReadAllBytes(file);
        if (data.Length < 4 || data[0] != 'R' || data[1] != 'S' || data[2] != 'C' || data[3] != '7')
            throw new UserError("Verschlüsselte Modelle (Escrow) können nicht angezeigt werden.");
        if (file.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase))
            return ExportYdd(file, data, ytds, outFile, attachYft, attachBone, variantTexture);
        if (file.EndsWith(".ydr", StringComparison.OrdinalIgnoreCase))
            return ExportYdr(file, data, ytds, outFile);
        var yft = new YftFile();
        yft.Load(data);
        var frag = yft.Fragment ?? throw new UserError("Die YFT konnte nicht gelesen werden.");

        // „@“ = Folie eines Tuningteils: erste Textur aus dem mitgegebenen Hilfsmodell
        if (livery == "@")
        {
            var part = ytds?.FirstOrDefault(y => y.EndsWith(".yft", StringComparison.OrdinalIgnoreCase) && File.Exists(y));
            try { livery = part == null ? null : Textures.TexList(Textures.Open(part)).FirstOrDefault()?.Name; } catch { livery = null; }
        }
        var b = new Builder { Livery = livery, Areas = areas };
        // Texturen: eingebettet zuerst, dann die YTDs
        b.AddTextures(frag.Drawable?.ShaderGroup?.TextureDictionary, file);
        foreach (var y in ytds)
        {
            if (!File.Exists(y)) continue;
            try
            {
                var yd = File.ReadAllBytes(y);
                if (yd.Length < 4 || yd[0] != 'R') continue;
                if (y.EndsWith(".yft", StringComparison.OrdinalIgnoreCase))
                {
                    // Tuning-Folie: die Textur steckt in einem kleinen Hilfsmodell
                    var lf = new YftFile();
                    lf.Load(yd);
                    b.AddTextures(lf.Fragment?.Drawable?.ShaderGroup?.TextureDictionary, y);
                    continue;
                }
                var ytd = new YtdFile();
                ytd.Load(yd);
                b.AddTextures(ytd.TextureDict, y);
            }
            catch (Exception ex) { Program.Log($"3D: {y}: {ex.Message}"); }
        }

        // Gemeinsame GTA-Texturen (nur zum Anzeigen, nicht bearbeitbar)
        foreach (var t in SharedTextures(file)) b.TexByName.TryAdd(t.Name, t);

        // Tuningteil: an den Bone des Fahrzeugs hängen (carcols.meta <bone>)
        Matrix? attach = attachYft != null ? AttachMatrix(attachYft, attachBone) : null;

        // Hauptmodell mit Grundpose
        var main = frag.Drawable;
        if (main != null)
        {
            var pose = PoseMatrices(main, frag);
            HashSet<int> hidden = null;
            var boneItems = main.Skeleton?.Bones?.Items;
            if (hideBones != null && hideBones.Count > 0 && boneItems != null)
            {
                var names = new HashSet<string>(hideBones, StringComparer.OrdinalIgnoreCase);
                hidden = new HashSet<int>();
                for (int i = 0; i < boneItems.Length; i++) if (names.Contains(boneItems[i].Name ?? "")) hidden.Add(i);
                // Kind-Bones mit ausblenden (z. B. Teile, die an einer Stoßstange hängen)
                bool grew = true;
                while (grew)
                {
                    grew = false;
                    for (int i = 0; i < boneItems.Length; i++)
                        if (!hidden.Contains(i) && boneItems[i].ParentIndex >= 0 && hidden.Contains(boneItems[i].ParentIndex)) { hidden.Add(i); grew = true; }
                }
            }
            AddDrawable(b, main, pose, attach, hidden);
        }

        // Räder und weitere Kind-Modelle (wie CodeWalker)
        b.ChildPart = true;
        foreach (var (d, m, tag) in Children(frag))
        {
            if (wheels == null || tag[0] != 'w') { AddDrawable(b, d, null, m); continue; }
            var (lo, hi) = (d.BoundingBoxMin, d.BoundingBoxMax);
            wheels.Add(new WheelSpot { pos = new[] { m.M41, m.M42, m.M43 }, right = m.M11 < 0, radius = (hi.Z - lo.Z) / 2, width = hi.X - lo.X });
        }

        if (b.Prims.Count == 0) throw new UserError("Das Modell enthält keine darstellbare Geometrie.");
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        File.WriteAllBytes(outFile, WriteGlb(b));
        return new
        {
            file = outFile,
            triangles = b.Triangles,
            materials = b.Mats.Count,
            textures = b.Images.Count,
            missingTextures = b.Missing,
            livery = b.LiveryShown,
            sources = b.Sources,
            size = new[] { b.Max.X - b.Min.X, b.Max.Y - b.Min.Y, b.Max.Z - b.Min.Z },
        };
    }

    /// <summary>Räder und Zusatzmodelle mit ihrer Lage am Fahrzeug. tag: wf/wr = Vorder-/Hinterrad, sonst c + Bone-Kennung.</summary>
    internal static List<(DrawableBase d, Matrix m, string tag)> Children(FragType frag)
    {
        var res = new List<(DrawableBase, Matrix, string)>();
        var main = frag.Drawable;
        var pl1 = frag.PhysicsLODGroup?.PhysicsLOD1;
        var children = pl1?.Children?.data_items;
        var mats = pl1?.FragTransforms?.Matrices;
        if (children == null) return res;
        FragDrawable wf = null, wr = null;
        foreach (var ch in children)
        {
            if (ch?.Drawable1 == null || !HasModels(ch.Drawable1)) continue;
            if (WheelFront.Contains(ch.BoneTag)) wf ??= ch.Drawable1;
            else if (WheelRear.Contains(ch.BoneTag)) wr ??= ch.Drawable1;
        }
        for (int i = 0; i < children.Length; i++)
        {
            var ch = children[i];
            if (ch == null) continue;
            Matrix m = Matrix.Identity;
            if (mats != null && i < mats.Length)
            {
                m = mats[i];
                m.Row4 += new Vector4(pl1.PositionOffset, 0f);
                // Frag-Matrizen sind 3×4 gespeichert – 4. Spalte auf (0,0,0,1) setzen
                m.M14 = 0; m.M24 = 0; m.M34 = 0; m.M44 = 1;
            }
            bool front = WheelFront.Contains(ch.BoneTag);
            if (front || WheelRear.Contains(ch.BoneTag))
            {
                var d = (ch.Drawable1 != null && HasModels(ch.Drawable1)) ? ch.Drawable1 : (front ? (wf ?? wr) : (wr ?? wf));
                if (d == null) continue;
                if (WheelRight.Contains(ch.BoneTag))
                {
                    m.M11 = -1; m.M12 = 0; m.M13 = 0;
                    m.M21 = 0; m.M22 = 1; m.M23 = 0;
                    m.M31 = 0; m.M32 = 0; m.M33 = -1;
                }
                res.Add((d, m, ReferenceEquals(d, wf) ? "wf" : ReferenceEquals(d, wr) ? "wr" : "w" + ch.BoneTag));
            }
            else if (ch.Drawable1 != null && HasModels(ch.Drawable1) && ch.Drawable1 != main) res.Add((ch.Drawable1, m, "c" + ch.BoneTag));
        }
        return res;
    }

    static readonly Dictionary<string, List<Texture>> sharedCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Texturen aus „geteilt“ der Sitzung: gehören GTA (vehshare …), machen die Vorschau vollständig.</summary>
    static List<Texture> SharedTextures(string file)
    {
        var res = new List<Texture>();
        var dir = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(file))) ?? "", GtaVehicles.SharedDir);
        if (!Directory.Exists(dir)) return res;
        foreach (var y in Directory.GetFiles(dir, "*.ytd"))
        {
            var key = y + "|" + new FileInfo(y).Length;
            if (!sharedCache.TryGetValue(key, out var l))
            {
                l = new();
                try { var ytd = new YtdFile(); ytd.Load(File.ReadAllBytes(y)); l = ytd.TextureDict?.Textures?.data_items?.Where(t => !string.IsNullOrEmpty(t?.Name)).ToList() ?? l; }
                catch (Exception ex) { Program.Log($"3D: {y}: {ex.Message}"); }
                if (sharedCache.Count > 12) sharedCache.Clear();
                sharedCache[key] = l;
            }
            res.AddRange(l);
        }
        return res;
    }

    /// <summary>Position eines Fahrzeug-Bones (z. B. „boot“, „bonnet“) in der Grundpose.</summary>
    static Matrix? AttachMatrix(string vehicleYft, string boneName)
    {
        try
        {
            if (!File.Exists(vehicleYft)) return null;
            var yft = new YftFile();
            yft.Load(File.ReadAllBytes(vehicleYft));
            var d = yft.Fragment?.Drawable;
            var bones = d?.Skeleton?.Bones?.Items;
            if (bones == null) return null;
            var name = string.IsNullOrWhiteSpace(boneName) ? "chassis" : boneName.Trim();
            int idx = Array.FindIndex(bones, x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) idx = Array.FindIndex(bones, x => string.Equals(x.Name, "chassis", StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return null;
            var pose = PoseMatrices(d, yft.Fragment);
            return pose != null && idx < pose.Length ? pose[idx] : null;
        }
        catch (Exception ex) { Program.Log($"3D-Anhängen: {ex.Message}"); return null; }
    }

    /// <summary>Kleidung / Körperteil (.ydd). Skin-Modelle liegen bereits in der Grundhaltung.</summary>
    static object ExportYdd(string file, byte[] data, List<string> ytds, string outFile, string attachYft, string attachBone, bool variantTexture)
    {
        var ydd = new YddFile();
        ydd.Load(data);
        var b = new Builder();
        void AddDict(TextureDictionary td, string src, bool first) => b.AddTextures(td, src, t =>
        {
            if (first && variantTexture && b.FallbackDiffuse == null && LiveEdit.IsColorName(t.Name)) b.FallbackDiffuse = t;
        });
        bool firstYtd = true;
        foreach (var y in ytds)
        {
            if (!File.Exists(y)) continue;
            try
            {
                var yd = File.ReadAllBytes(y);
                if (yd.Length < 4 || yd[0] != 'R') continue;
                var ytd = new YtdFile();
                ytd.Load(yd);
                AddDict(ytd.TextureDict, y, firstYtd);
                firstYtd = false;
            }
            catch (Exception ex) { Program.Log($"3D: {y}: {ex.Message}"); }
        }
        foreach (var d in ydd.Drawables ?? Array.Empty<Drawable>()) AddDict(d?.ShaderGroup?.TextureDictionary, file, false);

        // Requisiten (Hut, Brille …) hängen an einem Bone des Ped-Skeletts
        Matrix? attach = attachYft != null ? AttachMatrix(attachYft, attachBone) : null;
        foreach (var d in ydd.Drawables ?? Array.Empty<Drawable>())
        {
            if (d == null) continue;
            if (attach.HasValue) AddDrawable(b, d, null, attach);
            else AddDrawable(b, d, PoseMatrices(d, null), null);
        }
        if (b.Prims.Count == 0) throw new UserError("Das Modell enthält keine darstellbare Geometrie.");
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        File.WriteAllBytes(outFile, WriteGlb(b));
        return new
        {
            file = outFile,
            triangles = b.Triangles,
            materials = b.Mats.Count,
            textures = b.Images.Count,
            missingTextures = b.Missing,
            sources = b.Sources,
            size = new[] { b.Max.X - b.Min.X, b.Max.Y - b.Min.Y, b.Max.Z - b.Min.Z },
        };
    }

    /// <summary>Statisches Modell (.ydr), z. B. MLO-Objekte.</summary>
    static object ExportYdr(string file, byte[] data, List<string> ytds, string outFile)
    {
        var ydr = new YdrFile();
        ydr.Load(data);
        var d = ydr.Drawable ?? throw new UserError("Die YDR konnte nicht gelesen werden.");
        var b = new Builder();
        b.AddTextures(d.ShaderGroup?.TextureDictionary, file);
        foreach (var y in ytds)
        {
            if (!File.Exists(y)) continue;
            try
            {
                var yd = File.ReadAllBytes(y);
                if (yd.Length < 4 || yd[0] != 'R') continue;
                var ytd = new YtdFile();
                ytd.Load(yd);
                b.AddTextures(ytd.TextureDict, y);
            }
            catch (Exception ex) { Program.Log($"3D: {y}: {ex.Message}"); }
        }
        AddDrawable(b, d, PoseMatrices(d, null), null);
        if (b.Prims.Count == 0) throw new UserError("Das Modell enthält keine darstellbare Geometrie.");
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        File.WriteAllBytes(outFile, WriteGlb(b));
        return new { file = outFile, triangles = b.Triangles, materials = b.Mats.Count, textures = b.Images.Count, missingTextures = b.Missing, sources = b.Sources,
            size = new[] { b.Max.X - b.Min.X, b.Max.Y - b.Min.Y, b.Max.Z - b.Min.Z } };
    }

    /// <summary>Einfaches einfarbiges Netz (GTA-Koordinaten) als GLB, z. B. für Kollisionen.</summary>
    public static byte[] SimpleGlb(List<Vector3> points, List<int> tris, float[] color)
    {
        var b = new Builder();
        var mat = new Mat { Name = "collision", Color = color, Alpha = color[3] < 1 ? "BLEND" : "OPAQUE", DoubleSided = true, Roughness = 0.9f };
        b.Mats.Add(mat);
        var p = new Prim { Material = 0, Nrm = null, Uv = null, Uv2 = null };
        foreach (var v in points) { p.Pos.Add(v.X); p.Pos.Add(v.Z); p.Pos.Add(-v.Y); }
        foreach (var i in tris) p.Idx.Add((uint)i);
        b.Prims.Add(p);
        b.Triangles = tris.Count / 3;
        return WriteGlb(b);
    }

    static bool HasModels(DrawableBase d) =>
        (d.DrawableModels?.High?.Length ?? 0) > 0 || (d.AllModels?.Length ?? 0) > 0;

    /// <summary>Absolute Bone-Matrizen (Modellraum) der Grundpose.</summary>
    internal static Matrix[] PoseMatrices(DrawableBase d, FragType frag)
    {
        var skel = d.Skeleton;
        var pose = frag?.BoneTransforms?.Items;
        // Manche Fahrzeuge haben eine leere Grundpose (alle Positionen 0) – dann das Skelett verwenden
        bool poseUsable = pose != null && pose.Length > 1 &&
            pose.Any(p => Math.Abs(p.Row1.W) + Math.Abs(p.Row2.W) + Math.Abs(p.Row3.W) > 1e-4f);
        if (poseUsable)
        {
            var r = new Matrix[pose.Length];
            for (int i = 0; i < pose.Length; i++)
            {
                var p = pose[i];
                Vector4 r1 = p.Row1, r2 = p.Row2, r3 = p.Row3;
                r[i] = new Matrix(r1.X, r2.X, r3.X, 0f, r1.Y, r2.Y, r3.Y, 0f, r1.Z, r2.Z, r3.Z, 0f, r1.W, r2.W, r3.W, 1f);
            }
            return r;
        }
        var t = skel?.Transformations;
        if (t == null) return null;
        var res = new Matrix[t.Length];
        var parents = skel.ParentIndices;
        for (int i = 0; i < t.Length; i++)
        {
            var m = t[i];
            m.Column4 = Vector4.UnitW;
            int pi = parents != null && i < parents.Length ? parents[i] : -1;
            int guard = 0;
            while (pi >= 0 && pi < t.Length && guard++ < 256)
            {
                var pm = t[pi];
                pm.Column4 = Vector4.UnitW;
                m = Matrix.Multiply(m, pm);
                pi = parents[pi];
            }
            res[i] = m;
        }
        return res;
    }

    /// <summary>Welche Detailstufe gezeigt wird (0 = volle). Nur während eines Aufrufs von ExportLevel gesetzt.</summary>
    [ThreadStatic] static int ViewLevel;
    public static object ExportLevel(string file, List<string> ytds, string outFile, int level)
    {
        ViewLevel = Math.Clamp(level, 0, 3);
        try { return Export(file, ytds, outFile); } finally { ViewLevel = 0; }
    }

    static void AddDrawable(Builder b, DrawableBase d, Matrix[] pose, Matrix? fixedTransform, HashSet<int> hidden = null)
    {
        var models = ViewLevel > 0 ? Lods.Level(d, ViewLevel) ?? Array.Empty<DrawableModel>() : d.DrawableModels?.High;
        if (ViewLevel > 0 && models.Length == 0) return;
        if (models == null || models.Length == 0) models = d.AllModels;
        if (models == null) return;
        foreach (var model in models)
        {
            if (model?.Geometries == null) continue;
            bool skin = ((model.SkeletonBinding >> 8) & 0xFF) > 0;
            int bone = (int)((model.SkeletonBinding >> 24) & 0xFF);
            if (hidden != null && !skin && hidden.Contains(bone)) continue;
            Matrix m = Matrix.Identity;
            if (fixedTransform.HasValue) m = fixedTransform.Value;
            else if (!skin && pose != null && bone < pose.Length) m = pose[bone];
            foreach (var g in model.Geometries)
            {
                try { AddGeometry(b, g, m, d, skin ? hidden : null); }
                catch (Exception ex) { Program.Log($"3D-Geometrie übersprungen: {ex.Message}"); }
            }
        }
    }

    static void AddGeometry(Builder b, DrawableGeometry g, Matrix m, DrawableBase d, HashSet<int> hidden = null)
    {
        var vd = g.VertexData;
        var idx = g.IndexBuffer?.Indices;
        if (vd?.Info == null || vd.VertexBytes == null || idx == null || idx.Length < 3) return;
        var flags = vd.Info.Flags;
        bool hasN = (flags & (1u << 3)) != 0, hasUv = (flags & (1u << 6)) != 0, hasUv2 = (flags & (1u << 7)) != 0;

        var shader = g.Shader;
        if (shader == null && d.ShaderGroup?.Shaders?.data_items is { } sh && g.ShaderID < sh.Length) shader = sh[g.ShaderID];
        var p = new Prim { Material = MaterialFor(b, shader), Child = b.ChildPart };
        int n = vd.VertexCount;
        for (int v = 0; v < n; v++)
        {
            var pos = Read(vd, v, 0);
            var wp = Vector3.TransformCoordinate(new Vector3(Fin(pos.X), Fin(pos.Y), Fin(pos.Z)), m);
            wp = new Vector3(Fin(wp.X), Fin(wp.Y), Fin(wp.Z));
            // GTA (x, y, z) → glTF (x, z, -y)
            p.Pos.Add(wp.X); p.Pos.Add(wp.Z); p.Pos.Add(-wp.Y);
            b.Min = Vector3.Min(b.Min, new Vector3(wp.X, wp.Z, -wp.Y));
            b.Max = Vector3.Max(b.Max, new Vector3(wp.X, wp.Z, -wp.Y));
            if (hasN)
            {
                var nr = Read(vd, v, 3);
                var wn = Vector3.TransformNormal(new Vector3(Fin(nr.X), Fin(nr.Y), Fin(nr.Z)), m);
                if (wn.LengthSquared() > 1e-8f && float.IsFinite(wn.LengthSquared())) wn.Normalize(); else wn = Vector3.UnitZ;
                p.Nrm.Add(wn.X); p.Nrm.Add(wn.Z); p.Nrm.Add(-wn.Y);
            }
            if (hasUv)
            {
                var uv = Read(vd, v, 6);
                p.Uv.Add(Fin(uv.X)); p.Uv.Add(Fin(uv.Y));
            }
            var uv2 = hasUv2 ? Read(vd, v, 7) : (hasUv ? Read(vd, v, 6) : Vector4.Zero);
            p.Uv2.Add(Fin(uv2.X)); p.Uv2.Add(Fin(uv2.Y));
        }
        // Ausgeblendete Bones (turnOffBones): Vertices, deren Haupt-Bone versteckt ist
        bool[] hide = null;
        if (hidden != null && hidden.Count > 0 && (flags & (1u << 2)) != 0)
        {
            hide = new bool[n];
            bool hasW = (flags & (1u << 1)) != 0;
            for (int v = 0; v < n; v++)
            {
                var bi = RawBytes4(vd, v, 2);
                int best = 0;
                if (hasW)
                {
                    var bw = RawBytes4(vd, v, 1);
                    for (int k = 1; k < 4; k++) if (bw[k] > bw[best]) best = k;
                }
                int local = bi[best];
                int boneIdx = g.BoneIds != null && local < g.BoneIds.Length ? g.BoneIds[local] : local;
                hide[v] = hidden.Contains(boneIdx);
            }
        }
        // Spiegelung (rechte Räder) dreht die Dreiecksrichtung um
        bool flip = m.Determinant() < 0;
        int tris = idx.Length / 3;
        for (int t = 0; t < tris; t++)
        {
            uint a = idx[t * 3], c1 = idx[t * 3 + 1], c2 = idx[t * 3 + 2];
            if (a >= n || c1 >= n || c2 >= n) continue;
            if (hide != null && hide[a] && hide[c1] && hide[c2]) continue;
            if (flip) { p.Idx.Add(a); p.Idx.Add(c2); p.Idx.Add(c1); }
            else { p.Idx.Add(a); p.Idx.Add(c1); p.Idx.Add(c2); }
        }
        if (p.Idx.Count == 0) return;
        if (!hasN) p.Nrm = null;
        if (!hasUv) p.Uv = null;
        if (!hasUv && !hasUv2) p.Uv2 = null;
        b.Triangles += p.Idx.Count / 3;
        b.Prims.Add(p);
    }

    static byte[] RawBytes4(VertexData vd, int v, int c)
    {
        int o = v * vd.Info.Stride + vd.Info.GetComponentOffset(c);
        var b = vd.VertexBytes;
        return o + 4 <= b.Length ? new[] { b[o], b[o + 1], b[o + 2], b[o + 3] } : new byte[4];
    }

    static float Fin(float f) => float.IsFinite(f) && Math.Abs(f) < 1e6f ? f : 0f;

    /// <summary>Liest eine Vertex-Komponente unabhängig vom Speicherformat.</summary>
    internal static Vector4 Read(VertexData vd, int v, int c)
    {
        var info = vd.Info;
        var type = info.GetComponentType(c);
        int o = v * info.Stride + info.GetComponentOffset(c);
        var bytes = vd.VertexBytes;
        float F(int off) => o + off + 4 <= bytes.Length ? BitConverter.ToSingle(bytes, o + off) : 0f;
        float Hf(int off) => o + off + 2 <= bytes.Length ? (float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(bytes, o + off)) : 0f;
        switch (type)
        {
            case VertexComponentType.Float: return new Vector4(F(0), 0, 0, 0);
            case VertexComponentType.Float2: return new Vector4(F(0), F(4), 0, 0);
            case VertexComponentType.Float3: return new Vector4(F(0), F(4), F(8), 0);
            case VertexComponentType.Float4: return new Vector4(F(0), F(4), F(8), F(12));
            case VertexComponentType.Half2: return new Vector4(Hf(0), Hf(2), 0, 0);
            case VertexComponentType.Half4: return new Vector4(Hf(0), Hf(2), Hf(4), Hf(6));
            case VertexComponentType.RGBA8SNorm: return vd.GetRGBA8SNorm(v, c);
            case VertexComponentType.Colour:
            case VertexComponentType.UByte4:
                if (o + 4 > bytes.Length) return Vector4.Zero;
                return new Vector4(bytes[o] / 255f, bytes[o + 1] / 255f, bytes[o + 2] / 255f, bytes[o + 3] / 255f);
            default: return Vector4.Zero;
        }
    }

    static int MaterialFor(Builder b, ShaderFX shader)
    {
        uint sname = shader?.Name.Hash ?? 0;
        string texName = null;
        var ps = shader?.ParametersList?.Parameters;
        var hs = shader?.ParametersList?.Hashes;
        if (ps != null && hs != null)
        {
            for (int i = 0; i < ps.Length && i < hs.Length; i++)
            {
                uint ph = (uint)hs[i];
                if ((ph == DiffuseSampler || ph == PlateBgSampler) && ps[i].Data is TextureBase tb && !string.IsNullOrEmpty(tb.Name))
                {
                    texName = tb.Name;
                    if (ph == DiffuseSampler) break;
                }
            }
        }
        string kind = PaintShaders.Contains(sname) ? "paint" : GlassShaders.Contains(sname) ? "glass"
            : TireShaders.Contains(sname) ? "tire" : AlphaShaders.Contains(sname) ? "alpha" : "basic";
        string liveryTex = null;
        if (kind == "paint" && ps != null && hs != null && b.Livery != "-")
        {
            for (int i = 0; i < ps.Length && i < hs.Length; i++)
                if ((uint)hs[i] == Livery.LiverySampler && ps[i].Data is TextureBase lt && !string.IsNullOrEmpty(lt.Name)) { liveryTex = lt.Name; break; }
            if (liveryTex != null && !string.IsNullOrEmpty(b.Livery)) liveryTex = b.Livery;
        }
        var shaderName = ShaderUpgrade.NameOf(sname);
        bool overlay = (shader?.RenderBucket ?? 0) == 2 || LiveEdit.IsOverlayShader(shaderName);
        int layer = shaderName?.StartsWith("vehicle_") == true ? Paintwork.Layer(shader) : -1;
        var fix = kind == "paint" ? Paintwork.Fixed(shader) : null;
        bool tint = kind == "basic" && layer is 1 or 2;
        string area = b.Areas && !b.ChildPart ? Paintwork.KeyOf(shader) : null;
        string key = kind + "|" + (texName ?? "") + "|" + (liveryTex ?? "") + (overlay ? "|decal" : "") + (fix != null ? "|" + string.Join(",", fix) : "") + (tint ? "|farbe" : "") + "|" + area;
        if (b.MatIndex.TryGetValue(key, out var mi)) return mi;

        var mat = new Mat { Name = kind == "paint" ? "paint" : (texName ?? kind), Kind = kind, Shader = shaderName, Decal = overlay, Fixed = fix, Tint = tint, Area = area };
        void Source(string tn, string palette = null)
        {
            if (tn == null || !b.TexSource.TryGetValue(tn, out var fi) || !b.TexByName.TryGetValue(tn, out var tx)) return;
            mat.SrcTex = tx.Name; mat.SrcFile = fi; mat.SrcW = tx.Width; mat.SrcH = tx.Height;
            if (palette != null && b.TexSource.TryGetValue(palette, out var pi)) { mat.Palette = palette; mat.PaletteFile = pi; }
        }
        switch (kind)
        {
            case "paint":
                // Lackfarbe kommt im Spiel zur Laufzeit – Vorschau in Silber, malgenommen mit der Farbtextur
                if (texName != null && !Livery.IsNeutral(texName) && b.TexByName.TryGetValue(texName, out var dt) && dt.Width > 8) mat.Detail = ImageFor(b, texName);
                mat.Color = new[] { 0.62f, 0.64f, 0.67f, 1f };
                mat.Metallic = 0.6f; mat.Roughness = 0.3f;
                if (liveryTex != null)
                {
                    int li = ImageFor(b, liveryTex);
                    if (li >= 0) { mat.Texture = li; mat.TexCoord = 1; b.LiveryShown = liveryTex; Source(liveryTex); }
                }
                break;
            case "glass":
                mat.Color = new[] { 0.08f, 0.1f, 0.12f, 0.45f };
                mat.Alpha = "BLEND"; mat.Metallic = 0.2f; mat.Roughness = 0.05f; mat.DoubleSided = true;
                break;
            case "tire":
                mat.Color = new[] { 0.12f, 0.12f, 0.12f, 1f }; mat.Roughness = 0.9f;
                break;
        }
        if (kind != "paint" && kind != "glass" && texName != null)
        {
            if (b.FallbackDiffuse != null && !b.TexByName.ContainsKey(texName) && !texName.ToLowerInvariant().EndsWith("_n"))
                texName = b.FallbackDiffuse.Name;
            if (b.FallbackDiffuse != null && kind == "basic" && texName != b.FallbackDiffuse.Name && texName.Contains("diff", StringComparison.OrdinalIgnoreCase))
                texName = b.FallbackDiffuse.Name;
            // Waffen: Standard-Tönung aus der Palette einrechnen – sonst wäre z. B. die schwarze Pistole weiß
            var (_, tintPal) = WeaponTint.Names(shader);
            int img = ImageFor(b, texName, tintPal);
            if (img >= 0)
            {
                mat.Texture = img;
                mat.Color = new[] { 1f, 1f, 1f, 1f };
                Source(texName, tintPal);
                if (kind == "alpha") { mat.Alpha = "MASK"; mat.DoubleSided = true; }
            }
            else
            {
                b.Missing++;
                mat.Color = GuessColor(texName, mat.Color[3]);
                if (kind == "alpha") { mat.Alpha = "OPAQUE"; }
            }
        }
        else if (kind != "paint" && kind != "glass" && texName == null && kind != "tire")
        {
            mat.Color = new[] { 0.3f, 0.3f, 0.32f, mat.Color[3] };
        }
        // Normal- und Glanz-Map für die Vorschau
        if (kind != "glass" && ps != null && hs != null)
            for (int i = 0; i < ps.Length && i < hs.Length; i++)
            {
                if (ps[i].Data is not TextureBase mt || string.IsNullOrEmpty(mt.Name)) continue;
                if ((uint)hs[i] == BumpSamplerH) mat.Normal = MapImageFor(b, mt.Name, true);
                else if ((uint)hs[i] == SpecSamplerH && kind != "paint" && !string.Equals(mt.Name, texName, StringComparison.OrdinalIgnoreCase))
                    mat.Rough = MapImageFor(b, mt.Name, false);
            }
        mi = b.Mats.Count;
        b.Mats.Add(mat);
        b.MatIndex[key] = mi;
        return mi;
    }

    /// <summary>Ersatzfarbe für GTA-Standardtexturen, die nicht im Mod enthalten sind (vehshare usw.).</summary>
    static float[] GuessColor(string name, float alpha)
    {
        var n = name.ToLowerInvariant();
        float g;
        if (n.Contains("black") || n.Contains("tyre") || n.Contains("tire") || n.Contains("rubber") || n.Contains("carbon") || n.Contains("dark")) g = 0.04f;
        else if (n.Contains("plastic") || n.Contains("grill") || n.Contains("mesh") || n.Contains("dinghy")) g = 0.07f;
        else if (n.Contains("chrome") || n.Contains("metal") || n.Contains("silver")) g = 0.65f;
        else if (n.Contains("plate")) g = 0.85f;
        else if (n.Contains("white")) g = 0.9f;
        else if (n.Contains("red")) return new[] { 0.6f, 0.05f, 0.05f, alpha };
        else if (n.Contains("orange") || n.Contains("amber")) return new[] { 0.8f, 0.4f, 0.05f, alpha };
        else g = 0.18f;
        return new[] { g, g, g, alpha };
    }

    static int ImageFor(Builder b, string name, string tintPalette = null)
    {
        var key = tintPalette == null ? name : name + "|tint";
        if (b.ImgIndex.TryGetValue(key, out var i)) return i;
        int idx = -1;
        if (b.TexByName.TryGetValue(name, out var t))
        {
            try
            {
                byte[] png = null;
                if (tintPalette != null && b.TexByName.TryGetValue(tintPalette, out var pal))
                {
                    var (px, w, h) = Textures.PixelsMax(t, TextureLimit);
                    if (WeaponTint.Bake(px, pal)) png = Png.EncodeBgra(px, w, h);
                }
                png ??= TexturePng(t, TextureLimit);
                if (png != null) { idx = b.Images.Count; b.Images.Add(png); }
            }
            catch (Exception ex) { Program.Log($"3D-Textur {name}: {ex.Message}"); }
        }
        b.ImgIndex[key] = idx;
        return idx;
    }

    /// <summary>GTA-Normal-Map (DirectX, evtl. nur R/G) bzw. Glanz-Map (R = Stärke, A = Glätte) als glTF-Textur.</summary>
    static int MapImageFor(Builder b, string name, bool normal)
    {
        var key = name + (normal ? "|n" : "|s");
        if (b.ImgIndex.TryGetValue(key, out var i)) return i;
        int idx = -1;
        if (b.TexByName.TryGetValue(name, out var t))
        {
            try
            {
                var (px, w, h) = Textures.PixelsMax(t, TextureLimit);
                if (px != null && px.Length >= w * h * 4)
                {
                    var o = new byte[w * h * 4];
                    for (int p = 0; p < w * h * 4; p += 4)
                    {
                        if (normal)
                        {
                            double x = px[p + 2] / 255.0 * 2 - 1, y = px[p + 1] / 255.0 * 2 - 1;
                            double z = Math.Sqrt(Math.Max(0, 1 - x * x - y * y));
                            o[p + 2] = (byte)Math.Round((x + 1) * 127.5);
                            o[p + 1] = (byte)Math.Round((-y + 1) * 127.5); // DirectX → OpenGL (glTF)
                            o[p] = (byte)Math.Round((z + 1) * 127.5);
                        }
                        else
                        {
                            double inten = px[p + 2] / 255.0, gloss = px[p + 3] / 255.0;
                            double rough = Math.Clamp(1 - inten * (0.4 + 0.6 * gloss), 0.05, 1);
                            o[p + 2] = 0; o[p + 1] = (byte)Math.Round(rough * 255); o[p] = 0; // G = Roughness, B = Metall
                        }
                        o[p + 3] = 255;
                    }
                    idx = b.Images.Count;
                    b.Images.Add(Png.EncodeBgra(o, w, h));
                }
            }
            catch (Exception ex) { Program.Log($"3D-Map {name}: {ex.Message}"); }
        }
        b.ImgIndex[key] = idx;
        return idx;
    }

    static byte[] TexturePng(Texture t, int maxSize)
    {
        var uri = Textures.ThumbPublic(t, maxSize);
        if (uri == null) return null;
        var comma = uri.IndexOf(',');
        return Convert.FromBase64String(uri[(comma + 1)..]);
    }

    // ------------------------------------------------------------------ GLB schreiben

    static byte[] WriteGlb(Builder b)
    {
        var bin = new MemoryStream();
        var views = new List<object>();
        var accessors = new List<object>();
        var meshes = new List<object>();
        var nodes = new List<object>();

        int View(byte[] data, int? target)
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            long off = bin.Length;
            bin.Write(data);
            var v = new Dictionary<string, object> { ["buffer"] = 0, ["byteOffset"] = off, ["byteLength"] = data.Length };
            if (target.HasValue) v["target"] = target.Value;
            views.Add(v);
            return views.Count - 1;
        }
        int FloatAcc(List<float> f, int comps, string type, bool minmax)
        {
            var bytes = new byte[f.Count * 4];
            Buffer.BlockCopy(f.ToArray(), 0, bytes, 0, bytes.Length);
            var acc = new Dictionary<string, object>
            {
                ["bufferView"] = View(bytes, 34962), ["componentType"] = 5126, ["count"] = f.Count / comps, ["type"] = type,
            };
            if (minmax)
            {
                var mn = new float[comps]; var mx = new float[comps];
                for (int c = 0; c < comps; c++) { mn[c] = float.MaxValue; mx[c] = float.MinValue; }
                for (int i = 0; i < f.Count; i++) { int c = i % comps; mn[c] = Math.Min(mn[c], f[i]); mx[c] = Math.Max(mx[c], f[i]); }
                acc["min"] = mn; acc["max"] = mx;
            }
            accessors.Add(acc);
            return accessors.Count - 1;
        }

        var images = new List<object>();
        var textures = new List<object>();
        foreach (var img in b.Images)
        {
            images.Add(new Dictionary<string, object> { ["bufferView"] = View(img, null), ["mimeType"] = "image/png" });
            textures.Add(new Dictionary<string, object> { ["source"] = images.Count - 1, ["sampler"] = 0 });
        }

        var materials = b.Mats.Select(m =>
        {
            var pbr = new Dictionary<string, object>
            {
                ["baseColorFactor"] = m.Color, ["metallicFactor"] = m.Metallic, ["roughnessFactor"] = m.Roughness,
            };
            if (m.Texture >= 0) pbr["baseColorTexture"] = new Dictionary<string, object> { ["index"] = m.Texture, ["texCoord"] = m.TexCoord };
            if (m.Rough >= 0) { pbr["metallicRoughnessTexture"] = new Dictionary<string, object> { ["index"] = m.Rough }; pbr["roughnessFactor"] = 1f; pbr["metallicFactor"] = 0f; }
            var md = new Dictionary<string, object> { ["name"] = m.Name, ["pbrMetallicRoughness"] = pbr, ["alphaMode"] = m.Alpha, ["doubleSided"] = m.DoubleSided };
            if (m.Normal >= 0) md["normalTexture"] = new Dictionary<string, object> { ["index"] = m.Normal };
            if (m.Alpha == "MASK") md["alphaCutoff"] = 0.3f;
            // Platz „emissive“ als Transportweg: Der Viewer legt das Bild als Farbtextur unter die Folie (ohne Leuchten)
            if (m.Detail >= 0) md["emissiveTexture"] = new Dictionary<string, object> { ["index"] = m.Detail };
            var gta = new Dictionary<string, object> { ["kind"] = m.Kind, ["shader"] = m.Shader, ["decal"] = m.Decal };
            if (m.Fixed != null) gta["fixed"] = m.Fixed;
            if (m.Tint) gta["tint"] = true;
            if (m.Area != null) gta["area"] = m.Area;
            if (m.SrcFile >= 0)
            {
                gta["tex"] = m.SrcTex; gta["src"] = m.SrcFile; gta["w"] = m.SrcW; gta["h"] = m.SrcH; gta["uv"] = m.TexCoord;
                if (m.PaletteFile >= 0) { gta["pal"] = m.Palette; gta["palSrc"] = m.PaletteFile; }
            }
            md["extras"] = new Dictionary<string, object> { ["gta"] = gta };
            return (object)md;
        }).ToList();

        foreach (var p in b.Prims)
        {
            var attrs = new Dictionary<string, object> { ["POSITION"] = FloatAcc(p.Pos, 3, "VEC3", true) };
            if (p.Nrm != null) attrs["NORMAL"] = FloatAcc(p.Nrm, 3, "VEC3", false);
            if (p.Uv != null) attrs["TEXCOORD_0"] = FloatAcc(p.Uv, 2, "VEC2", false);
            if (p.Uv2 != null && b.Mats[p.Material].TexCoord == 1) attrs["TEXCOORD_1"] = FloatAcc(p.Uv2, 2, "VEC2", false);
            if (b.RigBones != null && p.Joints != null)
            {
                var jb = new byte[p.Joints.Count * 2];
                Buffer.BlockCopy(p.Joints.ToArray(), 0, jb, 0, jb.Length);
                accessors.Add(new Dictionary<string, object> { ["bufferView"] = View(jb, 34962), ["componentType"] = 5123, ["count"] = p.Joints.Count / 4, ["type"] = "VEC4" });
                attrs["JOINTS_0"] = accessors.Count - 1;
                attrs["WEIGHTS_0"] = FloatAcc(p.Weights, 4, "VEC4", false);
            }
            var ib = new byte[p.Idx.Count * 4];
            Buffer.BlockCopy(p.Idx.ToArray(), 0, ib, 0, ib.Length);
            accessors.Add(new Dictionary<string, object> { ["bufferView"] = View(ib, 34963), ["componentType"] = 5125, ["count"] = p.Idx.Count, ["type"] = "SCALAR" });
            int ia = accessors.Count - 1;
            meshes.Add(new Dictionary<string, object>
            {
                ["primitives"] = new[] { new Dictionary<string, object> { ["attributes"] = attrs, ["indices"] = ia, ["material"] = p.Material } },
            });
            var node = new Dictionary<string, object> { ["mesh"] = meshes.Count - 1 };
            if (b.RigBones != null) node["skin"] = 0;
            if (p.Child) node["extras"] = new Dictionary<string, object> { ["child"] = true };
            nodes.Add(node);
        }
        var sceneNodes = Enumerable.Range(0, nodes.Count).ToList();
        List<object> skins = null;
        if (b.RigBones != null)
        {
            // Wurzel „GTA“ (Z oben → Y oben), darunter die Bones
            var bones = b.RigBones;
            int axis = nodes.Count;
            int first = axis + 1;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var children = new List<int>[bones.Length];
            for (int i = 0; i < bones.Length; i++) children[i] = new List<int>();
            var roots = new List<int>();
            for (int i = 0; i < bones.Length; i++)
            {
                int pi = bones[i].ParentIndex;
                if (pi >= 0 && pi < bones.Length && pi != i) children[pi].Add(first + i); else roots.Add(first + i);
            }
            nodes.Add(new Dictionary<string, object> { ["name"] = "GTA", ["rotation"] = new[] { -0.70710678f, 0f, 0f, 0.70710678f }, ["children"] = roots });
            for (int i = 0; i < bones.Length; i++)
            {
                var bn = bones[i];
                var name = string.IsNullOrEmpty(bn.Name) ? $"bone_{i}" : bn.Name;
                if (!used.Add(name)) { name = $"{name}_{i}"; used.Add(name); }
                var q = bn.Rotation; if (q.LengthSquared() < 1e-8f) q = Quaternion.Identity; q.Normalize();
                var s = bn.Scale; if (s.LengthSquared() < 1e-8f) s = Vector3.One;
                var nd = new Dictionary<string, object>
                {
                    ["name"] = name,
                    ["translation"] = new[] { bn.Translation.X, bn.Translation.Y, bn.Translation.Z },
                    ["rotation"] = new[] { q.X, q.Y, q.Z, q.W },
                    ["scale"] = new[] { s.X, s.Y, s.Z },
                    ["extras"] = new Dictionary<string, object> { ["tag"] = (int)bn.Tag },
                };
                if (children[i].Count > 0) nd["children"] = children[i];
                nodes.Add(nd);
            }
            var ibm = new List<float>(bones.Length * 16);
            for (int i = 0; i < bones.Length; i++)
            {
                var inv = Matrix.Invert(b.RigAbs[i]);
                ibm.AddRange(new[] { inv.M11, inv.M12, inv.M13, inv.M14, inv.M21, inv.M22, inv.M23, inv.M24, inv.M31, inv.M32, inv.M33, inv.M34, inv.M41, inv.M42, inv.M43, inv.M44 });
            }
            var ib2 = new byte[ibm.Count * 4];
            Buffer.BlockCopy(ibm.ToArray(), 0, ib2, 0, ib2.Length);
            accessors.Add(new Dictionary<string, object> { ["bufferView"] = View(ib2, null), ["componentType"] = 5126, ["count"] = bones.Length, ["type"] = "MAT4" });
            skins = new List<object> { new Dictionary<string, object> {
                ["joints"] = Enumerable.Range(first, bones.Length).ToArray(), ["inverseBindMatrices"] = accessors.Count - 1, ["skeleton"] = axis } };
            sceneNodes.Add(axis);
        }
        while (bin.Length % 4 != 0) bin.WriteByte(0);

        var gltf = new Dictionary<string, object>
        {
            ["asset"] = new Dictionary<string, object> { ["version"] = "2.0", ["generator"] = "GTA Tool" },
            ["scene"] = 0,
            ["scenes"] = new[] { new Dictionary<string, object> { ["nodes"] = sceneNodes.ToArray() } },
            ["nodes"] = nodes, ["meshes"] = meshes, ["materials"] = materials, ["accessors"] = accessors,
            ["bufferViews"] = views, ["buffers"] = new[] { new Dictionary<string, object> { ["byteLength"] = bin.Length } },
        };
        if (skins != null) gltf["skins"] = skins;
        if (images.Count > 0)
        {
            gltf["images"] = images; gltf["textures"] = textures;
            gltf["samplers"] = new[] { new Dictionary<string, object> { ["magFilter"] = 9729, ["minFilter"] = 9987, ["wrapS"] = 10497, ["wrapT"] = 10497 } };
        }
        var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(gltf));
        int jsonPad = (4 - json.Length % 4) % 4;
        var binBytes = bin.ToArray();

        using var o = new MemoryStream();
        var w = new BinaryWriter(o);
        int total = 12 + 8 + json.Length + jsonPad + 8 + binBytes.Length;
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)total);
        w.Write((uint)(json.Length + jsonPad)); w.Write(0x4E4F534Au); w.Write(json);
        for (int i = 0; i < jsonPad; i++) w.Write((byte)0x20);
        w.Write((uint)binBytes.Length); w.Write(0x004E4942u); w.Write(binBytes);
        w.Flush();
        return o.ToArray();
    }
}
