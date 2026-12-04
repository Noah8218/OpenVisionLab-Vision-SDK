using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class AdvancedShapeMeasurementSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Partial ellipse recovers axes, translated center and rotated angle", EllipseArcs);
            yield return new SmokeCase("Ellipse separates insufficient arc, circular angle and residual failures", EllipseLimits);
            yield return new SmokeCase("Ellipse consumes quantized contour and real radial station observations", EllipseSources);
            yield return new SmokeCase("Caliper profile measures constant and signed widening/narrowing bands", ProfileWidths);
            yield return new SmokeCase("Caliper profile preserves occlusions, missing endpoints and invalid axis failures", ProfileSupport);
        }

        private static Point2d[] Arc(Point2d center, double a, double b, double angle, double start, double end)
        {
            double theta = angle * Math.PI / 180;
            return Enumerable.Range(0, 73).Select(i =>
            {
                double t = (start + (end - start) * i / 72) * Math.PI / 180;
                double x = a * Math.Cos(t), y = b * Math.Sin(t);
                return new Point2d(center.X + x * Math.Cos(theta) - y * Math.Sin(theta),
                    center.Y + x * Math.Sin(theta) + y * Math.Cos(theta));
            }).ToArray();
        }

        private static void Axis(double actual, double expected, double tolerance)
        {
            double difference = Math.Abs(actual - expected) % 180;
            Require(Math.Min(difference, 180 - difference) < tolerance, "Incorrect major-axis angle " + actual);
        }

        private static void EllipseArcs()
        {
            foreach (var center in new[] { new Point2d(73.4, -6.1), new Point2d(1e8, -2e8) })
            foreach (double angle in new[] { 0d, 37d, 91d, 172d })
            foreach (double extent in new[] { 202d, 300d, 355d })
            {
                var points = Arc(center, 24, 9, angle, 151, 151 + extent);
                var fit = EllipseMeasurement.Measure(points.Reverse(), 165, 0.001, 0.02);
                Require(fit.Status == EllipseMeasurementStatus.Measured, "Partial ellipse rejected: " + fit.Status);
                RequireApproximately(fit.Center.Value.DistanceTo(center), 0, 0.0001, "Partial center.");
                RequireApproximately(fit.MajorDiameterPx.Value, 48, 0.0002, "Full major diameter.");
                RequireApproximately(fit.MinorDiameterPx.Value, 18, 0.0002, "Full minor diameter.");
                RequireApproximately(fit.CoverageDegrees.Value, extent, 0.001, "Observed arc across phase wrap.");
                Axis(fit.MajorAxisAngleDegrees.Value, angle, 0.001);
            }
        }

        private static void EllipseLimits()
        {
            var center = new Point2d(30, 40);
            var shortArc = EllipseMeasurement.Measure(Arc(center, 30, 17, 48, 350, 380), 160, 0.1, 0.02);
            Require(shortArc.Status == EllipseMeasurementStatus.InsufficientArcCoverage && shortArc.Center == null &&
                shortArc.MajorAxisAngleDegrees == null && shortArc.MajorDiameterPx == null, "Short arc emitted geometry.");
            // A short noisy arc can otherwise fit a small ellipse with apparent coverage above 160 degrees.
            var noisy = Enumerable.Range(0, 60).Select(i =>
            {
                double phase = (-40 + 25d*i/59)*Math.PI/180;
                double x = 35*Math.Cos(phase), y = 17*Math.Sin(phase);
                return new Point2d(72 + x*Math.Cos(.74) - y*Math.Sin(.74) + .2*Math.Sin(1.3*i),
                    63 + x*Math.Sin(.74) + y*Math.Cos(.74) + .2*Math.Cos(2.3*i));
            });
            var unresolved = EllipseMeasurement.Measure(noisy, 160, .6, .02);
            Require(unresolved.Status == EllipseMeasurementStatus.CurvatureUnresolved && unresolved.Center == null &&
                unresolved.MajorAxisAngleDegrees == null, "Noise-supported spurious ellipse accepted.");
            foreach (double b in new[] { 20d, 19.9 })
            {
                var circle = EllipseMeasurement.Measure(Arc(center, 20, b, 62, 0, 355), 160, 0.1, 0.01);
                Require(circle.Status == EllipseMeasurementStatus.OrientationAmbiguous && circle.MajorAxisAngleDegrees == null,
                    "Nearly circular angle must remain unmeasured.");
                RequireApproximately(circle.MinorDiameterPx.Value, 2*b, 0.0002, "Circular diameter.");
                RequireApproximately(circle.Center.Value.DistanceTo(center), 0, 0.0001, "Circular center.");
            }
            Require(EllipseMeasurement.Measure(Enumerable.Repeat(center, 100), 120, 1, .05).Status ==
                EllipseMeasurementStatus.InsufficientPoints, "Repeated samples cannot determine an ellipse.");
            var line = Enumerable.Range(0, 40).Select(i => new Point2d(i, 3*i+15));
            Require(EllipseMeasurement.Measure(line, 120, 1, .05).Status == EllipseMeasurementStatus.DegenerateGeometry,
                "Oblique collinear observations accepted.");
            var offCurve = Arc(center, 20, 10, 35, 0, 350);
            offCurve[12] = new Point2d(55, 28);
            var residual = EllipseMeasurement.Measure(offCurve, 160, .05, .05);
            Require(residual.Status == EllipseMeasurementStatus.ResidualRejected && residual.Center == null &&
                residual.RadialRmsPx > .05, "Off-curve data passed the residual gate.");
            RequireThrows<ArgumentOutOfRangeException>(() => EllipseMeasurement.Measure(offCurve, 181, double.NaN, .05));
            RequireThrows<ArgumentException>(() => EllipseMeasurement.Measure(new[] { new Point2d(0, double.NaN) }, 120, 1, .05));
        }

        private static void EllipseSources()
        {
            var center = new Point2d(64, 60);
            var points = Arc(center, 31, 20, 32, 0, 353).Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))).ToArray();
            var contour = new ContourResult(0, 0, center, new Rect(), points);
            var fromContour = EllipseMeasurement.FromContour(contour, 160, 1, .05);
            RequireApproximately(fromContour.MajorDiameterPx.Value, 62, .5, "Contour ellipse major.");
            Axis(fromContour.MajorAxisAngleDegrees.Value, 32, 1);

            using var image = new Mat(120, 128, MatType.CV_8UC1);
            for (int y = 0; y < image.Rows; y++)
            for (int x = 0; x < image.Cols; x++)
            {
                double dx = (x-center.X)/31, dy = (y-center.Y)/20;
                image.Set(y, x, (byte)Math.Round(125 - 90*Math.Tanh(20*(Math.Sqrt(dx*dx+dy*dy)-1))));
            }
            var station = RotatedCaliperTool.Measure(image, new RotatedCaliperToolProperty
            {
                Shape = CaliperShape.Circle, CenterX = center.X, CenterY = center.Y, Radius = 25,
                StationCount = 48, AngularPitchDegrees = 6, ScanLength = 22, ScanSampleCount = 24,
                TangentSampleCount = 1, Polarity = CaliperPolarity.Falling
            });
            var fromStations = EllipseMeasurement.FromCaliper(station, 180, 1, .05);
            Require(fromStations.Status == EllipseMeasurementStatus.Measured, "Radial scan fit: " + fromStations.Status);
            RequireApproximately(fromStations.MajorDiameterPx.Value, 62, 1, "Station major diameter.");
            RequireApproximately(fromStations.MinorDiameterPx.Value, 40, 1, "Station minor diameter.");
            Axis(fromStations.MajorAxisAngleDegrees.Value, 0, 2);
        }

        // Independent raster generator. Optional occlusion hides the lower edge across the middle strip.
        private static (CaliperMeasurementEvidence top, CaliperMeasurementEvidence bottom) Band(double slope, bool occlude,
            bool symmetric = false, int centerX = 64, int stationCount = 31)
        {
            using var image = new Mat(96, 128, MatType.CV_8UC1);
            for (int y = 0; y < image.Rows; y++)
            for (int x = 0; x < image.Cols; x++)
            {
                double distance = y - 34.37;
                double along = symmetric ? Math.Abs(x - 64) : x - 64;
                if (!occlude || Math.Abs(x - 64) > 7) distance = Math.Min(distance, 55.65 + slope*along - y);
                image.Set(y, x, (byte)Math.Round(125 + 90*Math.Tanh(distance)));
            }
            CaliperMeasurementEvidence Edge(int cy, CaliperPolarity polarity) => RotatedCaliperTool.Measure(image,
                new RotatedCaliperToolProperty
                {
                    CenterX = centerX, CenterY = cy, AngleDegrees = 0, StationCount = stationCount, StationPitch = 2,
                    ScanLength = 22, ScanSampleCount = 23, TangentSampleCount = 1, Polarity = polarity,
                    QualityGateEnabled = true, MinimumPointCount = 8, MaximumRmsResidual = .5, MaximumResidual = 1
                });
            return (Edge(34, CaliperPolarity.Rising), Edge(56, CaliperPolarity.Falling));
        }

        private static CaliperWidthProfile Profile(CaliperMeasurementEvidence first, CaliperMeasurementEvidence second,
            double[] offsets, bool reverse = false)
        {
            return CaliperWidthProfile.Measure(new Point2d(64, 45), new Point2d(reverse ? -3 : 7, 0), offsets,
                Enumerable.Repeat(first, offsets.Length).ToArray(), Enumerable.Repeat(second, offsets.Length).ToArray(), 15, 2.5);
        }

        private static void ProfileWidths()
        {
            foreach (double slope in new[] { 0d, .2, -.2 })
            {
                var (top, bottom) = Band(slope, false);
                double[] offsets = { -20, -8, 0, 12, 20 };
                var profile = Profile(top, bottom, offsets);
                Require(profile.MeasuredCount == offsets.Length, "Unexpected missing band support.");
                for (int i = 0; i < offsets.Length; i++)
                    RequireApproximately(profile.Sections[i].Measurement.WidthPx.Value, 21.28 + slope*offsets[i], .25, "Section width.");
                RequireApproximately(profile.MinimumMeasured.Measurement.WidthPx.Value, 21.28-20*Math.Abs(slope), .25, "Minimum.");
                RequireApproximately(profile.MaximumMeasured.Measurement.WidthPx.Value, 21.28+20*Math.Abs(slope), .25, "Maximum.");
                RequireApproximately(profile.SignedTaperPxPerPx.Value, slope, .005, "Signed taper.");
                RequireApproximately(Profile(bottom, top, offsets, true).SignedTaperPxPerPx.Value, -slope, .005, "Reversed axis.");
            }

            // Two local line segments approximate opposite sides of a symmetric widening away from the center.
            var left = Band(.2, false, true, 54, 13);
            var right = Band(.2, false, true, 74, 13);
            var local = CaliperWidthProfile.Measure(new Point2d(64, 45), new Point2d(1, 0), new double[] { -20, 0, 20 },
                new[] { left.top, right.top, right.top }, new[] { left.bottom, right.bottom, right.bottom }, 15, 2.5);
            Require(local.MinimumMeasured.AxialOffsetPx == 0 && local.MeasuredCount == 3, "Local pairs were discarded.");
            RequireApproximately(local.MinimumMeasured.Measurement.WidthPx.Value, 21.28, .25, "Interior minimum.");
            RequireApproximately(local.MaximumMeasured.Measurement.WidthPx.Value, 25.28, .25, "Endpoint maximum.");
            RequireApproximately(local.SignedTaperPxPerPx.Value, 0, .005, "End-to-end taper with an interior extremum.");
        }

        private static void ProfileSupport()
        {
            var (top, bottom) = Band(.2, true);
            var profile = Profile(top, bottom, new double[] { -20, 0, 20 });
            var gap = profile.Sections[1];
            Require(profile.MeasuredCount == 2 && gap.AxialOffsetPx == 0 && gap.SectionCenter.X == 64 &&
                gap.Measurement.Status == CaliperSectionWidthStatus.InsufficientLocalSupport &&
                gap.Measurement.RejectedEdge == 2 && gap.Measurement.WidthPx == null, "Occlusion was interpolated.");
            RequireApproximately(profile.SignedTaperPxPerPx.Value, .2, .005, "End-to-end taper across recorded gap.");
            Require(Profile(top, bottom, new double[] { 0, 20 }).SignedTaperPxPerPx == null, "Missing endpoint invented a slope.");
            var missing = Profile(top, null, new double[] { 0 });
            Require(missing.MinimumMeasured == null && missing.MaximumMeasured == null && missing.MeasuredCount == 0 &&
                missing.Sections[0].Measurement.Status == CaliperSectionWidthStatus.MissingLine, "Absent boundary handling.");
            var reversed = Profile(bottom, top, new double[] { -20, 20 });
            Require(reversed.MeasuredCount == 0 && reversed.Sections[0].Measurement.Status ==
                CaliperSectionWidthStatus.ReversedOrCoincidentEdges, "Wrong physical edge order.");
            RequireThrows<ArgumentException>(() => Profile(top, bottom, new double[] { 0, 0 }));
            RequireThrows<ArgumentException>(() => CaliperWidthProfile.Measure(new Point2d(), new Point2d(),
                new double[] { 0 }, new[] { top }, new[] { bottom }, 10, 3));
        }
    }
}
