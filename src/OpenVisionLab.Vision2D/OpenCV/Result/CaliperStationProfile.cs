using System;
using System.Collections.Generic;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Local three-response refinement of a recorded peak, independent of overall station selection.</summary>
    public sealed class CaliperProfileCandidate
    {
        internal CaliperProfileCandidate(int index,double signed,CaliperStationStatus status,double? delta,double? along,Point2d? point)
        { ResponseIndex=index;SignedContrast=signed;LocalStatus=status;SubpixelOffset=delta;NormalOffsetPx=along;EdgePoint=point; }
        public int ResponseIndex { get; }
        public double SignedContrast { get; }
        public CaliperStationStatus LocalStatus { get; }
        public double? SubpixelOffset { get; }
        public double? NormalOffsetPx { get; }
        public Point2d? EdgePoint { get; }
    }

    /// <summary>Read-only tangent-averaged Gray8 samples, signed responses and candidate indices from one actual normal scan.</summary>
    public sealed class CaliperStationProfile
    {
        private readonly double[] gray;
        private readonly bool[] measured;
        private readonly bool[] responseSupported;
        private readonly double[] signedWindowResponse;
        private readonly Point2d center,normal;
        private readonly CaliperPolarity polarity;
        private readonly double tieEpsilon;

        internal CaliperStationProfile(double start, double step, int flank, double[] gray, bool[] measured,
            bool[] responseSupported, double[] signedWindowResponse, IReadOnlyList<int> candidates,
            Point2d center,Point2d normal,CaliperPolarity polarity,double tieEpsilon)
        {
            StartOffsetPx = start;
            SampleStepPx = step;
            FlankSampleCount = flank;
            this.gray = gray;
            this.measured = measured;
            this.responseSupported = responseSupported;
            this.signedWindowResponse = signedWindowResponse;
            CandidateResponseIndices = candidates;
            this.center=center;this.normal=normal;this.polarity=polarity;this.tieEpsilon=tieEpsilon;
        }

        /// <summary>Normal offset of bin zero from StationCenter.</summary>
        public double StartOffsetPx { get; }
        public double SampleStepPx { get; }
        public int FlankSampleCount { get; }
        public int SampleCount => gray.Length;
        /// <summary>In scan order, after polarity, threshold and local peak checks, before selection, ties and refinement.
        /// Index j is at bin coordinate j+0.5. Neighbour support is needed for a subpixel observation.</summary>
        public IReadOnlyList<int> CandidateResponseIndices { get; }

        /// <summary>Reads a candidate by its ordinal in CandidateResponseIndices. LocalStatus describes its support,
        /// flatness and parabolic refinement. A locally supported candidate need not be the station's chosen edge.</summary>
        public CaliperProfileCandidate GetCandidate(int candidateOrdinal)
        {
            if((uint)candidateOrdinal>=(uint)CandidateResponseIndices.Count)throw new ArgumentOutOfRangeException(nameof(candidateOrdinal));
            int index=CandidateResponseIndices[candidateOrdinal];
            double signed=GetSignedResponse(index).Value;
            double? Neighbour(int i)
            {
                if(i<0 || i>=SampleCount-1)return null;
                var v=GetSignedResponse(i);return v.HasValue?Adjusted(v.Value,polarity):(double?)null;
            }
            var status=Refine(index,Neighbour(index-1),Adjusted(signed,polarity),Neighbour(index+1),tieEpsilon,
                StartOffsetPx,SampleStepPx,center,normal,out var delta,out var along,out var point);
            return new CaliperProfileCandidate(index,signed,status,delta,along,point);
        }

        internal static double Adjusted(double signed,CaliperPolarity polarity)=>polarity==CaliperPolarity.Rising?signed:
            polarity==CaliperPolarity.Falling?-signed:Math.Abs(signed);

        internal static CaliperStationStatus Refine(int index,double? previous,double peak,double? next,double epsilon,
            double start,double step,Point2d center,Point2d normal,out double? delta,out double? along,out Point2d? point)
        {
            delta=null;along=null;point=null;
            if(!previous.HasValue || !next.HasValue)return CaliperStationStatus.UnsupportedPeak;
            if(Math.Abs(peak-previous.Value)<=epsilon || Math.Abs(peak-next.Value)<=epsilon)return CaliperStationStatus.FlatPeak;
            double curvature=previous.Value-2*peak+next.Value;
            double offset=.5*(previous.Value-next.Value)/curvature;
            if(double.IsNaN(curvature)||double.IsInfinity(curvature)||curvature>=0 || double.IsNaN(offset)||double.IsInfinity(offset)||Math.Abs(offset)>.5)
                return CaliperStationStatus.FlatPeak;
            double location=start+(index+.5+offset)*step;
            var edge=new Point2d(center.X+location*normal.X,center.Y+location*normal.Y);
            if(double.IsNaN(edge.X)||double.IsInfinity(edge.X)||double.IsNaN(edge.Y)||double.IsInfinity(edge.Y))
                return CaliperStationStatus.UnsupportedPeak;
            delta=offset;along=location;point=edge;return CaliperStationStatus.EdgeFound;
        }

        public double? GetGrayLevel(int index)
        {
            if ((uint)index >= (uint)gray.Length) throw new ArgumentOutOfRangeException(nameof(index));
            return measured[index] ? gray[index] : (double?)null;
        }

        /// <summary>Forward mean minus backward mean in Gray8 levels, before polarity. Null when unsupported,
        /// or when the overall station coverage gate rejected the scan before response evaluation.</summary>
        public double? GetSignedResponse(int index)
        {
            if ((uint)index >= (uint)(gray.Length - 1)) throw new ArgumentOutOfRangeException(nameof(index));
            if (responseSupported == null || !responseSupported[index]) return null;
            return signedWindowResponse == null ? gray[index + 1] - gray[index] : signedWindowResponse[index];
        }
    }
}
