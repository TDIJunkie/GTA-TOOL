using System.Text.Json;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Texturen, die in Blender bemalt, ausgetauscht oder neu angelegt wurden, in die richtigen GTA-Dateien einbauen.
/// Die Brücke (gta_tool_bridge.py) legt die Bilder mit „bilder.json“ in &lt;export&gt;/bilder ab.
///  – gleiche Textur, neuer Inhalt → in jeder .ytd ersetzt, in der sie liegt (auch „+hi“), Format bleibt
///  – eingebettete Textur → wieder ins Modell eingebettet
///  – neue Textur → in die .ytd, in der die bisherige lag, sonst in die erste .ytd des Modells, sonst ins Modell
/// </summary>
public class BlenderTextures
{
    class Item { public string name { get; set; } public string file { get; set; } public string was { get; set; } public string slot { get; set; } public bool embedded { get; set; } }
    class Manifest { public List<Item> items { get; set; } public List<string> warnings { get; set; } }

    readonly string sessionDir, folder, backupDir;
    readonly List<string> ytds;                                                                    // relativ zur Sitzung
    readonly Dictionary<string, Texture> embedded = new(StringComparer.OrdinalIgnoreCase);         // bisher eingebettete Texturen
    /// <summary>Name im Modell → Name in der .ytd (Kleidungsvarianten).</summary>
    public Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Textures = new(), Changed = new(), Warnings = new();

    public BlenderTextures(string sessionDir, string exportDir, List<string> ytds, string backupDir)
    {
        this.sessionDir = sessionDir; this.backupDir = backupDir;
        folder = Path.Combine(exportDir, "bilder");
        this.ytds = WithHi(sessionDir, ytds);
    }

    static bool IsHi(string ytd) => ytd.EndsWith("+hi.ytd", StringComparison.OrdinalIgnoreCase) || ytd.EndsWith("_hi.ytd", StringComparison.OrdinalIgnoreCase);

    /// <summary>Texturdateien samt ihrer „+hi“-Fassung (gleiche Texturen in voller Größe) – diese zuletzt.</summary>
    static List<string> WithHi(string sessionDir, List<string> ytds)
    {
        var all = (ytds ?? new()).SelectMany(y => IsHi(y) ? new[] { y } : new[] { y, y[..^4] + "+hi.ytd", y[..^4] + "_hi.ytd" })
            .Where(y => File.Exists(Path.Combine(sessionDir, y))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Where(y => !IsHi(y)).Concat(all.Where(IsHi)).ToList();
    }

    /// <summary>
    /// Texturen für Blender als DDS ablegen. Gleiche Namen: die erste Datei gewinnt, die „+hi“-Fassung aber, wenn sie größer ist.
    /// Auch die eingebetteten: Sollumz findet sie sonst nicht, wenn sie anders groß-/kleingeschrieben sind als im Material.
    /// </summary>
    public static int Provide(string sessionDir, List<string> ytds, string texDir, string model = null)
    {
        var size = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in Inside(model))
        {
            var name = GtaBackend.Textures.Safe(t.Name);
            try { File.WriteAllBytes(Path.Combine(texDir, name + ".dds"), GtaBackend.Textures.DdsFile(t)); size[name] = int.MaxValue; }
            catch (Exception ex) { Program.Log($"{t.Name}: {ex.Message}"); }
        }
        foreach (var rel in WithHi(sessionDir, ytds))
        {
            if (Session.IsEncrypted(sessionDir, rel)) continue;
            Program.Progress($"Texturen aus {Path.GetFileName(rel)} werden für Blender bereitgestellt …");
            try
            {
                foreach (var t in GtaBackend.Textures.TexList(GtaBackend.Textures.Open(Path.Combine(sessionDir, rel))))
                {
                    var name = GtaBackend.Textures.Safe(t.Name);
                    if (size.TryGetValue(name, out var have) && !(IsHi(rel) && t.Width > have)) continue;
                    File.WriteAllBytes(Path.Combine(texDir, name + ".dds"), GtaBackend.Textures.DdsFile(t));
                    size[name] = t.Width;
                }
            }
            catch (Exception ex) { Program.Log($"{rel}: {ex.Message}"); }
        }
        return size.Count;
    }

    /// <summary>In ein Modell eingebettete Texturen.</summary>
    static List<Texture> Inside(string model)
    {
        if (model == null || !File.Exists(model) || Path.GetExtension(model).ToLowerInvariant() is not (".ydr" or ".ydd" or ".yft")) return new();
        try
        {
            return GtaBackend.Textures.Open(model).ShaderGroups.SelectMany(sg => sg.TextureDictionary?.Textures?.data_items ?? Array.Empty<Texture>())
                .Where(t => t?.Name != null).GroupBy(t => t.Name.ToLowerInvariant()).Select(g => g.First()).ToList();
        }
        catch (Exception ex) { Program.Log($"Texturen von {Path.GetFileName(model)}: {ex.Message}"); return new(); }
    }

    /// <summary>Vor dem Überschreiben: eingebettete Texturen des bisherigen Modells merken.</summary>
    public void Remember(string model) { foreach (var t in Inside(model)) embedded.TryAdd(t.Name, t); }

    /// <summary>models: bereits übernommene Modelldateien (absolut).</summary>
    public void Apply(List<string> models)
    {
        var json = Path.Combine(folder, "bilder.json");
        try
        {
            var m = File.Exists(json) ? JsonSerializer.Deserialize<Manifest>(File.ReadAllText(json)) : new Manifest();
            Warnings.AddRange(m.warnings ?? new());
            var open = new Dictionary<string, (GtaBackend.Textures.Container c, List<Texture> list)>();
            var broken = new HashSet<string>();
            (GtaBackend.Textures.Container c, List<Texture> list)? Ytd(string rel)
            {
                if (broken.Contains(rel)) return null;
                if (open.TryGetValue(rel, out var o)) return o;
                try { var c = GtaBackend.Textures.Open(Path.Combine(sessionDir, rel)); return open[rel] = (c, GtaBackend.Textures.TexList(c)); }
                catch (Exception ex)
                {
                    broken.Add(rel);
                    Warnings.Add($"{Path.GetFileName(rel)} ist verschlüsselt oder nicht lesbar und kann nicht geändert werden.");
                    Program.Log($"{rel}: {ex.Message}");
                    return null;
                }
            }
            Texture Has(string rel, string name) => Ytd(rel) is { } y ? y.list.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) : null;

            var touched = new HashSet<string>();
            var embed = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in m.items ?? new())
            {
                var img = Path.Combine(folder, Path.GetFileName(it.file ?? ""));
                if (string.IsNullOrEmpty(it.name) || !File.Exists(img)) continue;
                Program.Progress($"Textur {it.name} wird übernommen …");
                var name = Aliases.TryGetValue(it.name, out var alias) ? alias : it.name;
                try
                {
                    var homes = it.embedded || embedded.ContainsKey(it.name) ? new List<string>() : ytds.Where(y => Has(y, name) != null).ToList();
                    if (homes.Count > 0)
                    {
                        // „+hi“ enthält die volle, die normale Datei oft die halbe Größe – dieses Verhältnis bleibt
                        Texture big = null; int bigOld = 0;
                        foreach (var y in homes.AsEnumerable().Reverse())
                        {
                            var old = Has(y, name); var list = open[y].list;
                            (int, int)? size = big != null && old.Width < bigOld ? (Math.Max(4, big.Width * old.Width / bigOld), Math.Max(4, big.Height * old.Width / bigOld)) : null;
                            var tex = GtaBackend.Textures.BuildTexture(img, old.Name, old.Format, keepFormatFromDds: false, size: size);
                            if (IsHi(y)) { big = tex; bigOld = old.Width; }
                            list[list.IndexOf(old)] = tex;
                            touched.Add(y);
                        }
                    }
                    else
                    {
                        var was = it.was is { Length: > 0 } ? ytds.FirstOrDefault(y => Has(y, it.was) != null) : null;
                        var fmt = embedded.TryGetValue(it.name, out var f0) ? f0.Format
                            : was != null ? Has(was, it.was).Format
                            : it.was is { Length: > 0 } && embedded.TryGetValue(it.was, out var f1) ? f1.Format
                            : (it.slot ?? "").Contains("bump", StringComparison.OrdinalIgnoreCase) ? TextureFormat.D3DFMT_ATI2 : TextureFormat.D3DFMT_DXT5;
                        if (fmt == TextureFormat.D3DFMT_DXT1 && !embedded.ContainsKey(it.name)) fmt = TextureFormat.D3DFMT_DXT5;   // das neue Bild kann durchsichtig sein
                        var tex = GtaBackend.Textures.BuildTexture(img, name, fmt, keepFormatFromDds: false);
                        var to = it.embedded || embedded.ContainsKey(it.name) || (was == null && it.was is { Length: > 0 } && embedded.ContainsKey(it.was)) ? null : was ?? ytds.FirstOrDefault(y => Ytd(y) != null);
                        if (to != null) { open[to].list.Add(tex); touched.Add(to); }
                        else embed[it.name] = tex;
                    }
                    Textures.Add(name);
                }
                catch (Exception ex) { Warnings.Add($"Die Textur „{it.name}“ konnte nicht übernommen werden: {ex.Message}"); Program.Log(ex.ToString()); }
            }
            foreach (var y in touched)
            {
                GtaBackend.Textures.Write(open[y].c, open[y].list, backupDir);
                Changed.Add(y.Replace('\\', '/'));
            }
            // Eingebettete Texturen, die Sollumz nicht wiedererkannt und deshalb weggelassen hat, gehören weiter ins Modell
            foreach (var (name, t) in embedded) embed.TryAdd(name, t);
            if (embed.Count > 0) foreach (var file in models) Embed(file, embed);
        }
        finally { GtaBackend.Textures.TryDelete(folder); }
    }

    /// <summary>Texturen in jedes Material-Paket des Modells legen, das sie benutzt, und die Namensverweise darauf umhängen.</summary>
    static void Embed(string file, Dictionary<string, Texture> tex)
    {
        var c = GtaBackend.Textures.Open(file);
        bool any = false;
        foreach (var sg in c.ShaderGroups)
        {
            var refs = (sg.Shaders?.data_items ?? Array.Empty<ShaderFX>()).Where(s => s?.ParametersList?.Parameters != null)
                .SelectMany(s => s.ParametersList.Parameters).Where(p => p.Data is TextureBase b && b is not Texture && b.Name != null && tex.ContainsKey(b.Name)).ToList();
            if (refs.Count == 0) continue;
            var list = (sg.TextureDictionary?.Textures?.data_items ?? Array.Empty<Texture>()).Where(t => t != null).ToList();
            foreach (var g in refs.GroupBy(p => ((TextureBase)p.Data).Name.ToLowerInvariant()).ToList())
            {
                var t = tex[g.Key];
                list.RemoveAll(x => string.Equals(x.Name, t.Name, StringComparison.OrdinalIgnoreCase));
                list.Add(t);
                foreach (var p in g) p.Data = t;
            }
            sg.TextureDictionary ??= new TextureDictionary();
            sg.TextureDictionary.BuildFromTextureList(list);
            any = true;
        }
        if (any) File.WriteAllBytes(file, c.Save());   // Sicherung gibt es schon vom Übernehmen des Modells
    }

    /// <summary>
    /// Farbtexturen, die das Modell nennt, die in dieser .ytd aber anders heißen: Bei Kleidung steht im Modell immer Variante a,
    /// das Spiel setzt beim Anziehen das Bild der gewählten Variante ein.
    /// </summary>
    public static Dictionary<string, string> VariantNames(string model, string ytd)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var have = GtaBackend.Textures.TexList(GtaBackend.Textures.Open(ytd));
            var first = have.FirstOrDefault(t => LiveEdit.IsColorName(t.Name)) ?? have.FirstOrDefault();
            if (first == null) return map;
            foreach (var sg in GtaBackend.Textures.Open(model).ShaderGroups)
                foreach (var sh in sg.Shaders?.data_items ?? Array.Empty<ShaderFX>())
                {
                    var ps = sh?.ParametersList;
                    if (ps?.Parameters == null || ps.Hashes == null) continue;
                    for (int i = 0; i < ps.Parameters.Length && i < ps.Hashes.Length; i++)
                        if ((uint)ps.Hashes[i] == ShaderUpgrade.Diffuse && ps.Parameters[i].Data is TextureBase b && b is not Texture && b.Name != null
                            && !have.Any(t => string.Equals(t.Name, b.Name, StringComparison.OrdinalIgnoreCase))) map[b.Name] = first.Name;
                }
        }
        catch (Exception ex) { Program.Log($"Varianten-Namen: {ex.Message}"); }
        return map;
    }
}
