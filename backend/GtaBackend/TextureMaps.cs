using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Material-Maps (Farbe, Normal, Occlusion, Specular, Roughness, Metallic, Displacement, Opacity) zu einer Farbtextur hinzufügen.
/// GTA kennt nur Normal (BumpSampler), Glanz (SpecSampler) und Höhe (HeightSampler, Parallax-Shader):
///  - Specular/Roughness/Metallic werden zu einer GTA-Glanz-Map zusammengerechnet
///    (R/G/B = Glanzstärke, A = Glätte = 1 − Roughness).
///  - Occlusion (AO) kennt GTA bei Modellen nicht als eigene Map → wird in Farbe und Glanz eingerechnet.
///  - Opacity wandert in den Alpha-Kanal der Farbtextur (außer bei Waffen mit Tönungs-Palette: dort steuert Alpha die Tönung).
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

    public static readonly string[] Keys = { "color", "normal", "occlusion", "specular", "roughness", "metallic", "height", "opacity" };

    public class Request
    {
        public string File, Name, BackupDir;
        public Dictionary<string, string> Maps = new();
        public bool FlipGreen;
        public float AoStrength = 1f;             // 0…1
        public int MaxSize;                       // größte Kantenlänge der neuen Texturen, 0 = wie das Bild
        public int Tile;                          // > 0: kachelbares Material, so oft über die Breite wiederholt (0 = Bilder passen zur UV-Aufteilung)
        public bool KeepDetail = true;            // kachelbares Material: Kanten/Gravuren der vorhandenen Textur und Normal-Map behalten
        public string DetailFile;                 // Texturdatei, aus der diese Details kommen (Original-Waffe) – leer = die bearbeitete Datei
        public List<string> Models = new();       // genau diese Modelle anpassen (Kleidung)
        public bool MapsInModel;
        public List<string> Scope = new();        // Modelle, die diese Texturdatei benutzen – leer = ganzer Ordner
    }

    class Hit
    {
        public Textures.Container C;
        public ShaderGroup Group;
        public ShaderFX Shader;
        public string DiffName;
    }

    public static object Add(Request q) => Add(q, null);

    static object Add(Request q, List<string> upgraded)
    {
        var (file, name, maps, models, mapsInModel, backupDir) = (q.File, q.Name, q.Maps, q.Models, q.MapsInModel, q.BackupDir);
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

            // Verschiedene Modelle benutzen oft gleiche Texturnamen aus verschiedenen Dateien. Ist bekannt, welche Modelle zu dieser
            // Texturdatei gehören (Scope), werden nur die angepasst – sonst würden fremde Modelle auf Maps verweisen, die sie nicht haben.
            var scope = q.Scope.Where(m => File.Exists(m)).ToList();
            void Collect(IEnumerable<string> candidates)
            {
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
            hits.Clear();
            foreach (var c in containers)
                foreach (var sg in c.ShaderGroups)
                    foreach (var sh in sg.Shaders?.data_items ?? Array.Empty<ShaderFX>())
                    {
                        var d = TexName(sh, DiffuseSampler);
                        if (d != null && Eq(d, name)) hits.Add(new Hit { C = c, Group = sg, Shader = sh, DiffName = name });
                    }
            }
            Collect(explicitModels ? models : scope.Count > 0 ? scope : diffC.Ytd == null ? Array.Empty<string>() : ScanModels(file));
            if (hits.Count == 0 && !explicitModels && scope.Count > 0 && diffC.Ytd != null)
                Collect(ScanModels(file).Where(m => !scope.Any(s => SamePath(s, m))));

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
                        return Add(q, done);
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

            // ---- Kachelbares Material: alles in der Größe der Farbtextur, Details aus der Original-Textur
            bool tile = q.Tile > 0;
            int tw = diff.Width, th = diff.Height;
            if (tile && q.MaxSize > 0) while (Math.Max(tw, th) > q.MaxSize) { tw /= 2; th /= 2; }
            (byte[] px, int w, int h) Img(string image) => tile ? LoadTiled(image, tmp, tw, th, q.Tile) : LoadCapped(image, tmp, q.MaxSize);
            float[] detail = null;
            byte[] oldNormal = null;
            if (tile && q.KeepDetail)
            {
                List<Texture> source = null;
                if (!string.IsNullOrEmpty(q.DetailFile) && File.Exists(q.DetailFile))
                    try { source = Textures.TexList(Textures.Open(q.DetailFile)); } catch { }
                Texture FindTex(string n) => n == null ? null : source?.FirstOrDefault(x => Eq(x.Name, n)) ?? (source == null ? diffList.Concat(destList).FirstOrDefault(x => Eq(x.Name, n)) : null);
                detail = Detail(PixelsAt(FindTex(name) ?? diff, tmp, tw, th), tw, th);
                var nName = hits.Select(x => TexName(x.Shader, NormalKind.Sampler)).FirstOrDefault(n => n != null);
                if (given.ContainsKey("normal") && FindTex(nName) is { } nt) oldNormal = PixelsAt(nt, tmp, tw, th);
            }

            // ---- Bilder vorbereiten
            Program.Progress("Maps werden umgerechnet …", 50);
            var pngs = new Dictionary<Kind, string>();
            if (given.TryGetValue("normal", out var nImg))
            {
                var (px, w, h) = Img(nImg);
                for (int i = 0; i < px.Length; i += 4) { if (q.FlipGreen) px[i + 1] = (byte)(255 - px[i + 1]); px[i + 3] = 255; }
                if (oldNormal != null) BlendNormals(px, oldNormal);
                pngs[NormalKind] = SavePng(tmp, "normal", px, w, h);
            }
            given.TryGetValue("specular", out var sImg);
            given.TryGetValue("roughness", out var rImg);
            given.TryGetValue("metallic", out var mImg);
            given.TryGetValue("occlusion", out var aoImg);
            var ao = float.IsNaN(q.AoStrength) ? 1f : Math.Clamp(q.AoStrength, 0f, 1f);
            if (sImg != null || rImg != null || mImg != null)
                pngs[SpecKind] = BuildSpec(sImg, rImg, mImg, aoImg, ao, Img, detail, tmp);
            if (given.TryGetValue("height", out var hImg))
            {
                var (px, w, h) = Img(hImg);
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

            // ---- Farbtextur: neues Bild, eingerechnete Occlusion, Opacity → Alpha
            given.TryGetValue("color", out var cImg);
            given.TryGetValue("opacity", out var oImg);
            bool tinted = hits.Any(x => WeaponTint.Names(x.Shader).pal != null);
            if (tinted && oImg != null)
            {
                warnings.Add("Opacity-Map übersprungen: Bei dieser Waffe steuert der Alpha-Kanal die Waffen-Tönung (Tint), nicht die Durchsichtigkeit.");
                oImg = null;
            }
            if (cImg != null || aoImg != null || oImg != null)
            {
                Program.Progress("Farbtextur wird berechnet …", 60);
                int w = diff.Width, h = diff.Height;
                byte[] px;
                if (cImg != null)
                {
                    (px, w, h) = Img(cImg);
                    if (detail != null)
                        for (int i = 0; i < px.Length; i += 4)
                            for (int c = 0; c < 3; c++) px[i + c] = (byte)Math.Clamp((int)Math.Round(px[i + c] * detail[i / 4]), 0, 255);
                    if (tinted) for (int i = 3; i < px.Length; i += 4) px[i] = 255; // eigene Farben nicht von der Waffen-Tönung umfärben lassen
                }
                else px = Textures.FullPixels(diff, tmp);
                if (aoImg != null)
                {
                    var ap = tile ? LoadTiled(aoImg, tmp, w, h, q.Tile).px : LoadPixels(aoImg, tmp, w, h).px;
                    for (int i = 0; i < px.Length && i < ap.Length; i += 4)
                    {
                        float k = 1f - ao * (1f - Lum(ap, i) / 255f);
                        for (int c = 0; c < 3; c++) px[i + c] = (byte)Math.Clamp((int)Math.Round(px[i + c] * k), 0, 255);
                    }
                }
                if (oImg != null)
                {
                    var op = tile ? LoadTiled(oImg, tmp, w, h, q.Tile).px : LoadPixels(oImg, tmp, w, h).px;
                    for (int i = 0; i < px.Length && i < op.Length; i += 4) px[i + 3] = (byte)(Lum(op, i) * op[i + 3] / 255);
                }
                var png = SavePng(tmp, "farbe", px, w, h);
                bool needAlpha = false;
                for (int i = 3; i < px.Length && !needAlpha; i += 4) needAlpha = px[i] < 250;
                var fmt = needAlpha && !HasAlpha(diff.Format) ? TextureFormat.D3DFMT_DXT5 : diff.Format;
                var neu = Textures.BuildTexture(png, diff.Name, fmt, keepFormatFromDds: false);
                diffList[diffList.IndexOf(diff)] = neu;
                foreach (var c in containers) Textures.RelinkShaders(c, diff, neu);
                diff = neu;
                diffChanged = true;
                if (!modified.Contains(diffC)) modified.Add(diffC);
                var what = new[] { cImg != null ? "Farbe" : null, aoImg != null ? "Occlusion eingerechnet" : null, oImg != null ? "Deckkraft im Alpha-Kanal" : null }.Where(x => x != null);
                created.Add($"{neu.Name} ({string.Join(", ", what)})");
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
                    warnings.Add($"{kind.Label}: Für das Material „{string.Join("“, „", noSlot)}“ gibt es keinen passenden GTA-Shader mit diesem Platz – die Map wurde weggelassen.");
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

    static string BuildSpec(string sImg, string rImg, string mImg, string aoImg, float ao, Func<string, (byte[] px, int w, int h)> load, float[] detail, string tmp)
    {
        var first = sImg ?? rImg ?? mImg;
        var (basePx, w, h) = load(first);
        byte[] Get(string img)
        {
            if (img == null) return null;
            if (img == first) return basePx;
            var r = load(img);
            return r.w == w && r.h == h ? r.px : LoadPixels(img, tmp, w, h).px;
        }
        var s = Get(sImg); var r = Get(rImg); var m = Get(mImg); var occ = Get(aoImg);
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
            if (occ != null) inten *= 1.0 - ao * (1.0 - Lum(occ, i) / 255.0);     // verdeckte Stellen glänzen nicht
            if (detail != null) inten *= Math.Clamp(detail[i / 4], 0.35f, 1f);    // Fugen und Gravuren glänzen weniger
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

    /// <summary>Wie LoadPixels in Originalgröße, aber höchstens maxSize Pixel an der längeren Kante (0 = egal).</summary>
    static (byte[] px, int w, int h) LoadCapped(string image, string tmp, int maxSize)
    {
        var r = LoadPixels(image, tmp, 0, 0);
        int big = Math.Max(r.w, r.h);
        if (maxSize <= 0 || big <= maxSize) return r;
        double k = maxSize / (double)big;
        return LoadPixels(image, tmp, Math.Max(4, (int)Math.Round(r.w * k)), Math.Max(4, (int)Math.Round(r.h * k)));
    }

    /// <summary>Kachelbares Bild n-mal über die Breite wiederholen (Kacheln bleiben quadratisch), Ergebnis w×h.</summary>
    static (byte[] px, int w, int h) LoadTiled(string image, string tmp, int w, int h, int n)
    {
        int s = Math.Max(4, (int)Math.Round(w / (double)n));
        var (src, _, _) = LoadPixels(image, tmp, s, s); // auf Kachelgröße verkleinern (sauber gefiltert), dann wiederholen
        var o = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                Buffer.BlockCopy(src, (y % s * s + x % s) * 4, o, (y * w + x) * 4, 4);
        return (o, w, h);
    }

    static byte[] PixelsAt(Texture t, string tmp, int w, int h)
    {
        var px = Textures.FullPixels(t, tmp);
        if (t.Width == w && t.Height == h) return px;
        for (int i = 3; i < px.Length; i += 4) px[i] = 255; // Alpha würde beim Skalieren in die Farbe eingehen
        return LoadPixels(SavePng(tmp, "groesse", px, t.Width, t.Height), tmp, w, h).px;
    }

    /// <summary>
    /// Helligkeits-Details einer Textur als Faktor je Pixel (1 = normal, darunter Fugen/Gravuren/Schatten, darüber Kanten).
    /// Verglichen wird mit der Umgebung und der üblichen Helligkeit der Textur – so bleiben die Details, aber nicht die alte Farbe.
    /// </summary>
    static float[] Detail(byte[] px, int w, int h)
    {
        int n = w * h;
        var l = new float[n];
        var hist = new int[256];
        for (int i = 0; i < n; i++) { var v = Lum(px, i * 4); l[i] = v / 255f; if (v > 8) hist[v]++; }
        long total = hist.Sum(x => (long)x), acc = 0;
        int p = 255;
        for (int v = 0; v < 256 && total > 0; v++) { acc += hist[v]; if (acc >= total * 0.7) { p = v; break; } }
        float usual = Math.Max(0.02f, p / 255f);
        // Umgebungs-Helligkeit über Summentabelle
        int r = Math.Max(4, w / 24);
        var sum = new double[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            double row = 0;
            for (int x = 0; x < w; x++) { row += l[y * w + x]; sum[(y + 1) * (w + 1) + x + 1] = sum[y * (w + 1) + x + 1] + row; }
        }
        var f = new float[n];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - r), x1 = Math.Min(w, x + r + 1), y0 = Math.Max(0, y - r), y1 = Math.Min(h, y + r + 1);
                double around = (sum[y1 * (w + 1) + x1] - sum[y0 * (w + 1) + x1] - sum[y1 * (w + 1) + x0] + sum[y0 * (w + 1) + x0]) / ((x1 - x0) * (y1 - y0));
                f[y * w + x] = Math.Clamp((float)(l[y * w + x] / (0.5 * around + 0.5 * usual + 0.01)), 0.2f, 1.25f);
            }
        return f;
    }

    /// <summary>Feine Material-Normal-Map (px) mit der vorhandenen Normal-Map der Waffe verbinden (Ergebnis in px, BGRA).</summary>
    static void BlendNormals(byte[] px, byte[] old)
    {
        for (int i = 0; i + 3 < px.Length && i + 3 < old.Length; i += 4)
        {
            float ax = old[i + 2] / 127.5f - 1, ay = old[i + 1] / 127.5f - 1, bx = px[i + 2] / 127.5f - 1, by = px[i + 1] / 127.5f - 1;
            float az = MathF.Sqrt(Math.Max(0.01f, 1 - ax * ax - ay * ay)), bz = MathF.Sqrt(Math.Max(0.01f, 1 - bx * bx - by * by));
            float x = ax + bx, y = ay + by, z = az * bz, len = MathF.Sqrt(x * x + y * y + z * z);
            byte B(float v) => (byte)Math.Clamp((int)Math.Round((v / len + 1) * 127.5f), 0, 255);
            px[i + 2] = B(x); px[i + 1] = B(y); px[i] = B(z);
        }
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
