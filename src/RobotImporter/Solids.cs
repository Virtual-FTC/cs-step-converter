namespace RobotImporter;

/// <summary>
/// Gets out of a triangle mesh what a STEP file says exactly: the separate solids, their volumes, and their round faces.
/// For CAD that comes as meshes (see UrdfFile.cs).
/// </summary>
public static class Solids
{
    /// <summary>Pieces that share no edge are separate solids. A mesh with gaps between its triangles stays in one piece.</summary>
    public static List<Mesh> Split(Mesh m)
    {
        var edges = Edges(m);
        var set = new Sets(m.Triangles);
        foreach (var e in edges.Values) for (int i = 1; i < e.Count; i++) set.Join(e[0], e[i]);
        var pieces = Enumerable.Range(0, m.Triangles).GroupBy(set.Of).Select(g => g.ToList()).ToList();
        if (pieces.Count == 1 || pieces.Average(p => p.Count) < 4) return new() { m };
        var solids = pieces.Select(p => new Mesh { V = p.SelectMany(t => m.V.GetRange(t * 3, 3)).ToList() }).ToList();
        // the wall of a hollow inside faces the other way: it belongs to the solid around it
        var hollows = solids.Where(s => Measure(s).volume < 0).ToList();
        foreach (var h in hollows)
        {
            var b = h.Bounds();
            var around = solids.Where(s => !hollows.Contains(s) && s.Bounds() is var o && o.Contains(b.Min, 0.01) && o.Contains(b.Max, 0.01)).MinBy(s => s.Bounds().Size.Length);
            if (around == null) continue;
            around.Append(h);
            solids.Remove(h);
        }
        return solids;
    }

    /// <summary>Volume (below 0 when it is inside out), middle, and the directions it is longest to shortest along with the moments of inertia about them.</summary>
    public static (double volume, double area, Vec3 centre, Vec3[] axes, double[] moments) Measure(Mesh m)
    {
        double volume = 0, area = 0;
        var sum = Vec3.Zero;
        var c = new double[3, 3];
        var o = m.V.Count > 0 ? m.V[0] : Vec3.Zero; // near the part, for precision
        for (int i = 0; i < m.V.Count; i += 3)
        {
            Vec3 a = m.V[i] - o, b = m.V[i + 1] - o, d = m.V[i + 2] - o;
            area += (b - a).Cross(d - a).Length / 2;
            double v = a.Dot(b.Cross(d)) / 6;
            volume += v;
            var s = a + b + d;
            sum += s * (v / 4);
            for (int r = 0; r < 3; r++)
                for (int k = 0; k < 3; k++) c[r, k] += v / 20 * (s[r] * s[k] + a[r] * a[k] + b[r] * b[k] + d[r] * d[k]);
        }
        if (Math.Abs(volume) < 1e-9) return (0, area, m.Bounds().Center, new[] { Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ }, new double[3]);
        var mid = sum / volume;
        for (int r = 0; r < 3; r++) for (int k = 0; k < 3; k++) c[r, k] = (c[r, k] - volume * mid[r] * mid[k]) * Math.Sign(volume);
        var (values, axes) = Eigen(c);
        double all = values.Sum();
        return (volume, area, mid + o, axes, values.Select(x => all - x).ToArray());
    }

    /// <summary>The round faces: shafts, holes, cans. Found from strips of triangles that bend about one line.</summary>
    public static List<CadCylinder> Cylinders(Mesh m, Vec3[] axes)
    {
        const double Flat = 0.01; // how far a face may lean from the line it bends about
        var edges = Edges(m);
        int n = m.Triangles;
        var normal = new Vec3[n];
        var area = new double[n];
        for (int t = 0; t < n; t++) { var x = (m.V[t * 3 + 1] - m.V[t * 3]).Cross(m.V[t * 3 + 2] - m.V[t * 3]); area[t] = x.Length / 2; normal[t] = x.Normalized(); }
        // neighbours that bend a little: 31 degrees lets in a circle of 12 pieces, but not a hexagon
        var smooth = edges.Values.Where(e => e.Count == 2 && normal[e[0]].Dot(normal[e[1]]) > 0.857).ToList();

        List<List<int>> Strips(Func<int, bool> with)
        {
            var set = new Sets(n);
            foreach (var e in smooth) if (with(e[0]) && with(e[1])) set.Join(e[0], e[1]);
            return Enumerable.Range(0, n).Where(t => area[t] > 0 && with(t)).GroupBy(set.Of).Select(g => g.ToList()).Where(g => g.Count >= 8).ToList();
        }
        CadCylinder? Fit(List<int> strip)
        {
            var c = new double[3, 3];
            foreach (var t in strip) for (int r = 0; r < 3; r++) for (int k = 0; k < 3; k++) c[r, k] += area[t] * normal[t][r] * normal[t][k];
            var (values, dirs) = Eigen(c);
            double all = values.Sum();
            if (all <= 0 || values[1] / all < 0.02 || values[2] / all > Flat * Flat) return null; // flat, or bent both ways
            var axis = dirs[2]; var u = dirs[0]; var v = axis.Cross(u);
            if (strip.Select(t => (int)Math.Round(Math.Atan2(normal[t].Dot(v), normal[t].Dot(u)) * 90 / Math.PI)).Distinct().Count() < 6) return null;
            // the line every face looks away from (or at) from the same distance: n·p = n·c + r
            var a = new double[3, 4];
            foreach (var t in strip)
            {
                var p = (m.V[t * 3] + m.V[t * 3 + 1] + m.V[t * 3 + 2]) / 3;
                double[] row = { normal[t].Dot(u), normal[t].Dot(v), 1, normal[t].Dot(p) };
                for (int r = 0; r < 3; r++) for (int k = 0; k < 4; k++) a[r, k] += area[t] * row[r] * row[k];
            }
            if (Solve(a) is not { } s) return null;
            var at = u * s[0] + v * s[1];
            var far = strip.SelectMany(t => new[] { m.V[t * 3], m.V[t * 3 + 1], m.V[t * 3 + 2] }).ToList();
            var away = far.Select(p => p.DistanceToLine(at, axis)).ToList();
            double radius = away.Average();
            if (radius < 0.5 || away.Max() - away.Min() > Math.Max(0.1, radius * 0.02)) return null;
            double lo = far.Min(p => p.Dot(axis)), hi = far.Max(p => p.Dot(axis));
            return new CadCylinder { Radius = Math.Round(radius, 3), Axis = axis.ToArray(6), Point = (at + axis * ((lo + hi) / 2)).ToArray(), Area = strip.Sum(t => area[t]) };
        }

        var found = new List<CadCylinder>();
        foreach (var strip in Strips(_ => true))
        {
            if (Fit(strip) is { } whole) { found.Add(whole); continue; }
            // a rounded edge joins it to other faces: look only at the faces along the likely lines
            var mine = strip.ToHashSet();
            var tried = new List<Vec3>();
            foreach (var axis in axes.Append(Vec3.UnitX).Append(Vec3.UnitY).Append(Vec3.UnitZ))
            {
                if (tried.Any(t => Math.Abs(t.Dot(axis)) > 0.9999)) continue;
                tried.Add(axis);
                found.AddRange(Strips(t => mine.Contains(t) && Math.Abs(normal[t].Dot(axis)) < Flat).Select(Fit).OfType<CadCylinder>());
            }
        }
        return found;
    }

    // ------------------------------------------------------------------ arithmetic

    /// <summary>Which triangles meet at each edge. Corners at exactly the same place are one corner.</summary>
    static Dictionary<(int, int), List<int>> Edges(Mesh m)
    {
        var ids = new Dictionary<Vec3, int>();
        var points = new int[m.V.Count];
        for (int i = 0; i < points.Length; i++)
            if (!ids.TryGetValue(m.V[i], out points[i])) ids[m.V[i]] = points[i] = ids.Count;
        var edges = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < points.Length; i++)
        {
            int a = points[i], b = points[i % 3 == 2 ? i - 2 : i + 1];
            if (a == b) continue;
            var key = a < b ? (a, b) : (b, a);
            if (!edges.TryGetValue(key, out var l)) edges[key] = l = new(2);
            l.Add(i / 3);
        }
        return edges;
    }

    sealed class Sets
    {
        readonly int[] up;
        public Sets(int n) => up = Enumerable.Range(0, n).ToArray();
        public int Of(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        public void Join(int a, int b) => up[Of(a)] = Of(b);
    }

    /// <summary>Eigenvalues, largest first, and their directions, of a symmetric matrix (Jacobi's method).</summary>
    static (double[] values, Vec3[] axes) Eigen(double[,] of)
    {
        var a = (double[,])of.Clone();
        var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 30; sweep++)
        {
            double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
            if (off <= 1e-14 * (Math.Abs(a[0, 0]) + Math.Abs(a[1, 1]) + Math.Abs(a[2, 2]))) break;
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (a[p, q] == 0) continue;
                    double th = (a[q, q] - a[p, p]) / (2 * a[p, q]), t = (th >= 0 ? 1 : -1) / (Math.Abs(th) + Math.Sqrt(th * th + 1));
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < 3; k++) (a[k, p], a[k, q]) = (c * a[k, p] - s * a[k, q], s * a[k, p] + c * a[k, q]);
                    for (int k = 0; k < 3; k++) (a[p, k], a[q, k]) = (c * a[p, k] - s * a[q, k], s * a[p, k] + c * a[q, k]);
                    for (int k = 0; k < 3; k++) (v[k, p], v[k, q]) = (c * v[k, p] - s * v[k, q], s * v[k, p] + c * v[k, q]);
                }
        }
        var order = new[] { 0, 1, 2 }.OrderByDescending(i => a[i, i]).ToArray();
        return (order.Select(i => a[i, i]).ToArray(), order.Select(i => new Vec3(v[0, i], v[1, i], v[2, i]).Normalized()).ToArray());
    }

    static double[]? Solve(double[,] a)
    {
        for (int i = 0; i < 3; i++)
        {
            int best = i;
            for (int r = i + 1; r < 3; r++) if (Math.Abs(a[r, i]) > Math.Abs(a[best, i])) best = r;
            if (Math.Abs(a[best, i]) < 1e-12) return null;
            for (int k = 0; k < 4; k++) (a[i, k], a[best, k]) = (a[best, k], a[i, k]);
            for (int r = 0; r < 3; r++)
            {
                if (r == i) continue;
                double f = a[r, i] / a[i, i];
                for (int k = i; k < 4; k++) a[r, k] -= f * a[i, k];
            }
        }
        return new[] { a[0, 3] / a[0, 0], a[1, 3] / a[1, 1], a[2, 3] / a[2, 2] };
    }
}
