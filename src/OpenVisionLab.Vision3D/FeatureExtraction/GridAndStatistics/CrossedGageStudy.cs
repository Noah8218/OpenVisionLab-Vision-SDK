using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    /// <summary>One independent acquisition. Remount IDs are nested within each part/operator/day cell.</summary>
    public sealed class GageStudyReading
    {
        public GageStudyReading(string part, string operatorId, string day, string remount, string acquisition, double value)
        {
            Part = part; OperatorId = operatorId; Day = day; Remount = remount; Acquisition = acquisition; Value = value;
        }
        public string Part { get; }
        public string OperatorId { get; }
        public string Day { get; }
        public string Remount { get; }
        public string Acquisition { get; }
        public double Value { get; }
    }

    public sealed class GageVarianceComponent
    {
        internal GageVarianceComponent(string term, int df, double meanSquare, double variance)
        { Term = term; DegreesOfFreedom = df; MeanSquare = meanSquare; RawVariance = variance; }
        public string Term { get; }
        public int DegreesOfFreedom { get; }
        public double MeanSquare { get; }
        /// <summary>Untruncated method-of-moments estimate in squared observation units. Can be negative.</summary>
        public double RawVariance { get; }
    }

    /// <summary>Balanced three-factor crossed random-effects ANOVA with remounts nested in each cell
    /// and repeat acquisitions within each remount. Requires at least two levels per factor.
    /// Physical independence, a common metric and unit, and random-effects assumptions are caller responsibilities.</summary>
    public static class CrossedGageStudy
    {
        /// <summary>Estimates the variance components of a balanced study.
        /// Identity comparison is ordinal. Leading or trailing whitespace in any reading ID is rejected.</summary>
        public static IReadOnlyList<GageVarianceComponent> Analyze(IReadOnlyList<GageStudyReading> rows,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (rows.Count == 0) throw new ArgumentException("No readings.",nameof(rows));
            const string invalidReading = "Expected distinct independent acquisition IDs, complete identities and finite observations.";
            void RequireUnpaddedId(string id, string field)
            {
                if (char.IsWhiteSpace(id[0]) || char.IsWhiteSpace(id[id.Length - 1]))
                    throw new ArgumentException($"{field} has leading or trailing whitespace. Correct the source ID before analysis.", nameof(rows));
            }
            var unique = new HashSet<string>(StringComparer.Ordinal);
            var parts = new HashSet<string>(); var ops = new HashSet<string>(); var days = new HashSet<string>();
            var cells = new Dictionary<(string Part,string Op,string Day),Dictionary<string,List<double>>>();
            double scale = 0;
            foreach (var r in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (r == null || string.IsNullOrWhiteSpace(r.Part) || string.IsNullOrWhiteSpace(r.OperatorId) || string.IsNullOrWhiteSpace(r.Day) ||
                    string.IsNullOrWhiteSpace(r.Remount) || string.IsNullOrWhiteSpace(r.Acquisition) ||
                    double.IsNaN(r.Value) || double.IsInfinity(r.Value))
                    throw new ArgumentException(invalidReading, nameof(rows));
                RequireUnpaddedId(r.Part, nameof(r.Part));
                RequireUnpaddedId(r.OperatorId, nameof(r.OperatorId));
                RequireUnpaddedId(r.Day, nameof(r.Day));
                RequireUnpaddedId(r.Remount, nameof(r.Remount));
                RequireUnpaddedId(r.Acquisition, nameof(r.Acquisition));
                if (!unique.Add(r.Acquisition)) throw new ArgumentException(invalidReading, nameof(rows));
                parts.Add(r.Part); ops.Add(r.OperatorId); days.Add(r.Day); scale = Math.Max(scale, Math.Abs(r.Value));
                var key = (r.Part,r.OperatorId,r.Day);
                if (!cells.TryGetValue(key,out var mounts)) cells.Add(key,mounts=new Dictionary<string,List<double>>());
                if (!mounts.TryGetValue(r.Remount,out var readings)) mounts.Add(r.Remount,readings=new List<double>());
                readings.Add(r.Value);
            }
            int a=parts.Count,b=ops.Count,c=days.Count,m=cells.First().Value.Count,n=cells.First().Value.First().Value.Count;
            if (a<2 || b<2 || c<2 || m<2 || n<2 || (long)a*b*c != cells.Count)
                throw new ArgumentException("A complete crossed design and replicated remounts and readings are required.",nameof(rows));
            if (scale==0) scale=1;
            double Normalize(double value)
            {
                double delta = value - rows[0].Value;
                return double.IsInfinity(delta) ? value / scale - rows[0].Value / scale : delta / scale;
            }
            var means = new Dictionary<(string,string,string),double>[8];
            for (int mask=0;mask<8;mask++) means[mask]=new Dictionary<(string,string,string),double>();
            (string,string,string) Key(int mask, (string Part,string Op,string Day) k) =>
                ((mask&1)==0?null:k.Part,(mask&2)==0?null:k.Op,(mask&4)==0?null:k.Day);
            int CellCount(int mask) => ((mask&1)==0?a:1)*((mask&2)==0?b:1)*((mask&4)==0?c:1);
            double ssRepeat=0, ssMount=0;
            foreach (var cell in cells)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (cell.Value.Count!=m) throw new ArgumentException("Unbalanced remount counts.",nameof(rows));
                var mountMeans=new List<double>(m);
                foreach (var group in cell.Value.Values)
                {
                    if (group.Count!=n) throw new ArgumentException("Unbalanced acquisition counts.",nameof(rows));
                    double sum=0;
                    foreach(double value in group) { cancellationToken.ThrowIfCancellationRequested(); sum+=Normalize(value); }
                    double mean=sum/n;
                    foreach(double value in group) { cancellationToken.ThrowIfCancellationRequested(); double e=Normalize(value)-mean; ssRepeat+=e*e; }
                    mountMeans.Add(mean);
                }
                double cellMean=mountMeans.Average();
                foreach(double mu in mountMeans){ double e=mu-cellMean; ssMount+=n*e*e; }
                for(int mask=0;mask<8;mask++)
                {
                    var key=Key(mask,cell.Key); means[mask].TryGetValue(key,out double previous);
                    means[mask][key]=previous+cellMean/CellCount(mask);
                }
            }
            var ms=new double[8]; var df=new int[8];
            for(int mask=1;mask<8;mask++)
            {
                df[mask]=((mask&1)!=0?a-1:1)*((mask&2)!=0?b-1:1)*((mask&4)!=0?c-1:1);
                foreach(var pair in means[mask])
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    double effect=0;
                    for(int sub=mask;;sub=(sub-1)&mask)
                    {
                        int removed=mask^sub;
                        int sign=removed==1||removed==2||removed==4||removed==7?-1:1;
                        effect+=sign*means[sub][Key(sub,pair.Key)];
                        if(sub==0)break;
                    }
                    ms[mask]+=effect*effect;
                }
                ms[mask]=ms[mask]*CellCount(mask)*m*n/df[mask];
            }
            var output=new List<GageVarianceComponent>();
            void Add(string name,int freedom,double square,double variance)
            {
                double scaledSquare=square*scale*scale, scaledVariance=variance*scale*scale;
                if(double.IsInfinity(scaledSquare)||double.IsInfinity(scaledVariance))throw new OverflowException("Variance exceeds the numeric range.");
                output.Add(new GageVarianceComponent(name,freedom,scaledSquare,scaledVariance));
            }
            int residualDf=cells.Count*m*(n-1), mountDf=cells.Count*(m-1);
            double repeat=ssRepeat/residualDf, remount=ssMount/mountDf;
            Add("Repeat",residualDf,repeat,repeat);
            Add("Remount",mountDf,remount,(remount-repeat)/n);
            Add("Part:Operator:Day",df[7],ms[7],(ms[7]-remount)/(m*n));
            Add("Part:Operator",df[3],ms[3],(ms[3]-ms[7])/(c*m*n));
            Add("Part:Day",df[5],ms[5],(ms[5]-ms[7])/(b*m*n));
            Add("Operator:Day",df[6],ms[6],(ms[6]-ms[7])/(a*m*n));
            Add("Part",df[1],ms[1],(ms[1]-ms[3]-ms[5]+ms[7])/(b*c*m*n));
            Add("Operator",df[2],ms[2],(ms[2]-ms[3]-ms[6]+ms[7])/(a*c*m*n));
            Add("Day",df[4],ms[4],(ms[4]-ms[5]-ms[6]+ms[7])/(a*b*m*n));
            return output.AsReadOnly();
        }
    }
}
