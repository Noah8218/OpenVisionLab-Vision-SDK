using System;
using System.Collections.Generic;
using System.Threading;
using OpenVisionLab.Vision3D.Geometry;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public enum HeightMapProfileSampleStatus { InvalidInput, Measured, MissingHeight, OutsideGrid, Unrepresentable }
    public enum HeightMapLineProfileStatus { Measured, PartialCoverage, InsufficientCoverage, OutsideGrid, InvalidInput, Unrepresentable }
    public enum HeightMapCrossingDirection { Rising, Falling }

    /// <summary>A bilinear observation in source coordinates. Missing and rejected observations have NaN height.</summary>
    public readonly struct HeightMapProfileSample
    {
        internal HeightMapProfileSample(HeightMap3D source, double x, double y, double distance, double height, HeightMapProfileSampleStatus status)
        {
            X = x; Y = y; Distance = distance; Height = height; Status = status;
            PlanarUnit = source?.PlanarUnit; HeightUnit = source?.HeightUnit; FrameId = source?.FrameId; SourceId = source?.SourceId;
        }

        public double X { get; }
        public double Y { get; }
        /// <summary>Distance from the directed profile start in PlanarUnit. A standalone observation has distance zero.</summary>
        public double Distance { get; }
        public double Height { get; }
        public HeightMapProfileSampleStatus Status { get; }
        public string PlanarUnit { get; }
        public string HeightUnit { get; }
        public string FrameId { get; }
        public string SourceId { get; }
    }

    public readonly struct HeightMapLevelCrossing
    {
        internal HeightMapLevelCrossing(double x, double y, double distance, double plateauEndDistance, HeightMapCrossingDirection direction)
        {
            X = x; Y = y; Distance = distance; PlateauEndDistance = plateauEndDistance; Direction = direction;
        }

        public double X { get; }
        public double Y { get; }
        public double Distance { get; }
        /// <summary>End of a level-equal run between strictly opposite sides. Equal to Distance for a single point.</summary>
        public double PlateauEndDistance { get; }
        public HeightMapCrossingDirection Direction { get; }
    }

    public sealed class HeightMapLineProfileResult
    {
        internal HeightMapLineProfileResult(HeightMap3D source, double level, HeightMapLineProfileStatus status,
            HeightMapProfileSample[] samples, bool[] supported, int validSamples, int validSegments,
            double totalLength, double coveredLength, List<HeightMapLevelCrossing> crossings, double? above, double? integral)
        {
            Level = level; Status = status; Samples = Array.AsReadOnly(samples); SupportedSegments = Array.AsReadOnly(supported);
            ValidSampleCount = validSamples; ValidSegmentCount = validSegments; TotalLength = totalLength; CoveredLength = coveredLength;
            Crossings = crossings.AsReadOnly(); LengthAboveLevel = above; PositiveExcessIntegral = integral;
            PlanarUnit = source?.PlanarUnit; HeightUnit = source?.HeightUnit; FrameId = source?.FrameId; SourceId = source?.SourceId;
        }

        public HeightMapLineProfileStatus Status { get; }
        public bool Success => Status == HeightMapLineProfileStatus.Measured || Status == HeightMapLineProfileStatus.PartialCoverage;
        public double Level { get; }
        public IReadOnlyList<HeightMapProfileSample> Samples { get; }
        /// <summary>Entry i describes support over the entire path between samples i and i+1, including intervening grid cells.</summary>
        public IReadOnlyList<bool> SupportedSegments { get; }
        public int ValidSampleCount { get; }
        public int ValidSegmentCount { get; }
        public double TotalLength { get; }
        public double CoveredLength { get; }
        public double CoverageRatio => TotalLength > 0D ? CoveredLength / TotalLength : double.NaN;
        public IReadOnlyList<HeightMapLevelCrossing> Crossings { get; }
        /// <summary>Strictly above-level distance on the supported piecewise-linear profile. Null when no measurement is established.</summary>
        public double? LengthAboveLevel { get; }
        /// <summary>Integral of max(height-level,0) with respect to planar path distance, in PlanarUnit times HeightUnit.</summary>
        public double? PositiveExcessIntegral { get; }
        public string PlanarUnit { get; }
        public string HeightUnit { get; }
        public string IntegralUnit => PlanarUnit == null ? null : PlanarUnit + "*" + HeightUnit;
        public string FrameId { get; }
        public string SourceId { get; }
    }

    /// <summary>Explicit scalar sampling and analysis of a directed physical XY segment. Coordinates and height use their separate declared units.</summary>
    public sealed class HeightMapLineProfileTool
    {
        /// <summary>Upper bound on requested observations and therefore on returned intervals and crossing events.</summary>
        public const int MaximumSampleCount = 65536;

        public HeightMapProfileSample Sample(HeightMap3D source, double x, double y, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source == null || !Finite(x) || !Finite(y))
                return new HeightMapProfileSample(source, x, y, 0, double.NaN, HeightMapProfileSampleStatus.InvalidInput);
            return Observe(source, new Axis(source.OriginX, source.ColumnPitch, source.Columns), new Axis(source.OriginY, source.RowPitch, source.Rows),
                x, y, 0, out _, out _);
        }

        /// <summary>
        /// Samples both endpoints and uniformly spaced stations. Coordinates outside the node extent are rejected.
        /// Crossings require strictly opposite sides in one supported run. Across equal-level stations, one event
        /// is reported at the first equal station in travel order, with the last equal station's distance recorded.
        /// A touch, an unbracketed endpoint or an all-equal plateau alone produces no directed crossing.
        /// The length and integral use linear segments between sampled heights, without bridging missing grid support.
        /// Partial metrics require explicit opt-in and at least one supported interval.
        /// </summary>
        public HeightMapLineProfileResult Execute(HeightMap3D source, double startX, double startY, double endX, double endY,
            int sampleCount, double level, bool allowPartialCoverage = false, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source == null || !Finite(startX) || !Finite(startY) || !Finite(endX) || !Finite(endY) || !Finite(level) ||
                sampleCount < 2 || sampleCount > MaximumSampleCount || (startX == endX && startY == endY))
                return Empty(source, level, HeightMapLineProfileStatus.InvalidInput);

            Axis xAxis = new Axis(source.OriginX, source.ColumnPitch, source.Columns);
            Axis yAxis = new Axis(source.OriginY, source.RowPitch, source.Rows);
            if (!xAxis.Contains(startX) || !xAxis.Contains(endX) || !yAxis.Contains(startY) || !yAxis.Contains(endY))
                return Empty(source, level, HeightMapLineProfileStatus.OutsideGrid);

            double dx = Math.Abs(endX - startX), dy = Math.Abs(endY - startY);
            double longest = Math.Max(dx, dy);
            double ratio = Math.Min(dx, dy) / longest;
            double totalLength = longest * Math.Sqrt(1D + ratio * ratio);
            if (!Finite(totalLength) || totalLength <= 0D)
                return Empty(source, level, HeightMapLineProfileStatus.Unrepresentable);

            var samples = new HeightMapProfileSample[sampleCount];
            var supported = new bool[sampleCount - 1];
            int validSamples = 0, validSegments = 0;
            double coveredLength = 0;
            Location oldCol = default(Location), oldRow = default(Location);
            for (int i = 0; i < sampleCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int intervals = sampleCount - 1;
                double x = StationCoordinate(startX, endX, i, intervals);
                double y = StationCoordinate(startY, endY, i, intervals);
                double distance = StationCoordinate(0, totalLength, i, intervals);
                HeightMapProfileSample station = Observe(source, xAxis, yAxis, x, y, distance, out Location col, out Location row);
                if (station.Status == HeightMapProfileSampleStatus.Unrepresentable || station.Status == HeightMapProfileSampleStatus.OutsideGrid)
                    return Empty(source, level, HeightMapLineProfileStatus.Unrepresentable);
                samples[i] = station;
                if (station.Status == HeightMapProfileSampleStatus.Measured) validSamples++;
                if (i > 0)
                {
                    HeightMapProfileSample previous = samples[i - 1];
                    if (distance <= previous.Distance || (x == previous.X && y == previous.Y))
                        return Empty(source, level, HeightMapLineProfileStatus.Unrepresentable);
                    if (station.Status == HeightMapProfileSampleStatus.Measured && previous.Status == HeightMapProfileSampleStatus.Measured)
                    {
                        HeightMapProfileSampleStatus support = PathSupport(source, xAxis, yAxis, previous, station, oldCol, oldRow, col, row, cancellationToken);
                        if (support == HeightMapProfileSampleStatus.Unrepresentable)
                            return Empty(source, level, HeightMapLineProfileStatus.Unrepresentable);
                        if (support == HeightMapProfileSampleStatus.Measured)
                        {
                            supported[i - 1] = true;
                            validSegments++;
                            coveredLength += distance - previous.Distance;
                        }
                    }
                }
                oldCol = col; oldRow = row;
            }

            bool full = validSegments == supported.Length;
            coveredLength = full ? totalLength : Math.Min(totalLength, coveredLength);
            var crossings = new List<HeightMapLevelCrossing>();
            if (validSegments == 0 || (!full && !allowPartialCoverage))
                return new HeightMapLineProfileResult(source, level, HeightMapLineProfileStatus.InsufficientCoverage,
                    samples, supported, validSamples, validSegments, totalLength, coveredLength, crossings, null, null);

            double above = 0, integral = 0;
            int lastStrict = -1;
            for (int i = 0; i < samples.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (i == 0 || !supported[i - 1]) lastStrict = -1;
                else if (!Accumulate(samples[i - 1], samples[i], level, ref above, ref integral))
                    return Empty(source, level, HeightMapLineProfileStatus.Unrepresentable);

                if (samples[i].Status != HeightMapProfileSampleStatus.Measured || samples[i].Height == level) continue;
                if (lastStrict >= 0 && (samples[lastStrict].Height < level) != (samples[i].Height < level))
                {
                    HeightMapCrossingDirection direction = samples[i].Height > level ? HeightMapCrossingDirection.Rising : HeightMapCrossingDirection.Falling;
                    if (i > lastStrict + 1)
                    {
                        HeightMapProfileSample firstEqual = samples[lastStrict + 1];
                        crossings.Add(new HeightMapLevelCrossing(firstEqual.X, firstEqual.Y, firstEqual.Distance, samples[i - 1].Distance, direction));
                    }
                    else
                    {
                        HeightMapProfileSample a = samples[lastStrict], b = samples[i];
                        double fraction = Fraction(a.Height, b.Height, level);
                        double distance = Mix(a.Distance, b.Distance, fraction);
                        if (distance <= a.Distance || distance >= b.Distance)
                            return Empty(source, level, HeightMapLineProfileStatus.Unrepresentable);
                        crossings.Add(new HeightMapLevelCrossing(Mix(a.X, b.X, fraction), Mix(a.Y, b.Y, fraction), distance, distance, direction));
                    }
                }
                lastStrict = i;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new HeightMapLineProfileResult(source, level, full ? HeightMapLineProfileStatus.Measured : HeightMapLineProfileStatus.PartialCoverage,
                samples, supported, validSamples, validSegments, totalLength, coveredLength, crossings, Math.Min(above, coveredLength), integral);
        }

        private static HeightMapProfileSample Observe(HeightMap3D source, Axis xAxis, Axis yAxis, double x, double y, double distance,
            out Location col, out Location row)
        {
            col = xAxis.Locate(x);
            row = yAxis.Locate(y);
            HeightMapProfileSampleStatus status;
            double height = double.NaN;
            if (!xAxis.Contains(x) || !yAxis.Contains(y)) status = HeightMapProfileSampleStatus.OutsideGrid;
            else if (col.Index < 0 || row.Index < 0) status = HeightMapProfileSampleStatus.Unrepresentable;
            else
            {
                double lower = InterpolateRow(source, row.Index, col);
                height = row.Exact ? lower : Mix(lower, InterpolateRow(source, row.Index + 1, col), row.Fraction);
                status = double.IsNaN(height) ? HeightMapProfileSampleStatus.MissingHeight :
                    Finite(height) ? HeightMapProfileSampleStatus.Measured : HeightMapProfileSampleStatus.Unrepresentable;
            }
            return new HeightMapProfileSample(source, x, y, distance, height, status);
        }

        private static double InterpolateRow(HeightMap3D source, int row, Location col)
        {
            double left = source.GetHeight(row, col.Index);
            return col.Exact ? left : Mix(left, source.GetHeight(row, col.Index + 1), col.Fraction);
        }

        private static HeightMapProfileSampleStatus PathSupport(HeightMap3D source, Axis xAxis, Axis yAxis,
            HeightMapProfileSample a, HeightMapProfileSample b, Location c0, Location r0, Location c1, Location r1, CancellationToken token)
        {
            int sx = b.X.CompareTo(a.X), sy = b.Y.CompareTo(a.Y);
            int col = c0.Index - (sx < 0 && c0.Exact ? 1 : 0), row = r0.Index - (sy < 0 && r0.Exact ? 1 : 0);
            int lastCol = c1.Index - (sx > 0 && c1.Exact ? 1 : 0), lastRow = r1.Index - (sy > 0 && r1.Exact ? 1 : 0);
            bool useNextX = sx != 0 || !c0.Exact, useNextY = sy != 0 || !r0.Exact;
            // Walk crossed grid cells. A path exactly on a grid line needs only the nodes on that line.
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int right = useNextX ? col + 1 : col, top = useNextY ? row + 1 : row;
                if ((useNextX && xAxis.At(col) >= xAxis.At(right)) || (useNextY && yAxis.At(row) >= yAxis.At(top)))
                    return HeightMapProfileSampleStatus.Unrepresentable;
                if (double.IsNaN(source.GetHeight(row, col)) || (useNextX && double.IsNaN(source.GetHeight(row, right))) ||
                    (useNextY && double.IsNaN(source.GetHeight(top, col))) || (useNextX && useNextY && double.IsNaN(source.GetHeight(top, right))))
                    return HeightMapProfileSampleStatus.MissingHeight;
                if (col == lastCol && row == lastRow) return HeightMapProfileSampleStatus.Measured;
                double nextX = col == lastCol ? double.PositiveInfinity : Fraction(a.X, b.X, xAxis.At(sx > 0 ? col + 1 : col));
                double nextY = row == lastRow ? double.PositiveInfinity : Fraction(a.Y, b.Y, yAxis.At(sy > 0 ? row + 1 : row));
                if (nextX <= nextY) col += sx;
                if (nextY <= nextX) row += sy;
            }
        }

        private static bool Accumulate(HeightMapProfileSample a, HeightMapProfileSample b, double level, ref double above, ref double integral)
        {
            if (a.Height <= level && b.Height <= level) return true;
            double ds = b.Distance - a.Distance;
            double high = Math.Max(a.Height, b.Height), low = Math.Min(a.Height, b.Height);
            double peak = high - level;
            if (!Finite(peak)) return false;
            double length = ds, meanExcess;
            if (low >= level) meanExcess = Mix(low - level, peak, 0.5D);
            else
            {
                length = ds * Fraction(high, low, level);
                meanExcess = 0.5D * peak;
            }
            double area = length * meanExcess;
            if (length <= 0D || area <= 0D || !Finite(area)) return false;
            above += length;
            integral += area;
            return Finite(above) && Finite(integral);
        }

        private readonly struct Location
        {
            internal Location(int index, double fraction) { Index = index; Fraction = fraction; }
            internal int Index { get; }
            internal double Fraction { get; }
            internal bool Exact => Fraction == 0D;
        }

        private readonly struct Axis
        {
            private readonly double origin, pitch;
            private readonly int count;
            internal Axis(double origin, double pitch, int count) { this.origin = origin; this.pitch = pitch; this.count = count; }
            internal double At(int index) => origin + index * pitch;
            internal bool Contains(double value) => value >= origin && value <= At(count - 1);
            internal Location Locate(double value)
            {
                if (!Contains(value)) return new Location(-1, 0);
                int lo = 0, hi = count - 1;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (At(mid) < value) lo = mid + 1;
                    else hi = mid;
                }
                double right = At(lo);
                if (right == value)
                    return lo + 1 < count && At(lo + 1) == value ? new Location(-1, 0) : new Location(lo, 0);
                double t = Fraction(At(lo - 1), right, value);
                return t > 0D && t < 1D ? new Location(lo - 1, t) : new Location(-1, 0);
            }
        }

        private static double Fraction(double from, double to, double value)
        {
            double span = to - from;
            return Finite(span) ? (value - from) / span : (0.5D * value - 0.5D * from) / (0.5D * to - 0.5D * from);
        }

        // Use the integer distance from the nearer endpoint, rather than subtracting a rounded
        // fraction from 1. On a reversed grid-aligned profile this preserves representable knots.
        private static double StationCoordinate(double start, double end, int index, int intervals)
        {
            if (index == 0) return start;
            if (index == intervals) return end;
            double span = end - start;
            if (!Finite(span))
                return start * ((intervals - index) / (double)intervals) + end * (index / (double)intervals);

            int steps = Math.Min(index, intervals - index);
            double scaled = span * steps;
            double offset = Finite(scaled) ? scaled / intervals : span * (steps / (double)intervals);
            return index <= intervals - index ? start + offset : end - offset;
        }

        private static double Mix(double a, double b, double t)
        {
            if (t == 0D) return a;
            if (t == 1D) return b;
            if ((a < 0D && b >= 0D) || (a >= 0D && b < 0D)) return (1D - t) * a + t * b;
            return t <= 0.5D ? a + (b - a) * t : b + (a - b) * (1D - t);
        }

        private static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);

        private static HeightMapLineProfileResult Empty(HeightMap3D source, double level, HeightMapLineProfileStatus status)
        {
            return new HeightMapLineProfileResult(source, level, status, Array.Empty<HeightMapProfileSample>(), Array.Empty<bool>(),
                0, 0, double.NaN, 0D, new List<HeightMapLevelCrossing>(), null, null);
        }
    }
}
