using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public enum CalibrationAxis { X, Y, Z }

    /// <summary>An external reference-length observation at a predeclared field position.
    /// Uncertainty is the caller's combined expanded uncertainty for the comparison.</summary>
    public sealed class FieldCalibrationCheck
    {
        public FieldCalibrationCheck(string checkId, string position, CalibrationAxis axis, string unit,
            string standardId, double reference, double? measured, double uncertainty)
        {
            CheckId = checkId; Position = position; Axis = axis; Unit = unit; StandardId = standardId;
            Reference = reference; Measured = measured; Uncertainty = uncertainty;
        }
        public string CheckId { get; }
        public string Position { get; }
        public CalibrationAxis Axis { get; }
        public string Unit { get; }
        public string StandardId { get; }
        public double Reference { get; }
        public double? Measured { get; }
        public double Uncertainty { get; }
    }

    public sealed class FieldAxisValidation
    {
        internal FieldAxisValidation(int count, int measured, double? error, double? bound, double limit)
        {
            Attempts = count; Measured = measured; MaximumAbsoluteError = error; MaximumErrorWithUncertainty = bound;
            WithinLimit = count > 0 && count == measured && bound.HasValue && bound.Value <= limit;
        }
        public int Attempts { get; }
        public int Measured { get; }
        public double? MaximumAbsoluteError { get; }
        public double? MaximumErrorWithUncertainty { get; }
        public bool WithinLimit { get; }
    }

    public sealed class FieldPositionValidation
    {
        internal FieldPositionValidation(string position, FieldAxisValidation[] axes)
        {
            Position = position; X = axes[0]; Y = axes[1]; Z = axes[2];
        }
        public string Position { get; }
        public FieldAxisValidation X { get; }
        public FieldAxisValidation Y { get; }
        public FieldAxisValidation Z { get; }
        public bool WithinAllLimits => X.WithinLimit && Y.WithinLimit && Z.WithinLimit;
    }

    /// <summary>Reports observed absolute error and the conservative bound abs(measured-reference) + uncertainty
    /// at each requested position. Independent standard IDs are required. An unobserved position or axis
    /// remains unsupported; this evaluator does not establish a continuous valid field between checks.</summary>
    public static class FieldCalibrationValidation
    {
        public static IReadOnlyList<FieldPositionValidation> Evaluate(IReadOnlyList<string> plannedPositions,
            IReadOnlyList<string> calibrationStandardIds, IReadOnlyList<FieldCalibrationCheck> validation,
            string planarUnit, string heightUnit, double maximumPlanarError, double maximumHeightError,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (plannedPositions == null) throw new ArgumentNullException(nameof(plannedPositions));
            if (calibrationStandardIds == null) throw new ArgumentNullException(nameof(calibrationStandardIds));
            if (validation == null) throw new ArgumentNullException(nameof(validation));
            if (plannedPositions.Count == 0) throw new ArgumentException("Declare field positions.", nameof(plannedPositions));
            if (calibrationStandardIds.Count == 0) throw new ArgumentException("Identify the standards used to fit calibration.", nameof(calibrationStandardIds));
            if (string.IsNullOrWhiteSpace(planarUnit)) throw new ArgumentException("A planar unit is required.", nameof(planarUnit));
            if (string.IsNullOrWhiteSpace(heightUnit)) throw new ArgumentException("A height unit is required.", nameof(heightUnit));
            if (!(maximumPlanarError >= 0) || double.IsInfinity(maximumPlanarError)) throw new ArgumentOutOfRangeException(nameof(maximumPlanarError));
            if (!(maximumHeightError >= 0) || double.IsInfinity(maximumHeightError)) throw new ArgumentOutOfRangeException(nameof(maximumHeightError));
            var fitIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in calibrationStandardIds)
                if (string.IsNullOrWhiteSpace(id) || !fitIds.Add(id)) throw new ArgumentException("Invalid calibration standard identity.", nameof(calibrationStandardIds));
            var fields = new Dictionary<string, AxisEvidence[]>(StringComparer.Ordinal);
            foreach (string position in plannedPositions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(position) || fields.ContainsKey(position)) throw new ArgumentException("Field positions must be identified and distinct.", nameof(plannedPositions));
                fields.Add(position, new[] { new AxisEvidence(), new AxisEvidence(), new AxisEvidence() });
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var check in validation)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (check == null || string.IsNullOrWhiteSpace(check.CheckId) || !seen.Add(check.CheckId) ||
                    string.IsNullOrWhiteSpace(check.StandardId) || fitIds.Contains(check.StandardId) || check.Position == null ||
                    !fields.TryGetValue(check.Position, out var axes) || check.Axis < CalibrationAxis.X || check.Axis > CalibrationAxis.Z ||
                    check.Unit != (check.Axis == CalibrationAxis.Z ? heightUnit : planarUnit) ||
                    !Finite(check.Reference) || !Finite(check.Uncertainty) || check.Uncertainty < 0)
                    throw new ArgumentException("Invalid held-out reference identity, axis, units or uncertainty.", nameof(validation));
                var a = axes[(int)check.Axis];
                a.Total++;
                if (!check.Measured.HasValue) continue;
                if (!Finite(check.Measured.Value)) throw new ArgumentException("Use null for a missing measurement.", nameof(validation));
                double error = Math.Abs(check.Measured.Value - check.Reference);
                double bounded = error + check.Uncertainty;
                if (!Finite(bounded)) throw new OverflowException("Validation error exceeds numeric range.");
                a.Measured++; a.Error = Math.Max(a.Error, error); a.Bound = Math.Max(a.Bound, bounded);
            }
            var result = new List<FieldPositionValidation>(plannedPositions.Count);
            foreach (string position in plannedPositions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var checks = new FieldAxisValidation[3];
                for (int i=0; i<3; i++)
                {
                    var a=fields[position][i];
                    checks[i] = new FieldAxisValidation(a.Total, a.Measured, a.Measured>0 ? a.Error : (double?)null,
                        a.Measured>0 ? a.Bound : (double?)null, i==2 ? maximumHeightError : maximumPlanarError);
                }
                result.Add(new FieldPositionValidation(position, checks));
            }
            return result.AsReadOnly();
        }

        private sealed class AxisEvidence { internal int Total; internal int Measured; internal double Error; internal double Bound; }
        private static bool Finite(double x) => !double.IsInfinity(x) && !double.IsNaN(x);
    }
}
