using System.Linq;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static partial class AppearanceInspectionSmokeSuite
    {
        private static void Grid()
        {
            foreach (int shift in new[] { 0, 2 })
            {
                using var mask = new Mat(53, 63, MatType.CV_8UC1, Scalar.All(0));
                for (int y = 4 + shift; y < mask.Rows; y += 8) Cv2.Line(mask, new Point(0, y), new Point(mask.Cols - 1, y), Scalar.All(255));
                for (int x = 3 + shift; x < mask.Cols; x += 10) Cv2.Line(mask, new Point(x, 0), new Point(x, mask.Rows - 1), Scalar.All(255));
                var good = PeriodicGridInspection.Measure(mask, 9, 11, 7, 9, .55, 4, 0, 0, .8);
                Require(good.X.PitchPx == 10 && good.Y.PitchPx == 8 && good.X.PhasePx == 3 + shift && good.Y.PhasePx == 4 + shift
                    && good.Cells.Count > 10 && good.Cells.All(c => !c.HasMissingEdge), "Translated intact lattice must retain all complete edges.");
                for (int y = 13 + shift; y <= 19 + shift; y++) mask.Set(y, 23 + shift, (byte)0);
                var torn = PeriodicGridInspection.Measure(mask, 9, 11, 7, 9, .55, 4, 0, 0, .8);
                var cells = torn.Cells.Where(c => c.HasMissingEdge).ToArray();
                Require(cells.Length == 2 && cells.All(c => c.Row == 1) && cells.Any(c => c.Column == 1 && c.RightSupport == 0)
                    && cells.Any(c => c.Column == 2 && c.LeftSupport == 0), "A broken shared segment belongs to both adjacent cells.");
                var ambiguous = PeriodicGridInspection.Measure(mask, 5, 10, 7, 9, .55, 4, 0, 0, .8);
                Require(ambiguous.X.Status == GridAxisStatus.Ambiguous && ambiguous.Cells.Count == 0, "Equal harmonic evidence must not choose a physical pitch.");
                mask.SetTo(Scalar.All(0));
                var empty = PeriodicGridInspection.Measure(mask, 9, 11, 7, 9, .55, 4, 0, 0, .8);
                Require(empty.X.Status == GridAxisStatus.InsufficientSupport && empty.Cells.Count == 0, "Missing grid is unmeasured.");
            }
        }
    }
}
