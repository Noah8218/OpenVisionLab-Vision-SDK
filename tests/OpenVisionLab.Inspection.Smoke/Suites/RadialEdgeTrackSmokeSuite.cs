using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class RadialEdgeTrackSmokeSuite
    {
        private static readonly Point2d Datum = new Point2d(190,190);

        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Radial edge association same ring and selected mixed rings", TestAssociation);
            yield return new SmokeCase("Radial edge association partial, boundary, failed and retained observations", TestPartial);
            yield return new SmokeCase("Radial edge association datum, disjoint intervals, cancellation and recovery", TestValidation);
            yield return new SmokeCase("Radial wall profile local notch, missing outer edge and retained minima", TestLocalWall);
            yield return new SmokeCase("Radial wall profile reversed, coincident and misaligned scan schedules", TestPairing);
            yield return new SmokeCase("Retained arc influence seam, mixed boundary and frozen original observations", TestArcInfluence);
            yield return new SmokeCase("Retained arc influence unobserved sector, degenerate remainder, errors and recovery", TestArcLimits);
            foreach(var test in ConcentricCircleFitSmokeSuite.Cases())yield return test;
            yield return new SmokeCase("Radial candidate consensus exhaustive assignment minima and real ties", TestRadiusConsensus);
            yield return new SmokeCase("Radial candidate consensus subnormal, missing data and recovery", TestRadiusLimits);
        }

        private static CaliperMeasurementEvidence Fit(string name)
        {
            const int size=382;
            using var image=new Mat(size,size,MatType.CV_8UC1);
            byte[] pixels=new byte[size*size];
            double Step(double t) => .5 + .5*Math.Tanh(t/.95);
            for (int y=0; y<size; y++)
                for (int x=0; x<size; x++)
                {
                    double dx=x-Datum.X,dy=y-Datum.Y,r=Math.Sqrt(dx*dx+dy*dy);
                    double intensity=30+180*Step(r-150);
                    if (name=="Mixed")
                    {
                        double a=dy>=0?170:90,b=dy>=0?90:170;
                        intensity=25+a*(Step(r-146)-Step(r-150))+b*Step(r-155);
                    }
                    if ((name=="Partial" && Math.Abs(Math.Atan2(dy,dx)) < Math.PI/9) || name=="Blank") intensity=110;
                    pixels[y*size+x]=(byte)Math.Round(intensity);
                }
            Marshal.Copy(pixels,0,image.Data,pixels.Length);
            using var tool=new RotatedCaliperTool();
            tool.SetProperty(new RotatedCaliperToolProperty {
                Shape=CaliperShape.Circle, CenterX=Datum.X, CenterY=Datum.Y, Radius=150, StationCount=72,
                AngularPitchDegrees=5, ScanLength=24, ScanSampleCount=25, TangentWidth=4, TangentSampleCount=3,
                ContrastWindowSamples=2, MinimumContrast=12, Polarity=CaliperPolarity.Rising, OutlierRemovalEnabled=true,
                OutlierResidualCutoff=3, MaximumOutlierIterations=8, QualityGateEnabled=name!="Unqualified",
                ConditioningEpsilon=name=="Conditioned"?.01:1e-12,
                MinimumPointCount=54, MaximumRmsResidual=2.5, MaximumResidual=6, MaximumCircleGapDegrees=45,
                MinimumCircleCoverageDegrees=315
            });
            using var result=tool.Execute(image);
            return result.CaliperMeasurement;
        }

        private static void TestRadiusConsensus()
        {
            int[][] input={new[]{11,3,3},new[]{1,8,13},new[]{7,15},new[]{5,19}};
            var sets=input.Select(g=>(IReadOnlyList<double>)g.Select(v=>(double)v).ToArray()).ToList();
            sets.Insert(1,Array.Empty<double>());
            var e=RadialCandidateConsensus.Evaluate(sets);
            var expected=new SortedDictionary<int,int>();
            foreach(int a in input[0])foreach(int b in input[1])foreach(int c in input[2])foreach(int d in input[3])
            {
                int[] selected={a,b,c,d};int n=selected.Length,sum=selected.Sum();
                bool stationary=selected.Select((v,i)=>input[i].All(w=>w==v || Math.Abs(n*v-sum)<Math.Abs(n*w-sum))).All(v=>v);
                if(stationary)expected[sum]=n*selected.Sum(v=>v*v)-sum*sum;
            }
            Require(e.ObservedStations==4 && e.StationCount==5 && e.CandidateCount==10 && e.Minima.Count==expected.Count,"Wrong observation or minimum count.");
            int k=0;
            foreach(var pair in expected)
            {
                var v=e.Minima[k++];
                RequireApproximately(v.Radius,pair.Key/4d,1e-12,"Not a true local radius minimum.");
                RequireApproximately(v.RmsResidual,Math.Sqrt(pair.Value)/4,1e-12,"Independent assignment cost differs.");
                Require(v.IsGlobal==(pair.Value==expected.Values.Min()),"Exact global ordering differs.");
            }
            var tied=RadialCandidateConsensus.Evaluate(new IReadOnlyList<double>[] {new[]{0d,10},new[]{0d,0,10}});
            Require(tied.Status=="TiedGlobalMinima" && tied.Radius==null && tied.Minima.Count==2 && tied.Minima.All(v=>v.IsGlobal && v.RmsResidual==0),"Repeated complete rings forced a radius.");
            var breakpoint=RadialCandidateConsensus.Evaluate(new IReadOnlyList<double>[] {new[]{0d,2},new[]{2d}});
            Require(breakpoint.Minima.Count==1 && breakpoint.Radius==2,"A switch point was reported as an alternative minimum.");
        }

        private static void TestRadiusLimits()
        {
            double hi=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(2d)+1);
            var near=RadialCandidateConsensus.Evaluate(new IReadOnlyList<double>[] {new[]{1d,2},new[]{1d,hi}});
            Require(near.Radius==1 && near.Minima.Count==2 && !near.Minima[1].IsGlobal && near.Minima[1].RmsResidual>0,"An adjacent binary64 value fabricated a global tie.");
            var extremes=RadialCandidateConsensus.Evaluate(new IReadOnlyList<double>[] {new[]{double.Epsilon,double.MaxValue},new[]{double.MaxValue,double.Epsilon}});
            Require(extremes.Radius==null && extremes.Minima[0].Radius==double.Epsilon && extremes.Minima[1].Radius==double.MaxValue,"Extreme dynamic range changed exact ties.");
            Require(RadialCandidateConsensus.Evaluate(new IReadOnlyList<double>[] {Array.Empty<double>()}).Status=="NoObservations","Missing stations voted.");
            RequireThrows<ArgumentOutOfRangeException>(()=>RadialCandidateConsensus.Evaluate(new IReadOnlyList<double>[] {new[]{double.NaN}}));
            RequireThrows<OperationCanceledException>(()=>RadialCandidateConsensus.Evaluate(Array.Empty<IReadOnlyList<double>>(),new CancellationToken(true)));
            Require(RadialCandidateConsensus.Evaluate(new IReadOnlyList<double>[] {new[]{0d},Array.Empty<double>()}).Radius==0,"Valid zero-radius retry failed.");
        }

        private static void TestArcInfluence()
        {
            var bearings=Enumerable.Range(0,72).Select(i=>5d*i).ToArray();
            var single=Fit("Single");var mixed=Fit("Mixed");
            int[] kept=mixed.UsedPointIds.ToArray(),excluded=mixed.ExcludedPointIds.ToArray();
            var clean=CaliperArcInfluence.Evaluate(single,bearings,55);
            var result=CaliperArcInfluence.Evaluate(mixed,bearings,55);
            int[] seam={0,1,2,3,4,5,67,68,69,70,71};
            Require(clean.Arcs.Count==72,"Missing deletion scenarios.");
            Require(clean.Arcs[0].OmittedRetainedIds.SequenceEqual(seam) && clean.Arcs.All(a=>a.RemainingCount==61 &&
                a.Reason=="Refit"),"Seam or denominator incorrect.");
            Require(clean.MaximumCenterShift<.15 && result.MaximumCenterShift>.15 && result.MaximumCenterShift>clean.MaximumCenterShift*3,
                "Expected greater center sensitivity to mixed analytic rings.");
            Require(result.Arcs.All(a=>a.OmittedRetainedIds.All(kept.Contains) && a.RemainingCount+a.OmittedRetainedIds.Count==kept.Length)
                && result.OriginalCircle==mixed.Circle && mixed.UsedPointIds.SequenceEqual(kept) && mixed.ExcludedPointIds.SequenceEqual(excluded),
                "A removed outlier or missing station entered the refit.");
        }

        private static void TestArcLimits()
        {
            var partial=Fit("Partial");
            var gap=CaliperArcInfluence.Evaluate(partial,new[]{0d,360,-360},10);
            Require(gap.Arcs.All(a=>a.Reason=="NoRetainedPointOmitted" && a.CenterShift==0 && a.RemainingCount==partial.UsedPointIds.Count)
                && gap.MaximumCenterShift==null,"Unsampled arc counted as an informative deletion.");
            var conditioned=Fit("Conditioned");
            var line=CaliperArcInfluence.Evaluate(conditioned,new[]{180d},335);
            Require(line.ConditioningEpsilon==.01 && line.Arcs[0].RemainingCount==5 && line.Arcs[0].Reason=="IllConditionedSubset"
                && line.Arcs[0].Circle==null,"Nearly straight remainder bypassed original conditioning.");
            Require(CaliperArcInfluence.Evaluate(partial,new[]{0d},360).Arcs[0].Reason=="InsufficientRetainedPoints","Empty remainder fabricated geometry.");
            Require(CaliperArcInfluence.Evaluate(Fit("Blank"),new[]{0d},55).Arcs[0].Reason=="NoBaselineCircle","Missing original fit produced a displacement.");
            RequireThrows<ArgumentOutOfRangeException>(()=>CaliperArcInfluence.Evaluate(partial,new[]{double.NaN},12));
            RequireThrows<ArgumentOutOfRangeException>(()=>CaliperArcInfluence.Evaluate(partial,new[]{0d},0));
            RequireThrows<OperationCanceledException>(()=>CaliperArcInfluence.Evaluate(partial,new[]{0d},55,new CancellationToken(true)));
            Require(CaliperArcInfluence.Evaluate(partial,new[]{95d},55).Arcs[0].Reason=="Refit","Retry lost input evidence.");
        }

        private static void TestAssociation()
        {
            var single=Fit("Single");
            var clean=CaliperRingAssociation.Evaluate(single,Datum,new double[]{125,150,173},2,1,54,45);
            Require(clean.Supported && clean.Bands[1].RetainedCount==72 && clean.Stations.All(s=>s.BandIndex==1), "Clean ring support lost.");
            RequireApproximately(clean.Bands[1].MaximumGapDegrees.Value,5,1e-9,"Wrong centered circular gap.");
            var mixed=Fit("Mixed");
            var result=CaliperRingAssociation.Evaluate(mixed,Datum,new double[]{146,155},2,0,24,210);
            Require(mixed.Acceptance==CaliperAcceptance.Accepted && mixed.UsedPointIds.Count==64 && mixed.ExcludedPointIds.Count==8,
                "Fixture must reproduce the accepted mixed fit.");
            Require(!result.Supported && result.Reason=="OtherBandRetained" && result.OtherBandRetainedCount>=24
                && result.UnassignedRetainedCount==0 && result.Bands[0].ObservedCount+result.Bands[1].ObservedCount==72
                && result.Bands.Sum(b=>b.RetainedCount)==64, "Selected mixture or outliers were hidden.");
            foreach (var s in result.Stations)
            {
                Require(s.Retained==mixed.UsedPointIds.Contains(s.StationId), "Retained identity changed.");
                if (s.DatumBearingDegrees>10 && s.DatumBearingDegrees<170) Require(s.BandIndex==0, "Upper/lower polarity assignment error.");
                if (s.DatumBearingDegrees>190 && s.DatumBearingDegrees<350) Require(s.BandIndex==1, "Wrong opposite branch.");
            }
        }

        private static void TestPartial()
        {
            var partial=Fit("Partial");
            var report=CaliperRingAssociation.Evaluate(partial,Datum,new double[]{150},2,0,54,25);
            Require(report.Reason=="TargetGap" && report.Bands[0].MaximumGapDegrees>35 && report.Bands[0].MaximumGapDegrees<45
                && report.Stations.Count(s=>!s.DatumRadiusPx.HasValue)==7, "Wraparound gap/missing stations lost.");
            var count=CaliperRingAssociation.Evaluate(partial,Datum,new double[]{150},2,0,70,60);
            Require(count.Reason=="InsufficientTargetCount", "Count not gated.");
            var unmatched=CaliperRingAssociation.Evaluate(partial,Datum,new double[]{135},2,0,1,360);
            Require(unmatched.UnassignedRetainedCount==65 && unmatched.Reason=="UnassignedRetained" && unmatched.Bands[0].MaximumGapDegrees==null,
                "Off-band retained stations assigned to a ring.");
            var blank=CaliperRingAssociation.Evaluate(Fit("Blank"),Datum,new double[]{150},2,0,1,360);
            Require(blank.Reason=="NoCircleFit" && blank.Stations.Count==72 && blank.Bands[0].RetainedCount==0, "No-fit denominator lost.");
            var unqualified=CaliperRingAssociation.Evaluate(Fit("Unqualified"),Datum,new double[]{150},2,0,54,45);
            Require(unqualified.Reason=="InputQualityNotAccepted", "Unevaluated fit accepted.");
        }

        private static void TestValidation()
        {
            var e=Fit("Single");
            foreach (Action bad in new Action[]{
                ()=>CaliperRingAssociation.Evaluate(null,Datum,new double[]{150},1,0,3,60),
                ()=>CaliperRingAssociation.Evaluate(e,new Point2d(double.NaN,0),new double[]{150},1,0,3,60),
                ()=>CaliperRingAssociation.Evaluate(e,Datum,new double[]{146,150},2,0,3,60),
                ()=>CaliperRingAssociation.Evaluate(e,Datum,new double[]{150,146},1,0,3,60),
                ()=>CaliperRingAssociation.Evaluate(e,Datum,new double[]{150},double.PositiveInfinity,0,3,60),
                ()=>CaliperRingAssociation.Evaluate(e,Datum,new double[]{150},2,1,3,60)})
            {
                try { bad(); } catch(ArgumentException) { continue; }
                throw new InvalidOperationException("Invalid ring contract accepted.");
            }
            var token=new CancellationToken(true);
            try { CaliperRingAssociation.Evaluate(e,Datum,new double[]{150},2,0,3,60,token); }
            catch(OperationCanceledException x) when(x.CancellationToken==token)
            {
                var retry=CaliperRingAssociation.Evaluate(e,Datum,new double[]{150},2,0,3,60);
                Require(retry.Supported, "Valid retry failed.");
                return;
            }
            throw new InvalidOperationException("Canceled association returned.");
        }

        private static Mat WallFrame(bool gaps)
        {
            const int size = 382;
            var image = new Mat(size, size, MatType.CV_8UC1);
            var bytes = new byte[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double dx = x - Datum.X, dy = y - Datum.Y;
                double r = Math.Sqrt(dx * dx + dy * dy), theta = Math.Atan2(dy, dx) * 180 / Math.PI;
                // Quarter-pixel boundary avoids the known equal-response tie on cardinal integer rays.
                double outer = Math.Abs(theta) < 9 ? 143.25 : 150.25;
                double v = 210 - 90 * (Math.Tanh((r - 120.25) / .95) - Math.Tanh((r - outer) / .95));
                if (gaps && Math.Abs(theta - 90) < 14 && r > 135) v = 30;
                bytes[y * size + x] = (byte)Math.Round(v);
            }
            Marshal.Copy(bytes, 0, image.Data, bytes.Length);
            return image;
        }

        private static CaliperMeasurementEvidence WallScan(Mat image, bool outer, double start = 0, double shiftY = 0)
        {
            using var tool = new RotatedCaliperTool();
            tool.SetProperty(new RotatedCaliperToolProperty {
                Shape = CaliperShape.Circle, CenterX = Datum.X, CenterY = Datum.Y + shiftY, Radius = outer ? 150 : 120,
                StationCount = 72, StartAngleDegrees = start, AngularPitchDegrees = 5, ScanLength = 24, ScanSampleCount = 25,
                ContrastWindowSamples = 2, MinimumContrast = 12, Polarity = outer ? CaliperPolarity.Rising : CaliperPolarity.Falling,
                OutlierRemovalEnabled = true, OutlierResidualCutoff = 2, MaximumOutlierIterations = 8,
                QualityGateEnabled = true, MinimumPointCount = 54, MaximumRmsResidual = 2.5, MaximumResidual = 6,
                MaximumCircleGapDegrees = 45, MinimumCircleCoverageDegrees = 315
            });
            using var result = tool.Execute(image);
            return result.CaliperMeasurement;
        }

        private static void TestLocalWall()
        {
            foreach (bool missing in new[] { false, true })
            {
                using var image = WallFrame(missing);
                var outer = WallScan(image, true);
                var inner = WallScan(image, false);
                var profile = CaliperRadialWallProfile.Measure(outer, inner);
                Require(profile.FittedWall.IsMeasured && profile.Stations.Count == 72 && profile.ReversedPairCount == 0,
                    "Expected contained fitted circles.");
                RequireApproximately(profile.FittedWall.MinimumWallThicknessPx.Value, 30, .65, "Outlier-pruned model failed.");
                RequireApproximately(profile.MinimumObserved.SignedSeparationPx.Value, 23, .65, "Observed notch disappeared.");
                RequireApproximately(profile.MinimumRetained.SignedSeparationPx.Value, 30, .65, "Retained and raw support were mixed.");
                RequireApproximately(profile.MinimumObserved.ObservedMinusFitPx.Value, -7, .7, "Same-ray fitted residual lost notch.");
                Require(!profile.MinimumObserved.OuterRetained && profile.MinimumObserved.InnerRetained
                    && profile.MissingPairCount + profile.OrderedPairCount == 72 && profile.RetainedOrderedPairCount < profile.OrderedPairCount,
                    "Lost excluded and missing denominators.");
                Require(missing ? profile.MissingPairCount > 0 : profile.MissingPairCount == 0, "Incorrect outer occlusion coverage.");
                Require(profile.Stations.Where(s => s.SignedSeparationPx == null).All(s => s.Outer.EdgePoint == null && s.Inner.EdgePoint != null),
                    "Missing outer edge attributed to inner wall.");
                Require(profile.Stations.Where(s => s.SignedSeparationPx == null).All(s => s.FittedSeparationPx.HasValue && !s.ObservedMinusFitPx.HasValue),
                    "Missing pair acquired an observation from the model.");
            }
        }

        private static void TestPairing()
        {
            using var image = WallFrame(false);
            var outer = WallScan(image, true);
            var inner = WallScan(image, false);
            var reversed = CaliperRadialWallProfile.Measure(inner, outer);
            Require(reversed.ReversedPairCount == 72 && reversed.MinimumObserved == null && reversed.MinimumRetained == null,
                "Reversed walls produced a dimension.");
            var same = CaliperRadialWallProfile.Measure(outer, outer);
            Require(same.MinimumObserved.SignedSeparationPx == 0 && same.MinimumObserved.StationId == 0 && !same.FittedWall.IsMeasured,
                "Coincidence or tie misrepresented.");
            RequireThrows<ArgumentException>(() => CaliperRadialWallProfile.Measure(outer, WallScan(image, false, start: 2)));
            RequireThrows<ArgumentException>(() => CaliperRadialWallProfile.Measure(outer, WallScan(image, false, shiftY: 1)));
            RequireThrows<OperationCanceledException>(() => CaliperRadialWallProfile.Measure(outer, inner, new CancellationToken(true)));
            Require(CaliperRadialWallProfile.Measure(outer, inner).OrderedPairCount == 72, "Valid pairing retry failed.");
        }
    }
}
