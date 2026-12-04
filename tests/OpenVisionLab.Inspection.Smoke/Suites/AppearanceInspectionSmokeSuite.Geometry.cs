using System;
using System.Linq;
using System.Collections.Generic;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static partial class AppearanceInspectionSmokeSuite
    {
        private static void Deviations()
        {
            var reference = new[] { new Point2d(0, 0), new Point2d(20, 0), new Point2d(20, 15), new Point2d(0, 15) };
            var observed = new[] {new Point2d(0,0),new Point2d(3,0),new Point2d(3,-2),new Point2d(8,-2),new Point2d(8,0),
                new Point2d(12,0),new Point2d(12,1),new Point2d(16,1),new Point2d(16,0),new Point2d(20,0),new Point2d(20,15),new Point2d(0,15)};
            foreach (var ring in new[] { reference, reference.Reverse().ToArray() })
            {
                var result = ContourDeviationInspection.Measure(ring, observed, 1, 3, .5);
                Require(result.RaisedArcPx == 5 && result.RecessedArcPx == 4 && result.UnmeasuredArcPx == 0,
                    "Burr and dent arc lengths changed with polygon winding.");
                Require(result.Stations.Max(s => s.SignedDistancePx) == 2 && result.Stations.Min(s => s.SignedDistancePx) == -1, "Signed depths are incorrect.");
            }
            var offset = reference.Select(p => new Point2d(p.X + .1, p.Y + .1)).ToArray();
            var control = ContourDeviationInspection.Measure(reference, offset, 1, 3, .5);
            Require(control.RaisedArcPx == 0 && control.RecessedArcPx == 0, "Registration perturbation below threshold produced a defect.");
            var far = ContourDeviationInspection.Measure(reference, reference.Select(p => new Point2d(p.X + 100, p.Y)).ToArray(), 1, 3, .5);
            Require(far.UnmeasuredArcPx == 70, "Missing outline must give unknown coverage.");
        }

        private static void Apertures()
        {
            using var image = new Mat(12, 18, MatType.CV_8UC1, Scalar.All(80));
            using var nominal = new Mat(12, 18, MatType.CV_8UC1, Scalar.All(0));
            using var open = nominal.Clone(); using var solid = nominal.Clone();
            var hole = new Rect(4, 2, 9, 7);
            Cv2.Rectangle(image, hole, Scalar.All(20), -1); Cv2.Rectangle(nominal, hole, Scalar.All(255), -1);
            open.Set(2, 4, (byte)255); solid.Set(0, 0, (byte)255);
            var r = ApertureInspection.Measure(image, nominal, open, solid, 30, .1);
            Require(r.OpenPixels == 63 && r.BlockedPixels == 0 && r.UnknownPixels == 0, "Dim intact opening changed area.");
            Cv2.Rectangle(image, new Rect(7, 4, 2, 3), Scalar.All(80), -1); image.Set(4, 10, (byte)50);
            r = ApertureInspection.Measure(image, nominal, open, solid, 30, .1);
            Require(r.OpenPixels == 56 && r.BlockedPixels == 6 && r.UnknownPixels == 1 && r.BlockedBoundaries.Count == 1
                && r.BlockedBoundaries[0].All(p => p.X >= 7 && p.X <= 8 && p.Y >= 4 && p.Y <= 6), "Occluded boundary or ambiguous interior area changed.");
            image.SetTo(Scalar.All(50));
            r = ApertureInspection.Measure(image, nominal, open, solid, 30, .1);
            Require(r.Status == ApertureStatus.InsufficientWitnessContrast && r.UnknownPixels == 63, "Indistinguishable witnesses must not imply blockage.");
        }

        private static void Bands()
        {
            using var image = new Mat(34, 48, MatType.CV_8UC1, Scalar.All(20));
            Cv2.Rectangle(image, new Rect(4, 12, 37, 3), Scalar.All(220), -1);
            // Integer-center stations at x=6..37. Sections x=12..15 and 22..24 have tenured background.
            Cv2.Rectangle(image, new Rect(12, 12, 4, 3), Scalar.All(20), -1);
            Cv2.Rectangle(image, new Rect(22, 12, 3, 3), Scalar.All(20), -1);
            Cv2.Rectangle(image, new Rect(30, 8, 1, 11), Scalar.All(85), -1);
            var path = new[] { new Point2d(5.5, 13), new Point2d(37.5, 13) };
            var result = BandPathInspection.Measure(image, path, 1, 5, true, 120, 25, 1, 5, 1, 20, 3, new[] { new BandPathJoint(6, 10) });
            Require(result.UnexpectedGapPx == 3 && result.UnmeasuredRequiredPx == 1 && result.Stations.Count(s => s.ExpectedJoint) == 4,
                "Allowed joint, true background and uncertain low contrast must differ.");
            Require(result.Stations.Where(x => x.Status == BandPathStatus.Band).All(x => Math.Abs(x.WidthPx.Value - 3) < 1e-8), "Known interpolated band width failed.");
            var turn = new[] { new Point2d(7, 13), new Point2d(10, 13), new Point2d(10, 20) };
            Require(BandPathInspection.Measure(image, turn, 1, 4, true, 120, 25, 1, 6, 2, 20, 3).Stations.Count == 10, "Curved/polyline geometry must preserve path arclength.");
        }

        private static void Pins()
        {
            foreach (double t in new[] { 0d, 43d })
            {
                var bodies = new Dictionary<string, Point2d> { { "A", new Point2d(t, 5) }, { "C", new Point2d(t + 20, 6) }, { "D", new Point2d(t + 30, 5) } };
                var tips = new Dictionary<string, Point2d> { { "A", new Point2d(t, 12) }, { "C", new Point2d(t + 22, 13) } };
                var row = FeatureRowInspection.Measure(bodies, new Point2d(t, 5), new Point2d(1, 0), 3, new[] { 0d, 10, 20, 30 }, 3);
                var r = PinRowInspection.Evaluate(row, tips, new Point2d(0, 7), .5, .5);
                Require(r[0].TipBent == false && r[1].BodyStatus == FeatureRowSiteStatus.Missing && r[1].TipBent == null
                    && r[2].BodyId == "C" && r[2].TipBent == true && r[2].BodyDisplaced == true && r[3].TipBent == null,
                    "Missing body, bent tip, translated fixture and missing tip identities were conflated.");
            }
        }
    }
}
