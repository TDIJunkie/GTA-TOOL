using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Folien-Platz für Fahrzeuge, die noch keinen haben.
/// GTA kennt zwei Arten von Folien (an allen 935 Original-Fahrzeugen geprüft):
///  – „Schild“-Folien: Texturen &lt;name&gt;_sign_1, _sign_2 … in der .ytd, im Lack-Shader als DiffuseSampler2, dazu FLAG_HAS_LIVERY in der vehicles.meta
///  – Tuning-Folien: je Folie ein winziges Hilfsmodell mit eingebetteter Textur, in der carcols.meta als VMT_LIVERY_MOD
/// Hier entstehen: der Platz für Schild-Folien (Shader vehicle_paint1 → vehicle_paint3, auf Wunsch mit neuer, gut bemalbarer
/// Aufteilung: links, rechts, oben, vorne, hinten) und neue Tuning-Folien.
/// </summary>
public static partial class Livery
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const int MaxSigns = 30;   // so viele Folien-Einträge hat ein GTA-Fahrzeug
    static readonly Regex Sign = new(@"^(.*_sign)_(\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex Loose = new(@"^(.*(?:liver|skin|wrap|sign|folie|lvry).*)_(\d{1,2})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly HashSet<string> Neutral = new(StringComparer.OrdinalIgnoreCase) { "blank", "nodirt", "vehicle_generic_smallspecmap", "none", "null", "givemechecker" };

    internal static bool IsNeutral(string tex) => string.IsNullOrEmpty(tex) || Neutral.Contains(tex);

    /// <summary>Lack-Shader → gleicher Lack mit Folien-Textur.</summary>
    internal static string WithLivery(string shader) => shader switch
    {
        "vehicle_paint1" or "vehicle_paint2" or "vehicle_paint3_lvr" or "vehicle_paint6" or "vehicle_paint7" => "vehicle_paint3",
        "vehicle_paint1_enveff" or "vehicle_paint2_enveff" or "vehicle_paint6_enveff" or "vehicle_paint7_enveff" => "vehicle_paint3_enveff",
        _ => shader,
    };

    /// <summary>„auto_sign_3“ → „auto_sign“ (sonst null).</summary>
    internal static string SignBase(string tex) => IsSlotName(tex) && Numbered.Match(tex) is { Success: true } m ? m.Groups[1].Value : null;

    internal static bool IsSlotName(string tex) => tex != null && (Sign.IsMatch(tex) || Loose.IsMatch(tex));

    class Paint { public int Index; public string Shader, Tex; public bool Has; public double Area; }

    /// <summary>Lack-Materialien des Fahrzeugs mit Folien-Textur (falls vorhanden) und sichtbarer Fläche.</summary>
    static List<Paint> Paints(DrawableBase d)
    {
        var res = new List<Paint>();
        var shaders = d?.ShaderGroup?.Shaders?.data_items ?? Array.Empty<ShaderFX>();
        for (int i = 0; i < shaders.Length; i++)
        {
            var s = shaders[i];
            if (s == null || !Model3D.PaintShaders.Contains(s.Name.Hash)) continue;
            var p = new Paint { Index = i, Shader = ShaderUpgrade.NameOf(s.Name.Hash) ?? "" };
            var ps = s.ParametersList?.Parameters; var hs = s.ParametersList?.Hashes;
            for (int k = 0; ps != null && hs != null && k < ps.Length && k < hs.Length; k++)
                if ((uint)hs[k] == LiverySampler) { p.Has = true; p.Tex = (ps[k].Data as TextureBase)?.Name; }
            res.Add(p);
        }
        foreach (var g in Geoms(d))
            if (res.FirstOrDefault(p => p.Index == g.ShaderID) is { } p) foreach (var (a, b, c) in Tris(g)) p.Area += Vector3.Cross(b.pos - a.pos, c.pos - a.pos).Length() / 2;
        return res;
    }

    static IEnumerable<DrawableGeometry> Geoms(DrawableBase d) =>
        (d?.DrawableModels?.High ?? Array.Empty<DrawableModel>()).SelectMany(m => m?.Geometries ?? Array.Empty<DrawableGeometry>()).Where(g => g != null);

    static IEnumerable<((Vector3 pos, Vector2 uv) a, (Vector3 pos, Vector2 uv) b, (Vector3 pos, Vector2 uv) c)> Tris(DrawableGeometry g)
    {
        var vd = g.VertexData; var idx = g.IndexBuffer?.Indices;
        if (vd?.Info == null || idx == null) yield break;
        bool uv1 = (vd.Info.Flags & (1u << 7)) != 0;
        (Vector3, Vector2) V(int i) { var p = Model3D.Read(vd, i, 0); return (new Vector3(p.X, p.Y, p.Z), uv1 ? ReadUv(vd, i, 7) : Vector2.Zero); }
        for (int t = 0; t + 2 < idx.Length; t += 3)
            if (idx[t] < vd.VertexCount && idx[t + 1] < vd.VertexCount && idx[t + 2] < vd.VertexCount) yield return (V(idx[t]), V(idx[t + 1]), V(idx[t + 2]));
    }

    /// <summary>
    /// Taugt die vorhandene Aufteilung (zweiter UV-Kanal) zum Bemalen? Gut = liegt im Bild und verschiedene Stellen des Autos teilen sich kaum einen Bildbereich.
    /// </summary>
    static (double overlap, double outside, double cover) UvQuality(DrawableBase d, ICollection<int> shaders)
    {
        const int n = 384;
        var owner = new Vector3[n * n]; var set = new byte[n * n];
        long hit = 0, twice = 0, all = 0, outside = 0;
        foreach (var g in Geoms(d))
        {
            if (!shaders.Contains(g.ShaderID)) continue;
            foreach (var (a, b, c) in Tris(g))
            {
                var mid = (a.pos + b.pos + c.pos) / 3;
                float x0 = Math.Min(a.uv.X, Math.Min(b.uv.X, c.uv.X)), x1 = Math.Max(a.uv.X, Math.Max(b.uv.X, c.uv.X)), y0 = Math.Min(a.uv.Y, Math.Min(b.uv.Y, c.uv.Y)), y1 = Math.Max(a.uv.Y, Math.Max(b.uv.Y, c.uv.Y));
                all++;
                if (x0 < -0.02f || y0 < -0.02f || x1 > 1.02f || y1 > 1.02f) { outside++; continue; }
                Raster(a.uv * n, b.uv * n, c.uv * n, n, (x, y, _, _, _) =>
                {
                    int i = y * n + x;
                    if (set[i] == 0) { set[i] = 1; owner[i] = mid; hit++; }
                    else if (set[i] == 1 && Vector3.Distance(owner[i], mid) > 0.35f) { set[i] = 2; twice++; }
                });
            }
        }
        return (hit == 0 ? 1 : (double)twice / hit, all == 0 ? 1 : (double)outside / all, (double)hit / (n * n));
    }

    /// <summary>Alle Pixel eines Dreiecks (Pixelmitte) mit baryzentrischen Anteilen.</summary>
    static void Raster(Vector2 a, Vector2 b, Vector2 c, int n, Action<int, int, float, float, float> put, float grow = 0) => Raster(a, b, c, n, n, put, grow);
    internal static void Raster(Vector2 a, Vector2 b, Vector2 c, int w, int h, Action<int, int, float, float, float> put, float grow)
    {
        float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
        if (MathF.Abs(area) < 1e-9f) return;
        int x0 = (int)Math.Max(0, MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) - grow)), x1 = (int)Math.Min(w - 1, MathF.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)) + grow));
        int y0 = (int)Math.Max(0, MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - grow)), y1 = (int)Math.Min(h - 1, MathF.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) + grow));
        // Rand: um „grow“ Pixel nach außen (gegen Säume an den Kanten)
        float ea = grow * (Vector2.Distance(b, c)) / MathF.Abs(area), eb = grow * (Vector2.Distance(c, a)) / MathF.Abs(area), ec = grow * (Vector2.Distance(a, b)) / MathF.Abs(area);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area, wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area, wc = 1 - wa - wb;
                if (wa < -ea || wb < -eb || wc < -ec) continue;
                put(x, y, wa, wb, wc);
            }
    }

    // ------------------------------------------------------------------ Zustand

    static string FileOf(string sessionDir, string model, bool hi)
    {
        var f = Path.Combine(sessionDir, "stream", model + (hi ? "_hi" : "") + ".yft");
        return File.Exists(f) ? f : null;
    }

    internal static List<(string file, XDocument doc)> Docs(string sessionDir, string root)
    {
        var res = new List<(string, XDocument)>();
        var d = Path.Combine(sessionDir, "data");
        if (!Directory.Exists(d)) return res;
        foreach (var f in Directory.GetFiles(d, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f))
            try { var x = MetaData.LoadXml(f); if (x.Root?.Name.LocalName == root) res.Add((f, x)); } catch { /* meldet die Analyse */ }
        return res;
    }

    internal static XElement VehicleItem(List<(string file, XDocument doc)> docs, string list, string model, out string file, out XDocument doc)
    {
        foreach (var (f, d) in docs)
            foreach (var it in d.Root.Element(list)?.Elements("Item") ?? Enumerable.Empty<XElement>())
                if (string.Equals(VehicleConvert.GetVal(it, "modelName"), model, StringComparison.OrdinalIgnoreCase)) { file = f; doc = d; return it; }
        file = null; doc = null; return null;
    }

    static List<string> FlagList(XElement veh) => (VehicleConvert.GetVal(veh, "flags") ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>Tuning-Folien (VMT_LIVERY_MOD) des Fahrzeugs in der Sitzung: Eintrag in der carcols.meta + Hilfsmodell.</summary>
    static List<(string file, XDocument doc, XElement item, string name, string yft)> TuningLiveries(string sessionDir, string model)
    {
        var res = new List<(string, XDocument, XElement, string, string)>();
        var vari = VehicleItem(Docs(sessionDir, "CVehicleModelInfoVariation"), "variationData", model, out _, out _);
        var kits = vari?.Element("kits")?.Elements("Item").Select(k => k.Value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (kits == null || kits.Count == 0) return res;
        foreach (var (f, d) in Docs(sessionDir, "CVehicleModelInfoVarGlobal"))
            foreach (var kit in (d.Root.Element("Kits")?.Elements("Item") ?? Enumerable.Empty<XElement>()).Where(k => kits.Contains(VehicleConvert.GetVal(k, "kitName") ?? "")))
                foreach (var it in (kit.Element("visibleMods")?.Elements("Item") ?? Enumerable.Empty<XElement>()).Where(i => VehicleConvert.GetVal(i, "type") == "VMT_LIVERY_MOD"))
                {
                    var n = VehicleConvert.GetVal(it, "modelName")?.ToLowerInvariant();
                    var y = n == null ? null : Path.Combine(sessionDir, "stream", n + ".yft");
                    if (y != null && File.Exists(y)) res.Add((f, d, it, n, y));
                }
        return res;
    }

    /// <summary>
    /// Welche Folien kann dieses Fahrzeug bekommen?
    /// sign = Schild-Folien vorhanden · tuning = Folien als Tuningteil · fixed = fester Aufdruck, nicht wählbar · none = kein Platz · nopaint = kein Lack
    /// </summary>
    static (string state, List<Paint> paints, string fixedTex) StateOf(YftFile yft, bool tuning)
    {
        var paints = Paints(yft.Fragment?.Drawable);
        var used = paints.Where(p => p.Area > 1e-4).ToList();
        if (paints.Any(p => p.Has && IsSlotName(p.Tex))) return ("sign", paints, null);
        var print = used.Where(p => p.Has && !string.IsNullOrEmpty(p.Tex) && !Neutral.Contains(p.Tex)).OrderByDescending(p => p.Area).FirstOrDefault()?.Tex;
        if (tuning && used.Any(p => p.Has)) return ("tuning", paints, print);
        if (used.Count == 0) return ("nopaint", paints, null);
        return (print != null ? "fixed" : "none", paints, print);
    }

    internal static string State(string sessionDir, string model, YftFile yft) => StateOf(yft, TuningLiveries(sessionDir, model).Count > 0).state;

    // ------------------------------------------------------------------ Ohne Folie fahren

    /// <summary>„Ohne Folie“: eine durchsichtige Folie anlegen – im Spiel sieht man dann nur den Lack. Gibt es schon eine, wird sie gemeldet.</summary>
    public static object Blank(string sessionDir, string yftFile, List<string> ytds, string backupDir)
    {
        var slots = FindSlots(LoadYft(yftFile), out _);
        if (slots.Count == 0) throw new UserError("Dieses Fahrzeug hat keinen Platz für Folien.");
        string name = null, file = null; int number = 0; bool existed = false;
        foreach (var bas in slots.Select(s => s.Base).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Textures.Container into = null; Texture old = null;
            foreach (var y in ytds.Where(File.Exists))
                try
                {
                    var c = Textures.Open(y); var own = Textures.TexList(c).Where(t => Numbered.Match(t.Name ?? "") is { Success: true } m && m.Groups[1].Value.Equals(bas, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (own.Count > 0) into ??= c;
                    old ??= own.FirstOrDefault(t => IsEmpty(t) == true);
                }
                catch { /* verschlüsselt */ }
            if (old != null) { name ??= old.Name; existed = true; continue; }
            into ??= Textures.Open(ytds.FirstOrDefault(File.Exists) ?? throw new UserError("Das Fahrzeug hat keine Texturdatei (.ytd)."));
            var list = Textures.TexList(into);
            int n = NextNumber(list, bas);
            if (n > MaxSigns) throw new UserError($"Mehr als {MaxSigns} Folien kann GTA an einem Fahrzeug nicht auswählen. Lösche zuerst eine.");
            list.Add(FromPixels(Clear(256), 256, 256, $"{bas}_{n}"));
            Textures.Write(into, list, backupDir);
            name = $"{bas}_{n}"; existed = false; file = into.File;
        }
        number = Numbered.Match(name) is { Success: true } q ? int.Parse(q.Groups[2].Value) : 1;
        return new { name, number, existed, files = new[] { file }.Where(f => f != null).ToList() };
    }

    /// <summary>Vorhandene Schild-Folien der Reihe nach: Texturname im Modell → Bild dieser Folie. Null = leere Folie.</summary>
    internal static List<Dictionary<string, (byte[] px, int w, int h)>> Signs(YftFile yft, List<string> ytds)
    {
        var used = Paints(yft.Fragment?.Drawable).Where(p => p.Has && SignBase(p.Tex) != null).Select(p => p.Tex).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var best = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var y in ytds.Where(File.Exists))
            try { foreach (var t in Textures.TexList(Textures.Open(y))) if (t.Name != null && (!best.TryGetValue(t.Name, out var b) || b.Width < t.Width)) best[t.Name] = t; } catch { /* verschlüsselt */ }
        var res = new List<Dictionary<string, (byte[] px, int w, int h)>>();
        for (int n = 1; n <= MaxSigns; n++)
        {
            var own = used.Select(u => (u, t: best.GetValueOrDefault($"{SignBase(u)}_{n}"))).Where(x => x.t != null).ToList();
            if (own.Count == 0) break;
            res.Add(own.All(x => IsEmpty(x.t) == true) ? null : own.ToDictionary(x => x.u, x => Textures.PixelsMax(x.t, 2048), StringComparer.OrdinalIgnoreCase));
        }
        return res;
    }

    /// <summary>Durchsichtiges Bild – Weiß unter der Transparenz, damit nichts dunkel durchscheint.</summary>
    static byte[] Clear(int size)
    {
        var px = new byte[size * size * 4];
        for (int i = 0; i < px.Length; i++) px[i] = (byte)(i % 4 == 3 ? 0 : 255);
        return px;
    }

    static List<XElement> Colors(string sessionDir, string model, out string file, out XDocument doc) =>
        VehicleItem(Docs(sessionDir, "CVehicleModelInfoVariation"), "variationData", model, out file, out doc)?.Element("colors")?.Elements("Item").ToList() ?? new();

    static List<int> Allowed(XElement color) => (color.Element("liveries")?.Elements("Item") ?? Enumerable.Empty<XElement>()).Select((e, i) => (e, i)).Where(x => (string)x.e.Attribute("value") == "true").Select(x => x.i + 1).ToList();

    /// <summary>Mit welcher Folie erscheint das Auto? Nummer = immer diese · 0 = GTA wählt zufällig · -1 = je nach Farbe verschieden · null = keine Fahrzeugdaten.</summary>
    static int? SpawnOf(string sessionDir, string model)
    {
        var sets = Colors(sessionDir, model, out _, out _).Select(Allowed).ToList();
        if (sets.Count == 0) return null;
        if (sets.All(s => s.Count == 0)) return 0;
        return sets.All(s => s.Count == 1 && s[0] == sets[0].FirstOrDefault()) ? sets[0][0] : -1;
    }

    /// <summary>Folie festlegen, mit der das Auto im Spiel erscheint (0 = GTA wählt zufällig). Steht in der carvariations.meta bei jeder Farbe.</summary>
    public static object Spawn(string sessionDir, string vanillaCache, string model, int number, string backupDir)
    {
        model = model.ToLowerInvariant();
        if (number is < 0 or > MaxSigns) throw new UserError("Diese Folie gibt es nicht.");
        GtaVehicles.EnsureMeta(sessionDir, vanillaCache, model);
        var sets = Colors(sessionDir, model, out var file, out var doc);
        if (sets.Count == 0) throw new UserError("Für dieses Fahrzeug gibt es keine Farbdaten (carvariations.meta). Wandle es bitte zuerst in ein Addon um.");
        foreach (var s in sets)
        {
            int n = Math.Max(MaxSigns, s.Element("liveries")?.Elements("Item").Count() ?? 0);
            s.Element("liveries")?.Remove();
            s.Add(new XElement("liveries", Enumerable.Range(1, n).Select(i => new XElement("Item", new XAttribute("value", i == number ? "true" : "false")))));
        }
        Session.Backup(file, backupDir);
        VehicleConvert.SaveXml(doc, file);
        return new { number, files = new[] { file } };
    }

    // ------------------------------------------------------------------ Platz anlegen

    /// <summary>Kennzeichen „hat Folien“ in der vehicles.meta setzen. Ohne das Kennzeichen zeigt GTA keine Auswahl.</summary>
    static bool SetFlag(string sessionDir, string vanillaCache, string model, string backupDir)
    {
        if (!GtaVehicles.EnsureMeta(sessionDir, vanillaCache, model)) return false;
        var it = VehicleItem(Docs(sessionDir, "CVehicleModelInfo__InitDataList"), "InitDatas", model, out var file, out var doc);
        if (it == null) return false;
        var flags = FlagList(it);
        if (flags.Contains("FLAG_HAS_LIVERY")) return true;
        flags.Insert(0, "FLAG_HAS_LIVERY");
        VehicleConvert.SetVal(it, "flags", string.Join(" ", flags));
        Session.Backup(file, backupDir);
        VehicleConvert.SaveXml(doc, file);
        return true;
    }

    /// <summary>Kennzeichen „hat Folien“ nachtragen (Fahrzeug bringt Folien mit, sie sind im Spiel aber nicht wählbar).</summary>
    public static object EnableFlag(string sessionDir, string vanillaCache, string model, string backupDir)
    {
        if (!SetFlag(sessionDir, vanillaCache, model.ToLowerInvariant(), backupDir)) throw new UserError("Für dieses Fahrzeug gibt es keine Fahrzeugdaten (vehicles.meta). Wandle es bitte zuerst in ein Addon um.");
        return new { ok = true };
    }

    /// <summary>Aufteilung der neuen Folie: wo liegt welche Seite des Autos (Anteile 0–1).</summary>
    class Plan
    {
        public Vector3 Min, Max;
        public float Scale, FrontX, RearX, RowTop, RowLeft, RowRight, RowEnds, X0;
        const float Gap = 0.012f;

        public Plan(Vector3 min, Vector3 max)
        {
            Min = min; Max = max;
            var s = max - min;
            // Reihen: vorne + hinten | oben | links | rechts
            Scale = Math.Min((1 - 2 * Gap) / Math.Max(s.Y, 0.01f), Math.Min((1 - 3 * Gap) / Math.Max(2 * s.X, 0.01f), (1 - 5 * Gap) / Math.Max(3 * s.Z + s.X, 0.01f)));
            X0 = Gap; FrontX = Gap; RearX = Gap * 2 + s.X * Scale;
            RowEnds = Gap; RowTop = RowEnds + s.Z * Scale + Gap; RowLeft = RowTop + s.X * Scale + Gap; RowRight = RowLeft + s.Z * Scale + Gap;
        }

        /// <summary>0 links · 1 rechts · 2 oben · 3 vorne · 4 hinten. Alle Ansichten stehen aufrecht und sind lesbar (nicht gespiegelt).</summary>
        public Vector2 Uv(Vector3 p, int side) => side switch
        {
            0 => new(X0 + (Max.Y - p.Y) * Scale, RowLeft + (Max.Z - p.Z) * Scale),
            1 => new(X0 + (p.Y - Min.Y) * Scale, RowRight + (Max.Z - p.Z) * Scale),
            2 => new(X0 + (Max.Y - p.Y) * Scale, RowTop + (Max.X - p.X) * Scale),
            3 => new(FrontX + (Max.X - p.X) * Scale, RowEnds + (Max.Z - p.Z) * Scale),
            _ => new(RearX + (p.X - Min.X) * Scale, RowEnds + (Max.Z - p.Z) * Scale),
        };

        /// <summary>Wie weit außen liegt der Punkt aus Sicht dieser Ansicht?</summary>
        public float Out(Vector3 p, int side) => side switch { 0 => -p.X, 1 => p.X, 2 => p.Z, 3 => p.Y, _ => -p.Y };
    }

    /// <summary>
    /// Jedem Dreieck eine Ansicht zuordnen. Nachbarn werden geglättet, damit keine Flicken entstehen;
    /// Innenkanten (z. B. Türrahmen) laufen mit der Seite mit, zu der sie gehören.
    /// </summary>
    static byte[] Sides(Vector3[] pos, Vector3[] nrm, List<int> idx, Plan plan)
    {
        int n = idx.Count / 3;
        var res = new byte[n];
        var aff = new float[n * 5]; var area = new float[n];
        var size = plan.Max - plan.Min;
        float midX = (plan.Min.X + plan.Max.X) / 2;
        for (int t = 0; t < n; t++)
        {
            Vector3 a = pos[idx[t * 3]], b = pos[idx[t * 3 + 1]], c = pos[idx[t * 3 + 2]];
            var f = Vector3.Cross(b - a, c - a); area[t] = f.Length() / 2;
            var nn = nrm[idx[t * 3]] + nrm[idx[t * 3 + 1]] + nrm[idx[t * 3 + 2]];
            // Flächenrichtung aus der Geometrie, Außenseite aus den Vertex-Normalen
            if (f.LengthSquared() > 1e-14f) { f.Normalize(); if (Vector3.Dot(f, nn) < 0) f = -f; } else { f = nn; if (f.LengthSquared() > 1e-12f) f.Normalize(); }
            var m = (a + b + c) / 3;
            float rel = (m.Y - plan.Min.Y) / Math.Max(size.Y, 0.01f), off = (m.X - midX) / Math.Max(size.X / 2, 0.01f);
            float side = Math.Abs(f.X) * Math.Clamp((Math.Abs(off) - 0.15f) * 3f, 0.05f, 1f);
            aff[t * 5 + (off < 0 ? 0 : 1)] = side;
            aff[t * 5 + 2] = Math.Abs(f.Z) * 0.95f;
            if (rel > 0.7f && f.Y > 0) aff[t * 5 + 3] = f.Y * 0.95f;
            if (rel < 0.3f && f.Y < 0) aff[t * 5 + 4] = -f.Y * 0.95f;
            int best = off < 0 ? 0 : 1;
            for (int k = 0; k < 5; k++) if (aff[t * 5 + k] > aff[t * 5 + best]) best = k;
            res[t] = (byte)best;
        }
        // Nachbarschaft über gemeinsame Kanten (gleiche Position, auch bei getrennten Vertices)
        var weld = new Dictionary<(int, int, int), int>();
        var id = new int[pos.Length];
        for (int v = 0; v < pos.Length; v++)
        {
            var k = ((int)MathF.Round(pos[v].X * 2000), (int)MathF.Round(pos[v].Y * 2000), (int)MathF.Round(pos[v].Z * 2000));
            if (!weld.TryGetValue(k, out id[v])) weld[k] = id[v] = weld.Count;
        }
        var edges = new Dictionary<(int, int), int>();
        var near = new List<int>[n];
        for (int t = 0; t < n; t++) near[t] = new(3);
        for (int t = 0; t < n; t++)
            for (int e = 0; e < 3; e++)
            {
                int i = id[idx[t * 3 + e]], j = id[idx[t * 3 + (e + 1) % 3]];
                var k = i < j ? (i, j) : (j, i);
                if (edges.TryGetValue(k, out var o)) { if (o != t) { near[t].Add(o); near[o].Add(t); } } else edges[k] = t;
            }
        Span<float> s = stackalloc float[5]; // außerhalb der Schleifen: stackalloc wird erst am Ende der Funktion wieder frei
        for (int pass = 0; pass < 8; pass++)
        {
            int moved = 0;
            for (int t = 0; t < n; t++)
            {
                if (near[t].Count == 0) continue;
                for (int k = 0; k < 5; k++) s[k] = aff[t * 5 + k];
                foreach (var o in near[t]) s[res[o]] += 0.45f / near[t].Count;
                int best = res[t];
                for (int k = 0; k < 5; k++) if (s[k] > s[best] + 0.02f) best = k;
                if (best != res[t]) { res[t] = (byte)best; moved++; }
            }
            if (moved == 0) break;
        }
        // Kleine Flicken an die Umgebung angleichen
        for (int pass = 0; pass < 3; pass++)
        {
            var seen = new bool[n]; bool any = false;
            for (int t = 0; t < n; t++)
            {
                if (seen[t]) continue;
                var patch = new List<int> { t }; seen[t] = true; float sum = 0;
                var around = new float[5];
                for (int q = 0; q < patch.Count; q++)
                {
                    sum += area[patch[q]];
                    foreach (var o in near[patch[q]])
                        if (res[o] == res[t]) { if (!seen[o]) { seen[o] = true; patch.Add(o); } }
                        else around[res[o]]++;
                }
                if (sum > 0.02f) continue;
                int best = -1;
                for (int k = 0; k < 5; k++) if (around[k] > 0 && (best < 0 || around[k] > around[best]) && patch.Sum(q => aff[q * 5 + k] * area[q]) > 0.12f * sum) best = k;
                if (best < 0) continue;
                foreach (var q in patch) res[q] = (byte)best;
                any = true;
            }
            if (!any) break;
        }
        return res;
    }

    static Vector3 V3(string[] c) => new(float.Parse(c[0], Inv), float.Parse(c[1], Inv), float.Parse(c[2], Inv));

    internal class Work
    {
        public ShaderUpgrade.ModelDoc Doc;
        public XElement Drawable;
        public List<XElement> Shaders;
        public List<(XElement geo, int shader, Matrix mat)> Geos = new();
    }

    internal static IEnumerable<(XElement geo, XElement model)> GeosOf(XElement drawable) =>
        new[] { "DrawableModelsHigh", "DrawableModelsMedium", "DrawableModelsLow", "DrawableModelsVeryLow" }.SelectMany(l => drawable.Element(l)?.Elements("Item") ?? Enumerable.Empty<XElement>())
            .SelectMany(m => (m.Element("Geometries")?.Elements("Item") ?? Enumerable.Empty<XElement>()).Select(g => (g, m)));

    internal static int Int(XElement e, string n) => (int?)e?.Element(n)?.Attribute("value") ?? 0;

    /// <summary>
    /// Folien-Platz anlegen (beide Detailstufen) und die erste Folie erzeugen.
    /// mode: auto = vorhandene Aufteilung behalten, wenn sie taugt · neu = immer neue Aufteilung · alt = Aufteilung behalten
    /// given: fertige Bilder je Texturname · variants: vorhandene Folien (Texturname → Bild, null = leere Folie), die in die neue Aufteilung übernommen werden
    /// </summary>
    public static object MakeSlot(string sessionDir, string vanillaCache, string model, List<string> ytds, string mode, int size, string backupDir, Dictionary<string, (byte[] px, int w, int h)> given = null, List<Dictionary<string, (byte[] px, int w, int h)>> variants = null)
    {
        model = model.ToLowerInvariant();
        var main = FileOf(sessionDir, model, false) ?? throw new UserError($"{model}.yft wurde nicht gefunden.");
        var hi = FileOf(sessionDir, model, true);
        if (hi != null && Session.IsEncrypted(sessionDir, $"stream/{model}_hi.yft")) hi = null;
        var ytd = ytds.FirstOrDefault(File.Exists) ?? throw new UserError("Das Fahrzeug hat keine Texturdatei (.ytd).");
        size = size is >= 512 and <= 4096 ? size : 2048;
        var yft = LoadYft(main);
        var (kind, paints, _) = StateOf(yft, false);
        if (kind == "sign" && variants == null) throw new UserError("Dieses Fahrzeug hat schon einen Platz für Folien.");
        if (kind == "nopaint") throw new UserError("Dieses Fahrzeug hat keine lackierten Flächen, auf die eine Folie passt.");
        var bas = $"{model}_sign"; var texName = bas + "_1";
        var warnings = new List<string>();

        // Vorhandene Aufteilung behalten? Nur wenn die Folien-Flächen den größten Teil des Lacks ausmachen und sauber ausgelegt sind.
        var withTex = paints.Where(p => p.Has && p.Area > 0).ToList();
        double lack = paints.Sum(p => p.Area), covered = withTex.Sum(p => p.Area);
        bool keep = mode == "alt" && withTex.Count > 0;
        if (variants == null && mode is null or "" or "auto" && withTex.Count > 0 && covered > lack * 0.5)
        {
            var (overlap, outside, cover) = UvQuality(yft.Fragment.Drawable, withTex.Select(p => p.Index).ToHashSet());
            keep = overlap < 0.35 && outside < 0.05 && cover > 0.12;
        }

        // Alte Aufdrucke: Textur suchen (kommt in die erste Folie, damit nichts verloren geht)
        var oldTex = new Dictionary<string, (byte[] px, int w, int h)>(StringComparer.OrdinalIgnoreCase);
        void Find(IEnumerable<Texture> list, HashSet<string> need)
        {
            foreach (var t in list) if (t?.Name != null && need.Contains(t.Name) && !oldTex.ContainsKey(t.Name))
                    try { oldTex[t.Name] = Textures.PixelsMax(t, 4096); } catch (Exception ex) { Program.Log($"Folie {t.Name}: {ex.Message}"); }
        }
        var need = withTex.Where(p => !string.IsNullOrEmpty(p.Tex) && !Neutral.Contains(p.Tex)).Select(p => p.Tex).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Schon fertige Bilder (Lackierbar machen) gehen vor
        foreach (var (k, v) in given ?? new()) if (need.Contains(k)) oldTex[k] = v;
        if (need.Count > oldTex.Count)
        {
            Find(yft.Fragment.Drawable.ShaderGroup?.TextureDictionary?.Textures?.data_items ?? Array.Empty<Texture>(), need);
            var shared = Path.Combine(sessionDir, GtaVehicles.SharedDir);
            foreach (var y in ytds.Where(File.Exists).Concat(Directory.Exists(shared) ? Directory.GetFiles(shared, "*.ytd") : Array.Empty<string>()))
                if (oldTex.Count < need.Count) try { Find(Textures.TexList(Textures.Open(y)), need); } catch { /* verschlüsselt */ }
            foreach (var m in need.Where(m => !oldTex.ContainsKey(m))) warnings.Add($"Der bisherige Aufdruck „{m}“ liegt nicht in den geöffneten Dateien und fehlt deshalb auf der Folie.");
        }

        var work = new List<Work>();
        var jobs = new List<(Vector2 a, Vector2 b, Vector2 c, Vector2 ua, Vector2 ub, Vector2 uc, Vector3 d, string tex)>();
        Plan plan = null;
        try
        {
            foreach (var f in new[] { main, hi }.Where(f => f != null))
            {
                Program.Progress($"{Path.GetFileName(f)} wird gelesen …", 10);
                var w = new Work { Doc = ShaderUpgrade.LoadDoc(f, Path.Combine(Textures.TempDir(), "m")) };
                work.Add(w);
                w.Drawable = w.Doc.X.Root.Element("Drawable");
                w.Shaders = w.Drawable.Element("ShaderGroup").Element("Shaders").Elements("Item").ToList();
                var bones = VehicleEdit.BoneMatrices(w.Drawable);
                foreach (var (g, m) in GeosOf(w.Drawable))
                {
                    int b = Int(m, "BoneIndex");
                    w.Geos.Add((g, Int(g, "ShaderIndex"), Int(m, "HasSkin") > 0 || b >= bones.Count ? Matrix.Identity : bones[b]));
                }
            }
            bool Target(Work w, int i)
            {
                var hash = ShaderUpgrade.NameHash(w.Shaders[i].Element("Name")?.Value);
                if (!Model3D.PaintShaders.Contains(hash)) return false;
                return !keep || w.Shaders[i].Descendants("Item").Any(p => p.Attribute("name") != null && ShaderUpgrade.ParamHash(p) == LiverySampler);
            }

            if (!keep)
            {
                var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
                foreach (var w in work)
                    foreach (var (g, si, mat) in w.Geos.Where(x => Target(w, x.shader)))
                    {
                        var vb = g.Element("VertexBuffer");
                        int ip = VehicleEdit.LayoutNames(vb).IndexOf("Position");
                        foreach (var v in VehicleEdit.ReadVerts(vb)) { var p = Vector3.TransformCoordinate(V3(v[ip]), mat); min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                    }
                if (min.X > max.X) throw new UserError("Dieses Fahrzeug hat keine lackierten Flächen, auf die eine Folie passt.");
                plan = new Plan(min, max);
            }

            var done = new HashSet<string>();
            foreach (var w in work)
            {
                Program.Progress($"Folien-Platz wird angelegt ({Path.GetFileName(w.Doc.File)}) …", w == work[0] ? 30 : 55);
                var targets = Enumerable.Range(0, w.Shaders.Count).Where(i => Target(w, i)).ToHashSet();
                // Lose Teile (Räder …), die denselben Lack benutzen, behalten eine Kopie des alten Materials
                Detach(w, targets);
                if (!keep)
                    foreach (var (g, si, mat) in w.Geos.Where(x => targets.Contains(x.shader)))
                    {
                        var d2 = Sampler(w.Shaders[si])?.Element("Name")?.Value;
                        // Beide Detailstufen malen mit (sie unterscheiden sich an den Kanten), die äußerste Fläche gewinnt
                        var has = d2 != null && oldTex.ContainsKey(d2);
                        Painter p = IsHigh(g) && (has || given != null) ? (a, b, c, ua, ub, uc, d) => jobs.Add((a, b, c, ua, ub, uc, d, has ? d2 : null)) : null;
                        Reproject(g, mat, plan, ShaderUpgrade.Templates().First(t => t.Name == "vehicle_paint3"), p);
                    }
                foreach (var i in targets)
                {
                    var name = ShaderUpgrade.NameOf(ShaderUpgrade.NameHash(w.Shaders[i].Element("Name")?.Value)) ?? "";
                    var to = Sampler(w.Shaders[i]) != null && (keep || !name.StartsWith("vehicle_paint6") && !name.StartsWith("vehicle_paint7")) ? name : WithLivery(name);
                    if (to != name) ShaderUpgrade.Rebuild(w.Shaders[i], ShaderUpgrade.Templates().First(t => t.Name == to));
                    var s = Sampler(w.Shaders[i]) ?? throw new UserError($"Der Lack „{name}“ lässt sich nicht auf Folien umstellen.");
                    s.RemoveNodes();
                    s.Add(new XElement("Name", texName), new XElement("Unk32", new XAttribute("value", 128)));
                    done.Add(name + (to != name ? " → " + to : ""));
                }
            }

            byte[] Canvas(Dictionary<string, (byte[] px, int w, int h)> own)
            {
                var canvas = new byte[size * size * 4]; // BGRA
                var depth = new float[size * size]; Array.Fill(depth, float.MinValue);
                var state = new byte[size * size]; // 1 = bemalt · 2 = Lack ohne Bild (bleibt durchsichtig)
                foreach (var (a, b, c, ua, ub, uc, d, tex) in jobs)
                    if (tex != null) Bake(canvas, depth, state, size, a, b, c, ua, ub, uc, d, own != null && own.TryGetValue(tex, out var v) ? v : oldTex[tex]);
                    else Raster(a * size, b * size, c * size, size, (x, y, _, _, _) => { if (state[y * size + x] == 0) state[y * size + x] = 2; });
                if (given != null) Spread(canvas, state, size, 6);
                return canvas;
            }
            // Behaltene Aufteilung: bisheriger Aufdruck wird unverändert Folie 1
            Texture first = null;
            if (keep && oldTex.Count > 0)
            {
                var biggest = withTex.Where(p => p.Tex != null && oldTex.ContainsKey(p.Tex)).OrderByDescending(p => p.Area).First();
                var o = oldTex[biggest.Tex];
                first = FromPixels(o.px, o.w, o.h, texName);
            }
            var made = new List<Texture>();
            if (variants == null) made.Add(first ?? FromPixels(Canvas(null), size, size, texName));
            else
                for (int i = 0; i < variants.Count; i++)
                {
                    Program.Progress($"Folie {i + 1} von {variants.Count} wird übernommen …", 60 + 15 * i / variants.Count);
                    made.Add(variants[i] == null ? FromPixels(Clear(256), 256, 256, $"{bas}_{i + 1}") : FromPixels(Canvas(variants[i]), size, size, $"{bas}_{i + 1}"));
                }

            Program.Progress("Modelle werden gespeichert …", 75);
            var bytes = work.Select(w => (w.Doc.File, data: ShaderUpgrade.SaveDoc(w.Doc))).ToList();
            foreach (var (f, data) in bytes)
            {
                var test = new YftFile(); test.Load(data);
                if (!Paints(test.Fragment?.Drawable).Any(p => p.Has && p.Tex == texName)) throw new UserError($"{Path.GetFileName(f)} ließ sich nicht umstellen.");
            }
            foreach (var (f, data) in bytes) { Session.Backup(f, backupDir); File.WriteAllBytes(f, data); }
            // Folien in der alten Aufteilung passen nicht mehr – ihre Bilder stecken jetzt in den neuen
            var gone = variants == null ? new HashSet<string>() : withTex.Select(p => SignBase(p.Tex)).Where(b => b != null).Append(bas).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // … außer andere Modelle (Tuningteile) benutzen sie noch
            foreach (var f in gone.Count == 0 ? Array.Empty<string>() : Directory.GetFiles(Path.Combine(sessionDir, "stream"), "*.yft").Where(f => f != main && f != hi && Path.GetFileName(f) != Path.GetFileName(main) && !Path.GetFileName(f).Equals(model + "_hi.yft", StringComparison.OrdinalIgnoreCase)))
                try { if (gone.RemoveWhere(b => Paints(LoadYft(f).Fragment?.Drawable).Any(p => p.Has && b.Equals(SignBase(p.Tex), StringComparison.OrdinalIgnoreCase))) > 0) warnings.Add("Tuningteile mit eigener Folie behalten ihr bisheriges Bild."); } catch { /* verschlüsselt */ }
            bool Old(Texture t) => gone.Contains(SignBase(t.Name) ?? "") || made.Any(m => string.Equals(m.Name, t.Name, StringComparison.OrdinalIgnoreCase));
            foreach (var y in ytds.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Textures.Container c; try { c = Textures.Open(y); } catch when (y != ytd) { continue; }
                var list = Textures.TexList(c);
                if (list.RemoveAll(Old) == 0 && y != ytd) continue;
                if (y == ytd) list.AddRange(made);
                Textures.Write(c, list, backupDir);
            }
            bool flag = SetFlag(sessionDir, vanillaCache, model, backupDir);
            if (!flag) warnings.Add("Für dieses Fahrzeug gibt es keine Fahrzeugdaten (vehicles.meta). Damit die Folien im Spiel wählbar sind, wandle es bitte in ein Addon um.");
            return new { name = texName, @base = bas, kept = keep, baked = oldTex.Count > 0, shaders = done.ToList(), files = bytes.Select(b => Path.GetFileName(b.File)).ToList(), warnings, flag };
        }
        finally { foreach (var w in work) Textures.TryDelete(Path.GetDirectoryName(w.Doc.Dir)); }
    }

    static bool IsHigh(XElement geo) => geo.Ancestors("DrawableModelsHigh").Any();

    static XElement Sampler(XElement shader) => shader.Element("Parameters")?.Elements("Item").FirstOrDefault(p => ShaderUpgrade.ParamHash(p) == LiverySampler);

    internal static void Detach(Work w, HashSet<int> targets)
    {
        var own = w.Geos.Select(g => g.geo).ToHashSet();
        var copies = new Dictionary<int, int>();
        var list = w.Shaders[0].Parent;
        foreach (var g in w.Doc.X.Descendants("Geometries").Elements("Item").Where(g => !own.Contains(g)))
        {
            int s = Int(g, "ShaderIndex");
            // eigene Material-Listen (Stoff …) nicht anfassen
            if (!targets.Contains(s) || g.Ancestors().First(a => a.Element("DrawableModelsHigh") != null || a.Name.LocalName == "Drawable").Element("ShaderGroup") != null) continue;
            if (!copies.TryGetValue(s, out var n)) { n = list.Elements("Item").Count(); list.Add(new XElement(w.Shaders[s])); copies[s] = n; }
            g.Element("ShaderIndex").SetAttributeValue("value", n);
        }
    }

    delegate void Painter(Vector2 a, Vector2 b, Vector2 c, Vector2 ua, Vector2 ub, Vector2 uc, Vector3 depth);

    /// <summary>Neue Aufteilung auf den zweiten UV-Kanal schreiben. An den Kanten zwischen zwei Ansichten werden Vertices verdoppelt.</summary>
    static void Reproject(XElement geo, Matrix mat, Plan plan, ShaderUpgrade.Template layout, Painter paint)
    {
        ShaderUpgrade.FixVertices(geo, layout);
        var vb = geo.Element("VertexBuffer");
        var names = VehicleEdit.LayoutNames(vb);
        int ip = names.IndexOf("Position"), nn = names.IndexOf("Normal"), iu = names.IndexOf("TexCoord1");
        if (ip < 0 || iu < 0) return;
        var verts = VehicleEdit.ReadVerts(vb);
        var idx = VehicleEdit.ReadIndices(geo);
        idx.RemoveRange(idx.Count - idx.Count % 3, idx.Count % 3);
        var pos = verts.Select(v => Vector3.TransformCoordinate(V3(v[ip]), mat)).ToArray();
        var nrm = verts.Select(v => nn < 0 ? Vector3.UnitZ : Vector3.TransformNormal(V3(v[nn]), mat)).ToArray();
        var side = Sides(pos, nrm, idx, plan);
        var map = new Dictionary<(int, byte), int>();
        var next = new List<string[][]>(verts.Count + verts.Count / 8);
        var res = new List<int>(idx.Count);
        string N(float f) => f.ToString("0.#######", Inv);
        for (int t = 0; t < side.Length; t++)
        {
            if (paint != null)
            {
                Vector2 U(int k) => plan.Uv(pos[idx[t * 3 + k]], side[t]);
                Vector2 O(int k) { var u = verts[idx[t * 3 + k]][iu]; return new(float.Parse(u[0], Inv), float.Parse(u[1], Inv)); }
                float D(int k) => plan.Out(pos[idx[t * 3 + k]], side[t]);
                paint(U(0), U(1), U(2), O(0), O(1), O(2), new Vector3(D(0), D(1), D(2)));
            }
            for (int k = 0; k < 3; k++)
            {
                int v = idx[t * 3 + k];
                if (!map.TryGetValue((v, side[t]), out var to))
                {
                    map[(v, side[t])] = to = next.Count;
                    var row = (string[][])verts[v].Clone();
                    var uv = plan.Uv(pos[v], side[t]);
                    row[iu] = new[] { N(uv.X), N(uv.Y) };
                    next.Add(row);
                }
                res.Add(to);
            }
        }
        if (next.Count > 65535) throw new UserError("Das Modell ist zu fein aufgelöst für eine neue Folien-Aufteilung (mehr als 65.535 Punkte in einem Teil).");
        // zweite Datenreihe (falls vorhanden) passt nach dem Umbau nicht mehr – sie enthält dieselben Punkte
        if (vb.Element("Data") != null) vb.Element("Data2")?.Remove();
        VehicleEdit.WriteVerts(vb, next);
        VehicleEdit.WriteIndices(geo, res);
    }

    /// <summary>Alten Aufdruck an seine neue Stelle auf der Folie malen.</summary>
    static void Bake(byte[] dst, float[] depth, byte[] state, int size, Vector2 a, Vector2 b, Vector2 c, Vector2 ua, Vector2 ub, Vector2 uc, Vector3 d, (byte[] px, int w, int h) src)
    {
        Raster(a * size, b * size, c * size, size, (x, y, wa, wb, wc) =>
        {
            float far = d.X * wa + d.Y * wb + d.Z * wc;
            if (far <= depth[y * size + x]) return;
            float u = ua.X * wa + ub.X * wb + uc.X * wc, v = ua.Y * wa + ub.Y * wb + uc.Y * wc;
            float sx = (u - MathF.Floor(u)) * src.w - 0.5f, sy = (v - MathF.Floor(v)) * src.h - 0.5f;
            int x0 = (int)MathF.Floor(sx), y0 = (int)MathF.Floor(sy); float fx = sx - x0, fy = sy - y0;
            int di = (y * size + x) * 4;
            float al = 0, r = 0, g = 0, bl = 0;
            for (int k = 0; k < 4; k++)
            {
                int px = ((x0 + (k & 1)) % src.w + src.w) % src.w, py = ((y0 + (k >> 1)) % src.h + src.h) % src.h, i = (py * src.w + px) * 4;
                float q = ((k & 1) == 1 ? fx : 1 - fx) * ((k >> 1) == 1 ? fy : 1 - fy), qa = q * src.px[i + 3];
                bl += src.px[i] * qa; g += src.px[i + 1] * qa; r += src.px[i + 2] * qa; al += qa;
            }
            // der überstehende Rand (gegen Säume) darf echte Flächen nicht übermalen
            bool inside = wa >= 0 && wb >= 0 && wc >= 0;
            if (al <= 0.5f) { if (inside) { state[y * size + x] = 2; depth[y * size + x] = far; dst[di + 3] = 0; } return; }
            if (!inside && state[y * size + x] == 1) return;
            state[y * size + x] = 1; if (inside) depth[y * size + x] = far;
            dst[di] = (byte)Math.Min(255, bl / al + 0.5f); dst[di + 1] = (byte)Math.Min(255, g / al + 0.5f); dst[di + 2] = (byte)Math.Min(255, r / al + 0.5f); dst[di + 3] = (byte)Math.Min(255, al + 0.5f);
        }, 1.5f);
    }

    /// <summary>Bemalte Flächen ein paar Pixel nach außen ziehen, damit an Kanten kein Lack durchblitzt. Lack ohne Bild bleibt frei.</summary>
    static void Spread(byte[] px, byte[] state, int size, int rounds)
    {
        var rim = Enumerable.Range(0, size * size).Where(i => state[i] == 1).ToList();
        for (int r = 0; r < rounds && rim.Count > 0; r++)
        {
            var next = new List<int>();
            foreach (var i in rim)
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int x = i % size + dx, y = i / size + dy, j = y * size + x;
                    if (x < 0 || y < 0 || x >= size || y >= size || state[j] != 0) continue;
                    state[j] = 1; Buffer.BlockCopy(px, i * 4, px, j * 4, 4); next.Add(j);
                }
            rim = next;
        }
    }

    internal static Texture FromPixels(byte[] bgra, int w, int h, string name, TextureFormat format = TextureFormat.D3DFMT_DXT5)
    {
        var tmp = Textures.TempDir();
        try
        {
            var png = Path.Combine(tmp, "f.png");
            File.WriteAllBytes(png, Png.EncodeBgra(bgra, w, h));
            return Textures.BuildTexture(png, name, format, keepFormatFromDds: false);
        }
        finally { Textures.TryDelete(tmp); }
    }

    // ------------------------------------------------------------------ Tuning-Folien

    static string TuningLabel(string sessionDir, XElement item)
    {
        var key = VehicleConvert.GetVal(item, "modShopLabel");
        return key == null ? null : VehicleConvert.LoadLabels(sessionDir).TryGetValue(key, out var t) || VehicleConvert.ScriptLabels(sessionDir).TryGetValue(key, out t) ? t : null;
    }

    /// <summary>Neue Folie für Fahrzeuge, deren Folien Tuningteile sind: Hilfsmodell + Eintrag im Tuning-Kit. image leer = durchsichtige Folie.</summary>
    public static object AddTuning(string sessionDir, string model, string image, string copyName, string label, int size, string backupDir)
    {
        model = model.ToLowerInvariant();
        var all = TuningLiveries(sessionDir, model);
        if (all.Count == 0) throw new UserError("Dieses Fahrzeug hat keine Tuning-Folien.");
        var src = all.FirstOrDefault(a => a.name.Equals(copyName ?? "", StringComparison.OrdinalIgnoreCase));
        bool copy = src.name != null;
        // Vorlage: ein Hilfsmodell mit genau einer eingebetteten Textur
        foreach (var a in copy ? new() { src } : all.OrderBy(a => a.item.Element("linkedModels")?.Elements().Count() ?? 0).ToList())
            try { if (Textures.TexList(Textures.Open(a.yft)).Count == 1) { src = a; break; } } catch { /* nächste */ }
        if (src.name == null || Textures.TexList(Textures.Open(src.yft)).Count != 1) throw new UserError("Keine der vorhandenen Tuning-Folien taugt als Vorlage.");
        var stream = Path.Combine(sessionDir, "stream");
        int n = 1;
        while (File.Exists(Path.Combine(stream, $"{model}_livery{n}.yft"))) n++;
        var name = $"{model}_livery{n}";
        var d = ShaderUpgrade.LoadDoc(src.yft, Path.Combine(Textures.TempDir(), "m"));
        try
        {
            var td = d.X.Descendants("TextureDictionary").Elements("Item").Single();
            var oldTex = td.Element("Name").Value;
            var oldDds = Path.Combine(d.Dir, td.Element("FileName").Value);
            var dds = Path.Combine(d.Dir, name + ".dds");
            Texture tex = null;
            if (copy) { File.Copy(oldDds, dds, true); }
            else
            {
                tex = string.IsNullOrEmpty(image) ? FromPixels(new byte[size * size * 4], size, size, name) : Textures.BuildTexture(image, name, TextureFormat.D3DFMT_DXT5, keepFormatFromDds: true);
                File.WriteAllBytes(dds, DDSIO.GetDDSFile(tex));
                td.Element("Width")?.SetAttributeValue("value", tex.Width);
                td.Element("Height")?.SetAttributeValue("value", tex.Height);
                td.Element("MipLevels")?.SetAttributeValue("value", tex.Levels);
                if (td.Element("Format") != null) td.Element("Format").Value = tex.Format.ToString();
            }
            td.Element("FileName").Value = name + ".dds";
            foreach (var e in d.X.Descendants("Name").Where(e => !e.HasElements))
                if (e.Value.Equals(oldTex, StringComparison.OrdinalIgnoreCase)) e.Value = name;
                else if (e.Value.Contains(src.name, StringComparison.OrdinalIgnoreCase)) e.Value = Regex.Replace(e.Value, Regex.Escape(src.name), name, RegexOptions.IgnoreCase);
            var bytes = ShaderUpgrade.SaveDoc(d);
            var test = new YftFile(); test.Load(bytes);
            if (test.Fragment?.Drawable?.ShaderGroup?.TextureDictionary?.Textures?.data_items?.Any(t => t.Name == name && t.Data?.FullData?.Length > 0) != true) throw new UserError("Die neue Folie ließ sich nicht speichern.");
            File.WriteAllBytes(Path.Combine(stream, name + ".yft"), bytes);
        }
        finally { Textures.TryDelete(Path.GetDirectoryName(d.Dir)); }

        var item = new XElement(src.item);
        VehicleConvert.SetVal(item, "modelName", name);
        var key = ("GT_" + name).ToUpperInvariant();
        VehicleConvert.SetVal(item, "modShopLabel", key, "modelName");
        all[^1].item.AddAfterSelf(item);
        Session.Backup(all[^1].file, backupDir);
        VehicleConvert.SaveXml(all[^1].doc, all[^1].file);
        VehicleConvert.SetLabel(sessionDir, key, string.IsNullOrWhiteSpace(label) ? $"Folie {all.Count + 1}" : label);
        var index = Session.LoadIndex(sessionDir);
        index.Add(new Session.IndexEntry { File = $"stream/{name}.yft", Origin = "erzeugt (Folie)", Source = model });
        Session.SaveIndex(sessionDir, index);
        return new { name, file = Path.Combine(stream, name + ".yft") };
    }

    /// <summary>Tuning-Folie samt Eintrag im Kit entfernen.</summary>
    public static object RemoveTuning(string sessionDir, string model, string name, string backupDir)
    {
        var hit = TuningLiveries(sessionDir, model.ToLowerInvariant()).FirstOrDefault(a => a.name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (hit.name == null) throw new UserError($"Folie {name} nicht gefunden.");
        Session.Backup(hit.file, backupDir);
        hit.item.Remove();
        VehicleConvert.SaveXml(hit.doc, hit.file);
        foreach (var x in new[] { ".yft", "_hi.yft", ".ytd" })
        {
            var f = Path.Combine(sessionDir, "stream", hit.name + x);
            if (!File.Exists(f)) continue;
            Session.Backup(f, backupDir);
            File.Delete(f);
        }
        return new { removed = hit.name };
    }
}
