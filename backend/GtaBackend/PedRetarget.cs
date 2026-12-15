using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Kleidung männlich ⇄ weiblich anpassen – ohne Blender (Ersatz für blender/clothing_convert.py).
/// 1. Skelett: Jeder Punkt folgt über seine Bone-Gewichte dem Unterschied der beiden Grundhaltungen.
/// 2. Körperform: Abstand zwischen angepasstem Ausgangskörper und Zielkörper wird geglättet übertragen.
/// 3. Abstand: Punkte, die danach in der Haut liegen, werden herausgedrückt.
/// </summary>
public static class PedRetarget
{
    static readonly string[] FitComps = { "head", "uppr", "lowr", "feet" };

    // ------------------------------------------------------------------ Skelett

    public class Skel
    {
        public string[] Names;
        public Matrix[] Abs;
        public Dictionary<string, int> Index = new(StringComparer.OrdinalIgnoreCase);
    }

    public static Skel LoadSkeleton(string yftFile)
    {
        var yft = new YftFile();
        yft.Load(File.ReadAllBytes(yftFile));
        var bones = yft.Fragment?.Drawable?.Skeleton?.Bones?.Items ?? throw new UserError("Das Ped-Skelett konnte nicht gelesen werden.");
        var s = new Skel { Names = new string[bones.Length], Abs = new Matrix[bones.Length] };
        for (int i = 0; i < bones.Length; i++)
        {
            var b = bones[i];
            var q = b.Rotation; q.Normalize();
            var m = Matrix.Scaling(b.Scale) * Matrix.RotationQuaternion(q) * Matrix.Translation(b.Translation);
            int p = b.ParentIndex;
            s.Abs[i] = p >= 0 && p < i ? m * s.Abs[p] : m;
            s.Names[i] = b.Name;
            s.Index.TryAdd(b.Name ?? $"#{i}", i);
        }
        return s;
    }

    // ------------------------------------------------------------------ Netz lesen

    class Vert
    {
        public DrawableGeometry Geo;
        public int Index;
        public Vector3 P;                       // Modellraum (Grundhaltung)
        public (int bone, float w)[] Weights;   // Skelett-Indizes, normiert
    }

    class Part
    {
        public DrawableModel Model;
        public bool Skin;
        public int RigidBone;
        public List<Vert> Verts = new();
        public List<int> Tris = new();
    }

    static bool HasPos(VertexData vd) => vd?.Info != null && vd.VertexBytes != null && vd.Info.GetComponentType(0) == VertexComponentType.Float3;

    static Vector3 Pos(VertexData vd, int v)
    {
        int o = v * vd.Info.Stride + vd.Info.GetComponentOffset(0);
        var b = vd.VertexBytes;
        return new Vector3(BitConverter.ToSingle(b, o), BitConverter.ToSingle(b, o + 4), BitConverter.ToSingle(b, o + 8));
    }

    static void SetPos(VertexData vd, int v, Vector3 p)
    {
        int o = v * vd.Info.Stride + vd.Info.GetComponentOffset(0);
        BitConverter.TryWriteBytes(new Span<byte>(vd.VertexBytes, o, 4), p.X);
        BitConverter.TryWriteBytes(new Span<byte>(vd.VertexBytes, o + 4, 4), p.Y);
        BitConverter.TryWriteBytes(new Span<byte>(vd.VertexBytes, o + 8, 4), p.Z);
    }

    static byte[] Raw4(VertexData vd, int v, int c)
    {
        int o = v * vd.Info.Stride + vd.Info.GetComponentOffset(c);
        var b = vd.VertexBytes;
        return o + 4 <= b.Length ? new[] { b[o], b[o + 1], b[o + 2], b[o + 3] } : new byte[4];
    }

    static (int, float)[] Weights(DrawableGeometry g, int v)
    {
        var vd = g.VertexData;
        var flags = vd.Info.Flags;
        bool hasW = (flags & (1u << 1)) != 0, hasI = (flags & (1u << 2)) != 0;
        if (!hasI) return Array.Empty<(int, float)>();
        var bi = Raw4(vd, v, 2);
        var bw = hasW ? Raw4(vd, v, 1) : new byte[] { 255, 0, 0, 0 };
        var list = new List<(int, float)>(4);
        float total = 0;
        for (int k = 0; k < 4; k++)
        {
            if (bw[k] < 1) continue;
            int local = bi[k];
            int bone = g.BoneIds != null && local < g.BoneIds.Length ? g.BoneIds[local] : local;
            float w = bw[k] / 255f;
            int existing = list.FindIndex(x => x.Item1 == bone);
            if (existing >= 0) list[existing] = (bone, list[existing].Item2 + w); else list.Add((bone, w));
            total += w;
        }
        if (total <= 0) return Array.Empty<(int, float)>();
        for (int k = 0; k < list.Count; k++) list[k] = (list[k].Item1, list[k].Item2 / total);
        return list.ToArray();
    }

    static IEnumerable<(DrawableModel m, bool high)> Models(DrawableBase d, bool allLods)
    {
        var dm = d?.DrawableModels;
        var seen = new HashSet<DrawableModel>();
        var lists = allLods ? new[] { dm?.High, dm?.Med, dm?.Low, dm?.VLow } : new[] { dm?.High };
        bool first = true;
        foreach (var l in lists)
        {
            foreach (var m in l ?? Array.Empty<DrawableModel>()) if (m != null && seen.Add(m)) yield return (m, first);
            first = false;
        }
        if (seen.Count == 0) foreach (var m in d?.AllModels ?? Array.Empty<DrawableModel>()) if (m != null && seen.Add(m)) yield return (m, true);
    }

    static List<Part> ReadParts(DrawableBase d, Skel skel, bool allLods)
    {
        var parts = new List<Part>();
        foreach (var (m, _) in Models(d, allLods))
        {
            bool skin = ((m.SkeletonBinding >> 8) & 0xFF) > 0;
            int bone = (int)((m.SkeletonBinding >> 24) & 0xFF);
            var part = new Part { Model = m, Skin = skin, RigidBone = bone };
            foreach (var g in m.Geometries ?? Array.Empty<DrawableGeometry>())
            {
                var vd = g?.VertexData;
                var idx = g?.IndexBuffer?.Indices;
                if (!HasPos(vd) || idx == null) continue;
                int off = part.Verts.Count;
                for (int v = 0; v < vd.VertexCount; v++)
                {
                    var p = Pos(vd, v);
                    (int, float)[] w;
                    if (skin) w = Weights(g, v);
                    else
                    {
                        w = new[] { (bone, 1f) };
                        if (bone < skel.Abs.Length) p = Vector3.TransformCoordinate(p, skel.Abs[bone]);
                    }
                    part.Verts.Add(new Vert { Geo = g, Index = v, P = p, Weights = w });
                }
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    if (idx[t] >= vd.VertexCount || idx[t + 1] >= vd.VertexCount || idx[t + 2] >= vd.VertexCount) continue;
                    part.Tris.Add(off + idx[t]); part.Tris.Add(off + idx[t + 1]); part.Tris.Add(off + idx[t + 2]);
                }
            }
            if (part.Verts.Count > 0) parts.Add(part);
        }
        return parts;
    }

    class Body
    {
        public List<Vector3> P = new();
        public List<(int, float)[]> W = new();
        public List<int> Tris = new();
    }

    static Body LoadBody(string dir, Skel skel, List<string> warnings)
    {
        var body = new Body();
        foreach (var comp in FitComps)
        {
            var file = Directory.Exists(dir) ? Directory.GetFiles(dir, $"{comp}_000_*.ydd").OrderBy(x => x).FirstOrDefault() : null;
            if (file == null) { warnings.Add($"Grundteil {comp} fehlt; die Anpassung dort ist ungenauer."); continue; }
            try
            {
                var ydd = new YddFile();
                ydd.Load(File.ReadAllBytes(file));
                foreach (var d in ydd.Drawables ?? Array.Empty<Drawable>())
                    foreach (var part in ReadParts(d, skel, false))
                    {
                        int off = body.P.Count;
                        foreach (var v in part.Verts) { body.P.Add(v.P); body.W.Add(v.Weights); }
                        foreach (var t in part.Tris) body.Tris.Add(off + t);
                    }
            }
            catch (Exception ex) { warnings.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        return body;
    }

    // ------------------------------------------------------------------ Räumliche Suche

    /// <summary>Gitter über Dreiecke: nächster Punkt auf der Oberfläche (wie Blenders BVHTree.find_nearest).</summary>
    class TriGrid
    {
        const float Cell = 0.04f;
        readonly List<Vector3> p; readonly List<int> t;
        readonly Dictionary<(int, int, int), List<int>> cells = new();

        public TriGrid(List<Vector3> points, List<int> tris)
        {
            p = points; t = tris;
            for (int i = 0; i + 2 < tris.Count; i += 3)
            {
                var a = p[tris[i]]; var b = p[tris[i + 1]]; var c = p[tris[i + 2]];
                var mn = Vector3.Min(a, Vector3.Min(b, c)); var mx = Vector3.Max(a, Vector3.Max(b, c));
                var k0 = Key(mn); var k1 = Key(mx);
                for (int x = k0.Item1; x <= k1.Item1; x++)
                    for (int y = k0.Item2; y <= k1.Item2; y++)
                        for (int z = k0.Item3; z <= k1.Item3; z++)
                        {
                            if (!cells.TryGetValue((x, y, z), out var l)) cells[(x, y, z)] = l = new List<int>();
                            l.Add(i);
                        }
            }
        }

        static (int, int, int) Key(Vector3 v) => ((int)MathF.Floor(v.X / Cell), (int)MathF.Floor(v.Y / Cell), (int)MathF.Floor(v.Z / Cell));

        /// <summary>Nächster Oberflächenpunkt und Flächennormale innerhalb von maxDist, sonst null.</summary>
        public (Vector3 loc, Vector3 normal)? Nearest(Vector3 q, float maxDist)
        {
            var k = Key(q);
            int maxRing = (int)MathF.Ceiling(maxDist / Cell) + 1;
            float best = maxDist * maxDist; int bestTri = -1; Vector3 bestLoc = default;
            var tested = new HashSet<int>();
            for (int r = 0; r <= maxRing; r++)
            {
                for (int x = -r; x <= r; x++)
                    for (int y = -r; y <= r; y++)
                        for (int z = -r; z <= r; z++)
                        {
                            if (Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) != r) continue;
                            if (!cells.TryGetValue((k.Item1 + x, k.Item2 + y, k.Item3 + z), out var l)) continue;
                            foreach (var ti in l)
                            {
                                if (!tested.Add(ti)) continue;
                                var c = ClosestOnTriangle(q, p[t[ti]], p[t[ti + 1]], p[t[ti + 2]]);
                                float d = Vector3.DistanceSquared(q, c);
                                if (d < best) { best = d; bestTri = ti; bestLoc = c; }
                            }
                        }
                // Alles innerhalb von r·Cell ist vollständig geprüft
                if (bestTri >= 0 && MathF.Sqrt(best) <= r * Cell) break;
            }
            if (bestTri < 0) return null;
            var n = Vector3.Cross(p[t[bestTri + 1]] - p[t[bestTri]], p[t[bestTri + 2]] - p[t[bestTri]]);
            if (n.LengthSquared() > 1e-20f) n.Normalize(); else n = Vector3.UnitZ;
            return (bestLoc, n);
        }

        static Vector3 ClosestOnTriangle(Vector3 pt, Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a; var ac = c - a; var ap = pt - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return a;
            var bp = pt - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
            var cp = pt - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            float denom = 1f / (va + vb + vc);
            return a + ab * (vb * denom) + ac * (vc * denom);
        }
    }

    /// <summary>Gitter über Punkte: k nächste Nachbarn (wie Blenders KDTree.find_n).</summary>
    class PointGrid
    {
        const float Cell = 0.05f;
        readonly List<Vector3> p;
        readonly Dictionary<(int, int, int), List<int>> cells = new();
        public PointGrid(List<Vector3> points)
        {
            p = points;
            for (int i = 0; i < p.Count; i++)
            {
                var k = Key(p[i]);
                if (!cells.TryGetValue(k, out var l)) cells[k] = l = new List<int>();
                l.Add(i);
            }
        }
        static (int, int, int) Key(Vector3 v) => ((int)MathF.Floor(v.X / Cell), (int)MathF.Floor(v.Y / Cell), (int)MathF.Floor(v.Z / Cell));

        public List<(int idx, float dist)> Nearest(Vector3 q, int n, int maxRing = 40)
        {
            var k = Key(q);
            var found = new List<(int, float)>();
            for (int r = 0; r <= maxRing; r++)
            {
                for (int x = -r; x <= r; x++)
                    for (int y = -r; y <= r; y++)
                        for (int z = -r; z <= r; z++)
                        {
                            if (Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) != r) continue;
                            if (!cells.TryGetValue((k.Item1 + x, k.Item2 + y, k.Item3 + z), out var l)) continue;
                            foreach (var i in l) found.Add((i, Vector3.Distance(q, p[i])));
                        }
                if (found.Count >= n)
                {
                    found.Sort((a, b) => a.Item2.CompareTo(b.Item2));
                    if (found[n - 1].Item2 <= r * Cell) break;
                }
            }
            found.Sort((a, b) => a.Item2.CompareTo(b.Item2));
            return found.Count > n ? found.GetRange(0, n) : found;
        }
    }

    // ------------------------------------------------------------------ Hilfen

    static List<Vector3> Retarget(IList<Vector3> pts, IList<(int, float)[]> wts, Dictionary<int, Matrix> deltas, Matrix? fallback)
    {
        var res = new List<Vector3>(pts.Count);
        for (int i = 0; i < pts.Count; i++)
        {
            var total = Vector3.Zero; float used = 0;
            foreach (var (bone, w) in wts[i])
            {
                if (!deltas.TryGetValue(bone, out var d)) continue;
                total += Vector3.TransformCoordinate(pts[i], d) * w;
                used += w;
            }
            res.Add(used > 0 ? total / used : fallback.HasValue ? Vector3.TransformCoordinate(pts[i], fallback.Value) : pts[i]);
        }
        return res;
    }

    static List<int>[] Neighbours(int count, List<int> tris)
    {
        var sets = new HashSet<int>[count];
        for (int i = 0; i < count; i++) sets[i] = new HashSet<int>();
        for (int t = 0; t + 2 < tris.Count; t += 3)
        {
            int a = tris[t], b = tris[t + 1], c = tris[t + 2];
            sets[a].Add(b); sets[a].Add(c); sets[b].Add(a); sets[b].Add(c); sets[c].Add(a); sets[c].Add(b);
        }
        return sets.Select(s => s.ToList()).ToArray();
    }

    static Vector3[] Smooth(Vector3[] values, List<int>[] nb, int iterations)
    {
        for (int it = 0; it < Math.Max(0, iterations); it++)
        {
            var next = new Vector3[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                if (nb[i].Count == 0) { next[i] = values[i]; continue; }
                var s = Vector3.Zero;
                foreach (var j in nb[i]) s += values[j];
                next[i] = values[i] * 0.5f + s / nb[i].Count * 0.5f;
            }
            values = next;
        }
        return values;
    }

    /// <summary>Gleiche Positionen (Nähte, getrennte Geometrien) bekommen denselben Wert – sonst reißt das Teil auf.</summary>
    static Vector3[] Unify(List<Vector3> points, Vector3[] values)
    {
        var groups = new Dictionary<(long, long, long), List<int>>();
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var k = ((long)MathF.Round(p.X * 1e5f), (long)MathF.Round(p.Y * 1e5f), (long)MathF.Round(p.Z * 1e5f));
            if (!groups.TryGetValue(k, out var l)) groups[k] = l = new List<int>();
            l.Add(i);
        }
        var res = (Vector3[])values.Clone();
        foreach (var idx in groups.Values)
        {
            if (idx.Count < 2) continue;
            var mean = Vector3.Zero;
            foreach (var i in idx) mean += values[i];
            mean /= idx.Count;
            foreach (var i in idx) res[i] = mean;
        }
        return res;
    }

    // ------------------------------------------------------------------ Hauptablauf

    /// <summary>Passt ein Kleidungsstück (.ydd) an den anderen Freemode-Körper an und speichert es als outFile.</summary>
    public static object Convert(string yddFile, string srcSkelFile, string dstSkelFile, string srcBaseDir, string dstBaseDir, string outFile,
        float fit = 1f, float clearance = 0.003f, int iterations = 4)
    {
        fit = Math.Clamp(fit, 0f, 1f);
        clearance = Math.Clamp(clearance, 0f, 0.03f);
        iterations = Math.Clamp(iterations, 0, 20);
        var warnings = new List<string>();

        Program.Progress("Skelette werden gelesen …", 15);
        var srcSkel = LoadSkeleton(srcSkelFile);
        var dstSkel = LoadSkeleton(dstSkelFile);

        var data = File.ReadAllBytes(yddFile);
        if (data.Length < 4 || data[0] != 'R') throw new UserError("Das Modell ist verschlüsselt (Escrow).");
        var ydd = new YddFile();
        ydd.Load(data);
        var drawables = (ydd.Drawables ?? Array.Empty<Drawable>()).Where(d => d != null).ToList();
        if (drawables.Count != 1) throw new UserError("Die Datei enthält nicht genau ein Kleidungsstück.");
        var drawable = drawables[0];
        var parts = ReadParts(drawable, srcSkel, true);
        if (parts.Count == 0) throw new UserError("Das Kleidungsstück enthält kein Modell.");

        // Skelett-Indizes Quelle → Ziel (über Bone-Namen)
        var map = new Dictionary<int, int>();
        for (int i = 0; i < srcSkel.Names.Length; i++)
            if (srcSkel.Names[i] != null && dstSkel.Index.TryGetValue(srcSkel.Names[i], out var j)) map[i] = j;
        var usedBones = parts.SelectMany(p => p.Verts).SelectMany(v => v.Weights).Select(w => w.bone).Distinct().ToList();
        var missing = usedBones.Where(b => !map.ContainsKey(b)).Select(b => b < srcSkel.Names.Length ? srcSkel.Names[b] : $"#{b}").ToList();
        if (missing.Count > 0) throw new UserError("Das Zielskelett kennt diese Bones nicht: " + string.Join(", ", missing.Take(8)));

        // Unterschied der Grundhaltungen je Bone (Zeilenvektoren: p · inv(src) · dst)
        var deltas = new Dictionary<int, Matrix>();
        foreach (var (s, d) in map) deltas[s] = Matrix.Invert(srcSkel.Abs[s]) * dstSkel.Abs[d];

        Program.Progress("Grundkörper werden gelesen …", 30);
        var srcBody = LoadBody(srcBaseDir, srcSkel, warnings);
        var dstBody = LoadBody(dstBaseDir, dstSkel, warnings);
        if (srcBody.P.Count == 0 || dstBody.P.Count == 0) throw new UserError("Die Grundkörper konnten nicht geladen werden.");

        Program.Progress("Skelett wird übertragen …", 45);
        int unweighted = 0;
        var retargeted = new List<List<Vector3>>();
        foreach (var part in parts)
        {
            var pts = part.Verts.Select(v => v.P).ToList();
            var wts = part.Verts.Select(v => v.Weights).ToList();
            unweighted += wts.Count(w => w.Length == 0);
            Matrix? fallback = null;
            if (wts.Any(w => w.Length == 0))
            {
                var centre = Vector3.Zero; foreach (var p in pts) centre += p; centre /= pts.Count;
                int nearest = deltas.Keys.OrderBy(b => Vector3.DistanceSquared(srcSkel.Abs[b].TranslationVector, centre)).First();
                fallback = deltas[nearest];
            }
            retargeted.Add(Retarget(pts, wts, deltas, fallback));
        }
        var bodyRt = Retarget(srcBody.P, srcBody.W, deltas, null);

        Program.Progress("Körperform wird angepasst …", 60);
        var tGrid = new TriGrid(dstBody.P, dstBody.Tris);
        var sGrid = new TriGrid(srcBody.P, srcBody.Tris);
        var disp = new Vector3[bodyRt.Count];
        for (int i = 0; i < bodyRt.Count; i++)
        {
            var hit = tGrid.Nearest(bodyRt[i], 0.15f);
            if (hit == null) continue;
            var d = hit.Value.loc - bodyRt[i];
            if (d.Length() > 0.08f) { d.Normalize(); d *= 0.08f; }
            disp[i] = d;
        }
        var kd = new PointGrid(bodyRt);

        var shifts = new List<float>();
        for (int pi = 0; pi < parts.Count; pi++)
        {
            var part = parts[pi];
            var orig = part.Verts.Select(v => v.P).ToList();
            var rt = retargeted[pi];
            var nb = Neighbours(orig.Count, part.Tris);
            var moves = new Vector3[orig.Count];
            for (int i = 0; i < rt.Count; i++)
            {
                if (fit <= 0) continue;
                var hits = kd.Nearest(rt[i], 8);
                if (hits.Count == 0) continue;
                var total = Vector3.Zero; float wsum = 0;
                foreach (var (idx, dist) in hits)
                {
                    float w = 1f / (dist * dist + 1e-6f);
                    total += disp[idx] * w; wsum += w;
                }
                float reach = hits[0].dist;
                float falloff = reach <= 0.06f ? 1f : Math.Max(0.35f, 1f - (reach - 0.06f) / 0.3f * 0.65f);
                moves[i] = total / wsum * falloff * fit;
            }
            moves = Unify(orig, Smooth(moves, nb, iterations));
            var fitted = new Vector3[rt.Count];
            for (int i = 0; i < rt.Count; i++) fitted[i] = rt[i] + moves[i];

            var pushes = new Vector3[rt.Count];
            for (int i = 0; i < rt.Count; i++)
            {
                var before = sGrid.Nearest(orig[i], 0.1f);
                var after = tGrid.Nearest(fitted[i], 0.1f);
                if (before == null || after == null) continue;
                float og = Vector3.Dot(orig[i] - before.Value.loc, before.Value.normal);
                if (og <= -0.01f) continue;
                float wanted = Math.Max(clearance, Math.Min(og, 0.02f));
                float gap = Vector3.Dot(fitted[i] - after.Value.loc, after.Value.normal);
                if (gap < wanted) pushes[i] = after.Value.normal * Math.Min(wanted - gap, 0.05f);
            }
            pushes = Unify(orig, Smooth(pushes, nb, Math.Min(2, iterations)));

            // Zurückschreiben (starre Teile wieder relativ zum Ziel-Bone)
            Matrix? inv = null;
            if (!part.Skin && map.TryGetValue(part.RigidBone, out var db)) inv = Matrix.Invert(dstSkel.Abs[db]);
            for (int i = 0; i < rt.Count; i++)
            {
                var r = fitted[i] + pushes[i];
                shifts.Add(Vector3.Distance(r, orig[i]));
                var v = part.Verts[i];
                SetPos(v.Geo.VertexData, v.Index, inv.HasValue ? Vector3.TransformCoordinate(r, inv.Value) : r);
            }
        }

        Program.Progress("Bone-Zuordnung und Grenzen werden aktualisiert …", 85);
        RemapBones(drawable, map);
        UpdateBounds(drawable);

        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        File.WriteAllBytes(outFile, ydd.Save());
        if (unweighted > 0) warnings.Add($"{unweighted} Punkte ohne Bone-Gewicht folgten dem nächstgelegenen Bone.");
        return new
        {
            ok = true,
            file = outFile,
            warnings,
            maxShiftCm = Math.Round((shifts.Count > 0 ? shifts.Max() : 0) * 100, 2),
            meanShiftCm = Math.Round((shifts.Count > 0 ? shifts.Average() : 0) * 100, 2),
        };
    }

    /// <summary>Skelett-Indizes in BoneIds / Blend-Indizes / SkeletonBinding auf das Zielskelett umstellen (falls die Reihenfolge abweicht).</summary>
    static void RemapBones(DrawableBase d, Dictionary<int, int> map)
    {
        if (map.All(kv => kv.Key == kv.Value)) return;
        foreach (var (m, _) in Models(d, true))
        {
            bool skin = ((m.SkeletonBinding >> 8) & 0xFF) > 0;
            if (!skin)
            {
                int bone = (int)((m.SkeletonBinding >> 24) & 0xFF);
                if (map.TryGetValue(bone, out var nb) && nb < 256) m.SkeletonBinding = (m.SkeletonBinding & 0x00FFFFFF) | ((uint)nb << 24);
                continue;
            }
            foreach (var g in m.Geometries ?? Array.Empty<DrawableGeometry>())
            {
                if (g == null) continue;
                if (g.BoneIds != null)
                {
                    for (int i = 0; i < g.BoneIds.Length; i++)
                        if (map.TryGetValue(g.BoneIds[i], out var nb)) g.BoneIds[i] = (ushort)nb;
                    continue;
                }
                var vd = g.VertexData;
                if (vd?.Info == null || (vd.Info.Flags & (1u << 2)) == 0) continue;
                int off = vd.Info.GetComponentOffset(2);
                for (int v = 0; v < vd.VertexCount; v++)
                {
                    int o = v * vd.Info.Stride + off;
                    for (int k = 0; k < 4 && o + k < vd.VertexBytes.Length; k++)
                        if (map.TryGetValue(vd.VertexBytes[o + k], out var nb) && nb < 256) vd.VertexBytes[o + k] = (byte)nb;
                }
            }
        }
    }

    /// <summary>Grenzen von Geometrien, Modellen und Drawable aus den Punkten neu berechnen.</summary>
    public static void UpdateBounds(DrawableBase d)
    {
        var all = new List<Vector3>();
        foreach (var (m, high) in Models(d, true))
        {
            var geos = m.Geometries ?? Array.Empty<DrawableGeometry>();
            var boxes = new List<AABB_s>();
            var mmin = new Vector3(float.MaxValue); var mmax = new Vector3(float.MinValue);
            foreach (var g in geos)
            {
                var gmin = new Vector3(float.MaxValue); var gmax = new Vector3(float.MinValue);
                var vd = g?.VertexData;
                if (HasPos(vd))
                    for (int v = 0; v < vd.VertexCount; v++)
                    {
                        var p = Pos(vd, v);
                        gmin = Vector3.Min(gmin, p); gmax = Vector3.Max(gmax, p);
                        if (high) all.Add(p);
                    }
                if (gmin.X > gmax.X) { gmin = gmax = Vector3.Zero; }
                var box = new AABB_s { Min = new Vector4(gmin, g?.AABB.Min.W ?? 0), Max = new Vector4(gmax, g?.AABB.Max.W ?? 0) };
                if (g != null) g.AABB = box;
                boxes.Add(box);
                mmin = Vector3.Min(mmin, gmin); mmax = Vector3.Max(mmax, gmax);
            }
            if (m.BoundsData != null && boxes.Count > 0)
            {
                if (m.BoundsData.Length == boxes.Count) for (int i = 0; i < boxes.Count; i++) m.BoundsData[i] = boxes[i];
                else if (m.BoundsData.Length == boxes.Count + 1)
                {
                    m.BoundsData[0] = new AABB_s { Min = new Vector4(mmin, m.BoundsData[0].Min.W), Max = new Vector4(mmax, m.BoundsData[0].Max.W) };
                    for (int i = 0; i < boxes.Count; i++) m.BoundsData[i + 1] = boxes[i];
                }
            }
        }
        if (all.Count == 0) return;
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var p in all) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        var c = (min + max) / 2;
        float r = 0;
        foreach (var p in all) r = Math.Max(r, Vector3.Distance(c, p));
        d.BoundingBoxMin = min; d.BoundingBoxMax = max; d.BoundingCenter = c; d.BoundingSphereRadius = r;
    }
}
