using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Änderungen an der GTA-Karte, ohne eine Original-Karte anzufassen:
///   &lt;name&gt;_aussen.ymap   eigene Karte mit den neuen bzw. ersetzenden Objekten
///   client.lua            blendet die Original-Objekte aus, die dadurch ersetzt oder entfernt werden
/// Original-Karten (.ymap) werden nur gelesen und nie mit exportiert: Sie würden die Karte des Spiels für alle ersetzen.
/// </summary>
public static class OwnMap
{
    public const string Suffix = "_aussen";
    public const float Lod = 250;               // Sichtweite eigener Objekte in m
    const float Margin = 20, UnknownSize = 10;
    const uint Flags = 1572864;

    // ------------------------------------------------------------------ Bereiche

    public record Size(Vector3 Min, Vector3 Max, float Lod);

    /// <summary>Modellgrößen: erst die Definitionen aus dem Paket, dann der Katalog der GTA-Objekte.</summary>
    internal static Func<uint, Size> Sizes(string sessionDir)
    {
        var own = new Dictionary<uint, Size>();
        var s = Path.Combine(sessionDir ?? "", "stream");
        if (Directory.Exists(s))
            foreach (var f in Directory.GetFiles(s, "*.ytyp"))
                try
                {
                    foreach (var a in Mlo.LoadYtyp(f).AllArchetypes ?? Array.Empty<Archetype>())
                    {
                        Vector3 mn = a._BaseArchetypeDef.bbMin, mx = a._BaseArchetypeDef.bbMax;
                        if (a is MloArchetype m)
                            foreach (var r in m.rooms ?? Array.Empty<MCMloRoomDef>()) { mn = Vector3.Min(mn, r._Data.bbMin); mx = Vector3.Max(mx, r._Data.bbMax); }
                        own[a._BaseArchetypeDef.name.Hash] = new Size(mn, mx, a._BaseArchetypeDef.lodDist);
                    }
                }
                catch (Exception ex) { Program.Log($"Größen {f}: {ex.Message}"); }
        return h => own.TryGetValue(h, out var x) ? x : Props.BoxOf(h) is { } b ? new Size(b.min, b.max, 0) : null;
    }

    static BoundingBox BoxOf(YmapEntityDef e, Func<uint, Size> size)
    {
        var s = size(e._CEntityDef.archetypeName.Hash);
        if (s == null || (s.Max - s.Min).Length() < 0.01f) return new BoundingBox(e.Position - UnknownSize, e.Position + UnknownSize);
        var w = Matrix.Scaling(e.Scale) * Matrix.RotationQuaternion(e.Orientation) * Matrix.Translation(e.Position);
        Vector3 mn = new(float.MaxValue), mx = new(float.MinValue);
        foreach (var c in new BoundingBox(s.Min, s.Max).GetCorners()) { var p = Vector3.TransformCoordinate(c, w); mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p); }
        return new BoundingBox(mn, mx);
    }

    /// <summary>
    /// Bereiche der Karte selbst ausrechnen: Objekte = Position ± Modellgröße, Laden = Position ± (Sichtweite + 20 m).
    /// CodeWalker (CalcExtents) kennt die Modelle hier nicht und rechnet dann viel zu klein – die Karte würde zu spät geladen.
    /// Enthält die Datei noch anderes (Lichter, Gras, Autos …), bleiben die alten Bereiche zusätzlich mit drin.
    /// </summary>
    internal static void SetExtents(YmapFile ym, Func<uint, Size> size)
    {
        var d = ym._CMapData;
        Vector3 emin = new(float.MaxValue), emax = new(float.MinValue), smin = emin, smax = emax;
        var ents = ym.AllEntities ?? Array.Empty<YmapEntityDef>();
        if (ents.Length == 0) return;
        bool more = ents.Any(e => !e.IsMlo && e._CEntityDef.lodLevel != rage__eLodType.LODTYPES_DEPTH_ORPHANHD)
            || ym.GrassInstanceBatches?.Length > 0 || ym.CarGenerators?.Length > 0 || ym.LODLights != null || ym.DistantLODLights != null || ym.BoxOccluders?.Length > 0 || ym.OccludeModels?.Length > 0;
        if (more && d.streamingExtentsMin != d.streamingExtentsMax && d.streamingExtentsMin.X <= d.streamingExtentsMax.X)
        {
            smin = d.streamingExtentsMin; smax = d.streamingExtentsMax;
            if (d.entitiesExtentsMin.X <= d.entitiesExtentsMax.X && d.entitiesExtentsMin != d.entitiesExtentsMax) { emin = d.entitiesExtentsMin; emax = d.entitiesExtentsMax; }
        }
        foreach (var e in ents)
        {
            var b = BoxOf(e, size);
            float lod = e._CEntityDef.lodDist > 0 ? e._CEntityDef.lodDist : size(e._CEntityDef.archetypeName.Hash) is { Lod: > 0 } s ? s.Lod : Lod;
            emin = Vector3.Min(emin, b.Minimum); emax = Vector3.Max(emax, b.Maximum);
            smin = Vector3.Min(smin, Vector3.Min(b.Minimum, e.Position - (lod + Margin))); smax = Vector3.Max(smax, Vector3.Max(b.Maximum, e.Position + (lod + Margin)));
        }
        d.entitiesExtentsMin = emin; d.entitiesExtentsMax = emax; d.streamingExtentsMin = smin; d.streamingExtentsMax = smax;
        ym._CMapData = d;
    }

    // ------------------------------------------------------------------ Eigene Karte

    /// <summary>Ein Objekt für die eigene Karte. Lage und Drehung stehen unverändert so in D wie in der Original-Karte.</summary>
    internal class Item { public CEntityDef D; public MetaWrapper[] Ext; }

    /// <summary>Eigene Karte schreiben: ohne übergeordnete Karte, jedes Objekt eigenständig (kein LOD-Baum).</summary>
    internal static byte[] Build(string name, IEnumerable<Item> items, Func<uint, Size> size, float minLod = Lod)
    {
        var ym = new YmapFile { Name = name + ".ymap" };
        var md = new CMapData { name = JenkHash.GenHash(name), parent = 0, flags = 0, contentFlags = 1 };
        ym._CMapData = md;
        int i = 0;
        foreach (var x in items)
        {
            var d = x.D;
            d.parentIndex = -1; d.lodLevel = rage__eLodType.LODTYPES_DEPTH_ORPHANHD; d.numChildren = 0; d.childLodDist = 0;
            d.flags = Flags | (d.flags & 33); d.priorityLevel = rage__ePriorityLevel.PRI_REQUIRED;
            d.lodDist = Math.Max(minLod, d.lodDist);          // sonst bliebe bei großen Gebäuden in der Ferne eine Lücke
            d.extensions = default;
            d.guid = JenkHash.GenHash(FormattableString.Invariant($"{name}|{d.archetypeName.Hash:x8}|{d.position.X:0.00}|{d.position.Y:0.00}|{d.position.Z:0.00}"));
            ym.AddEntity(new YmapEntityDef(ym, i++, ref d) { Extensions = x.Ext });
        }
        SetExtents(ym, size);
        return ym.Save();
    }

    // ------------------------------------------------------------------ Original-Objekte ausblenden

    public class Hide
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public uint Model { get; set; }
        public string Name { get; set; }
        public float R { get; set; } = 2;
        internal Vector3 P => new(X, Y, Z);
        internal string Key => FormattableString.Invariant($"{Model:X8}|{X:0.0}|{Y:0.0}|{Z:0.0}");
    }

    internal static Hide HideOf(CEntityDef d, string name) => new() { X = d.position.X, Y = d.position.Y, Z = d.position.Z, Model = d.archetypeName.Hash, Name = name };

    static string HideFile(string sessionDir) => Path.Combine(sessionDir, "ausblenden.json");

    /// <summary>Je Bauwerk (Name des Interiors) die Original-Objekte, die im Spiel ausgeblendet werden.</summary>
    internal static Dictionary<string, List<Hide>> LoadHides(string sessionDir)
    {
        var f = HideFile(sessionDir);
        try { if (File.Exists(f)) return new(JsonSerializer.Deserialize<Dictionary<string, List<Hide>>>(File.ReadAllText(f)) ?? new(), StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) { throw new UserError($"Die Liste der ausgeblendeten Objekte ist beschädigt ({ex.Message})."); }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    internal static void SaveHides(string sessionDir, Dictionary<string, List<Hide>> groups)
    {
        var some = groups.Where(g => g.Value.Count > 0).ToDictionary(g => g.Key, g => g.Value);
        if (some.Count == 0) { if (File.Exists(HideFile(sessionDir))) File.Delete(HideFile(sessionDir)); return; }
        File.WriteAllText(HideFile(sessionDir), JsonSerializer.Serialize(some, new JsonSerializerOptions { WriteIndented = true }));
    }

    const string Mark = "-- GTA Tool: Original-Objekte ausblenden";
    const string DefaultScript = "client.lua", OwnScript = "gta_tool_ausblenden";

    /// <summary>Von diesem Tool erzeugtes Ausblende-Skript?</summary>
    public static bool IsScript(string file)
    {
        if (!file.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return false;
        using var r = new StreamReader(file);
        return r.ReadLine()?.StartsWith(Mark, StringComparison.Ordinal) == true;
    }

    static readonly Regex Entry = new(@"\{\s*x = (?<x>-?[\d.]+), y = (?<y>-?[\d.]+), z = (?<z>-?[\d.]+),(?: r = (?<r>[\d.]+),)? modell = 0x(?<m>[0-9A-Fa-f]{1,8})\s*\},?(?:[ \t]*--[ \t]*(?<n>\S+))?", RegexOptions.Compiled);

    internal static List<Hide> ReadScript(string file) => Entry.Matches(File.ReadAllText(file)).Select(m => new Hide
    {
        X = N(m.Groups["x"].Value), Y = N(m.Groups["y"].Value), Z = N(m.Groups["z"].Value), R = m.Groups["r"].Success ? N(m.Groups["r"].Value) : 2,
        Model = uint.Parse(m.Groups["m"].Value, NumberStyles.HexNumber), Name = m.Groups["n"].Success ? m.Groups["n"].Value : null,
    }).ToList();

    static float N(string s) => float.Parse(s, CultureInfo.InvariantCulture);
    static string F(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>Skript aus einem früheren Export leeren: Seine Einträge stehen jetzt in der Sitzung.</summary>
    internal static void Empty(string file) => File.WriteAllText(file, Lua(new()), new UTF8Encoding(false));

    static string Lua(List<Hide> list)
    {
        bool radius = list.Any(h => h.R != 2);
        var r = radius ? "o.r or 2.0" : "2.0";
        var sb = new StringBuilder();
        sb.Append(Mark).Append(" (wird beim Export neu geschrieben)\n");
        sb.Append("-- Ausgeblendet wird nur das nahe Modell. Aus der Ferne kann das alte Objekt als grobes LOD-Modell noch zu sehen sein.\n");
        sb.Append("local WEG = {\n");
        foreach (var h in list) sb.Append($"    {{ x = {F(h.X)}, y = {F(h.Y)}, z = {F(h.Z)},{(h.R != 2 ? $" r = {F(h.R)}," : "")} modell = 0x{h.Model:X8} }},{(string.IsNullOrEmpty(h.Name) ? "" : " -- " + h.Name)}\n");
        sb.Append("}\n\n");
        sb.Append("for _, o in ipairs(WEG) do\n").Append($"    CreateModelHide(o.x, o.y, o.z, {r}, o.modell, true)\n").Append("end\n\n");
        sb.Append("AddEventHandler('onResourceStop', function(name)\n    if name ~= GetCurrentResourceName() then return end\n");
        sb.Append("    for _, o in ipairs(WEG) do\n").Append($"        RemoveModelHide(o.x, o.y, o.z, {r}, o.modell, false)\n").Append("    end\nend)\n");
        return sb.ToString();
    }

    /// <summary>
    /// Ausblende-Skript in die Resource schreiben (nur wenn es etwas auszublenden gibt). Hat die geöffnete Resource schon eine client.lua,
    /// bekommt es einen eigenen Namen; ein eigenes Skript aus einem früheren Export wird ergänzt.
    /// </summary>
    public static (string script, int count) WriteScript(string sessionDir, string resDir)
    {
        var list = LoadHides(sessionDir).Values.SelectMany(l => l).ToList();
        var orig = Session.FindOriginal(sessionDir);
        // Mehrere Resources zusammen geöffnet: daraus wird eine neue, ihre Ausblende-Skripte kommen in ein gemeinsames
        var opened = Path.Combine(sessionDir, "original");
        if (orig == null && Directory.Exists(opened)) foreach (var f in Directory.EnumerateFiles(opened, "*.lua", SearchOption.AllDirectories).Where(IsScript)) list.AddRange(ReadScript(f));
        if (list.Count == 0) return (null, 0);
        var have = orig == null ? new List<string>() : Directory.EnumerateFiles(orig.Dir, "*.lua", SearchOption.AllDirectories).ToList();
        var name = DefaultScript;
        var first = have.FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (first != null && !(IsScript(first) && ReadScript(first).Count == 0))
        {
            name = OwnScript + ".lua";
            for (int i = 2; have.FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase)) is { } old; i++)
            {
                if (IsScript(old)) { list.AddRange(ReadScript(old)); break; }
                name = $"{OwnScript}_{i}.lua";
            }
        }
        list = list.GroupBy(h => h.Key).Select(g => g.OrderBy(h => h.R).First()).ToList();
        File.WriteAllText(Path.Combine(resDir, name), Lua(list), new UTF8Encoding(false));
        return (name, list.Count);
    }
}
