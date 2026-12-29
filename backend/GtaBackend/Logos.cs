using System.Text.RegularExpressions;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Markenzeichen vom Fahrzeug entfernen („Debadge“).
///  – Embleme und Schriftzüge sind meist eigene kleine Teile auf dem Lack: Ihre Dreiecke werden in allen Detailstufen auf Größe null gesetzt.
///    Der Aufbau des Modells (Geometrien, Vertices, Bones) bleibt dabei unverändert.
///  – Aufgemalte Logos (Felge, Lenkrad, Grill) stecken in der Textur: Die Stelle wird mit den Farben vom Rand geglättet.
/// „Sicher erkannt“ entscheidet der Texturname. GTA hat für Zeichen zwar ein eigenes Material (vehicle_badges), benutzt es aber auch für
/// Federn, Gitter, Nähte, Ketten, Schmutz und Bleche – solche Teile sind keine Logos, unklare werden nur vorgeschlagen.
/// </summary>
public static class Logos
{
    const uint BadgeShader = 4293327850; // vehicle_badges
    static readonly Regex Named = new(@"badge|bagde|logo|emblem|insignia|lettering|schriftzug|abzeichen|(^|_)brand(ing)?(_|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex NoLogo = new(@"spring|mesh|stitch|dirt|net(_|\d|$)|chain|wire|panel|interior|cargo|rivet|x?hatch|light|glass|seat|plate|grill|tyre|tire|trailer|fabric|leather|carpet|_pan(_|$)|vehicle_generic", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly uint Diffuse = JenkHash.GenHash("diffusesampler"), Bump = JenkHash.GenHash("bumpsampler"), Spec = JenkHash.GenHash("specsampler");

    public class Item
    {
        public string Id { get; set; }
        public string Kind { get; set; }      // auto = sicher erkannt · maybe = könnte ein Logo sein · manual = angeklickt
        public string Tag { get; set; }       // main oder Rad/Zusatzmodell
        public string Key { get; set; }       // Material (Shader|Textur)
        public string Name { get; set; }
        public string Where { get; set; }
        public float[] Min { get; set; }      // Lage im Raum des Teilmodells
        public float[] Max { get; set; }
        public float[] Center { get; set; }   // Mitte im Fahrzeug (GTA-Koordinaten)
        public int Triangles { get; set; }
        public string Mesh { get; set; }      // Dreiecke zum Markieren (float32, base64)
    }

    internal class Geo
    {
        public DrawableGeometry G; public string Tag, Key, Tex; public bool Auto, Badge, High, Paint; public Matrix Local; public List<Matrix> Places; public ShaderFX Shader;
    }

    class Comp { public Geo Geo; public List<int> Tris = new(); public Vector3 Min = new(float.MaxValue), Max = new(float.MinValue); public Vector3 Size => Max - Min; public Vector3 Mid => (Min + Max) / 2; }

    // ------------------------------------------------------------------ Modell lesen

    internal static YftFile Load(string sessionDir, string file)
    {
        if (Session.IsEncrypted(Path.GetDirectoryName(file)!, Path.GetFileName(file))) throw new UserError($"{Path.GetFileName(file)} ist verschlüsselt (Escrow) und kann nicht bearbeitet werden.");
        var y = new YftFile(); y.Load(File.ReadAllBytes(file));
        if (y.Fragment?.Drawable == null) throw new UserError($"{Path.GetFileName(file)} konnte nicht gelesen werden.");
        return y;
    }

    static string TexOf(ShaderFX s, uint sampler)
    {
        var ps = s?.ParametersList?.Parameters; var hs = s?.ParametersList?.Hashes;
        for (int i = 0; ps != null && hs != null && i < ps.Length && i < hs.Length; i++) if ((uint)hs[i] == sampler) return (ps[i].Data as TextureBase)?.Name;
        return null;
    }

    internal static List<Geo> Geos(YftFile yft)
    {
        var res = new List<Geo>();
        void Add(DrawableBase d, string tag, Matrix[] pose, List<Matrix> places)
        {
            var lists = new[] { d.DrawableModels?.High, d.DrawableModels?.Med, d.DrawableModels?.Low, d.DrawableModels?.VLow };
            for (int l = 0; l < lists.Length; l++)
                foreach (var m in lists[l] ?? Array.Empty<DrawableModel>())
                {
                    if (m?.Geometries == null) continue;
                    bool skin = ((m.SkeletonBinding >> 8) & 0xFF) > 0; int bone = (int)((m.SkeletonBinding >> 24) & 0xFF);
                    var local = pose != null && !skin && bone < pose.Length ? pose[bone] : Matrix.Identity;
                    foreach (var g in m.Geometries)
                    {
                        if (g?.VertexData?.Info == null || g.IndexBuffer?.Indices == null) continue;
                        var s = g.Shader ?? (d.ShaderGroup?.Shaders?.data_items is { } sh && g.ShaderID < sh.Length ? sh[g.ShaderID] : null);
                        uint h = s?.Name.Hash ?? 0; var tex = TexOf(s, Diffuse) ?? "";
                        bool paint = Model3D.PaintShaders.Contains(h);
                        res.Add(new Geo { G = g, Tag = tag, Tex = tex, Key = $"{h}|{tex.ToLowerInvariant()}", Paint = paint, High = l == 0, Local = local, Places = places, Shader = s,
                            Auto = !paint && Named.IsMatch(tex) && !tex.Contains("plate", StringComparison.OrdinalIgnoreCase), Badge = h == BadgeShader && !Named.IsMatch(tex) && !NoLogo.IsMatch(tex) });
                    }
                }
        }
        var frag = yft.Fragment;
        Add(frag.Drawable, "main", Model3D.PoseMatrices(frag.Drawable, frag), new() { Matrix.Identity });
        foreach (var grp in Model3D.Children(frag).GroupBy(c => c.d)) Add(grp.Key, grp.First().tag, null, grp.Select(c => c.m).ToList());
        return res;
    }

    internal static Vector3[] Points(Geo geo)
    {
        var vd = geo.G.VertexData; var res = new Vector3[vd.VertexCount];
        for (int i = 0; i < res.Length; i++) { var p = Model3D.Read(vd, i, 0); res[i] = Vector3.TransformCoordinate(new Vector3(p.X, p.Y, p.Z), geo.Local); }
        return res;
    }

    /// <summary>Zusammenhängende Teile einer Geometrie (Punkte an gleicher Stelle gelten als verbunden).</summary>
    static List<Comp> Comps(Geo geo, Vector3[] pos)
    {
        var idx = geo.G.IndexBuffer.Indices;
        var weld = new Dictionary<(int, int, int), int>(); var id = new int[pos.Length]; var up = new List<int>();
        for (int v = 0; v < pos.Length; v++)
        {
            var k = ((int)MathF.Round(pos[v].X * 2500), (int)MathF.Round(pos[v].Y * 2500), (int)MathF.Round(pos[v].Z * 2500));
            if (!weld.TryGetValue(k, out id[v])) { weld[k] = id[v] = up.Count; up.Add(up.Count); }
        }
        int Root(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        var tris = new List<int>();
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int a = idx[t], b = idx[t + 1], c = idx[t + 2];
            if (a == b || b == c || a == c || a >= pos.Length || b >= pos.Length || c >= pos.Length) continue;
            tris.Add(t);
            up[Root(id[a])] = Root(id[b]); up[Root(id[b])] = Root(id[c]);
        }
        var map = new Dictionary<int, Comp>();
        foreach (var t in tris)
        {
            int r = Root(id[idx[t]]);
            if (!map.TryGetValue(r, out var c)) map[r] = c = new Comp { Geo = geo };
            c.Tris.Add(t);
            for (int k = 0; k < 3; k++) { c.Min = Vector3.Min(c.Min, pos[idx[t + k]]); c.Max = Vector3.Max(c.Max, pos[idx[t + k]]); }
        }
        return map.Values.ToList();
    }

    /// <summary>Teile zusammenfassen, die nah beieinander liegen (Buchstaben eines Schriftzugs).</summary>
    static List<List<Comp>> Group(List<Comp> comps, float gap)
    {
        var up = Enumerable.Range(0, comps.Count).ToArray();
        int Root(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        var order = Enumerable.Range(0, comps.Count).OrderBy(i => comps[i].Min.Y).ToArray();
        for (int a = 0; a < order.Length; a++)
            for (int b = a + 1; b < order.Length && comps[order[b]].Min.Y <= comps[order[a]].Max.Y + gap; b++)
            {
                Comp p = comps[order[a]], q = comps[order[b]];
                if (q.Min.X > p.Max.X + gap || p.Min.X > q.Max.X + gap || q.Min.Z > p.Max.Z + gap || p.Min.Z > q.Max.Z + gap) continue;
                up[Root(order[a])] = Root(order[b]);
            }
        return Enumerable.Range(0, comps.Count).GroupBy(Root).Select(g => g.Select(i => comps[i]).ToList()).ToList();
    }

    static float[] Arr(Vector3 v) => new[] { v.X, v.Y, v.Z };
    static float Largest(Vector3 v) => Math.Max(v.X, Math.Max(v.Y, v.Z));
    static float Smallest(Vector3 v) => Math.Min(v.X, Math.Min(v.Y, v.Z));

    static Item ToItem(List<Comp> g, string kind, Dictionary<Geo, Vector3[]> pts, Vector3 carMin, Vector3 carMax)
    {
        var geo = g[0].Geo;
        var min = g.Aggregate(new Vector3(float.MaxValue), (a, c) => Vector3.Min(a, c.Min)); var max = g.Aggregate(new Vector3(float.MinValue), (a, c) => Vector3.Max(a, c.Max));
        var mesh = new List<float>();
        foreach (var place in geo.Places)
            foreach (var c in g)
                foreach (var t in c.Tris)
                    for (int k = 0; k < 3; k++) { var p = Vector3.TransformCoordinate(pts[c.Geo][c.Geo.G.IndexBuffer.Indices[t + k]], place); mesh.Add(p.X); mesh.Add(p.Y); mesh.Add(p.Z); }
        var bytes = new byte[mesh.Count * 4]; Buffer.BlockCopy(mesh.ToArray(), 0, bytes, 0, bytes.Length);
        var mid = Vector3.TransformCoordinate((min + max) / 2, geo.Places[0]); var size = carMax - carMin; var rel = (mid - carMin) / size;
        bool inside = rel.X > 0.12f && rel.X < 0.88f && rel.Y > 0.22f && rel.Y < 0.8f && rel.Z < 0.85f;
        string where = geo.Tag != "main" ? (geo.Tag.StartsWith('w') ? "Felge" : "Zusatzteil") : max.Z - min.Z < 0.012f && rel.Y is > 0.6f and < 0.97f && rel.Z < 0.75f && max.Y - min.Y > 0.05f ? "Motorraum" : inside ? "innen" : rel.Y > 0.82f ? "vorne" : rel.Y < 0.18f ? "hinten" : rel.X < 0.5f ? "links" : "rechts";
        return new Item { Id = $"{geo.Tag}|{geo.Key}|{min.X:0.000}|{min.Y:0.000}|{min.Z:0.000}", Kind = kind, Tag = geo.Tag, Key = geo.Key, Name = geo.Tex, Where = where, Min = Arr(min), Max = Arr(max), Center = Arr(mid),
            Triangles = g.Sum(c => c.Tris.Count), Mesh = Convert.ToBase64String(bytes) };
    }

    internal static (string main, string hi) Files(string sessionDir, string model)
    {
        var f = Path.Combine(sessionDir, "stream", model.ToLowerInvariant() + ".yft"); var h = Path.Combine(sessionDir, "stream", model.ToLowerInvariant() + "_hi.yft");
        if (!File.Exists(f)) throw new UserError($"{model}.yft wurde nicht gefunden.");
        return (f, File.Exists(h) && !Session.IsEncrypted(sessionDir, $"stream/{model.ToLowerInvariant()}_hi.yft") ? h : null);
    }

    static (Vector3 min, Vector3 max) Bounds(Dictionary<Geo, Vector3[]> pts)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var p in pts.Where(p => p.Key.Tag == "main").SelectMany(p => p.Value)) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        return (min, max);
    }

    // ------------------------------------------------------------------ Suchen

    public static object Find(string sessionDir, string model)
    {
        var (main, hi) = Files(sessionDir, model);
        var geos = Geos(Load(sessionDir, hi ?? main)).Where(g => g.High).ToList();
        var pts = geos.ToDictionary(g => g, Points);
        var (min, max) = Bounds(pts);
        var items = new List<Item>();
        foreach (var part in geos.Where(g => g.Auto).GroupBy(g => (g.Tag, g.Key)))
            foreach (var g in Group(part.SelectMany(x => Comps(x, pts[x])).ToList(), 0.03f)) items.Add(ToItem(g, "auto", pts, min, max));

        // Vorschläge: flache Teile mittig an Front oder Heck und Reihen kleiner Teile am Heck (Schriftzüge)
        var maybe = new List<(Item item, float size)>();
        var car = max - min; float midX = (min.X + max.X) / 2;
        foreach (var part in geos.Where(g => g.Badge).GroupBy(g => (g.Tag, g.Key)))
            foreach (var g in Group(part.SelectMany(x => Comps(x, pts[x])).ToList(), 0.03f))
            {
                var it = ToItem(g, "maybe", pts, min, max); float size = Largest(new Vector3(it.Max) - new Vector3(it.Min));
                if (size is > 0.02f and < 0.8f) maybe.Add((it, size));
            }
        foreach (var geo in geos.Where(g => !g.Auto && (g.Shader?.Name.Hash ?? 0) != BadgeShader && g.Tag == "main"))
        {
            var small = Comps(geo, pts[geo]).Where(c => Largest(c.Size) < 0.4f && Smallest(c.Size) < 0.06f && Outer(c.Mid)).ToList();
            if (small.Count == 0 || small.Count > 4000) continue;
            foreach (var g in Group(small, 0.02f))
            {
                var gmin = g.Aggregate(new Vector3(float.MaxValue), (a, c) => Vector3.Min(a, c.Min)); var gmax = g.Aggregate(new Vector3(float.MinValue), (a, c) => Vector3.Max(a, c.Max));
                var s = gmax - gmin; var mid = (gmin + gmax) / 2; int tris = g.Sum(c => c.Tris.Count);
                bool emblem = Math.Abs(mid.X - midX) < 0.03f && s.X > 0.03f && s.X < 0.3f && s.Z > 0.02f && s.Z < 0.2f && s.Y < 0.08f && s.X / s.Z is > 0.6f and < 3.2f && tris >= 12;
                bool text = g.Count >= 3 && s.X > 0.06f && s.X < 0.6f && s.Z < 0.07f && s.Z > 0.012f && s.Y < 0.06f && tris >= 24 && mid.Y < min.Y + car.Y * 0.18f;
                if (emblem || text) maybe.Add((ToItem(g, "maybe", pts, min, max), Largest(s)));
            }
        }
        bool Outer(Vector3 p) => p.Y > max.Y - car.Y * 0.16f || p.Y < min.Y + car.Y * 0.16f;
        items = items.OrderByDescending(i => i.Triangles).ToList();
        items.AddRange(maybe.OrderByDescending(m => m.size).Take(12).Select(m => m.item));
        var prints = Prints(geos).Select(n => new { name = n }).ToList();
        return new { items, prints };
    }

    /// <summary>Wie viele Tuningteile tragen eindeutig erkennbare Logos?</summary>
    public static object Parts(string sessionDir, List<string> files) => new { files = files.Where(f =>
    {
        try { return !Session.IsEncrypted(Path.GetDirectoryName(f)!, Path.GetFileName(f)) && Geos(Load(sessionDir, f)).Any(g => g.Auto && Live(g)); } catch { return false; }
    }).ToList() };

    static bool Live(Geo g) { var i = g.G.IndexBuffer.Indices; for (int t = 0; t + 2 < i.Length; t += 3) if (i[t] != i[t + 1] && i[t + 1] != i[t + 2]) return true; return false; }

    // ------------------------------------------------------------------ Anklicken

    /// <summary>Nächster Punkt auf einem Dreieck (Ericson, Real-Time Collision Detection).</summary>
    static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        float k = 1 / (va + vb + vc);
        return a + ab * (vb * k) + ac * (vc * k);
    }

    static (Geo geo, int tri, int place, float dist) Nearest(List<Geo> geos, Dictionary<Geo, Vector3[]> pts, Vector3 point)
    {
        (Geo, int, int, float) best = (null, 0, 0, float.MaxValue);
        foreach (var geo in geos)
            for (int k = 0; k < geo.Places.Count; k++)
            {
                var inv = Matrix.Invert(geo.Places[k]); var q = Vector3.TransformCoordinate(point, inv);
                var p = pts[geo]; var idx = geo.G.IndexBuffer.Indices;
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    Vector3 a = p[idx[t]], b = p[idx[t + 1]], c = p[idx[t + 2]];
                    float lim = best.Item4 + 1e-4f;
                    if (q.X < Math.Min(a.X, Math.Min(b.X, c.X)) - lim || q.X > Math.Max(a.X, Math.Max(b.X, c.X)) + lim || q.Y < Math.Min(a.Y, Math.Min(b.Y, c.Y)) - lim || q.Y > Math.Max(a.Y, Math.Max(b.Y, c.Y)) + lim
                        || q.Z < Math.Min(a.Z, Math.Min(b.Z, c.Z)) - lim || q.Z > Math.Max(a.Z, Math.Max(b.Z, c.Z)) + lim) continue;
                    if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-16f) continue;
                    var r = Closest(q, a, b, c);
                    float d = Vector3.Distance(q, r);
                    if (d < best.Item4) best = (geo, t, k, d);
                }
            }
        return best;
    }

    /// <summary>Was wurde angeklickt? Eigenes kleines Teil (löschbar) oder aufgemalt (Textur glätten).</summary>
    public static object Pick(string sessionDir, string model, float[] point)
    {
        var (main, hi) = Files(sessionDir, model);
        var geos = Geos(Load(sessionDir, hi ?? main)).Where(g => g.High).ToList();
        var pts = geos.ToDictionary(g => g, Points);
        var (geo, tri, _, dist) = Nearest(geos, pts, new Vector3(point));
        if (geo == null || dist > 0.03f) return new { item = (Item)null, texture = (string)null, paint = false };
        var comps = Comps(geo, pts[geo]);
        var hit = comps.First(c => c.Tris.Contains(tri));
        Item item = null;
        if (Largest(hit.Size) <= 0.6f)
        {
            var (min, max) = Bounds(pts);
            var near = Group(comps.Where(c => Largest(c.Size) <= 0.35f || c == hit).ToList(), 0.02f).First(g => g.Contains(hit));
            var gmin = near.Aggregate(new Vector3(float.MaxValue), (a, c) => Vector3.Min(a, c.Min)); var gmax = near.Aggregate(new Vector3(float.MinValue), (a, c) => Vector3.Max(a, c.Max));
            item = ToItem(Largest(gmax - gmin) <= 0.8f ? near : new List<Comp> { hit }, "manual", pts, min, max);
        }
        return new { item, texture = geo.Tex, paint = geo.Paint };
    }

    // ------------------------------------------------------------------ Entfernen

    static bool Hit(Comp c, Item i)
    {
        if (c.Geo.Tag != i.Tag) return false;
        var min = new Vector3(i.Min); var max = new Vector3(i.Max); var size = max - min;
        float pad = Math.Max(0.015f, Largest(size) * 0.1f);
        if (c.Min.X < min.X - pad || c.Min.Y < min.Y - pad || c.Min.Z < min.Z - pad || c.Max.X > max.X + pad || c.Max.Y > max.Y + pad || c.Max.Z > max.Z + pad) return false;
        if (c.Geo.Key == i.Key || c.Geo.Auto && i.Kind == "auto") return true;
        // anderes Material in der zweiten Fassung: nur, wenn Lage und Größe praktisch gleich sind
        return Vector3.Distance(c.Min, min) < 0.008f && Vector3.Distance(c.Max, max) < 0.008f;
    }

    static int Drop(YftFile yft, Func<Comp, bool> doomed, Func<Geo, bool> geoFilter)
    {
        int n = 0;
        foreach (var geo in Geos(yft).Where(geoFilter))
        {
            var idx = geo.G.IndexBuffer.Indices;
            foreach (var c in Comps(geo, Points(geo)).Where(doomed)) foreach (var t in c.Tris) { idx[t + 1] = idx[t + 2] = idx[t]; n++; }
        }
        return n;
    }

    static byte[] Save(YftFile y, string file)
    {
        int before = y.Fragment.Drawable.AllModels?.Sum(m => m.Geometries?.Length ?? 0) ?? 0;
        var bytes = y.Save();
        var test = new YftFile(); test.Load(bytes);
        if ((test.Fragment?.Drawable?.AllModels?.Sum(m => m.Geometries?.Length ?? 0) ?? -1) != before) throw new UserError($"{Path.GetFileName(file)} ließ sich nicht speichern.");
        return bytes;
    }

    public static object Remove(string sessionDir, string model, List<Item> items, List<string> parts, string backupDir)
    {
        var write = new List<(string file, byte[] data)>(); int triangles = 0, partCount = 0;
        var (main, hi) = Files(sessionDir, model);
        if (items.Count > 0)
            foreach (var f in new[] { main, hi }.Where(f => f != null))
            {
                Program.Progress($"{Path.GetFileName(f)} wird bearbeitet …", 20);
                var y = Load(sessionDir, f); var tags = items.Select(i => i.Tag).ToHashSet();
                int n = Drop(y, c => items.Any(i => Hit(c, i)), g => tags.Contains(g.Tag));
                if (n == 0) continue;
                write.Add((f, Save(y, f)));
                if (f == (hi ?? main)) triangles = n;
            }
        foreach (var p in parts ?? new())
        {
            Program.Progress($"Tuningteil {Path.GetFileNameWithoutExtension(p)} …", 40 + 50 * partCount / Math.Max(1, parts.Count));
            foreach (var f in new[] { p, Path.Combine(Path.GetDirectoryName(p)!, Path.GetFileNameWithoutExtension(p) + "_hi.yft") }.Where(File.Exists))
            {
                if (Session.IsEncrypted(Path.GetDirectoryName(f)!, Path.GetFileName(f))) continue;
                var y = Load(sessionDir, f);
                if (Drop(y, _ => true, g => g.Auto) > 0) write.Add((f, Save(y, f)));
            }
            partCount++;
        }
        if (write.Count == 0) throw new UserError("An der gewählten Stelle wurde nichts zum Entfernen gefunden.");
        foreach (var (f, data) in write) { Session.Backup(f, backupDir); File.WriteAllBytes(f, data); }
        return new { files = write.Select(w => w.file).ToList(), triangles, parts = partCount };
    }

    // ------------------------------------------------------------------ Aufgemalte Logos glätten

    public static object Smooth(string sessionDir, string model, float[] point, float radius, List<string> ytds, string backupDir)
    {
        radius = Math.Clamp(radius, 0.005f, 1f);
        var (main, hi) = Files(sessionDir, model);
        var geos = Geos(Load(sessionDir, hi ?? main)).Where(g => g.High).ToList();
        var pts = geos.ToDictionary(g => g, Points);
        var (geo, tri, place, dist) = Nearest(geos, pts, new Vector3(point));
        if (geo == null || dist > 0.03f) throw new UserError("Bitte direkt auf das Fahrzeug klicken.");
        if (Livery.IsSlotName(TexOf(geo.Shader, Livery.LiverySampler)) && geo.Paint) throw new UserError("Auf dem Lack liegt eine Folie. Logos darauf bearbeitest du unter „Folierungen“ oder im Live-Editor.");
        var center = Vector3.TransformCoordinate(new Vector3(point), Matrix.Invert(geo.Places[place]));
        var ix = geo.G.IndexBuffer.Indices; var fp = pts[geo];
        var face = Vector3.Cross(fp[ix[tri + 1]] - fp[ix[tri]], fp[ix[tri + 2]] - fp[ix[tri]]); face.Normalize();
        // Dreiecke rund um den Klick mit demselben Material: Lage + Textur-Koordinaten (zweite Ebene = fester Aufdruck auf dem Lack)
        var tris = new List<(Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc)>();
        var tris2 = new List<(Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc)>();
        foreach (var g in geos.Where(g => g.Tag == geo.Tag && g.Key == geo.Key))
        {
            var vd = g.G.VertexData; if ((vd.Info.Flags & (1u << 6)) == 0) continue;
            var p = pts[g]; var idx = g.G.IndexBuffer.Indices;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                Vector3 a = p[idx[t]], b = p[idx[t + 1]], c = p[idx[t + 2]]; var n = Vector3.Cross(b - a, c - a); if (n.LengthSquared() < 1e-16f) continue; n.Normalize();
                if (Math.Abs(Vector3.Dot(n, face)) < 0.35f) continue;
                var q = Closest(center, a, b, c);
                if (Vector3.Distance(center, q) > radius * 1.8f) continue;
                tris.Add((a, b, c, Livery.ReadUvPublic(vd, idx[t], 6), Livery.ReadUvPublic(vd, idx[t + 1], 6), Livery.ReadUvPublic(vd, idx[t + 2], 6)));
                if ((vd.Info.Flags & (1u << 7)) != 0) tris2.Add((a, b, c, Livery.ReadUvPublic(vd, idx[t], 7), Livery.ReadUvPublic(vd, idx[t + 1], 7), Livery.ReadUvPublic(vd, idx[t + 2], 7)));
            }
        }
        var print = geo.Paint ? TexOf(geo.Shader, Livery.LiverySampler) : null;
        if (Livery.IsNeutral(print) || tris2.Count == 0) print = null;
        // Lack: nur der Aufdruck trägt Logos, die Grundtextur ist gleichmäßig
        var names = (print != null ? new[] { print } : new[] { Diffuse, Bump, Spec }.Select(s => TexOf(geo.Shader, s))).Where(n => !string.IsNullOrEmpty(n) && !Livery.IsNeutral(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (tris.Count == 0 || names.Count == 0) throw new UserError("Diese Stelle hat keine eigene Textur – hier gibt es nichts zu glätten.");

        var (written, changed) = EditTextures(sessionDir, new[] { main, hi }.Where(f => f != null).Concat(ytds), names, t => SmoothTexture(t, print != null ? tris2 : tris, center, radius), backupDir);
        if (changed.Count == 0) throw new UserError("Diese Stelle hat keine eigene Textur – hier gibt es nichts zu glätten.");
        return new { files = written, textures = changed };
    }

    /// <summary>
    /// Texturen an allen Fundorten (Modell, .ytd, +hi) ändern. Was nur GTA selbst hat, kommt als Kopie in die Texturdatei des Autos –
    /// gleicher Name, das Auto benutzt dann seine eigene Fassung.
    /// </summary>
    static (List<string> files, List<string> names) EditTextures(string sessionDir, IEnumerable<string> where, List<string> names, Func<Texture, Texture> edit, string backupDir)
    {
        var open = new List<(Textures.Container c, List<Texture> list, bool dirty)>();
        foreach (var f in where.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase)) try { var c = Textures.Open(f); open.Add((c, Textures.TexList(c), false)); } catch { /* ohne Texturen oder verschlüsselt */ }
        var changed = new List<string>();
        foreach (var name in names)
        {
            bool Same(Texture t) => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase);
            if (!open.Any(o => o.list.Any(Same)))
            {
                var from = SharedTexture(sessionDir, name);
                int own = open.FindIndex(o => o.c.File.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase) && !o.c.File.Contains("+hi", StringComparison.OrdinalIgnoreCase));
                if (from == null || own < 0) continue;
                open[own].list.Add(from);
            }
            for (int k = 0; k < open.Count; k++)
            {
                var (c, list, _) = open[k];
                var old = list.FirstOrDefault(Same);
                if (old == null) continue;
                Program.Progress($"Textur {name} wird bearbeitet …", 50);
                var neu = edit(old);
                if (neu == null) continue;
                list[list.IndexOf(old)] = neu; Textures.RelinkShaders(c, old, neu);
                open[k] = (c, list, true); if (!changed.Contains(name)) changed.Add(name);
            }
        }
        foreach (var (c, list, dirty) in open) if (dirty) Textures.Write(c, list, backupDir);
        return (open.Where(o => o.dirty).Select(o => o.c.File).ToList(), changed);
    }

    static Texture SharedTexture(string sessionDir, string name)
    {
        var dir = Path.Combine(sessionDir, GtaVehicles.SharedDir);
        return !Directory.Exists(dir) ? null : Directory.GetFiles(dir, "*.ytd").Select(y => Textures.TexList(Textures.Open(y)).FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(t => t != null);
    }

    // ------------------------------------------------------------------ Feste Aufdrucke (zweite Lack-Ebene, keine auswählbare Folie)

    static List<string> Prints(List<Geo> geos) => geos.Where(g => g.Paint).Select(g => TexOf(g.Shader, Livery.LiverySampler)).Where(n => !Livery.IsNeutral(n) && !Livery.IsSlotName(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Festen Aufdruck ganz entfernen: Textur wird durchsichtig.</summary>
    public static object ClearPrint(string sessionDir, string model, string name, List<string> ytds, string backupDir)
    {
        var (main, hi) = Files(sessionDir, model);
        if (!Prints(Geos(Load(sessionDir, hi ?? main))).Contains(name, StringComparer.OrdinalIgnoreCase)) throw new UserError($"Aufdruck {name} nicht gefunden.");
        var tmp = Textures.TempDir();
        try
        {
            var png = Path.Combine(tmp, "leer.png"); var clear = new byte[64 * 64 * 4]; for (int i = 0; i < clear.Length; i++) clear[i] = (byte)(i % 4 == 3 ? 0 : 255); // weiß unter der Transparenz: keine dunklen Ränder
            File.WriteAllBytes(png, Png.EncodeBgra(clear, 64, 64));
            var (files, changed) = EditTextures(sessionDir, new[] { main, hi }.Where(f => f != null).Concat(ytds), new() { name }, t => Textures.BuildTexture(png, t.Name, TextureFormat.D3DFMT_DXT5, keepFormatFromDds: false), backupDir);
            if (changed.Count == 0) throw new UserError($"Die Textur „{name}“ liegt nicht in den geöffneten Dateien. Öffne zusätzlich die Texturdatei, in der sie steckt.");
            return new { files, textures = changed };
        }
        finally { Textures.TryDelete(tmp); }
    }

    static Texture SmoothTexture(Texture old, List<(Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc)> tris, Vector3 center, float radius)
    {
        int w = old.Width, h = old.Height;
        if (w < 16 || h < 16) return null;
        var tmp = Textures.TempDir();
        try
        {
            var px = Textures.FullPixels(old, tmp);
            var state = new byte[w * h]; // 0 = fremd · 1 = Rand (gibt die Farbe vor) · 2 = glätten
            foreach (var (a, b, c, ua, ub, uc) in tris)
            {
                float ox = MathF.Floor(Math.Min(ua.X, Math.Min(ub.X, uc.X))), oy = MathF.Floor(Math.Min(ua.Y, Math.Min(ub.Y, uc.Y)));
                Vector2 P(Vector2 u) => new((u.X - ox) * w, (u.Y - oy) * h);
                Livery.Raster(P(ua), P(ub), P(uc), w * 4, h * 4, (x, y, wa, wb, wc) =>
                {
                    float d = Vector3.Distance(a * wa + b * wb + c * wc, center); int i = y % h * w + x % w;
                    if (d <= radius) state[i] = 2; else if (d <= radius * 1.6f && state[i] == 0) state[i] = 1;
                }, 0.7f);
            }
            int mask = state.Count(s => s == 2), rim = state.Count(s => s == 1);
            if (mask == 0) return null;
            if (mask > w * h * 0.6) throw new UserError($"Die Textur „{old.Name}“ wiederholt sich auf dem Fahrzeug – Glätten würde sie überall verändern. Nimm eine kleinere Stelle oder den Live-Editor.");
            if (rim == 0) return null;
            Outliers(px, state, rim);
            Fill(px, w, h, state);
            LiveEdit.SwapRb(px);
            var raw = Path.Combine(tmp, "glatt.raw"); File.WriteAllBytes(raw, px);
            return LiveEdit.Rebuild(old, new LiveEdit.TexEdit { Name = old.Name, Raw = raw, Width = w, Height = h });
        }
        finally { Textures.TryDelete(tmp); }
    }

    /// <summary>
    /// Der Rand gibt die Farbe vor – aber nur, wo er zum Untergrund gehört. Angeschnittene Buchstaben und Logo-Reste (weit weg von der häufigsten Farbe) zählen nicht.
    /// </summary>
    static void Outliers(byte[] px, byte[] state, int rim)
    {
        var votes = new Dictionary<int, int>();
        int Bin(int i) => (px[i * 4 + 3] >> 5) << 15 | (px[i * 4 + 3] < 24 ? 0 : (px[i * 4 + 2] >> 4) << 10 | (px[i * 4 + 1] >> 4) << 5 | px[i * 4] >> 4);
        for (int i = 0; i < state.Length; i++) if (state[i] == 1) votes[Bin(i)] = votes.GetValueOrDefault(Bin(i)) + 1;
        var top = votes.OrderByDescending(v => v.Value).First().Key;
        double b = 0, g = 0, r = 0, a = 0; int n = 0;
        for (int i = 0; i < state.Length; i++) if (state[i] == 1 && Bin(i) == top) { b += px[i * 4]; g += px[i * 4 + 1]; r += px[i * 4 + 2]; a += px[i * 4 + 3]; n++; }
        b /= n; g /= n; r /= n; a /= n;
        bool Near(int i)
        {
            double da = px[i * 4 + 3] - a, w = Math.Min(px[i * 4 + 3], a) / 255.0; // Farbe unter durchsichtigen Pixeln ist egal
            return Math.Abs(da) < 40 && w * (Math.Abs(px[i * 4] - b) + Math.Abs(px[i * 4 + 1] - g) + Math.Abs(px[i * 4 + 2] - r)) < 90;
        }
        int good = 0; for (int i = 0; i < state.Length; i++) if (state[i] == 1 && Near(i)) good++;
        if (good < rim * 0.25) return; // bunter Untergrund: alles benutzen
        for (int i = 0; i < state.Length; i++) if (state[i] == 1 && !Near(i)) state[i] = 0;
    }

    /// <summary>Weicher Verlauf vom Rand nach innen (Laplace-Gleichung, Überrelaxation).</summary>
    static void Fill(byte[] px, int w, int h, byte[] state)
    {
        var cell = new List<int>(); var avg = new double[4]; int n = 0;
        for (int i = 0; i < state.Length; i++) { if (state[i] == 2) cell.Add(i); else if (state[i] == 1) { for (int k = 0; k < 4; k++) avg[k] += px[i * 4 + k]; n++; } }
        var val = new Dictionary<int, int>(cell.Count); for (int i = 0; i < cell.Count; i++) val[cell[i]] = i;
        var v = new float[cell.Count * 4]; for (int i = 0; i < cell.Count; i++) for (int k = 0; k < 4; k++) v[i * 4 + k] = (float)(avg[k] / n);
        // Nachbarn: ≥ 0 = zu glättende Zelle, < −1 = Randpixel (−2 − Index), −1 = fremd
        var near = new int[cell.Count * 4];
        for (int i = 0; i < cell.Count; i++)
        {
            int x = cell[i] % w, y = cell[i] / w;
            var nb = new[] { y * w + (x + 1) % w, y * w + (x + w - 1) % w, (y + 1) % h * w + x, (y + h - 1) % h * w + x };
            for (int k = 0; k < 4; k++) near[i * 4 + k] = state[nb[k]] == 2 ? val[nb[k]] : state[nb[k]] == 1 ? -2 - nb[k] : -1;
        }
        int steps = Math.Clamp((int)Math.Sqrt(cell.Count) * 3, 60, 1500); float om = 2f / (1f + MathF.PI / Math.Max(4f, MathF.Sqrt(cell.Count)));
        for (int s = 0; s < steps; s++)
            for (int i = 0; i < cell.Count; i++)
                for (int k = 0; k < 4; k++)
                {
                    float sum = 0; int c = 0;
                    for (int q = 0; q < 4; q++) { int t = near[i * 4 + q]; if (t >= 0) { sum += v[t * 4 + k]; c++; } else if (t < -1) { sum += px[(-2 - t) * 4 + k]; c++; } }
                    if (c > 0) v[i * 4 + k] += om * (sum / c - v[i * 4 + k]);
                }
        for (int i = 0; i < cell.Count; i++) for (int k = 0; k < 4; k++) px[cell[i] * 4 + k] = (byte)Math.Clamp(v[i * 4 + k] + 0.5f, 0, 255);
    }
}
