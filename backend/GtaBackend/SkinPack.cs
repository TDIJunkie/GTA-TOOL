using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace GtaBackend;

/// <summary>
/// Pakete des Tattoo Studios (tattoo) und des Hair Studios (hair).
/// Ein Eintrag ist ein Bild auf der Haut: Tattoo, Bart, Augenbrauen oder Haaransatz. Er kommt entweder neu dazu (Addon, eigene Overlay-Sammlung)
/// oder ersetzt ein Original (gleicher Dateiname). Frisuren als 3D-Modell laufen über die Kleidung (Clothing).
/// Die Notizdatei mit allen Reglern liegt im Paket und macht es wieder bearbeitbar.
/// </summary>
public static class SkinPack
{
    static readonly UTF8Encoding Utf8 = new(false);
    public static string NotesName(string kind) => kind == "hair" ? "gtatool_haare.json" : "gtatool_tattoos.json";
    static string Folder(string kind) => kind == "hair" ? "haare" : "tattoo";
    public const string TattooLua = "tattoo_test.lua", HairLua = "haare_test.lua";
    static string Stream(string s) => Path.Combine(s, "stream");
    static string Images(string s, string kind) => Path.Combine(s, Folder(kind));
    static string Baked(string s, string kind, string id) => Path.Combine(Images(s, kind), "fertig", id + ".png");

    static JsonObject Notes(string s, string kind)
    {
        var f = Path.Combine(s, NotesName(kind));
        try { if (File.Exists(f)) return JsonNode.Parse(File.ReadAllText(f)) as JsonObject ?? new(); } catch { /* beschädigt: neu anfangen */ }
        return new();
    }
    static string Id(string id) => Regex.IsMatch(id ?? "", "^[a-z0-9_]{1,40}$") ? id : throw new UserError("Ungültiger Eintrag.");
    static string S(JsonNode n, string k) => n?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static float F(JsonNode n, string k) { try { var f = n?[k]?.GetValue<double>() ?? 0; return double.IsFinite(f) ? (float)f : 0; } catch { return 0; } }

    // ================================================================ Öffnen, speichern

    /// <summary>Nach dem Öffnen eines Pakets: eigene Notizen übernehmen oder fremde Overlay-Dateien in Einträge umwandeln.</summary>
    public static object Import(string sessionDir, string kind, List<string> paths, string gtaCache)
    {
        var warnings = new List<string>(); var dirs = new List<string>();
        if (Session.FindOriginal(sessionDir)?.Dir is { } o) dirs.Add(o);
        else dirs.AddRange(paths.Where(Directory.Exists));
        var files = dirs.SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)).Concat(paths.Where(File.Exists)).ToList();
        var own = files.FirstOrDefault(f => Path.GetFileName(f).Equals(NotesName(kind), StringComparison.OrdinalIgnoreCase));
        if (own != null)
        {
            File.Copy(own, Path.Combine(sessionDir, NotesName(kind)), true);
            var src = Path.Combine(Path.GetDirectoryName(own)!, Folder(kind));
            if (Directory.Exists(src)) foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)) { var t = Path.Combine(Images(sessionDir, kind), Path.GetRelativePath(src, f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(f, t, true); }
            return new { notes = Notes(sessionDir, kind), warnings };
        }
        var notes = new JsonObject(); var items = new JsonArray(); int n = 0;
        var ytds = files.Where(f => f.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase)).Concat(Directory.Exists(Stream(sessionDir)) ? Directory.GetFiles(Stream(sessionDir), "*.ytd") : Array.Empty<string>())
            .GroupBy(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Last());
        Directory.CreateDirectory(Images(sessionDir, kind));
        var pics = new Dictionary<string, string>();
        string Picture(string txd, string tex)
        {
            var key = $"{txd}|{tex}".ToLowerInvariant(); if (pics.TryGetValue(key, out var p)) return p;
            if (!ytds.TryGetValue(txd.ToLowerInvariant(), out var file)) return pics[key] = null;
            try
            {
                var y = new YtdFile(); y.Load(File.ReadAllBytes(file)); var all = y.TextureDict?.Textures?.data_items; if (all == null || all.Length == 0) return pics[key] = null;
                var t = all.FirstOrDefault(x => x.Name.Equals(tex, StringComparison.OrdinalIgnoreCase)) ?? all[0];
                var name = $"import_{++n:000}.png"; Skin.WritePng(t, Path.Combine(Images(sessionDir, kind), name)); return pics[key] = name;
            }
            catch (Exception ex) { warnings.Add($"{Path.GetFileName(file)} konnte nicht gelesen werden: {ex.Message}"); return pics[key] = null; }
        }
        static JsonObject Spot(Skin.Preset p) => p == null ? null : new() { ["x"] = p.X, ["y"] = p.Y, ["w"] = p.W, ["h"] = p.H, ["r"] = p.R };
        var used = new HashSet<string>(); int k = 0;
        foreach (var x in files.Where(f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            var text = File.ReadAllText(x); if (!text.Contains("<PedDecorationCollection")) continue;
            var coll = Path.GetFileNameWithoutExtension(x); notes["coll"] ??= coll;
            foreach (var g in Skin.ParseOverlays(text, coll).GroupBy(p => (p.Txd.ToLowerInvariant(), p.Tex.ToLowerInvariant(), p.Zone, Regex.Replace(p.Name.ToLowerInvariant(), "_[mf]$", ""))))
            {
                var m = g.FirstOrDefault(p => p.Gender != "f"); var f = g.FirstOrDefault(p => p.Gender != "m"); var a = g.First();
                var pic = Picture(a.Txd, a.Tex); used.Add(a.Txd.ToLowerInvariant());
                if (pic == null) { warnings.Add($"{a.Name}: Die Textur {a.Txd}.ytd fehlt im Paket."); continue; }
                bool scalp = a.Zone == "ZONE_HEAD" && Math.Abs(a.W) >= 0.55f && Math.Abs(a.H) >= 0.45f;
                items.Add(new JsonObject
                {
                    ["id"] = $"e{++k:000}", ["kind"] = kind == "hair" ? "scalp" : "tattoo", ["label"] = Regex.Replace(a.Name, "_[MFmf]$", ""), ["zone"] = a.Zone, ["type"] = a.Type,
                    ["m"] = Spot(m), ["f"] = Spot(f), ["same"] = false, ["scalp"] = scalp,
                    ["orig"] = new JsonObject { ["coll"] = coll, ["m"] = m?.Name, ["f"] = f?.Name, ["txd"] = a.Txd, ["tex"] = a.Tex },
                    ["layers"] = new JsonArray(new JsonObject { ["t"] = "img", ["file"] = pic, ["x"] = 0.5, ["y"] = 0.5, ["s"] = 1, ["r"] = 0 }),
                });
            }
        }
        // Dateien, die ein Original ersetzen (Name aus GTA)
        foreach (var (name, file) in ytds.Where(y => !used.Contains(y.Key)))
        {
            var what = Skin.GtaKind(gtaCache, name); if (what == null || (kind == "hair") == (what is "tattoo")) continue;
            var pic = Picture(name, name); if (pic == null) continue;
            items.Add(new JsonObject { ["id"] = $"e{++k:000}", ["kind"] = what, ["label"] = name, ["replace"] = name, ["layers"] = new JsonArray(new JsonObject { ["t"] = "img", ["file"] = pic, ["x"] = 0.5, ["y"] = 0.5, ["s"] = 1, ["r"] = 0 }) });
        }
        notes["items"] = items; Save(sessionDir, kind, notes.ToJsonString());
        return new { notes, warnings };
    }

    public static object Save(string sessionDir, string kind, string json)
    {
        var f = Path.Combine(sessionDir, NotesName(kind)); JsonNode.Parse(json);
        File.WriteAllText(f + ".neu", json, Utf8); File.Move(f + ".neu", f, true);
        return new { ok = true };
    }

    // ================================================================ Export

    class Entry { public JsonNode N; public string Id, Kind, Coll, Txd, Tex, Label, Replace; public bool Hair; public int Cost; public Skin.Preset M, F; public string Source; }

    static List<Entry> Entries(string sessionDir, string kind, JsonObject notes, List<string> warnings)
    {
        var list = new List<Entry>(); var coll = Skin.Collection(S(notes, "coll") ?? (kind == "hair" ? "meine_haare" : "meine_tattoos")); var stem = coll[..^9];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in notes["items"] as JsonArray ?? new JsonArray())
        {
            var id = Id(S(n, "id")); var orig = n["orig"]; var label = (S(n, "label") ?? id).Trim(); if (label.Length == 0) label = id;
            var e = new Entry { N = n, Id = id, Kind = S(n, "kind") ?? "tattoo", Label = label, Cost = (int)F(n, "cost"), Source = Baked(sessionDir, kind, id) };
            if (!File.Exists(e.Source)) throw new UserError($"Das Bild von „{label}“ fehlt. Bitte den Eintrag einmal anklicken und erneut exportieren.");
            var r = S(n, "replace");
            if (!string.IsNullOrEmpty(r))
            {
                if (!Regex.IsMatch(r, "^[A-Za-z0-9_-]+$")) throw new UserError("Ungültiger Name des Originals.");
                e.Replace = r.ToLowerInvariant();
                if (!replaced.Add(e.Replace)) throw new UserError($"Zwei Einträge ersetzen dasselbe Original ({r}). Bitte bei „{label}“ ein anderes wählen.");
                list.Add(e); continue;
            }
            e.Coll = S(orig, "coll") ?? coll; e.Hair = e.Kind == "scalp" || n["scalp"] is JsonValue sv && sv.TryGetValue<bool>(out var sb) && sb;
            var word = Regex.Replace(label.ToLowerInvariant().Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss"), "[^a-z0-9]+", "_").Trim('_');
            if (word.Length > 24) word = word[..24].Trim('_');
            var name = S(orig, "txd")?.ToLowerInvariant() ?? $"{stem}_{(word.Length > 0 ? word : id)}"; var free = name;
            for (int i = 2; !names.Add($"{free}|{S(orig, "tex")}"); i++) free = $"{name}_{i}";
            e.Txd = free; e.Tex = S(orig, "tex") ?? free;
            Skin.Preset P(string g)
            {
                if (n[g] is not JsonObject o) return null;
                var p = new Skin.Preset { Coll = e.Coll, Name = S(orig, g) ?? $"{free}_{g.ToUpperInvariant()}", Txd = e.Txd, Tex = e.Tex, Zone = S(n, "zone") ?? "ZONE_TORSO", Type = S(n, "type") ?? "TYPE_TATTOO", Gender = g, X = F(o, "x"), Y = F(o, "y"), W = F(o, "w"), H = F(o, "h"), R = F(o, "r") };
                if (!Skin.Zones.Contains(p.Zone)) throw new UserError($"„{label}“ hat keinen gültigen Platz am Körper.");
                if (Math.Abs(p.W) < 0.002f || Math.Abs(p.H) < 0.002f) throw new UserError($"„{label}“ ist zu klein.");
                return p;
            }
            e.M = P("m"); e.F = P("f");
            if (e.M == null && e.F == null) { warnings.Add($"„{label}“ ist weder für Männer noch für Frauen eingeschaltet und fehlt deshalb im Paket."); continue; }
            list.Add(e);
        }
        return list;
    }

    public static object Export(string sessionDir, string outDir, string resourceName, string kind, bool testCommand, string gtaPath = null, string cacheFile = null)
    {
        var notes = Notes(sessionDir, kind); var warnings = new List<string>(); var list = Entries(sessionDir, kind, notes, warnings);
        var clothes = kind == "hair" ? Clothing.Items(sessionDir) : new List<Clothing.Item>();
        if (list.Count + clothes.Count == 0) throw new UserError(kind == "hair" ? "Es ist noch keine Frisur und kein Bart da." : "Es ist noch kein Tattoo da.");
        var rn = ExportMerge.ResName(string.IsNullOrWhiteSpace(resourceName) ? kind == "hair" ? "haare" : "tattoos" : resourceName); var res = Path.Combine(outDir, rn);
        // Bilder zuerst fertig umwandeln: Geht dabei etwas schief, bleibt am Ziel alles, wie es ist
        var tmp = Textures.TempDir();
        try
        {
            var made = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); int n = 0;
            foreach (var g in list.GroupBy(e => e.Replace ?? e.Txd, StringComparer.OrdinalIgnoreCase))
            {
                Program.Progress($"Texturen werden erstellt ({++n}) …", 10 + 70 * n / Math.Max(1, list.Count));
                var name = g.Key.ToLowerInvariant(); var file = Path.Combine(tmp, name + ".ytd");
                if (g.First().Replace != null) Skin.WriteReplace(gtaPath, cacheFile, g.First().Source, name, file);
                else if (g.Count() == 1 && (g.First().Replace != null || g.First().Tex.Equals(name, StringComparison.OrdinalIgnoreCase))) Skin.WriteYtd(g.First().Source, name, file);
                else
                {
                    // mehrere Bilder in einer Datei (fremde Pakete)
                    var t = g.Select(e => { var x = Textures.BuildTexture(e.Source, e.Tex, TextureFormat.D3DFMT_DXT5, false); return x; }).ToList();
                    var d = new TextureDictionary(); d.BuildFromTextureList(t); File.WriteAllBytes(file, new YtdFile { TextureDict = d }.Save());
                }
                made[name] = file;
            }
            JsonArray clothWarnings = null; var fx = new StringBuilder();
            if (clothes.Count > 0)
            {
                var r = JsonSerializer.SerializeToNode(Clothing.Export(sessionDir, outDir, rn), Program.JsonOpts); clothWarnings = r["warnings"] as JsonArray;
                fx.Append(File.ReadAllText(Path.Combine(res, "fxmanifest.lua")).Replace("– Kleidung, erstellt", "– Haare, erstellt"));
            }
            else
            {
                if (Directory.Exists(res) && Directory.EnumerateFileSystemEntries(res).Any())
                {
                    if (!File.Exists(Path.Combine(res, "fxmanifest.lua"))) throw new UserError($"{res} existiert schon und ist keine FiveM-Resource.");
                    Directory.Delete(res, true);
                }
                fx.Append($"fx_version 'cerulean'\ngame 'gta5'\n\nauthor 'GTA Tool'\ndescription '{rn} – {(kind == "hair" ? "Haare" : "Tattoos")}, erstellt mit dem GTA Tool'\nversion '1.0.0'\n");
            }
            var stream = Path.Combine(res, "stream"); Directory.CreateDirectory(stream);
            foreach (var (name, file) in made) File.Copy(file, Path.Combine(stream, name + ".ytd"), true);
            var addons = list.Where(e => e.Replace == null).ToList(); var all = new List<(Skin.Preset p, int cost, bool hair)>();
            var metas = new List<string>();
            foreach (var g in addons.GroupBy(e => e.Coll))
            {
                var ps = g.SelectMany(e => new[] { (p: e.M, e.Cost, e.Hair), (p: e.F, e.Cost, e.Hair) }).Where(x => x.p != null).ToList(); all.AddRange(ps.Select(x => (x.p, x.Cost, x.Hair)));
                File.WriteAllText(Path.Combine(res, g.Key + ".xml"), Skin.OverlayXml(ps.Select(x => x.p)), Utf8); metas.Add(g.Key + ".xml");
            }
            if (addons.Count > 0)
            {
                // ein Eintrag je Sammlung, alle in einer Datei
                var shops = addons.GroupBy(e => e.Coll).Select(g => Skin.ShopXml(g.Key, all.Where(x => x.p.Coll == g.Key))).ToList();
                var body = string.Concat(shops.Select(x => Regex.Match(x, @"<TattooShopItems>\r?\n(.*?)  </TattooShopItems>", RegexOptions.Singleline).Groups[1].Value));
                File.WriteAllText(Path.Combine(res, "shop_tattoo.meta"), $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<TattooShopItemArray>\r\n  <TattooShopItems>\r\n{body}  </TattooShopItems>\r\n</TattooShopItemArray>\r\n", Utf8);
                fx.Append("\nfiles {\n" + string.Concat(metas.Append("shop_tattoo.meta").Select(m => $"    '{m}',\n")) + "}\n\n");
                foreach (var m in metas) fx.Append($"data_file 'PED_OVERLAY_FILE' '{m}'\n");
                fx.Append("data_file 'TATTOO_SHOP_DLC_FILE' 'shop_tattoo.meta'\n");
                Connect(res, addons);
            }
            if (testCommand)
            {
                var lua = kind == "hair" ? HairLua : TattooLua;
                File.WriteAllText(Path.Combine(res, lua), kind == "hair" ? HairTest(notes, list, clothes) : TattooTest(addons), Utf8); fx.Append($"\nclient_script '{lua}'\n");
            }
            File.WriteAllText(Path.Combine(res, "fxmanifest.lua"), fx.ToString().Replace("\r\n", "\n"), Utf8);
            // Regler und Bilder zum Weiterbearbeiten (werden nicht an die Spieler geschickt)
            File.WriteAllText(Path.Combine(res, NotesName(kind)), notes.ToJsonString(), Utf8);
            if (Directory.Exists(Images(sessionDir, kind)))
                foreach (var f in Directory.EnumerateFiles(Images(sessionDir, kind), "*", SearchOption.AllDirectories)) { var t = Path.Combine(res, Folder(kind), Path.GetRelativePath(Images(sessionDir, kind), f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(f, t, true); }
            // Gegenprobe
            foreach (var m in metas) if (Skin.ParseOverlays(File.ReadAllText(Path.Combine(res, m)), "x").Count != all.Count(x => x.p.Coll + ".xml" == m)) throw new UserError($"{m} ist nicht vollständig. Bitte noch einmal exportieren.");
            foreach (var e in addons) if (!File.Exists(Path.Combine(stream, e.Txd.ToLowerInvariant() + ".ytd"))) throw new UserError($"Die Textur zu „{e.Label}“ fehlt im Paket.");
            if (addons.Count > 0) XDocument.Load(Path.Combine(res, "shop_tattoo.meta"));
            ReadMe(res, rn, kind, list, clothes, testCommand);
            foreach (var w in clothWarnings ?? new JsonArray()) warnings.Add(w!.GetValue<string>());
            return new { folder = res, addons = addons.Count, replaced = list.Count - addons.Count, hairs = clothes.Count, warnings };
        }
        finally { Textures.TryDelete(tmp); }
    }

    /// <summary>Fertige Listen für die gängigen Tattoo-Scripte.</summary>
    static void Connect(string res, List<Entry> addons)
    {
        var dir = Path.Combine(res, "anbindung"); Directory.CreateDirectory(dir);
        static string L(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        var json = new JsonArray(); var lua = new StringBuilder("-- Zeilen für illenium-appearance / fivem-appearance: in shared/tattoos.lua in den passenden Bereich einfügen\n");
        foreach (var z in addons.GroupBy(e => (e.M ?? e.F).Zone))
        {
            lua.Append($"\n-- Bereich {z.Key}\n");
            foreach (var e in z)
            {
                lua.Append($"{{ name = {L(e.Txd)}, label = {L(e.Label)}, hashMale = {L(e.M?.Name ?? "")}, hashFemale = {L(e.F?.Name ?? "")}, zone = {L(z.Key)}, collection = {L(e.Coll)} }},\n");
                json.Add(new JsonObject { ["name"] = e.Txd, ["label"] = e.Label, ["collection"] = e.Coll, ["hashMale"] = e.M?.Name ?? "", ["hashFemale"] = e.F?.Name ?? "", ["zone"] = z.Key, ["price"] = e.Cost });
            }
        }
        File.WriteAllText(Path.Combine(dir, "illenium-appearance.lua.txt"), lua.ToString(), Utf8);
        File.WriteAllText(Path.Combine(dir, "tattoos.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), Utf8);
    }

    static string Lit(string s) => "'" + (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", " ").Replace("\r", "") + "'";
    static string Rows(IEnumerable<Entry> list) => string.Concat(list.Select(e => $"    {{ name = {Lit(e.Label)}, coll = {Lit(e.Coll)}, m = {(e.M == null ? "nil" : Lit(e.M.Name))}, f = {(e.F == null ? "nil" : Lit(e.F.Name))} }},\n"));

    static string TattooTest(List<Entry> addons) => $$"""
-- Erstellt mit dem GTA Tool. Nur zum Testen: /tattoo zeigt die Liste, /tattoo 1 schaltet Tattoo 1 an oder aus, /tattoo alle, /tattoo weg
-- Der Befehl zeigt nur die Tattoos aus diesem Paket und speichert nichts.
local liste = {
{{Rows(addons)}}}
local an = {}

local function sage(text) TriggerEvent('chat:addMessage', { args = { 'Tattoo', text } }) end

local function zeichnen()
    local ped = PlayerPedId()
    local frau = GetEntityModel(ped) == `mp_f_freemode_01`
    ClearPedDecorations(ped)
    for i, t in ipairs(liste) do
        local name = frau and t.f or (not frau and t.m)
        if an[i] and name then AddPedDecorationFromHashes(ped, GetHashKey(t.coll), GetHashKey(name)) end
    end
end

RegisterCommand('tattoo', function(_, args)
    local a = args[1] and args[1]:lower()
    if not a then
        for i, t in ipairs(liste) do sage(i .. '  ' .. t.name .. (an[i] and '  (an)' or '')) end
        return
    end
    if a == 'weg' then an = {}
    elseif a == 'alle' then for i in ipairs(liste) do an[i] = true end
    elseif liste[tonumber(a) or 0] then an[tonumber(a)] = not an[tonumber(a)] or nil
    else return sage('Diese Nummer gibt es nicht.') end
    zeichnen()
end, false)

""";

    static string HairTest(JsonObject notes, List<Entry> list, List<Clothing.Item> clothes)
    {
        var hair = string.Concat(clothes.Where(c => c.Ped != null && c.Comp is "hair" or "berd").Select(c => $"    {{ ped = {Lit(c.Ped)}, comp = {(c.Comp == "hair" ? 2 : 1)}, coll = {Lit(c.Coll ?? "")}, nr = {c.Index}, texturen = {Math.Max(1, c.Textures.Count)} }},\n"));
        var face = string.Concat(list.Where(e => e.Replace != null && e.N["slot"] != null).Select(e => $"    {{ name = {Lit(e.Label)}, art = {(e.Kind == "brow" ? 2 : 1)}, nr = {(int)F(e.N, "slot")} }},\n"));
        return $$"""
-- Erstellt mit dem GTA Tool. Nur zum Testen, es wird nichts gespeichert.
-- /frisur 1        Frisur (oder 3D-Bart) Nummer 1 aus diesem Paket, /frisur zeigt die Liste
-- /bart 1          Bart, Augenbrauen oder Haaransatz Nummer 1, /bart zeigt die Liste, /bart weg entfernt alles
-- /haarfarbe 3 5   Haarfarbe und Strähnen (0 bis 63)
local frisuren = {
{{hair}}}
local gesicht = {
{{face}}}
local neu = {
{{Rows(list.Where(e => e.Replace == null))}}}
local farbe, straehne = 1, 1

local function sage(text) TriggerEvent('chat:addMessage', { args = { 'Haare', text } }) end

RegisterCommand('frisur', function(_, args)
    local ped, passend = PlayerPedId(), {}
    for _, f in ipairs(frisuren) do if GetEntityModel(ped) == GetHashKey(f.ped) then passend[#passend + 1] = f end end
    local f = passend[tonumber(args[1] or '') or 0]
    if not f then
        for i, x in ipairs(passend) do sage(i .. '  ' .. (x.comp == 2 and 'Frisur ' or '3D-Bart ') .. x.nr .. '  ' .. x.texturen .. ' Texturen') end
        if #passend == 0 then sage('Für diesen Charakter ist keine Frisur im Paket.') end
        return
    end
    SetPedCollectionComponentVariation(ped, f.comp, f.coll, f.nr, tonumber(args[2] or '') or 0, 0)
    SetPedHairTint(ped, farbe, straehne)
end, false)

RegisterCommand('bart', function(_, args)
    local ped, a = PlayerPedId(), args[1]
    if a == 'weg' then
        ClearPedDecorations(ped) SetPedHeadOverlay(ped, 1, 255, 0.0) SetPedHeadOverlay(ped, 2, 255, 0.0)
        return
    end
    local n = tonumber(a or '') or 0
    if gesicht[n] then
        SetPedHeadOverlay(ped, gesicht[n].art, gesicht[n].nr, 1.0)
        SetPedHeadOverlayColor(ped, gesicht[n].art, 1, farbe, straehne)
    elseif neu[n - #gesicht] then
        local t = neu[n - #gesicht]
        local name = GetEntityModel(ped) == `mp_f_freemode_01` and t.f or t.m
        if name then AddPedDecorationFromHashes(ped, GetHashKey(t.coll), GetHashKey(name)) end
    else
        for i, x in ipairs(gesicht) do sage(i .. '  ' .. x.name) end
        for i, x in ipairs(neu) do sage((i + #gesicht) .. '  ' .. x.name) end
    end
end, false)

RegisterCommand('haarfarbe', function(_, args)
    farbe, straehne = tonumber(args[1] or '') or farbe, tonumber(args[2] or args[1] or '') or straehne
    local ped = PlayerPedId()
    SetPedHairTint(ped, farbe, straehne)
    SetPedHeadOverlayColor(ped, 1, 1, farbe, straehne)
    SetPedHeadOverlayColor(ped, 2, 1, farbe, straehne)
end, false)

""";
    }

    static void ReadMe(string res, string rn, string kind, List<Entry> list, List<Clothing.Item> clothes, bool test)
    {
        var addons = list.Where(e => e.Replace == null).ToList();
        var rd = new StringBuilder($"Resource „{rn}“ – erstellt mit dem GTA Tool am {DateTime.Now:dd.MM.yyyy HH:mm}\n\nInstallation:\n  1. Den Ordner „{rn}“ in den resources-Ordner des Servers kopieren.\n  2. In der server.cfg eintragen:  ensure {rn}\n  3. Server neu starten und GTA neu verbinden (Overlays werden beim Verbinden geladen).\n");
        if (addons.Count > 0)
        {
            rd.Append($"\nNeu dazu ({addons.Count}):\n"); foreach (var e in addons) rd.Append($"  {e.Label}\n      Sammlung {e.Coll}, Mann: {e.M?.Name ?? "–"}, Frau: {e.F?.Name ?? "–"}\n");
            rd.Append("\nDamit Spieler sie im Laden auswählen können, muss dein Tattoo- oder Friseur-Script sie kennen.\nIm Ordner „anbindung“ liegen fertige Listen: illenium-appearance.lua.txt (auch für fivem-appearance) und tattoos.json für andere Scripte.\nIn eigenen Scripten:  AddPedDecorationFromHashes(ped, GetHashKey(sammlung), GetHashKey(name))\n");
        }
        if (list.Count > addons.Count) { rd.Append($"\nErsetzt Originale ({list.Count - addons.Count}):\n"); foreach (var e in list.Where(e => e.Replace != null)) rd.Append($"  {e.Label}  →  {e.Replace}\n"); rd.Append("  Diese erscheinen überall dort, wo sonst das Original zu sehen ist. Dafür ist nichts weiter nötig.\n"); }
        if (clothes.Count > 0) rd.Append($"\nFrisuren und 3D-Bärte: {clothes.Count}\n  Addon-Frisuren stehen im Kleidungsmenü hinter den vorhandenen Frisuren.\n");
        if (test) rd.Append(kind == "hair" ? "\nTest im Spiel (im Chat): /frisur, /bart, /haarfarbe 3 5. Die Befehle kann jeder Spieler nutzen. Für den echten Server bitte ohne Testbefehl exportieren.\n" : "\nTest im Spiel (im Chat): /tattoo zeigt die Liste, /tattoo 1 schaltet Nummer 1 an oder aus. Den Befehl kann jeder Spieler nutzen. Für den echten Server bitte ohne Testbefehl exportieren.\n");
        rd.Append($"\nWeiter bearbeiten: diesen Ordner im {(kind == "hair" ? "Hair" : "Tattoo")} Studio öffnen. {NotesName(kind)} und der Ordner {Folder(kind)} gehören dazu und werden nicht an die Spieler geschickt.\n");
        File.WriteAllText(Path.Combine(res, "LIESMICH.txt"), rd.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(true));
    }
}
