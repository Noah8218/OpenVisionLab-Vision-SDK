using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    [Flags]
    public enum MeshDeviationSignIssue
    {
        None = 0, OpenOrInconsistentlyWoundMesh = 1, UnconfirmedOutwardNormal = 2, TiedFaces = 4, EdgeOrVertex = 8
    }

    public sealed class MeshDeviationRegion
    {
        internal MeshDeviationRegion(ConnectedRegion cells, double area, double peak, double? minimum, double? maximum,
            MeshDeviationSignIssue issue, SortedSet<long> ids)
        {
            Cells = cells; ProjectedArea = area; MaximumAbsoluteDeviation = peak; MinimumSignedDeviation = minimum;
            MaximumSignedDeviation = maximum; SignIssues = issue; var faces = new long[ids.Count]; ids.CopyTo(faces);
            SourceFaceIds = Array.AsReadOnly(faces);
        }
        public ConnectedRegion Cells { get; }
        public double ProjectedArea { get; }
        public double MaximumAbsoluteDeviation { get; }
        public double? MinimumSignedDeviation { get; }
        public double? MaximumSignedDeviation { get; }
        public MeshDeviationSignIssue SignIssues { get; }
        public IReadOnlyList<long> SourceFaceIds { get; }
    }

    /// <summary>Groups above-threshold *absolute* deviations on a four-connected organized sample grid.
    /// Each occupied cell contributes the caller's projected footprint, not the area of a CAD face.
    /// Null grid points are unobserved. Signs require consistent closed topology and an independently
    /// declared outward normal at the closest face. No inside/outside inference is made at edges or ties.
    /// Coordinates use binary64 throughout, within the magnitude range accepted by TriangleMeshDistanceTool.</summary>
    public static class MeshDeviationRegions
    {
        public static IReadOnlyList<MeshDeviationRegion> Evaluate(IReadOnlyList<MeshTriangle> mesh,
            IReadOnlyDictionary<long, ThreeDPoint> outwardNormals, int rows, int columns, IReadOnlyList<ThreeDPoint> rowMajorPoints,
            double cellFootprintArea, double absoluteTolerance, double tieTolerance = 0, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (rowMajorPoints == null) throw new ArgumentNullException(nameof(rowMajorPoints));
            if (rows <= 0) throw new ArgumentOutOfRangeException(nameof(rows));
            if (columns <= 0) throw new ArgumentOutOfRangeException(nameof(columns));
            if ((long)rows * columns != rowMajorPoints.Count) throw new ArgumentException("Grid shape does not match point count.", nameof(rowMajorPoints));
            if (!(cellFootprintArea > 0) || double.IsInfinity(cellFootprintArea)) throw new ArgumentOutOfRangeException(nameof(cellFootprintArea));
            if (!(absoluteTolerance >= 0) || double.IsInfinity(absoluteTolerance)) throw new ArgumentOutOfRangeException(nameof(absoluteTolerance));
            if (!(tieTolerance >= 0) || double.IsInfinity(tieTolerance)) throw new ArgumentOutOfRangeException(nameof(tieTolerance));

            var index = new TriangleMeshBvhIndex(mesh);
            bool oriented = HasClosedOrientedEdges(mesh, cancellationToken);
            var foreground = new bool[rowMajorPoints.Count];
            var evidence = new Dictionary<int, Observation>();
            for (int i = 0; i < rowMajorPoints.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ThreeDPoint point = rowMajorPoints[i];
                if (point == null) continue;
                if (!point.IsFinite || Math.Abs(point.X) > float.MaxValue || Math.Abs(point.Y) > float.MaxValue || Math.Abs(point.Z) > float.MaxValue)
                    throw new ArgumentException("Invalid query coordinate.", nameof(rowMajorPoints));
                var position = new Vector3(point.X, point.Y, point.Z);
                var closest = index.FindNearest(position);
                double distance = Math.Sqrt(closest.DistanceSquared);
                if (distance <= absoluteTolerance) continue;
                foreground[i] = true;

                var faces = new List<long> { closest.SourceTriangleIndex };
                double bound = distance + tieTolerance;
                // Bound squared from the original query prevents sqrt roundoff from excluding an exact tie.
                double boundSquared = Math.Max(closest.DistanceSquared, bound * bound);
                index.VisitBoundsCandidates(position, boundSquared, entry =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Source.SourceTriangleIndex == closest.SourceTriangleIndex) return;
                    var location = TriangleClosestPointKernel.Find(position, entry.A, entry.B, entry.C);
                    double squared = Vector3.DistanceSquared(position, location.Point);
                    if (squared == closest.DistanceSquared || (tieTolerance > 0 && Math.Sqrt(squared) - distance <= tieTolerance))
                        faces.Add(entry.Source.SourceTriangleIndex);
                });
                MeshDeviationSignIssue issue = oriented ? MeshDeviationSignIssue.None : MeshDeviationSignIssue.OpenOrInconsistentlyWoundMesh;
                if (faces.Count > 1) issue |= MeshDeviationSignIssue.TiedFaces;
                if (!NormalConfirmed(closest, outwardNormals)) issue |= MeshDeviationSignIssue.UnconfirmedOutwardNormal;
                var sign = TriangleMeshSignResolver.ResolveDirect(position, closest.Triangle, closest.Closest, distance);
                if (!sign.SignResolved) issue |= MeshDeviationSignIssue.EdgeOrVertex;
                evidence.Add(i, new Observation { Distance = distance, Signed = sign.SignedDistance, Issue = issue, Faces = faces });
            }

            var components = new ConnectedRegionTool().Execute(new HeightGridMask(rows, columns, foreground), cancellationToken: cancellationToken);
            if (!components.Success) throw new InvalidOperationException(components.Message);
            var results = new List<MeshDeviationRegion>();
            foreach (var region in components.Regions)
            {
                double peak = 0, minimum = double.PositiveInfinity, maximum = double.NegativeInfinity;
                var ids = new SortedSet<long>();
                var issues = MeshDeviationSignIssue.None;
                foreach (var cell in region.Cells)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var obs = evidence[cell.Row * columns + cell.Column];
                    peak = Math.Max(peak, obs.Distance); issues |= obs.Issue;
                    ids.UnionWith(obs.Faces);
                    if (obs.Issue == MeshDeviationSignIssue.None)
                    {
                        minimum = Math.Min(minimum, obs.Signed.Value); maximum = Math.Max(maximum, obs.Signed.Value);
                    }
                }
                double area = region.CellCount * cellFootprintArea;
                if (double.IsInfinity(area)) throw new OverflowException("The projected area cannot be represented.");
                bool signed = issues == MeshDeviationSignIssue.None;
                results.Add(new MeshDeviationRegion(region, area, peak, signed ? minimum : (double?)null, signed ? maximum : (double?)null, issues, ids));
            }
            return results.AsReadOnly();
        }

        private sealed class Observation
        {
            internal double Distance;
            internal double? Signed;
            internal MeshDeviationSignIssue Issue;
            internal List<long> Faces;
        }

        private static bool NormalConfirmed(TriangleMeshBvhIndex.SearchResult closest, IReadOnlyDictionary<long, ThreeDPoint> normals)
        {
            if (normals == null || !normals.TryGetValue(closest.SourceTriangleIndex, out var normal) || normal == null || !normal.IsFinite) return false;
            double scale = Math.Max(Math.Abs(normal.X), Math.Max(Math.Abs(normal.Y), Math.Abs(normal.Z)));
            if (scale == 0) return false;
            var n = closest.Triangle.Normal;
            return n.X * (normal.X / scale) + n.Y * (normal.Y / scale) + n.Z * (normal.Z / scale) > 0;
        }

        private static bool HasClosedOrientedEdges(IReadOnlyList<MeshTriangle> mesh, CancellationToken token)
        {
            var vertices = new Dictionary<(double, double, double), int>();
            var edges = new Dictionary<(int, int), (int Count, int Balance)>();
            var ids = new HashSet<long>();
            int Vertex(ThreeDPoint point)
            {
                var key = (point.X, point.Y, point.Z);
                if (!vertices.TryGetValue(key, out int id)) { id = vertices.Count; vertices.Add(key, id); }
                return id;
            }
            void Edge(int a, int b)
            {
                var key = a < b ? (a, b) : (b, a);
                edges.TryGetValue(key, out var count);
                edges[key] = (count.Count + 1, count.Balance + (a < b ? 1 : -1));
            }
            foreach (var t in mesh)
            {
                token.ThrowIfCancellationRequested();
                if (!ids.Add(t.SourceTriangleIndex)) throw new ArgumentException("Source face IDs must be unique.", nameof(mesh));
                int a = Vertex(t.A), b = Vertex(t.B), c = Vertex(t.C);
                Edge(a, b); Edge(b, c); Edge(c, a);
            }
            foreach (var edge in edges.Values)
            {
                token.ThrowIfCancellationRequested();
                if (edge.Count != 2 || edge.Balance != 0) return false;
            }
            return true;
        }
    }
}
