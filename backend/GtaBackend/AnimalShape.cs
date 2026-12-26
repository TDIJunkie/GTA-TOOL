using System.Globalization;
using System.Text;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Form eines Tieres: Teile zusammenlegen/aufteilen (Hunde liegen in GTA in Einzelteilen), umbenennen, Größe ändern.
/// Beim Vergrößern müssen Modell, Skelett, Ragdoll und die Animationen (Becken-Höhe, Laufweg) zusammen wachsen.
/// </summary>
public static class AnimalShape
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------------ Teile zusammenlegen

    static YddFile LoadYdd(string file)
    {
        var data = File.ReadAllBytes(file);
        if (data.Length < 4 || data[0] != 'R' || data[1] != 'S') throw new UserError($"{Path.GetFileName(file)} ist verschlüsselt (Escrow) oder beschädigt.");
        var y = new YddFile();
        y.Load(data);
        if (y.DrawableDict?.Drawables?.data_items == null) throw new UserError($"{Path.GetFileName(file)} enthält kein Modell.");
        return y;
    }

    static byte[] Build(IEnumerable<(uint hash, Drawable d)> parts)
    {
        var list = parts.GroupBy(p => p.hash).Select(g => g.First()).OrderBy(p => p.hash).ToList();
        var dict = new DrawableDictionary
        {
            Hashes = list.Select(p => p.hash).ToArray(),
            Drawables = new ResourcePointerArray64<Drawable> { data_items = list.Select(p => p.d).ToArray() },
        };
        return new YddFile { DrawableDict = dict }.Save();
    }

    static IEnumerable<(uint hash, Drawable d)> Parts(string file)
    {
        var y = LoadYdd(file);
        var d = y.DrawableDict.Drawables.data_items;
        for (int i = 0; i < d.Length; i++) if (d[i] != null) yield return (y.DrawableDict.Hashes[i], d[i]);
    }

    /// <summary>Mehrere Modelldateien (head_000_r.ydd, uppr_000_u.ydd …) in eine schreiben.</summary>
    public static void MergeModels(List<string> files, string outFile)
    {
        if (files.Count == 1) { File.Copy(files[0], outFile, true); return; }
        File.WriteAllBytes(outFile, Build(files.SelectMany(Parts)));
    }

    public static void MergeTextures(List<string> files, string outFile)
    {
        if (files.Count == 1) { File.Copy(files[0], outFile, true); return; }
        var all = new List<Texture>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
            foreach (var t in Textures.TexList(Textures.Open(f)))
                if (seen.Add(t.Name)) all.Add(t);
        var ytd = new YtdFile { TextureDict = new TextureDictionary() };
        ytd.TextureDict.BuildFromTextureList(all);
        File.WriteAllBytes(outFile, ytd.Save());
    }

    /// <summary>Zusammengelegtes Modell wieder auf die ursprünglichen Dateien verteilen. Rückgabe: geänderte Dateien.</summary>
    public static List<string> SplitModels(string merged, List<string> targets, string backupDir)
    {
        var parts = Parts(merged).ToDictionary(p => p.hash, p => p.d);
        var done = new List<string>();
        foreach (var t in targets)
        {
            var mine = Parts(t).Select(p => p.hash).ToList();
            var have = mine.Where(parts.ContainsKey).ToList();
            if (have.Count == 0) continue;
            var bytes = Build(have.Select(h => (h, parts[h])));
            Session.Backup(t, backupDir);
            File.WriteAllBytes(t, bytes);
            done.Add(t);
        }
        return done;
    }

    // ------------------------------------------------------------------ Umbenennen

    /// <summary>Interne Namen der .yft anpassen (Fragment und Ragdoll tragen den Modellnamen).</summary>
    public static void RenameYft(string file, string name)
    {
        var y = new YftFile();
        y.Load(File.ReadAllBytes(file));
        if (y.Fragment == null) throw new UserError($"{Path.GetFileName(file)} konnte nicht gelesen werden.");
        y.Fragment.Name = "pack:/" + name;
        foreach (var lod in new[] { y.Fragment.PhysicsLODGroup?.PhysicsLOD1, y.Fragment.PhysicsLODGroup?.PhysicsLOD2, y.Fragment.PhysicsLODGroup?.PhysicsLOD3 })
            if (lod?.Archetype1 != null) lod.Archetype1.Name = name;
        File.WriteAllBytes(file, y.Save());
    }

    // ------------------------------------------------------------------ Größe

    public static void ScaleModel(string file, float k)
    {
        var y = LoadYdd(file);
        foreach (var d in y.DrawableDict.Drawables.data_items)
        {
            if (d == null) continue;
            var seen = new HashSet<VertexData>();
            foreach (var m in d.AllModels ?? Array.Empty<DrawableModel>())
                foreach (var g in m?.Geometries ?? Array.Empty<DrawableGeometry>())
                {
                    var vd = g?.VertexData;
                    if (vd?.Info == null || !seen.Add(vd) || vd.Info.GetComponentType(0) != VertexComponentType.Float3) continue;
                    int off = vd.Info.GetComponentOffset(0), stride = vd.Info.Stride;
                    for (int v = 0; v < vd.VertexCount; v++)
                        for (int c = 0; c < 3; c++)
                        {
                            int o = v * stride + off + c * 4;
                            BitConverter.TryWriteBytes(new Span<byte>(vd.VertexBytes, o, 4), BitConverter.ToSingle(vd.VertexBytes, o) * k);
                        }
                }
            if (d.Skeleton?.Bones?.Items != null)
            {
                foreach (var b in d.Skeleton.Bones.Items) b.Translation *= k;
                d.Skeleton.TransformationsInverted = Scaled(d.Skeleton.TransformationsInverted, k);
                d.Skeleton.Transformations = Scaled(d.Skeleton.Transformations, k);
            }
            PedRetarget.UpdateBounds(d);
        }
        File.WriteAllBytes(file, y.Save());
    }

    /// <summary>Verschiebungsanteil einer Matrixliste skalieren (CodeWalker legt ihn je nach Tabelle in Zeile oder Spalte 4 ab).</summary>
    static Matrix[] Scaled(Matrix[] list, float k)
    {
        if (list == null) return null;
        var r = (Matrix[])list.Clone();
        for (int i = 0; i < r.Length; i++)
        {
            r[i].M41 *= k; r[i].M42 *= k; r[i].M43 *= k;
            r[i].M14 *= k; r[i].M24 *= k; r[i].M34 *= k;
        }
        return r;
    }

    // Längen wachsen mit k, Flächen mit k², Gewicht und Rauminhalt mit k³, Trägheit (Gewicht × Länge²) mit k⁵
    static readonly Dictionary<string, int> Power = new()
    {
        ["Translation"] = 1, ["BoxMin"] = 1, ["BoxMax"] = 1, ["BoxCenter"] = 1, ["SphereCenter"] = 1, ["SphereRadius"] = 1, ["Margin"] = 1,
        ["PositionOffset"] = 1, ["Unknown40"] = 0, ["Volume"] = 3, ["Inertia"] = 2, ["Mass"] = 3, ["MassInv"] = -3, ["PristineMass"] = 3,
        ["InertiaTensorInv"] = -5,
    };

    /// <summary>Skelett und Ragdoll der .yft vergrößern/verkleinern.</summary>
    public static void ScaleSkeleton(string file, float k, string workDir)
    {
        var y = new YftFile();
        y.Load(File.ReadAllBytes(file));
        Directory.CreateDirectory(workDir);
        var doc = XDocument.Parse(YftXml.GetXml(y, workDir));
        foreach (var e in doc.Descendants().ToList())
        {
            var n = e.Name.LocalName;
            bool physics = e.Ancestors("Physics").Any();
            if (n == "Translation") { Mul(e, k); continue; }
            if (!physics) continue;
            bool joint = e.Parent?.Parent?.Name.LocalName == "Joints";
            if (joint)
            {
                // Gelenk: Achsen bleiben, der Drehpunkt (vierter Wert „NaN“) wandert mit
                if (e.Attribute("w")?.Value == "NaN") Mul(e, k);
                continue;
            }
            if (n == "InertiaTensor")
            {
                var w = e.Attribute("w");
                Mul(e, MathF.Pow(k, 5));
                if (w != null) w.Value = S(P(w.Value) * k * k * k);
                continue;
            }
            if (n == "UnknownVectors") { e.Value = Rows(e.Value, 4, (v, _, c) => v * MathF.Pow(k, c == 3 ? 3 : 5), ", "); continue; }
            if (n is "CompositeTransform" || (n == "Item" && e.Parent?.Name.LocalName == "Transforms"))
            { e.Value = Rows(e.Value, 4, (v, r, c) => r == 3 && c < 3 ? v * k : v, " "); continue; }
            if (n == "Matrix" && e.Parent?.Name.LocalName == "Drawable") { e.Value = Rows(e.Value, 3, (v, r, _) => r == 3 ? v * k : v, " "); continue; }
            if (Power.TryGetValue(n, out var p) && p != 0) Mul(e, MathF.Pow(k, p));
        }
        var x = new System.Xml.XmlDocument();
        x.LoadXml(doc.ToString());
        var ny = XmlYft.GetYft(x, workDir);
        File.WriteAllBytes(file, ny.Save());
        Textures.TryDelete(workDir);
    }

    static float P(string s) => float.TryParse(s, NumberStyles.Float, Inv, out var f) ? f : 0f;
    static string S(float f) => f.ToString("R", Inv);

    static void Mul(XElement e, float k)
    {
        foreach (var a in new[] { "value", "x", "y", "z" })
        {
            var at = e.Attribute(a);
            if (at == null || !float.TryParse(at.Value, NumberStyles.Float, Inv, out var v) || !float.IsFinite(v) || Math.Abs(v) > 1e30f) continue;
            at.Value = S(v * k);
        }
    }

    static string Rows(string text, int cols, Func<float, int, int, float> f, string sep)
    {
        var sb = new StringBuilder("\n");
        int r = 0;
        foreach (var line in text.Split('\n'))
        {
            var p = line.Split(new[] { ' ', ',', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < cols) continue;
            sb.Append(string.Join(sep, p.Select((t, c) => c < cols && float.TryParse(t, NumberStyles.Float, Inv, out var v) && float.IsFinite(v) ? S(f(v, r, c)) : t))).Append('\n');
            r++;
        }
        return sb.ToString();
    }

    /// <summary>Positionsspuren (Wurzel, Becken, Laufweg) einer Animationsdatei skalieren – Drehungen bleiben gleich.</summary>
    public static void ScaleAnimations(string file, float k)
    {
        var doc = XDocument.Parse(Animations.ToXml(file));
        foreach (var anim in doc.Root?.Element("Animations")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            var tracks = anim.Element("BoneIds")?.Elements("Item").Select(i => i.Element("Track")?.Attribute("value")?.Value).ToList();
            if (tracks == null) continue;
            foreach (var seq in anim.Element("Sequences")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            {
                var data = seq.Element("SequenceData")?.Elements("Item").ToList();
                if (data == null) continue;
                for (int i = 0; i < data.Count && i < tracks.Count; i++)
                {
                    if (tracks[i] is not ("0" or "5")) continue;
                    foreach (var ch in data[i].Element("Channels")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                        foreach (var e in ch.Elements())
                        {
                            if (e.Name.LocalName is "Quantum" or "Offset" or "Value") Mul(e, k);
                            else if (e.Name.LocalName == "Values")
                                e.Value = string.Join(" ", e.Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(v => S(P(v) * k)));
                        }
                }
            }
        }
        File.WriteAllBytes(file, Animations.FromXml(doc.ToString()));
    }

    // ------------------------------------------------------------------ Maße

    public static (Vector3 min, Vector3 max, int tris) Size(IEnumerable<string> models)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        int tris = 0;
        foreach (var f in models)
            foreach (var g in Clothing.Geometries(LoadYdd(f)))
            {
                var vd = g.VertexData;
                if (vd?.Info == null) continue;
                tris += (int)(g.IndexBuffer?.IndicesCount ?? 0) / 3;
                for (int v = 0; v < vd.VertexCount; v++) { var p = vd.GetVector3(v, 0); min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            }
        return min.X > max.X ? (Vector3.Zero, Vector3.Zero, 0) : (min, max, tris);
    }
}
