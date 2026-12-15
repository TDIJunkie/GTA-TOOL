using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Material-Maps (Normal, Specular, Roughness, Metallic, Displacement, Opacity) zu einer Farbtextur hinzufügen.
/// GTA kennt nur Normal (BumpSampler), Glanz (SpecSampler) und Höhe (HeightSampler, Parallax-Shader):
///  - Specular/Roughness/Metallic werden zu einer GTA-Glanz-Map zusammengerechnet
///    (R/G/B = Glanzstärke, A = Glätte = 1 − Roughness).
///  - Opacity wandert in den Alpha-Kanal der Farbtextur.
///  - Displacement wird zur Höhen-Map.
/// Die Maps werden neben die Farbtextur gelegt und in allen Materialien eingetragen, die diese Farbtextur benutzen.
/// </summary>
public static class TextureMaps
{
    static uint H(string s) => JenkHash.GenHash(s.ToLowerInvariant());
    static readonly uint DiffuseSampler = H("DiffuseSampler");

    record Kind(string Label, string Suffix, uint Sampler, TextureFormat Format);
    static readonly Kind NormalKind = new("Normal-Map", "_n", H("BumpSampler"), TextureFormat.D3DFMT_ATI2);
    static readonly Kind SpecKind = new("Glanz-Map (Specular)", "_s", H("SpecSampler"), TextureFormat.D3DFMT_DXT5);
    static readonly Kind HeightKind = new("Höhen-Map (Displacement)", "_h", H("HeightSampler"), TextureFormat.D3DFMT_DXT1);

    class Hit
    {
        public Textures.Container C;
        public ShaderGroup Group;
        public ShaderFX Shader;
        public string DiffName;
    }

    public static object Add(string file, string name, Dictionary<string, string> maps, bool flipGreen,
        List<string> models, bool mapsInModel, string backupDir) => Add(file, name, maps, flipGreen, models, mapsInModel, backupDir, null);

    static object Add(string file, string name, Dictionary<string, string> maps, bool flipGreen,
        List<string> models, bool mapsInModel, string backupDir, List<string> upgraded)
    {
        var given = maps.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (given.Count == 0) throw new UserError("Bitte mindestens eine Map auswählen.");
        foreach (var kv in given)
            if (!File.Exists(kv.Value)) throw new UserError($"Bild nicht gefunden: {kv.Value}");

        var warnings = new List<string>();
        var tmp = Textures.TempDir();
        try
        {
            Program.Progress("Texturen werden gelesen …", 5);
            var diffC = Textures.Open(file);
            var diffList = Textures.TexList(diffC);
            var diff = diffList.FirstOrDefault(t => Eq(t.Name, name)) ?? throw new UserError($"Textur {name} nicht gefunden.");

            // ---- Modelle sammeln, deren Materialien diese Farbtextur benutzen
            var containers = new List<Textures.Container>();
            if (diffC.Ytd == null) containers.Add(diffC);
            bool explicitModels = models.Count > 0;
            var foreignRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // Map-Namen, die andere Materialien benutzen
            var hits = new List<Hit>();

            IEnumerable<string> candidates = explicitModels ? models : ScanModels(file);
            var candList = candidates.Where(m => !SamePath(m, file)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int ci = 0;
            foreach (var m in candList)
            {
                Program.Progress($"Modelle werden durchsucht ({++ci}/{candList.Count}) …", 5 + (int)(40.0 * ci / Math.Max(1, candList.Count)));
                Textures.Container mc;
                try { mc = Textures.Open(m); } catch { continue; }
                // Modelle mit eigener eingebetteter Kopie der Farbtextur werden über ihre eigene Datei bearbeitet
                if (!explicitModels && Textures.TexList(mc).Any(t => Eq(t.Name, name))) continue;
                containers.Add(mc);
            }

            foreach (var c in containers)
                foreach (var sg in c.ShaderGroups)
                    foreach (var sh in sg.Shaders?.data_items ?? Array.Empty<ShaderFX>())
                    {
                        var d = TexName(sh, DiffuseSampler);
                        if (d != null && Eq(d, name)) hits.Add(new Hit { C = c, Group = sg, Shader = sh, DiffName = name });
                    }

            // Kleidung: die Variante (b, c …) steht nicht im Shader – dann alle Materialien des Modells
            if (hits.Count == 0 && explicitModels)
                foreach (var c in containers.Where(c => c != diffC))
                    foreach (var sg in c.ShaderGroups)
                        foreach (var sh in sg.Shaders?.data_items ?? Array.Empty<ShaderFX>())
                        {
                            var d = TexName(sh, DiffuseSampler);
                            if (d != null) hits.Add(new Hit { C = c, Group = sg, Shader = sh, DiffName = d });
                        }
            // Maps, die auch andere Materialien benutzen, werden nicht überschrieben
            foreach (var c in containers)
                foreach (var sg in c.ShaderGroups)
                    foreach (var sh in sg.Shaders?.data_items ?? Array.Empty<ShaderFX>())
                        if (!hits.Any(x => ReferenceEquals(x.Shader, sh))) CollectMapRefs(sh, foreignRefs);

            // ---- Materialien ohne Platz für die gewählten Maps auf einen passenden GTA-Shader umstellen (einmalig, dann neu einlesen)
            if (upgraded == null)
            {
                var need = new HashSet<uint>();
                if (given.ContainsKey("normal")) need.Add(NormalKind.Sampler);
                if (given.ContainsKey("specular") || given.ContainsKey("roughness") || given.ContainsKey("metallic")) need.Add(SpecKind.Sampler);
                if (given.ContainsKey("height")) need.Add(HeightKind.Sampler);
                var byFile = hits.Where(x => need.Any(n => Param(x.Shader, n) == null)).GroupBy(x => x.C.File, StringComparer.OrdinalIgnoreCase).ToList();
                if (byFile.Count > 0)
                {
                    var done = new List<string>();
                    foreach (var g in byFile)
                    {
                        Program.Progress($"Material wird umgestellt ({Path.GetFileName(g.Key)}) …", 30);
                        // Normal-Map-Shader brauchen fast immer auch eine Glanz-Map → mit anfordern, damit ein normal_spec-Shader gewählt wird
                        var n2 = new HashSet<uint>(need);
                        if (n2.Contains(NormalKind.Sampler) || n2.Contains(HeightKind.Sampler)) n2.Add(SpecKind.Sampler);
                        var (ch, fail) = ShaderUpgrade.Upgrade(g.Key, g.Select(x => x.DiffName).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), n2, backupDir);
                        if (ch.Count == 0 && n2.Count > need.Count) (ch, fail) = ShaderUpgrade.Upgrade(g.Key, g.Select(x => x.DiffName).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), need, backupDir);
                        done.AddRange(ch);
                    }
                    if (done.Count > 0)
                    {
                        Textures.TryDelete(tmp);
                        return Add(file, name, maps, flipGreen, models, mapsInModel, backupDir, done);
                    }
                    upgraded = new List<string>();
                }
            }

            if (hits.Count == 0)
                warnings.Add("Kein Modell gefunden, das diese Textur benutzt – die Maps wurden nur in die Texturdatei gelegt.");

            // ---- Ziel für die Maps: neben der Farbtextur, bei Kleidung eingebettet im Modell (gilt für alle Varianten)
            var dest = diffC;
            if (mapsInModel && explicitModels)
            {
                var mc = hits.Select(x => x.C).FirstOrDefault(c => c != diffC) ?? containers.FirstOrDefault(c => c != diffC);
                if (mc != null)
                {
                    dest = mc;
                    if (dest.Dict == null)
                    {
                        var sg = hits.FirstOrDefault(x => x.C == dest)?.Group ?? dest.ShaderGroups.FirstOrDefault()
                            ?? throw new UserError("Das Modell hat keine Materialien.");
                        sg.TextureDictionary = new TextureDictionary();
                        dest.Dict = sg.TextureDictionary;
                    }
                }
            }
            var destList = dest == diffC ? diffList : Textures.TexList(dest);
            var modified = new List<Textures.Container>();
            bool destChanged = false, diffChanged = false;
            var created = new List<string>();

            // Namen, die als Farbtextur oder in einem anderen Map-Platz benutzt werden – dürfen nicht überschrieben werden
            var diffuseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in containers)
                foreach (var sg in c.ShaderGroups)
                    foreach (var sh in sg.Shaders?.data_items ?? Array.Empty<ShaderFX>())
                        if (TexName(sh, DiffuseSampler) is { } dn) diffuseNames.Add(dn);
            HashSet<string> otherSlotRefs(Kind k)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var x in hits)
                    foreach (var o in new[] { NormalKind, SpecKind, HeightKind })
                        if (o != k && TexName(x.Shader, o.Sampler) is { } n) set.Add(n);
                return set;
            }

            // ---- Bilder vorbereiten
            Program.Progress("Maps werden umgerechnet …", 50);
            var pngs = new Dictionary<Kind, string>();
            if (given.TryGetValue("normal", out var nImg))
            {
                var (px, w, h) = LoadPixels(nImg, tmp, 0, 0);
                for (int i = 0; i < px.Length; i += 4) { if (flipGreen) px[i + 1] = (byte)(255 - px[i + 1]); px[i + 3] = 255; }
                pngs[NormalKind] = SavePng(tmp, "normal", px, w, h);
            }
            given.TryGetValue("specular", out var sImg);
            given.TryGetValue("roughness", out var rImg);
            given.TryGetValue("metallic", out var mImg);
            if (sImg != null || rImg != null || mImg != null)
                pngs[SpecKind] = BuildSpec(sImg, rImg, mImg, tmp);
            if (given.TryGetValue("height", out var hImg))
            {
                var (px, w, h) = LoadPixels(hImg, tmp, 0, 0);
                for (int i = 0; i < px.Length; i += 4) { var l = Lum(px, i); px[i] = px[i + 1] = px[i + 2] = l; px[i + 3] = 255; }
                pngs[HeightKind] = SavePng(tmp, "height", px, w, h);
            }

            // Plätze, die nach dem Umstellen leer sind, bekommen eine neutrale Map (flach / wenig Glanz)
            foreach (var k in new[] { NormalKind, SpecKind, HeightKind })
            {
                if (pngs.ContainsKey(k)) continue;
                if (!hits.Any(x => Param(x.Shader, k.Sampler) is { } pp && pp.Data == null)) continue;
                var px = new byte[4 * 4 * 4];
                for (int i = 0; i < px.Length; i += 4)
                {
                    if (k == NormalKind) { px[i] = 255; px[i + 1] = 128; px[i + 2] = 128; px[i + 3] = 255; }      // BGRA: flach
                    else if (k == SpecKind) { px[i] = px[i + 1] = px[i + 2] = 40; px[i + 3] = 100; }          // wenig Glanz
                    else { px[i] = px[i + 1] = px[i + 2] = 128; px[i + 3] = 255; }
                }
                pngs[k] = SavePng(tmp, "flat" + k.Suffix, px, 4, 4);
            }

            // ---- Opacity → Alpha der Farbtextur
            if (given.TryGetValue("opacity", out var oImg))
            {
                Program.Progress("Deckkraft wird eingerechnet …", 60);
                var px = Textures.FullPixels(diff, tmp);
                var (op, _, _) = LoadPixels(oImg, tmp, diff.Width, diff.Height);
                for (int i = 0; i < px.Length && i < op.Length; i += 4)
                    px[i + 3] = (byte)(Lum(op, i) * op[i + 3] / 255);
                var png = SavePng(tmp, "opacity", px, diff.Width, diff.Height);
                var fmt = HasAlpha(diff.Format) ? diff.Format : TextureFormat.D3DFMT_DXT5;
                var neu = Textures.BuildTexture(png, diff.Name, fmt, keepFormatFromDds: false);
                diffList[diffList.IndexOf(diff)] = neu;
                foreach (var c in containers) Textures.RelinkShaders(c, diff, neu);
                diff = neu;
                diffChanged = true;
                if (!modified.Contains(diffC)) modified.Add(diffC);
                created.Add($"{neu.Name} (Deckkraft im Alpha-Kanal)");
            }

            // ---- Maps erzeugen und in die Materialien eintragen
            int ki = 0;
            foreach (var (kind, png) in pngs)
            {
                Program.Progress($"{kind.Label} wird erstellt …", 65 + 25 * ki++ / Math.Max(1, pngs.Count));
                var built = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
                Texture Make(string tname)
                {
                    if (built.TryGetValue(tname, out var t)) return t;
                    var old = destList.FirstOrDefault(x => Eq(x.Name, tname));
                    var fmt = old?.Format ?? kind.Format;
                    if (kind == SpecKind && !HasAlpha(fmt)) fmt = TextureFormat.D3DFMT_DXT5; // Glätte steckt im Alpha-Kanal
                    t = Textures.BuildTexture(png, tname, fmt, keepFormatFromDds: false);
                    if (old != null)
                    {
                        destList[destList.IndexOf(old)] = t;
                        foreach (var c in containers) Textures.RelinkShaders(c, old, t);
                    }
                    else destList.Add(t);
                    built[tname] = t;
                    destChanged = true;
                    created.Add(tname);
                    return t;
                }

                // Je Farbtextur einen Map-Namen wählen: eine vorhandene, nur hier benutzte Map wird ersetzt,
                // sonst entsteht <farbtextur>_n/_s/_h. Nie eine Farbtextur oder eine anders genutzte Map überschreiben
                // (GTA nutzt z. B. die Farbtextur oft gleichzeitig als Glanz-Map).
                var nameFor = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var hit in hits)
                {
                    if (nameFor.ContainsKey(hit.DiffName)) continue;
                    var existing = TexName(hit.Shader, kind.Sampler);
                    if (existing != null && !Eq(existing, hit.DiffName) && !diffuseNames.Contains(existing) && !foreignRefs.Contains(existing)
                        && !otherSlotRefs(kind).Contains(existing)
                        && (existing.StartsWith(hit.DiffName, StringComparison.OrdinalIgnoreCase) || destList.Any(t => Eq(t.Name, existing))))
                        nameFor[hit.DiffName] = existing;
                }
                var noSlot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var hit in hits)
                {
                    var p = Param(hit.Shader, kind.Sampler);
                    if (p == null) { noSlot.Add(hit.DiffName); continue; }
                    var tname = nameFor.TryGetValue(hit.DiffName, out var en) ? en : hit.DiffName + kind.Suffix;
                    var tex = Make(tname);
                    p.DataType = 0;
                    p.Data = hit.C == dest && dest.Ytd == null ? tex : Textures.NameRef(tex.Name);
                    if (!modified.Contains(hit.C)) modified.Add(hit.C);
                }
                if (hits.Count == 0) Make(name + kind.Suffix);
                if (noSlot.Count > 0)
                    warnings.Add($"{kind.Label}: Für das Material „{string.Join("“, „", noSlot)}“ gibt es keinen passenden GTA-Shader mit diesem Platz. " +
                        "Die Map liegt in der Texturdatei, wirkt im Spiel aber nicht.");
            }

            // ---- Speichern
            Program.Progress("Wird gespeichert …", 92);
            if (destChanged)
            {
                dest.Dict.BuildFromTextureList(destList);
                if (!modified.Contains(dest)) modified.Add(dest);
            }
            if (diffChanged && dest != diffC) diffC.Dict.BuildFromTextureList(diffList);
            var files = new List<string>();
            foreach (var c in modified)
            {
                var bytes = c.Save();
                Session.Backup(c.File, backupDir);
                File.WriteAllBytes(c.File, bytes);
                files.Add(c.File);
            }
            Program.Progress("Fertig.", 100);
            return new
            {
                created = created.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                shaders = upgraded ?? new List<string>(),
                materials = hits.Count,
                files,
                warnings,
            };
        }
        finally { Textures.TryDelete(tmp); }
    }

    // ------------------------------------------------------------- Glanz-Map

    static string BuildSpec(string sImg, string rImg, string mImg, string tmp)
    {
        var first = sImg ?? rImg ?? mImg;
        var (basePx, w, h) = LoadPixels(first, tmp, 0, 0);
        byte[] Get(string img) => img == null ? null : img == first ? basePx : LoadPixels(img, tmp, w, h).px;
        var s = Get(sImg); var r = Get(rImg); var m = Get(mImg);
        // Alpha der Specular-Map als Glätte nutzen, wenn sie eine hat (und keine Roughness kommt)
        bool sAlpha = s != null && r == null && Enumerable.Range(0, s.Length / 4).Any(i => s[i * 4 + 3] < 250);
        var o = new byte[w * h * 4];
        for (int i = 0; i < o.Length; i += 4)
        {
            double inten = 0.5;
            if (s != null) inten = Lum(s, i) / 255.0;
            if (m != null)
            {
                double mv = Lum(m, i) / 255.0;
                inten = s != null ? Math.Max(inten, mv) : 0.25 + 0.75 * mv; // Metall glänzt stärker
            }
            double gloss = r != null ? 1.0 - Lum(r, i) / 255.0 : sAlpha ? s[i + 3] / 255.0 : 0.5;
            if (r != null && s == null) inten *= 0.4 + 0.6 * gloss; // raue Flächen glänzen schwächer
            var b = (byte)Math.Clamp((int)Math.Round(inten * 255), 0, 255);
            o[i] = o[i + 1] = o[i + 2] = b;
            o[i + 3] = (byte)Math.Clamp((int)Math.Round(gloss * 255), 0, 255);
        }
        return SavePng(tmp, "spec", o, w, h);
    }

    // ------------------------------------------------------------- Shader-Hilfen

    static ShaderParameter Param(ShaderFX sh, uint hash)
    {
        var ps = sh?.ParametersList?.Parameters;
        var hs = sh?.ParametersList?.Hashes;
        if (ps == null || hs == null) return null;
        for (int i = 0; i < ps.Length && i < hs.Length; i++)
            if ((uint)hs[i] == hash && ps[i].DataType == 0) return ps[i];
        return null;
    }

    static string TexName(ShaderFX sh, uint hash) => (Param(sh, hash)?.Data as TextureBase)?.Name is { Length: > 0 } n ? n : null;

    static void CollectMapRefs(ShaderFX sh, HashSet<string> set)
    {
        foreach (var k in new[] { NormalKind, SpecKind, HeightKind })
            if (TexName(sh, k.Sampler) is { } n) set.Add(n);
    }

    static IEnumerable<string> ScanModels(string file)
    {
        var dir = Path.GetDirectoryName(file);
        if (dir == null || !Directory.Exists(dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext != ".yft" && ext != ".ydr" && ext != ".ydd") continue;
            if (new FileInfo(f).Length > 120 * 1024 * 1024) continue;
            yield return f;
        }
    }

    // ------------------------------------------------------------- Bild-Hilfen

    /// <summary>Bild (PNG/JPG/TGA/DDS …) als BGRA-Pixel laden, optional auf w×h skalieren.</summary>
    internal static (byte[] px, int w, int h) LoadPixels(string image, string tmp, int w, int h)
    {
        var dir = Path.Combine(tmp, "img_" + Guid.NewGuid().ToString("N")[..8]);
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(outDir);
        var src = Path.Combine(dir, "src" + Path.GetExtension(image).ToLowerInvariant());
        File.Copy(image, src, true);
        var args = new List<string> { "-f", "B8G8R8A8_UNORM", "-m", "1", "-y", "-o", outDir };
        if (w > 0 && h > 0) args.AddRange(new[] { "-w", w.ToString(), "-h", h.ToString() });
        args.AddRange(new[] { "--", src });
        Textures.Texconv(args.ToArray());
        var raw = File.ReadAllBytes(Path.Combine(outDir, "src.dds"));
        int rh = BitConverter.ToInt32(raw, 12), rw = BitConverter.ToInt32(raw, 16);
        int hdr = 128 + (raw.Length > 88 && raw[84] == 'D' && raw[85] == 'X' && raw[86] == '1' && raw[87] == '0' ? 20 : 0);
        if (raw.Length < hdr + rw * rh * 4) throw new UserError($"Bild {Path.GetFileName(image)} konnte nicht gelesen werden.");
        var px = new byte[rw * rh * 4];
        Buffer.BlockCopy(raw, hdr, px, 0, px.Length);
        return (px, rw, rh);
    }

    static string SavePng(string tmp, string name, byte[] px, int w, int h)
    {
        var p = Path.Combine(tmp, name + "_" + Guid.NewGuid().ToString("N")[..6] + ".png");
        File.WriteAllBytes(p, Png.EncodeBgra(px, w, h));
        return p;
    }

    static byte Lum(byte[] px, int i) => (byte)Math.Clamp((int)Math.Round(px[i + 2] * 0.299 + px[i + 1] * 0.587 + px[i] * 0.114), 0, 255);

    static bool HasAlpha(TextureFormat f) => f is TextureFormat.D3DFMT_DXT3 or TextureFormat.D3DFMT_DXT5 or TextureFormat.D3DFMT_BC7
        or TextureFormat.D3DFMT_A8R8G8B8 or TextureFormat.D3DFMT_A8B8G8R8 or TextureFormat.D3DFMT_A1R5G5B5;

    static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }
}
