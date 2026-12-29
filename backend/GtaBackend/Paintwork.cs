using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Lackierbar machen: Autos, deren Karosserie im Spiel keine Lackfarbe annimmt, auf echten GTA-Lack umstellen.
/// Ob eine Fläche die Farbe annimmt, steht je Material in matDiffuseColor: (2, n, n) heißt „Farbe Nummer n des Fahrzeugs“ –
/// 1 = Hauptfarbe, 2 = Zweitfarbe, 4 = Felgen, 5 = keine, 6 = Innenraum, 7 = Armaturen (an 157 Original-Fahrzeugen geprüft).
/// Alles andere ist eine feste Farbe. Die Farbe wird mit der Farbtextur malgenommen – eine bunte oder dunkle Textur verdeckt sie also.
/// </summary>
public static class Paintwork
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly uint Mat = JenkHash.GenHash("matdiffusecolor"), Diffuse = ShaderUpgrade.Diffuse, Spec = ShaderUpgrade.Spec, Dirt = JenkHash.GenHash("dirtsampler");
    const string White = "vehicle_generic_smallspecmap";   // 4×4 reinweiß, liegt in GTAs gemeinsamer Fahrzeug-Texturdatei
    static readonly Regex Overlay = new(@"decal|badges|cutout|blurred|alpha", RegexOptions.Compiled);
    static readonly Regex NotBody = new(@"glass|tire|emissive|light|licenseplate|interior|dash|track|cloth|leather|water", RegexOptions.Compiled);
    static readonly Regex Trim = new(@"black|rubber|tyre|tire|chrome|grill|mesh|carbon|plastic|glass|light|under|chassis|engine|interior|exhaust|detail|doorshut|alloy|wheel|(^|_)rim|burnt|dinghy|wood|snow|rust|gun", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // ------------------------------------------------------------------ Materialien lesen

    static Vector4? Vec(ShaderFX s, uint hash)
    {
        var ps = s?.ParametersList?.Parameters; var hs = s?.ParametersList?.Hashes;
        for (int i = 0; ps != null && hs != null && i < ps.Length && i < hs.Length; i++) if ((uint)hs[i] == hash && ps[i].Data is Vector4 v) return v;
        return null;
    }

    static string Tex(ShaderFX s, uint hash)
    {
        var ps = s?.ParametersList?.Parameters; var hs = s?.ParametersList?.Hashes;
        for (int i = 0; ps != null && hs != null && i < ps.Length && i < hs.Length; i++) if ((uint)hs[i] == hash) return (ps[i].Data as TextureBase)?.Name;
        return null;
    }

    /// <summary>Farbnummer eines Materials: 1 Hauptfarbe, 2 Zweitfarbe … · 0 = feste Farbe · -1 = Material kennt keine Lackfarbe.</summary>
    internal static int Layer(ShaderFX s) => Vec(s, Mat) is not { } v ? -1 : Math.Abs(v.X - 2) < 0.01f && Math.Abs(v.Y - v.Z) < 0.01f && v.Y >= 0.99f ? (int)MathF.Round(v.Y) : 0;

    /// <summary>Farbe eines Lack-Materials, das die Wagenfarbe nicht annimmt: fester Wert oder Weiß („keine Farbe“, Felgen, Innenraum …). Sonst null.</summary>
    internal static float[] Fixed(ShaderFX s) => Vec(s, Mat) is not { } v || Layer(s) is 1 or 2 ? null : Layer(s) == 0 ? new[] { Math.Clamp(v.X, 0, 1), Math.Clamp(v.Y, 0, 1), Math.Clamp(v.Z, 0, 1) } : new[] { 1f, 1f, 1f };

    static string Num(float f) => f.ToString("0.##", Inv);
    static string Key(uint shader, string tex, Vector4? c) => $"{shader:X8}|{(tex ?? "").ToLowerInvariant()}|{(c is { } v ? $"{Num(v.X)},{Num(v.Y)},{Num(v.Z)}" : "-")}";

    /// <summary>Kennung einer Fläche – gleich in allen Detailstufen und Tuningteilen.</summary>
    internal static string KeyOf(ShaderFX s) => s == null ? "" : Key(s.Name.Hash, Tex(s, Diffuse), Vec(s, Mat));

    static XElement Param(XElement sh, uint hash) => sh.Element("Parameters")?.Elements("Item").FirstOrDefault(p => ShaderUpgrade.ParamHash(p) == hash);
    static float At(XElement e, string n) => float.TryParse((string)e?.Attribute(n), NumberStyles.Float, Inv, out var f) ? f : 0;
    static string KeyOf(XElement sh) => Key(ShaderUpgrade.NameHash(sh.Element("Name")?.Value), Param(sh, Diffuse)?.Element("Name")?.Value, Param(sh, Mat) is { } m ? new Vector4(At(m, "x"), At(m, "y"), At(m, "z"), 0) : null);

    // ------------------------------------------------------------------ Was sieht man von außen?

    class Area
    {
        public string Key, Tex; public ShaderFX Shader; public List<Logos.Geo> Geos = new(); public long[] Seen = new long[5]; public long All => Seen.Sum();
    }

    /// <summary>Auto von fünf Seiten „fotografieren“ und zählen, wie viel von jedem Material zu sehen ist (Glas verdeckt den Innenraum).</summary>
    static Dictionary<string, Area> Visible(YftFile yft)
    {
        var res = new Dictionary<string, Area>();
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        var tris = new List<(Vector3 a, Vector3 b, Vector3 c, Area area)>();
        foreach (var g in Logos.Geos(yft).Where(g => g.High))
        {
            var name = ShaderUpgrade.NameOf(g.Shader?.Name.Hash ?? 0) ?? "";
            if (Overlay.IsMatch(name) || (g.Shader?.RenderBucket ?? 0) >= 1 && !name.Contains("glass")) continue;
            Area area = null;
            if (g.Tag == "main" && g.Shader != null && !NotBody.IsMatch(name))
            {
                var k = KeyOf(g.Shader);
                if (!res.TryGetValue(k, out area)) res[k] = area = new Area { Key = k, Tex = g.Tex, Shader = g.Shader };
            }
            area?.Geos.Add(g);
            var pts = Logos.Points(g); var idx = g.G.IndexBuffer.Indices;
            foreach (var place in g.Places)
            {
                var p = place.IsIdentity ? pts : pts.Select(x => Vector3.TransformCoordinate(x, place)).ToArray();
                if (g.Tag == "main") foreach (var x in p) { min = Vector3.Min(min, x); max = Vector3.Max(max, x); }
                for (int t = 0; t + 2 < idx.Length; t += 3)
                    if (idx[t] < p.Length && idx[t + 1] < p.Length && idx[t + 2] < p.Length) tris.Add((p[idx[t]], p[idx[t + 1]], p[idx[t + 2]], area));
            }
        }
        if (min.X > max.X) return res;
        var size = max - min; float unit = Math.Max(size.X, Math.Max(size.Y, size.Z)) / 380;
        if (unit < 1e-6f) return res;
        for (int view = 0; view < 5; view++)
        {
            // links · rechts · oben · vorne · hinten
            Vector2 P(Vector3 p) => (view switch { 0 or 1 => new Vector2(p.Y - min.Y, p.Z - min.Z), 2 => new Vector2(p.X - min.X, p.Y - min.Y), _ => new Vector2(p.X - min.X, p.Z - min.Z) }) / unit;
            float D(Vector3 p) => view switch { 0 => p.X, 1 => -p.X, 2 => -p.Z, 3 => -p.Y, _ => p.Y };
            var ext = P(max); int w = (int)ext.X + 2, h = (int)ext.Y + 2;
            var depth = new float[w * h]; Array.Fill(depth, float.MaxValue); var owner = new Area[w * h];
            foreach (var (a, b, c, area) in tris)
            {
                float da = D(a), db = D(b), dc = D(c);
                Livery.Raster(P(a), P(b), P(c), w, h, (x, y, wa, wb, wc) => { float d = da * wa + db * wb + dc * wc; int i = y * w + x; if (d < depth[i]) { depth[i] = d; owner[i] = area; } }, 0);
            }
            foreach (var o in owner) if (o != null) o.Seen[view]++;
        }
        return res;
    }

    static string Where(long[] seen)
    {
        double all = Math.Max(1, seen.Sum());
        var names = new[] { ((seen[0] + seen[1]) / all, "Seiten"), (seen[2] / all, "oben (Haube, Dach)"), (seen[3] / all, "vorne"), (seen[4] / all, "hinten") };
        var hit = names.Where(n => n.Item1 >= 0.2).OrderByDescending(n => n.Item1).Select(n => n.Item2).ToList();
        var s = string.Join(" · ", hit.Count > 0 ? hit : new() { names.MaxBy(n => n.Item1).Item2 });
        return char.ToUpper(s[0]) + s[1..];
    }

    // ------------------------------------------------------------------ Texturen

    /// <summary>Texturen nach Namen suchen: Modell, Texturdateien des Autos, von GTA geteilte Texturen.</summary>
    class Finder
    {
        readonly List<string> files; readonly Dictionary<string, Texture> all = new(StringComparer.OrdinalIgnoreCase); int next;
        public Finder(string sessionDir, IEnumerable<string> own)
        {
            var shared = Path.Combine(sessionDir, GtaVehicles.SharedDir);
            files = own.Where(f => f != null && File.Exists(f)).Concat(Directory.Exists(shared) ? Directory.GetFiles(shared, "*.ytd") : Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        public Texture this[string name]
        {
            get
            {
                if (string.IsNullOrEmpty(name)) return null;
                Texture t;
                while (!all.TryGetValue(name, out t) && next < files.Count)
                    try { foreach (var x in Textures.TexList(Textures.Open(files[next++]))) if (x.Name != null) all.TryAdd(x.Name, x); } catch { /* verschlüsselt */ }
                return t;
            }
        }
    }

    static float Lum(float r, float g, float b) => 0.299f * r + 0.587f * g + 0.114f * b;

    /// <summary>Anteil der Bildpunkte mit deutlich anderem Farbton als die Grundfarbe – viel davon heißt: aufgemaltes Design statt nur Schatten.</summary>
    static double Colorful(byte[] px, int w, int h, Vector3 main, bool[] used)
    {
        static (float, float) Hue(float r, float g, float b) { float s = r + g + b + 0.15f; return (r / s, g / s); }
        var (mr, mg) = Hue(main.X, main.Y, main.Z); int n = 0, other = 0;
        for (int i = 0; i < w * h; i += Math.Max(1, w * h / 60000))
        {
            if (!used[i]) continue;
            var (r, g) = Hue(px[i * 4 + 2] / 255f, px[i * 4 + 1] / 255f, px[i * 4] / 255f); n++;
            if (Math.Abs(r - mr) + Math.Abs(g - mg) > 0.12f) other++;
        }
        return other / (double)Math.Max(1, n);
    }

    /// <summary>
    /// other = Anteil der sichtbaren Bildpunkte, die sich klar von der Grundfarbe abheben (Streifen, Schriften, Zweifarben-Lack).
    /// bright = Anteil, der hell und farblos genug ist, um jede Lackfarbe zu zeigen.
    /// </summary>
    static (double other, double bright) Pattern(byte[] px, int w, int h, Vector3 main, bool[] used)
    {
        int n = 0, other = 0, bright = 0; var m = main * 255;
        for (int i = 0; i < w * h; i++)
        {
            if (!used[i]) continue;
            int hi = Math.Max(px[i * 4], Math.Max(px[i * 4 + 1], px[i * 4 + 2])), lo = Math.Min(px[i * 4], Math.Min(px[i * 4 + 1], px[i * 4 + 2]));
            if (hi > 150 && hi - lo < 40) bright++;
            n++; if (Vector3.Distance(new Vector3(px[i * 4 + 2], px[i * 4 + 1], px[i * 4]), m) > 110) other++;
        }
        return (other / (double)Math.Max(1, n), bright / (double)Math.Max(1, n));
    }

    /// <summary>Häufigste Farbe der benutzten Bildpunkte (0–1) und welcher Anteil ihr ähnlich ist.</summary>
    static (Vector3 color, double same) Main(byte[] px, int w, int h, bool[] used)
    {
        var votes = new Dictionary<int, int>(); int n = 0;
        int step = Math.Max(1, w * h / 120000);
        for (int i = 0; i < w * h; i += step) { if (used != null && !used[i]) continue; int k = px[i * 4 + 2] >> 4 << 8 | px[i * 4 + 1] >> 4 << 4 | px[i * 4] >> 4; votes[k] = votes.GetValueOrDefault(k) + 1; n++; }
        if (n == 0) return used == null ? (Vector3.One, 1) : Main(px, w, h, null);
        var top = votes.MaxBy(v => v.Value).Key; var mid = new Vector3((top >> 8 & 15) * 16 + 8, (top >> 4 & 15) * 16 + 8, (top & 15) * 16 + 8);
        Vector3 sum = Vector3.Zero; int hit = 0;
        for (int i = 0; i < w * h; i += step)
        {
            if (used != null && !used[i]) continue;
            var c = new Vector3(px[i * 4 + 2], px[i * 4 + 1], px[i * 4]);
            if (Vector3.Distance(c, mid) < 40) { sum += c; hit++; }
        }
        return (hit == 0 ? mid / 255 : sum / hit / 255, hit / (double)n);
    }

    static string Hex(Vector3 c) => $"#{(int)Math.Clamp(c.X * 255, 0, 255):x2}{(int)Math.Clamp(c.Y * 255, 0, 255):x2}{(int)Math.Clamp(c.Z * 255, 0, 255):x2}";

    // ------------------------------------------------------------------ Zustand

    public static object Info(string sessionDir, string model, List<string> ytds)
    {
        var (main, hi) = Logos.Files(sessionDir, model);
        var yft = Logos.Load(sessionDir, hi ?? main);
        var areas = Visible(yft);
        double total = Math.Max(1, areas.Values.Sum(a => a.All));
        var find = new Finder(sessionDir, new[] { hi, main }.Concat(ytds));
        var rows = new List<(Area a, string kind, double share, string thumb, string color, bool design, double same)>();
        double painted = 0;
        foreach (var a in areas.Values.OrderByDescending(a => a.All))
        {
            double share = a.All / total; int layer = Layer(a.Shader);
            bool takes = layer is 1 or 2, neutral = Livery.IsNeutral(a.Tex);
            if (share < 0.01) { if (takes) painted += share; continue; }
            var c = Vector3.One; double same = 1, other = 0, bright = 1; string thumb = null; var tex = neutral ? null : find[a.Tex];
            if (tex != null) try { var (px, w, h) = Textures.PixelsMax(tex, 256); var used = Used(a.Geos, w, h); (c, same) = Main(px, w, h, used); (other, bright) = Pattern(px, w, h, c, used); if (Colorful(px, w, h, c, used) > 0.06) same = 0; thumb = Textures.ThumbPublic(tex, 96); } catch (Exception ex) { Program.Log($"Textur {a.Tex}: {ex.Message}"); }
            bool covered = takes && tex != null && tex.Width > 8 && (Lum(c.X, c.Y, c.Z) < 0.3f || Math.Max(c.X, Math.Max(c.Y, c.Z)) - Math.Min(c.X, Math.Min(c.Y, c.Z)) > 0.3f);
            var kind = takes ? covered && bright < 0.25 ? "covered" : covered || other > 0.08 ? "print" : "paint" : Model3D.PaintShaders.Contains(a.Shader.Name.Hash) ? "fixed" : "none";
            if (kind is "paint" or "print") painted += share;
            if (Fixed(a.Shader) is { } f) c = new Vector3(c.X * f[0], c.Y * f[1], c.Z * f[2]);
            rows.Add((a, kind, share, thumb, neutral && Fixed(a.Shader) == null ? null : Hex(c), tex != null && tex.Width > 8 || Fixed(a.Shader) != null, same));
        }
        // Vorschlag: große Flächen ohne Farbe – aber nur, wenn das Auto nicht ohnehin schon überwiegend lackierbar ist
        bool few = painted < 0.45;
        bool Suggest((Area a, string kind, double share, string thumb, string color, bool design, double same) r) => r.kind is not ("paint" or "print") && r.share >= (r.kind == "none" ? 0.08 : 0.05) && (r.kind == "covered" || (few || r.kind == "fixed") && !Trim.IsMatch(r.a.Tex ?? ""));
        var pick = rows.Where(Suggest).ToList();
        var state = Livery.State(sessionDir, model, yft);
        return new
        {
            state = pick.Count == 0 && painted >= 0.2 ? "ok" : painted >= 0.1 ? "part" : "none",
            painted = Math.Round(painted, 3),
            livery = state,
            canKeep = state != "tuning",
            detail = pick.Count > 0 && pick.MaxBy(r => r.share) is { same: > 0.55, design: true },
            areas = rows.Select(r => new { key = r.a.Key, r.kind, share = Math.Round(r.share, 3), where = Where(r.a.Seen), tex = r.a.Tex, shader = ShaderUpgrade.NameOf(r.a.Shader.Name.Hash), layer = Layer(r.a.Shader), r.thumb, r.color, r.design, suggest = Suggest(r) }).ToList(),
        };
    }

    // ------------------------------------------------------------------ Umstellen

    public class Choice { public string Key { get; set; } public int Layer { get; set; } }

    /// <summary>
    /// Gewählte Flächen auf GTA-Lack umstellen (alle Detailstufen, auf Wunsch auch Tuningteile).
    /// detail: Fugen und Schatten der alten Textur bleiben als Graustufen im Lack · keep: bisheriges Aussehen wird Folie 1, dazu eine leere Folie.
    /// </summary>
    public static object Apply(string sessionDir, string vanillaCache, string model, List<string> ytds, List<Choice> choices, bool detail, bool keep, List<string> parts, int size, string backupDir)
    {
        model = model.ToLowerInvariant();
        if (choices == null || choices.Count == 0) throw new UserError("Bitte zuerst mindestens eine Fläche auswählen.");
        var (main, hi) = Logos.Files(sessionDir, model);
        var ytd = ytds.FirstOrDefault(File.Exists);
        var want = choices.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First().Layer == 2 ? 2 : 1);
        var warnings = new List<string>();
        var find = new Finder(sessionDir, new[] { hi, main }.Concat(ytds));
        var yft = Logos.Load(sessionDir, main);
        var state = Livery.State(sessionDir, model, yft);
        if (state == "tuning") keep = false;
        if ((keep || detail) && ytd == null) throw new UserError("Das Fahrzeug hat keine Texturdatei (.ytd).");
        var geos = Logos.Geos(hi != null ? Logos.Load(sessionDir, hi) : yft).Concat(hi != null ? Logos.Geos(yft) : new()).Where(g => g.Tag == "main" && g.High && want.ContainsKey(KeyOf(g.Shader))).ToList();
        if (geos.Count == 0) throw new UserError("Die gewählten Flächen gibt es im Modell nicht mehr. Bitte die Seite neu öffnen.");

        // Neue Texturen: Graustufen-Fassung für die feinen Details
        var detailOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var fresh = new List<Texture>();
        if (detail)
            foreach (var g in geos.Where(g => !Livery.IsNeutral(g.Tex)).GroupBy(g => g.Tex, StringComparer.OrdinalIgnoreCase))
            {
                if (find[g.Key] is not { } t || t.Width <= 8) continue;
                Program.Progress($"{g.Key} wird aufgehellt …", 15);
                if (Shading(t, g.ToList(), Fresh(find, g.Key + "_lack")) is { } s) { fresh.Add(s); detailOf[g.Key] = s.Name; }
                else warnings.Add($"„{g.Key}“ ist zu dunkel, um Details daraus zu übernehmen. Diese Fläche bekommt glatten Lack.");
            }

        // Bisheriges Aussehen je Fläche (kommt auf Folie 1)
        var look = new Dictionary<string, (string name, bool ownUv)>(); var given = new Dictionary<string, (byte[] px, int w, int h)>(StringComparer.OrdinalIgnoreCase); bool plain = false;
        if (keep)
            foreach (var g in geos.GroupBy(g => KeyOf(g.Shader)))
            {
                if (Slot(g.First()) != null) continue; // liegt schon unter einer Folie (siehe Lift)
                var s = g.First().Shader; var name = $"~bisher{look.Count + 1}"; var print = Tex(s, Livery.LiverySampler);
                look[g.Key] = (name, !Livery.IsNeutral(print) && find[print] != null);
                given[name] = Look(find[Livery.IsNeutral(g.First().Tex) ? null : g.First().Tex], Layer(s) is 1 or 2, Fixed(s), Livery.IsNeutral(print) ? null : find[print], out bool flat);
                plain |= flat;
                if (!Livery.IsNeutral(g.First().Tex) && find[g.First().Tex] == null) warnings.Add($"Die Textur „{g.First().Tex}“ liegt nicht in den geöffneten Dateien. Diese Stelle ist auf Folie 1 einfarbig.");
            }

        var files = new List<(string file, bool body)> { (main, true) }; if (hi != null) files.Add((hi, true));
        foreach (var f in parts ?? new()) foreach (var x in new[] { f, Regex.Replace(f, @"\.yft$", "_hi.yft", RegexOptions.IgnoreCase) }.Where(File.Exists)) files.Add((x, false));
        var outp = new List<(string file, byte[] data)>(); int done = 0, partCount = 0;
        foreach (var (f, body) in files)
        {
            Program.Progress($"{Path.GetFileName(f)} wird umgestellt …", 20 + 45 * done++ / files.Count);
            if (!body)
                try { if (!Logos.Geos(Logos.Load(sessionDir, f)).Any(g => want.ContainsKey(KeyOf(g.Shader)))) continue; }
                catch (UserError) { continue; } // verschlüsselt
            var data = Convert(f, want, detailOf, body ? look : null);
            if (data == null) continue;
            outp.Add((f, data)); if (!body && !f.EndsWith("_hi.yft", StringComparison.OrdinalIgnoreCase)) partCount++;
        }
        foreach (var (f, data) in outp)
        {
            var test = new YftFile(); test.Load(data);
            var left = Logos.Geos(test).Where(g => g.Tag == "main").Select(g => KeyOf(g.Shader)).FirstOrDefault(want.ContainsKey);
            if (test.Fragment?.Drawable == null || left != null) throw new UserError($"{Path.GetFileName(f)} ließ sich nicht umstellen.");
        }
        foreach (var (f, data) in outp) { Session.Backup(f, backupDir); File.WriteAllBytes(f, data); }
        if (fresh.Count > 0) { var c = Textures.Open(ytd); var list = Textures.TexList(c); list.AddRange(fresh); Textures.Write(c, list, backupDir); }

        string design = null, blank = null; int lifted = 0;
        if (keep)
        {
            Program.Progress("Bisheriges Aussehen wird zur Folie …", 65);
            // Folien, die schon über der Fläche liegen, bekommen das Muster direkt untergelegt
            lifted = Lift(geos, find, ytds, backupDir);
            var signs = state == "sign" ? Livery.Signs(yft, ytds) : null;
            if (look.Count > 0)
            {
                // Es gibt schon Folien, aber nur auf einem kleinen Teil des Autos (z. B. Dachnummern): alles in eine gemeinsame Aufteilung bringen
                if (signs?.Count(s => s != null) > 2) size = Math.Min(size, 1024); // viele Folien: sonst wird die Texturdatei zu groß für FiveM
                dynamic r = Livery.MakeSlot(sessionDir, vanillaCache, model, ytds, given.Count > 1 || plain || signs != null ? "neu" : "auto", size, backupDir, given, signs);
                design = r.name; warnings.AddRange((List<string>)r.warnings); if (signs != null) lifted = Math.Max(lifted, signs.Count(s => s != null));
            }
            blank = ((dynamic)Livery.Blank(sessionDir, main, ytds, backupDir)).name;
        }
        return new { files = outp.Select(o => o.file).Append(ytd).Where(f => f != null).ToList(), parts = partCount, design, blank, lifted, warnings };
    }

    /// <summary>Liegt über dieser Fläche schon eine auswählbare Folie?</summary>
    static string Slot(Logos.Geo g) => Livery.SignBase(Tex(g.Shader, Livery.LiverySampler));

    static string Fresh(Finder find, string name)
    {
        var n = name; for (int i = 2; find[n] != null; i++) n = name + i;
        return n;
    }

    /// <summary>Ein Modell umstellen. Räder und andere lose Teile mit demselben Material behalten eine Kopie des alten.</summary>
    static byte[] Convert(string file, Dictionary<string, int> want, Dictionary<string, string> detailOf, Dictionary<string, (string name, bool ownUv)> look)
    {
        look ??= new();
        var doc = ShaderUpgrade.LoadDoc(file, Path.Combine(Textures.TempDir(), "m"));
        try
        {
            var w = new Livery.Work { Doc = doc, Drawable = doc.X.Root.Element("Drawable") };
            w.Shaders = w.Drawable?.Element("ShaderGroup")?.Element("Shaders")?.Elements("Item").ToList();
            if (w.Shaders == null) return null;
            foreach (var (g, _) in Livery.GeosOf(w.Drawable)) w.Geos.Add((g, Livery.Int(g, "ShaderIndex"), Matrix.Identity));
            var used = w.Geos.Select(g => g.shader).ToHashSet();
            var keys = w.Shaders.Select(KeyOf).ToList();
            var targets = Enumerable.Range(0, keys.Count).Where(i => used.Contains(i) && want.ContainsKey(keys[i])).ToHashSet();
            if (targets.Count == 0) return null;
            Livery.Detach(w, targets);
            foreach (var i in targets)
            {
                var sh = w.Shaders[i]; var key = keys[i]; var tex = Param(sh, Diffuse)?.Element("Name")?.Value;
                var name = ShaderUpgrade.NameOf(ShaderUpgrade.NameHash(sh.Element("Name")?.Value)) ?? "";
                bool wasPaint = Model3D.PaintShaders.Contains(ShaderUpgrade.NameHash(sh.Element("Name")?.Value));
                var film = look.GetValueOrDefault(key);
                var to = film.name != null ? wasPaint ? Livery.WithLivery(name) : "vehicle_paint3" : wasPaint ? name : "vehicle_paint1";
                var t = ShaderUpgrade.Templates().First(x => x.Name == to);
                if (to != name)
                {
                    ShaderUpgrade.Rebuild(sh, t);
                    // Glanz-Werte fremder Materialien passen nicht zum Lack – Standardwerte von GTA nehmen
                    if (!wasPaint) foreach (var p in t.Params.Where(p => p.T == 1 && p.V != null)) SetVec(Param(sh, p.H), p.V);
                }
                SetVec(Param(sh, Mat), new float[] { 2, want[key], want[key], 0 });
                bool kept = tex != null && detailOf.TryGetValue(tex, out _);
                SetTex(Param(sh, Diffuse), kept ? detailOf[tex] : White);
                if (!wasPaint) { SetTex(Param(sh, Spec), "vehicle_generic_alloy_silver_spec"); }
                if (Param(sh, Dirt) is { } dirt && string.IsNullOrEmpty(dirt.Element("Name")?.Value)) SetTex(dirt, "vehicle_genericmud_car");
                if (film.name != null) SetTex(Param(sh, Livery.LiverySampler), film.name);
                foreach (var (g, _, _) in w.Geos.Where(g => g.shader == i))
                {
                    ShaderUpgrade.FixVertices(g, t);
                    if (film.name != null && !film.ownUv) CopyUv(g);
                }
            }
            return ShaderUpgrade.SaveDoc(doc);
        }
        finally { Textures.TryDelete(Path.GetDirectoryName(doc.Dir)); }
    }

    /// <summary>
    /// Bildpunkt einer Lacktextur (wird mit der Farbe malgenommen) als Folien-Bildpunkt (liegt über der Farbe):
    /// Schwarz wird deckend, Weiß durchsichtig – so bleibt die Wagenfarbe darunter wählbar.
    /// </summary>
    static void Film(byte[] px, int i)
    {
        int min = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2])), a = 255 - min;
        for (int k = 0; k < 3; k++) px[i + k] = a == 0 ? (byte)255 : (byte)Math.Clamp((px[i + k] - min) * 255 / a, 0, 255);
        px[i + 3] = (byte)a;
    }

    /// <summary>Festes Muster der Lacktextur auf alle vorhandenen Folien übertragen (unter das Folienbild). Leere Folien bleiben leer.</summary>
    static int Lift(List<Logos.Geo> geos, Finder find, List<string> ytds, string backupDir)
    {
        var use = geos.Where(g => Layer(g.Shader) is 1 or 2 && !Livery.IsNeutral(g.Tex) && find[g.Tex] is { Width: > 8 } && Slot(g) != null).ToList();
        int count = 0;
        foreach (var group in use.GroupBy(Slot, StringComparer.OrdinalIgnoreCase))
        {
            var srcs = group.Select(g => g.Tex).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(t => t, t => { var p = Textures.PixelsMax(find[t], 2048); for (int i = 0; i < p.w * p.h * 4; i += 4) Film(p.px, i); return p; }, StringComparer.OrdinalIgnoreCase);
            var canvases = new Dictionary<int, byte[]>();
            byte[] Canvas(int size)
            {
                if (canvases.TryGetValue(size, out var c)) return c;
                canvases[size] = c = new byte[size * size * 4]; var set = new bool[size * size];
                foreach (var g in group)
                {
                    var (px, w, h) = srcs[g.Tex]; var vd = g.G.VertexData; var idx = g.G.IndexBuffer.Indices;
                    for (int t = 0; t + 2 < idx.Length; t += 3)
                    {
                        if (idx[t] >= vd.VertexCount || idx[t + 1] >= vd.VertexCount || idx[t + 2] >= vd.VertexCount) continue;
                        Vector2 To(int k) => Livery.ReadUvPublic(vd, idx[t + k], 7) * size; Vector2 From(int k) => Livery.ReadUvPublic(vd, idx[t + k], 6);
                        Vector2 a = To(0), b = To(1), d = To(2), ua = From(0), ub = From(1), uc = From(2);
                        var o = new Vector2(MathF.Floor(Math.Min(a.X, Math.Min(b.X, d.X)) / size) * size, MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, d.Y)) / size) * size);
                        Livery.Raster(a - o, b - o, d - o, size * 2, size * 2, (x, y, wa, wb, wc) =>
                        {
                            int j = y % size * size + x % size; bool inside = wa >= 0 && wb >= 0 && wc >= 0;
                            if (!inside && set[j]) return;
                            set[j] |= inside;
                            Sample(px, w, h, ua * wa + ub * wb + uc * wc, c, j * 4);
                        }, 1.5f);
                    }
                }
                return c;
            }
            foreach (var y in ytds.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Textures.Container c; try { c = Textures.Open(y); } catch { continue; }
                var list = Textures.TexList(c); bool dirty = false;
                var signs = list.Where(t => string.Equals(Livery.SignBase(t.Name), group.Key, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var old in signs)
                {
                    if (Livery.IsEmpty(old) == true) continue;
                    var (lp, lw, lh) = Textures.PixelsMax(old, 4096);
                    int size = Math.Max(Math.Max(lw, lh), Math.Min(srcs.Values.Max(s => Math.Max(s.w, s.h)), signs.Count > 8 ? 1024 : 2048));
                    var res = (byte[])Canvas(size).Clone(); var one = new byte[4];
                    for (int py = 0; py < size; py++)
                        for (int qx = 0; qx < size; qx++)
                        {
                            int i = (py * size + qx) * 4;
                            Sample(lp, lw, lh, new Vector2((qx + 0.5f) / size, (py + 0.5f) / size), one, 0);
                            float al = one[3] / 255f, ab = res[i + 3] / 255f * (1 - al), sum = al + ab;
                            if (sum <= 0) { res[i] = res[i + 1] = res[i + 2] = 255; res[i + 3] = 0; continue; }
                            for (int k = 0; k < 3; k++) res[i + k] = (byte)Math.Clamp((one[k] * al + res[i + k] * ab) / sum + 0.5f, 0, 255);
                            res[i + 3] = (byte)Math.Clamp(sum * 255 + 0.5f, 0, 255);
                        }
                    var neu = Livery.FromPixels(res, size, size, old.Name);
                    list[list.IndexOf(old)] = neu; Textures.RelinkShaders(c, old, neu); dirty = true; count++;
                }
                if (dirty) Textures.Write(c, list, backupDir);
            }
        }
        return count;
    }

    /// <summary>Weich abgetasteter Bildpunkt (mit Transparenz gewichtet, damit keine dunklen Säume entstehen).</summary>
    static void Sample(byte[] px, int w, int h, Vector2 uv, byte[] dst, int di)
    {
        float sx = (uv.X - MathF.Floor(uv.X)) * w - 0.5f, sy = (uv.Y - MathF.Floor(uv.Y)) * h - 0.5f;
        int x0 = (int)MathF.Floor(sx), y0 = (int)MathF.Floor(sy); float fx = sx - x0, fy = sy - y0, r = 0, g = 0, b = 0, a = 0;
        for (int k = 0; k < 4; k++)
        {
            int i = (((y0 + (k >> 1)) % h + h) % h * w + ((x0 + (k & 1)) % w + w) % w) * 4;
            float q = ((k & 1) == 1 ? fx : 1 - fx) * ((k >> 1) == 1 ? fy : 1 - fy), qa = q * px[i + 3];
            b += px[i] * qa; g += px[i + 1] * qa; r += px[i + 2] * qa; a += qa;
        }
        if (a < 0.5f) { dst[di] = dst[di + 1] = dst[di + 2] = 255; dst[di + 3] = 0; return; }
        dst[di] = (byte)Math.Min(255, b / a + 0.5f); dst[di + 1] = (byte)Math.Min(255, g / a + 0.5f); dst[di + 2] = (byte)Math.Min(255, r / a + 0.5f); dst[di + 3] = (byte)Math.Min(255, a + 0.5f);
    }

    static void SetVec(XElement p, float[] v)
    {
        if (p == null) return;
        var n = new[] { "x", "y", "z", "w" };
        for (int i = 0; i < 4; i++) p.SetAttributeValue(n[i], v[i].ToString("0.#######", Inv));
    }

    static void SetTex(XElement p, string name)
    {
        if (p == null) return;
        p.RemoveNodes();
        p.Add(new XElement("Name", name), new XElement("Unk32", new XAttribute("value", 128)));
    }

    /// <summary>Die Folie liegt auf dem zweiten UV-Kanal – für „Aussehen wie bisher“ bekommt er dieselbe Aufteilung wie die alte Farbtextur.</summary>
    static void CopyUv(XElement geo)
    {
        var vb = geo.Element("VertexBuffer"); var names = VehicleEdit.LayoutNames(vb);
        int a = names.IndexOf("TexCoord0"), b = names.IndexOf("TexCoord1");
        if (a < 0 || b < 0) return;
        var verts = VehicleEdit.ReadVerts(vb);
        foreach (var v in verts) v[b] = (string[])v[a].Clone();
        if (vb.Element("Data") != null) vb.Element("Data2")?.Remove();
        VehicleEdit.WriteVerts(vb, verts);
    }

    /// <summary>Aussehen einer Fläche als deckendes Bild: Textur × feste Farbe. Hat sie schon einen festen Aufdruck, liegt der über der Grundfarbe.</summary>
    static (byte[] px, int w, int h) Look(Texture tex, bool takes, float[] color, Texture print, out bool flat)
    {
        flat = false;
        byte[] px; int w, h;
        if (tex != null && tex.Width > 8 && print == null) (px, w, h) = Textures.PixelsMax(tex, 4096);
        else
        {
            var c = Vector3.One;
            if (tex != null) { var (p, pw, ph) = Textures.PixelsMax(tex, 64); (c, _) = Main(p, pw, ph, null); }
            if (color != null) c = new Vector3(c.X * color[0], c.Y * color[1], c.Z * color[2]);
            color = null; flat = print == null;
            if (print != null) (px, w, h) = Textures.PixelsMax(print, 4096); else { w = h = 16; px = new byte[w * h * 4]; }
            for (int i = 0; i < w * h * 4; i += 4)
            {
                float a = px[i + 3] / 255f;
                px[i] = (byte)(px[i] * a + c.Z * 255 * (1 - a)); px[i + 1] = (byte)(px[i + 1] * a + c.Y * 255 * (1 - a)); px[i + 2] = (byte)(px[i + 2] * a + c.X * 255 * (1 - a));
            }
        }
        if (tex != null && takes && print == null) { for (int i = 0; i < w * h * 4; i += 4) Film(px, i); return (px, w, h); }
        var f = color ?? new[] { 1f, 1f, 1f };
        for (int i = 0; i < w * h * 4; i += 4) { px[i] = (byte)(px[i] * f[2]); px[i + 1] = (byte)(px[i + 1] * f[1]); px[i + 2] = (byte)(px[i + 2] * f[0]); px[i + 3] = 255; }
        return (px, w, h);
    }

    /// <summary>
    /// Farbtextur → Graustufen, in denen die Grundfarbe weiß ist: Der Lack bestimmt die Farbe, Fugen und Schatten bleiben sichtbar.
    /// Null, wenn die Grundfarbe zu dunkel ist.
    /// </summary>
    static Texture Shading(Texture old, List<Logos.Geo> geos, string name)
    {
        var (px, w, h) = Textures.PixelsMax(old, 4096);
        var (main, _) = Main(px, w, h, Used(geos, w, h));
        float bas = Lum(main.X, main.Y, main.Z);
        if (bas < 0.15f) return null;
        for (int i = 0; i < w * h * 4; i += 4)
        {
            byte v = (byte)Math.Clamp(Lum(px[i + 2], px[i + 1], px[i]) / bas, 0, 255);
            px[i] = px[i + 1] = px[i + 2] = v; px[i + 3] = 255;
        }
        return Livery.FromPixels(px, w, h, name, TextureFormat.D3DFMT_DXT1);
    }

    /// <summary>Welche Bildpunkte der Farbtextur sind auf der Karosserie wirklich zu sehen?</summary>
    static bool[] Used(List<Logos.Geo> geos, int w, int h)
    {
        var used = new bool[w * h];
        foreach (var g in geos)
        {
            var vd = g.G.VertexData; var idx = g.G.IndexBuffer.Indices;
            Vector2 U(int i) { var u = Livery.ReadUvPublic(vd, i, 6); return new(u.X * w, u.Y * h); }
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                if (idx[t] >= vd.VertexCount || idx[t + 1] >= vd.VertexCount || idx[t + 2] >= vd.VertexCount) continue;
                Vector2 a = U(idx[t]), b = U(idx[t + 1]), c = U(idx[t + 2]);
                var o = new Vector2(MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) / w) * w, MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) / h) * h);
                Livery.Raster(a - o, b - o, c - o, w * 2, h * 2, (x, y, _, _, _) => used[y % h * w + x % w] = true, 0);
            }
        }
        return used;
    }

    // ------------------------------------------------------------------ Testhilfe (Entwicklung)

    /// <summary>Aus einem GTA-Auto eins ohne Lack machen, wie es bei Addons vorkommt: fest = feste Farbe · mesh = Design in der Farbtextur.</summary>
    public static object Unpaint(string file, string mode, string tex)
    {
        var doc = ShaderUpgrade.LoadDoc(file, Path.Combine(Textures.TempDir(), "m")); int n = 0;
        try
        {
            var d = doc.X.Root.Element("Drawable"); var list = d.Element("ShaderGroup").Element("Shaders").Elements("Item").ToList();
            for (int i = 0; i < list.Count; i++)
            {
                if (!Model3D.PaintShaders.Contains(ShaderUpgrade.NameHash(list[i].Element("Name")?.Value))) continue;
                n++;
                if (mode == "fest") { SetVec(Param(list[i], Mat), new[] { 0.7f, 0.04f, 0.04f, 0 }); continue; }
                var t = ShaderUpgrade.Templates().First(x => x.Name == "vehicle_mesh");
                ShaderUpgrade.Rebuild(list[i], t); SetVec(Param(list[i], Mat), new float[] { 2, 5, 5, 0 }); SetTex(Param(list[i], Diffuse), tex);
                foreach (var (g, _) in Livery.GeosOf(d).Where(x => Livery.Int(x.geo, "ShaderIndex") == i))
                {
                    ShaderUpgrade.FixVertices(g, t);
                    var vb = g.Element("VertexBuffer"); var names = VehicleEdit.LayoutNames(vb); int a = names.IndexOf("TexCoord0"), b = names.IndexOf("TexCoord1");
                    if (a < 0 || b < 0) continue;
                    var v = VehicleEdit.ReadVerts(vb); foreach (var r in v) r[a] = (string[])r[b].Clone();
                    if (vb.Element("Data") != null) vb.Element("Data2")?.Remove();
                    VehicleEdit.WriteVerts(vb, v);
                }
            }
            File.WriteAllBytes(file, ShaderUpgrade.SaveDoc(doc));
            return new { n };
        }
        finally { Textures.TryDelete(Path.GetDirectoryName(doc.Dir)); }
    }
}
