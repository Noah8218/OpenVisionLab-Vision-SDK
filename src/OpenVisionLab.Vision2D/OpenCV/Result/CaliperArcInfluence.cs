using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Refit of the original retained points outside one declared arc of scan-normal bearings.</summary>
    public sealed class CaliperArcRefit
    {
        internal CaliperArcRefit(double bearing,int[] omitted,int remaining,string reason,CaliperCircleGeometry circle,
            CaliperCircleGeometry original,double? rms,double? max)
        {
            BearingDegrees=bearing;OmittedRetainedIds=Array.AsReadOnly(omitted);RemainingCount=remaining;Reason=reason;
            Circle=circle;RmsResidual=rms;MaximumResidual=max;
            if(circle!=null && original!=null)
            {
                DeltaX=circle.CenterX-original.CenterX;DeltaY=circle.CenterY-original.CenterY;DeltaRadius=circle.Radius-original.Radius;
                CenterShift=Math.Sqrt(DeltaX.Value*DeltaX.Value+DeltaY.Value*DeltaY.Value);
            }
        }
        public double BearingDegrees { get; }
        public IReadOnlyList<int> OmittedRetainedIds { get; }
        public int RemainingCount { get; }
        public string Reason { get; }
        public CaliperCircleGeometry Circle { get; }
        public double? DeltaX { get; }
        public double? DeltaY { get; }
        public double? DeltaRadius { get; }
        public double? CenterShift { get; }
        public double? RmsResidual { get; }
        public double? MaximumResidual { get; }
    }

    /// <summary>Directional sensitivity of an existing circle estimate to removal of retained edge observations.
    /// The original edge selection, outlier set and gate result are held fixed.</summary>
    public sealed class CaliperArcInfluence
    {
        private CaliperArcInfluence(CaliperMeasurementEvidence e,double width,CaliperArcRefit[] arcs)
        {
            InputAcceptance=e.Acceptance;OriginalCircle=e.Circle;OriginalRetainedCount=e.UsedPointIds.Count;
            ArcWidthDegrees=width;ConditioningEpsilon=e.ConditioningEpsilon;Arcs=Array.AsReadOnly(arcs);
            foreach(var arc in arcs)
                if(arc.Reason=="Refit" && (!MaximumCenterShift.HasValue || arc.CenterShift>MaximumCenterShift))MaximumCenterShift=arc.CenterShift;
        }
        public CaliperAcceptance InputAcceptance { get; }
        public CaliperCircleGeometry OriginalCircle { get; }
        public int OriginalRetainedCount { get; }
        public double ArcWidthDegrees { get; }
        public double ConditioningEpsilon { get; }
        public IReadOnlyList<CaliperArcRefit> Arcs { get; }
        /// <summary>Largest observed displacement among successful refits that removed at least one retained point.</summary>
        public double? MaximumCenterShift { get; }

        /// <summary>For each supplied bearing, omit original retained stations whose scan normals lie in the closed
        /// clockwise/counterclockwise half-width about that bearing. Angles follow X right and Y down.
        /// The remaining points use the exact circle-fitting algorithm and conditioning of the input measurement.</summary>
        public static CaliperArcInfluence Evaluate(CaliperMeasurementEvidence measurement,IReadOnlyList<double> bearingsDegrees,
            double arcWidthDegrees,CancellationToken cancellationToken=default)
        {
            if(measurement==null)throw new ArgumentNullException(nameof(measurement));
            if(measurement.Shape!=CaliperShape.Circle)throw new ArgumentException("Expected circular caliper evidence.",nameof(measurement));
            if(bearingsDegrees==null)throw new ArgumentNullException(nameof(bearingsDegrees));
            if(!(arcWidthDegrees>0 && arcWidthDegrees<=360))throw new ArgumentOutOfRangeException(nameof(arcWidthDegrees));
            if((long)bearingsDegrees.Count*Math.Max(1,measurement.UsedPointIds.Count)>4000000)
                throw new ArgumentOutOfRangeException(nameof(bearingsDegrees),"At most four million retained-point comparisons are supported.");
            cancellationToken.ThrowIfCancellationRequested();
            var retained=measurement.UsedPointIds.Select(id=>measurement.Stations[id]).ToArray();
            var directions=retained.Select(s=>Math.Atan2(s.ScanNormal.Y,s.ScanNormal.X)*180/Math.PI).ToArray();
            var arcs=new CaliperArcRefit[bearingsDegrees.Count];
            for(int i=0;i<arcs.Length;i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double bearing=bearingsDegrees[i]%360;
                if(double.IsNaN(bearing))throw new ArgumentOutOfRangeException(nameof(bearingsDegrees),"Expected finite bearings.");
                if(bearing<0)bearing+=360;
                var omitted=new List<int>();var remaining=new List<CaliperStationEvidence>(retained.Length);
                for(int j=0;j<retained.Length;j++)
                {
                    if((j&255)==0)cancellationToken.ThrowIfCancellationRequested();
                    if(Math.Abs(Math.IEEERemainder(directions[j]-bearing,360))<=arcWidthDegrees*.5)omitted.Add(retained[j].StationId);
                    else remaining.Add(retained[j]);
                }
                var original=measurement.Circle;
                CaliperCircleGeometry circle=null;double? rms=null,max=null;string reason;
                if(original==null)reason="NoBaselineCircle";
                else if(omitted.Count==0)
                {
                    reason="NoRetainedPointOmitted";circle=original;rms=measurement.RmsResidual;max=measurement.MaxResidual;
                }
                else if(remaining.Count<3)reason="InsufficientRetainedPoints";
                else if(!RotatedCaliperTool.TryFit(remaining,CaliperShape.Circle,measurement.ConditioningEpsilon,out _,out circle,out var residuals))
                { reason="IllConditionedSubset";circle=null; }
                else
                {
                    reason="Refit";
                    rms=Math.Sqrt(residuals.Sum(v=>v*v)/residuals.Length);max=residuals.Max();
                }
                arcs[i]=new CaliperArcRefit(bearing,omitted.ToArray(),remaining.Count,reason,circle,original,rms,max);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new CaliperArcInfluence(measurement,arcWidthDegrees,arcs);
        }
    }
}
