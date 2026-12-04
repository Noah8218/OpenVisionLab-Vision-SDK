using OpenCvSharp;
using OpenVisionLab.FirstInspection;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Pipeline;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenVisionLab.Inspection.Smoke
{
    // Analytic fixtures use source-pixel coordinates, x right and y down.
    // Line normal tolerance: 1 pixel for rasterized steps (pixel-cell diagonal < 1);
    // circle radial tolerance: 1.5 pixels for rasterization and one-pixel sampling.
    // The axis-aligned five-gradient oracle is exact to 1e-9 before image quantization.
    internal static class CaliperSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Caliper locally refined candidate coordinates, flat and unsupported peaks under global tie", TestLocalCandidates);
            yield return new SmokeCase("Caliper C01 analytic line normals horizontal vertical and diagonal", TestLines);
            yield return new SmokeCase("Caliper C02 independently authored forward gradient subpixel and polarity", TestSubpixel);
            yield return new SmokeCase("Caliper profile window signed line response and subpixel location", TestProfileWindowLines);
            yield return new SmokeCase("Caliper profile window circle geometry and competing edges", TestProfileWindowShapes);
            yield return new SmokeCase("Caliper profile window support boundaries restore and recovery", TestProfileWindowBoundaries);
            yield return new SmokeCase("Caliper captured profile signed bins, competing peaks, clipping and recovery", TestCapturedProfiles);
            yield return new SmokeCase("Caliper measurement only borrowed ROI, missing geometry, validation and cancellation", TestMeasurementOnly);
            yield return new SmokeCase("Caliper affine identity, local extent, clipping and cancellation", TestAffineCaliper);
            yield return new SmokeCase("Caliper affine local circle on projected and reflected ellipses", TestAffineEllipse);
            yield return new SmokeCase("Caliper C03 tied peaks polarity and explicit ordering", TestPeakSelection);
            yield return new SmokeCase("Caliper C04 blank depth and padded ROI equivalence", TestInputBoundaries);
            yield return new SmokeCase("Caliper C05 clipping rejects incomplete four-neighbor samples", TestClipping);
            yield return new SmokeCase("Caliper C05 invalid-bin bridge must not invent an edge", TestInvalidBinBridge);
            yield return new SmokeCase("Caliper C05 normal profile coverage requires explicit partial choice", TestProfileCoverage);
            yield return new SmokeCase("Caliper C06 C07 circle geometry and explicit quality", TestCircles);
            yield return new SmokeCase("Caliper quality reasons distinguish inclusive limits and one ULP under comma culture", TestQualityReasons);
            yield return new SmokeCase("Caliper C08 outlier removal cutoff and single refit cap", TestOutlier);
            yield return new SmokeCase("Caliper C08 deterministic equal outlier policy", TestEqualOutliers);
            yield return new SmokeCase("Caliper C11 factory settings and clone contract", TestFactory);
            yield return new SmokeCase("Caliper DEV05 serialized opt-in quality Pipeline executes all acceptance states", TestQualityPipeline);
            yield return new SmokeCase("Caliper DEV10 source-pixel diagnostic overlays preserve geometry decisions and station IDs", TestDiagnosticOverlays);
            yield return new SmokeCase("Caliper C07 C10 independent fit degeneracy and translated coordinates", TestFitBoundaries);
            yield return new SmokeCase("Caliper section width analytic intersections, rotation and normal sign", TestSectionWidth);
            yield return new SmokeCase("Caliper section width quality, support, ordering and recovery", TestSectionWidthRejection);
            yield return new SmokeCase("Caliper section width local evidence rejects a central gap", TestLocalSectionSupport);
            yield return new SmokeCase("Caliper C09 retained result survives absence cancellation and disposal", TestLifetime);
            yield return new SmokeCase("Caliper C09 active sampling cancellation and recovery", TestActiveCancellation);
            yield return new SmokeCase("Caliper C10 invalid finite and allocation boundaries fail safely", TestInvalidGeometry);
            foreach (var test in RadialEdgeTrackSmokeSuite.Cases()) yield return test;
        }

        private static RotatedCaliperToolProperty Options(double centerX, double centerY, double angle)
        {
            return new RotatedCaliperToolProperty
            {
                CenterX = centerX, CenterY = centerY, AngleDegrees = angle,
                StationCount = 9, StationPitch = 3, ScanLength = 20, ScanSampleCount = 21,
                TangentWidth = 2, TangentSampleCount = 3, MinimumTangentCoverage = 1,
                Polarity = CaliperPolarity.Rising, Selection = CaliperSelection.Strongest,
                MinimumContrast = 5
            };
        }

        private static void TestLines()
        {
            foreach (double angle in new[] { 0.0, 90.0, 45.0 })
            {
                double radians = angle * Math.PI / 180;
                double nx = angle == 0 ? 0 : -Math.Sin(radians), ny = angle == 90 ? 0 : Math.Cos(radians);
                double offset = nx * 64 + ny * 64;
                using Mat image = LineStep(128, 128, nx, ny, offset);
                using RotatedCaliperTool tool = new RotatedCaliperTool();
                tool.SetProperty(Options(64, 64, angle));
                using VisionToolResult result = tool.Execute(image);
                CaliperMeasurementEvidence evidence = result.CaliperMeasurement;
                Require(result.Success && evidence != null && evidence.Line != null, "Analytic line must produce geometry.");
                Require(evidence.Acceptance == CaliperAcceptance.NotEvaluated, "Absent quality limits must not produce Pass.");
                double dot = evidence.Line.NormalX * nx + evidence.Line.NormalY * ny;
                Require(Math.Abs(dot) >= Math.Cos(2 * Math.PI / 180), "Line normal differs from analytic normal by over two degrees: angle=" + angle + ", actual=" + evidence.Line.NormalX + "," + evidence.Line.NormalY + ", dot=" + dot);
                // Rasterized binary edge lies within one pixel of its analytic boundary.
                double signed = evidence.Line.SignedDistance * Math.Sign(dot);
                RequireApproximately(signed, offset, 1.0, "Line location exceeds rasterization bound.");
            }
        }

        private static void TestSubpixel()
        {
            foreach (bool rising in new[] { true, false })
            foreach (double phase in new[] { -0.25, 0.0, 0.25 })
            {
                const int first = 40;
                using Mat image = FiveGradientProfile(96, 96, first, rising);
                using RotatedCaliperTool tool = new RotatedCaliperTool();
                RotatedCaliperToolProperty options = Options(43 + phase, 48, -90);
                options.Polarity = rising ? CaliperPolarity.Rising : CaliperPolarity.Falling;
                options.TangentWidth = 0;
                options.TangentSampleCount = 1;
                tool.SetProperty(options);
                using VisionToolResult result = tool.Execute(image);
                Require(result.CaliperMeasurement != null, "Authored gradient must retain station evidence.");
                foreach (CaliperStationEvidence station in result.CaliperMeasurement.Stations)
                {
                    // At phase -0.25, adjacent derivative maxima are both 34.5;
                    // the declared flat-peak policy rejects the unresolvable half-bin tie.
                    if (phase == -0.25)
                    {
                        Require(station.Status == CaliperStationStatus.FlatPeak && !station.EdgePoint.HasValue, "Equal adjacent peaks must be rejected as flat.");
                        continue;
                    }
                    Require(result.Success && station.Status == CaliperStationStatus.EdgeFound && station.EdgePoint.HasValue, "Expected subpixel edge at every station.");
                    RequireApproximately(station.SubpixelOffset.Value, phase == 0 ? 0.25 : 0, 1e-9, "Parabolic peak offset differs from the independent quadratic.");
                    RequireApproximately(station.EdgePoint.Value.X, first + 2.75, 1e-9, "Forward-gradient half-pixel coordinate was lost.");
                }
            }
        }

        private static void TestProfileWindowLines()
        {
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty options = Options(43, 48, -90);
            options.TangentWidth = 0; options.TangentSampleCount = 1;
            Require(options.ContrastWindowSamples == 1, "Legacy calipers must default to adjacent differences.");
            void CheckFit(Mat image, int window, double signedResponse, double offset)
            {
                options.ContrastWindowSamples = window;
                tool.SetProperty(options);
                using VisionToolResult result = tool.Execute(image);
                Require(result.Success && result.CaliperMeasurement.UsedPointIds.Count == options.StationCount, "Every independently authored line station must fit.");
                foreach (var station in result.CaliperMeasurement.Stations)
                {
                    Require(station.Status == CaliperStationStatus.EdgeFound, "Missing station observation.");
                    RequireApproximately(station.Contrast.Value, signedResponse, 1e-9, "Wrong signed flank response.");
                    RequireApproximately(station.RawPeakPosition.Value, 9.5, 1e-9, "Peak must remain at the half-bin boundary.");
                    RequireApproximately(station.SubpixelOffset.Value, offset, 1e-9, "Wrong three-response vertex.");
                    RequireApproximately(station.EdgePoint.Value.X, 42.5 + offset, 1e-9, "Window or polarity shifted the source-pixel position.");
                }
            }
            foreach (bool rising in new[] { true, false })
            {
                int sign = rising ? 1 : -1;
                options.Polarity = rising ? CaliperPolarity.Rising : CaliperPolarity.Falling;
                using Mat curved = FiveGradientProfile(96, 96, 40, rising);
                // The three signed-response magnitudes surrounding the maximum are [30,36,34] and [76,92,84].
                CheckFit(curved, 1, sign * 36, 0.25);
                CheckFit(curved, 3, sign * 92, 1d / 6);

                using Mat weak = ColumnProfile(96, 96, 40, new byte[] { 100, 101, 103, 106, 108, 109 }, rising);
                options.ContrastWindowSamples = 1;
                tool.SetProperty(options);
                using (VisionToolResult adjacent = tool.Execute(weak))
                    Require(!adjacent.Success && adjacent.CaliperMeasurement.Stations.All(s => s.Status == CaliperStationStatus.NoEdge),
                        "The largest adjacent difference is 3, below the unchanged threshold of 5.");
                // The center response is (106 + 108 + 109 - 100 - 101 - 103) / 3 = 19/3.
                // Both neighboring responses are 16/3, so the vertex is exactly centered.
                CheckFit(weak, 3, sign * (19d / 3), 0);
            }
        }

        private static void TestAffineCaliper()
        {
            using var source = FiveGradientProfile(96,96,40);
            var settings = Options(43,48,-90);
            var local = source.Size();
            var origin = new Point2d(0,0); var ax = new Point2d(1,0); var ay = new Point2d(0,1);
            var regular = RotatedCaliperTool.Measure(source,settings,true);
            var mapped = RotatedCaliperTool.MeasureAffine(source,local,origin,ax,ay,settings,true);
            Require(mapped.LocalMeasurement.Line.CenterX==regular.Line.CenterX && mapped.SourceImageSize==source.Size()
                && mapped.LocalMeasurement.Stations.Select(s=>s.EdgePoint).SequenceEqual(regular.Stations.Select(s=>s.EdgePoint)),
                "Identity affine caliper changed station geometry.");
            var clipped = RotatedCaliperTool.MeasureAffine(source,new Size(40,96),origin,ax,ay,settings,true);
            Require(!clipped.LocalMeasurement.MeasurementEstablished && clipped.LocalMeasurement.Stations.All(s=>
                s.Status==CaliperStationStatus.InsufficientCoverage && s.Profile.GetGrayLevel(20)==null),
                "Source data from outside the declared local extent supplied a phantom scan.");
            RequireThrows<ArgumentOutOfRangeException>(()=>RotatedCaliperTool.MeasureAffine(source,new Size(0,96),origin,ax,ay,settings));
            RequireThrows<ArgumentException>(()=>RotatedCaliperTool.MeasureAffine(source,local,origin,ax,ax,settings));
            RequireThrows<ArgumentOutOfRangeException>(()=>mapped.MapToSource(new Point2d(double.NaN,1)));
            RequireThrows<OperationCanceledException>(()=>RotatedCaliperTool.MeasureAffine(source,local,origin,ax,ay,settings,false,new CancellationToken(true)));
            Require(RotatedCaliperTool.MeasureAffine(source,local,origin,ax,ay,settings).LocalMeasurement.MeasurementEstablished,
                "Affine caliper did not recover.");
        }

        private static void TestAffineEllipse()
        {
            foreach (bool reflected in new[]{false,true})
            {
                double a=reflected?-1.45:1.45,b=.25,c=.2,d=1.1;
                var origin=new Point2d(reflected?156.3:31.3,27.1);
                using var image=new Mat(190,220,MatType.CV_8UC1);
                for(int y=0;y<image.Height;y++)
                for(int x=0;x<image.Width;x++)
                {
                    double sx=x-origin.X,sy=y-origin.Y;
                    double dx=(d*sx-b*sy)/(a*d-b*c)-40.25,dy=(-c*sx+a*sy)/(a*d-b*c)-38.75;
                    double r=Math.Sqrt(dx*dx+dy*dy);
                    image.Set(y,x,(byte)Math.Round(120+85*Math.Tanh((r-19.75)/1.05)));
                }
                var p=Options(40,39,0);
                p.Shape=CaliperShape.Circle;p.Radius=20;p.StationCount=24;p.AngularPitchDegrees=15;
                p.QualityGateEnabled=true;p.MinimumPointCount=22;p.MaximumCircleGapDegrees=35;
                var mapped=RotatedCaliperTool.MeasureAffine(image,new Size(90,84),origin,new Point2d(a,c),new Point2d(b,d),p,true);
                var e=mapped.LocalMeasurement;
                Require(e.Acceptance==CaliperAcceptance.Accepted && mapped.IsReflected==reflected && e.InputImageSize==new Size(90,84),
                    "Projected ring was not accepted in local coordinates.");
                RequireApproximately(e.Circle.CenterX,40.25,.45,"Local center X error.");
                RequireApproximately(e.Circle.CenterY,38.75,.45,"Local center Y error.");
                RequireApproximately(e.Circle.Radius,19.75,.45,"Local radius error.");
                var source=mapped.MapToSource(new Point2d(e.Circle.CenterX,e.Circle.CenterY));
                RequireApproximately(source.X,origin.X+a*40.25+b*38.75,.7,"Mapped overlay center X error.");
                RequireApproximately(source.Y,origin.Y+c*40.25+d*38.75,.7,"Mapped overlay center Y error.");
                Require(e.Stations.All(s=>s.Contrast>0 && s.Profile.SampleCount==p.ScanSampleCount),"Original pixel evidence lost.");
            }
        }

        private static void TestMeasurementOnly()
        {
            var p = Options(43, 48, -90);
            CaliperMeasurementEvidence evidence;
            using (var parent = new Mat(108, 132, MatType.CV_8UC1, Scalar.All(127)))
            using (var roi = new Mat(parent, new Rect(7, 4, 96, 96)))
            using (var input = FiveGradientProfile(96, 96, 40, true))
            using (var tool = new RotatedCaliperTool())
            {
                input.CopyTo(roi);
                tool.SetProperty(p);
                tool.CaptureStationProfiles = true;
                using var normal = tool.Execute(roi);
                evidence = RotatedCaliperTool.Measure(roi, p, true);
                Require(normal.Success && evidence.Line.CenterX == normal.CaliperMeasurement.Line.CenterX
                    && evidence.UsedPointIds.SequenceEqual(normal.CaliperMeasurement.UsedPointIds), "Strided evidence changed.");
                foreach (var s in evidence.Stations)
                {
                    var baseline = normal.CaliperMeasurement.Stations[s.StationId];
                    Require(s.EdgePoint == baseline.EdgePoint && s.Contrast == baseline.Contrast
                        && s.Profile.CandidateResponseIndices.SequenceEqual(baseline.Profile.CandidateResponseIndices),
                        "Direct ROI observation differs.");
                }
                RequireThrows<ArgumentNullException>(() => RotatedCaliperTool.Measure(null, p));
                RequireThrows<ArgumentNullException>(() => RotatedCaliperTool.Measure(roi, null));
                using var rgb = new Mat(96, 96, MatType.CV_8UC3);
                RequireThrows<ArgumentException>(() => RotatedCaliperTool.Measure(rgb, p));
                RequireThrows<OperationCanceledException>(() => RotatedCaliperTool.Measure(roi, p, false, new CancellationToken(true)));
                var invalid = Options(43, 48, -90);
                invalid.ScanSampleCount = 2;
                RequireThrows<ArgumentException>(() => RotatedCaliperTool.Measure(roi, invalid));
                roi.SetTo(Scalar.All(10));
                var blank = RotatedCaliperTool.Measure(roi, p);
                Require(!blank.MeasurementEstablished && blank.Stations.Count == p.StationCount && blank.Stations.All(s => s.Profile == null),
                    "Missing data lost or prior evidence returned.");
                Require(normal.ResultImage.At<byte>(48, 45) == input.At<byte>(48, 45) && parent.At<byte>(0, 0) == 127,
                    "Normal result snapshot or ROI border changed.");
            }
            Require(evidence.Stations[0].Profile.GetGrayLevel(10).HasValue && evidence.Line != null,
                "Returned managed evidence depended on a disposed caller image.");
        }

        private static void TestLocalCandidates()
        {
            int[] gradients={24,0,0,8,32,16,0,0,0,0,16,32,8,0,0,0,12,12,0,0};
            byte[] bins=new byte[21];bins[0]=15;
            for(int i=0;i<20;i++)bins[i+1]=(byte)(bins[i]+gradients[i]);
            var settings=Options(43,48,-90);settings.MinimumContrast=10;
            foreach(bool rising in new[]{true,false})
            foreach(var mode in new[]{rising?CaliperPolarity.Rising:CaliperPolarity.Falling,CaliperPolarity.Either})
            {
                settings.Polarity=mode;
                using var m=ColumnProfile(96,96,33,bins,rising);
                var s=RotatedCaliperTool.Measure(m,settings,true).Stations[4];var profile=s.Profile;
                Require(s.Status==CaliperStationStatus.Ambiguous && !s.EdgePoint.HasValue &&
                    profile.CandidateResponseIndices.SequenceEqual(new[]{0,4,11,16,17}),"Global tie or raw schedule changed.");
                var peaks=Enumerable.Range(0,5).Select(profile.GetCandidate).ToArray();
                Require(peaks[0].LocalStatus==CaliperStationStatus.UnsupportedPeak && !peaks[0].EdgePoint.HasValue &&
                    peaks.Skip(3).All(q=>q.LocalStatus==CaliperStationStatus.FlatPeak && !q.NormalOffsetPx.HasValue),"An unresolved local peak supplied coordinates.");
                for(int i=1;i<=2;i++)
                {
                    var q=peaks[i];double delta=i==1?.1:-.1;
                    Require(q.LocalStatus==CaliperStationStatus.EdgeFound && q.SignedContrast==(rising?32:-32),"Signed local candidate was lost.");
                    RequireApproximately(q.SubpixelOffset.Value,delta,1e-12,"Wrong peak interpolation.");
                    RequireApproximately(q.NormalOffsetPx.Value,-10+q.ResponseIndex+.5+delta,1e-12,"Wrong scan coordinate.");
                    RequireApproximately(q.EdgePoint.Value.X,43+q.NormalOffsetPx.Value,1e-12,"Wrong image coordinate.");
                }
                RequireThrows<ArgumentOutOfRangeException>(()=>profile.GetCandidate(-1));
                RequireThrows<ArgumentOutOfRangeException>(()=>profile.GetCandidate(5));
            }
        }

        private static void TestCapturedProfiles()
        {
            CaliperStationProfile saved = null;
            using (var tool = new RotatedCaliperTool())
            {
                var settings = Options(43, 48, -90);
                byte[] staircase = Enumerable.Range(33, 21).Select(x => (byte)(x < 39 ? 0 : x < 48 ? 80 : 200)).ToArray();
                foreach (int flank in new[] { 1, 3 })
                foreach (bool rising in new[] { true, false })
                {
                    using var image = ColumnProfile(96, 96, 33, staircase, rising);
                    settings.ContrastWindowSamples = flank;
                    settings.Polarity = rising ? CaliperPolarity.Rising : CaliperPolarity.Falling;
                    tool.SetProperty(settings);
                    tool.CaptureStationProfiles = false;
                    using var normal = tool.Execute(image);
                    Require(normal.CaliperMeasurement.Stations.All(s => s.Profile == null), "Default path retained traces.");
                    tool.CaptureStationProfiles = true;
                    using var traced = tool.Execute(image);
                    var off = normal.CaliperMeasurement;
                    var on = traced.CaliperMeasurement;
                    Require(normal.Success && traced.Success && on.Line.CenterX == off.Line.CenterX
                        && on.UsedPointIds.SequenceEqual(off.UsedPointIds), "Capture changed selection or fit.");
                    var station = on.Stations[4];
                    saved = station.Profile;
                    Require(saved.StartOffsetPx == -10 && saved.SampleStepPx == 1 && saved.SampleCount == 21 && saved.FlankSampleCount == flank,
                        "Wrong normal scan coordinates.");
                    Require(saved.CandidateResponseIndices.SequenceEqual(new[] { 5, 14 }) && station.RawPeakPosition == 14.5,
                        "Alternative or winning peak lost.");
                    var selected=saved.GetCandidate(1);
                    Require(selected.EdgePoint==station.EdgePoint && selected.SubpixelOffset==station.SubpixelOffset &&
                        selected.SignedContrast==station.Contrast,"Selected and locally refined evidence differ.");
                    for (int i = 0; i < 21; i++)
                    {
                        double original = rising ? staircase[i] : 255 - staircase[i];
                        RequireApproximately(saved.GetGrayLevel(i).Value, original, 1e-9, "Captured source bin differs.");
                    }
                    for (int j = 0; j < 20; j++)
                    {
                        var response = saved.GetSignedResponse(j);
                        if (j < flank - 1 || j + flank >= 21) { Require(!response.HasValue, "Incomplete flank exposed."); continue; }
                        double difference = 0;
                        for (int k = 0; k < flank; k++) difference += staircase[j + 1 + k] - staircase[j - k];
                        RequireApproximately(response.Value, (rising ? 1 : -1) * difference / flank, 1e-9, "Wrong signed response.");
                    }
                }
                settings.CenterX = 3;
                tool.SetProperty(settings);
                using var blank = new Mat(96, 96, MatType.CV_8UC1, Scalar.All(17));
                using var clipped = tool.Execute(blank);
                var missing = clipped.CaliperMeasurement.Stations[4];
                Require(missing.Status == CaliperStationStatus.InsufficientCoverage && missing.Profile.GetGrayLevel(0) == null
                    && missing.Profile.GetGrayLevel(10) == 17 && missing.Profile.GetSignedResponse(10) == null
                    && missing.Profile.CandidateResponseIndices.Count == 0, "Coverage failure fabricated a response.");
                RequireThrows<ArgumentOutOfRangeException>(() => missing.Profile.GetGrayLevel(-1));
                RequireThrows<ArgumentOutOfRangeException>(() => missing.Profile.GetSignedResponse(20));
                RequireThrows<OperationCanceledException>(() => tool.Execute(blank, new CancellationToken(true)));
                Require(tool.LatestMeasurement == null, "Cancellation published earlier traces.");
                settings.CenterX = 43;
                tool.SetProperty(settings);
                using var retry = tool.Execute(blank);
                Require(retry.CaliperMeasurement.Stations[4].Profile.GetSignedResponse(10) == 0, "A valid flat response was lost on retry.");
            }
            Require(saved.GetSignedResponse(14) == -120, "Trace changed after subsequent execution and disposal.");
        }

        private static void TestProfileWindowShapes()
        {
            using Mat circle = CircleStep(148, 132, 67, 58, 21);
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty options = Options(67, 58, 0);
            options.Shape = CaliperShape.Circle; options.Radius = 21; options.StationCount = 4; options.AngularPitchDegrees = 90;
            options.ScanLength = 12; options.ScanSampleCount = 13; options.TangentWidth = 0; options.TangentSampleCount = 1;
            options.ContrastWindowSamples = 3; options.QualityGateEnabled = true; options.MinimumPointCount = 4;
            options.MinimumCircleCoverageDegrees = 269; options.MaximumCircleGapDegrees = 91;
            tool.SetProperty(options);
            using VisionToolResult measured = tool.Execute(circle);
            var e = measured.CaliperMeasurement;
            Require(measured.Success && e.Acceptance == CaliperAcceptance.Accepted && e.UsedPointIds.Count == 4,
                "All four independently authored radial transitions must support the circle.");
            RequireApproximately(e.Circle.CenterX, 67, 1e-9, "Wrong circle center X.");
            RequireApproximately(e.Circle.CenterY, 58, 1e-9, "Wrong circle center Y.");
            // The first bright cardinal pixel is at radius 21; the profile step is halfway from radius 20 to 21.
            RequireApproximately(e.Circle.Radius, 20.5, 1e-9, "Radial step geometry must survive the wider contrast window.");
            CheckPeakSelection(3);
        }

        private static void TestProfileWindowBoundaries()
        {
            var pipeline = new VisionPipeline { SchemaVersion = 2 };
            var step = new VisionPipelineStep { ToolType = "rotatedCaliper" };
            pipeline.Steps.Add(step);
            foreach (int window in new[] { 1, 3 })
            {
                if (window == 3) step.Parameters[nameof(RotatedCaliperToolProperty.ContrastWindowSamples)] = "3";
                var restored = VisionPipelineSerializer.Deserialize(VisionPipelineSerializer.Serialize(pipeline));
                using var restoredTool = (RotatedCaliperTool)VisionPipelineToolFactory.Create(restored.Steps.Single());
                Require(restoredTool.property.ContrastWindowSamples == window && restoredTool.LatestMeasurement == null, "Missing/default and explicit windows must restore without execution.");
            }

            CheckDisconnectedProfile(3);
            using Mat source = LineStep(96, 96, 1, 0, 41);
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty options = Options(44, 48, -90);
            options.TangentWidth = 0; options.TangentSampleCount = 1; options.ScanLength = 12; options.ScanSampleCount = 13;
            options.ContrastWindowSamples = 3;
            tool.SetProperty(options);
            using (var truncated = tool.Execute(source))
                Require(!truncated.Success && truncated.CaliperMeasurement.Stations.All(s => s.Status == CaliperStationStatus.UnsupportedPeak && !s.EdgePoint.HasValue),
                    "The split at j=2 has six observed flank bins but no full response to its left for interpolation.");

            options.CenterX = 40.5; options.ScanLength = 7; options.ScanSampleCount = 8;
            foreach (int invalid in new[] { 0, 4, int.MaxValue })
            {
                options.ContrastWindowSamples = invalid;
                tool.SetProperty(options);
                using var rejected = tool.Execute(source);
                Require(!rejected.Success && rejected.ErrorCode == VisionToolErrorCode.InvalidParameter && rejected.CaliperMeasurement == null,
                    "Invalid flank counts must fail before sampling.");
            }
            options.ContrastWindowSamples = 3;
            tool.SetProperty(options);
            RequireThrows<OperationCanceledException>(() => tool.Execute(source, new CancellationToken(true)));
            Require(tool.LatestMeasurement == null, "Canceled profile inspection cannot publish a previous fit.");
            using var recovered = tool.Execute(source);
            Require(recovered.Success, "The minimum eight-bin profile must recover with three bins per flank.");
            RequireApproximately(recovered.CaliperMeasurement.Line.CenterX, 40.5, 1e-9, "Wrong width-window boundary location after recovery.");
        }

        private static void TestPeakSelection() => CheckPeakSelection(1);

        private static void CheckPeakSelection(int window)
        {
            using Mat image = new Mat(96, 96, MatType.CV_8UC1, Scalar.All(0));
            for (int y = 0; y < 96; y++)
            for (int x = 0; x < 96; x++)
                image.Set(y, x, (byte)(x >= 40 && x < 44 || x >= 48 ? 220 : 0));
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty options = Options(45, 48, -90);
            options.ContrastWindowSamples = window;
            options.TangentWidth = 0; options.TangentSampleCount = 1;
            options.Selection = CaliperSelection.Strongest;
            tool.SetProperty(options);
            using (VisionToolResult tied = tool.Execute(image))
                Require(tied.CaliperMeasurement.Stations.All(x => x.Status == CaliperStationStatus.Ambiguous), "Equal strongest peaks must be explicit ambiguity.");
            options.Selection = CaliperSelection.First; tool.SetProperty(options);
            using (VisionToolResult first = tool.Execute(image))
            {
                Require(first.Success, "First peak must be selectable.");
                RequireApproximately(first.CaliperMeasurement.Stations[0].EdgePoint.Value.X, 39.5, 1e-9, "First rising edge differs.");
            }
            options.Selection = CaliperSelection.Last; tool.SetProperty(options);
            using (VisionToolResult last = tool.Execute(image))
            {
                Require(last.Success, "Last peak must be selectable.");
                RequireApproximately(last.CaliperMeasurement.Stations[0].EdgePoint.Value.X, 47.5, 1e-9, "Last rising edge differs.");
            }
        }

        private static void TestInputBoundaries()
        {
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            tool.SetProperty(Options(48, 48, 0));
            using Mat blank = new Mat(96, 96, MatType.CV_8UC1, Scalar.All(0));
            using (VisionToolResult result = tool.Execute(blank))
                Require(!result.Success, "Blank image must not establish a line.");
            using Mat noise = new Mat(96, 96, MatType.CV_8UC1);
            for (int y = 0; y < 96; y++)
            for (int x = 0; x < 96; x++) noise.Set(y, x, (byte)(120 + ((x * 17 + y * 31) % 2)));
            using (VisionToolResult result = tool.Execute(noise))
                Require(!result.Success, "Noise with a one-level range must stay below the declared contrast threshold of five.");
            using Mat highDepth = new Mat(96, 96, MatType.CV_16UC1, Scalar.All(0));
            using (VisionToolResult result = tool.Execute(highDepth))
                Require(!result.Success, "16-bit input must be rejected, not implicitly converted.");
            using Mat parent = LineStep(104, 104, 0, 1, 52);
            using Mat roi = parent.SubMat(new Rect(4, 4, 96, 96));
            using Mat clone = roi.Clone();
            Require(!roi.IsContinuous(), "Fixture must exercise padded rows.");
            using VisionToolResult padded = tool.Execute(roi);
            using VisionToolResult contiguous = tool.Execute(clone);
            Require(padded.Success && contiguous.Success, "Both valid views must fit.");
            RequireApproximately(padded.CaliperMeasurement.Line.SignedDistance, contiguous.CaliperMeasurement.Line.SignedDistance, 1e-9, "Stride changed line geometry.");
        }

        private static void TestClipping()
        {
            using Mat image = LineStep(64, 64, 0, 1, 5);
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty options = Options(32, 2, 0);
            options.ScanLength = 20;
            tool.SetProperty(options);
            using VisionToolResult result = tool.Execute(image);
            Require(result.CaliperMeasurement != null, "Clipped sample must retain diagnostic stations.");
            Require(result.CaliperMeasurement.Stations.All(s => s.ValidSamples < s.ExpectedSamples), "Out-of-image bilinear neighbors must not count as observations.");
        }

        private static void TestInvalidBinBridge() => CheckDisconnectedProfile(1);

        private static void CheckDisconnectedProfile(int window)
        {
            // Independent geometry: x = 32 + q*(a+t+offset), y = 1.5 + q*(a-t-offset).
            // Four-neighbor sampling requires 0 <= x < 63 and 0 <= y < 3.
            // With t=-20,+20 and station offsets -0.05,+0.05, exactly the two
            // disconnected scan-index bands [-22..-18] and [18..22] are valid.
            // Each band is constant: respectively 10 and 220. Compressing away
            // invalid bins would create an artificial 210-contrast interior peak.
            double q = 1 / Math.Sqrt(2);
            int[] expected = { -22, -21, -20, -19, -18, 18, 19, 20, 21, 22 };
            foreach (double offset in new[] { -0.05, 0.05 })
            {
                List<int> bins = new List<int>();
                int validSamples = 0;
                for (int a = -30; a <= 30; a++)
                {
                    int validAtBin = 0;
                    foreach (double t in new[] { -20.0, 20.0 })
                    {
                        double x = 32 + q * (a + t + offset);
                        double y = 1.5 + q * (a - t - offset);
                        if (x >= 0 && x < 63 && y >= 0 && y < 3)
                        {
                            validAtBin++; validSamples++;
                            Require(a < 0 ? x < 31 : x >= 32, "Independent fixture must be constant across each valid band.");
                        }
                    }
                    if (validAtBin > 0) bins.Add(a);
                }
                Require(bins.SequenceEqual(expected) && validSamples == 10, "Analytic support no longer matches the authored 10-bin oracle.");
            }

            using Mat image = new Mat(4, 64, MatType.CV_8UC1);
            for (int y = 0; y < 4; y++)
            for (int x = 0; x < 64; x++) image.Set(y, x, (byte)(x < 32 ? 10 : 220));
            RotatedCaliperToolProperty options = Options(32, 1.5, -45);
            options.ContrastWindowSamples = window;
            options.StationCount = 2; options.StationPitch = 0.1;
            options.ScanLength = 60; options.ScanSampleCount = 61;
            options.TangentWidth = 40; options.TangentSampleCount = 2;
            options.MinimumTangentCoverage = 0.5; options.MinimumProfileCoverage = 0.1;
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            tool.SetProperty(options);
            using VisionToolResult result = tool.Execute(image);
            Require(!result.Success && result.CaliperMeasurement != null, "Disconnected constant bands must not produce geometry.");
            Require(result.CaliperMeasurement.Stations.Count == 2, "Both station observations must be retained.");
            foreach (CaliperStationEvidence station in result.CaliperMeasurement.Stations)
            {
                Require(station.ExpectedSamples == 122 && station.ValidSamples == 10 && station.ValidProfileBins == 10,
                    "Valid support must match the independent four-neighbor oracle.");
                Require(station.Status == CaliperStationStatus.NoEdge && !station.EdgePoint.HasValue,
                    "Missing bins must never be bridged into a spurious edge.");
            }
        }
        private static void TestProfileCoverage()
        {
            // y(j)=-1.5+j. Bilinear four-neighbor support is 0<=y<9;
            // integer bins j=2..10 are therefore exactly 9 of 21.
            using Mat image = new Mat(10, 64, MatType.CV_8UC1);
            for (int y = 0; y < 10; y++)
            for (int x = 0; x < 64; x++)
                image.Set(y, x, (byte)Math.Round(20 + 100 * (1 + Math.Tanh(y - 4.25))));
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty p = Options(26, 8.5, 0);
            p.StationCount = 4; p.StationPitch = 4; p.ScanLength = 20; p.ScanSampleCount = 21;
            p.TangentWidth = 0; p.TangentSampleCount = 1;
            p.QualityGateEnabled = true; p.MinimumPointCount = 4; p.MaximumRmsResidual = 0.001; p.MaximumResidual = 0.001;
            RequireApproximately(p.MinimumProfileCoverage, 1, 0, "Default coverage must require the full normal profile.");
            tool.SetProperty(p);
            using (VisionToolResult strict = tool.Execute(image))
            {
                Require(!strict.Success && !strict.CaliperMeasurement.MeasurementEstablished, "Incomplete default profile must not establish geometry.");
                Require(strict.CaliperMeasurement.Stations.All(st => st.ExpectedSamples == 21 && st.ValidSamples == 9
                    && st.ValidProfileBins == 9 && st.Status == CaliperStationStatus.InsufficientCoverage && !st.EdgePoint.HasValue),
                    "Default profile gate must reject each 9/21 station before peak selection.");
            }
            p.MinimumProfileCoverage = 0.4; tool.SetProperty(p);
            using (VisionToolResult partial = tool.Execute(image))
            {
                Require(partial.Success && partial.CaliperMeasurement.Acceptance == CaliperAcceptance.Accepted,
                    "Explicit 0.4 profile policy must allow 9/21 coverage and quality evaluation.");
                Require(partial.CaliperMeasurement.Stations.All(st => st.ValidProfileBins == 9 && st.EdgePoint.HasValue),
                    "Partial coverage evidence must preserve the nine valid bins.");
                RequireApproximately(partial.CaliperMeasurement.Line.CenterY, 4.25, 0.1, "Synthetic sigmoid edge differs by more than the declared sampling approximation.");
            }
        }
        private static void TestCircles()
        {
            using Mat image = CircleStep(160, 160, 80, 80, 30);
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty options = Options(80, 80, 0);
            options.Shape = CaliperShape.Circle; options.Radius = 30; options.StationCount = 24;
            options.StartAngleDegrees = 0; options.AngularPitchDegrees = 15;
            options.ScanLength = 12; options.ScanSampleCount = 13;
            options.TangentWidth = 0; options.TangentSampleCount = 1;
            tool.SetProperty(options);
            using (VisionToolResult result = tool.Execute(image))
            {
                CaliperMeasurementEvidence e = result.CaliperMeasurement;
                Require(result.Success && e.Circle != null && e.Acceptance == CaliperAcceptance.NotEvaluated, "Full circle must fit without assuming quality.");
                RequireApproximately(e.Circle.CenterX, 80, 1.5, "Circle center X exceeds raster bound.");
                RequireApproximately(e.Circle.CenterY, 80, 1.5, "Circle center Y exceeds raster bound.");
                RequireApproximately(e.Circle.Radius, 30, 1.5, "Circle radius exceeds raster bound.");
                Require(e.UsedPointIds.Count == 24, "Every authored circle station must contribute.");
                RequireApproximately(e.CircleCoverageDegrees.Value, 345, 1, "Full-circle coverage differs from the 15 degree station spacing.");
                RequireApproximately(e.MaximumCircleGapDegrees.Value, 15, 1, "Full-circle gap differs from the 15 degree station spacing.");
            }
            // At the four cardinal directions the exact pixel step, sampled at half-pixel
            // intervals, produces equal adjacent derivative maxima. Those four stations
            // are rejected as FlatPeak; 15-degree spacing then leaves a 30-degree gap.
            options.ScanSampleCount = 25;
            options.QualityGateEnabled = true; options.MinimumPointCount = 21;
            tool.SetProperty(options);
            using (VisionToolResult flat = tool.Execute(image))
            {
                CaliperMeasurementEvidence e = flat.CaliperMeasurement;
                Require(flat.Success && e.Acceptance == CaliperAcceptance.Rejected, "Flat cardinal peaks must count against the explicit point gate.");
                Require(e.Stations.Where(st => st.StationId % 6 == 0).All(st => st.Status == CaliperStationStatus.FlatPeak), "Cardinal half-pixel plateaus must be reported.");
                Require(e.UsedPointIds.Count == 20, "Exactly four cardinal stations must be rejected.");
                RequireApproximately(e.CircleCoverageDegrees.Value, 330, 1e-8, "Coverage must reflect cardinal gaps.");
                RequireApproximately(e.MaximumCircleGapDegrees.Value, 30, 1e-8, "Maximum gap must reflect cardinal gaps.");
            }
            options.ScanSampleCount = 13;
            options.StationCount = 8; options.AngularPitchDegrees = 15;
            options.QualityGateEnabled = true; options.MinimumPointCount = 3;
            options.MinimumCircleCoverageDegrees = 120; options.MaximumCircleGapDegrees = 240;
            tool.SetProperty(options);
            using (VisionToolResult partial = tool.Execute(image))
            {
                CaliperMeasurementEvidence e = partial.CaliperMeasurement;
                Require(partial.Success && e.Acceptance == CaliperAcceptance.Rejected, "Partial arc must retain geometry but fail declared support gate.");
                // One-pixel raster position uncertainty at radius 30 gives under 3 degrees
                // per endpoint, hence at most 6 degrees combined angular error.
                RequireApproximately(e.CircleCoverageDegrees.Value, 105, 6, "Partial-arc coverage differs from authored 105 degrees.");
                RequireApproximately(e.MaximumCircleGapDegrees.Value, 255, 6, "Partial-arc gap differs from authored 255 degrees.");
                RequireFailedLimits(e,
                    ("CircleCoverage", e.CircleCoverageDegrees.Value, "<", "MinimumCircleCoverageDegrees", 120, "deg"),
                    ("MaximumCircleGap", e.MaximumCircleGapDegrees.Value, ">", "MaximumCircleGapDegrees", 240, "deg"));
            }
            options.StationCount = 3; options.AngularPitchDegrees = 45;
            options.MinimumPointCount = 4; options.MinimumCircleCoverageDegrees = 0; options.MaximumCircleGapDegrees = 360;
            tool.SetProperty(options);
            using (VisionToolResult three = tool.Execute(image))
            {
                Require(three.Success && three.CaliperMeasurement.Acceptance == CaliperAcceptance.Rejected, "Geometrically solvable three-point circle must not bypass point-count quality.");
                RequireFailedLimits(three.CaliperMeasurement, ("UsedPointCount", 3, "<", "MinimumPointCount", 4, "points"));
            }
            options.StationCount = 24; options.AngularPitchDegrees = 15;
            options.ScanSampleCount = 13;
            options.QualityGateEnabled = true; options.MinimumPointCount = 25;
            tool.SetProperty(options);
            using (VisionToolResult rejected = tool.Execute(image))
                {
                Require(rejected.Success && rejected.CaliperMeasurement.Acceptance == CaliperAcceptance.Rejected, "Quality rejection must retain successful geometry.");
                HostOutcome outcome = HostOutcome.Caliper(rejected, rejected.CaliperMeasurement);
                Require(outcome.Execution == "Completed" && outcome.MeasurementEstablished && outcome.Decision == "Fail", "Host must preserve measured quality failure.");
            }
        }

        private static void TestQualityReasons()
        {
            using Mat image = CircleStep(160, 160, 80, 80, 30);
            using var tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty p = Options(80, 80, 0);
            p.Shape = CaliperShape.Circle; p.Radius = 30; p.StationCount = 24; p.AngularPitchDegrees = 15;
            p.ScanLength = 12; p.ScanSampleCount = 13; p.TangentWidth = 0; p.TangentSampleCount = 1;
            var fit = RotatedCaliperTool.Measure(image, p);
            Require(fit.MeasurementEstablished && fit.Reason == string.Empty && fit.Acceptance == CaliperAcceptance.NotEvaluated,
                "The disabled gate must retain its original reason and fit.");
            double rms = fit.RmsResidual.Value, max = fit.MaxResidual.Value;
            double coverage = fit.CircleCoverageDegrees.Value, gap = fit.MaximumCircleGapDegrees.Value;
            Require(rms > 0 && max > 0 && coverage < 360 && gap > 0, "Fixture must allow independent stricter bounds.");
            p.QualityGateEnabled = true;
            p.MinimumPointCount = fit.UsedPointIds.Count;
            p.MaximumRmsResidual = rms; p.MaximumResidual = max;
            p.MinimumCircleCoverageDegrees = coverage; p.MaximumCircleGapDegrees = gap;

            void RequireSameFit(CaliperMeasurementEvidence actual)
            {
                Require(actual.UsedPointIds.SequenceEqual(fit.UsedPointIds) && actual.Circle.CenterX == fit.Circle.CenterX
                    && actual.Circle.CenterY == fit.Circle.CenterY && actual.Circle.Radius == fit.Circle.Radius
                    && actual.RmsResidual == rms && actual.MaxResidual == max && actual.CircleCoverageDegrees == coverage
                    && actual.MaximumCircleGapDegrees == gap, "Diagnostic limits changed the fit or retained support.");
            }

            void AcceptEqualLimits()
            {
                tool.SetProperty(p);
                using var result = tool.Execute(image);
                Require(result.Success && result.CaliperMeasurement.Acceptance == CaliperAcceptance.Accepted
                    && result.CaliperMeasurement.Reason == string.Empty, "Exact limits, including retained count, must pass.");
                RequireSameFit(result.CaliperMeasurement);
            }

            void Reject(params (string Name, double Actual, string Comparison, string Limit, double Bound, string Unit)[] limits)
            {
                tool.SetProperty(p);
                using var result = tool.Execute(image);
                Require(result.Success, "A quality failure must retain successful execution and geometry.");
                RequireSameFit(result.CaliperMeasurement);
                RequireFailedLimits(result.CaliperMeasurement, limits);
            }

            var rmsFailure = ("RmsResidual", rms, ">", "MaximumRmsResidual", Math.BitDecrement(rms), "px");
            var maxFailure = ("MaxResidual", max, ">", "MaximumResidual", Math.BitDecrement(max), "px");
            CultureInfo culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                AcceptEqualLimits();
                p.MaximumRmsResidual = rmsFailure.Item5;
                Reject(rmsFailure);
                p.MaximumRmsResidual = rms; p.MaximumResidual = maxFailure.Item5;
                Reject(maxFailure);
                p.MaximumRmsResidual = rmsFailure.Item5;
                Reject(rmsFailure, maxFailure);
                p.MaximumRmsResidual = rms; p.MaximumResidual = max;
                p.MinimumCircleCoverageDegrees = Math.BitIncrement(coverage);
                Reject(("CircleCoverage", coverage, "<", "MinimumCircleCoverageDegrees", p.MinimumCircleCoverageDegrees, "deg"));
                p.MinimumCircleCoverageDegrees = coverage; p.MaximumCircleGapDegrees = Math.BitDecrement(gap);
                Reject(("MaximumCircleGap", gap, ">", "MaximumCircleGapDegrees", p.MaximumCircleGapDegrees, "deg"));
                p.MaximumCircleGapDegrees = gap;
                AcceptEqualLimits();

                using Mat line = LineStep(160, 160, 0, 1, 80);
                var lineSettings = Options(80, 80, 0);
                lineSettings.QualityGateEnabled = true; lineSettings.MinimumPointCount = lineSettings.StationCount + 1;
                var lineFit = RotatedCaliperTool.Measure(line, lineSettings);
                Require(lineFit.Line != null && !lineFit.CircleCoverageDegrees.HasValue && !lineFit.MaximumCircleGapDegrees.HasValue,
                    "A fitted line has no angular quality operands.");
                RequireFailedLimits(lineFit, ("UsedPointCount", lineFit.UsedPointIds.Count, "<", "MinimumPointCount", lineSettings.MinimumPointCount, "points"));

                using Mat flat = new Mat(160, 160, MatType.CV_8UC1, Scalar.All(80));
                var absent = RotatedCaliperTool.Measure(flat, p);
                Require(!absent.MeasurementEstablished && absent.Acceptance == CaliperAcceptance.NotEvaluated
                    && absent.Reason == "Insufficient or ill-conditioned edge geometry.", "Station-only evidence keeps the original fit failure reason.");
            }
            finally { CultureInfo.CurrentCulture = culture; }
        }

        private static void RequireFailedLimits(CaliperMeasurementEvidence evidence,
            params (string Name, double Actual, string Comparison, string Limit, double Bound, string Unit)[] limits)
        {
            Require(evidence.Acceptance == CaliperAcceptance.Rejected, "Only a rejected quality gate emits failed limits.");
            string[] clauses = evidence.Reason.Split(". ", StringSplitOptions.None);
            Require(clauses.Length == limits.Length + 1 && clauses[0] == "Fit rejected" && evidence.Reason.EndsWith('.'),
                "Only failed clauses must appear in stable order: " + evidence.Reason);
            for (int i = 0; i < limits.Length; i++)
            {
                var expected = limits[i];
                string[] tokens = clauses[i + 1].TrimEnd('.').Split(' ');
                Require(tokens.Length == 7 && tokens[0] == expected.Name && tokens[2] == expected.Unit
                    && tokens[3] == expected.Comparison && tokens[4] == expected.Limit && tokens[6] == expected.Unit,
                    "Wrong observed measurement, comparison, limit, or unit: " + clauses[i + 1]);
                double actual = double.Parse(tokens[1], NumberStyles.Float, CultureInfo.InvariantCulture);
                double bound = double.Parse(tokens[5], NumberStyles.Float, CultureInfo.InvariantCulture);
                Require(BitConverter.DoubleToInt64Bits(actual) == BitConverter.DoubleToInt64Bits(expected.Actual)
                    && BitConverter.DoubleToInt64Bits(bound) == BitConverter.DoubleToInt64Bits(expected.Bound)
                    && (expected.Comparison == "<" ? actual < bound : actual > bound), "Display must round-trip the distinct failed operands.");
            }
        }

        private static void TestDiagnosticOverlays()
        {
            foreach (bool circle in new[] { false, true })
            {
                using Mat source = circle ? CircleStep(160, 160, 80, 80, 30) : LineStep(160, 160, 0, 1, 80);
                using Mat blank = new Mat(160, 160, MatType.CV_8UC1, Scalar.All(0));
                using RotatedCaliperTool tool = new RotatedCaliperTool();
                RotatedCaliperToolProperty options = Options(80, 80, 0);
                if (circle) { options.Shape = CaliperShape.Circle; options.Radius = 30; options.StationCount = 24; options.AngularPitchDegrees = 15; options.ScanLength = 12; options.ScanSampleCount = 25; options.TangentWidth = 0; options.TangentSampleCount = 1; }
                tool.SetProperty(options);
                using VisionToolResult normal = tool.Execute(source);
                tool.UseDiagnosticOverlays = true;
                using VisionToolResult diagnostics = tool.Execute(source);
                Require(normal.Success && diagnostics.Success && normal.CaliperMeasurement.Acceptance == diagnostics.CaliperMeasurement.Acceptance, "Overlay visibility changed geometry/acceptance.");
                foreach (string metric in normal.Metrics.Keys.Where(key => key != "Caliper.SamplingFitMilliseconds")) RequireApproximately(diagnostics.Metrics[metric], normal.Metrics[metric], 0, "Overlay changed a measurement metric: " + metric);
                Require(diagnostics.Metrics["Caliper.SamplingFitMilliseconds"] >= 0 && double.IsFinite(diagnostics.Metrics["Caliper.SamplingFitMilliseconds"]), "Sampling/fit timing must remain observational.");
                Require(normal.Overlays.Count == 1 && diagnostics.Overlays[0].Points.SequenceEqual(normal.Overlays[0].Points), "The default observed-point overlay must remain compatible.");
                foreach (CaliperStationEvidence station in diagnostics.CaliperMeasurement.Stations)
                {
                    VisionToolOverlay overlay = diagnostics.Overlays.Single(o => o.Label.StartsWith("Caliper station " + station.StationId + ":", StringComparison.Ordinal));
                    Point2d expected = station.EdgePoint ?? station.StationCenter;
                    RequireApproximately(overlay.Center.X, expected.X, .00001, "Station overlay changed source-pixel X.");
                    RequireApproximately(overlay.Center.Y, expected.Y, .00001, "Station overlay changed source-pixel Y.");
                    string state = diagnostics.CaliperMeasurement.UsedPointIds.Contains(station.StationId) ? "used" : station.Status.ToString();
                    Require(overlay.Label.Contains(": " + state + " /"), "Station diagnostic lost its evidence status.");
                }
                if (circle)
                {
                    CaliperCircleGeometry fitted = diagnostics.CaliperMeasurement.Circle;
                    VisionToolOverlay[] contour = diagnostics.Overlays.Where(o => o.Label.StartsWith("Caliper fitted circle /", StringComparison.Ordinal)).ToArray();
                    Require(contour.Length == 64, "Circle display must use existing Line primitives.");
                    foreach (VisionToolOverlay segment in contour) RequireApproximately(Math.Sqrt(Math.Pow(segment.Start.X - fitted.CenterX, 2) + Math.Pow(segment.Start.Y - fitted.CenterY, 2)), fitted.Radius, .00002, "Circle segment left the fitted radius.");
                    Require(diagnostics.Overlays.Any(o => o.Label.Contains("FlatPeak")), "Failed circle stations must be distinguishable.");
                }
                else Require(diagnostics.Overlays.Count(o => o.Kind == VisionToolOverlayKind.Line && o.Label.StartsWith("Caliper fitted line", StringComparison.Ordinal)) == 1, "Line geometry must have one finite display extent.");
                using VisionToolResult missing = tool.Execute(blank);
                Require(!missing.Success && !missing.Overlays.Any(o => o.Label.StartsWith("Caliper fitted", StringComparison.Ordinal)) && missing.Overlays.Any(o => o.Label.Contains("NoEdge")), "Failed stations cannot display stale fitted geometry.");
                Require(diagnostics.Overlays[0].Points.SequenceEqual(normal.Overlays[0].Points), "Later execution mutated retained diagnostic points.");
            }
        }

        private static void TestOutlier()
        {
            using Mat source = new Mat(96, 96, MatType.CV_8UC1, Scalar.All(0));
            for (int y = 0; y < 96; y++)
            for (int x = 0; x < 96; x++)
            {
                int boundary = x >= 47 && x <= 49 ? 54 : 48;
                source.Set(y, x, (byte)(y >= boundary ? 255 : 0));
            }
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty options = Options(48, 48, 0);
            options.StationPitch = 5; options.TangentWidth = 0; options.TangentSampleCount = 1;
            options.OutlierRemovalEnabled = false; tool.SetProperty(options);
            using (VisionToolResult all = tool.Execute(source))
                Require(all.Success && all.CaliperMeasurement.ExcludedPointIds.Count == 0, "Default fit must not silently trim outliers.");
            options.OutlierRemovalEnabled = true; options.OutlierResidualCutoff = 1; options.MaximumOutlierIterations = 1;
            tool.UseDiagnosticOverlays = true;
            tool.SetProperty(options);
            using (VisionToolResult trimmed = tool.Execute(source))
            {
                Require(trimmed.Success && trimmed.CaliperMeasurement.ExcludedPointIds.Count == 1 && trimmed.CaliperMeasurement.ExcludedPointIds[0] == 4, "One declared central outlier must be removed.");
                Require(trimmed.CaliperMeasurement.UsedPointIds.Count == 8, "One-iteration cap must remove exactly one point.");
                Require(trimmed.Overlays.Single(o => o.Label.StartsWith("Caliper station 4:", StringComparison.Ordinal)).Label.Contains(": excluded /"), "Excluded point must refer to the original evidence ID.");
                RequireApproximately(trimmed.CaliperMeasurement.Line.CenterY, 47.5, 1e-9, "Refit must follow the eight authored inlier edges.");
            }
        }

        private static void TestEqualOutliers()
        {
            using Mat source = new Mat(96, 96, MatType.CV_8UC1, Scalar.All(0));
            for (int y = 0; y < 96; y++)
            for (int x = 0; x < 96; x++)
            {
                int boundary = Math.Abs(x - 33) <= 1 || Math.Abs(x - 63) <= 1 ? 54 : 48;
                source.Set(y, x, (byte)(y >= boundary ? 255 : 0));
            }
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            RotatedCaliperToolProperty p = Options(48, 48, 0);
            p.StationPitch = 5; p.TangentWidth = 0; p.TangentSampleCount = 1;
            p.OutlierRemovalEnabled = true; p.OutlierResidualCutoff = 1; p.MaximumOutlierIterations = 0;
            tool.SetProperty(p);
            using (VisionToolResult none = tool.Execute(source))
                Require(none.Success && none.CaliperMeasurement.ExcludedPointIds.Count == 0, "Zero refit cap must remove no point.");
            p.MaximumOutlierIterations = 1; tool.SetProperty(p);
            using (VisionToolResult one = tool.Execute(source))
                Require(one.Success && one.CaliperMeasurement.ExcludedPointIds.Count == 1 && one.CaliperMeasurement.ExcludedPointIds[0] == 1, "Equal residuals must remove lowest station ID first.");
            p.AngleDegrees = 180; p.Polarity = CaliperPolarity.Falling; tool.SetProperty(p);
            using (VisionToolResult reversed = tool.Execute(source))
                Require(reversed.Success && reversed.CaliperMeasurement.ExcludedPointIds.Count == 1 && reversed.CaliperMeasurement.ExcludedPointIds[0] == 1, "Reverse station order must apply the same lowest-ID policy.");
        }
        private static void TestFactory()
        {
            RotatedCaliperToolProperty original = Options(48, 48, 0);
            using RotatedCaliperTool direct = new RotatedCaliperTool();
            direct.SetProperty(original);
            original.CenterX = 12;
            RequireApproximately(direct.property.CenterX, 48, 0, "SetProperty must defensively clone settings.");
            VisionPipeline pipeline = new VisionPipeline();
            VisionPipelineStep step = new VisionPipelineStep { ToolType = "rotatedCaliper" };
            step.Parameters[nameof(RotatedCaliperToolProperty.CenterX)] = "48";
            step.Parameters[nameof(RotatedCaliperToolProperty.Shape)] = "Line";
            pipeline.Steps.Add(step);
            foreach (int schema in new[] { 1, 2 })
            {
                pipeline.SchemaVersion = schema;
                VisionPipeline roundTrip = VisionPipelineSerializer.Deserialize(VisionPipelineSerializer.Serialize(pipeline));
                Require(roundTrip.SchemaVersion == schema, "Schema version must survive round trip.");
                using RotatedCaliperTool factory = (RotatedCaliperTool)VisionPipelineToolFactory.Create(roundTrip.Steps[0]);
                RequireApproximately(factory.property.CenterX, 48, 0, "Factory settings must survive XML round trip.");
                Require(factory.LatestMeasurement == null, "Creating or restoring settings must not execute inspection.");
            }
            step.ToolType = "RotatedCaliperTool";
            using RotatedCaliperTool alias = (RotatedCaliperTool)VisionPipelineToolFactory.Create(step);
            Require(alias.LatestMeasurement == null, "Alias construction must not inspect.");
        }
        private static void TestQualityPipeline()
        {
            using Mat circle = CircleStep(160, 160, 80, 80, 30);
            using Mat blank = new Mat(160, 160, MatType.CV_8UC1, Scalar.All(0));
            string recipe = System.IO.Path.Combine(AppContext.BaseDirectory, "caliper-quality.pipeline.xml");
            VisionPipeline pipeline = VisionPipelineSerializer.Deserialize(System.IO.File.ReadAllText(recipe));
            VisionPipelineStep step = pipeline.Steps.Single();
            Require(step.UseAcceptance && step.AcceptanceMetricName == "Caliper.QualityAccepted" && step.AcceptanceMetricMinimum == 1, "The shipped opt-in example must require evaluated quality.");
            foreach (int schema in new[] { 1, 2 })
            foreach (string state in new[] { "Accepted", "Rejected", "NotEvaluated", "NoEdge", "Legacy" })
            {
                pipeline.SchemaVersion = schema;
                step.Parameters["QualityGateEnabled"] = state == "NotEvaluated" || state == "Legacy" ? "false" : "true";
                step.Parameters["MinimumPointCount"] = state == "Rejected" ? "25" : "24";
                step.UseAcceptance = state != "Legacy";
                VisionPipeline restored = VisionPipelineSerializer.Deserialize(VisionPipelineSerializer.Serialize(pipeline));
                using VisionPipelineContext context = new VisionPipelineContext();
                context.SetLayer("Source", state == "NoEdge" ? blank : circle);
                using VisionPipelineRunResult run = new VisionPipelineRuntime().Run(restored, context);
                VisionToolResult result = run.StepResults.Single().ToolResult;
                Require(result.Success == (state != "NoEdge"), "Tool.Success continues to describe geometric solvability.");
                Require(run.Success == (state == "Accepted" || state == "Legacy"), "Pipeline must require an evaluated accepted metric only when opted in: " + state);
                if (state == "Accepted" || state == "Rejected") Require(result.Metrics["Caliper.QualityAccepted"] == (state == "Accepted" ? 1D : 0D), "Evaluated quality metric differs.");
                else Require(!result.Metrics.ContainsKey("Caliper.QualityAccepted"), "Unevaluated quality cannot publish a false measurement.");
                if (result.Success)
                {
                    RequireApproximately(result.Metrics["Caliper.RadiusPx"], 30, 1.5, "Radius metric must retain source-pixel units.");
                    RequireApproximately(result.Metrics["Caliper.DiameterPx"], result.Metrics["Caliper.RadiusPx"] * 2, 0, "Diameter metric must match established radius.");
                    RequireApproximately(result.Metrics["Caliper.CircleCoverageDegrees"], 345, 1, "Coverage remains 360 minus the maximum station gap.");
                }
                else Require(!result.Metrics.ContainsKey("Caliper.RadiusPx") && !result.Metrics.ContainsKey("Caliper.DiameterPx"), "Failed geometry must not invent zero dimensions.");
            }
        }

        private static bool FitPoints(CaliperShape shape, Point2d[] points, out CaliperLineGeometry line, out CaliperCircleGeometry circle)
        {
            var stations = new List<CaliperStationEvidence>();
            for (int i = 0; i < points.Length; i++)
            {
                stations.Add(new CaliperStationEvidence(i, points[i], new Point2d(0, 1), 1, 1, 1,
                    CaliperStationStatus.EdgeFound, point: points[i]));
            }
            return RotatedCaliperTool.TryFit(stations, shape, new RotatedCaliperToolProperty().ConditioningEpsilon,
                out line, out circle, out _);
        }

        private static void TestFitBoundaries()
        {
            const double x = 1000000000000, y = 2000000000000;
            Point2d[] vertical = { new Point2d(x, y), new Point2d(x, y + 10), new Point2d(x, y + 20) };
            Require(FitPoints(CaliperShape.Line, vertical, out CaliperLineGeometry line, out _), "Translated vertical line must remain solvable.");
            RequireApproximately(Math.Abs(line.NormalX), 1, 1e-12, "Vertical line normal differs.");
            RequireApproximately(line.CenterX, x, 0, "Large translation changed line location.");
            Require(!FitPoints(CaliperShape.Circle, vertical, out _, out _), "Three collinear points cannot establish a circle.");
            Point2d[] duplicates = { new Point2d(x, y), new Point2d(x, y), new Point2d(x, y) };
            Require(!FitPoints(CaliperShape.Circle, duplicates, out _, out _), "Duplicate points cannot establish a circle.");
            Point2d[] clustered = { new Point2d(10 * Math.Cos(-1e-7), 10 * Math.Sin(-1e-7)), new Point2d(10, 0), new Point2d(10 * Math.Cos(1e-7), 10 * Math.Sin(1e-7)) };
            Require(!FitPoints(CaliperShape.Circle, clustered, out _, out _), "Near-collinear clustered points must be rejected by the declared conditioning gate.");
            Point2d[] ring = { new Point2d(x + 10, y), new Point2d(x, y + 10), new Point2d(x - 10, y), new Point2d(x, y - 10) };
            Require(FitPoints(CaliperShape.Circle, ring, out _, out CaliperCircleGeometry circle), "Translated analytic circle must remain solvable.");
            RequireApproximately(circle.CenterX, x, 0.001, "Translated circle center X differs by more than the representable ULP.");
            RequireApproximately(circle.CenterY, y, 0.001, "Translated circle center Y differs by more than the representable ULP.");
            RequireApproximately(circle.Radius, 10, 0.001, "Translated circle radius differs by more than the representable ULP.");
        }

        private static void TestSectionWidth()
        {
            foreach (double degrees in new[] { -30d, 0d, 30d })
            foreach (double width in new[] { 20d, 24d })
            {
                double radians = degrees * Math.PI / 180;
                var u = new Point2d(Math.Cos(radians), Math.Sin(radians));
                var v = new Point2d(-u.Y, u.X);
                var firstCenter = new Point2d(40.25 + degrees / 3, 55.75 + width / 4);
                var secondCenter = new Point2d(firstCenter.X + width * u.X, firstCenter.Y + width * u.Y);
                var first = SectionEdge(firstCenter, u);
                var second = SectionEdge(secondCenter, new Point2d(-u.X, -u.Y));
                foreach (double station in new[] { 2.5, 12d })
                {
                    var start = new Point2d(firstCenter.X + station * v.X, firstCenter.Y + station * v.Y);
                    var center = new Point2d(start.X + 3 * u.X, start.Y + 3 * u.Y);
                    var measured = CaliperSectionWidth.Measure(first, second, center, new Point2d(7 * u.X, 7 * u.Y), 0);
                    Require(measured.IsMeasured && measured.RejectedEdge == null, "Analytic parallel lines lost their supported intersection.");
                    RequireApproximately(measured.WidthPx.Value, width, 1e-11, "Rotation/normal sign changed the source-pixel section width.");
                    RequireApproximately(measured.FirstIntersection.Value.X, start.X, 1e-11, "Incorrect first intersection X.");
                    RequireApproximately(measured.FirstIntersection.Value.Y, start.Y, 1e-11, "Incorrect first intersection Y.");
                    RequireApproximately(measured.SecondIntersection.Value.X, start.X + width * u.X, 1e-11, "Incorrect second intersection X.");
                    RequireApproximately(measured.SecondIntersection.Value.Y, start.Y + width * u.Y, 1e-11, "Incorrect second intersection Y.");
                }
            }

            var left = SectionEdge(new Point2d(30, 48), new Point2d(1, 0));
            var right = SectionEdge(new Point2d(50, 48), new Point2d(1, 0));
            var oblique = CaliperSectionWidth.Measure(left, right, new Point2d(30, 48), new Point2d(4, 1), 0);
            RequireApproximately(oblique.WidthPx.Value, 5 * Math.Sqrt(17), 1e-11, "An oblique section must measure the distance along the section.");
            RequireApproximately(oblique.SecondIntersection.Value.Y, 53, 1e-11, "Oblique intersection Y differs from the independent line equation.");
        }

        private static void TestSectionWidthRejection()
        {
            var center = new Point2d(40, 50);
            var rightCenter = new Point2d(60, 50);
            var direction = new Point2d(1, 0);
            var left = SectionEdge(center, direction);
            var right = SectionEdge(rightCenter, direction);
            void Reject(CaliperSectionWidth result, CaliperSectionWidthStatus expected, int? edge)
            {
                Require(result.Status == expected && result.RejectedEdge == edge && !result.IsMeasured &&
                    !result.WidthPx.HasValue && !result.FirstIntersection.HasValue && !result.SecondIntersection.HasValue,
                    "Rejected width exposed a measurement or the wrong reason: " + result.Status + ", edge " + result.RejectedEdge);
            }
            Reject(CaliperSectionWidth.Measure(null, right, center, direction, 1), CaliperSectionWidthStatus.MissingLine, 1);
            Reject(CaliperSectionWidth.Measure(left, SectionEdge(rightCenter, direction, CaliperAcceptance.NotEvaluated), center, direction, 1),
                CaliperSectionWidthStatus.QualityNotEvaluated, 2);
            Reject(CaliperSectionWidth.Measure(SectionEdge(center, direction, CaliperAcceptance.Rejected), right, center, direction, 1),
                CaliperSectionWidthStatus.QualityRejected, 1);
            Reject(CaliperSectionWidth.Measure(left, SectionEdge(rightCenter, direction, size: new Size(90, 90)), center, direction, 1),
                CaliperSectionWidthStatus.ImageSizeMismatch, null);
            Reject(CaliperSectionWidth.Measure(left, right, center, new Point2d(1e-10, 1), 1), CaliperSectionWidthStatus.SectionParallelToEdge, 1);
            Reject(CaliperSectionWidth.Measure(left, right, center, new Point2d(0, 0), 1), CaliperSectionWidthStatus.InvalidSection, null);
            Reject(CaliperSectionWidth.Measure(left, right, center, direction, double.NaN), CaliperSectionWidthStatus.InvalidSection, null);
            Reject(CaliperSectionWidth.Measure(left, right, center, direction, 91), CaliperSectionWidthStatus.InvalidSection, null);
            var skew = SectionEdge(rightCenter, new Point2d(0.8, 0.6));
            Reject(CaliperSectionWidth.Measure(left, skew, center, direction, 36), CaliperSectionWidthStatus.NonParallelEdges, null);
            Require(CaliperSectionWidth.Measure(left, skew, center, direction, 37).IsMeasured, "Recipe parallelism limit was ignored.");
            var trimmed = SectionEdge(rightCenter, direction, used: new[] { 1, 2 });
            Reject(CaliperSectionWidth.Measure(left, trimmed, new Point2d(50, 56), direction, 1), CaliperSectionWidthStatus.OutsideEdgeSupport, 2);
            Reject(CaliperSectionWidth.Measure(right, left, center, direction, 1), CaliperSectionWidthStatus.ReversedOrCoincidentEdges, null);
            Reject(CaliperSectionWidth.Measure(left, left, center, direction, 1), CaliperSectionWidthStatus.ReversedOrCoincidentEdges, null);
            RequireApproximately(CaliperSectionWidth.Measure(left, right, center, direction, 1).WidthPx.Value, 20, 0, "Valid geometry must recover.");
        }

        private static void TestLocalSectionSupport()
        {
            var center = new Point2d(40, 50);
            var direction = new Point2d(1, 0);
            var first = SectionEdge(new Point2d(30, 50), direction);
            var second = SectionEdge(new Point2d(60, 50), direction, used: new[] { 0, 3 });
            // The nearest retained points are 5 and 12 px from the requested cross section.
            var legacy = CaliperSectionWidth.Measure(first, second, center, direction, 0);
            Require(legacy.IsMeasured && legacy.WidthPx == 30 && legacy.SecondSupportDistancePx == null,
                "The legacy span-only measure must remain available.");
            var rejected = CaliperSectionWidth.Measure(first, second, center, direction, 0, 5);
            Require(rejected.Status == CaliperSectionWidthStatus.InsufficientLocalSupport && rejected.RejectedEdge == 2
                && rejected.WidthPx == null && rejected.FirstIntersection == null && rejected.SecondIntersection == null
                && rejected.FirstSupportDistancePx == 5 && rejected.SecondSupportDistancePx == 12,
                "Excluded samples inside the central gap must not support a width.");
            var inclusive = CaliperSectionWidth.Measure(first, second, center, direction, 0, 12);
            Require(inclusive.IsMeasured && inclusive.WidthPx == legacy.WidthPx && inclusive.SecondSupportDistancePx == 12,
                "The support-distance limit must include equality.");
            foreach (double invalid in new[] { -1d, double.PositiveInfinity, double.NaN })
                Require(CaliperSectionWidth.Measure(first, second, center, direction, 0, invalid).Status == CaliperSectionWidthStatus.InvalidSection,
                    "Invalid support radius was accepted.");
        }

        // Construct exact observations independently of the raster sampler and least-squares fit.
        // The SDK keeps these constructors internal so application code receives evidence only from a caliper.
        private static CaliperMeasurementEvidence SectionEdge(Point2d center, Point2d normal,
            CaliperAcceptance quality = CaliperAcceptance.Accepted, int[] used = null, Size? size = null)
        {
            var stations = new CaliperStationEvidence[4];
            double[] offsets = { -12, -5, 5, 12 };
            for (int i = 0; i < stations.Length; i++)
            {
                var p = new Point2d(center.X - offsets[i] * normal.Y, center.Y + offsets[i] * normal.X);
                stations[i] = new CaliperStationEvidence(i, p, normal, 1, 1, 1, CaliperStationStatus.EdgeFound, point: p);
            }
            var line = new CaliperLineGeometry(center.X, center.Y, normal.X, normal.Y);
            int[] retained = used ?? new[] { 0, 1, 2, 3 };
            int[] excluded = Enumerable.Range(0, stations.Length).Except(retained).ToArray();
            return new CaliperMeasurementEvidence(size ?? new Size(128, 128), CaliperShape.Line, stations, retained, excluded,
                line, null, 0d, 0d, null, null, quality, string.Empty, new RotatedCaliperToolProperty().ConditioningEpsilon);
        }

        private static void TestLifetime()
        {
            using Mat source = LineStep(96, 96, 0, 1, 48);
            using Mat blank = new Mat(96, 96, MatType.CV_8UC1, Scalar.All(0));
            RotatedCaliperTool tool = new RotatedCaliperTool();
            tool.SetProperty(Options(48, 48, 0));
            VisionToolResult first = tool.Execute(source);
            Require(first.Success && first.CaliperMeasurement != null, "Initial line must succeed.");
            double distance = first.CaliperMeasurement.Line.SignedDistance;
            Require(first.ResultImage != null && !first.ResultImage.IsDisposed, "Successful result must own an image snapshot.");
            byte retainedPixel = first.ResultImage.At<byte>(10, 10);
            Require(first.Overlays.Count == 1 && first.Overlays[0].Points.Count > 0, "Observed points must be represented in the overlay.");
            var retainedPoint = first.Overlays[0].Points[0];
            source.Set(10, 10, (byte)99);
            Require(first.ResultImage.At<byte>(10, 10) == retainedPixel, "Result image must not alias caller source.");
            using (VisionToolResult empty = tool.Execute(blank)) Require(!empty.Success, "Empty frame must not reuse previous line.");
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                cts.Cancel();
                RequireThrows<OperationCanceledException>(() => tool.Execute(source, cts.Token));
            }
            using (VisionToolResult recovered = tool.Execute(source)) Require(recovered.Success, "Valid input must recover after cancellation.");
            tool.Dispose();
            RequireApproximately(first.CaliperMeasurement.Line.SignedDistance, distance, 0, "Retained immutable geometry changed.");
            Require(!source.IsDisposed, "Tool must not own caller source.");
            Require(!first.ResultImage.IsDisposed && first.ResultImage.At<byte>(10, 10) == retainedPixel, "Retained snapshot must survive later runs and Tool disposal.");
            Require(first.Overlays[0].Points[0] == retainedPoint, "Overlay must survive later runs and Tool disposal.");
            first.Dispose();
        }

        private static void TestActiveCancellation()
        {
            using Mat firstFrame = LineStep(96, 96, 0, 1, 48);
            using Mat secondFrame = LineStep(96, 96, 0, 1, 42);
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            tool.SetProperty(Options(48, 48, 0));
            using VisionToolResult first = tool.Execute(firstFrame);
            Require(first.Success, "Baseline must establish a line.");
            double oldDistance = first.CaliperMeasurement.Line.SignedDistance;
            byte oldPixel = first.ResultImage.At<byte>(10, 10);
            FieldInfo hook = typeof(RotatedCaliperTool).GetField("SamplingCheckpoint", BindingFlags.NonPublic | BindingFlags.Instance);
            Require(hook != null, "The internal post-station checkpoint must be present.");
            using ManualResetEventSlim entered = new ManualResetEventSlim();
            using ManualResetEventSlim release = new ManualResetEventSlim();
            using CancellationTokenSource cancellation = new CancellationTokenSource();
            hook.SetValue(tool, (Action)(() => { entered.Set(); release.Wait(); }));
            Task work = Task.Run(() => { using VisionToolResult unexpected = tool.Execute(secondFrame, cancellation.Token); });
            try
            {
                Require(entered.Wait(5000), "The first station must complete before cancellation.");
                Require(!work.IsCompleted, "Inspection must remain in-flight at the checkpoint.");
                cancellation.Cancel();
            }
            finally { release.Set(); }
            try
            {
                RequireThrows<OperationCanceledException>(() => work.GetAwaiter().GetResult());
                Require(tool.LatestMeasurement == null, "Canceled partial results must not be published as latest.");
            }
            finally
            {
                release.Set();
                try { work.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                hook.SetValue(tool, null);
            }
            using VisionToolResult recovered = tool.Execute(secondFrame);
            Require(recovered.Success && recovered.CaliperMeasurement != null, "A distinct valid frame must recover after active cancel.");
            RequireApproximately(recovered.CaliperMeasurement.Line.CenterY, 41.5, 1e-9, "Recovered result must match the new frame.");
            RequireApproximately(first.CaliperMeasurement.Line.SignedDistance, oldDistance, 0, "Old immutable measurement changed.");
            Require(first.ResultImage.At<byte>(10, 10) == oldPixel && !firstFrame.IsDisposed && !secondFrame.IsDisposed, "Prior image and caller-owned sources must survive.");
        }
        private static void TestInvalidGeometry()
        {
            using Mat source = LineStep(96, 96, 0, 1, 48);
            using RotatedCaliperTool tool = new RotatedCaliperTool();
            foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, double.MaxValue })
            {
                RotatedCaliperToolProperty options = Options(48, 48, 0);
                options.ScanLength = invalid;
                tool.SetProperty(options);
                using VisionToolResult result = tool.Execute(source);
                Require(!result.Success, "Unrepresentable scan length must fail without a measurement.");
            }
            RotatedCaliperToolProperty oversized = Options(48, 48, 0);
            oversized.ScanSampleCount = int.MaxValue;
            tool.SetProperty(oversized);
            using (VisionToolResult result = tool.Execute(source))
                Require(!result.Success, "Overflow-scale sample count must be rejected before allocation.");
            oversized = Options(48, 48, 0);
            oversized.StationPitch = double.MaxValue;
            tool.SetProperty(oversized);
            using (VisionToolResult result = tool.Execute(source))
                Require(!result.Success, "Unrepresentable station span must be rejected.");
        }
        private static Mat LineStep(int width, int height, double normalX, double normalY, double offset, bool rising = true)
        {
            Mat image = new Mat(height, width, MatType.CV_8UC1);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                bool high = normalX * x + normalY * y >= offset;
                image.Set(y, x, (byte)((high == rising) ? 255 : 0));
            }
            return image;
        }

        private static Mat CircleStep(int width, int height, double centerX, double centerY, double radius)
        {
            Mat image = new Mat(height, width, MatType.CV_8UC1);
            double radiusSquared = radius * radius;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double dx = x - centerX;
                double dy = y - centerY;
                image.Set(y, x, (byte)(dx * dx + dy * dy >= radiusSquared ? 255 : 0));
            }
            return image;
        }

        private static Mat FiveGradientProfile(int width, int height, int firstColumn, bool rising = true)
        {
            // Forward differences 16,30,36,34,24 are
            // g(j)=36-4*j*j+2*j, j=-2..2. Vertex j=0.25, with
            // gradient locations at half pixels: x = firstColumn + 2.75.
            return ColumnProfile(width, height, firstColumn, new byte[] { 0, 16, 46, 82, 116, 140 }, rising);
        }

        private static Mat ColumnProfile(int width, int height, int firstColumn, byte[] values, bool rising)
        {
            Mat image = new Mat(height, width, MatType.CV_8UC1);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = Math.Max(0, Math.Min(values.Length - 1, x - firstColumn));
                image.Set(y, x, rising ? values[index] : (byte)(255 - values[index]));
            }
            return image;
        }
    }
}
