using SharpDX;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CodeWalker.World
{
    /// <summary>A simple polygon extruded along Z. Positions use a local frame for precision.</summary>
    public sealed class ZoneClipper
    {
        public sealed class Vertex
        {
            public Vector3 Position;
            public float[] Attributes;
            public Vertex(Vector3 p, float[] attributes = null) { Position = p; Attributes = attributes ?? new float[0]; }
            internal static Vertex Lerp(Vertex a, Vertex b, float t)
            {
                var data = new float[a.Attributes.Length];
                for (int i = 0; i < data.Length; i++) data[i] = a.Attributes[i] + (b.Attributes[i] - a.Attributes[i]) * t;
                return new Vertex(Vector3.Lerp(a.Position, b.Position, t), data);
            }
        }

        public const float Epsilon = 0.00001f;
        public Vector2[] Polygon { get; }
        public float MinZ { get; }
        public float MaxZ { get; }
        public bool IsConvex { get; }
        private readonly List<Vector2[]> cells = new List<Vector2[]>();

        public ZoneClipper(IEnumerable<Vector2> polygon, float minZ, float maxZ)
        {
            Polygon = polygon.ToArray(); MinZ = minZ; MaxZ = maxZ;
            if (Polygon.Length < 3 || Polygon.Length > 256 || !Finite(minZ) || !Finite(maxZ) || maxZ <= minZ)
                throw new ArgumentException("Use 3–256 polygon points and a non-empty height range.");
            for (int i = 0; i < Polygon.Length; i++)
            {
                var a = Polygon[i]; var b = Polygon[(i + 1) % Polygon.Length];
                if (!Finite(a.X) || !Finite(a.Y) || (a - b).LengthSquared() < Epsilon * Epsilon)
                    throw new ArgumentException("The polygon contains an invalid or repeated point.");
                for (int j = i + 1; j < Polygon.Length; j++)
                {
                    if (j == i + 1 || (i == 0 && j == Polygon.Length - 1)) continue;
                    if (SegmentsIntersect(a, b, Polygon[j], Polygon[(j + 1) % Polygon.Length]))
                        throw new ArgumentException("The polygon intersects itself.");
                }
            }
            float area = 0;
            for (int i = 0; i < Polygon.Length; i++) area += Cross(Polygon[i], Polygon[(i + 1) % Polygon.Length]);
            if (Math.Abs(area) < Epsilon) throw new ArgumentException("The polygon has zero area.");
            if (area < 0) Array.Reverse(Polygon);
            IsConvex = Enumerable.Range(0, Polygon.Length).All(i =>
                Side(Polygon[i], Polygon[(i + 1) % Polygon.Length], Polygon[(i + 2) % Polygon.Length]) >= 0);
            var ring = Polygon.ToList();
            // Remove redundant collinear points before ear clipping.
            bool changed = true;
            while (changed && ring.Count > 3)
            {
                changed = false;
                for (int i = 0; i < ring.Count; i++)
                    if (Math.Abs(Side(ring[(i + ring.Count - 1) % ring.Count], ring[i], ring[(i + 1) % ring.Count])) < Epsilon)
                    { ring.RemoveAt(i); changed = true; break; }
            }
            while (ring.Count > 3)
            {
                bool found = false;
                for (int i = 0; i < ring.Count; i++)
                {
                    int previous = (i + ring.Count - 1) % ring.Count, next = (i + 1) % ring.Count;
                    var a = ring[previous]; var b = ring[i]; var c = ring[next];
                    if (Side(a, b, c) <= Epsilon) continue;
                    if (ring.Where((p, k) => k != previous && k != i && k != next).Any(p => InTriangle(p, a, b, c))) continue;
                    cells.Add(new[] { a, b, c }); ring.RemoveAt(i); found = true; break;
                }
                if (!found) throw new ArgumentException("Unable to triangulate this polygon; move nearly overlapping points.");
            }
            cells.Add(ring.ToArray());
        }

        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
        private static float Side(Vector2 a, Vector2 b, Vector2 p) => Cross(b - a, p - a);
        private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c) =>
            Side(a, b, p) >= -Epsilon && Side(b, c, p) >= -Epsilon && Side(c, a, p) >= -Epsilon;
        private static bool SegmentsIntersect(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            return Math.Max(a.X, b.X) + Epsilon >= Math.Min(c.X, d.X) && Math.Max(c.X, d.X) + Epsilon >= Math.Min(a.X, b.X)
                && Math.Max(a.Y, b.Y) + Epsilon >= Math.Min(c.Y, d.Y) && Math.Max(c.Y, d.Y) + Epsilon >= Math.Min(a.Y, b.Y)
                && Side(a, b, c) * Side(a, b, d) <= Epsilon * Epsilon && Side(c, d, a) * Side(c, d, b) <= Epsilon * Epsilon;
        }

        public bool Contains(Vector3 p) => p.Z >= MinZ - Epsilon && p.Z <= MaxZ + Epsilon
            && cells.Any(t => InTriangle(new Vector2(p.X, p.Y), t[0], t[1], t[2]));

        public bool OverlapsBox(Vector3 min, Vector3 max)
        {
            if (min == max) return Contains(min);
            if (max.Z < MinZ || min.Z > MaxZ) return false;
            // Separating axes of each triangle and the XY rectangle. Works for
            // flat decals and when the rectangle completely surrounds the zone.
            foreach (var t in cells)
            {
                if (t.All(p => p.X < min.X) || t.All(p => p.X > max.X) ||
                    t.All(p => p.Y < min.Y) || t.All(p => p.Y > max.Y)) continue;
                bool separated = false;
                for (int i = 0; i < 3; i++)
                {
                    var a = t[i]; var b = t[(i + 1) % 3];
                    var furthest = new Vector2(b.Y > a.Y ? min.X : max.X, b.X > a.X ? max.Y : min.Y);
                    if (Side(a, b, furthest) < -Epsilon) { separated = true; break; }
                }
                if (!separated) return true;
            }
            return false;
        }

        public bool ContainsBox(Vector3 min, Vector3 max)
        {
            if (min.Z < MinZ || max.Z > MaxZ) return false;
            var corners = new[] { new Vector2(min.X, min.Y), new Vector2(max.X, min.Y), new Vector2(max.X, max.Y), new Vector2(min.X, max.Y) };
            if (!corners.All(p => Contains(new Vector3(p, min.Z)))) return false;
            if (IsConvex) return true;
            // All corners may lie on opposite sides of a concave inlet. Treat
            // contact with its boundary conservatively and let triangle clipping decide.
            for (int i = 0; i < Polygon.Length; i++)
            {
                var a = Polygon[i]; var b = Polygon[(i + 1) % Polygon.Length];
                if (Math.Max(a.X,b.X) < min.X || Math.Min(a.X,b.X) > max.X ||
                    Math.Max(a.Y,b.Y) < min.Y || Math.Min(a.Y,b.Y) > max.Y) continue;
                if (!corners.All(p => Side(a,b,p) > Epsilon) && !corners.All(p => Side(a,b,p) < -Epsilon)) return false;
            }
            return true;
        }

        public Vector2[][] GetTriangles() => cells.Select(t => t.ToArray()).ToArray();

        // One cutter per source geometry. Its cache shares intersections between indexed
        // neighbours, while coincident vertices on different UV/normal seams stay distinct.
        public sealed class MeshCutter
        {
            private readonly ZoneClipper volume;
            private readonly Dictionary<(Vertex, Vertex, int), Vertex> intersections = new Dictionary<(Vertex, Vertex, int), Vertex>();
            public MeshCutter(ZoneClipper volume) { this.volume = volume; }

            private Vertex Intersect(Vertex a, Vertex b, double da, double db, int plane)
            {
                if (da == 0) return a;
                if (db == 0) return b;
                if (intersections.TryGetValue((a,b,plane), out var found) || intersections.TryGetValue((b,a,plane), out found)) return found;
                return intersections[(a,b,plane)] = Vertex.Lerp(a, b, (float)(da / (da - db)));
            }

            private List<Vertex> Half(List<Vertex> polygon, double[] distances, int plane, int sign)
            {
                var result = new List<Vertex>();
                int prev = polygon.Count - 1;
                for (int i = 0; i < polygon.Count; prev = i++)
                {
                    if (distances[i] * distances[prev] < 0)
                        result.Add(Intersect(polygon[prev], polygon[i], distances[prev], distances[i], plane));
                    if (sign * distances[i] >= 0) result.Add(polygon[i]);
                }
                return result;
            }

            public IEnumerable<Vertex[]> Clip(Vertex a, Vertex b, Vertex c)
            {
                var face = new List<Vertex> { a, b, c };
                for (int z = 0; z < 2; z++)
                {
                    var distances = face.Select(v => z == 0 ? (double)v.Position.Z - volume.MinZ : (double)volume.MaxZ - v.Position.Z).ToArray();
                    if (distances.Any(d => d < 0)) face = Half(face, distances, -1-z, 1);
                    if (face.Count < 3) yield break;
                }
                var pieces = new List<List<Vertex>> { face };
                var ring = volume.Polygon;
                for (int edge = 0; edge < ring.Length; edge++)
                {
                    var start = ring[edge]; var end = ring[(edge + 1) % ring.Length];
                    double dx = (double)end.X - start.X, dy = (double)end.Y - start.Y;
                    for (int k = pieces.Count - 1; k >= 0; k--)
                    {
                        var poly = pieces[k];
                        // A diagonal of the zone triangulation must never split an interior face.
                        if (poly.All(v => v.Position.X < Math.Min(start.X,end.X)) || poly.All(v => v.Position.X > Math.Max(start.X,end.X))
                            || poly.All(v => v.Position.Y < Math.Min(start.Y,end.Y)) || poly.All(v => v.Position.Y > Math.Max(start.Y,end.Y))) continue;
                        var d = poly.Select(v => dx * ((double)v.Position.Y - start.Y) - dy * ((double)v.Position.X - start.X)).ToArray();
                        if (!(d.Min() < 0 && d.Max() > 0)) continue;
                        // The finite contour segment must reach the piece, not just its supporting line.
                        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                        for (int i = 0, j = poly.Count-1; i < poly.Count; j = i++)
                        {
                            if (d[i] * d[j] > 0) continue;
                            var p = poly[i].Position; var q = poly[j].Position;
                            double t = d[i] == 0 ? 0 : d[i] / (d[i] - d[j]);
                            double s = dx * (p.X-start.X + t*((double)q.X-p.X)) + dy * (p.Y-start.Y + t*((double)q.Y-p.Y));
                            lo = Math.Min(lo,s); hi = Math.Max(hi,s);
                        }
                        if (hi < 0 || lo > dx*dx + dy*dy) continue;
                        pieces[k] = Half(poly, d, edge, 1);
                        pieces.Add(Half(poly, d, edge, -1));
                    }
                }
                foreach (var poly in pieces)
                {
                    var center = poly.Aggregate(Vector3.Zero,(sum,v) => sum + v.Position) / poly.Count;
                    if (!volume.Contains(center)) continue;
                    for (int i = 1; i + 1 < poly.Count; i++)
                        if (Vector3.Cross(poly[i].Position-poly[0].Position, poly[i+1].Position-poly[0].Position).LengthSquared() >= 1e-14f)
                            yield return new[] {poly[0], poly[i], poly[i+1]};
                }
            }
        }

        /// <summary>Returns triangles, interpolating all continuous vertex attributes at cuts. No caps.</summary>
        public List<Vertex[]> Clip(Vertex a, Vertex b, Vertex c)
        {
            var result = new List<Vertex[]>();
            foreach (var cell in cells)
            {
                var poly = new List<Vertex> { a, b, c };
                for (int edge = 0; edge < 3 && poly.Count >= 3; edge++)
                {
                    var p = cell[edge]; var q = cell[(edge + 1) % 3];
                    var length = (q - p).Length();
                    poly = Cut(poly, v => Side(p, q, new Vector2(v.X, v.Y)) / length);
                }
                poly = Cut(poly, v => v.Z - MinZ);
                poly = Cut(poly, v => MaxZ - v.Z);
                for (int i = 1; i + 1 < poly.Count; i++)
                {
                    var tri = new[] { poly[0], poly[i], poly[i + 1] };
                    if (Vector3.Cross(tri[1].Position - tri[0].Position, tri[2].Position - tri[0].Position).LengthSquared() < 1e-14f) continue;
                    // A vertical source triangle can lie exactly on an internal triangulation edge.
                    if (result.Any(t => tri.All(v => t.Any(w => (v.Position - w.Position).LengthSquared() < 1e-12f)))) continue;
                    result.Add(tri);
                }
            }
            return result;
        }

        private static List<Vertex> Cut(List<Vertex> input, Func<Vector3, float> distance)
        {
            var output = new List<Vertex>();
            if (input.Count < 3) return output;
            var a = input[input.Count - 1]; float da = distance(a.Position);
            foreach (var b in input)
            {
                float db = distance(b.Position);
                bool ina = da >= 0, inb = db >= 0;
                if (ina != inb) output.Add(Vertex.Lerp(a, b, da / (da - db)));
                if (inb) output.Add(b);
                a = b; da = db;
            }
            return output;
        }
    }
}
