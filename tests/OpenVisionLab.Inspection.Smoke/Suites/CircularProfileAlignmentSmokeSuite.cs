using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class CircularProfileAlignmentSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Circular profile alignment signed rotation, gain and seam", TestRotations);
            yield return new SmokeCase("Circular profile alignment competing maxima, flat and poor fits", TestRejection);
            yield return new SmokeCase("Circular profile alignment malformed input, cancellation and recovery", TestRecovery);
            yield return new SmokeCase("Circular profile alignment exact impulse plateau topology", TestImpulsePlateaus);
            yield return new SmokeCase("Circular residual sliding occlusion independent of coordinate origin", TestResidualOrigins);
            yield return new SmokeCase("Circular residual missing windows, shifts, flat input and recovery", TestResidualWindows);
            yield return new SmokeCase("Circular support coverage equal counts, distinct gap and seam runs", TestCircularCoverage);
            yield return new SmokeCase("Circular support coverage missing, single and empty schedules", TestCoverageBoundaries);
            foreach (var test in CircularProfileStabilitySmokeSuite.Cases()) yield return test;
            foreach (var test in AnnularGrayProfileSmokeSuite.Cases()) yield return test;
        }

        private static double[] Signal(double shift, int cycles, int count = 360)
        {
            return Enumerable.Range(0, count).Select(i => 120 + 53 * Math.Cos((i * 360.0 / count - shift) * cycles * Math.PI / 180)).ToArray();
        }

        private static void TestRotations()
        {
            double[] model = Signal(0, 1);
            foreach (int angle in new[] { 0, 1, -1, 37, -84, 179, -180 })
            {
                var observed = Signal(angle, 1).Select(v => 17 + 0.6 * v).ToArray();
                var match = CircularProfileAlignment.Measure(model, observed, .99, .05);
                Require(match.AngleDegrees == angle && match.Correlation > .999999999 && match.AlternativeCorrelation == null
                    && match.AlternativeAngleDegrees == null, "Single-harmonic sign, peak or seam error at " + angle);
            }
            var odd = CircularProfileAlignment.Measure(Signal(0, 1, 9), Signal(-160, 1, 9), .99, .05);
            Require(odd.AngleDegrees == -160, "Odd-length sampling grid.");
        }

        private static void TestRejection()
        {
            var repeat = CircularProfileAlignment.Measure(Signal(0, 2), Signal(16, 2), .9, 0);
            Require(repeat.AngleDegrees == null && repeat.Reason == "AmbiguousPeak" && repeat.AlternativeCorrelation > .99999
                && (repeat.AlternativeAngleDegrees == 16 || repeat.AlternativeAngleDegrees == -164), "Missing 180-degree competitor.");
            var flat = CircularProfileAlignment.Measure(Signal(0, 1), new double[360], 0, 0);
            Require(flat.AngleDegrees == null && flat.Correlation == null && flat.Reason == "FlatProfile", "Flat input fabricated a peak.");
            var low = CircularProfileAlignment.Measure(Signal(0, 1), Signal(0, 3), .8, .05);
            Require(low.AngleDegrees == null && low.Correlation < .01, "Unrelated harmonics passed.");
            // Direct sums have a connected two-bin maximum spanning indices 5,0.
            double[] spike = { 1, 0, 0, 0, 0, 0 }, plateau = { 1, 0, 0, 0, 0, 1 };
            var wrapped = CircularProfileAlignment.Measure(spike, plateau, .5, .05);
            Require(wrapped.AngleDegrees.HasValue && (wrapped.AngleDegrees == -60 || wrapped.AngleDegrees == 0)
                && !(wrapped.AlternativeCorrelation > .5), "One peak split across the seam.");
        }

        private static void TestImpulsePlateaus()
        {
            foreach (int n in new[] { 6, 9, 12, 17, 32, 64, 73, 180, 360, 721 })
            {
                double[] impulse = new double[n];
                impulse[0] = 201;
                foreach (int width in new[] { 1, 2, 3 })
                {
                    // Exact uncentered cross product is 201 * observed[shift]. Neither
                    // centering nor a positive common divisor changes its two plateaus.
                    double[] observed = new double[n];
                    for (int j = 0; j < width; j++) observed[(n - 1 + j) % n] = 173;
                    var result = CircularProfileAlignment.Measure(impulse, observed, -1, .01);
                    Require(result.AlternativeCorrelation == null && result.AlternativeAngleDegrees == null, "Spurious plateau competitor.");
                    if (width == 3) Require(result.AngleDegrees == null && result.Reason == "AmbiguousPeak", "Wide plateau reported an angle.");
                    else RequireApproximately(result.AngleDegrees.Value, -360.0 / n, 1e-10, "Wrong seam plateau representative.");
                }
            }
            double[] reference = new double[12], twoPeaks = new double[12];
            reference[0] = 200; twoPeaks[1] = 100; twoPeaks[7] = .00001;
            var small = CircularProfileAlignment.Measure(reference, twoPeaks, -1, .01);
            Require(small.AngleDegrees == 30 && small.AlternativeAngleDegrees == -150 && small.AlternativeCorrelation.HasValue,
                "A genuine small peak above the arithmetic error bound was discarded.");
        }

        private static void TestResidualOrigins()
        {
            double? stable = null;
            foreach (int origin in new[] { 0, 5, 10, 15, 20, 25, 359 })
            {
                double[] a = new double[360], b = new double[360];
                for (int i = 0; i < 360; i++)
                {
                    int u = (i - origin + 360) % 360;
                    double angle = u * Math.PI / 180;
                    a[i] = 125 + 49 * Math.Cos(angle) + 24 * Math.Cos(3 * angle + .4);
                    b[i] = a[i] - (u < 18 ? 75 : 0);
                }
                var pose = CircularProfileAlignment.Measure(a,b,.72,.06);
                Require(pose.AngleDegrees == -4, "Shift changed for the same damaged shape.");
                var residual = CircularProfileResidual.Evaluate(a,b,-4,30);
                Require(residual.JointSampleCount == 360 && residual.FullyObservedWindowCount == 360
                    && residual.MaximumWindowRms > 1.1, "Reindexing masked the local disagreement.");
                double ma = a.Average(), mb = b.Average();
                double sa = Math.Sqrt(a.Average(v => (v-ma)*(v-ma))), sb = Math.Sqrt(b.Average(v => (v-mb)*(v-mb)));
                for (int i = 0; i < 360; i++)
                {
                    double squared = 0;
                    for (int j = 0; j < 30; j++)
                    {
                        int k = (i+j)%360;
                        double e = (a[k]-ma)/sa - (b[(k+356)%360]-mb)/sb;
                        squared += e*e;
                    }
                    RequireApproximately(residual.WindowRms[i].Value,Math.Sqrt(squared/30),1e-10,"Sliding oracle differs.");
                }
                if (stable.HasValue) RequireApproximately(residual.MaximumWindowRms.Value,stable.Value,1e-12,"Maximum depends on zero direction.");
                stable = residual.MaximumWindowRms;
            }
        }

        private static void TestResidualWindows()
        {
            double[] a = { 0, 20, 45, 80, double.NaN, 20, 11, 6 };
            double[] b = { 17, 27, 39.5, 57, 0, 27, 22.5, 20 };
            var partial = CircularProfileResidual.Evaluate(a,b,int.MinValue,3);
            Require(partial.JointSampleCount == 7 && partial.FullyObservedWindowCount == 5 && partial.MaximumWindowRms < 1e-12
                && Enumerable.Range(0,8).Where(i => !partial.WindowRms[i].HasValue).SequenceEqual(new[] {2,3,4}),
                "Missing pair bridged, or offset/contrast changed the result.");
            var all = CircularProfileResidual.Evaluate(a,b,0,8);
            Require(all.OverallRms.HasValue && all.MaximumWindowRms == null && all.MaximumWindowStart == null, "No full window was measured.");
            var flat = CircularProfileResidual.Evaluate(a,new double[8],0,2);
            Require(flat.FullyObservedWindowCount == 6 && flat.OverallRms == null && flat.WindowRms.All(v=>v==null), "Flat or incomplete evidence fabricated.");
            var empty = CircularProfileResidual.Evaluate(Enumerable.Repeat(double.NaN,8).ToArray(),b,0,2);
            Require(empty.JointSampleCount == 0 && empty.FullyObservedWindowCount == 0 && empty.OverallRms == null, "Missing evidence lost.");
            RequireThrows<ArgumentOutOfRangeException>(()=>CircularProfileResidual.Evaluate(a,b,0,0));
            b[4] = double.PositiveInfinity;
            RequireThrows<ArgumentOutOfRangeException>(()=>CircularProfileResidual.Evaluate(a,b,0,1));
            RequireThrows<OperationCanceledException>(()=>CircularProfileResidual.Evaluate(a,b,0,1,new CancellationToken(true)));
            b[4] = 0;
            Require(CircularProfileResidual.Evaluate(a,b,0,1).FullyObservedWindowCount == 7, "Retry failed.");
        }

        private static void TestCircularCoverage()
        {
            bool?[] adjacent=Enumerable.Range(0,36).Select(i=>(bool?)(i>4 && i<32)).ToArray();
            bool?[] distributed=Enumerable.Range(0,36).Select(i=>(bool?)(i%4!=0)).ToArray();
            var a=CircularSupportCoverage.Evaluate(adjacent);
            var b=CircularSupportCoverage.Evaluate(distributed);
            Require(a.SupportedCount==27 && b.SupportedCount==27 && a.MaximumGapDegrees==100 && b.MaximumGapDegrees==20,
                "Direction count cannot distinguish the uncovered arc.");
            var seam=a.Runs.Single(r=>r.Supported==false);
            Require(seam.FirstIndex==32 && seam.LastIndex==4 && seam.Count==9 && seam.SampledSpanDegrees==80 &&
                a.GapFromIndex==31 && a.GapToIndex==5,"Uncovered seam interval was split or mismeasured.");
            var shifted=CircularSupportCoverage.Evaluate(adjacent,-90);
            Require(shifted.MaximumGapDegrees==100 && shifted.Runs.Single(r=>r.Supported==false).FirstDegrees==230,
                "Global phase changed angular coverage.");
        }

        private static void TestCoverageBoundaries()
        {
            var empty=CircularSupportCoverage.Evaluate(Array.Empty<bool?>());
            Require(empty.SampleCount==0 && empty.Runs.Count==0 && empty.MaximumGapDegrees==null,"Empty ring manufactured endpoints.");
            var absent=CircularSupportCoverage.Evaluate(new bool?[]{false,null,null,false});
            Require(absent.SupportedCount==0 && absent.ObservedCount==2 && absent.MissingCount==2 && absent.UnsupportedCount==2 &&
                absent.MaximumGapDegrees==null && absent.Runs.Count==2 && absent.Runs.Single(r=>r.Supported==false).FirstIndex==3,
                "Missing and unsupported directions merged.");
            var one=CircularSupportCoverage.Evaluate(new bool?[]{null,null,true,null});
            Require(one.MaximumGapDegrees==360 && one.GapFromIndex==2 && one.GapToIndex==2 && one.ObservedCount==1,"Single observed support lost.");
            bool?[] all={true,true,true,true};
            var snapshot=CircularSupportCoverage.Evaluate(all);
            all[0]=false;
            Require(snapshot.MaximumGapDegrees==90 && snapshot.Runs.Count==1 && snapshot.Runs[0].Count==4 && snapshot.Runs[0].SampledSpanDegrees==270,
                "Full-ring samples or evidence lifetime changed.");
            RequireThrows<ArgumentOutOfRangeException>(()=>CircularSupportCoverage.Evaluate(all,double.NaN));
            RequireThrows<OperationCanceledException>(()=>CircularSupportCoverage.Evaluate(all,0,new CancellationToken(true)));
            Require(CircularSupportCoverage.Evaluate(all).SupportedCount==3,"Valid coverage retry failed.");
        }

        private static void TestRecovery()
        {
            double[] p = Signal(0, 1);
            foreach (Action invalid in new Action[] {
                () => CircularProfileAlignment.Measure(null, p, 0, 0),
                () => CircularProfileAlignment.Measure(p, new double[2], 0, 0),
                () => CircularProfileAlignment.Measure(new double[4097], new double[4097], 0, 0),
                () => CircularProfileAlignment.Measure(new double[3], new[] { 0, 1, double.NaN }, 0, 0),
                () => CircularProfileAlignment.Measure(p, p, double.NaN, 0),
                () => CircularProfileAlignment.Measure(p, p, 0, -1) })
            {
                try { invalid(); }
                catch (ArgumentException) { continue; }
                throw new InvalidOperationException("Malformed input accepted.");
            }
            var token = new CancellationToken(true);
            try { CircularProfileAlignment.Measure(p, p, 0, 0, token); }
            catch (OperationCanceledException e) when (e.CancellationToken == token)
            {
                Require(CircularProfileAlignment.Measure(p, p, .9, .1).AngleDegrees == 0, "Valid retry failed.");
                return;
            }
            throw new InvalidOperationException("Missing caller cancellation.");
        }
    }
}
