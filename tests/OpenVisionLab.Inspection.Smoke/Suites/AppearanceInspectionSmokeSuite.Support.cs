using System;
using System.Linq;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static partial class AppearanceInspectionSmokeSuite
    {
        private static void OffAxis()
        {
            using var image = new Mat(56, 64, MatType.CV_8UC1, Scalar.All(35));
            Cv2.Line(image, new Point(8, 8), new Point(32, 32), Scalar.All(145), 1);
            var scratch = DirectionalScratchInspection.Measure(image, 3, 1, 8, 28, 12, 4);
            Require(scratch.Count == 1 && scratch[0].Bright && Math.Abs(scratch[0].AngleDegrees - 45) < .01 &&
                scratch[0].LengthPx >= 30 && scratch[0].WidthPx < 1.5, "45-degree scratch geometry was not recovered.");
            image.SetTo(Scalar.All(20));
            Cv2.Rectangle(image, new Rect(7, 19, 30, 3), Scalar.All(220), -1);
            Cv2.Rectangle(image, new Rect(34, 20, 3, 27), Scalar.All(220), -1);
            Cv2.Rectangle(image, new Rect(34, 34, 3, 5), Scalar.All(20), -1);
            var path = new[] { new Point2d(7, 20), new Point2d(35, 20), new Point2d(35, 46) };
            var result = BandPathInspection.Measure(image, path, 1, 5, true, 120, 20, 1, 6, .8, 20, 3);
            Require(result.Stations.Where(p => p.Point.X >= 10 && p.Point.X <= 25).All(p => p.WidthPx == 3) &&
                result.Stations.Where(p => p.Point.Y >= 25 && p.Point.Y <= 30).All(p => p.WidthPx == 3) &&
                result.Stations.Count(p => p.Point.Y > 33 && p.Point.Y < 40 && p.Status == BandPathStatus.ConfirmedBackground) >= 4,
                "Bent fixture path must follow both tangents and locate the cut on the vertical leg.");
            var hidden = BandPathInspection.Measure(image, path, 1, 1000000000, true, 120, 20, 1, 6, .8, 20, 3);
            Require(hidden.UnmeasuredRequiredPx == 54 && hidden.UnexpectedGapPx == 0, "Unsupported cross-sections cannot imply a gap.");
        }
    }
}
