using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScopeHandjob
{
    /// <summary>Points covering weapon surfaces near the scope, bucketed in 2 cm cells for fast capsule tests.</summary>
    internal sealed class PointCloud
    {
        private const float Cell = 0.02f;
        private const int MaxPoints = 200000;
        private readonly Dictionary<long, List<Vector3>> cells = new Dictionary<long, List<Vector3>>();
        internal readonly List<Vector3> All = new List<Vector3>();

        internal PointCloud(float voxel = 0.003f) { this.voxel = voxel; }

        /// <summary>No more points will come: what only adding them needs is given back.</summary>
        internal void Done()
        {
            voxels.Clear();
            voxels.TrimExcess();
        }

        internal int Count => All.Count;
        internal bool Full => All.Count >= MaxPoints;

        // One point per 3 mm voxel is plenty for a finger (radius 8 mm): keeps dense meshes cheap.
        private readonly float voxel;
        private readonly HashSet<long> voxels = new HashSet<long>();
        private readonly Dictionary<long, List<int>> cellParts = new Dictionary<long, List<int>>();
        internal readonly List<string> PartNames = new List<string>();
        internal readonly List<int> AllParts = new List<int>();
        internal int CurrentPart = -1;

        private static long Key(int x, int y, int z) =>
            ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF);

        internal void BeginPart(string name)
        {
            PartNames.Add(name);
            CurrentPart = PartNames.Count - 1;
        }

        internal void Add(Vector3 p)
        {
            if (All.Count >= MaxPoints) return;
            if (!voxels.Add(Key(Mathf.FloorToInt(p.x / voxel), Mathf.FloorToInt(p.y / voxel), Mathf.FloorToInt(p.z / voxel)))) return;
            All.Add(p);
            AllParts.Add(CurrentPart);
            long key = Key(Mathf.FloorToInt(p.x / Cell), Mathf.FloorToInt(p.y / Cell), Mathf.FloorToInt(p.z / Cell));
            if (!cells.TryGetValue(key, out List<Vector3> list))
            {
                cells[key] = list = new List<Vector3>();
                cellParts[key] = new List<int>();
            }
            list.Add(p);
            cellParts[key].Add(CurrentPart);
        }

        /// <summary>Like Penetration, also naming the part that is hit deepest (for the log).</summary>
        internal float Explain(Vector3 a, Vector3 b, float r, out string part)
        {
            part = null;
            Vector3 min = Vector3.Min(a, b) - Vector3.one * r, max = Vector3.Max(a, b) + Vector3.one * r;
            Vector3 ab = b - a;
            float len2 = ab.sqrMagnitude, worst = 0f;
            for (int x = Mathf.FloorToInt(min.x / Cell); x <= Mathf.FloorToInt(max.x / Cell); x++)
            for (int y = Mathf.FloorToInt(min.y / Cell); y <= Mathf.FloorToInt(max.y / Cell); y++)
            for (int z = Mathf.FloorToInt(min.z / Cell); z <= Mathf.FloorToInt(max.z / Cell); z++)
            {
                long key = Key(x, y, z);
                if (!cells.TryGetValue(key, out List<Vector3> list)) continue;
                List<int> ids = cellParts[key];
                for (int i = 0; i < list.Count; i++)
                {
                    Vector3 p = list[i];
                    float t = len2 > 1e-10f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2) : 0f;
                    float pen = r - (a + ab * t - p).magnitude;
                    if (pen > worst)
                    {
                        worst = pen;
                        part = ids[i] >= 0 && ids[i] < PartNames.Count ? PartNames[ids[i]] : "?";
                    }
                }
            }
            return worst;
        }

        /// <summary>How deep the capsule a-b (radius r) goes into the points: 0 = clear.</summary>
        internal float Penetration(Vector3 a, Vector3 b, float r)
        {
            Vector3 min = Vector3.Min(a, b) - Vector3.one * r, max = Vector3.Max(a, b) + Vector3.one * r;
            int x0 = Mathf.FloorToInt(min.x / Cell), x1 = Mathf.FloorToInt(max.x / Cell);
            int y0 = Mathf.FloorToInt(min.y / Cell), y1 = Mathf.FloorToInt(max.y / Cell);
            int z0 = Mathf.FloorToInt(min.z / Cell), z1 = Mathf.FloorToInt(max.z / Cell);
            Vector3 ab = b - a;
            float len2 = ab.sqrMagnitude, r2 = r * r, worst = 0f;
            for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            for (int z = z0; z <= z1; z++)
            {
                if (!cells.TryGetValue(Key(x, y, z), out List<Vector3> list)) continue;
                foreach (Vector3 p in list)
                {
                    float t = len2 > 1e-10f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2) : 0f;
                    float d2 = (a + ab * t - p).sqrMagnitude;
                    if (d2 < r2)
                    {
                        float pen = r - Mathf.Sqrt(d2);
                        if (pen > worst) worst = pen;
                    }
                }
            }
            return worst;
        }

        private const int Bite = 3000; // points tried per step, about half a millisecond

        /// <summary>The whole surface: every vertex once, and points across the triangles bigger than spacing. A step every Bite.</summary>
        internal IEnumerator<bool> AddSurface(MeshGeometry g, Matrix4x4 m, float spacing)
        {
            var w = new Vector3[g.Vertices.Length];
            int work = 0;
            for (int i = 0; i < w.Length; i++)
            {
                Add(w[i] = m.MultiplyPoint3x4(g.Vertices[i]));
                if (++work >= Bite) { work = 0; yield return true; }
            }
            int[] t = g.Triangles;
            for (int k = 0; k + 2 < t.Length; k += 3)
            {
                work += 1 + AcrossTriangle(w[t[k]], w[t[k + 1]], w[t[k + 2]], spacing);
                if (work >= Bite) { work = 0; yield return true; }
            }
        }

        /// <summary>
        /// Rows from one corner to its opposite, shortest side, spacing apart at most, and so are the points in a row. Up to
        /// 0.9.143 every row had as many points as the longest side asked for: a long thin sliver tried thousands on the same
        /// few spots (CompM4 + 2x: 19 ms). Returns how many it tried.
        /// </summary>
        private int AcrossTriangle(Vector3 a, Vector3 b, Vector3 c, float spacing)
        {
            float ab = (b - a).sqrMagnitude, bc = (c - b).sqrMagnitude, ca = (a - c).sqrMagnitude, longest = Mathf.Max(ab, Mathf.Max(bc, ca));
            if (longest <= spacing * spacing) return 0; // its corners are in
            if (ab <= bc && ab <= ca) { Vector3 x = a; a = c; c = b; b = x; }       // from c to the side a-b
            else if (ca <= ab && ca <= bc) { Vector3 x = a; a = b; b = c; c = x; }  // from b to the side c-a
            Vector3 q = b - a, side = c - b;
            float width = side.magnitude;
            int rows = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(longest) / spacing), 1, 80), tried = 0;
            for (int i = 1; i <= rows; i++) // the corner itself is in
            {
                float u = (float)i / rows;
                int n = Mathf.Clamp(Mathf.CeilToInt(u * width / spacing), 1, 80);
                Vector3 from = a + q * u, step = side * (u / n);
                for (int j = 0; j <= n; j++) Add(from + step * j);
                tried += n + 1;
            }
            return tried;
        }

        /// <summary>
        /// The part's surface inside the box low-high, then solid along x (the gun's left to right). m takes the mesh into the
        /// cloud's space, whose axes are the gun's: right, up, ahead. In small steps.
        /// </summary>
        internal IEnumerator<bool> AddSolid(MeshGeometry g, Matrix4x4 m, Vector3 low, Vector3 high, float spacing)
        {
            int first = All.Count, work = 0;
            var w = new Vector3[g.Vertices.Length];
            var near = new bool[w.Length];
            bool any = false;
            for (int i = 0; i < w.Length; i++)
            {
                Vector3 p = w[i] = m.MultiplyPoint3x4(g.Vertices[i]);
                if (p.x >= low.x && p.y >= low.y && p.z >= low.z && p.x <= high.x && p.y <= high.y && p.z <= high.z)
                {
                    near[i] = any = true;
                    Add(p);
                }
                if (i % Bite == Bite - 1) yield return true;
            }
            int[] t = g.Triangles;
            for (int k = 0; any && k + 2 < t.Length; k += 3)
            {
                work++;
                if (near[t[k]] || near[t[k + 1]] || near[t[k + 2]]) work += AcrossTriangle(w[t[k]], w[t[k + 1]], w[t[k + 2]], spacing);
                if (work >= Bite) { work = 0; yield return true; }
            }
            if (!any) yield break;
            yield return true;
            FillAcross(first, Vector3.right, Vector3.up, Vector3.forward);
        }

        /// <summary>
        /// Makes the points from index first on solid: a point every few mm between the leftmost and the rightmost one of each
        /// row across the gun, so a finger inside a hollow receiver counts as in it. Holes seen from the side stay open.
        /// </summary>
        internal void FillAcross(int first, Vector3 across, Vector3 up, Vector3 along)
        {
            float row = Mathf.Max(0.004f, voxel), step = row + 0.001f;
            var rows = new Dictionary<long, Vector4>(); // left, right, height, along
            for (int i = first; i < All.Count; i++)
            {
                Vector3 p = All[i];
                float x = Vector3.Dot(p, across);
                int y = Mathf.FloorToInt(Vector3.Dot(p, up) / row), z = Mathf.FloorToInt(Vector3.Dot(p, along) / row);
                long key = Key(0, y, z);
                rows[key] = rows.TryGetValue(key, out Vector4 r) ? new Vector4(Mathf.Min(r.x, x), Mathf.Max(r.y, x), r.z, r.w)
                    : new Vector4(x, x, (y + 0.5f) * row, (z + 0.5f) * row);
            }
            foreach (Vector4 r in rows.Values)
            {
                int n = Mathf.CeilToInt((r.y - r.x) / step);
                for (int i = 1; i < n; i++) Add(across * Mathf.Lerp(r.x, r.y, (float)i / n) + up * r.z + along * r.w);
            }
        }

        /// <summary>Adds points on every triangle surface within range of centre, about spacing apart.</summary>
        internal void AddMesh(MeshGeometry g, Matrix4x4 toWorld, Vector3 centre, float range, float spacing)
        {
            if (g == null || g.Vertices == null || g.Triangles == null) return;
            var w = new Vector3[g.Vertices.Length];
            for (int i = 0; i < w.Length; i++) w[i] = toWorld.MultiplyPoint3x4(g.Vertices[i]);
            float r2 = range * range;
            int[] t = g.Triangles;
            for (int k = 0; k + 2 < t.Length; k += 3)
            {
                if (All.Count >= MaxPoints) return;
                Vector3 a = w[t[k]], b = w[t[k + 1]], c = w[t[k + 2]];
                Vector3 lo = Vector3.Min(a, Vector3.Min(b, c)), hi = Vector3.Max(a, Vector3.Max(b, c));
                Vector3 closest = Vector3.Max(lo, Vector3.Min(centre, hi));
                if ((closest - centre).sqrMagnitude > r2) continue;
                float edge = Mathf.Max((b - a).magnitude, Mathf.Max((c - b).magnitude, (a - c).magnitude));
                int n = Mathf.Clamp(Mathf.CeilToInt(edge / spacing), 1, 80);
                if (n == 1)
                {
                    // Small triangle: its corners are enough (shared corners are dropped by the voxel check).
                    if ((a - centre).sqrMagnitude <= r2) Add(a);
                    if ((b - centre).sqrMagnitude <= r2) Add(b);
                    if ((c - centre).sqrMagnitude <= r2) Add(c);
                    continue;
                }
                for (int i = 0; i <= n; i++)
                for (int j = 0; j <= n - i; j++)
                {
                    Vector3 p = a + (b - a) * ((float)i / n) + (c - a) * ((float)j / n);
                    if ((p - centre).sqrMagnitude <= r2) Add(p);
                }
            }
        }
    }

    /// <summary>Which of a gun's models count.</summary>
    internal static partial class WeaponPoints
    {
        internal const float Spacing = 0.003f;

        internal static bool IsLowLodName(string name) =>
            name.IndexOf("LOD1", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("LOD2", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("LOD3", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
