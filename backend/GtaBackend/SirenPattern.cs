using System.Globalization;
using System.Xml.Linq;

namespace GtaBackend;

/// <summary>
/// Blinkmuster (carcols.meta → Sirens) Licht für Licht lesen und schreiben.
/// Geschrieben wird nur, was sich wirklich geändert hat – gekaufte oder von Hand gebaute Muster behalten alle übrigen Werte.
/// Richtung: flashiness/delta im Bogenmaß, 0 = nach vorne, 90° = links, 180° = hinten, 270° = rechts (so macht es GTA selbst).
/// </summary>
public static partial class Emergency
{
    public class SirenLight
    {
        public int N { get; set; }
        public string Color { get; set; }     // #rrggbb
        public string Seq { get; set; }       // 32 × 0/1, ein Zeichen je Takt
        public int Flashes { get; set; } = 1; // Blitze je Takt (multiples)
        public float Dir { get; set; }        // Grad
        public bool Round { get; set; }       // aus jeder Richtung zu sehen (faceCamera)
        public bool Rotate { get; set; }
        public float Speed { get; set; }      // Drehtempo
        public float Size { get; set; }
        public float Glow { get; set; }
        public bool Light { get; set; }       // beleuchtet die Umgebung
    }

    public class SirenPattern
    {
        // Base und Preset gibt nur die Oberfläche vor, beim Lesen bleiben sie leer
        public string Base { get; set; }             // new = neu anlegen · keep = vorhandenes ändern · gta:N = GTA-Muster als Grundlage
        public string Preset { get; set; }         // für die Anzeige im Tool: Farben|Muster|wigwag
        public int Bpm { get; set; } = 200;
        public string HeadL { get; set; }
        public string HeadR { get; set; }
        public string TailL { get; set; }
        public string TailR { get; set; }
        public List<SirenLight> Lights { get; set; } = new();
    }

    const int MaxLights = 20;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static string Raw(XElement e, params string[] path)
    {
        foreach (var p in path) e = El(e, p);
        return (e?.Attribute("value")?.Value ?? e?.Value)?.Trim() ?? "";
    }
    static float ValF(XElement e, params string[] path) => float.TryParse(Raw(e, path), NumberStyles.Float, Inv, out var f) && float.IsFinite(f) ? f : 0;
    static bool Yes(XElement e, params string[] path) => Raw(e, path).Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Zahlen stehen je nach Datei als 4294967295, -1 oder 0xFFFFFFFF da.</summary>
    static uint Bits(string s)
    {
        s = (s ?? "").Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return uint.TryParse(s[2..], NumberStyles.HexNumber, Inv, out var h) ? h : 0;
        return long.TryParse(s, NumberStyles.Integer, Inv, out var l) ? unchecked((uint)l) : 0;
    }
    static string Seq(uint v) => Convert.ToString(v, 2).PadLeft(32, '0');
    static uint Seq(string s) => s is { Length: 32 } && s.All(c => c is '0' or '1') ? Convert.ToUInt32(s, 2) : throw new UserError("Ein Blinkmuster hat nicht genau 32 Takte.");
    static float Deg(float rad) { var d = rad * 180 / MathF.PI % 360; return MathF.Round(d < 0 ? d + 360 : d) % 360; }

    static SirenLight ReadLight(XElement i, int n) => new()
    {
        N = n, Color = $"#{Bits(Raw(i, "color")) & 0xFFFFFF:x6}",
        Seq = Seq(Yes(i, "flash") || Yes(i, "rotate") ? Bits(Raw(i, "flashiness", "sequencer")) : uint.MaxValue),
        Flashes = Math.Clamp((int)ValF(i, "flashiness", "multiples"), 1, 8), Dir = Deg(ValF(i, "flashiness", "delta")), Round = Yes(i, "corona", "faceCamera"),
        Rotate = Yes(i, "rotate"), Speed = ValF(i, "rotation", "speed"), Size = ValF(i, "corona", "size"), Glow = ValF(i, "corona", "intensity"), Light = Yes(i, "light"),
    };

    static SirenPattern ReadPattern(XElement item) => item == null ? null : new SirenPattern
    {
        Bpm = (int)ValF(item, "sequencerBpm"),
        HeadL = Seq(Bits(Raw(item, "leftHeadLight", "sequencer"))), HeadR = Seq(Bits(Raw(item, "rightHeadLight", "sequencer"))),
        TailL = Seq(Bits(Raw(item, "leftTailLight", "sequencer"))), TailR = Seq(Bits(Raw(item, "rightTailLight", "sequencer"))),
        Lights = Items(item, "sirens").Take(MaxLights).Select((l, k) => ReadLight(l, k + 1)).ToList(),
    };

    static XElement NewLight() => new("Item",
        new XElement("rotation", V("delta", 0), V("start", 0), V("speed", 0), V("sequencer", uint.MaxValue), V("multiples", 1), V("direction", true), V("syncToBpm", true)),
        new XElement("flashiness", V("delta", 0), V("start", 0), V("speed", 0), V("sequencer", 0), V("multiples", 1), V("direction", true), V("syncToBpm", true)),
        new XElement("corona", V("intensity", 50), V("size", 0.8), V("pull", 0.15), V("faceCamera", false)),
        V("color", "0xFF0A0AFF"), V("intensity", 1), V("lightGroup", 0), V("rotate", false), V("scale", true), V("scaleFactor", 2), V("flash", true),
        V("light", false), V("spotLight", true), V("castShadows", false));

    static XElement NewSiren() => new("Item",
        V("id", 0), new XElement("name", TagPrefix),
        V("timeMultiplier", 1), V("lightFalloffMax", 10), V("lightFalloffExponent", 10),
        V("lightInnerConeAngle", 2.29061), V("lightOuterConeAngle", 70), V("lightOffset", 0),
        new XElement("textureName", "VehicleLight_sirenlight"),
        V("sequencerBpm", 200),
        new XElement("leftHeadLight", V("sequencer", 0)), new XElement("rightHeadLight", V("sequencer", 0)),
        new XElement("leftTailLight", V("sequencer", 0)), new XElement("rightTailLight", V("sequencer", 0)),
        V("leftHeadLightMultiples", 1), V("rightHeadLightMultiples", 1), V("leftTailLightMultiples", 1), V("rightTailLightMultiples", 1),
        V("useRealLights", true),
        new XElement("sirens", new XAttribute("itemType", "sirenLight")));

    static void Put(XElement e, object value, params string[] path)
    {
        foreach (var p in path[..^1]) { var n = El(e, p); if (n == null) e.Add(n = new XElement(p)); e = n; }
        SetAttr(e, path[^1], value is bool b ? (b ? "true" : "false") : Convert.ToString(value, Inv));
    }

    /// <summary>Muster in einen Eintrag schreiben; unveränderte Werte bleiben genau so stehen, wie sie waren.</summary>
    static void WritePattern(XElement item, SirenPattern p)
    {
        var old = ReadPattern(item);
        if (p.Bpm is < 1 or > 5000) throw new UserError("Das Tempo muss zwischen 1 und 5000 liegen.");
        if (p.Bpm != old.Bpm) Put(item, p.Bpm, "sequencerBpm");
        void Car(string was, string now, string name) { if (now != null && now != was) Put(item, Seq(now), name, "sequencer"); }
        Car(old.HeadL, p.HeadL, "leftHeadLight"); Car(old.HeadR, p.HeadR, "rightHeadLight"); Car(old.TailL, p.TailL, "leftTailLight"); Car(old.TailR, p.TailR, "rightTailLight");
        var list = El(item, "sirens");
        if (list == null) item.Add(list = new XElement("sirens", new XAttribute("itemType", "sirenLight")));
        foreach (var l in p.Lights.OrderBy(l => l.N))
        {
            if (l.N is < 1 or > MaxLights) throw new UserError($"GTA kennt nur {MaxLights} Blaulichter – Nummer {l.N} geht nicht.");
            while (list.Elements("Item").Count() < l.N) list.Add(NewLight());
            var i = list.Elements("Item").ElementAt(l.N - 1); var was = ReadLight(i, l.N);
            if (l.Color != null && !l.Color.Equals(was.Color, StringComparison.OrdinalIgnoreCase))
            {
                if (l.Color.Length != 7 || !uint.TryParse(l.Color[1..], NumberStyles.HexNumber, Inv, out var rgb)) throw new UserError($"Farbe „{l.Color}“ ist ungültig.");
                Put(i, $"0x{0xFF000000 | rgb:X8}", "color");
            }
            if (l.Seq != null && l.Seq != was.Seq) { Put(i, Seq(l.Seq), "flashiness", "sequencer"); if (!l.Rotate) Put(i, true, "flash"); }
            if (l.Flashes != was.Flashes) Put(i, Math.Clamp(l.Flashes, 1, 8), "flashiness", "multiples");
            if (l.Dir != was.Dir) { Put(i, Math.Round(l.Dir * Math.PI / 180, 6), "flashiness", "delta"); Put(i, 0, "flashiness", "start"); Put(i, 0, "flashiness", "speed"); }
            if (l.Round != was.Round) Put(i, l.Round, "corona", "faceCamera");
            if (l.Rotate != was.Rotate) { Put(i, l.Rotate, "rotate"); Put(i, !l.Rotate, "flash"); }
            if (l.Speed != was.Speed) Put(i, l.Speed, "rotation", "speed");
            if (l.Size != was.Size) Put(i, Math.Clamp(l.Size, 0, 10), "corona", "size");
            if (l.Glow != was.Glow) Put(i, Math.Clamp(l.Glow, 0, 500), "corona", "intensity");
            if (l.Light != was.Light) Put(i, l.Light, "light");
        }
    }

    // ---- GTA-eigene Muster (Nummern 0–20) als Vorlage

    static readonly Dictionary<int, string> GtaNames = new()
    {
        [1] = "Polizei & Sheriff", [2] = "Polizei Interceptor", [3] = "FBI (alt)", [4] = "Krankenwagen", [5] = "Polizei-Transporter", [6] = "Polizei-Motorrad", [7] = "Feuerwehr",
        [8] = "Polizei (alte Drehlichter)", [9] = "Gelbe Rundumleuchten", [10] = "Gelber Lichtbalken", [11] = "Nebelscheinwerfer (Dauerlicht)", [12] = "FBI", [13] = "Polizei mit zwei Lichtbalken",
        [14] = "Polizei-Panzerwagen", [15] = "Festival-Bus (bunt)", [16] = "Lichtbalken Standard", [17] = "Drehlichter Rot/Blau", [18] = "Drehlichter schnell", [19] = "Drehlichter schnell 2", [20] = "Motorrad-Lichtbalken",
    };

    public static object SirenLibrary(string gtaPath, string cacheFile, string vanillaCache)
    {
        var all = GtaVehicles.Sirens(gtaPath, cacheFile, vanillaCache, true);
        return new { patterns = all.Where(s => GtaNames.ContainsKey(s.Key)).OrderBy(s => s.Key).Select(s => new { id = s.Key, name = GtaNames[s.Key], siren = ReadPattern(XElement.Parse(s.Value)) }).ToList() };
    }
}
