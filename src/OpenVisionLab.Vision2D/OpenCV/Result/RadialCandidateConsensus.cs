using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>A local minimum of unweighted nearest-candidate radial RMS over the observed stations.</summary>
    public sealed class RadialConsensusMinimum
    {
        internal RadialConsensusMinimum(double radius,double rms,bool global) { Radius=radius;RmsResidual=rms;IsGlobal=global; }
        public double Radius { get; }
        public double RmsResidual { get; }
        public bool IsGlobal { get; }
    }

    /// <summary>Fits one unknown radius at a caller-established fixed center with multiple observed radial choices per station.</summary>
    public sealed class RadialCandidateConsensus
    {
        private RadialCandidateConsensus(string status,int total,int observed,int candidates,List<RadialConsensusMinimum> minima,double? radius)
        {
            Status=status;StationCount=total;ObservedStations=observed;CandidateCount=candidates;
            Minima=minima.AsReadOnly();Radius=radius;
        }
        public string Status { get; }
        public int StationCount { get; }
        public int ObservedStations { get; }
        public int CandidateCount { get; }
        /// <summary>Null for no observations or multiple globally optimal radii.</summary>
        public double? Radius { get; }
        /// <summary>Assignment minima in increasing radius order. Radius and RMS are floating approximations;
        /// membership in the global minimum set is computed exactly for the supplied binary64 candidate values.</summary>
        public IReadOnlyList<RadialConsensusMinimum> Minima { get; }

        private readonly struct Change
        {
            internal Change(BigInteger boundary,int station,BigInteger next) { TwiceMidpoint=boundary;Station=station;Next=next; }
            internal readonly BigInteger TwiceMidpoint,Next;
            internal readonly int Station;
        }

        /// <summary>Minimizes the sum over stations of the squared distance to their nearest supplied radius.
        /// Empty stations have zero weight. Duplicate distances in a station retain one vote. The objective is quadratic
        /// between adjacent-candidate midpoints: its stationary point is the assignment mean and its derivative jumps
        /// downwards at each switch. A unique numerical radius does not establish the identity of the physical edge.</summary>
        public static RadialCandidateConsensus Evaluate(IReadOnlyList<IReadOnlyList<double>> stationRadii,CancellationToken cancellationToken=default)
        {
            if(stationRadii==null)throw new ArgumentNullException(nameof(stationRadii));
            if(stationRadii.Count>1000000)throw new ArgumentOutOfRangeException(nameof(stationRadii));
            cancellationToken.ThrowIfCancellationRequested();
            var values=new List<double[]>();
            int count=0,unitExponent=int.MaxValue;
            foreach(var station in stationRadii)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if(station==null)throw new ArgumentException("Expected a radius list for each station.",nameof(stationRadii));
                if(station.Count>1000000-count)throw new ArgumentOutOfRangeException(nameof(stationRadii),"At most one million candidate values are supported.");
                count+=station.Count;
                if(station.Count==0)continue;
                var ordered=station.ToArray();
                for(int k=0;k<ordered.Length;k++)
                {
                    if((k&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    if(!(ordered[k]>=0 && ordered[k]<double.PositiveInfinity))throw new ArgumentOutOfRangeException(nameof(stationRadii),"Expected finite nonnegative distances.");
                    if(ordered[k]!=0){Decompose(ordered[k],out _,out int exponent);unitExponent=Math.Min(unitExponent,exponent);}
                }
                Array.Sort(ordered);
                values.Add(ordered);
            }
            var minima=new List<RadialConsensusMinimum>();
            int n=values.Count;
            RadialCandidateConsensus Result(string status,double? radius=null)=>new RadialCandidateConsensus(status,stationRadii.Count,n,count,minima,radius);
            if(n==0)return Result("NoObservations");
            if(unitExponent==int.MaxValue){minima.Add(new RadialConsensusMinimum(0,0,true));return Result("Unique",0);}

            // All finite binary64 distances are integers times one common power of two. Keeping this
            // integer lattice avoids false minima at a rounded breakpoint and cancellation in n*sumSquares-sum².
            BigInteger Units(double v)
            {
                if(v==0)return BigInteger.Zero;
                Decompose(v,out long significand,out int exponent);
                return new BigInteger(significand)<<(exponent-unitExponent);
            }
            var changes=new List<Change>();var current=new BigInteger[n];
            BigInteger sum=0,squares=0;
            for(int i=0;i<n;i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var v=values[i];
                BigInteger prev=Units(v[0]);current[i]=prev;sum+=prev;squares+=prev*prev;
                for(int j=1;j<v.Length;j++)
                {
                    if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    if(v[j]==v[j-1])continue;
                    BigInteger next=Units(v[j]);changes.Add(new Change(prev+next,i,next));prev=next;
                }
            }
            changes.Sort((a,b)=>a.TwiceMidpoint.CompareTo(b.TwiceMidpoint));
            var stationary=new List<(BigInteger Sum,BigInteger Error)>();
            BigInteger left=-1;int at=0;
            while(true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var twiceSum=sum<<1;
                if(twiceSum>left*n && (at==changes.Count || twiceSum<changes[at].TwiceMidpoint*n))
                    stationary.Add((sum,n*squares-sum*sum));
                if(at==changes.Count)break;
                left=changes[at].TwiceMidpoint;
                do
                {
                    if((at&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    var e=changes[at++];var prior=current[e.Station];
                    sum+=e.Next-prior;squares+=(e.Next-prior)*(e.Next+prior);current[e.Station]=e.Next;
                }while(at<changes.Count && changes[at].TwiceMidpoint==left);
            }
            var best=stationary.Min(v=>v.Error);int winners=0;double? winner=null;
            foreach(var v in stationary)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool global=v.Error==best;
                double radius=ToDouble(v.Sum,unitExponent,n,false);
                if(global){winners++;winner=radius;}
                minima.Add(new RadialConsensusMinimum(radius,ToDouble(v.Error,unitExponent,n,true),global));
            }
            return winners==1?Result("Unique",winner):Result("TiedGlobalMinima");
        }

        private static void Decompose(double v,out long significand,out int exponent)
        {
            long bits=BitConverter.DoubleToInt64Bits(v);
            int biased=(int)((bits>>52)&2047);
            significand=bits&0x000fffffffffffffL;
            exponent=biased==0?-1074:biased-1023-52;
            if(biased!=0)significand|=1L<<52;
            while((significand&1)==0){significand>>=1;exponent++;}
        }

        private static double ToDouble(BigInteger value,int exponent,int divisor,bool squareRoot)
        {
            if(value.IsZero)return 0;
            byte[] bytes=value.ToByteArray();
            int last=bytes.Length-1;
            while(bytes[last]==0)last--;
            int bits=last*8;for(int b=bytes[last];b>0;b>>=1)bits++;
            int shift=Math.Max(0,bits-58);
            if(squareRoot)shift-=shift%2;
            double leading=(double)(value>>shift);
            double fraction=(squareRoot?Math.Sqrt(leading):leading)/divisor;
            int power=exponent+(squareRoot?shift/2:shift);
            return fraction*Math.Pow(2,power);
        }
    }
}
