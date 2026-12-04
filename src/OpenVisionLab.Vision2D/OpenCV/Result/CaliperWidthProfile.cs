using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>One requested axial position and its locally supported transverse-width result.</summary>
    public sealed class CaliperWidthSection
    {
        internal CaliperWidthSection(double offset, Point2d center, CaliperSectionWidth measurement)
        {
            AxialOffsetPx = offset;
            SectionCenter = center;
            Measurement = measurement;
        }

        public double AxialOffsetPx { get; }
        public Point2d SectionCenter { get; }
        public CaliperSectionWidth Measurement { get; }
    }

    /// <summary>Observed width extrema and signed end-to-end taper on a directed straight part axis.</summary>
    public sealed class CaliperWidthProfile
    {
        private CaliperWidthProfile(CaliperWidthSection[] sections, int measured, CaliperWidthSection minimum,
            CaliperWidthSection maximum, double? taper)
        {
            Sections = Array.AsReadOnly(sections);
            MeasuredCount = measured;
            MinimumMeasured = minimum;
            MaximumMeasured = maximum;
            SignedTaperPxPerPx = taper;
        }

        public IReadOnlyList<CaliperWidthSection> Sections { get; }
        public int MeasuredCount { get; }
        /// <summary>Smallest measured section, first on exact ties. Null if all sections failed.</summary>
        public CaliperWidthSection MinimumMeasured { get; }
        /// <summary>Largest measured section, first on exact ties. Null if all sections failed.</summary>
        public CaliperWidthSection MaximumMeasured { get; }
        /// <summary>(Last requested width - first requested width) / positive axial span, in px/px.
        /// Null if either endpoint is unmeasured or the span has only one station. Intermediate gaps remain in Sections.</summary>
        public double? SignedTaperPxPerPx { get; }

        /// <summary>Measures perpendicular sections at strictly increasing pixel offsets along axisDirection.
        /// Each pair of fits must describe the same image frame; local fits may differ by section. For unit axis
        /// (x,y), the section runs from the first to the second edge along (-y,x). A null fit records a missing
        /// boundary. The parallelism and actual-neighbor distance gates are those of CaliperSectionWidth.Measure.</summary>
        public static CaliperWidthProfile Measure(Point2d axisOrigin, Point2d axisDirection, IReadOnlyList<double> offsetsPx,
            IReadOnlyList<CaliperMeasurementEvidence> firstEdges, IReadOnlyList<CaliperMeasurementEvidence> secondEdges,
            double maximumParallelAngleDegrees, double maximumSupportDistancePx)
        {
            if (offsetsPx == null) throw new ArgumentNullException(nameof(offsetsPx));
            if (firstEdges == null) throw new ArgumentNullException(nameof(firstEdges));
            if (secondEdges == null) throw new ArgumentNullException(nameof(secondEdges));
            int count = offsetsPx.Count;
            if (count == 0 || firstEdges.Count != count || secondEdges.Count != count)
                throw new ArgumentException("Each requested station requires one entry for each boundary.");
            if (!Finite(axisOrigin.X) || !Finite(axisOrigin.Y)) throw new ArgumentException("Non-finite axis origin.", nameof(axisOrigin));
            double scale = Math.Max(Math.Abs(axisDirection.X), Math.Abs(axisDirection.Y));
            if (!Finite(scale) || scale == 0) throw new ArgumentException("Expected a finite nonzero part axis.", nameof(axisDirection));
            if (!(maximumParallelAngleDegrees >= 0 && maximumParallelAngleDegrees <= 90))
                throw new ArgumentOutOfRangeException(nameof(maximumParallelAngleDegrees));
            if (!Finite(maximumSupportDistancePx) || maximumSupportDistancePx < 0)
                throw new ArgumentOutOfRangeException(nameof(maximumSupportDistancePx));

            double ax = axisDirection.X / scale, ay = axisDirection.Y / scale;
            double length = Math.Sqrt(ax * ax + ay * ay);
            ax /= length;
            ay /= length;
            var transverse = new Point2d(-ay, ax);
            var sections = new CaliperWidthSection[count];
            CaliperWidthSection minimum = null, maximum = null;
            Size? measuredSize = null;
            int measured = 0;
            for (int i = 0; i < count; i++)
            {
                double offset = offsetsPx[i];
                var center = new Point2d(axisOrigin.X + offset * ax, axisOrigin.Y + offset * ay);
                if (!Finite(center.X) || !Finite(center.Y) || (i > 0 && offset <= sections[i - 1].AxialOffsetPx))
                    throw new ArgumentException("Station offsets must give finite centers and increase strictly.", nameof(offsetsPx));

                var width = CaliperSectionWidth.Measure(firstEdges[i], secondEdges[i], center, transverse,
                    maximumParallelAngleDegrees, maximumSupportDistancePx);
                var station = new CaliperWidthSection(offset, center, width);
                sections[i] = station;
                if (!width.IsMeasured) continue;
                var size = firstEdges[i].InputImageSize;
                if (measuredSize.HasValue && measuredSize.Value != size)
                    throw new ArgumentException("Measured stations must share the same image dimensions.");
                measuredSize = size;
                measured++;
                if (minimum == null || width.WidthPx < minimum.Measurement.WidthPx) minimum = station;
                if (maximum == null || width.WidthPx > maximum.Measurement.WidthPx) maximum = station;
            }

            double? taper = null;
            if (count > 1 && sections[0].Measurement.IsMeasured && sections[count - 1].Measurement.IsMeasured)
            {
                double span = sections[count - 1].AxialOffsetPx - sections[0].AxialOffsetPx;
                double slope = (sections[count - 1].Measurement.WidthPx.Value - sections[0].Measurement.WidthPx.Value) / span;
                if (!Finite(span) || !Finite(slope)) throw new ArgumentException("Axial span or taper exceeds numeric range.", nameof(offsetsPx));
                taper = slope;
            }
            return new CaliperWidthProfile(sections, measured, minimum, maximum, taper);
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
