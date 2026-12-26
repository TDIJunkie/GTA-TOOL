using System.Security.Cryptography;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Feste Regeln für Interiors in einem Paket (so sind auch die Original-Interiors von GTA aufgebaut):
///   &lt;name&gt;_milo_.ymap   Platzierung, Kartenname = Dateiname
///   &lt;name&gt;.ybn          Kollision im Raum des Interiors (ohne Position und Drehung), im Archetyp als physicsDictionary eingetragen
///   _manifest.ymf       meldet beides beim Spiel an (siehe PackManifest)
/// Im Live-Editor eingefügte Kollision liegt in der Sitzung als &lt;name&gt;_tool_extra.ybn daneben. Beim Export wird sie in &lt;name&gt;.ybn eingebaut;
/// eine Kopie im Ordner „gta_tool“ (lädt FiveM nicht) hält die Teile nach dem nächsten Öffnen bearbeitbar.
/// </summary>
public static class MloPack
{
    public const string MapSuffix = "_milo_", ExtraSuffix = "_tool_extra", SideDir = "gta_tool";
    /// <summary>Namen aus älteren Fassungen; diese Kollisionen lagen in Weltkoordinaten.</summary>
    const string OldMapSuffix = "_milo", OldCollision = "_col", WorldExtra = "_col_extra";

    internal static Matrix Pose(CEntityDef d) => Matrix.RotationQuaternion(Quaternion.Normalize(new Quaternion(d.rotation.X, d.rotation.Y, d.rotation.Z, d.rotation.W))) * Matrix.Translation(d.position);

    internal static uint H(string name) => JenkHash.GenHash(name.ToLowerInvariant());

    internal static string Base(string file) => Path.GetFileNameWithoutExtension(file).ToLowerInvariant();

    // ------------------------------------------------------------------ Inhalt eines Pakets

    internal class TypeInfo { public string File, Name; public YtypFile Y; public bool Own; }
    internal class MapInfo { public string File, Name; public YmapFile Y; public bool Own; }
    internal class MloInfo
    {
        public string Name; public uint Hash; public TypeInfo Type; public MloArchetype M;
        public bool Tool;                                      // mit diesem Tool gebaut
        public List<(MapInfo map, Matrix pose)> Placed = new();
        public Vector3 Min, Max;                               // alle Räume zusammen
    }

    /// <summary>Alle Definitionen, Karten und Kollisionen eines Ordners (Resource oder Sitzung).</summary>
    internal class Pack
    {
        public string Dir;
        public List<TypeInfo> Types = new();
        public List<MapInfo> Maps = new();
        public List<MloInfo> Mlos = new();
        public Dictionary<uint, string> Collisions = new();    // Name (Hash) → Datei
        public Dictionary<uint, string> TypeOf = new();        // Archetyp → Name der .ytyp in diesem Paket
        public List<string> Unreadable = new();
        public string Collision(string name) => Collisions.TryGetValue(H(name), out var f) ? f : null;
        public bool HasMap(string name) => Maps.Any(m => m.Name == name) || Unreadable.Any(f => Path.GetFileName(f).Equals(name + ".ymap", StringComparison.OrdinalIgnoreCase));
    }

    static readonly string[] NameParts = { "_shell", OldMapSuffix, MapSuffix, OldCollision, WorldExtra, ExtraSuffix, OwnMap.Suffix };

    /// <summary>index: Herkunft der Dateien. Neu angelegte oder im Tool geänderte Dateien gelten als eigene.</summary>
    internal static Pack Read(string dir, IEnumerable<Session.IndexEntry> index)
    {
        var p = new Pack { Dir = dir };
        if (!Directory.Exists(dir)) return p;
        var from = (index ?? Array.Empty<Session.IndexEntry>()).GroupBy(e => e.File, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.Last(), StringComparer.OrdinalIgnoreCase);
        bool Own(string f) => !from.TryGetValue("stream/" + Path.GetFileName(f), out var e) || (e.Hash != null && e.Hash != HashOf(f));
        // „original“ und Ähnliches gibt es nur in der Sitzung, dort liegt alles Wichtige direkt in „stream“
        var files = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        var names = new Dictionary<uint, string>();
        foreach (var f in files)
        {
            var n = Base(f);
            names[JenkHash.GenHash(n)] = n;
            foreach (var part in NameParts) if (n.EndsWith(part) && n.Length > part.Length) names.TryAdd(JenkHash.GenHash(n[..^part.Length]), n[..^part.Length]);
        }
        foreach (var f in files)
            switch (Path.GetExtension(f).ToLowerInvariant())
            {
                case ".ybn": if (!InSide(dir, f)) p.Collisions[JenkHash.GenHash(Base(f))] = f; break;
                case ".ymap":
                    try { p.Maps.Add(new MapInfo { File = f, Name = Base(f), Y = Mlo.LoadYmap(f), Own = Own(f) }); } catch (Exception ex) { p.Unreadable.Add(f); Program.Log($"{f}: {ex.Message}"); }
                    break;
                case ".ytyp":
                    try
                    {
                        var t = new TypeInfo { File = f, Name = Base(f), Y = Mlo.LoadYtyp(f), Own = Own(f) };
                        p.Types.Add(t);
                        var all = t.Y.AllArchetypes ?? Array.Empty<Archetype>();
                        foreach (var a in all) p.TypeOf[a._BaseArchetypeDef.name.Hash] = t.Name;
                        foreach (var m in all.OfType<MloArchetype>())
                        {
                            uint h = m._BaseArchetypeDef.name.Hash;
                            var name = names.TryGetValue(h, out var known) ? known : JenkIndex.TryGetString(h) is { Length: > 0 } s ? s.ToLowerInvariant() : $"hash_{h:X8}";
                            var info = new MloInfo { Name = name, Hash = h, Type = t, M = m, Min = new(float.MaxValue), Max = new(float.MinValue) };
                            info.Tool = all.Any(a => a._BaseArchetypeDef.name.Hash == H(name + "_shell")) && (m.entities ?? Array.Empty<MCEntityDef>()).Any(e => MloCreate.IsToolGuid(e._Data.guid));
                            var rooms = m.rooms ?? Array.Empty<MCMloRoomDef>();
                            foreach (var r in rooms.Length > 1 ? rooms.Skip(1) : rooms) { info.Min = Vector3.Min(info.Min, r._Data.bbMin); info.Max = Vector3.Max(info.Max, r._Data.bbMax); }
                            if (rooms.Length == 0) info.Min = info.Max = Vector3.Zero;
                            p.Mlos.Add(info);
                        }
                    }
                    catch (Exception ex) { p.Unreadable.Add(f); Program.Log($"{f}: {ex.Message}"); }
                    break;
            }
        foreach (var m in p.Maps)
            foreach (var e in (m.Y.AllEntities ?? Array.Empty<YmapEntityDef>()).Where(e => e.IsMlo))
                foreach (var i in p.Mlos.Where(i => i.Hash == e._CEntityDef.archetypeName.Hash)) i.Placed.Add((m, Pose(e._CEntityDef)));
        return p;
    }

    static string HashOf(string file) => Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(file)));

    static bool InSide(string dir, string file) => Path.GetRelativePath(dir, file).Replace('\\', '/').Split('/').SkipLast(1).Any(d => d.Equals(SideDir, StringComparison.OrdinalIgnoreCase));

    /// <summary>Steckt in der Sitzung ein Interior?</summary>
    internal static bool HasMlo(string sessionDir)
    {
        var s = Path.Combine(sessionDir, "stream");
        if (!Directory.Exists(s)) return false;
        foreach (var f in Directory.GetFiles(s, "*.ytyp"))
            try { if ((Mlo.LoadYtyp(f).AllArchetypes ?? Array.Empty<Archetype>()).Any(a => a is MloArchetype)) return true; } catch { }
        return false;
    }

    /// <summary>Lesbare Kollision, die im Raum dieses Interiors liegt?</summary>
    internal static bool? IsLocal(string file, MloInfo m)
    {
        try { var b = Collision.Load(file); return b == null ? null : m.Placed.Count == 0 || Collision.IsLocal(b, m.Placed[0].pose, m.Min, m.Max); }
        catch (Exception ex) { Program.Log($"{file}: {ex.Message}"); return null; }
    }

    // ------------------------------------------------------------------ Beim Öffnen: Pakete aus älteren Fassungen

    static void Physics(MloInfo m, string file)
    {
        var d = m.M._BaseArchetypeDef;
        d.physicsDictionary = H(m.Name);
        m.M._BaseArchetypeDef = d;
        m.M._MloArchetypeDef._BaseArchetypeDef = d;      // beim Speichern zählt diese Fassung
        File.WriteAllBytes(file, m.Type.Y.Save());
    }

    /// <summary>
    /// Platzierung und Kollision aus älteren Fassungen auf die heutigen Namen und Koordinaten umstellen. Geändert wird nur die Kopie in der Sitzung.
    /// fresh: gerade geöffnete Dateien.
    /// </summary>
    internal static List<string> Upgrade(string sessionDir, List<Session.IndexEntry> index, HashSet<Session.IndexEntry> fresh)
    {
        var notes = new List<string>();
        var s = Path.Combine(sessionDir, "stream");
        if (!Directory.Exists(s)) return notes;
        bool Has(string pattern) => Directory.EnumerateFiles(s, pattern).Any();
        if (!Has("*.ytyp") || !(Has($"*{OldMapSuffix}.ymap") || Has($"*{MapSuffix}.ymap") || Has($"*{OldCollision}.ybn") || Has($"*{ExtraSuffix}.ybn"))) return notes;
        var pack = Read(s, null);
        string At(string n) => Path.Combine(s, n);
        void Renamed(string from, string to) { foreach (var e in index.Where(e => e.File.Equals("stream/" + from, StringComparison.OrdinalIgnoreCase))) e.File = "stream/" + to; }
        foreach (var m in pack.Mlos)
        {
            string n = m.Name, ybn = At(n + ".ybn"), extra = At(n + ExtraSuffix + ".ybn"), oldCol = At(n + OldCollision + ".ybn"), oldExtra = At(n + WorldExtra + ".ybn");
            List<string> done = new(), old = new();
            try
            {
                if (m.Tool)
                {
                    if (pack.Maps.FirstOrDefault(x => x.Name == n + OldMapSuffix) is { } map && !pack.HasMap(n + MapSuffix))
                    {
                        map.Y.Name = n + MapSuffix + ".ymap";
                        OwnMap.SetExtents(map.Y, OwnMap.Sizes(sessionDir));
                        File.WriteAllBytes(At(n + MapSuffix + ".ymap"), map.Y.Save());
                        File.Delete(map.File);
                        Renamed(n + OldMapSuffix + ".ymap", n + MapSuffix + ".ymap");
                        done.Add($"{n}{MapSuffix}.ymap"); old.Add($"{n}{OldMapSuffix}.ymap");
                    }
                    if (File.Exists(oldCol) && !File.Exists(ybn))
                    {
                        var b = Collision.Load(oldCol);
                        if (m.Placed.Count == 0) notes.Add($"{n}{OldCollision}.ybn liegt in Weltkoordinaten. Ohne die Karte mit der Platzierung ({n}{OldMapSuffix}.ymap) kann das Tool sie nicht umrechnen. Bitte die ganze Resource öffnen.");
                        else
                        {
                            if (!Collision.IsLocal(b, m.Placed[0].pose, m.Min, m.Max)) b = Collision.Moved(b, Matrix.Invert(m.Placed[0].pose));
                            Collision.Save(ybn, b, null);
                            File.Delete(oldCol);
                            Renamed(n + OldCollision + ".ybn", n + ".ybn");
                            done.Add($"{n}.ybn"); old.Add($"{n}{OldCollision}.ybn");
                        }
                    }
                    if (File.Exists(ybn) && m.M._BaseArchetypeDef.physicsDictionary.Hash == 0) { Physics(m, m.Type.File); if (done.Count == 0) done.Add(Path.GetFileName(m.Type.File)); }
                }
                // Zusatz-Kollision aus dem Live-Editor
                bool side = fresh.Any(e => e.File.Equals($"stream/{n}{ExtraSuffix}.ybn", StringComparison.OrdinalIgnoreCase));
                if (File.Exists(oldExtra) && (File.Exists(extra) || m.Placed.Count > 0))
                {
                    if (!File.Exists(extra)) { Collision.Save(extra, Collision.Moved(Collision.Load(oldExtra), Matrix.Invert(m.Placed[0].pose)), null); Renamed(n + WorldExtra + ".ybn", n + ExtraSuffix + ".ybn"); done.Add($"{n}{ExtraSuffix}.ybn"); old.Add($"{n}{WorldExtra}.ybn"); }
                    File.Delete(oldExtra);
                }
                // In der geöffneten Kollision sind diese Teile schon eingebaut: wieder trennen, der Export baut sie neu ein
                else if (side && File.Exists(extra) && File.Exists(ybn) && Collision.Without(Collision.Load(ybn), Collision.Load(extra)) is { } rest)
                {
                    Directory.CreateDirectory(Path.Combine(sessionDir, "kollision"));
                    var (whole, mark) = Built(sessionDir, n);
                    File.Copy(ybn, whole, true);
                    Collision.Save(ybn, rest, null);
                    File.WriteAllText(mark, HashOf(ybn) + HashOf(extra));
                }
            }
            catch (Exception ex) { notes.Add($"{n}: Kollision oder Platzierung aus einer älteren Fassung ließ sich nicht umstellen ({ex.Message})."); Program.Log(ex.ToString()); }
            if (done.Count > 0) notes.Add($"„{n}“ stammt aus einer älteren Fassung des Tools und wurde umgestellt: {string.Join(", ", done)}. Bitte die Resource neu exportieren: Dabei kommt auch die {PackManifest.FileName} dazu, ohne die GTA beim Laden des Interiors abstürzt." + (old.Count == 0 ? "" : $" Die {(old.Count == 1 ? "alte Datei" : "alten Dateien")} {string.Join(" und ", old)} {(old.Count == 1 ? "darf" : "dürfen")} danach nicht mehr auf dem Server liegen."));
        }
        return notes;
    }

    /// <summary>
    /// Fertige Kollision aus der geöffneten Resource. Ist an den Teilen nichts geändert, gibt der Export sie genau so weiter:
    /// Beim Umspeichern rundet CodeWalker die Punkte jedes Mal ein wenig.
    /// </summary>
    static (string file, string mark) Built(string sessionDir, string name) => (Path.Combine(sessionDir, "kollision", name + ".ybn"), Path.Combine(sessionDir, "kollision", name + ".txt"));

    // ------------------------------------------------------------------ Beim Export

    /// <summary>Fertig einsortierte Resource vervollständigen: Zusatz-Kollision einbauen, _manifest.ymf schreiben. Liefert, was mit der _manifest.ymf geschah.</summary>
    internal static string Finish(string res, string sessionDir, MapCheck.Game game, List<string> warnings)
    {
        var index = Session.LoadIndex(sessionDir);
        var pack = Read(res, index);
        bool any = false;
        foreach (var m in pack.Mlos.GroupBy(m => m.Name).Select(g => g.First()))
        {
            var side = Path.Combine(res, SideDir, m.Name + ExtraSuffix + ".ybn");
            var extra = pack.Collision(m.Name + ExtraSuffix) ?? (File.Exists(side) ? side : Directory.EnumerateFiles(res, m.Name + ExtraSuffix + ".ybn", SearchOption.AllDirectories).FirstOrDefault());
            if (extra == null) continue;
            Program.Progress("Eingefügte Kollision wird eingebaut …");
            var add = Collision.Load(extra);
            var main = pack.Collision(m.Name);
            var (whole, mark) = Built(sessionDir, m.Name);
            if (main != null && File.Exists(mark) && File.ReadAllText(mark) == HashOf(main) + HashOf(extra)) File.Copy(whole, main, true);
            else if (main != null && IsLocal(main, m) == true) Collision.Save(main, Collision.Merge(Collision.Load(main), add), null);
            else if (m.Placed.Count > 0)
            {
                // Fremdes Interior, dessen Kollision woanders steckt (im Modell oder in Weltkoordinaten): eigene Datei an der Kartenposition
                Bounds all = null;
                foreach (var (_, pose) in m.Placed) { var one = Collision.Moved(Collision.Load(extra), pose); all = all == null ? one : Collision.Merge(all, one); }
                Collision.Save(Path.Combine(Path.GetDirectoryName(m.Type.File)!, m.Name + WorldExtra + ".ybn"), all, null);
            }
            else warnings.Add($"Die eingefügte Kollision von „{m.Name}“ fehlt im Export, weil das Interior noch nirgends platziert ist.");
            if (!InSide(res, extra)) { Directory.CreateDirectory(Path.GetDirectoryName(side)!); File.Move(extra, side, true); }
            any = true;
        }
        if (any) pack = Read(res, index);
        return PackManifest.Write(pack, sessionDir, game, warnings);
    }
}
