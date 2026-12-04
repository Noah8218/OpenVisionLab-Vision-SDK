using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class Roadmap3DMetrologySmokeSuite
    {
        private static readonly double[] OcclusionUpperBounds = { .5, 1 };

        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("3D roadmap datum region omissions and independent validation", Datum);
            yield return new SmokeCase("3D roadmap bead path measured, gap, double and missing stations", Bead);
            yield return new SmokeCase("3D roadmap CAD deviation connected areas, ties and winding", Mesh);
            yield return new SmokeCase("3D roadmap paired gap and flush isolate two physical axes", IndependentAxes);
            yield return new SmokeCase("3D roadmap symmetry equivalence versus functional work points", Pose);
            yield return new SmokeCase("3D roadmap crossed gage variance versus orthogonal contrasts", Gage);
            yield return new SmokeCase("3D roadmap held-out field calibration and unknown positions", Calibration);
        }

        private static void Calibration()
        {
            var positions = new[] { "centre", "edge" };
            var fitIds = new[] { "fit-grid" };
            var observations = new List<FieldCalibrationCheck>();
            foreach (CalibrationAxis axis in Enum.GetValues(typeof(CalibrationAxis)))
                observations.Add(new FieldCalibrationCheck(axis.ToString(), "centre", axis, axis == CalibrationAxis.Z ? "um" : "mm",
                    "held-standard", 10, 10.25, .25));
            IReadOnlyList<FieldPositionValidation> Evaluate() =>
                FieldCalibrationValidation.Evaluate(positions, fitIds, observations, "mm", "um", .5, .5);
            var result = Evaluate();
            Require(result[0].WithinAllLimits && result[0].Z.MaximumErrorWithUncertainty == .5 &&
                !result[1].WithinAllLimits && !result[1].X.MaximumAbsoluteError.HasValue, "Inclusive measured bound; never extrapolate to an unobserved position.");
            observations.Add(new FieldCalibrationCheck("missing", "centre", CalibrationAxis.X, "mm", "held-standard", 10, null, .1));
            Require(!Evaluate()[0].WithinAllLimits, "A missing verification observation cannot pass.");
            observations.Add(new FieldCalibrationCheck("leak", "centre", CalibrationAxis.Z, "um", "fit-grid", 10, 10, .1));
            RequireThrows<ArgumentException>(()=>Evaluate());
        }

        private static void IndependentAxes()
        {
            var tool = new PhysicalEdgeGapFlushTool();
            var options = new PhysicalEdgeGapFlushOptions();
            var first = new Dictionary<int,double> {{1,2}, {2,2}};
            PhysicalEdgeGapFlushResult Run(double x, double h, bool occluded) => tool.Execute(new PhysicalEdgeGapFlushInput(0,x,first,
                occluded ? new Dictionary<int,double>() : new Dictionary<int,double> {{1,h}, {2,h}}),options);
            Require(Run(7,2,false).SignedGap==7 && Run(7,2,false).SignedFlush==0, "Gap-only jig axis.");
            Require(Run(0,6,false).SignedGap==0 && Run(0,6,false).SignedFlush==4, "Flush-only jig axis.");
            Require(double.IsNaN(Run(7,6,true).SignedFlush) && Run(7,6,true).SignedGap==7, "Missing surface only invalidates flush.");
            Require(double.IsNaN(Run(double.NaN,6,false).SignedGap) && Run(double.NaN,6,false).SignedFlush==4, "Missing edge only invalidates gap.");
        }

        private static void Pose()
        {
            var id = new RigidSurfacePose(1,0,0,0,1,0,0,0,1,1e20,0,0);
            var rot = new RigidSurfacePose(-1,0,0,0,-1,0,0,0,1,1e20,0,0);
            var opt = new RigidPoseSymmetryEquivalenceOptions {Symmetry=new RigidPoseSymmetry(RigidPoseSymmetryKind.DiscreteRotation,RigidPoseSymmetryAxis.Z,2),
                MaximumTranslationDifference=0,MaximumRotationDifferenceDegrees=0.01,RigidTransformTolerance=1e-10};
            var points=new[]{new ThreeDPoint(0,0,0),new ThreeDPoint(3,0,0)};
            var result=WorkPointPoseComparison.Evaluate(id,rot,opt,points,.1);
            Require(result.Pose.Equivalent && !result.Accepted && result.MaximumWorkPointError==6 && result.WorkPointErrors[0]==0, "Equivalent symmetry may move the actual work point.");
            Require(WorkPointPoseComparison.Evaluate(id,id,opt,points,0).Accepted, "Exact pose should pass.");
            var truth = WorkPointPoseComparison.Evaluate(id,id,opt,points,0);
            var observations = new[] {new OccludedPoseCase("high", .1, true, result), new OccludedPoseCase("unverified", .1, true, null),
                new OccludedPoseCase("missing", .1, false, null), new OccludedPoseCase("clear", 1, true, truth), new OccludedPoseCase("half", .5, true, truth)};
            var bins = PoseOcclusionAssessment.Summarize(observations, OcclusionUpperBounds);
            Require(bins[0].CorrectlyAccepted == 2 && bins[1].Cases == 3 && bins[1].FalselyAccepted == 1 &&
                bins[1].NoAcceptedPose == 1 && bins[1].AcceptedWithoutReference == 1, "All attempted cases remain in explicit occlusion bins.");
            RequireThrows<OperationCanceledException>(()=>WorkPointPoseComparison.Evaluate(id,id,opt,points,0,new CancellationToken(true)));
        }

        private static void Gage()
        {
            var rows=new List<GageStudyReading>();
            for(int p=-1;p<=1;p+=2) for(int o=-1;o<=1;o+=2) for(int d=-1;d<=1;d+=2)
            for(int m=-1;m<=1;m+=2) for(int n=-1;n<=1;n+=2)
            {
                double y=4*p+2*o+3*d+p*o+1.5*p*d+2.5*o*d+.75*p*o*d+.5*m+.25*n;
                var culture = CultureInfo.InvariantCulture;
                rows.Add(new GageStudyReading(p.ToString(culture), o.ToString(culture), d.ToString(culture), m.ToString(culture), rows.Count.ToString(culture), y));
            }
            // Each crossed contrast contributes 32 times the square of its authored coefficient.
            var expected = new[]
            {
                ("Repeat", 16, .125, .125),
                ("Remount", 8, 1.0, (1 - .125) / 2),
                ("Part:Operator:Day", 1, 18.0, (18 - 1) / 4.0),
                ("Part:Operator", 1, 32.0, (32 - 18) / 8.0),
                ("Part:Day", 1, 72.0, (72 - 18) / 8.0),
                ("Operator:Day", 1, 200.0, (200 - 18) / 8.0),
                ("Part", 1, 512.0, (512 - 32 - 72 + 18) / 16.0),
                ("Operator", 1, 128.0, (128 - 32 - 200 + 18) / 16.0),
                ("Day", 1, 288.0, (288 - 72 - 200 + 18) / 16.0)
            };
            void CheckComponents(IReadOnlyList<GageStudyReading> inputs)
            {
                var result = CrossedGageStudy.Analyze(inputs);
                Require(result.Count == expected.Length, "Nine ordered components.");
                for (int i = 0; i < expected.Length; i++)
                {
                    var (term, degrees, meanSquare, variance) = expected[i];
                    Require(result[i].Term == term && result[i].DegreesOfFreedom == degrees, term + " term and degrees of freedom.");
                    RequireApproximately(result[i].MeanSquare, meanSquare, 1e-9, term + " mean square.");
                    RequireApproximately(result[i].RawVariance, variance, 1e-9, term + " untruncated variance.");
                }
            }
            void RejectPadding(IReadOnlyList<GageStudyReading> inputs, string field)
            {
                IReadOnlyList<GageVarianceComponent> result = null;
                ArgumentException failure = null;
                try { result = CrossedGageStudy.Analyze(inputs); }
                catch (ArgumentException error) { failure = error; }
                Require(result == null && failure?.ParamName == "rows" &&
                    failure.Message.StartsWith(field + " has leading or trailing whitespace.", StringComparison.Ordinal),
                    "Expected a field-specific rejection before returning components for " + field + ".");
            }

            CheckComponents(rows);
            var first = rows[0];
            var paddedIds = new[]
            {
                ("Part", new GageStudyReading("\t" + first.Part, first.OperatorId, first.Day, first.Remount, first.Acquisition, first.Value)),
                ("OperatorId", new GageStudyReading(first.Part, first.OperatorId + " ", first.Day, first.Remount, first.Acquisition, first.Value)),
                ("Day", new GageStudyReading(first.Part, first.OperatorId, first.Day + "\u00a0", first.Remount, first.Acquisition, first.Value)),
                ("Remount", new GageStudyReading(first.Part, first.OperatorId, first.Day, " " + first.Remount, first.Acquisition, first.Value)),
                ("Acquisition", new GageStudyReading(first.Part, first.OperatorId, first.Day, first.Remount, first.Acquisition + " ", first.Value))
            };
            foreach (var (field, reading) in paddedIds)
            {
                var identities = (reading.Part, reading.OperatorId, reading.Day, reading.Remount, reading.Acquisition);
                var altered = rows.ToArray();
                altered[0] = reading;
                RejectPadding(altered, field);
                Require(ReferenceEquals(altered[0], reading) &&
                    identities == (reading.Part, reading.OperatorId, reading.Day, reading.Remount, reading.Acquisition),
                    "Rejection preserves the supplied reading and raw IDs.");
            }

            GageStudyReading[] Operators(string lower, string upper) => rows.Select(r =>
                new GageStudyReading(r.Part, r.OperatorId == "-1" ? lower : upper, r.Day, r.Remount, r.Acquisition, r.Value)).ToArray();
            CheckComponents(Operators("R1", "r1"));
            CheckComponents(Operators("R1", "R 1"));
            var paddedOperator = Operators("R1", "R1 ");
            RejectPadding(paddedOperator, "OperatorId");
            var paddedDuplicate = rows.Select((r, i) => new GageStudyReading(r.Part, r.OperatorId, r.Day, r.Remount,
                rows[i / 2 * 2].Acquisition + (i % 2 == 0 ? "" : " "), r.Value)).ToArray();
            RejectPadding(paddedDuplicate, "Acquisition");
            RequireThrows<OperationCanceledException>(() => CrossedGageStudy.Analyze(paddedOperator, new CancellationToken(true)));
            CheckComponents(rows);
            RequireThrows<OperationCanceledException>(()=>CrossedGageStudy.Analyze(rows,new CancellationToken(true)));
            rows.RemoveAt(0);
            RequireThrows<ArgumentException>(()=>CrossedGageStudy.Analyze(rows));
        }

        private static void Datum()
        {
            var values = Enumerable.Range(0, 48).Select(i => 1.5 * (i % 8) - 2.0 * (i / 8) + 7).ToArray();
            var rois = new[] { new HeightMapRoi(0, 0, 2, 2), new HeightMapRoi(0, 5, 2, 2), new HeightMapRoi(3, 0, 2, 2) };
            var held = new HeightMapRoi(3, 5, 2, 2);
            DatumRegionInfluenceResult Eval(HeightMapRoi validation, CancellationToken token = default)
            {
                var grid = new HeightMap3D(6, 8, 1e8, -1e8, 2, 3, values, "mm", "um", "plane", "test");
                return DatumRegionInfluence.Evaluate(grid, rois, validation, 1e-8, 1e-8, 1, token);
            }
            var clean = Eval(held);
            Require(clean.Accepted && clean.Omissions.Count == 3 && clean.ValidationSamples == 4 && clean.ValidationRms < 1e-8, "Known plane must pass.");
            foreach (int i in new[] {0, 1, 8, 9}) values[i] += 5;
            var dirty = Eval(held);
            Require(!dirty.Accepted && dirty.Omissions[0].ValidationRms < 1e-8 && dirty.Omissions[0].MaximumValidationHeightChange > 1, "Omitting the contaminated patch must recover the independent plane.");
            foreach (int i in new[] {0, 1, 8, 9}) values[i] = double.NaN;
            Require(!Eval(held).Accepted, "An unobserved teaching patch cannot be qualified.");
            RequireThrows<ArgumentException>(() => Eval(rois[0]));
            RequireThrows<OperationCanceledException>(() => Eval(held, new CancellationToken(true)));
            var lineRegions = new[] { new HeightMapRoi(0,0,1,2), new HeightMapRoi(0,3,1,2) };
            var flat = new HeightMap3D(2,5,0,0,1,1,new double[10]);
            Require(!DatumRegionInfluence.Evaluate(flat,lineRegions,new HeightMapRoi(1,0,1,5),1,1,1).ValidationRms.HasValue, "Collinear patches cannot define a plane.");
        }

        private static void Bead()
        {
            double[] values = {0,1,2,1,0, 0,0,0,0,0, 0,0,0,0,0, 0,2,0,2,0, double.NaN,1,2,1,0, 0,1,2,1,0};
            var map = new HeightMap3D(6,5,0,0,1,1,values,"mm","um","g","src");
            var sections = Enumerable.Range(0,6).Select(i => new BeadPathSection(i,0,i,4,i)).ToArray();
            var req = new HeightMapInputRequirements("mm","um","g");
            var p = HeightMapBeadPath.Measure(map, sections,5,0,req);
            Require(p.Stations[0].Profile.Width == 4 && p.Stations[0].Profile.ExcessArea == 4 && p.Stations[0].Profile.PeakExcessHeight == 2, "Known triangle dimensions.");
            Require(p.Runs.Count == 5 && p.Runs[1].Status == HeightMapBeadProfileStatus.NoBead && p.Runs[1].SampledSpan == 1 &&
                p.Runs[2].Status == HeightMapBeadProfileStatus.MultipleBeads && p.Runs[3].Status == HeightMapBeadProfileStatus.InsufficientCoverage &&
                p.Stations[5].Profile.Success, "A gap, multiple intervals, missing endpoint and recovery must not merge.");
            RequireThrows<OperationCanceledException>(() => HeightMapBeadPath.Measure(map,sections,5,0,req,new CancellationToken(true)));
            sections[2] = sections[1];
            RequireThrows<ArgumentException>(() => HeightMapBeadPath.Measure(map,sections,5,0,req));
        }

        private static void Mesh()
        {
            var a = new ThreeDPoint(0,0,0); var b = new ThreeDPoint(4,0,0);
            var c = new ThreeDPoint(0,4,0); var d = new ThreeDPoint(0,0,4);
            var mesh = new[]{new MeshTriangle(0,a,c,b),new MeshTriangle(1,a,b,d),new MeshTriangle(2,b,c,d),new MeshTriangle(3,c,a,d)};
            var normal = new Dictionary<long,ThreeDPoint>{{0,new ThreeDPoint(0,0,-1)}};
            var above = new ThreeDPoint(1,1,-2);
            var points = new[]{above,above,null,null,null,above};
            IReadOnlyList<MeshDeviationRegion> Run(MeshTriangle[] triangles, CancellationToken token = default) =>
                MeshDeviationRegions.Evaluate(triangles,normal,2,3,points,.25,1,0,token);
            var r=Run(mesh);
            Require(r.Count==2 && r[0].ProjectedArea==.5 && r[1].ProjectedArea==.25 && r[0].MaximumSignedDeviation==2 &&
                r[0].SourceFaceIds.Single()==0, "Known four-connected area, outward sign, and triangle ID.");
            Require(Run(mesh.Take(1).ToArray())[0].SignIssues.HasFlag(MeshDeviationSignIssue.OpenOrInconsistentlyWoundMesh), "Open mesh sign is unavailable.");
            var reversed=mesh.Select(t=>new MeshTriangle(t.SourceTriangleIndex,t.C,t.B,t.A)).ToArray();
            Require(!Run(reversed)[0].MaximumSignedDeviation.HasValue, "A globally reversed mesh conflicts with supplied outward normal.");
            const double offset = 1099511627776d;
            ThreeDPoint Shift(ThreeDPoint p) => new ThreeDPoint(p.X + offset, p.Y + offset, p.Z + offset);
            var shifted = mesh.Select(t => new MeshTriangle(t.SourceTriangleIndex, Shift(t.A), Shift(t.B), Shift(t.C))).ToArray();
            var tinyGap = new[] { Shift(new ThreeDPoint(1, 1, -1d / 1024)) };
            var translated = MeshDeviationRegions.Evaluate(shifted, normal, 1, 1, tinyGap, .5, 0);
            Require(translated.Single().MaximumSignedDeviation == 1d / 1024, "Binary64 must preserve a four-ULP gap after a 2^40 translation.");
            RequireThrows<ArgumentException>(() => MeshDeviationRegions.Evaluate(mesh, normal, 1, 1, new[] { new ThreeDPoint(double.NaN, 0, 0) }, 1, 0));
            var tie=new[]{mesh[0],new MeshTriangle(4,a,c,b)};
            Require(Run(tie)[0].SignIssues.HasFlag(MeshDeviationSignIssue.TiedFaces) && Run(tie)[0].SourceFaceIds.Count==2, "All tied true source face IDs are retained.");
            RequireThrows<OperationCanceledException>(()=>Run(mesh,new CancellationToken(true)));
        }
    }
}
