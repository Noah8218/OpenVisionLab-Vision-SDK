using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Deterministic score bounds and a superset of possible winning circular bins under declared
    /// per-sample Gray8 perturbations. No probability, physical error, new pose, or acceptance is inferred.</summary>
    public sealed class CircularProfileStability
    {
        private CircularProfileStability(string status,int count,double limitA,double limitB,double sdA,double sdB,bool flatA,bool flatB,
            double[] nominal,double[] lower=null,double[] upper=null,double? floor=null,CircularSupportCoverage possible=null)
        {
            Status=status; SampleCount=count; ReferenceStandardDeviation=sdA; ObservedStandardDeviation=sdB;
            ReferenceMaximumChange=limitA; ObservedMaximumChange=limitB;
            ReferenceCanBeFlat=flatA; ObservedCanBeFlat=flatB;
            NominalScores=Array.AsReadOnly(nominal??Array.Empty<double>());
            LowerBounds=Array.AsReadOnly(lower??Array.Empty<double>()); UpperBounds=Array.AsReadOnly(upper??Array.Empty<double>());
            BestCorrelationFloor=floor; PossibleMaxima=possible;
        }

        public string Status { get; }
        public int SampleCount { get; }
        public double ReferenceMaximumChange { get; }
        public double ObservedMaximumChange { get; }
        public double ReferenceStandardDeviation { get; }
        public double ObservedStandardDeviation { get; }
        public bool ReferenceCanBeFlat { get; }
        public bool ObservedCanBeFlat { get; }
        public IReadOnlyList<double> NominalScores { get; }
        public IReadOnlyList<double> LowerBounds { get; }
        public IReadOnlyList<double> UpperBounds { get; }
        public double? BestCorrelationFloor { get; }
        /// <summary>True bins cannot be eliminated as maximal by these bounds. A retained bin need not be attainable.
        /// Null when a flat input is admissible and correlation need not be defined.</summary>
        public CircularSupportCoverage PossibleMaxima { get; }

        /// <summary>Each sample may change by at most its profile's specified nonnegative finite amount, staying in [0,255].
        /// All shifts are tested with the same sign convention as CircularProfileAlignment. No independence assumption is made.</summary>
        public static CircularProfileStability Evaluate(IReadOnlyList<double> reference,IReadOnlyList<double> observed,
            double referenceMaximumChange,double observedMaximumChange,CancellationToken cancellationToken=default)
        {
            int n=CircularProfileAlignment.ValidatePair(reference,observed);
            if (!(referenceMaximumChange>=0 && referenceMaximumChange<double.PositiveInfinity))
                throw new ArgumentOutOfRangeException(nameof(referenceMaximumChange));
            if (!(observedMaximumChange>=0 && observedMaximumChange<double.PositiveInfinity))
                throw new ArgumentOutOfRangeException(nameof(observedMaximumChange));
            var scores=CircularProfileAlignment.ScoreShifts(reference,observed,cancellationToken,out double sdA,out double sdB,out double rangeA,out double rangeB);
            bool flatA=rangeA<=2*referenceMaximumChange, flatB=rangeB<=2*observedMaximumChange;
            if (scores==null || flatA || flatB)
                return new CircularProfileStability(scores==null?"NominalFlat":"FlatWithinBounds",n,referenceMaximumChange,observedMaximumChange,
                    sdA,sdB,flatA,flatB,scores);

            // Centering is an orthogonal projection. The centered change has norm <= sqrt(n)*epsilon.
            // With centered signal norm sqrt(n)*SD, tangent rays to the perturbation ball yield asin(epsilon/SD).
            // A shift is a permutation and preserves both norms and the perturbation bound.
            double roundoff=8*n*2.2204460492503131e-16;
            double Ratio(double epsilon,double sd)=>epsilon==0?0:epsilon/(sd*(1-roundoff));
            double ra=Ratio(referenceMaximumChange,sdA),rb=Ratio(observedMaximumChange,sdB);
            bool useful=ra<1 && rb<1;
            double deviation=useful?Math.Asin(ra)+Math.Asin(rb):Math.PI;
            var lower=new double[n];var upper=new double[n];
            for(int i=0;i<n;i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double closest=Math.Acos(Math.Min(1,scores[i]+roundoff));
                double farthest=Math.Acos(Math.Max(-1,scores[i]-roundoff));
                lower[i]=Math.Max(-1,Math.Cos(Math.Min(Math.PI,farthest+deviation))-roundoff);
                upper[i]=Math.Min(1,Math.Cos(Math.Max(0,closest-deviation))+roundoff);
            }
            double bestFloor=lower.Max();
            var possible=CircularSupportCoverage.Evaluate(upper.Select(v=>(bool?)(v>=bestFloor)).ToArray(),0,cancellationToken);
            return new CircularProfileStability(useful?"Bounded":"NormBoundUninformative",n,referenceMaximumChange,observedMaximumChange,
                sdA,sdB,false,false,scores,lower,upper,bestFloor,possible);
        }
    }
}
