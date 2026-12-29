using System.Globalization;
using System.Text;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Fahrzeug-Modell (.yft) ohne Blender/Sollumz verändern – über CodeWalker-XML:
/// Blaulicht-Punkte setzen/entfernen, Extras entfernen, Teile als schaltbares Extra (mit Kollision) einbauen.
/// Änderungen am Skelett gehen immer in &lt;modell&gt;.yft und &lt;modell&gt;_hi.yft.
/// </summary>
public static partial class VehicleEdit
{
    public const int MaxSirens = 20;
    public const int MaxExtras = 14;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string F(float f) => f.ToString("0.#######", Inv);
    static float P(string s) => float.Parse(s, NumberStyles.Float, Inv);

    // ------------------------------------------------------------------ Laden / Speichern

    class Doc
    {
        public XDocument X;
        public string Dir;
        public XElement Frag => X.Root;
        public XElement Drawable => Frag.Element("Drawable");
        public XElement BonesEl => Drawable?.Element("Skeleton")?.Element("Bones");
        public List<XElement> Bones => BonesEl?.Elements("Item").ToList() ?? new List<XElement>();
        public XElement Lod1 => Frag.Element("Physics")?.Element("LOD1");
    }

    static Doc Load(string yftFile, string workDir)
    {
        var data = File.ReadAllBytes(yftFile);
        if (data.Length < 4 || data[0] != 'R') throw new UserError($"{Path.GetFileName(yftFile)} ist verschlüsselt (Escrow) und kann nicht bearbeitet werden.");
        var yft = new YftFile();
        yft.Load(data);
        Textures.TryDelete(workDir);
        Directory.CreateDirectory(workDir);
        var xml = YftXml.GetXml(yft, workDir);
        return new Doc { X = XDocument.Parse(xml), Dir = workDir };
    }

    static byte[] Save(Doc d)
    {
        var yft = XmlYft.GetYft(d.X.ToString(), d.Dir);
        var bytes = yft.Save();
        if (bytes == null || bytes.Length < 16) throw new UserError("Das Modell konnte nicht gespeichert werden.");
        return bytes;
    }

    static string ModelFile(string sessionDir, string model, bool hi)
    {
        var f = Path.Combine(sessionDir, "stream", model.ToLowerInvariant() + (hi ? "_hi" : "") + ".yft");
        return File.Exists(f) ? f : null;
    }

    /// <summary>Führt eine Änderung an .yft und (falls vorhanden) _hi.yft aus und schreibt beide zurück.</summary>
    static List<string> ForBoth(string sessionDir, string model, string backupDir, Action<Doc, bool> edit)
    {
        var main = ModelFile(sessionDir, model, false) ?? throw new UserError($"{model}.yft wurde nicht gefunden.");
        if (Session.IsEncrypted(sessionDir, $"stream/{Path.GetFileName(main)}"))
            throw new UserError($"{Path.GetFileName(main)} ist verschlüsselt (FiveM-Escrow) und kann nicht bearbeitet werden.");
        var files = new List<(string file, bool hi)> { (main, false) };
        var hiFile = ModelFile(sessionDir, model, true);
        if (hiFile != null && !Session.IsEncrypted(sessionDir, $"stream/{Path.GetFileName(hiFile)}")) files.Add((hiFile, true));
        var results = new List<(string file, byte[] bytes)>();
        foreach (var (file, hi) in files)
        {
            Program.Progress($"{Path.GetFileName(file)} wird bearbeitet …");
            var d = Load(file, Path.Combine(sessionDir, "bearbeiten", Path.GetFileNameWithoutExtension(file)));
            edit(d, hi);
            results.Add((file, Save(d)));
            Textures.TryDelete(d.Dir);
        }
        // Erst schreiben, wenn beide geklappt haben
        foreach (var (file, bytes) in results)
        {
            Session.Backup(file, backupDir);
            File.WriteAllBytes(file, bytes);
        }
        return results.Select(r => Path.GetFileName(r.file)).ToList();
    }

    // ------------------------------------------------------------------ XML-Hilfen

    static XElement V3(string name, Vector3 v) => new(name, new XAttribute("x", F(v.X)), new XAttribute("y", F(v.Y)), new XAttribute("z", F(v.Z)));
    static XElement Val(string name, object v) => new(name, new XAttribute("value", v is float f ? F(f) : Convert.ToString(v, Inv)));
    internal static Vector3 GetV3(XElement e) => e == null ? Vector3.Zero : new Vector3(P((string)e.Attribute("x") ?? "0"), P((string)e.Attribute("y") ?? "0"), P((string)e.Attribute("z") ?? "0"));
    static int GetInt(XElement parent, string name, int def = 0) => int.TryParse((string)parent?.Element(name)?.Attribute("value"), NumberStyles.Integer, Inv, out var v) ? v : def;
    static void SetVal(XElement parent, string name, object v)
    {
        var e = parent.Element(name);
        var s = v is float f ? F(f) : Convert.ToString(v, Inv);
        if (e == null) parent.Add(Val(name, v)); else e.SetAttributeValue("value", s);
    }

    /// <summary>GTA-Bone-Kennung aus dem Namen (wie Sollumz/CodeWalker: ElfHash(GROSS) % 0xFE8F + 0x170).</summary>
    public static ushort BoneTag(string name)
    {
        uint h = 0;
        foreach (var ch in name.ToUpperInvariant())
        {
            h = (h << 4) + ch;
            uint x = h & 0xF0000000;
            if (x != 0) h ^= x >> 24;
            h &= ~x;
        }
        return (ushort)(h % 0xFE8F + 0x170);
    }

    // ------------------------------------------------------------------ Skelett

    class BoneData { public string Name; public int Parent; public ushort Tag; public Matrix Abs; public Matrix Local; }

    /// <summary>Lage aller Bones im Modellraum (für Modelle, die starr an einem Bone hängen).</summary>
    internal static List<Matrix> BoneMatrices(XElement drawable) =>
        ReadBones(drawable.Element("Skeleton")?.Element("Bones")?.Elements("Item") ?? Enumerable.Empty<XElement>()).Select(b => b.Abs).ToList();

    static List<BoneData> ReadBones(Doc d) => ReadBones(d.Bones);

    static List<BoneData> ReadBones(IEnumerable<XElement> items)
    {
        var res = new List<BoneData>();
        foreach (var b in items)
        {
            var t = GetV3(b.Element("Translation"));
            var re = b.Element("Rotation");
            var q = new Quaternion(P((string)re?.Attribute("x") ?? "0"), P((string)re?.Attribute("y") ?? "0"), P((string)re?.Attribute("z") ?? "0"), P((string)re?.Attribute("w") ?? "1"));
            if (q.LengthSquared() < 1e-8f) q = Quaternion.Identity; else q.Normalize();
            var s = b.Element("Scale") != null ? GetV3(b.Element("Scale")) : Vector3.One;
            if (s.LengthSquared() < 1e-8f) s = Vector3.One;
            var local = Matrix.Scaling(s) * Matrix.RotationQuaternion(q) * Matrix.Translation(t);
            int parent = GetInt(b, "ParentIndex", -1);
            var bd = new BoneData { Name = (string)b.Element("Name") ?? "", Parent = parent, Tag = (ushort)GetInt(b, "Tag"), Local = local };
            bd.Abs = parent >= 0 && parent < res.Count ? local * res[parent].Abs : local;
            res.Add(bd);
        }
        return res;
    }

    static int FindBone(List<BoneData> bones, string name) => bones.FindIndex(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Neuer Bone (Weltlage = pos, Drehung wie das Fahrzeug) unter parent. Gibt den Index zurück.</summary>
    static int AddBone(Doc d, string name, int parent, Vector3 pos, bool physics)
    {
        var bones = ReadBones(d);
        if (FindBone(bones, name) >= 0) throw new UserError($"Den Bone „{name}“ gibt es schon.");
        if (bones.Count >= 255) throw new UserError("Das Skelett ist voll (255 Bones).");
        if (parent < 0 || parent >= bones.Count) parent = 0;
        var inv = Matrix.Invert(bones[parent].Abs);
        var local = Vector3.TransformCoordinate(pos, inv);
        bones[parent].Abs.Decompose(out _, out var prot, out _);
        var lrot = Quaternion.Invert(prot);
        int index = bones.Count;
        // Geschwister-Kette: letztes Kind desselben Eltern-Bones zeigt auf den neuen
        var items = d.Bones;
        var lastSibling = items.LastOrDefault(b => GetInt(b, "ParentIndex", -1) == parent && GetInt(b, "SiblingIndex", -1) == -1);
        if (lastSibling != null) SetVal(lastSibling, "SiblingIndex", index);
        d.BonesEl.Add(new XElement("Item",
            new XElement("Name", name),
            Val("Tag", BoneTag(name)),
            Val("Index", index),
            Val("ParentIndex", parent),
            Val("SiblingIndex", -1),
            new XElement("Flags", physics ? "RotX, RotY, RotZ, Unk0" : "RotX, RotY, RotZ"),
            V3("Translation", local),
            new XElement("Rotation", new XAttribute("x", F(lrot.X)), new XAttribute("y", F(lrot.Y)), new XAttribute("z", F(lrot.Z)), new XAttribute("w", F(lrot.W))),
            new XElement("Scale", new XAttribute("x", "1"), new XAttribute("y", "1"), new XAttribute("z", "1")),
            new XElement("TransformUnk", new XAttribute("x", "0"), new XAttribute("y", "4"), new XAttribute("z", "-3"), new XAttribute("w", "0"))));
        // Grundpose des Fragments (3×4, Spalten = Achsen, letzte Spalte = Position)
        var bt = d.Frag.Element("BoneTransforms");
        if (bt != null)
        {
            var abs = Matrix.Translation(pos);
            bt.Add(new XElement("Item", $"\n{F(abs.M11)} {F(abs.M21)} {F(abs.M31)} {F(abs.M41)}\n{F(abs.M12)} {F(abs.M22)} {F(abs.M32)} {F(abs.M42)}\n{F(abs.M13)} {F(abs.M23)} {F(abs.M33)} {F(abs.M43)}\n"));
        }
        return index;
    }

    // ------------------------------------------------------------------ Geometrie lesen (für „welches Teil liegt hier“)

    class Comp { public string Name; public int Floats; }

    internal static List<string> LayoutNames(XElement vb) => vb?.Element("Layout")?.Elements().Select(e => e.Name.LocalName).ToList() ?? new List<string>();

    /// <summary>Vertex-Zeilen in Komponenten zerlegen (CodeWalker trennt Komponenten mit drei Leerzeichen).</summary>
    internal static List<string[][]> ReadVerts(XElement vb)
    {
        var data = (string)vb?.Element("Data") ?? (string)vb?.Element("Data2") ?? "";
        var res = new List<string[][]>();
        foreach (var raw in data.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var comps = line.Split("   ", StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray();
            res.Add(comps);
        }
        return res;
    }

    internal static void WriteVerts(XElement vb, List<string[][]> verts)
    {
        var sb = new StringBuilder("\n");
        foreach (var v in verts) sb.Append(string.Join("   ", v.Select(c => string.Join(' ', c)))).Append('\n');
        var el = vb.Element("Data") ?? vb.Element("Data2");
        el.Value = sb.ToString();
    }

    internal static List<int> ReadIndices(XElement geo) =>
        ((string)geo.Element("IndexBuffer")?.Element("Data") ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();

    internal static void WriteIndices(XElement geo, List<int> idx)
    {
        var sb = new StringBuilder("\n");
        for (int i = 0; i < idx.Count; i++) { sb.Append(idx[i]); sb.Append((i + 1) % 24 == 0 ? '\n' : ' '); }
        sb.Append('\n');
        geo.Element("IndexBuffer").Element("Data").Value = sb.ToString();
    }

    static IEnumerable<XElement> AllModelLists(XElement drawable) =>
        new[] { "DrawableModelsHigh", "DrawableModelsMedium", "DrawableModelsLow", "DrawableModelsVeryLow" }.Select(n => drawable?.Element(n)).Where(e => e != null);

    static List<int> BoneIds(XElement geo) =>
        ((string)geo.Element("BoneIDs") ?? "").Split(new[] { ',', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();

    /// <summary>Haupt-Bone je Vertex (Skin: größtes Gewicht, sonst Bone des Modells).</summary>
    static IEnumerable<(int bone, Vector3 pos)> VertexBones(Doc d, List<BoneData> bones, bool highOnly = true)
    {
        foreach (var list in AllModelLists(d.Drawable))
        {
            foreach (var m in list.Elements("Item"))
            {
                bool skin = GetInt(m, "HasSkin") > 0;
                int mb = GetInt(m, "BoneIndex");
                var mat = !skin && mb < bones.Count ? bones[mb].Abs : Matrix.Identity;
                foreach (var g in m.Element("Geometries")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                {
                    var vb = g.Element("VertexBuffer");
                    var names = LayoutNames(vb);
                    int ip = names.IndexOf("Position"), iw = names.IndexOf("BlendWeights"), ii = names.IndexOf("BlendIndices");
                    if (ip < 0) continue;
                    var ids = BoneIds(g);
                    foreach (var v in ReadVerts(vb))
                    {
                        if (v.Length <= ip || v[ip].Length < 3) continue;
                        var p = Vector3.TransformCoordinate(new Vector3(P(v[ip][0]), P(v[ip][1]), P(v[ip][2])), mat);
                        int bone = mb;
                        if (skin && ii >= 0 && ii < v.Length)
                        {
                            int best = 0;
                            if (iw >= 0 && iw < v.Length) for (int k = 1; k < 4 && k < v[iw].Length; k++) if (P(v[iw][k]) > P(v[iw][best])) best = k;
                            int local = int.Parse(v[ii][Math.Min(best, v[ii].Length - 1)]);
                            bone = ids.Count > local ? ids[local] : local;
                        }
                        yield return (bone, p);
                    }
                }
            }
            if (highOnly) yield break;
        }
    }

    /// <summary>Teil unter dem Punkt (z. B. Lichtbalken = extra_1) – sonst chassis. Wie die Blender-Brücke: kleinste Box, die den Punkt enthält.</summary>
    static int BoneAt(Doc d, List<BoneData> bones, Vector3 point)
    {
        var boxes = new Dictionary<int, (Vector3 mn, Vector3 mx)>();
        foreach (var (bone, p) in VertexBones(d, bones))
        {
            if (boxes.TryGetValue(bone, out var b)) boxes[bone] = (Vector3.Min(b.mn, p), Vector3.Max(b.mx, p));
            else boxes[bone] = (p, p);
        }
        int best = -1; float vol = float.MaxValue;
        foreach (var (bone, (mn, mx)) in boxes)
        {
            if (bone < 0 || bone >= bones.Count || bones[bone].Name.StartsWith("siren", StringComparison.OrdinalIgnoreCase)) continue;
            const float m = 0.03f;
            if (point.X < mn.X - m || point.Y < mn.Y - m || point.Z < mn.Z - m || point.X > mx.X + m || point.Y > mx.Y + m || point.Z > mx.Z + m) continue;
            float v = Math.Max(1e-6f, (mx.X - mn.X) * (mx.Y - mn.Y) * (mx.Z - mn.Z));
            if (v < vol) { vol = v; best = bone; }
        }
        if (best < 0) best = Math.Max(0, FindBone(bones, "chassis"));
        return best;
    }

    // ------------------------------------------------------------------ Blaulicht-Punkte

    static List<int> SirenNumbers(List<BoneData> bones) =>
        bones.Select(b => b.Name.ToLowerInvariant()).Where(n => n.StartsWith("siren") && n.Length > 5 && n[5..].All(char.IsDigit)).Select(n => int.Parse(n[5..])).OrderBy(n => n).ToList();

    /// <summary>Neue Blaulicht-Punkte (Bones sirenN) an Fahrzeug-Positionen (GTA-Koordinaten, Modellraum).</summary>
    public static object AddSirens(string sessionDir, string model, List<float[]> points, bool mirror, string backupDir)
    {
        if (points == null || points.Count == 0) throw new UserError("Kein Punkt angegeben.");
        var pts = new List<Vector3>();
        foreach (var p in points)
        {
            var v = new Vector3(p[0], p[1], p[2]);
            pts.Add(v);
            if (mirror && Math.Abs(v.X) > 0.02f) pts.Add(new Vector3(-v.X, v.Y, v.Z));
        }
        List<string> names = null;
        var applied = ForBoth(sessionDir, model, backupDir, (d, hi) =>
        {
            var bones = ReadBones(d);
            var used = new HashSet<int>(SirenNumbers(bones));
            var free = Enumerable.Range(1, MaxSirens).Where(n => !used.Contains(n)).ToList();
            if (names == null)
            {
                if (free.Count < pts.Count) throw new UserError($"GTA erlaubt höchstens {MaxSirens} Blaulicht-Punkte – {(free.Count == 0 ? "alle sind belegt" : $"nur noch {free.Count} frei")}.");
                names = pts.Select((_, i) => $"siren{free[i]}").ToList();
            }
            for (int i = 0; i < pts.Count; i++)
            {
                bones = ReadBones(d);
                if (FindBone(bones, names[i]) >= 0) continue;   // _hi hatte den Punkt schon
                int parent = BoneAt(d, bones, pts[i]);
                AddBone(d, names[i], parent, pts[i], false);
            }
        });
        return new { applied, sirens = names };
    }

    // ------------------------------------------------------------------ Bones entfernen (samt Teilen und Kollision)

    /// <summary>Entfernt Bones (und alles darunter): Modelle, Dreiecke, Kollision, Physik-Gruppen, Fenster. Indizes werden neu nummeriert.</summary>
    static int RemoveBones(Doc d, Func<BoneData, bool> pick)
    {
        var bones = ReadBones(d);
        var doomed = new HashSet<int>();
        for (int i = 0; i < bones.Count; i++)
        {
            if (pick(bones[i])) doomed.Add(i);
            else if (bones[i].Parent >= 0 && doomed.Contains(bones[i].Parent)) doomed.Add(i);   // Eltern stehen immer vorher
        }
        if (doomed.Count == 0) return 0;
        if (doomed.Contains(0)) throw new UserError("Der Haupt-Bone (chassis) kann nicht entfernt werden.");
        var tags = new HashSet<int>(doomed.Select(i => (int)bones[i].Tag));

        // neue Indizes; Entferntes fällt auf den nächsten erhaltenen Eltern-Bone zurück
        var map = new int[bones.Count];
        int n = 0;
        for (int i = 0; i < bones.Count; i++) map[i] = doomed.Contains(i) ? -1 : n++;
        int Keep(int i)
        {
            int g = 0;
            while (i >= 0 && i < bones.Count && map[i] < 0 && g++ < 256) i = bones[i].Parent;
            return i >= 0 && i < bones.Count && map[i] >= 0 ? map[i] : 0;
        }

        // 1. Modelle
        foreach (var list in AllModelLists(d.Drawable))
        {
            foreach (var m in list.Elements("Item").ToList())
            {
                bool skin = GetInt(m, "HasSkin") > 0;
                int mb = GetInt(m, "BoneIndex");
                if (!skin)
                {
                    if (doomed.Contains(mb)) { m.Remove(); continue; }
                    SetVal(m, "BoneIndex", map[mb] >= 0 ? map[mb] : Keep(mb));
                    continue;
                }
                foreach (var g in m.Element("Geometries")?.Elements("Item").ToList() ?? new List<XElement>())
                {
                    var vb = g.Element("VertexBuffer");
                    var names = LayoutNames(vb);
                    int iw = names.IndexOf("BlendWeights"), ii = names.IndexOf("BlendIndices");
                    var ids = BoneIds(g);
                    if (ii >= 0)
                    {
                        var verts = ReadVerts(vb);
                        var dead = new bool[verts.Count];
                        for (int v = 0; v < verts.Count; v++)
                        {
                            var c = verts[v];
                            if (ii >= c.Length) continue;
                            int best = 0;
                            if (iw >= 0 && iw < c.Length) for (int k = 1; k < 4 && k < c[iw].Length; k++) if (P(c[iw][k]) > P(c[iw][best])) best = k;
                            int local = int.Parse(c[ii][Math.Min(best, c[ii].Length - 1)]);
                            int bone = ids.Count > local ? ids[local] : local;
                            dead[v] = doomed.Contains(bone) && P(c[iw >= 0 ? iw : ii][best]) > 127;
                        }
                        if (dead.Any(x => x))
                        {
                            var idx = ReadIndices(g);
                            var keep = new List<int>(idx.Count);
                            for (int t = 0; t + 2 < idx.Count; t += 3)
                                if (!(dead[idx[t]] || dead[idx[t + 1]] || dead[idx[t + 2]])) { keep.Add(idx[t]); keep.Add(idx[t + 1]); keep.Add(idx[t + 2]); }
                            if (keep.Count == 0) { g.Remove(); continue; }
                            WriteIndices(g, keep);
                        }
                    }
                    if (g.Element("BoneIDs") != null && ids.Count > 0)
                        g.Element("BoneIDs").Value = string.Join(", ", ids.Select(b => b < map.Length ? (map[b] >= 0 ? map[b] : Keep(b)) : b));
                    else if (ii >= 0)
                    {
                        // ohne BoneIDs zeigen die Blend-Indizes direkt aufs Skelett
                        var verts = ReadVerts(vb);
                        foreach (var c in verts)
                            if (ii < c.Length) for (int k = 0; k < c[ii].Length; k++) { int b = int.Parse(c[ii][k]); if (b < map.Length) c[ii][k] = (map[b] >= 0 ? map[b] : Keep(b)).ToString(Inv); }
                        WriteVerts(vb, verts);
                    }
                }
                if (!(m.Element("Geometries")?.Elements("Item").Any() ?? false)) m.Remove();
                else if (GetInt(m, "Unknown1") > 0) SetVal(m, "Unknown1", n);
            }
        }

        // 2. Physik: Kinder (+ Kollision + Transform), Gruppen, Fenster
        var lod = d.Lod1;
        if (lod != null)
        {
            var children = lod.Element("Children")?.Elements("Item").ToList() ?? new List<XElement>();
            var bounds = lod.Element("Archetype")?.Element("Bounds")?.Element("Children")?.Elements("Item").ToList();
            var transforms = lod.Element("Transforms")?.Elements("Item").ToList();
            var groups = lod.Element("Groups")?.Elements("Item").ToList() ?? new List<XElement>();
            var deadChild = children.Select(c => tags.Contains(GetInt(c, "BoneTag"))).ToList();
            var childMap = new int[children.Count];
            int cn = 0;
            for (int i = 0; i < children.Count; i++) childMap[i] = deadChild[i] ? -1 : cn++;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                if (!deadChild[i]) continue;
                children[i].Remove();
                if (bounds != null && i < bounds.Count) bounds[i].Remove();
                if (transforms != null && i < transforms.Count) transforms[i].Remove();
            }
            // Gruppen ohne Kinder, deren Name ein entfernter Bone ist (oder deren Eltern-Gruppe wegfällt)
            var doomedNames = new HashSet<string>(doomed.Select(i => bones[i].Name), StringComparer.OrdinalIgnoreCase);
            var remainingGroupUse = new HashSet<int>(children.Where((c, i) => !deadChild[i]).Select(c => GetInt(c, "GroupIndex")));
            var deadGroup = new bool[groups.Count];
            for (int gi = 0; gi < groups.Count; gi++)
            {
                int parent = GetInt(groups[gi], "ParentIndex", 255);
                bool parentDead = parent != 255 && parent < gi && deadGroup[parent];
                deadGroup[gi] = !remainingGroupUse.Contains(gi) && (doomedNames.Contains((string)groups[gi].Element("Name") ?? "") || parentDead);
            }
            var groupMap = new int[groups.Count];
            int gn = 0;
            for (int gi = 0; gi < groups.Count; gi++) groupMap[gi] = deadGroup[gi] ? -1 : gn++;
            for (int gi = 0; gi < groups.Count; gi++)
            {
                if (deadGroup[gi]) { groups[gi].Remove(); continue; }
                int parent = GetInt(groups[gi], "ParentIndex", 255);
                if (parent != 255 && parent < groups.Count) SetVal(groups[gi], "ParentIndex", groupMap[parent] >= 0 ? groupMap[parent] : 0);
            }
            foreach (var c in lod.Element("Children")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            {
                int g = GetInt(c, "GroupIndex");
                if (g < groupMap.Length) SetVal(c, "GroupIndex", groupMap[g] >= 0 ? groupMap[g] : 0);
            }
            var windows = d.Frag.Element("VehicleGlassWindows");
            foreach (var w in windows?.Elements("Window").ToList() ?? new List<XElement>())
            {
                int id = GetInt(w, "ItemID", -1);
                if (id < 0 || id >= childMap.Length) continue;
                if (childMap[id] < 0) w.Remove(); else SetVal(w, "ItemID", childMap[id]);
            }
        }

        // 3. Gelenke und Lichter (über Bone-Kennung)
        foreach (var lim in d.Drawable.Element("Joints")?.Elements().SelectMany(e => e.Elements("Item")).ToList() ?? new List<XElement>())
            if (tags.Contains(GetInt(lim, "BoneId", -1))) lim.Remove();
        foreach (var li in d.Frag.Element("Lights")?.Elements("Item").ToList() ?? new List<XElement>())
            if (tags.Contains(GetInt(li, "BoneId", -1))) li.Remove();

        // 4. Skelett + Grundpose
        var items = d.Bones;
        var btItems = d.Frag.Element("BoneTransforms")?.Elements("Item").ToList();
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (!doomed.Contains(i)) continue;
            items[i].Remove();
            if (btItems != null && i < btItems.Count) btItems[i].Remove();
        }
        items = d.Bones;
        var parents = new List<int>();
        for (int i = 0; i < items.Count; i++)
        {
            int oldParent = GetInt(items[i], "ParentIndex", -1);
            int np = oldParent >= 0 && oldParent < map.Length ? (map[oldParent] >= 0 ? map[oldParent] : Keep(oldParent)) : -1;
            SetVal(items[i], "Index", i);
            SetVal(items[i], "ParentIndex", np);
            parents.Add(np);
        }
        for (int i = 0; i < items.Count; i++)
        {
            int next = -1;
            for (int j = i + 1; j < items.Count; j++) if (parents[j] == parents[i]) { next = j; break; }
            SetVal(items[i], "SiblingIndex", next);
        }
        return doomed.Count;
    }

    public static object RemoveSirens(string sessionDir, string model, string backupDir)
    {
        int removed = 0;
        var applied = ForBoth(sessionDir, model, backupDir, (d, hi) =>
        {
            int r = RemoveBones(d, b => b.Name.StartsWith("siren", StringComparison.OrdinalIgnoreCase));
            if (!hi) removed = r;
        });
        if (removed == 0) throw new UserError("Das Fahrzeug hat keine Blaulicht-Punkte.");
        return new { applied, removed };
    }

    static string ExtraBone(int n) => n == 10 ? "extra_ten" : $"extra_{n}";

    public static object RemoveExtra(string sessionDir, string model, int number, string backupDir)
    {
        var name = ExtraBone(number);
        int removed = 0;
        var applied = ForBoth(sessionDir, model, backupDir, (d, hi) =>
        {
            int r = RemoveBones(d, b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (!hi) removed = r;
        });
        if (removed == 0) throw new UserError($"Extra {number} gibt es nicht.");
        return new { applied, removed };
    }

    // ------------------------------------------------------------------ Teile als Extra einbauen

    public class PartSpec
    {
        public string File { get; set; }
        public float[] Pos { get; set; }
        public float[] Rot { get; set; }     // GTA-Quaternion x, y, z, w
        public int? Extra { get; set; }
    }

    static List<int> ExtraNumbers(List<BoneData> bones)
    {
        var res = new List<int>();
        foreach (var b in bones)
        {
            var n = b.Name.ToLowerInvariant();
            if (n == "extra_ten") res.Add(10);
            else if (n.StartsWith("extra_") && int.TryParse(n[6..], out var k)) res.Add(k);
        }
        return res;
    }

    /// <summary>Drawable-XML eines Teils (.ydr oder .yft) samt Bone-Lagen.</summary>
    static (XElement drawable, List<BoneData> bones, string texDir) LoadPart(string file, string workDir)
    {
        var data = File.ReadAllBytes(file);
        if (data.Length < 4 || data[0] != 'R') throw new UserError($"{Path.GetFileName(file)} ist verschlüsselt (Escrow).");
        Textures.TryDelete(workDir);
        Directory.CreateDirectory(workDir);
        XElement drawable;
        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext == ".ydr")
        {
            var ydr = new YdrFile(); ydr.Load(data);
            drawable = XDocument.Parse(YdrXml.GetXml(ydr, workDir)).Root;
        }
        else if (ext == ".yft")
        {
            var yft = new YftFile(); yft.Load(data);
            drawable = XDocument.Parse(YftXml.GetXml(yft, workDir)).Root.Element("Drawable");
        }
        else throw new UserError($"{Path.GetFileName(file)}: nur .ydr und .yft können eingebaut werden.");
        if (drawable == null) throw new UserError($"{Path.GetFileName(file)} enthält kein Modell.");
        var tmp = new Doc { X = new XDocument(new XElement("Fragment", new XElement(drawable))) };
        return (drawable, ReadBones(tmp), workDir);
    }

    static Vector3 Comp3(string[] c) => new(P(c[0]), P(c[1]), P(c[2]));
    static string[] Str3(Vector3 v, string[] old)
    {
        var r = (string[])old.Clone();
        r[0] = F(v.X); r[1] = F(v.Y); r[2] = F(v.Z);
        return r;
    }

    /// <summary>Baut Teile an der gewählten Stelle als schaltbare Extras ein (ersetzt Blenders „Fest einbauen“).</summary>
    public static object BakeParts(string sessionDir, string model, List<PartSpec> parts, string backupDir)
    {
        if (parts == null || parts.Count == 0) throw new UserError("Keine Teile angegeben.");
        var work = Path.Combine(sessionDir, "bearbeiten", "teile");
        var attached = new List<object>();
        var warnings = new List<string>();
        var texFiles = new List<string>();
        var numbers = new List<int>();

        var applied = ForBoth(sessionDir, model, backupDir, (d, hi) =>
        {
            var bones = ReadBones(d);
            var used = new HashSet<int>(ExtraNumbers(bones));
            for (int pi = 0; pi < parts.Count; pi++)
            {
                var spec = parts[pi];
                // Nummer einmal festlegen (gleich in .yft und _hi.yft)
                if (numbers.Count <= pi)
                {
                    int n = spec.Extra ?? Enumerable.Range(1, MaxExtras).FirstOrDefault(k => !used.Contains(k));
                    if (n == 0) throw new UserError($"Alle {MaxExtras} Extras sind belegt.");
                    numbers.Add(n);
                }
                int number = numbers[pi];
                used.Add(number);
                var boneName = ExtraBone(number);
                if (FindBone(ReadBones(d), boneName) >= 0) throw new UserError($"Extra {number} gibt es schon.");

                var (pd, pbones, texDir) = LoadPart(spec.File, Path.Combine(work, $"{pi}_{(hi ? "hi" : "n")}"));
                var q = spec.Rot is { Length: 4 } r ? new Quaternion(r[0], r[1], r[2], r[3]) : Quaternion.Identity;
                if (q.LengthSquared() < 1e-8f) q = Quaternion.Identity; else q.Normalize();
                var pos = spec.Pos is { Length: 3 } p ? new Vector3(p[0], p[1], p[2]) : Vector3.Zero;
                var place = Matrix.RotationQuaternion(q) * Matrix.Translation(pos);

                // Modelle des Teils (höchste Stufe) in Fahrzeug-Lage bringen, Grenzen sammeln
                var srcModels = (pd.Element("DrawableModelsHigh") ?? pd.Element("DrawableModelsMedium"))?.Elements("Item").ToList() ?? new List<XElement>();
                if (srcModels.Count == 0) throw new UserError($"{Path.GetFileName(spec.File)} enthält kein sichtbares Modell.");
                var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue);
                var prepared = new List<(XElement model, Matrix toVehicle)>();
                foreach (var sm in srcModels)
                {
                    bool skin = GetInt(sm, "HasSkin") > 0;
                    int b = GetInt(sm, "BoneIndex");
                    var m = (!skin && b < pbones.Count ? pbones[b].Abs : Matrix.Identity) * place;
                    prepared.Add((sm, m));
                    foreach (var g in sm.Element("Geometries")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                    {
                        var vb = g.Element("VertexBuffer");
                        int ip = LayoutNames(vb).IndexOf("Position");
                        if (ip < 0) continue;
                        foreach (var v in ReadVerts(vb))
                        {
                            var wp = Vector3.TransformCoordinate(Comp3(v[ip]), m);
                            mn = Vector3.Min(mn, wp); mx = Vector3.Max(mx, wp);
                        }
                    }
                }
                if (mn.X > mx.X) throw new UserError($"{Path.GetFileName(spec.File)} hat keine Punkte.");
                var center = (mn + mx) / 2;

                int chassis = Math.Max(0, FindBone(ReadBones(d), "chassis"));
                int boneIndex = AddBone(d, boneName, chassis, center, true);
                var bonesNow = ReadBones(d);
                var toBone = Matrix.Invert(bonesNow[boneIndex].Abs);

                // Shader übernehmen
                var vehShaders = d.Drawable.Element("ShaderGroup")?.Element("Shaders");
                if (vehShaders == null) throw new UserError("Das Fahrzeug hat keine Shader-Gruppe.");
                int shaderOffset = vehShaders.Elements("Item").Count();
                foreach (var sh in pd.Element("ShaderGroup")?.Element("Shaders")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                    vehShaders.Add(new XElement(sh));
                // eingebettete Texturen des Teils → .ytd des Fahrzeugs (nur einmal sammeln)
                if (!hi)
                    foreach (var t in pd.Element("ShaderGroup")?.Element("TextureDictionary")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                    {
                        var fn = (string)t.Element("FileName") ?? ((string)t.Element("Name") + ".dds");
                        var f = Path.Combine(texDir, fn);
                        if (File.Exists(f))
                        {
                            var keep = Path.Combine(work, "texturen");
                            Directory.CreateDirectory(keep);
                            var dst = Path.Combine(keep, Path.GetFileName(f));
                            File.Copy(f, dst, true);
                            if (!texFiles.Contains(dst)) texFiles.Add(dst);
                        }
                    }

                // Neues Modell (starr am Extra-Bone; Skin-Teile werden mit einem Bone gebunden)
                var high = d.Drawable.Element("DrawableModelsHigh");
                if (high == null) d.Drawable.Add(high = new XElement("DrawableModelsHigh"));
                int skelCount = bonesNow.Count;
                foreach (var (sm, m) in prepared)
                {
                    var nm = new XElement(sm);
                    var geos = nm.Element("Geometries")?.Elements("Item").ToList() ?? new List<XElement>();
                    bool anySkin = geos.Any(g => LayoutNames(g.Element("VertexBuffer")).Contains("BlendIndices"));
                    var toLocal = anySkin ? m : m * toBone;   // Skin: Modellraum, starr: Bone-Raum
                    foreach (var g in geos)
                    {
                        SetVal(g, "ShaderIndex", GetInt(g, "ShaderIndex") + shaderOffset);
                        var vb = g.Element("VertexBuffer");
                        var names = LayoutNames(vb);
                        int ip = names.IndexOf("Position"), inr = names.IndexOf("Normal"), it = names.IndexOf("Tangent"),
                            iw = names.IndexOf("BlendWeights"), ii = names.IndexOf("BlendIndices");
                        var verts = ReadVerts(vb);
                        var gmn = new Vector3(float.MaxValue); var gmx = new Vector3(float.MinValue);
                        foreach (var v in verts)
                        {
                            var np = Vector3.TransformCoordinate(Comp3(v[ip]), toLocal);
                            v[ip] = Str3(np, v[ip]);
                            gmn = Vector3.Min(gmn, np); gmx = Vector3.Max(gmx, np);
                            if (inr >= 0 && inr < v.Length && v[inr].Length >= 3)
                            {
                                var nn = Vector3.TransformNormal(Comp3(v[inr]), toLocal);
                                if (nn.LengthSquared() > 1e-12f) nn.Normalize();
                                v[inr] = Str3(nn, v[inr]);
                            }
                            if (it >= 0 && it < v.Length && v[it].Length >= 3)
                            {
                                var tn = Vector3.TransformNormal(Comp3(v[it]), toLocal);
                                if (tn.LengthSquared() > 1e-12f) tn.Normalize();
                                v[it] = Str3(tn, v[it]);
                            }
                            if (ii >= 0 && ii < v.Length) for (int k = 0; k < v[ii].Length; k++) v[ii][k] = "0";
                            if (iw >= 0 && iw < v.Length) for (int k = 0; k < v[iw].Length; k++) v[iw][k] = k == 0 ? "255" : "0";
                        }
                        WriteVerts(vb, verts);
                        if (anySkin)
                        {
                            var bid = g.Element("BoneIDs");
                            if (bid == null) g.Element("VertexBuffer").AddBeforeSelf(bid = new XElement("BoneIDs"));
                            bid.Value = boneIndex.ToString(Inv);
                        }
                        else g.Element("BoneIDs")?.Remove();
                        var bmin = g.Element("BoundingBoxMin"); var bmax = g.Element("BoundingBoxMax");
                        bmin?.ReplaceWith(new XElement("BoundingBoxMin", new XAttribute("x", F(gmn.X)), new XAttribute("y", F(gmn.Y)), new XAttribute("z", F(gmn.Z)), new XAttribute("w", F(gmn.X))));
                        bmax?.ReplaceWith(new XElement("BoundingBoxMax", new XAttribute("x", F(gmx.X)), new XAttribute("y", F(gmx.Y)), new XAttribute("z", F(gmx.Z)), new XAttribute("w", F(gmx.X))));
                    }
                    SetVal(nm, "HasSkin", anySkin ? 1 : 0);
                    SetVal(nm, "BoneIndex", anySkin ? 0 : boneIndex);
                    SetVal(nm, "Unknown1", anySkin ? skelCount : 0);
                    high.Add(nm);
                }

                AddPhysics(d, boneName, bonesNow[boneIndex].Abs.TranslationVector, mn, mx);
                if (!hi) attached.Add(new { file = Path.GetFileName(spec.File), extra = number });
            }
        });

        // Texturen der neuen Teile in die .ytd des Fahrzeugs (vorhandene bleiben)
        if (texFiles.Count > 0)
        {
            try
            {
                var ytd = Path.Combine(sessionDir, "stream", model.ToLowerInvariant() + ".ytd");
                if (!File.Exists(ytd))
                {
                    var empty = new YtdFile { TextureDict = new TextureDictionary() };
                    empty.TextureDict.BuildFromTextureList(new List<Texture>());
                    File.WriteAllBytes(ytd, empty.Save());
                }
                var have = new HashSet<string>(Textures.TexList(Textures.Open(ytd)).Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
                var add = texFiles.Where(f => !have.Contains(Textures.Safe(Path.GetFileNameWithoutExtension(f)))).ToList();
                if (add.Count > 0) { Textures.Add(ytd, add, backupDir); applied.Add(Path.GetFileName(ytd)); }
            }
            catch (Exception ex) { warnings.Add($"Texturen des neuen Teils konnten nicht übernommen werden: {ex.Message}"); }
        }
        Textures.TryDelete(work);
        return new { applied, warnings, attached };
    }

    // ------------------------------------------------------------------ Tuningteile

    /// <summary>Alles nach dem sichtbaren Modell ist bei GTAs Tuningteilen immer gleich: eine leere Physik mit einer Gruppe.</summary>
    const string TuningPhysics = """
<BoneTransforms unk="0">
<Item>
1 0 0 0
0 1 0 0
0 0 1 0
</Item>
</BoneTransforms>
<Physics>
<LOD1>
<Unknown14 value="0" />
<Unknown18 value="0" />
<Unknown1C value="0" />
<PositionOffset x="0" y="0" z="0" />
<Unknown40 x="0" y="0" z="0" />
<Unknown50 x="0" y="0" z="0" />
<DampingLinearC x="0.02" y="0.02" z="0.02" />
<DampingLinearV x="0.02" y="0.02" z="0.02" />
<DampingLinearV2 x="0.01" y="0.01" z="0.01" />
<DampingAngularC x="0.02" y="0.02" z="0.02" />
<DampingAngularV x="0.02" y="0.02" z="0.02" />
<DampingAngularV2 x="0.01" y="0.01" z="0.01" />
<Archetype>
<Name>{NAME}</Name>
<Mass value="1" />
<MassInv value="1" />
<Unknown48 value="1" />
<Unknown4C value="150" />
<Unknown50 value="6.2831855" />
<Unknown54 value="1" />
<InertiaTensor x="0" y="0" z="0" />
<InertiaTensorInv x="3.4028235E+38" y="3.4028235E+38" z="3.4028235E+38" />
<Bounds type="Composite">
<BoxMin x="0" y="0" z="0" />
<BoxMax x="0" y="0" z="0" />
<BoxCenter x="0" y="0" z="0" />
<SphereCenter x="0" y="0" z="0" />
<SphereRadius value="{RADIUS}" />
<Margin value="0" />
<Volume value="1" />
<Inertia x="1" y="1" z="1" />
<MaterialIndex value="0" />
<MaterialColourIndex value="0" />
<ProceduralID value="0" />
<RoomID value="0" />
<PedDensity value="0" />
<UnkFlags value="0" />
<PolyFlags value="0" />
<UnkType value="2" />
<Children>
<Item type="None" />
</Children>
</Bounds>
</Archetype>
<Transforms>
<Item>
1 0 0 0
0 1 0 0
0 0 1 0
0 0 0 0
</Item>
</Transforms>
<Groups>
<Item>
<Name>{NAME}</Name>
<ParentIndex value="255" />
<GlassWindowIndex value="0" />
<GlassFlags value="0" />
<Strength value="0" />
<ForceTransmissionScaleUp value="0.2" />
<ForceTransmissionScaleDown value="0.2" />
<JointStiffness value="0" />
<MinSoftAngle1 value="1" />
<MaxSoftAngle1 value="-1" />
<MaxSoftAngle2 value="1" />
<MaxSoftAngle3 value="1" />
<RotationSpeed value="0" />
<RotationStrength value="0" />
<RestoringStrength value="0" />
<RestoringMaxTorque value="0" />
<LatchStrength value="0" />
<Mass value="1" />
<MinDamageForce value="0" />
<DamageHealth value="0" />
<UnkFloat5C value="0" />
<UnkFloat60 value="1" />
<UnkFloat64 value="1" />
<UnkFloat68 value="1" />
<UnkFloat6C value="1" />
<UnkFloat70 value="1" />
<UnkFloat74 value="1" />
<UnkFloat78 value="1" />
<UnkFloatA8 value="1" />
</Item>
</Groups>
<Children>
<Item>
<GroupIndex value="0" />
<BoneTag value="0" />
<PristineMass value="1" />
<DamagedMass value="1" />
<UnkFloat value="0" />
<UnkVec x="0" y="0" z="0" w="0" />
<InertiaTensor x="0" y="0" z="0" w="0" />
<Drawable>
<Name />
<Matrix>
1 0 0
0 1 0
0 0 1
0 0 0
</Matrix>
<BoundingSphereCenter x="0" y="0" z="0" />
<BoundingSphereRadius value="0" />
<BoundingBoxMin x="0" y="0" z="0" />
<BoundingBoxMax x="0" y="0" z="0" />
<LodDistHigh value="0" />
<LodDistMed value="0" />
<LodDistLow value="0" />
<LodDistVlow value="0" />
<FlagsHigh value="0" />
<FlagsMed value="0" />
<FlagsLow value="0" />
<FlagsVlow value="0" />
</Drawable>
</Item>
</Children>
</LOD1>
</Physics>
<Lights />
""";

    /// <summary>
    /// Ein Modell (.ydr/.yft) als Tuningteil bauen, aufgebaut wie die Originale: ein Bone, starr, Punkte relativ zum Bone des Autos.
    /// Texturen, die nicht zum Auto gehören, werden eingebettet – das Teil bringt also alles mit.
    /// </summary>
    internal static byte[] TuningPart(string file, List<string> ytds, float[] posA, float[] rotA, Matrix toBone, string name, string workDir, List<string> warnings)
    {
        var (pd, pbones, dir) = LoadPart(file, workDir);
        var q = rotA is { Length: 4 } r ? new Quaternion(r[0], r[1], r[2], r[3]) : Quaternion.Identity;
        if (q.LengthSquared() < 1e-8f) q = Quaternion.Identity; else q.Normalize();
        var place = Matrix.RotationQuaternion(q) * Matrix.Translation(posA is { Length: 3 } p ? new Vector3(p[0], p[1], p[2]) : Vector3.Zero);
        var src = (pd.Element("DrawableModelsHigh") ?? pd.Element("DrawableModelsMedium"))?.Elements("Item").ToList() ?? new List<XElement>();
        if (src.Count == 0) throw new UserError($"{Path.GetFileName(file)} enthält kein sichtbares Modell.");
        var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue); var high = new XElement("DrawableModelsHigh");
        foreach (var sm in src)
        {
            int b = GetInt(sm, "BoneIndex");
            var m = (GetInt(sm, "HasSkin") == 0 && b < pbones.Count ? pbones[b].Abs : Matrix.Identity) * place * toBone;
            var nm = new XElement(sm);
            foreach (var g in nm.Element("Geometries")?.Elements("Item").ToList() ?? new List<XElement>())
            {
                var vb = g.Element("VertexBuffer"); var names = LayoutNames(vb); var verts = ReadVerts(vb);
                int ip = names.IndexOf("Position"), inr = names.IndexOf("Normal"), it = names.IndexOf("Tangent"); if (ip < 0) { g.Remove(); continue; }
                var gmn = new Vector3(float.MaxValue); var gmx = new Vector3(float.MinValue);
                foreach (var v in verts)
                {
                    var np = Vector3.TransformCoordinate(Comp3(v[ip]), m); v[ip] = Str3(np, v[ip]); gmn = Vector3.Min(gmn, np); gmx = Vector3.Max(gmx, np);
                    foreach (var k in new[] { inr, it }) if (k >= 0 && k < v.Length && v[k].Length >= 3) { var nn = Vector3.TransformNormal(Comp3(v[k]), m); if (nn.LengthSquared() > 1e-12f) nn.Normalize(); v[k] = Str3(nn, v[k]); }
                }
                // Tuningteile sind starr: Bone-Gewichte weglassen
                var drop = new[] { names.IndexOf("BlendWeights"), names.IndexOf("BlendIndices") }.Where(k => k >= 0).ToHashSet();
                if (drop.Count > 0) { verts = verts.Select(v => v.Where((_, k) => !drop.Contains(k)).ToArray()).ToList(); vb.Element("Layout").Elements().Where(e => e.Name.LocalName is "BlendWeights" or "BlendIndices").ToList().ForEach(e => e.Remove()); }
                WriteVerts(vb, verts); g.Element("BoneIDs")?.Remove();
                XElement Box(string n, Vector3 v) => new(n, new XAttribute("x", F(v.X)), new XAttribute("y", F(v.Y)), new XAttribute("z", F(v.Z)), new XAttribute("w", F(v.X)));
                g.Element("BoundingBoxMin")?.ReplaceWith(Box("BoundingBoxMin", gmn)); g.Element("BoundingBoxMax")?.ReplaceWith(Box("BoundingBoxMax", gmx));
                mn = Vector3.Min(mn, gmn); mx = Vector3.Max(mx, gmx);
            }
            foreach (var (n, v) in new[] { ("RenderMask", 255), ("Flags", 0), ("HasSkin", 0), ("BoneIndex", 0), ("Unknown1", 0) }) SetVal(nm, n, v);
            if (nm.Element("Geometries")?.HasElements == true) high.Add(nm);
        }
        if (mn.X > mx.X) throw new UserError($"{Path.GetFileName(file)} hat keine Punkte.");
        var center = (mn + mx) / 2; float radius = Vector3.Distance(mx, center);
        var sg = new XElement(pd.Element("ShaderGroup") ?? throw new UserError($"{Path.GetFileName(file)} hat keine Materialien."));
        EmbedTextures(sg, ytds, dir, warnings);
        var one = XElement.Parse("<Skeleton><Unknown1C value=\"0\" /><Unknown50 value=\"3283568608\" /><Unknown54 value=\"3954038922\" /><Unknown58 value=\"3624623659\" /><Bones><Item><Name>x</Name><Tag value=\"0\" /><Index value=\"0\" /><ParentIndex value=\"-1\" /><SiblingIndex value=\"-1\" /><Flags>RotX, RotY, RotZ, TransX, TransY, TransZ</Flags><Translation x=\"0\" y=\"0\" z=\"0\" /><Rotation x=\"0\" y=\"0\" z=\"0\" w=\"1\" /><Scale x=\"1\" y=\"1\" z=\"1\" /><TransformUnk x=\"0\" y=\"4\" z=\"-3\" w=\"0\" /></Item></Bones></Skeleton>");
        one.Descendants("Name").First().Value = name;
        var frag = new XElement("Fragment", new XElement("Name", "pack:/" + name), V3("BoundingSphereCenter", center), Val("BoundingSphereRadius", radius), Val("UnknownB0", 0), Val("UnknownB8", 0), Val("UnknownBC", 0),
            Val("UnknownC0", 65280), Val("UnknownC4", 1), Val("UnknownCC", 0), Val("GravityFactor", 1), Val("BuoyancyFactor", 1),
            new XElement("Drawable", new XElement("Name", "skel"), new XElement("Matrix", "\n1 0 0\n0 1 0\n0 0 1\n0 0 0\n"), V3("BoundingSphereCenter", center), Val("BoundingSphereRadius", radius), V3("BoundingBoxMin", mn), V3("BoundingBoxMax", mx),
                Val("LodDistHigh", 9998), Val("LodDistMed", 9998), Val("LodDistLow", 9998), Val("LodDistVlow", 9998), Val("FlagsHigh", 1), Val("FlagsMed", 0), Val("FlagsLow", 0), Val("FlagsVlow", 0), sg, one, high));
        foreach (var e in XElement.Parse("<x>" + TuningPhysics.Replace("{NAME}", name).Replace("{RADIUS}", F(radius)) + "</x>").Elements()) frag.Add(e);
        var yft = XmlYft.GetYft(new XDocument(frag).ToString(), dir);
        if (yft.Fragment?.Drawable?.DrawableModels?.High == null) throw new UserError($"{Path.GetFileName(file)} konnte nicht umgewandelt werden.");
        Lods.Apply(yft.Fragment.Drawable, "part");
        var bytes = yft.Save();
        var test = new YftFile(); test.Load(bytes);
        if (test.Fragment?.Drawable?.DrawableModels?.High?.Length != high.Elements().Count()) throw new UserError($"{Path.GetFileName(file)} konnte nicht sicher gespeichert werden.");
        return bytes;
    }

    /// <summary>Texturen aus den .ytd-Dateien des Teils einbetten, soweit seine Materialien sie benutzen.</summary>
    static void EmbedTextures(XElement shaderGroup, List<string> ytds, string dir, List<string> warnings)
    {
        var have = shaderGroup.Element("TextureDictionary")?.Elements("Item").Select(t => ((string)t.Element("Name") ?? "").ToLowerInvariant()).ToHashSet() ?? new HashSet<string>();
        var need = shaderGroup.Descendants("Parameters").Elements("Item").Where(i => (string)i.Attribute("type") == "Texture").Select(i => ((string)i.Element("Name") ?? "").Trim().ToLowerInvariant()).Where(n => n.Length > 0 && !have.Contains(n)).ToHashSet();
        var found = new List<Texture>();
        foreach (var f in ytds.Where(File.Exists))
            try { foreach (var t in Textures.TexList(Textures.Open(f))) if (t?.Name != null && need.Remove(t.Name.ToLowerInvariant())) found.Add(t); }
            catch (Exception ex) { warnings.Add($"Texturen aus {Path.GetFileName(f)} konnten nicht übernommen werden: {ex.Message}"); }
        if (found.Count == 0) return;
        var td = new TextureDictionary(); td.BuildFromTextureList(found);
        var sb = new StringBuilder(); td.WriteXml(sb, 0, dir);
        var into = shaderGroup.Element("TextureDictionary"); if (into == null) shaderGroup.AddFirst(into = new XElement("TextureDictionary"));
        foreach (var e in XElement.Parse("<x>" + sb + "</x>").Elements()) into.Add(e);
    }

    /// <summary>Physik-Gruppe, Kind und Kollisionsbox für ein Extra – ohne eigene Kollision lässt es sich im Spiel nicht schalten.</summary>
    static void AddPhysics(Doc d, string boneName, Vector3 bonePos, Vector3 mn, Vector3 mx)
    {
        var lod = d.Lod1;
        if (lod == null) throw new UserError("Das Fahrzeug hat keine Physik (LOD1) – Extra kann nicht angelegt werden.");
        var groupsEl = lod.Element("Groups");
        var childrenEl = lod.Element("Children");
        var composite = lod.Element("Archetype")?.Element("Bounds");
        if (groupsEl == null || childrenEl == null || composite == null || (string)composite.Attribute("type") != "Composite")
            throw new UserError("Das Fahrzeug hat keine passende Kollision – Extra kann nicht angelegt werden.");
        var compChildren = composite.Element("Children");
        if (compChildren == null) composite.Add(compChildren = new XElement("Children"));

        const float mass = 10f;
        var size = mx - mn;
        for (int i = 0; i < 3; i++)
            if (size[i] < 0.02f) { mn[i] -= 0.01f; mx[i] += 0.01f; }
        size = mx - mn;

        // Gruppe (Vorlage: erste Gruppe, Werte für ein kleines Teil)
        var groups = groupsEl.Elements("Item").ToList();
        var tmplGroup = groups.FirstOrDefault(g => ((string)g.Element("Name") ?? "").StartsWith("extra_", StringComparison.OrdinalIgnoreCase)) ?? groups.FirstOrDefault();
        var group = tmplGroup != null ? new XElement(tmplGroup) : new XElement("Item");
        group.SetElementValue("Name", boneName);
        SetVal(group, "ParentIndex", 0);
        SetVal(group, "GlassWindowIndex", 0);
        SetVal(group, "GlassFlags", 0);
        SetVal(group, "Mass", mass);
        int groupIndex = groups.Count;
        groupsEl.Add(group);

        // Kind
        float ix = mass / 12f * (size.Y * size.Y + size.Z * size.Z);
        float iy = mass / 12f * (size.X * size.X + size.Z * size.Z);
        float iz = mass / 12f * (size.X * size.X + size.Y * size.Y);
        var child = new XElement("Item",
            Val("GroupIndex", groupIndex),
            Val("BoneTag", BoneTag(boneName)),
            Val("PristineMass", mass),
            Val("DamagedMass", mass),
            Val("UnkFloat", 0),
            new XElement("UnkVec", new XAttribute("x", "0"), new XAttribute("y", "0"), new XAttribute("z", "0"), new XAttribute("w", "0")),
            new XElement("InertiaTensor", new XAttribute("x", F(ix)), new XAttribute("y", F(iy)), new XAttribute("z", F(iz)), new XAttribute("w", F(Math.Max(ix, Math.Max(iy, iz)) * 0.2f))),
            new XElement("EventSet"),
            new XElement("Drawable",
                new XElement("Name"),
                new XElement("Matrix", "\n1 0 0\n0 1 0\n0 0 1\n0 0 0\n"),
                V3("BoundingSphereCenter", Vector3.Zero), Val("BoundingSphereRadius", 0),
                V3("BoundingBoxMin", Vector3.Zero), V3("BoundingBoxMax", Vector3.Zero),
                Val("LodDistHigh", 0), Val("LodDistMed", 0), Val("LodDistLow", 0), Val("LodDistVlow", 0),
                Val("FlagsHigh", 0), Val("FlagsMed", 0), Val("FlagsLow", 0), Val("FlagsVlow", 0)));
        childrenEl.Add(child);

        // Transform des Kindes = Bone-Lage relativ zum Schwerpunkt
        var offset = GetV3(lod.Element("PositionOffset"));
        var tr = lod.Element("Transforms");
        if (tr != null)
        {
            var t = bonePos - offset;
            tr.Add(new XElement("Item", $"\n1 0 0 0\n0 1 0 0\n0 0 1 0\n{F(t.X)} {F(t.Y)} {F(t.Z)} 0\n"));
        }

        // Kollisionsbox (Geometrie, 8 Punkte, 12 Dreiecke) im Raum des Bones
        var lmn = mn - bonePos; var lmx = mx - bonePos;
        var c = (lmn + lmx) / 2;
        float margin = Math.Min(0.04f, Math.Max(0.005f, Math.Min(size.X, Math.Min(size.Y, size.Z)) * 0.25f));
        var material = compChildren.Elements("Item").Select(i => i.Element("Materials")?.Elements("Item").FirstOrDefault()).FirstOrDefault(x => x != null);
        var corners = new[]
        {
            new Vector3(lmn.X, lmn.Y, lmn.Z), new Vector3(lmx.X, lmn.Y, lmn.Z), new Vector3(lmx.X, lmx.Y, lmn.Z), new Vector3(lmn.X, lmx.Y, lmn.Z),
            new Vector3(lmn.X, lmn.Y, lmx.Z), new Vector3(lmx.X, lmn.Y, lmx.Z), new Vector3(lmx.X, lmx.Y, lmx.Z), new Vector3(lmn.X, lmx.Y, lmx.Z),
        };
        int[] tris = { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7 };
        float vol = size.X * size.Y * size.Z;
        var geo = new XElement("Item", new XAttribute("type", "Geometry"),
            V3("BoxMin", lmn), V3("BoxMax", lmx), V3("BoxCenter", c), V3("SphereCenter", c),
            Val("SphereRadius", (lmx - c).Length()), Val("Margin", margin), Val("Volume", vol),
            V3("Inertia", new Vector3(ix / mass, iy / mass, iz / mass)),
            Val("MaterialIndex", 0), Val("MaterialColourIndex", 0), Val("ProceduralID", 0), Val("RoomID", 0), Val("PedDensity", 0),
            Val("UnkFlags", 0), Val("PolyFlags", 0), Val("UnkType", 2),
            new XElement("CompositeTransform", $"\n1 0 0 0\n0 1 0 0\n0 0 1 0\n{F(bonePos.X)} {F(bonePos.Y)} {F(bonePos.Z)} 1\n"),
            V3("GeometryCenter", c), Val("UnkFloat1", 6.103702E-07f), Val("UnkFloat2", 0.02f),
            new XElement("Materials", material != null ? new XElement(material) : new XElement("Item",
                Val("Type", 116), Val("ProceduralID", 0), Val("RoomID", 0), Val("PedDensity", 0), new XElement("Flags", "NONE"), Val("MaterialColourIndex", 0), Val("Unk", 0))),
            new XElement("Vertices", "\n" + string.Join("\n", corners.Select(v => $"{F(v.X)}, {F(v.Y)}, {F(v.Z)}")) + "\n"),
            new XElement("Polygons", Enumerable.Range(0, 12).Select(t => new XElement("Triangle",
                new XAttribute("m", "0"), new XAttribute("v1", tris[t * 3]), new XAttribute("v2", tris[t * 3 + 1]), new XAttribute("v3", tris[t * 3 + 2]),
                new XAttribute("f1", "0"), new XAttribute("f2", "0"), new XAttribute("f3", "0")))));
        compChildren.Add(geo);
        var cmin = Vector3.Min(GetV3(composite.Element("BoxMin")), mn);
        var cmax = Vector3.Max(GetV3(composite.Element("BoxMax")), mx);
        composite.Element("BoxMin")?.ReplaceWith(V3("BoxMin", cmin));
        composite.Element("BoxMax")?.ReplaceWith(V3("BoxMax", cmax));
    }

    /// <summary>Rundweg-Test: .yft → XML → .yft ohne Änderung.</summary>
    public static object Roundtrip(string file, string outFile)
    {
        var d = Load(file, Path.Combine(Path.GetDirectoryName(outFile)!, "rt_" + Path.GetFileNameWithoutExtension(file)));
        var b = Save(d);
        File.WriteAllBytes(outFile, b);
        return new { size = b.Length };
    }
}
