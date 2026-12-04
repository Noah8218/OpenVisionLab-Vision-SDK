using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class CircularProfileStabilitySmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Circular stability exhaustive integer perturbation bounds and winning bins",TestBoundOracle);
            yield return new SmokeCase("Circular stability single broad peak, wrap and repeated symmetry",TestBroadPeak);
            yield return new SmokeCase("Circular stability flat-admissible, norm-only limitation and recovery",TestLimits);
            yield return new SmokeCase("Fixed reference dominance exact endpoint enumeration and attainable witnesses",TestDominanceOracle);
            yield return new SmokeCase("Fixed reference dominance tie, flat, fractional reversal and recovery",TestDominanceLimits);
            yield return new SmokeCase("Directional intensity intervals exact enumeration, asymmetric clipping and retry",TestDirectionalBounds);
        }

        private static HashSet<int> Possible(CircularProfileStability e)
        {
            var bins=new HashSet<int>();
            foreach(var run in e.PossibleMaxima.Runs.Where(x=>x.Supported==true))
                for(int j=0;j<run.Count;j++)bins.Add((run.FirstIndex+j)%e.SampleCount);
            return bins;
        }

        private static void TestBoundOracle()
        {
            int[] reference={24,47,103,60,32},observed={37,32,49,101,54};
            var e=CircularProfileStability.Evaluate(reference.Select(v=>(double)v).ToArray(),observed.Select(v=>(double)v).ToArray(),2,3);
            Require(e.Status=="Bounded","Unexpected variance condition.");
            var possible=Possible(e);
            int n=reference.Length;
            for(int mask=0;mask<(1<<(2*n));mask++)
            {
                int[] a=new int[n],b=new int[n];
                for(int i=0;i<n;i++)
                {
                    a[i]=reference[i]+(((mask>>i)&1)==0?-2:2);
                    b[i]=observed[i]+(((mask>>(i+n))&1)==0?-3:3);
                }
                long sa=a.Sum(),sb=b.Sum();
                double denom=Math.Sqrt((n*a.Sum(v=>(long)v*v)-sa*sa)*(n*b.Sum(v=>(long)v*v)-sb*sb));
                long[] numerators=new long[n];
                for(int shift=0;shift<n;shift++)
                {
                    long dot=0;
                    for(int j=0;j<n;j++)dot+=(long)a[j]*b[(j+shift)%n];
                    numerators[shift]=n*dot-sa*sb;
                    double score=numerators[shift]/denom;
                    Require(score>=e.LowerBounds[shift]-1e-12 && score<=e.UpperBounds[shift]+1e-12,"Exact perturbed score escaped its interval.");
                }
                long max=numerators.Max();
                for(int i=0;i<n;i++)if(numerators[i]==max)Require(possible.Contains(i),"A realizable maximizer was excluded.");
            }
        }

        private static void TestBroadPeak()
        {
            double[] a=Enumerable.Range(0,360).Select(i=>128+20*Math.Cos(i*Math.PI/180)).ToArray();
            var zero=CircularProfileStability.Evaluate(a,a,0,0);
            Require(Possible(zero).SetEquals(new[]{0}),"Zero-perturbation maximum is unique.");
            var e=CircularProfileStability.Evaluate(a,a,0,1);
            var admissible=Possible(e);
            Require(admissible.Contains(357)&&admissible.Contains(3)&&admissible.Count<90,"Seam region incorrect.");
            var run=e.PossibleMaxima.Runs.Single(r=>r.Supported==true);
            Require(run.FirstIndex>run.LastIndex,"Seam-crossing possible bins split.");
            foreach(int sign in new[]{-1,1})
            {
                var shifted=a.Select((v,i)=>v+sign*Math.Sin(i*Math.PI/180)).ToArray();
                var result=CircularProfileAlignment.Measure(a,shifted,.9,.06);
                Require(result.AngleDegrees==sign*3 && result.AlternativeCorrelation==null && result.Correlation>.99999,
                    "Expected high solitary maxima to move under a bounded perturbation.");
            }
            double[] twice={20,80,40,20,80,40};
            var symmetric=CircularProfileStability.Evaluate(twice,twice,0,0);
            Require(Possible(symmetric).SetEquals(new[]{0,3}) && symmetric.PossibleMaxima.Runs.Count(r=>r.Supported==true)==2,
                "True repeated symmetry conflated with one broad peak.");
        }

        private static void TestLimits()
        {
            double[] a={0,0,4,4},b={10,14,19,12};
            var flat=CircularProfileStability.Evaluate(a,b,2,0);
            Require(flat.Status=="FlatWithinBounds"&&flat.ReferenceCanBeFlat&&!flat.ObservedCanBeFlat&&flat.PossibleMaxima==null&&flat.LowerBounds.Count==0,
                "A common admissible constant produced false correlation bounds.");
            double[] sparse=new double[100];sparse[0]=100;
            var weak=CircularProfileStability.Evaluate(sparse,sparse,10,0);
            Require(weak.Status=="NormBoundUninformative"&&!weak.ReferenceCanBeFlat&&weak.PossibleMaxima.SupportedCount==100 &&
                weak.LowerBounds.All(v=>v==-1)&&weak.UpperBounds.All(v=>v==1),"Conservative norm limit falsely declared flat.");
            Require(CircularProfileStability.Evaluate(new double[4],b,0,0).Status=="NominalFlat","Missing baseline variance ignored.");
            RequireThrows<ArgumentOutOfRangeException>(()=>CircularProfileStability.Evaluate(a,b,-1,0));
            RequireThrows<OperationCanceledException>(()=>CircularProfileStability.Evaluate(a,b,0,1,new CancellationToken(true)));
            Require(CircularProfileStability.Evaluate(a,b,0,0).Status=="Bounded","Valid retry failed.");
        }

        private static void TestDominanceOracle()
        {
            int[] a={0,40,255,80,20},b={254,2,30,83,90};
            int n=a.Length,limit=4;
            var da=a.Select(v=>(double)v).ToArray();var db=b.Select(v=>(double)v).ToArray();
            for(int h=0;h<n;h++)
            {
                var report=CircularShiftDominance.Evaluate(da,db,h-n,limit);
                var best=Enumerable.Repeat(long.MinValue,n).ToArray();
                for(int mask=0;mask<(1<<n);mask++)
                {
                    int[] v=b.Select((x,i)=>Math.Max(0,Math.Min(255,x+(((mask>>i)&1)==0?-limit:limit)))).ToArray();
                    long[] dot=Enumerable.Range(0,n).Select(t=>Enumerable.Range(0,n).Sum(k=>(long)a[k]*v[(k+t)%n])).ToArray();
                    for(int t=0;t<n;t++)best[t]=Math.Max(best[t],dot[t]-dot[h]);
                }
                long maximum=best.Where((_,i)=>i!=h).Max();
                string expected=maximum<0?"UniqueForAll":maximum>0?"OvertakenByWitness":"TiedMaximumWitness";
                Require(report.HypothesisIndex==h && report.Status==expected && report.ExactIntegerArithmetic &&
                    report.NotExcludedAgainstHypothesis.SupportedCount==best.Count(v=>v>=0),"Wrong endpoint-box maximum.");
                int winner=report.WorstCompetitorIndex.Value;
                long difference=0;
                for(int k=0;k<n;k++)
                {
                    int value=(int)report.WitnessObserved[k];
                    Require(value>=0 && value<=255 && Math.Abs(value-b[k])<=limit,"Witness exceeds declared box.");
                    difference+=(a[(k-winner+n)%n]-a[(k-h+n)%n])*(long)value;
                }
                Require(difference==maximum,"Returned observation did not realize the extremum.");
            }
        }

        private static void TestDirectionalBounds()
        {
            double[] a={40,90,1,110,20},b={10,75,250,38,48},lo={0,75,245,17,48},hi={20,75,255,39,83};
            int n=a.Length;
            for(int h=0;h<n;h++)
            {
                var max=Enumerable.Repeat(long.MinValue,n).ToArray();
                for(int mask=0;mask<(1<<n);mask++)
                {
                    var v=Enumerable.Range(0,n).Select(i=>(int)(((mask>>i)&1)==0?lo[i]:hi[i])).ToArray();
                    var dot=Enumerable.Range(0,n).Select(t=>Enumerable.Range(0,n).Sum(i=>(long)a[i]*v[(i+t)%n])).ToArray();
                    for(int t=0;t<n;t++)max[t]=Math.Max(max[t],dot[t]-dot[h]);
                }
                var e=CircularShiftDominance.EvaluateBounds(a,b,lo,hi,h-n);
                int rival=e.WorstCompetitorIndex.Value;
                var q=e.WitnessObserved;
                Require(e.ExactIntegerArithmetic && q.Select((v,i)=>lo[i]<=v && v<=hi[i]).All(v=>v),"Escaped individual endpoints.");
                long realized=Enumerable.Range(0,n).Sum(i=>(long)(a[(i-rival+n)%n]-a[(i-h+n)%n])*(long)q[i]);
                Require(realized==max.Where((_,i)=>i!=h).Max() && e.NotExcludedAgainstHypothesis.SupportedCount==max.Count(v=>v>=0),
                    "Worst asymmetric box gain differs from enumeration.");
            }
            double[] impulse={255,0,0,0},nom={10,8,1,1};
            var narrow=CircularShiftDominance.EvaluateBounds(impulse,nom,new[]{10d,0,0,0},new[]{10d,9,4,3},0);
            Require(narrow.Status=="UniqueForAll" && narrow.ObservedMaximumChange==8 &&
                CircularShiftDominance.Evaluate(impulse,nom,0,8).Status=="FlatWitness","Individual interval information was discarded.");
            var flat=CircularShiftDominance.EvaluateBounds(impulse,nom,new[]{8d,8,0,0},new[]{10d,8,9,8},0);
            Require(flat.Status=="FlatWitness" && flat.WitnessObserved.All(v=>v==8),"Missed common reachable level.");
            RequireThrows<ArgumentOutOfRangeException>(()=>CircularShiftDominance.EvaluateBounds(a,b,hi,lo,0));
            RequireThrows<ArgumentException>(()=>CircularShiftDominance.EvaluateBounds(a,b,new double[1],hi,0));
            RequireThrows<OperationCanceledException>(()=>CircularShiftDominance.EvaluateBounds(a,b,lo,hi,0,new CancellationToken(true)));
            Require(CircularShiftDominance.EvaluateBounds(a,b,b,b,1).RoundoffAllowance==0,"Exact point-box recovery failed.");
        }

        private static void TestDominanceLimits()
        {
            double[] impulse={255,0,0,0};
            Require(CircularShiftDominance.Evaluate(impulse,new double[]{10,8,0,0},0,1).Status=="TiedMaximumWitness","Exact endpoint tie missed.");
            var flat=CircularShiftDominance.Evaluate(impulse,new double[]{12,10,12,10},0,1);
            Require(flat.Status=="FlatWitness"&&flat.WitnessObserved.All(v=>v==11)&&flat.NotExcludedAgainstHypothesis==null,"Flat witness fabricated an ordering.");
            Require(CircularShiftDominance.Evaluate(new double[4],impulse,0,0).Status=="FlatReference","Flat template ranked.");
            double[] sinusoid=Enumerable.Range(0,360).Select(i=>128+20*Math.Cos(i*Math.PI/180)).ToArray();
            var change=CircularShiftDominance.Evaluate(sinusoid,sinusoid,0,1);
            Require(change.Status=="OvertakenByWitness" && change.WitnessNormalizedAdvantage>change.RoundoffAllowance,
                "Coherent bounded perturbation did not overturn the nominal peak.");
            var result=CircularProfileAlignment.Measure(sinusoid,change.WitnessObserved,.7,0);
            Require(result.AngleDegrees.HasValue && result.AngleDegrees!=0, "Perturbed profile still selected the nominal angle.");
            RequireThrows<ArgumentOutOfRangeException>(()=>CircularShiftDominance.Evaluate(sinusoid,sinusoid,0,double.NaN));
            RequireThrows<OperationCanceledException>(()=>CircularShiftDominance.Evaluate(sinusoid,sinusoid,0,1,new CancellationToken(true)));
            Require(CircularShiftDominance.Evaluate(impulse,impulse,0,0).Status=="UniqueForAll","Direct comparison retry failed.");
        }
    }
}
