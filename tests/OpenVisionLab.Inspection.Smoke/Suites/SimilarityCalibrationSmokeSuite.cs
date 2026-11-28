using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCvSharp;
using OpenVisionLab.FirstInspection;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class SimilarityCalibrationSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Similarity DEV12 independent point distance line circle axes units and snapshot", TestMath);
            yield return new SmokeCase("Similarity DEV12 missing stale incompatible and nonuniform calibration never publishes physical zero", TestBoundaries);
        }
        private static SimilarityCalibration Profile() => new SimilarityCalibration(1, "calibration", "r1", "camera", "settings", 65, 49, "mm", .2, 90, 10, 20, 100, 200, 1, -1);
        private static FrameContext Context(string camera = "camera", string revision = "r1", int width = 65)
        {
            FrameSettings settings = new FrameSettings("settings", width, 49, width, FramePixelFormat.Gray8, 1, 0, calibrationId: "calibration", calibrationRevision: revision);
            return new FrameContext(new FrameTicket(camera, "session", 1, "shot", "trigger", settings, "command"), "frame", 1, 1, "clock");
        }
        private static CaliperMeasurementEvidence Geometry(bool circle, bool established = true, int width = 65)
        {
            object Construct(Type type, params object[] values) => type.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(values);
            // Independent exact input geometry; this verifies conversion, not the algorithm that fits image samples.
            CaliperLineGeometry line = !circle && established ? (CaliperLineGeometry)Construct(typeof(CaliperLineGeometry), 10D, 25D, 0D, 1D) : null;
            CaliperCircleGeometry ring = circle && established ? (CaliperCircleGeometry)Construct(typeof(CaliperCircleGeometry), 15D, 25D, 4D) : null;
            return (CaliperMeasurementEvidence)Construct(typeof(CaliperMeasurementEvidence), new Size(width, 49), circle ? CaliperShape.Circle : CaliperShape.Line,
                Array.Empty<CaliperStationEvidence>(), Array.Empty<int>(), Array.Empty<int>(), line, ring, .5D, 1D, circle ? (double?)180 : null, circle ? (double?)180 : null, CaliperAcceptance.NotEvaluated, "independent exact geometry");
        }
        private static void TestMath()
        {
            SimilarityCalibration profile = Profile();
            Point2d point = profile.TransformPoint(new Point2d(15, 25));
            RequireApproximately(point.X, 101, 1e-12, "Reflected then CCW rotated point X differs.");
            RequireApproximately(point.Y, 201, 1e-12, "Reflected then CCW rotated point Y differs.");
            RequireApproximately(profile.TransformDistance(12.5), 2.5, 0, "Uniform distance conversion differs.");
            CaliperMeasurementEvidence pixels = Geometry(false);
            PhysicalCaliperEvidence line = profile.Apply(Context(), pixels);
            Require(line.Evaluation == "Evaluated" && line.Unit == "mm" && ReferenceEquals(line.SourcePixels, pixels), "Physical and original pixel snapshots must remain separate and linked.");
            RequireApproximately(line.Line.CenterX, 101, 1e-12, "Line center X differs.");
            RequireApproximately(line.Line.CenterY, 200, 1e-12, "Line center Y differs.");
            RequireApproximately(line.Line.NormalX, 1, 1e-12, "Line normal reflection/rotation differs.");
            RequireApproximately(line.Line.NormalY, 0, 1e-12, "Line normal reflection/rotation differs.");
            RequireApproximately(line.Line.SignedDistance, 101, 1e-12, "World line signed distance must include origin translation.");
            PhysicalCaliperEvidence circle = profile.Apply(Context(), Geometry(true));
            RequireApproximately(circle.Circle.CenterX, 101, 1e-12, "Circle center X differs.");
            RequireApproximately(circle.Circle.CenterY, 201, 1e-12, "Circle center Y differs.");
            RequireApproximately(circle.Circle.Radius, .8, 1e-12, "Uniform radius conversion differs.");
            SimilarityCalibration micrometers = profile with { Unit = "µm", UnitsPerPixel = 200, PhysicalOriginX = 100000, PhysicalOriginY = 200000 };
            RequireApproximately(micrometers.TransformPoint(new Point2d(15, 25)).X, 101000, 1e-9, "Micrometer point differs from the same explicit calibration in mm.");
            RequireApproximately(micrometers.TransformDistance(12.5), 2500, 0, "µm and mm scale relation differs.");
            SimilarityCalibration changed = profile with { Revision = "r2", UnitsPerPixel = 5 };
            double retainedDistance = line.Line.SignedDistance;
            Require(changed.Apply(Context(), pixels).Evaluation == "NotEvaluated" && line.CalibrationSnapshot.Revision == "r1" && line.Line.SignedDistance == retainedDistance, "A new calibration must not reinterpret retained evidence.");
            SimilarityCalibration xReversed = profile with { PixelXAxisSign = -1, PixelYAxisSign = 1, RotationDegrees = 0, PhysicalOriginX = 0, PhysicalOriginY = 0 };
            RequireApproximately(xReversed.TransformPoint(new Point2d(15, 25)).X, -1, 0, "Explicit X reversal differs.");
        }
        private static void TestBoundaries()
        {
            CaliperMeasurementEvidence pixels = Geometry(true);
            Require(PhysicalCaliperEvidence.Missing(pixels).Evaluation == "NotEvaluated" && PhysicalCaliperEvidence.Missing(pixels).Circle == null, "Missing calibration cannot publish radius zero.");
            foreach (SimilarityCalibration profile in new[] { Profile() with { Revision = "stale" }, Profile() with { CameraId = "other" }, Profile() with { Width = 66 }, Profile() with { SettingsRevision = "other" },
                Profile() with { TransformKind = "Affine" }, Profile() with { TransformKind = "Projective" }, Profile() with { PixelXAxisSign = 0 }, Profile() with { UnitsPerPixel = double.NaN }, Profile() with { UnitsPerPixel = 0 }, Profile() with { Unit = "px" } })
            {
                PhysicalCaliperEvidence result = profile.Apply(Context(), pixels);
                Require(result.Evaluation == "NotEvaluated" && result.Line == null && result.Circle == null && ReferenceEquals(result.SourcePixels, pixels), "Incompatible calibration must preserve pixels without invented physical values.");
            }
            Require(Profile().Apply(Context(), Geometry(true, false)).Evaluation == "NotEvaluated", "Missing pixel geometry cannot become a physical measurement.");
            Require(Profile().Apply(Context(), Geometry(true, width: 66)).Evaluation == "NotEvaluated", "Evidence image size must match calibration independently from context.");
            JsonObject json = JsonSerializer.SerializeToNode(Profile()).AsObject(); json["ScaleX"] = 2; json["ScaleY"] = 3;
            RequireThrows<JsonException>(() => JsonSerializer.Deserialize<SimilarityCalibration>(json.ToJsonString()));
            RequireThrows<ArgumentException>(() => Profile().TransformDistance(double.PositiveInfinity));
        }
    }
}
