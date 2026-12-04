using System;
using System.Collections.Generic;
using System.Threading;
using OpenVisionLab.Vision3D.Geometry;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public sealed class DatumRegionOmission
    {
        internal DatumRegionOmission(int region, double? slopeX, double? slopeY, double? intercept, double? rms, double? change)
        {
            RegionIndex = region; SlopeXChange = slopeX; SlopeYChange = slopeY; OriginHeightChange = intercept;
            ValidationRms = rms; MaximumValidationHeightChange = change;
        }
        public int RegionIndex { get; }
        public double? SlopeXChange { get; }
        public double? SlopeYChange { get; }
        public double? OriginHeightChange { get; }
        public double? ValidationRms { get; }
        public double? MaximumValidationHeightChange { get; }
    }

    public sealed class DatumRegionInfluenceResult
    {
        internal DatumRegionInfluenceResult(bool accepted, double? rms, int valid, int requested, DatumRegionOmission[] omissions)
        {
            Accepted = accepted; ValidationRms = rms; ValidationSamples = valid; RequestedValidationSamples = requested;
            Omissions = Array.AsReadOnly(omissions);
        }
        public bool Accepted { get; }
        public double? ValidationRms { get; }
        public int ValidationSamples { get; }
        public int RequestedValidationSamples { get; }
        public IReadOnlyList<DatumRegionOmission> Omissions { get; }
    }

    /// <summary>Tests the influence of disjoint reference patches on a least-squares height datum.
    /// Changes in intercept refer to the height at the grid origin. Distances use declared input units.
    /// A null diagnostic denotes insufficient geometry or an unrepresentable calculation.</summary>
    public static class DatumRegionInfluence
    {
        public static DatumRegionInfluenceResult Evaluate(HeightMap3D source, IReadOnlyList<HeightMapRoi> referenceRegions,
            HeightMapRoi validationRegion, double maximumValidationRms, double maximumOmissionHeightChange,
            double minimumValidationCoverage, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (referenceRegions == null) throw new ArgumentNullException(nameof(referenceRegions));
            if (referenceRegions.Count < 2) throw new ArgumentException("Supply at least two reference regions.", nameof(referenceRegions));
            if (!validationRegion.IsValidFor(source)) throw new ArgumentOutOfRangeException(nameof(validationRegion));
            if (!Finite(maximumValidationRms) || maximumValidationRms < 0) throw new ArgumentOutOfRangeException(nameof(maximumValidationRms));
            if (!Finite(maximumOmissionHeightChange) || maximumOmissionHeightChange < 0) throw new ArgumentOutOfRangeException(nameof(maximumOmissionHeightChange));
            if (!(minimumValidationCoverage > 0 && minimumValidationCoverage <= 1)) throw new ArgumentOutOfRangeException(nameof(minimumValidationCoverage));

            var patches = new List<HeightFieldPlaneFitSample>[referenceRegions.Count];
            for (int i = 0; i < patches.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var region = referenceRegions[i];
                if (!region.IsValidFor(source) || Overlap(region, validationRegion))
                    throw new ArgumentException("Reference regions must be within the map and independent of validation.", nameof(referenceRegions));
                for (int j = 0; j < i; j++)
                    if (Overlap(region, referenceRegions[j]))
                        throw new ArgumentException("Reference regions must be disjoint.", nameof(referenceRegions));
                patches[i] = Samples(source, region, cancellationToken);
            }
            var validation = Samples(source, validationRegion, cancellationToken);
            int requested = checked(validationRegion.RowCount * validationRegion.ColumnCount);
            var fitTool = new LeastSquaresHeightFieldPlaneFitTool();
            LeastSquaresHeightFieldPlaneFitResult Fit(int omit)
            {
                var selected = new List<HeightFieldPlaneFitSample>();
                for (int i = 0; i < patches.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (i != omit) selected.AddRange(patches[i]);
                }
                if (selected.Count < 3) return null;
                try { return fitTool.Execute(selected, cancellationToken); }
                catch (ArgumentException) { return null; }
                catch (InvalidOperationException) { return null; }
            }

            var full = Fit(-1);
            double? rms = Residual(full, validation, cancellationToken);
            bool accepted = rms.HasValue && rms.Value <= maximumValidationRms &&
                validation.Count / (double)requested >= minimumValidationCoverage;
            var omissions = new DatumRegionOmission[patches.Length];
            for (int i = 0; i < patches.Length; i++)
            {
                var fit = Fit(i);
                double? change = null, sx = null, sy = null, intercept = null;
                if (fit != null && full != null && validation.Count != 0 && patches[i].Count != 0)
                {
                    sx = FiniteValue(fit.SlopeX - full.SlopeX); sy = FiniteValue(fit.SlopeZ - full.SlopeZ);
                    intercept = FiniteValue(fit.Intercept - full.Intercept);
                    double max = 0;
                    foreach (var sample in validation)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        double x = sample.Position.X, y = sample.Position.Z;
                        max = Math.Max(max, Math.Abs(fit.EvaluateY(x, y) - full.EvaluateY(x, y)));
                    }
                    change = FiniteValue(max);
                }
                var omittedRms = Residual(fit, validation, cancellationToken);
                omissions[i] = new DatumRegionOmission(i, sx, sy, intercept, omittedRms, change);
                accepted &= sx.HasValue && sy.HasValue && intercept.HasValue && change.HasValue &&
                    change.Value <= maximumOmissionHeightChange && omittedRms.HasValue && omittedRms.Value <= maximumValidationRms;
            }
            return new DatumRegionInfluenceResult(accepted, rms, validation.Count, requested, omissions);
        }

        private static List<HeightFieldPlaneFitSample> Samples(HeightMap3D map, HeightMapRoi roi, CancellationToken token)
        {
            var points = new List<HeightFieldPlaneFitSample>();
            for (int row = roi.Row; row < roi.Row + roi.RowCount; row++)
            for (int col = roi.Column; col < roi.Column + roi.ColumnCount; col++)
            {
                token.ThrowIfCancellationRequested();
                double h = map.GetHeight(row, col);
                if (!double.IsNaN(h)) points.Add(new HeightFieldPlaneFitSample(new ThreeDPoint(col * map.ColumnPitch, h, row * map.RowPitch), h));
            }
            return points;
        }

        private static bool Overlap(HeightMapRoi a, HeightMapRoi b) =>
            a.Row < b.Row + b.RowCount && b.Row < a.Row + a.RowCount && a.Column < b.Column + b.ColumnCount && b.Column < a.Column + a.ColumnCount;

        private static double? Residual(LeastSquaresHeightFieldPlaneFitResult fit, List<HeightFieldPlaneFitSample> points, CancellationToken token)
        {
            if (fit == null || points.Count == 0) return null;
            double scale = 0, sum = 0;
            foreach (var point in points)
            {
                token.ThrowIfCancellationRequested();
                double x = Math.Abs(point.RawHeight - fit.EvaluateY(point.Position.X, point.Position.Z));
                if (!Finite(x)) return null;
                if (x == 0) continue;
                if (x > scale) { sum *= (scale / x) * (scale / x); scale = x; }
                sum += (x / scale) * (x / scale);
            }
            return FiniteValue(scale * Math.Sqrt(sum / points.Count));
        }

        private static bool Finite(double x) => !double.IsInfinity(x) && !double.IsNaN(x);
        private static double? FiniteValue(double x) => Finite(x) ? x : (double?)null;
    }
}
