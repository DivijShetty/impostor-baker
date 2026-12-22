using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ImpostorBaker
{
    /// <summary>Finds a small convex outline around the solid pixels, so less empty space is drawn.</summary>
    internal static class TightMesh
    {
        public static readonly List<Vector2> FullQuad = new List<Vector2> { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };

        /// <summary>Returns a counter-clockwise outline in 0-1 cell space that contains every pixel with any alpha.</summary>
        public static List<Vector2> Outline(Color32[] atlas, int atlasSize, Vector2Int grid, IEnumerable<int> frames, int margin, int maxCorners = 8, IEnumerable<Vector2> include = null)
        {
            int w = atlasSize / grid.x, h = atlasSize / grid.y;
            var points = include == null ? new List<Vector2>() : include.Select(p => new Vector2(Mathf.Clamp01(p.x), Mathf.Clamp01(p.y))).ToList();
            foreach (int frame in frames)
            {
                int left = frame % grid.x * w, bottom = frame / grid.x * h;
                for (int y = 0; y < h; y++)
                {
                    int row = (bottom + y) * atlasSize + left, first = -1, last = -1;
                    for (int x = 0; x < w; x++)
                        if (atlas[row + x].a > 2) { if (first < 0) first = x; last = x; }
                    if (first < 0) continue;
                    float x0 = Mathf.Max(0, first - margin) / (float)w, x1 = Mathf.Min(w, last + 1 + margin) / (float)w;
                    float y0 = Mathf.Max(0, y - margin) / (float)h, y1 = Mathf.Min(h, y + 1 + margin) / (float)h;
                    points.Add(new Vector2(x0, y0)); points.Add(new Vector2(x1, y0));
                    points.Add(new Vector2(x0, y1)); points.Add(new Vector2(x1, y1));
                }
            }
            if (points.Count == 0) return new List<Vector2>(FullQuad);
            var hull = Simplify(ConvexHull(points), maxCorners);
            return hull.Count <= maxCorners && Area(hull) < 0.98f ? hull : new List<Vector2>(FullQuad);
        }

        public static float Area(List<Vector2> p)
        {
            float sum = 0;
            for (int i = 0; i < p.Count; i++) sum += Cross(p[i], p[(i + 1) % p.Count]);
            return Mathf.Abs(sum) * 0.5f;
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        internal static List<Vector2> ConvexHull(List<Vector2> points)
        {
            var sorted = points.Distinct().OrderBy(p => p.x).ThenBy(p => p.y).ToList();
            if (sorted.Count < 3) return sorted;
            var hull = new List<Vector2>();
            void Add(Vector2 p, int floor)
            {
                while (hull.Count >= floor && Cross(hull[hull.Count - 1] - hull[hull.Count - 2], p - hull[hull.Count - 1]) <= 1e-9f) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            foreach (var p in sorted) Add(p, 2);
            int lower = hull.Count + 1;
            for (int i = sorted.Count - 2; i >= 0; i--) Add(sorted[i], lower);
            hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        /// <summary>Removes edges by extending their neighbours. The outline only ever grows, and stays inside the cell.</summary>
        internal static List<Vector2> Simplify(List<Vector2> hull, int maxCorners)
        {
            while (hull.Count > maxCorners)
            {
                int best = -1, n = hull.Count;
                float bestArea = float.MaxValue;
                var bestPoint = Vector2.zero;
                for (int i = 0; i < n; i++)
                {
                    Vector2 a = hull[(i + n - 1) % n], b = hull[i], c = hull[(i + 1) % n], d = hull[(i + 2) % n];
                    Vector2 u = b - a, v = c - d;
                    float det = Cross(u, v);
                    if (Mathf.Abs(det) < 1e-10f) continue;
                    float t = Cross(c - b, v) / det, s = Cross(c - b, u) / det;
                    if (t < 0 || s > 0 && Cross(u, d - c) <= 0) continue;
                    var p = b + u * t;
                    if (p.x < -1e-5f || p.y < -1e-5f || p.x > 1 + 1e-5f || p.y > 1 + 1e-5f) continue;
                    float area = Cross(p - b, c - b);
                    if (area < -1e-9f || area >= bestArea) continue;
                    best = i; bestArea = area; bestPoint = p;
                }
                if (best < 0) break;
                hull[best] = new Vector2(Mathf.Clamp01(bestPoint.x), Mathf.Clamp01(bestPoint.y));
                hull.RemoveAt((best + 1) % n);
            }
            return hull;
        }
    }
}
