using CodeWalker.GameFiles;
using SharpDX;

namespace GtaBackend;

/// <summary>
/// Detailstufen (LODs) selbst erzeugen: aus der vollen Stufe entstehen leichtere Fassungen, die GTA in der Entfernung zeigt.
/// Vereinfacht wird durch Zusammenziehen von Kanten auf vorhandene Punkte (Quadrik-Fehlermaß). Es entstehen keine neuen Punkte –
/// UV, Farben, Normalen und Bone-Gewichte bleiben deshalb exakt die des Originals.
/// Vorbild sind die Originaldateien: Autos 4 Stufen (100/37/12/4 %), Kleidung 2–3, Props 2–3 mit eigener Umschalt-Entfernung.
/// </summary>
public static class Lods
{
    const float Far = 9998f;   // GTA-Wert für „schaltet nicht selbst um“
    const int Small = 300;     // darunter lohnt sich keine weitere Stufe

    // ------------------------------------------------------------------ Dateien

    class Loaded { public string Kind; public List<DrawableBase> Parts = new(); public Func<byte[]> Save; }

    static Loaded Load(byte[] data, string file)
    {
        if (data.Length < 4 || data[0] != 'R' || data[1] != 'S' || data[2] != 'C') throw new UserError($"{Path.GetFileName(file)} ist verschlüsselt (Escrow) und kann nicht bearbeitet werden.");
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".ydr": { var y = new YdrFile(); y.Load(data); return new Loaded { Kind = "prop", Parts = { y.Drawable }, Save = y.Save }; }
            case ".ydd": { var y = new YddFile(); y.Load(data); return new Loaded { Kind = "cloth", Parts = (y.DrawableDict?.Drawables?.data_items ?? Array.Empty<Drawable>()).Where(d => d != null).Cast<DrawableBase>().ToList(), Save = y.Save }; }
            case ".yft":
            {
                var y = new YftFile(); y.Load(data);
                var l = new Loaded { Kind = "prop", Save = y.Save };
                if (y.Fragment?.Drawable != null) l.Parts.Add(y.Fragment.Drawable);
                // Räder und lose Teile hängen als eigene Modelle an der Physik
                foreach (var c in y.Fragment?.PhysicsLODGroup?.PhysicsLOD1?.Children?.data_items ?? Array.Empty<FragPhysTypeChild>())
                    foreach (var d in new DrawableBase[] { c?.Drawable1, c?.Drawable2 })
                        if (d?.DrawableModels?.High?.Length > 0 && !l.Parts.Contains(d)) l.Parts.Add(d);
                return l;
            }
            default: throw new UserError("Für diesen Dateityp gibt es keine Detailstufen.");
        }
    }

    internal static DrawableModel[] Level(DrawableBase d, int n) => n switch { 0 => d.DrawableModels?.High, 1 => d.DrawableModels?.Med, 2 => d.DrawableModels?.Low, _ => d.DrawableModels?.VLow };
    static void SetLevel(DrawableBase d, int n, DrawableModel[] m)
    {
        if (m != null && m.Length == 0) m = null;
        if (n == 0) d.DrawableModels.High = m; else if (n == 1) d.DrawableModels.Med = m; else if (n == 2) d.DrawableModels.Low = m; else d.DrawableModels.VLow = m;
    }
    static long Tris(DrawableModel[] ms) => ms?.Sum(m => m?.Geometries?.Sum(g => (long)(g?.IndexBuffer?.IndicesCount ?? 0) / 3) ?? 0) ?? 0;

    static object Describe(Loaded l, string file, string kind)
    {
        var t = Enumerable.Range(0, 4).Select(n => l.Parts.Sum(d => Tris(Level(d, n)))).ToArray();
        var main = l.Parts.FirstOrDefault();
        int have = t.Count(x => x > 0);
        return new
        {
            file, kind, triangles = t, levels = have, wanted = Ratios(kind, t[0], 1).Length + 1,
            dist = main == null ? null : new[] { main.LodDistHigh, main.LodDistMed, main.LodDistLow },
            // Bei Props zählt die Entfernung in der Datei. Steht dort überall 9998, wird nie umgeschaltet.
            idle = kind == "prop" && have > 1 && main != null && main.LodDistHigh >= Far,
        };
    }

    public static object Info(string sessionDir, List<string> files, string kind)
    {
        var res = new List<object>();
        foreach (var f in files)
        {
            var full = Path.Combine(sessionDir, f);
            try { var l = Load(File.ReadAllBytes(full), full); res.Add(Describe(l, f, kind ?? l.Kind)); }
            catch (Exception ex) { res.Add(new { file = f, error = ex is UserError ? ex.Message : "Das Modell kann nicht gelesen werden." }); }
        }
        return res;
    }

    /// <summary>Anteil der Dreiecke je zusätzlicher Stufe. strength: 0 = vorsichtig, 1 = normal, 2 = stark.</summary>
    static double[] Ratios(string kind, long tris, int strength)
    {
        if (tris < Small) return Array.Empty<double>();
        var r = kind switch
        {
            "car" => new[] { 0.4, 0.15, 0.05 },
            "cloth" => new[] { 0.3, 0.06 },
            "part" => new[] { 0.4, 0.1 },
            _ => tris < 3000 ? new[] { 0.3 } : new[] { 0.35, 0.1 },
        };
        double k = strength == 0 ? 1.5 : strength == 2 ? 0.6 : 1;
        // Sehr schwere Modelle: zusätzlich an den Größen der Originale ausrichten
        var cap = kind == "car" ? new[] { 9000.0, 3500, 1300 } : kind == "cloth" ? new[] { 4000.0, 500 } : new[] { 6000.0, 1500 };
        return r.Select((x, i) => Math.Min(x * k, cap[i] * k * 1.5 / tris)).ToArray();
    }

    public static object Make(string sessionDir, List<string> files, string kind, int strength, bool lighten, string backupDir)
    {
        var res = new List<object>(); int n = 0;
        foreach (var f in files)
        {
            Program.Progress($"{Path.GetFileName(f)}: Detailstufen werden berechnet …", 100 * n++ / files.Count);
            var full = Path.Combine(sessionDir, f);
            try
            {
                var l = Load(File.ReadAllBytes(full), full);
                var k = kind ?? l.Kind;
                if (l.Parts.Count == 0) throw new UserError("Die Datei enthält kein Modell.");
                long total = l.Parts.Sum(d => Tris(Level(d, 0)));
                var ratios = Ratios(k, total, strength);
                if (ratios.Length == 0) { res.Add(new { file = f, skipped = "Das Modell ist so klein, dass es keine weiteren Stufen braucht." }); continue; }
                foreach (var d in l.Parts) Build(d, ratios, k, lighten && k == "car" && File.Exists(full[..^4] + "_hi.yft"));
                var bytes = l.Save();
                // Gegenprobe: gespeicherte Datei noch einmal lesen
                var again = Load(bytes, full);
                for (int i = 0; i < 4; i++)
                    if (again.Parts.Sum(d => Tris(Level(d, i))) != l.Parts.Sum(d => Tris(Level(d, i)))) throw new UserError("Die Detailstufen konnten nicht sicher gespeichert werden. Die Datei bleibt unverändert.");
                Session.Backup(full, backupDir);
                File.WriteAllBytes(full, bytes);
                res.Add(Describe(again, f, k));
            }
            catch (Exception ex)
            {
                if (ex is not UserError) Program.Log($"Detailstufen {f}: {ex}");
                res.Add(new { file = f, error = ex is UserError ? ex.Message : "Für dieses Modell konnten keine Detailstufen berechnet werden." });
            }
        }
        return res;
    }

    /// <summary>Stufen für ein gerade gebautes Modell gleich mit anlegen.</summary>
    internal static void Apply(DrawableBase d, string kind)
    {
        var r = Ratios(kind, Tris(Level(d, 0)), 1);
        if (r.Length > 0) Build(d, r, kind, false);
    }

    /// <summary>Zusätzliche Stufen wieder entfernen: GTA zeigt dann immer das volle Modell.</summary>
    public static object Clear(string sessionDir, string file, string kind, string backupDir)
    {
        var full = Path.Combine(sessionDir, file);
        var l = Load(File.ReadAllBytes(full), full);
        foreach (var d in l.Parts) { for (int i = 1; i < 4; i++) SetLevel(d, i, null); d.LodDistHigh = d.LodDistMed = d.LodDistLow = d.LodDistVlow = Far; Refresh(d); }
        var bytes = l.Save();
        Session.Backup(full, backupDir);
        File.WriteAllBytes(full, bytes);
        return Describe(l, file, kind ?? l.Kind);
    }

    static void Refresh(DrawableBase d) { d.BuildAllModels(); d.BuildVertexDecls(); d.BuildRenderMasks(); }

    static void Build(DrawableBase d, double[] ratios, string kind, bool lighten)
    {
        var high = Level(d, 0);
        if (high == null || high.Length == 0) return;
        var want = lighten ? new[] { Math.Max(ratios[0] * 1.6, 0.35) }.Concat(ratios).ToArray() : ratios;
        var per = high.Select(m => Mesh.Reduce(m, want)).ToArray();   // [Modell][Stufe]
        int first = lighten ? 0 : 1;
        for (int i = 0; i < want.Length; i++) SetLevel(d, first + i, per.Select(p => p[i]).Where(m => m != null).ToArray());
        for (int i = first + want.Length; i < 4; i++) SetLevel(d, i, null);
        if (kind == "prop")
        {
            // Wie bei den Originalen: kleine Dinge schalten früh um, große spät. Die letzte Stufe gilt bis zur Sichtweite.
            float near = Math.Clamp(MathF.Round((20 + 6 * d.BoundingSphereRadius) / 5) * 5, 20, 100);
            d.LodDistHigh = near; d.LodDistMed = ratios.Length > 1 ? near * 3 : Far;
        }
        else if (kind == "part") { d.LodDistHigh = 10; d.LodDistMed = 30; }   // Originale Tuningteile: 5 und 15 m
        else if (d.LodDistHigh <= 0) d.LodDistHigh = d.LodDistMed = Far;   // Autos: vehicles.meta, Kleidung: das Spiel selbst
        if (kind is "prop" or "part" || d.LodDistLow <= 0) d.LodDistLow = d.LodDistVlow = Far;
        Refresh(d);
    }

    // ------------------------------------------------------------------ Vereinfachen

    struct Quadric
    {
        double a, b, c, d, e, f, g, h, i, j;
        public void Plane(Vector3 n, Vector3 p, double w)
        {
            double x = n.X, y = n.Y, z = n.Z, k = -((double)n.X * p.X + (double)n.Y * p.Y + (double)n.Z * p.Z);
            a += w * x * x; b += w * x * y; c += w * x * z; d += w * x * k; e += w * y * y; f += w * y * z; g += w * y * k; h += w * z * z; i += w * z * k; j += w * k * k;
        }
        public void Add(in Quadric q) { a += q.a; b += q.b; c += q.c; d += q.d; e += q.e; f += q.f; g += q.g; h += q.h; i += q.i; j += q.j; }
        public double At(Vector3 p)
        {
            double x = p.X, y = p.Y, z = p.Z;
            return Math.Max(0, a * x * x + 2 * b * x * y + 2 * c * x * z + 2 * d * x + e * y * y + 2 * f * y * z + 2 * g * y + h * z * z + 2 * i * z + j);
        }
    }

    /// <summary>Alle Geometrien eines Modells zusammen, damit zwischen den Materialien keine Lücken aufreißen.</summary>
    class Mesh
    {
        // Ecken (Punkt + UV + Normale …) je Geometrie, Punkte = zusammengefasste Positionen
        int[] geo, src, point; Vector3[] pos; Vector2[] uv; Vector3[] nrm;
        int[] tri; bool[] dead; int alive;
        List<int>[] around; Quadric[] q; double[] area; int[] version; bool[] open; bool[] gone;
        DrawableModel model;

        public static DrawableModel[] Reduce(DrawableModel m, double[] ratios)
        {
            var res = new DrawableModel[ratios.Length];
            if (m?.Geometries == null) return res;
            var me = new Mesh { model = m };
            me.Read();
            if (me.alive == 0) return res;
            int start = me.alive;
            // Kleine Einzelteile (z. B. Räder) nicht bis zur Unkenntlichkeit kürzen
            me.Prepare();
            for (int i = 0; i < ratios.Length; i++)
            {
                int target = Math.Max((int)(start * Math.Min(ratios[i], 1)), Math.Min(start, 12));
                me.Run(target);
                res[i] = me.Write();
            }
            return res;
        }

        void Read()
        {
            var keys = new Dictionary<(int, int, int, int), int>();
            var lg = new List<int>(); var ls = new List<int>(); var lp = new List<int>(); var luv = new List<Vector2>(); var ln = new List<Vector3>(); var P = new List<Vector3>(); var T = new List<int>();
            for (int gi = 0; gi < model.Geometries.Length; gi++)
            {
                var g = model.Geometries[gi]; var vd = g?.VertexData; var idx = g?.IndexBuffer?.Indices;
                if (vd?.Info == null || vd.VertexBytes == null || idx == null) continue;
                bool hasN = (vd.Info.Flags & 8) != 0, hasUv = (vd.Info.Flags & (1u << 6)) != 0, skin = (vd.Info.Flags & 6) == 6;
                int st = vd.Info.Stride; var same = new Dictionary<int, List<int>>(); var map = new int[vd.VertexCount];
                for (int v = 0; v < vd.VertexCount; v++)
                {
                    // Doppelte Ecken (nicht indizierte Exporte) zusammenlegen
                    var span = new ReadOnlySpan<byte>(vd.VertexBytes, v * st, st); var hc = new HashCode(); hc.AddBytes(span); int h = hc.ToHashCode(), found = -1;
                    if (!same.TryGetValue(h, out var l)) same[h] = l = new List<int>(1);
                    foreach (var o in l) if (span.SequenceEqual(new ReadOnlySpan<byte>(vd.VertexBytes, ls[o] * st, st))) { found = o; break; }
                    if (found >= 0) { map[v] = found; continue; }
                    var p4 = Model3D.Read(vd, v, 0); var p = new Vector3(p4.X, p4.Y, p4.Z); int bone = 0;
                    if (skin)
                    {
                        // Tür und Karosserie dürfen sich nicht verbinden, auch wenn ihre Punkte übereinander liegen
                        var w = Model3D.Read(vd, v, 1); var bi = Model3D.Read(vd, v, 2); float best = w.X; float at = bi.X;
                        if (w.Y > best) { best = w.Y; at = bi.Y; } if (w.Z > best) { best = w.Z; at = bi.Z; } if (w.W > best) at = bi.W;
                        int lb = (int)MathF.Round(at * 255f); bone = 1 + (g.BoneIds != null && lb < g.BoneIds.Length ? g.BoneIds[lb] : lb);
                    }
                    var key = ((int)MathF.Round(p.X * 20000), (int)MathF.Round(p.Y * 20000), (int)MathF.Round(p.Z * 20000), bone);
                    if (!keys.TryGetValue(key, out var pi)) { keys[key] = pi = P.Count; P.Add(p); }
                    int id = lg.Count; l.Add(id); map[v] = id;
                    lg.Add(gi); ls.Add(v); lp.Add(pi);
                    var t4 = hasUv ? Model3D.Read(vd, v, 6) : Vector4.Zero; luv.Add(new Vector2(t4.X, t4.Y));
                    var n4 = hasN ? Model3D.Read(vd, v, 3) : Vector4.Zero; ln.Add(new Vector3(n4.X, n4.Y, n4.Z));
                }
                for (int i = 0; i + 2 < idx.Length; i += 3)
                {
                    if (idx[i] >= map.Length || idx[i + 1] >= map.Length || idx[i + 2] >= map.Length) continue;
                    int a = map[idx[i]], b = map[idx[i + 1]], c = map[idx[i + 2]];
                    if (lp[a] == lp[b] || lp[b] == lp[c] || lp[a] == lp[c]) continue;
                    T.Add(a); T.Add(b); T.Add(c);
                }
            }
            geo = lg.ToArray(); src = ls.ToArray(); point = lp.ToArray(); uv = luv.ToArray(); nrm = ln.ToArray(); pos = P.ToArray(); tri = T.ToArray();
            alive = tri.Length / 3; dead = new bool[alive];
        }

        Vector3 Cross(Vector3 a, Vector3 b, Vector3 c) => Vector3.Cross(b - a, c - a);

        void Prepare()
        {
            int n = pos.Length;
            around = new List<int>[n]; q = new Quadric[n]; area = new double[n]; version = new int[n]; open = new bool[n]; gone = new bool[n];
            for (int i = 0; i < n; i++) around[i] = new List<int>(6);
            var edges = new Dictionary<long, (int count, int tri, int geo, bool split)>(tri.Length);
            for (int t = 0; t < dead.Length; t++)
            {
                int A = point[tri[t * 3]], B = point[tri[t * 3 + 1]], C = point[tri[t * 3 + 2]];
                around[A].Add(t); around[B].Add(t); around[C].Add(t);
                var c = Cross(pos[A], pos[B], pos[C]); double ar = c.Length() / 2;
                if (ar > 0) { c.Normalize(); foreach (var p in new[] { A, B, C }) { q[p].Plane(c, pos[A], ar); area[p] += ar; } }
                for (int k = 0; k < 3; k++)
                {
                    int u = point[tri[t * 3 + k]], v = point[tri[t * 3 + (k + 1) % 3]]; long key = u < v ? ((long)u << 32) | (uint)v : ((long)v << 32) | (uint)u;
                    int g = geo[tri[t * 3]];
                    edges[key] = edges.TryGetValue(key, out var e) ? (e.count + 1, e.tri, e.geo, e.split || e.geo != g) : (1, t, g, false);
                }
            }
            // Offene Kanten und Material-Grenzen festhalten: gedachte Wand senkrecht zur Fläche
            foreach (var (key, e) in edges)
            {
                if (e.count > 1 && !e.split) continue;
                int u = (int)(key >> 32), v = (int)(key & 0xffffffff);
                var fn = Cross(pos[point[tri[e.tri * 3]]], pos[point[tri[e.tri * 3 + 1]]], pos[point[tri[e.tri * 3 + 2]]]); var d = pos[v] - pos[u];
                var w = Vector3.Cross(d, fn); double len = d.LengthSquared();
                if (w.LengthSquared() > 1e-20f) { w.Normalize(); double k = len * (e.count == 1 ? 3 : 1); q[u].Plane(w, pos[u], k); q[v].Plane(w, pos[u], k); }
                if (e.count == 1) { open[u] = open[v] = true; openEdges.Add(key); }
            }
            for (int v = 0; v < n; v++) Offer(v);
        }

        readonly HashSet<long> openEdges = new();
        readonly PriorityQueue<(int v, int u, int ver), double> queue = new();
        readonly List<int> near = new();
        static long Edge(int u, int v) => u < v ? ((long)u << 32) | (uint)v : ((long)v << 32) | (uint)u;
        int Corner(int t, int p) => point[tri[t * 3]] == p ? tri[t * 3] : point[tri[t * 3 + 1]] == p ? tri[t * 3 + 1] : point[tri[t * 3 + 2]] == p ? tri[t * 3 + 2] : -1;

        void Neighbours(int v, List<int> into)
        {
            into.Clear();
            foreach (var t in around[v]) { if (dead[t]) continue; for (int k = 0; k < 3; k++) { int p = point[tri[t * 3 + k]]; if (p != v && !into.Contains(p)) into.Add(p); } }
        }

        /// <summary>Günstigsten Nachbarn suchen, auf den v zusammengezogen werden kann.</summary>
        void Offer(int v)
        {
            version[v]++;
            if (gone[v]) return;
            Neighbours(v, near);
            double best = double.MaxValue; int to = -1;
            foreach (var u in near) { double c = Cost(v, u, best); if (c < best) { best = c; to = u; } }
            if (to >= 0) queue.Enqueue((v, to, version[v]), best);
        }

        double Cost(int v, int u, double limit)
        {
            if (open[v] && !(open[u] && openEdges.Contains(Edge(u, v)))) return double.MaxValue;
            var target = pos[u];
            double len = Vector3.DistanceSquared(pos[v], target);
            var sum = q[v]; sum.Add(q[u]);
            double cost = sum.At(target) + len * area[v] * 1e-3;
            if (cost >= limit) return double.MaxValue;
            foreach (var t in around[v])
            {
                if (dead[t] || Corner(t, u) >= 0) continue;
                int a = point[tri[t * 3]], b = point[tri[t * 3 + 1]], c = point[tri[t * 3 + 2]];
                var before = Cross(pos[a], pos[b], pos[c]); var after = Cross(a == v ? target : pos[a], b == v ? target : pos[b], c == v ? target : pos[c]);
                float la = before.Length(), lb = after.Length();
                if (lb < 1e-12f || Vector3.Dot(before, after) < 0.25f * la * lb) return double.MaxValue;   // Fläche würde umklappen
                int w = Corner(t, v), nw = Match(v, u, w, out bool direct);
                if (nw < 0) return double.MaxValue;   // Material gibt es dort nicht
                if (!direct) { cost += len * lb * (0.02 + Math.Min(4, Vector2.DistanceSquared(uv[w], uv[nw]) * 8) + 0.1 * Vector3.DistanceSquared(nrm[w], nrm[nw])); if (cost >= limit) return double.MaxValue; }
            }
            return cost;
        }

        /// <summary>Ecke am Zielpunkt, die zur Ecke w passt: am besten über ein gemeinsames Dreieck, sonst die ähnlichste.</summary>
        int Match(int v, int u, int w, out bool direct)
        {
            direct = true;
            foreach (var t in around[v]) { if (dead[t]) continue; if (Corner(t, v) == w) { int c = Corner(t, u); if (c >= 0) return c; } }
            direct = false; int best = -1; float bd = float.MaxValue;
            foreach (var t in around[u])
            {
                if (dead[t]) continue; int c = Corner(t, u);
                if (geo[c] != geo[w]) continue;
                float d = Vector2.DistanceSquared(uv[w], uv[c]) * 8 + Vector3.DistanceSquared(nrm[w], nrm[c]) * 0.1f;
                if (d < bd) { bd = d; best = c; }
            }
            return best;
        }

        void Run(int target)
        {
            var ring = new List<int>(); var swap = new List<(int slot, int corner)>();
            while (alive > target && queue.TryDequeue(out var e, out _))
            {
                var (v, u, ver) = e;
                if (ver != version[v] || gone[v] || gone[u]) continue;
                Neighbours(v, ring); swap.Clear();
                foreach (var t in around[v])
                {
                    if (dead[t] || Corner(t, u) >= 0) continue;
                    int w = Corner(t, v), k = tri[t * 3] == w ? 0 : tri[t * 3 + 1] == w ? 1 : 2;
                    swap.Add((t * 3 + k, Match(v, u, w, out _)));
                }
                if (swap.Any(s => s.corner < 0)) continue;
                foreach (var t in around[v]) if (!dead[t] && Corner(t, u) >= 0) { dead[t] = true; alive--; }
                foreach (var (slot, corner) in swap) { tri[slot] = corner; around[u].Add(slot / 3); }
                around[u].RemoveAll(t => dead[t]);
                if (open[v]) foreach (var p in ring) if (p != u && openEdges.Remove(Edge(v, p))) openEdges.Add(Edge(u, p));
                q[u].Add(q[v]); area[u] += area[v]; gone[v] = true; around[v].Clear();
                foreach (var p in ring) Offer(p);
                Neighbours(u, ring); foreach (var p in ring.ToArray()) Offer(p);
            }
            if (alive > target) DropSmall(target);
        }

        /// <summary>Geht nichts mehr zusammen, fallen die kleinsten losen Teile weg (Schrauben, Kabel) – höchstens ein Viertel der Fläche.</summary>
        void DropSmall(int target)
        {
            var root = new int[pos.Length]; for (int i = 0; i < root.Length; i++) root[i] = i;
            int Find(int x) { while (root[x] != x) x = root[x] = root[root[x]]; return x; }
            for (int t = 0; t < dead.Length; t++) if (!dead[t]) { int a = Find(point[tri[t * 3]]); root[Find(point[tri[t * 3 + 1]])] = a; root[Find(point[tri[t * 3 + 2]])] = Find(a); }
            var parts = new Dictionary<int, (double area, List<int> tris)>(); double all = 0;
            for (int t = 0; t < dead.Length; t++)
            {
                if (dead[t]) continue; int r = Find(point[tri[t * 3]]); double ar = Cross(pos[point[tri[t * 3]]], pos[point[tri[t * 3 + 1]]], pos[point[tri[t * 3 + 2]]]).Length() / 2; all += ar;
                if (!parts.TryGetValue(r, out var p)) p = (0, new List<int>()); p.tris.Add(t); parts[r] = (p.area + ar, p.tris);
            }
            double budget = all * 0.25;
            foreach (var p in parts.Values.OrderBy(p => p.area))
            {
                if (alive <= target || p.area > budget || p.tris.Count == alive) break;
                budget -= p.area; foreach (var t in p.tris) { dead[t] = true; alive--; }
            }
            foreach (var l in around) l.RemoveAll(t => dead[t]);
        }

        DrawableModel Write()
        {
            var geos = new List<DrawableGeometry>(); var ids = new List<ushort>(); var boxes = new List<AABB_s>();
            var byGeo = new Dictionary<int, List<int>>();
            for (int t = 0; t < dead.Length; t++) if (!dead[t]) { int g = geo[tri[t * 3]]; if (!byGeo.TryGetValue(g, out var l)) byGeo[g] = l = new(); l.Add(t); }
            foreach (var (gi, ts) in byGeo.OrderBy(k => k.Key))
            {
                var s = model.Geometries[gi]; var vd = s.VertexData; int st = vd.Info.Stride;
                var map = new Dictionary<int, ushort>(); var verts = new List<int>(); var idx = new ushort[ts.Count * 3];
                var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue);
                for (int i = 0; i < idx.Length; i++)
                {
                    int w = tri[ts[i / 3] * 3 + i % 3];
                    if (!map.TryGetValue(w, out var id)) { id = map[w] = (ushort)verts.Count; verts.Add(src[w]); mn = Vector3.Min(mn, pos[point[w]]); mx = Vector3.Max(mx, pos[point[w]]); }
                    idx[i] = id;
                }
                var bytes = new byte[verts.Count * st];
                for (int i = 0; i < verts.Count; i++) Buffer.BlockCopy(vd.VertexBytes, verts[i] * st, bytes, i * st, st);
                var nd = new VertexData { VertexStride = st, VertexCount = verts.Count, Info = vd.Info, VertexType = vd.VertexType, VertexBytes = bytes };
                var old = s.VertexBuffer;
                var box = new AABB_s { Min = new Vector4(mn, s.AABB.Min.W), Max = new Vector4(mx, s.AABB.Max.W) };
                geos.Add(new DrawableGeometry
                {
                    VFT = s.VFT, ShaderID = s.ShaderID, Shader = s.Shader, BoneIds = s.BoneIds, AABB = box, VertexData = nd, VertexStride = (ushort)st, VerticesCount = (ushort)verts.Count,
                    VertexBuffer = new VertexBuffer { VFT = old.VFT, VertexStride = (ushort)st, Flags = old.Flags, VertexCount = (uint)verts.Count, Info = old.Info, Data1 = nd, Data2 = old.Data2 != null ? nd : null },
                    IndexBuffer = new IndexBuffer { VFT = s.IndexBuffer.VFT, IndicesCount = (uint)idx.Length, Indices = idx }, IndicesCount = (uint)idx.Length, TrianglesCount = (uint)ts.Count,
                });
                ids.Add(s.ShaderID); boxes.Add(box);
            }
            if (geos.Count == 0) return null;
            if (boxes.Count > 1) boxes.Insert(0, new AABB_s { Min = boxes.Select(b => b.Min).Aggregate(Vector4.Min), Max = boxes.Select(b => b.Max).Aggregate(Vector4.Max) });
            ushort c = (ushort)geos.Count;
            return new DrawableModel { VFT = model.VFT, SkeletonBinding = model.SkeletonBinding, RenderMaskFlags = model.RenderMaskFlags, Geometries = geos.ToArray(), ShaderMapping = ids.ToArray(), BoundsData = boxes.ToArray(), GeometriesCount1 = c, GeometriesCount2 = c, GeometriesCount3 = c };
        }
    }
}
