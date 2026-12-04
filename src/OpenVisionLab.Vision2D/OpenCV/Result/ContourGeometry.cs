using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Immutable geometry of a simple closed ring of integer vertices in input-image coordinates (x right, y down).</summary>
    /// <remarks>Coordinates follow the given vertices; there is no half-pixel dilation or combination with child holes.
    /// Shape calculation is opt-in. Sorting and hull construction take O(n log n); validation of overlapping segment boxes can take O(n²) for pathological rings.</remarks>
    public sealed class ContourGeometry
    {
        private readonly Point[] ring;

        public double AreaPx2 { get; }
        public double PerimeterPx { get; }
        public double Circularity => 4 * Math.PI * AreaPx2 / (PerimeterPx * PerimeterPx);
        public double HullAreaPx2 { get; }
        public double Solidity => AreaPx2 / HullAreaPx2;
        public Point2d BoxCenter { get; }
        /// <summary>Long side of the minimum-area enclosing rectangle.</summary>
        public double BoxWidthPx { get; }
        public double BoxHeightPx { get; }
        /// <summary>Clockwise angle of the width axis from image +X, in [0,180). Equal-area boxes can have more than one valid orientation.</summary>
        public double BoxAngleDegrees { get; }
        /// <summary>Four immutable corners. Starting at negative width/height offsets from center, traverse +width then +height in image coordinates.</summary>
        public IReadOnlyList<Point2d> BoxCorners { get; }

        private ContourGeometry(Point[] points, Point[] hull, double area, double perimeter)
        {
            ring = points;
            AreaPx2 = area;
            PerimeterPx = perimeter;
            HullAreaPx2 = PolygonArea(hull);
            MinimumBox(hull, out Point2d center, out Point2d axis, out double width, out double height);
            BoxCenter = center;
            BoxWidthPx = width;
            BoxHeightPx = height;
            BoxAngleDegrees = Math.Atan2(axis.Y, axis.X) * 180 / Math.PI;
            double hx = axis.X * width / 2, hy = axis.Y * width / 2;
            double vx = -axis.Y * height / 2, vy = axis.X * height / 2;
            BoxCorners = Array.AsReadOnly(new[]
            {
                new Point2d(center.X - hx - vx, center.Y - hy - vy), new Point2d(center.X + hx - vx, center.Y + hy - vy),
                new Point2d(center.X + hx + vx, center.Y + hy + vy), new Point2d(center.X - hx + vx, center.Y - hy + vy)
            });
        }

        /// <summary>Snapshots one cyclically ordered ring. Returns false and null for null, degenerate, retraced or self-intersecting boundaries.</summary>
        /// <remarks>Consecutive duplicate vertices, a repeated closing vertex and collinear forward subdivisions do not change geometry.
        /// Do not modify the array during this call; subsequent mutations do not affect the snapshot.</remarks>
        public static bool TryCreate(Point[] boundary, out ContourGeometry geometry)
        {
            geometry = null;
            if (boundary == null || boundary.Length < 3) return false;
            var vertices = new List<Point>(boundary.Length);
            foreach (Point p in boundary)
                if (vertices.Count == 0 || vertices[vertices.Count - 1] != p) vertices.Add(p);
            if (vertices.Count > 1 && vertices[0] == vertices[vertices.Count - 1]) vertices.RemoveAt(vertices.Count - 1);
            if (vertices.Count < 3 || new HashSet<Point>(vertices).Count != vertices.Count) return false;

            var turns = new List<Point>(vertices.Count);
            for (int i = 0; i < vertices.Count; i++)
            {
                Point a = vertices[i == 0 ? vertices.Count - 1 : i - 1], b = vertices[i], c = vertices[(i + 1) % vertices.Count];
                if (Cross(a, b, c) != 0) turns.Add(b);
                else if (Dot(c, b, (long)b.X - a.X, (long)b.Y - a.Y) <= 0) return false;
            }
            Point[] ring = turns.ToArray();
            if (ring.Length < 3) return false;
            double area = PolygonArea(ring);
            if (area == 0 || IntersectsItself(ring)) return false;
            double perimeter = 0;
            for (int i = 0; i < ring.Length; i++)
            {
                Point a = ring[i], b = ring[(i + 1) % ring.Length];
                double dx = (double)b.X - a.X, dy = (double)b.Y - a.Y;
                perimeter += Math.Sqrt(dx * dx + dy * dy);
            }
            geometry = new ContourGeometry(ring, ConvexHull(ring), area, perimeter);
            return true;
        }

        // Integer-coordinate predicates stay exact across the full Int32 range, including a thin ring at a large offset.
        private static decimal Cross(Point a, Point b, Point c) =>
            ((decimal)b.X - a.X) * ((decimal)c.Y - a.Y) - ((decimal)b.Y - a.Y) * ((decimal)c.X - a.X);

        private static decimal Dot(Point a, Point origin, long dx, long dy) =>
            ((decimal)a.X - origin.X) * dx + ((decimal)a.Y - origin.Y) * dy;

        private static double PolygonArea(Point[] points)
        {
            decimal twiceArea = 0;
            for (int i = 1; i < points.Length - 1; i++) twiceArea += Cross(points[0], points[i], points[i + 1]);
            return (double)(Math.Abs(twiceArea) / 2);
        }

        private static bool IntersectsItself(Point[] points)
        {
            int n = points.Length;
            bool sweepX = (long)points.Max(p => p.X) - points.Min(p => p.X) >= (long)points.Max(p => p.Y) - points.Min(p => p.Y);
            int[] order = Enumerable.Range(0, n).OrderBy(i => sweepX ? Math.Min(points[i].X, points[(i + 1) % n].X)
                : Math.Min(points[i].Y, points[(i + 1) % n].Y)).ToArray();
            for (int first = 0; first < n; first++)
            {
                int i = order[first], nextI = (i + 1) % n;
                Point a = points[i], b = points[nextI];
                int end = sweepX ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
                for (int second = first + 1; second < n; second++)
                {
                    int j = order[second], nextJ = (j + 1) % n;
                    Point c = points[j], d = points[nextJ];
                    if ((sweepX ? Math.Min(c.X, d.X) : Math.Min(c.Y, d.Y)) > end) break;
                    if (nextI == j || nextJ == i) continue;
                    if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) || Math.Max(c.X, d.X) < Math.Min(a.X, b.X) ||
                        Math.Max(a.Y, b.Y) < Math.Min(c.Y, d.Y) || Math.Max(c.Y, d.Y) < Math.Min(a.Y, b.Y)) continue;
                    if (Math.Sign(Cross(a, b, c)) * Math.Sign(Cross(a, b, d)) <= 0 &&
                        Math.Sign(Cross(c, d, a)) * Math.Sign(Cross(c, d, b)) <= 0) return true;
                }
            }
            return false;
        }

        private static Point[] ConvexHull(Point[] ring)
        {
            Point[] sorted = ring.OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
            var hull = new List<Point>(sorted.Length);
            foreach (Point p in sorted)
            {
                while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            int lowerCount = hull.Count;
            for (int i = sorted.Length - 2; i >= 0; i--)
            {
                Point p = sorted[i];
                while (hull.Count > lowerCount && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
            return hull.ToArray();
        }

        // Rotating calipers on the counterclockwise hull. Each support index advances around the hull as the axes turn.
        // Local integer projections avoid the loss of small features inherent in a global float RotatedRect.
        private static void MinimumBox(Point[] hull, out Point2d center, out Point2d axis, out double width, out double height)
        {
            center = new Point2d(); axis = new Point2d(); width = 0; height = 0;
            double bestArea = double.PositiveInfinity;
            int low = -1, high = -1, opposite = -1;
            for (int i = 0; i < hull.Length; i++)
            {
                Point a = hull[i], b = hull[(i + 1) % hull.Length];
                long dx = (long)b.X - a.X, dy = (long)b.Y - a.Y;
                low = Support(hull, low, -dx, -dy);
                high = Support(hull, high, dx, dy);
                opposite = Support(hull, opposite, -dy, dx);
                decimal lo = Dot(hull[low], a, dx, dy), hi = Dot(hull[high], a, dx, dy);
                decimal normalSpan = Dot(hull[opposite], a, -dy, dx);
                double length = Math.Sqrt((double)dx * dx + (double)dy * dy);
                double span = (double)(hi - lo) / length, depth = (double)normalSpan / length;
                double candidateArea = span * depth;
                if (candidateArea >= bestArea) continue;
                bestArea = candidateArea;
                double ux = dx / length, uy = dy / length, midpoint = (double)(lo + hi) / (2 * length);
                center = new Point2d(a.X + ux * midpoint - uy * depth / 2, a.Y + uy * midpoint + ux * depth / 2);
                axis = span >= depth ? new Point2d(ux, uy) : new Point2d(-uy, ux);
                if (axis.Y < 0 || (axis.Y == 0 && axis.X < 0)) axis = new Point2d(-axis.X, -axis.Y);
                width = Math.Max(span, depth); height = Math.Min(span, depth);
            }
        }

        private static int Support(Point[] hull, int index, long dx, long dy)
        {
            if (index < 0)
            {
                index = 0;
                for (int i = 1; i < hull.Length; i++)
                    if (Dot(hull[i], hull[index], dx, dy) > 0) index = i;
                return index;
            }
            int next = (index + 1) % hull.Length;
            while (Dot(hull[next], hull[index], dx, dy) >= 0)
            {
                index = next;
                next = (index + 1) % hull.Length;
            }
            return index;
        }

        /// <summary>Shortest distance to this ring in input pixels. Positive inside, zero on the boundary, negative outside, independent of winding.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The query is nonfinite or its distance is outside the finite double range.</exception>
        public double SignedDistance(Point2d query)
        {
            if (double.IsNaN(query.X) || double.IsInfinity(query.X) || double.IsNaN(query.Y) || double.IsInfinity(query.Y))
                throw new ArgumentOutOfRangeException(nameof(query), "A finite point in input pixel coordinates is required.");
            bool inIntegerRange = query.X >= int.MinValue && query.X <= int.MaxValue && query.Y >= int.MinValue && query.Y <= int.MaxValue;
            // A nearby integer keeps the fractional residual, including tiny negative offsets around a zero-coordinate boundary.
            Point nearest = inIntegerRange ? new Point((int)Math.Round(query.X), (int)Math.Round(query.Y)) : new Point();
            bool inside = false;
            double minimum = double.PositiveInfinity;
            for (int i = 0; i < ring.Length; i++)
            {
                Point a = ring[i], b = ring[(i + 1) % ring.Length];
                double dx = (double)b.X - a.X, dy = (double)b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
                double x = query.X - a.X, y = query.Y - a.Y;
                double ux = dx / length, uy = dy / length;
                double projection = x * ux + y * uy;
                double perpendicular;
                if (inIntegerRange)
                {
                    double cross = (double)Cross(a, b, nearest) + (dx * (query.Y - nearest.Y) - dy * (query.X - nearest.X));
                    if (cross == 0 && query.X >= Math.Min(a.X, b.X) && query.X <= Math.Max(a.X, b.X) &&
                        query.Y >= Math.Min(a.Y, b.Y) && query.Y <= Math.Max(a.Y, b.Y)) return 0;
                    if ((a.Y > query.Y) != (b.Y > query.Y) && ((cross > 0) == (dy > 0))) inside = !inside;
                    perpendicular = Math.Abs(cross) / length;
                }
                else perpendicular = Math.Abs(y * ux - x * uy);
                double distance = projection <= 0 ? Hypot(x, y) : projection >= length ? Hypot(query.X - b.X, query.Y - b.Y) : perpendicular;
                minimum = Math.Min(minimum, distance);
            }
            if (double.IsInfinity(minimum)) throw new ArgumentOutOfRangeException(nameof(query), "The distance exceeds the finite double range.");
            return inside ? minimum : -minimum;
        }

        private static double Hypot(double x, double y)
        {
            double length = Math.Max(Math.Abs(x), Math.Abs(y));
            if (length == 0) return 0;
            x /= length; y /= length;
            return length * Math.Sqrt(x * x + y * y);
        }
    }
}
