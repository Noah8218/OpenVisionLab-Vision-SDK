using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Tests one supplied integer shift against every other shift with a fixed reference and componentwise
    /// bounded observed Gray8 levels. The certificate concerns the highest correlation bin, independent of any acceptance gates.</summary>
    public sealed class CircularShiftDominance
    {
        private CircularShiftDominance(string status,int hypothesis,double limit,double guard,bool exact,int? competitor,
            double? advantage,double? witnessAdvantage,double[] witness,CircularSupportCoverage possible)
        {
            Status=status;HypothesisIndex=hypothesis;ObservedMaximumChange=limit;RoundoffAllowance=guard;ExactIntegerArithmetic=exact;
            WorstCompetitorIndex=competitor;MaximumNormalizedAdvantage=advantage;WitnessNormalizedAdvantage=witnessAdvantage;
            WitnessObserved=Array.AsReadOnly(witness??Array.Empty<double>());NotExcludedAgainstHypothesis=possible;
        }
        public string Status { get; }
        public int HypothesisIndex { get; }
        /// <summary>Declared scalar limit or, for explicit bin intervals, the largest endpoint distance from the supplied observation.</summary>
        public double ObservedMaximumChange { get; }
        /// <summary>The reference and observation levels and the stated limit admit exact integer endpoint dot products.</summary>
        public bool ExactIntegerArithmetic { get; }
        public double RoundoffAllowance { get; }
        /// <summary>All other bins compete here, including neighbors that are not separate local maxima.</summary>
        public int? WorstCompetitorIndex { get; }
        /// <summary>Worst competitor-minus-hypothesis dot-product advantage, divided by sample count, reference
        /// range and admissible observation range. This is a dimensionless ranking margin, not an NCC score.</summary>
        public double? MaximumNormalizedAdvantage { get; }
        public double? WitnessNormalizedAdvantage { get; }
        /// <summary>A bounded observation favoring the reported competitor, or an admissible constant for FlatWitness.</summary>
        public IReadOnlyList<double> WitnessObserved { get; }
        /// <summary>Includes the hypothesis and competitors that cannot be eliminated by comparison to it.
        /// A competitor beating the hypothesis need not beat every other bin.</summary>
        public CircularSupportCoverage NotExcludedAgainstHypothesis { get; }

        public static CircularShiftDominance Evaluate(IReadOnlyList<double> reference,IReadOnlyList<double> observed,
            int shiftBins,double observedMaximumChange,CancellationToken cancellationToken=default)
        {
            if(!(observedMaximumChange>=0 && observedMaximumChange<double.PositiveInfinity))
                throw new ArgumentOutOfRangeException(nameof(observedMaximumChange));
            return Compare(reference,observed,shiftBins,observedMaximumChange,null,null,cancellationToken);
        }

        /// <summary>Compares one shift with all rivals for independently varying Gray8 levels between inclusive
        /// minimum[i] and maximum[i]. The supplied nominal level must be inside every interval.
        /// A witness from this box need not be obtainable by a single physical or geometric perturbation.</summary>
        public static CircularShiftDominance EvaluateBounds(IReadOnlyList<double> reference,IReadOnlyList<double> observed,
            IReadOnlyList<double> minimum,IReadOnlyList<double> maximum,int shiftBins,CancellationToken cancellationToken=default)
        {
            if(minimum==null)throw new ArgumentNullException(nameof(minimum));
            if(maximum==null)throw new ArgumentNullException(nameof(maximum));
            return Compare(reference,observed,shiftBins,null,minimum,maximum,cancellationToken);
        }

        private static CircularShiftDominance Compare(IReadOnlyList<double> reference,IReadOnlyList<double> observed,
            int shiftBins,double? uniform,IReadOnlyList<double> minimum,IReadOnlyList<double> maximum,CancellationToken cancellationToken)
        {
            int n=CircularProfileAlignment.ValidatePair(reference,observed);
            if(!uniform.HasValue && (minimum.Count!=n || maximum.Count!=n))throw new ArgumentException("Expected one inclusive interval per bin.");
            cancellationToken.ThrowIfCancellationRequested();
            int h=shiftBins%n;if(h<0)h+=n;
            var r=new double[n];var o=new double[n];var lo=new double[n];var hi=new double[n];
            double observedMaximumChange=uniform??0;
            bool exact=observedMaximumChange==Math.Truncate(observedMaximumChange);
            double minR=255,maxR=0,minO=255,maxO=0,minLo=255,maxHi=0,commonLo=0,commonHi=255;
            for(int i=0;i<n;i++)
            {
                r[i]=reference[i];o[i]=observed[i];
                if (!(r[i] >= 0 && r[i] <= 255)) throw new ArgumentOutOfRangeException(nameof(reference), "Expected finite Gray8 samples.");
                if (!(o[i] >= 0 && o[i] <= 255)) throw new ArgumentOutOfRangeException(nameof(observed), "Expected finite Gray8 samples.");
                lo[i]=uniform.HasValue?Math.Max(0,o[i]-uniform.Value):minimum[i];
                hi[i]=uniform.HasValue?Math.Min(255,o[i]+uniform.Value):maximum[i];
                if (!(lo[i] >= 0 && lo[i] <= o[i]))
                    throw new ArgumentOutOfRangeException(nameof(minimum), "Expected a Gray8 lower bound at or below the observation.");
                if (!(hi[i] >= o[i] && hi[i] <= 255))
                    throw new ArgumentOutOfRangeException(nameof(maximum), "Expected a Gray8 upper bound at or above the observation.");
                if(!uniform.HasValue)observedMaximumChange=Math.Max(observedMaximumChange,Math.Max(o[i]-lo[i],hi[i]-o[i]));
                minR=Math.Min(minR,r[i]);maxR=Math.Max(maxR,r[i]);minO=Math.Min(minO,o[i]);maxO=Math.Max(maxO,o[i]);
                minLo=Math.Min(minLo,lo[i]);maxHi=Math.Max(maxHi,hi[i]);
                commonLo=Math.Max(commonLo,lo[i]);commonHi=Math.Min(commonHi,hi[i]);
                exact&=r[i]==Math.Truncate(r[i]) && o[i]==Math.Truncate(o[i]) && lo[i]==Math.Truncate(lo[i]) && hi[i]==Math.Truncate(hi[i]);
            }
            if(maxR==minR)return new CircularShiftDominance("FlatReference",h,observedMaximumChange,0,exact,null,null,null,null,null);
            if(commonLo<=commonHi || uniform.HasValue && maxO-minO<=2*uniform.Value)
            {
                double value=commonLo+(commonHi-commonLo)*.5;
                var flat=Enumerable.Repeat(value,n).ToArray();
                bool admissible=commonLo<=commonHi && (!uniform.HasValue || flat.Select((v,i)=>Math.Abs(v-o[i])<=uniform.Value).All(ok=>ok));
                return new CircularShiftDominance(admissible?"FlatWitness":"NumericallyUnresolved",h,observedMaximumChange,0,exact,
                    null,null,null,admissible?flat:null,null);
            }

            double rangeR=maxR-minR,rangeO=maxHi-minLo;
            const double eps=2.2204460492503131e-16;
            double endpointError=uniform>0?4*eps*maxHi/rangeO:0;
            double guard=exact?0:Math.Min(2,32*n*eps+endpointError);
            double worst=double.NegativeInfinity;int rival=-1;
            var possible=new bool?[n];possible[h]=true;
            double Advantage(int other,double[] witness)
            {
                long integerSum=0;double sum=0,correction=0;
                int from=(n-h)%n,to=(n-other)%n;
                for(int k=0;k<n;k++)
                {
                    double diff=r[to]-r[from];
                    double level=witness!=null?witness[k]:diff>0?hi[k]:diff<0?lo[k]:o[k];
                    if(exact) integerSum+=(long)diff*(long)level;
                    else
                    {
                        // Fixed centering and positive scales preserve the difference between the
                        // two cyclic numerators. Both normalized denominators are identical.
                        double term=(diff/rangeR)*((level-minLo)/rangeO-.5)-correction;
                        double next=sum+term;
                        correction=(next-sum)-term;sum=next;
                    }
                    if(++from==n)from=0;
                    if(++to==n)to=0;
                }
                return exact?integerSum/(n*rangeR*rangeO):sum/n;
            }
            for(int t=0;t<n;t++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if(t==h)continue;
                double gain=Advantage(t,null);
                possible[t]=gain>=-guard;
                if(gain>worst){worst=gain;rival=t;}
            }
            var adversary=new double[n];
            for(int k=0;k<n;k++)
            {
                double difference=r[(k-rival+n)%n]-r[(k-h+n)%n];
                double v=difference>0?hi[k]:difference<0?lo[k]:o[k];
                // Clamp a rounded endpoint one representable step inward when necessary.
                if(uniform.HasValue && Math.Abs(v-o[k])>uniform.Value)
                    v=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v)+(v>o[k]?-1L:1L));
                adversary[k]=v;
            }
            double realized=Advantage(rival,adversary);
            string status;
            if(worst < -guard)status="UniqueForAll";
            else if(realized > guard)status="OvertakenByWitness";
            else if(exact && worst==0 && realized==0)status="TiedMaximumWitness";
            else if(Enumerable.Range(0,n).All(i=>r[i]==r[(i+h-rival+n)%n]))status="IdenticalReferenceShift";
            else status="NumericallyUnresolved";
            return new CircularShiftDominance(status,h,observedMaximumChange,guard,exact,rival,worst,realized,adversary,
                CircularSupportCoverage.Evaluate(possible,0,cancellationToken));
        }
    }
}
