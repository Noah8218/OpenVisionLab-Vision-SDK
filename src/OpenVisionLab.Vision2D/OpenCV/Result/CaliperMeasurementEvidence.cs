using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;

namespace OpenVisionLab.Vision2D.Result
{
    public enum CaliperAcceptance { NotEvaluated, Accepted, Rejected }
    public enum CaliperStationStatus { EdgeFound, InsufficientCoverage, NoEdge, Ambiguous, UnsupportedPeak, FlatPeak }

    /// <summary>Immutable station observation. Invalid footprints never become interpolated observations.</summary>
    public sealed class CaliperStationEvidence
    {
        internal CaliperStationEvidence(int id, Point2d center, Point2d normal, int expected, int valid, int bins,
            CaliperStationStatus status, double? peak = null, double? offset = null, double? contrast = null, Point2d? point = null)
        {
            StationId = id; StationCenter = center; ScanNormal = normal; ExpectedSamples = expected;
            ValidSamples = valid; ValidProfileBins = bins; Status = status; RawPeakPosition = peak;
            SubpixelOffset = offset; Contrast = contrast; EdgePoint = point;
        }
        public int StationId { get; }
        public Point2d StationCenter { get; }
        public Point2d ScanNormal { get; }
        public int ExpectedSamples { get; }
        public int ValidSamples { get; }
        public int ValidProfileBins { get; }
        public CaliperStationStatus Status { get; }
        /// <summary>Peak between scan-profile bins j and j+1, in sample-index units (j+0.5).</summary>
        public double? RawPeakPosition { get; }
        /// <summary>Parabolic offset in sample-index units, bounded to [-0.5,0.5].</summary>
        public double? SubpixelOffset { get; }
        /// <summary>Signed forward minus backward mean intensity at the selected raw peak, before polarity adjustment. A one-bin flank gives the signed adjacent intensity difference.</summary>
        public double? Contrast { get; }
        /// <summary>Scaled median absolute deviation of observed signed flank contrasts when noise adaptation is enabled.</summary>
        public double? ContrastNoiseEstimate { get; internal set; }
        /// <summary>Actual positive contrast threshold for this station, or null when support is insufficient.</summary>
        public double? EffectiveMinimumContrast { get; internal set; }
        public Point2d? EdgePoint { get; }
        /// <summary>Optional scan evidence retained when the calling tool enabled CaptureStationProfiles.</summary>
        public CaliperStationProfile Profile { get; internal set; }
    }

    /// <summary>Input-pixel line: Normal dot point = SignedDistance. Unit normal has positive Y, or positive X when Y is zero.</summary>
    public sealed class CaliperLineGeometry
    {
        internal CaliperLineGeometry(double x, double y, double nx, double ny)
        { CenterX = x; CenterY = y; NormalX = nx; NormalY = ny; SignedDistance = nx * x + ny * y; }
        public double CenterX { get; }
        public double CenterY { get; }
        public double NormalX { get; }
        public double NormalY { get; }
        public double SignedDistance { get; }
    }
    /// <summary>Fitted center and positive radius in input pixels.</summary>
    public sealed class CaliperCircleGeometry
    {
        internal CaliperCircleGeometry(double x, double y, double radius) { CenterX = x; CenterY = y; Radius = radius; }
        public double CenterX { get; }
        public double CenterY { get; }
        public double Radius { get; }
    }

    /// <summary>Managed immutable source-pixel evidence; survives subsequent runs and Tool/result disposal.</summary>
    /// <remarks>MeasurementEstablished is geometric solvability, separate from the explicit Host quality gates. No physical accuracy is implied.</remarks>
    public sealed class CaliperMeasurementEvidence
    {
        internal CaliperMeasurementEvidence(Size size, CaliperShape shape, CaliperStationEvidence[] stations, int[] used, int[] excluded,
            CaliperLineGeometry line, CaliperCircleGeometry circle, double? rms, double? max, double? coverage, double? gap,
            CaliperAcceptance acceptance, string reason, double conditioningEpsilon)
        {
            ConditioningEpsilon = conditioningEpsilon;
            InputImageSize = size; Shape = shape; Stations = new ReadOnlyCollection<CaliperStationEvidence>(stations.ToArray());
            OriginalPointIds = new ReadOnlyCollection<int>(stations.Where(s => s.EdgePoint.HasValue).Select(s => s.StationId).ToArray());
            UsedPointIds = new ReadOnlyCollection<int>(used.ToArray()); ExcludedPointIds = new ReadOnlyCollection<int>(excluded.ToArray());
            Line = line; Circle = circle; RmsResidual = rms; MaxResidual = max; CircleCoverageDegrees = coverage;
            MaximumCircleGapDegrees = gap; Acceptance = acceptance; Reason = reason;
        }
        public Size InputImageSize { get; }
        public CaliperShape Shape { get; }
        public bool MeasurementEstablished => Line != null || Circle != null;
        public CaliperAcceptance Acceptance { get; }
        public string Reason { get; }
        internal double ConditioningEpsilon { get; }
        public IReadOnlyList<CaliperStationEvidence> Stations { get; }
        public IReadOnlyList<int> OriginalPointIds { get; }
        public IReadOnlyList<int> UsedPointIds { get; }
        public IReadOnlyList<int> ExcludedPointIds { get; }
        public CaliperLineGeometry Line { get; }
        public CaliperCircleGeometry Circle { get; }
        public double? RmsResidual { get; }
        public double? MaxResidual { get; }
        public double? CircleCoverageDegrees { get; }
        public double? MaximumCircleGapDegrees { get; }

        // Inclusive range of retained edge observations, in the fitted line's local tangent coordinate.
        internal bool SupportsLineCoordinate(double along)
        {
            double tx = -Line.NormalY, ty = Line.NormalX;
            double minimum = double.PositiveInfinity, maximum = double.NegativeInfinity;
            foreach (int stationId in UsedPointIds)
            {
                Point2d edge = Stations[stationId].EdgePoint.Value;
                double projected = (edge.X - Line.CenterX) * tx + (edge.Y - Line.CenterY) * ty;
                minimum = Math.Min(minimum, projected);
                maximum = Math.Max(maximum, projected);
            }
            double magnitude = Math.Max(1, Math.Max(Math.Max(Math.Abs(Line.CenterX), Math.Abs(Line.CenterY)),
                Math.Max(Math.Abs(minimum), Math.Abs(maximum))));
            double roundoff = 8 * 2.2204460492503131e-16 * magnitude;
            return along >= minimum - roundoff && along <= maximum + roundoff;
        }
    }
}
