using System;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    public enum CaliperSectionWidthStatus
    {
        Measured,
        InvalidSection,
        ImageSizeMismatch,
        MissingLine,
        QualityNotEvaluated,
        QualityRejected,
        NonParallelEdges,
        SectionParallelToEdge,
        OutsideEdgeSupport,
        ReversedOrCoincidentEdges,
        NonFiniteIntersection,
        InsufficientLocalSupport
    }

    /// <summary>Width in input-image pixels between two quality-accepted line fits along a directed section.</summary>
    public sealed class CaliperSectionWidth
    {
        private CaliperSectionWidth(CaliperSectionWidthStatus status, int? rejectedEdge = null, double? widthPx = null,
            Point2d? firstIntersection = null, Point2d? secondIntersection = null,
            double? firstSupportDistancePx = null, double? secondSupportDistancePx = null)
        {
            Status = status;
            RejectedEdge = rejectedEdge;
            WidthPx = widthPx;
            FirstIntersection = firstIntersection;
            SecondIntersection = secondIntersection;
            FirstSupportDistancePx = firstSupportDistancePx;
            SecondSupportDistancePx = secondSupportDistancePx;
        }

        public CaliperSectionWidthStatus Status { get; }
        public bool IsMeasured => Status == CaliperSectionWidthStatus.Measured;
        /// <summary>One for the first edge, two for the second, or null for a section or pair condition.</summary>
        public int? RejectedEdge { get; }
        public double? WidthPx { get; }
        public Point2d? FirstIntersection { get; }
        public Point2d? SecondIntersection { get; }
        /// <summary>Euclidean distance to the nearest retained edge point when local support was evaluated.</summary>
        public double? FirstSupportDistancePx { get; }
        /// <summary>Euclidean distance to the nearest retained edge point on the second edge.</summary>
        public double? SecondSupportDistancePx { get; }

        /// <summary>Also requires an actually observed, retained edge point within the specified distance of each intersection.</summary>
        /// <remarks>The inclusive limit is in input-image pixels. A local-support rejection retains both diagnostic
        /// distances, but neither intersection nor the width is published as a measurement.</remarks>
        public static CaliperSectionWidth Measure(CaliperMeasurementEvidence first, CaliperMeasurementEvidence second,
            Point2d sectionCenter, Point2d sectionDirection, double maximumParallelAngleDegrees, double maximumSupportDistancePx)
        {
            if (!Finite(maximumSupportDistancePx) || maximumSupportDistancePx < 0)
                return new CaliperSectionWidth(CaliperSectionWidthStatus.InvalidSection);

            var result = Measure(first, second, sectionCenter, sectionDirection, maximumParallelAngleDegrees);
            if (!result.IsMeasured) return result;
            double a = NearestSupportDistance(first, result.FirstIntersection.Value);
            double b = NearestSupportDistance(second, result.SecondIntersection.Value);
            if (a > maximumSupportDistancePx || b > maximumSupportDistancePx)
                return new CaliperSectionWidth(CaliperSectionWidthStatus.InsufficientLocalSupport, a > maximumSupportDistancePx ? 1 : 2,
                    firstSupportDistancePx: a, secondSupportDistancePx: b);

            return new CaliperSectionWidth(CaliperSectionWidthStatus.Measured, null, result.WidthPx,
                result.FirstIntersection, result.SecondIntersection, a, b);
        }

        private static double NearestSupportDistance(CaliperMeasurementEvidence evidence, Point2d intersection)
        {
            double nearest = double.PositiveInfinity;
            foreach (int id in evidence.UsedPointIds)
            {
                Point2d point = evidence.Stations[id].EdgePoint.Value;
                nearest = Math.Min(nearest, point.DistanceTo(intersection));
            }
            return nearest;
        }

        /// <summary>Intersects each supported line segment with a section directed from the first edge towards the second.</summary>
        /// <remarks>The caller supplies both fits from the same frame and coordinate space. The direction is normalized.
        /// The unsigned angle between the fitted lines must be at most the supplied limit in [0, 90] degrees.
        /// A unit direction whose absolute projection on either unit line normal is at most 1e-8 is ill-conditioned.
        /// On rejection the width and both intersection points are absent.</remarks>
        public static CaliperSectionWidth Measure(CaliperMeasurementEvidence first, CaliperMeasurementEvidence second,
            Point2d sectionCenter, Point2d sectionDirection, double maximumParallelAngleDegrees)
        {
            double scale = Math.Max(Math.Abs(sectionDirection.X), Math.Abs(sectionDirection.Y));
            if (!Finite(sectionCenter.X) || !Finite(sectionCenter.Y) || !Finite(scale) || scale == 0 ||
                !Finite(maximumParallelAngleDegrees) || maximumParallelAngleDegrees < 0 || maximumParallelAngleDegrees > 90)
                return new CaliperSectionWidth(CaliperSectionWidthStatus.InvalidSection);

            CaliperSectionWidthStatus status = LineStatus(first);
            if (status != CaliperSectionWidthStatus.Measured) return new CaliperSectionWidth(status, 1);
            status = LineStatus(second);
            if (status != CaliperSectionWidthStatus.Measured) return new CaliperSectionWidth(status, 2);
            if (!first.InputImageSize.Equals(second.InputImageSize))
                return new CaliperSectionWidth(CaliperSectionWidthStatus.ImageSizeMismatch);

            CaliperLineGeometry a = first.Line, b = second.Line;
            double cross = a.NormalX * b.NormalY - a.NormalY * b.NormalX;
            double dot = a.NormalX * b.NormalX + a.NormalY * b.NormalY;
            double angle = Math.Atan2(Math.Abs(cross), Math.Abs(dot)) * (180 / Math.PI);
            if (angle > maximumParallelAngleDegrees) return new CaliperSectionWidth(CaliperSectionWidthStatus.NonParallelEdges);

            double dx = sectionDirection.X / scale, dy = sectionDirection.Y / scale;
            double length = Math.Sqrt(dx * dx + dy * dy);
            var unit = new Point2d(dx / length, dy / length);
            status = Intersect(first, sectionCenter, unit, out Point2d firstPoint);
            if (status != CaliperSectionWidthStatus.Measured) return new CaliperSectionWidth(status, 1);
            status = Intersect(second, sectionCenter, unit, out Point2d secondPoint);
            if (status != CaliperSectionWidthStatus.Measured) return new CaliperSectionWidth(status, 2);

            double width = (secondPoint.X - firstPoint.X) * unit.X + (secondPoint.Y - firstPoint.Y) * unit.Y;
            if (!Finite(width)) return new CaliperSectionWidth(CaliperSectionWidthStatus.NonFiniteIntersection);
            if (width <= 0) return new CaliperSectionWidth(CaliperSectionWidthStatus.ReversedOrCoincidentEdges);
            return new CaliperSectionWidth(CaliperSectionWidthStatus.Measured, null, width, firstPoint, secondPoint);
        }

        private static CaliperSectionWidthStatus LineStatus(CaliperMeasurementEvidence evidence)
        {
            if (evidence?.Line == null) return CaliperSectionWidthStatus.MissingLine;
            if (evidence.Acceptance == CaliperAcceptance.NotEvaluated) return CaliperSectionWidthStatus.QualityNotEvaluated;
            return evidence.Acceptance == CaliperAcceptance.Accepted
                ? CaliperSectionWidthStatus.Measured : CaliperSectionWidthStatus.QualityRejected;
        }

        private static CaliperSectionWidthStatus Intersect(CaliperMeasurementEvidence evidence, Point2d center, Point2d unit, out Point2d point)
        {
            point = default(Point2d);
            CaliperLineGeometry line = evidence.Line;
            double normalProjection = line.NormalX * unit.X + line.NormalY * unit.Y;
            if (Math.Abs(normalProjection) <= 1e-8) return CaliperSectionWidthStatus.SectionParallelToEdge;

            // Intersect in the fitted line's local coordinates, retaining precision when the section origin is far along it.
            double tx = -line.NormalY, ty = line.NormalX;
            double along = ((line.CenterX - center.X) * unit.Y - (line.CenterY - center.Y) * unit.X) / normalProjection;
            if (!Finite(along)) return CaliperSectionWidthStatus.NonFiniteIntersection;

            if (!evidence.SupportsLineCoordinate(along)) return CaliperSectionWidthStatus.OutsideEdgeSupport;

            point = new Point2d(line.CenterX + along * tx, line.CenterY + along * ty);
            return Finite(point.X) && Finite(point.Y) ? CaliperSectionWidthStatus.Measured : CaliperSectionWidthStatus.NonFiniteIntersection;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
