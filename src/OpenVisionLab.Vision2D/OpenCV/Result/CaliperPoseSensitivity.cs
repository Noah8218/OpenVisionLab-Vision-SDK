using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Result at one supplied fixture pose, retaining standard support and conditioning rejections.</summary>
    public sealed class CaliperPoseObservation
    {
        internal CaliperPoseObservation(MatchingCoordinateTransform pose, CaliperSectionWidth width,
            CaliperPairGeometry intersection, Point2d? fixturePoint)
        { Pose=pose; Section=width; Intersection=intersection; FixtureIntersection=fixturePoint; }
        public MatchingCoordinateTransform Pose { get; }
        public CaliperSectionWidth Section { get; }
        public CaliperPairGeometry Intersection { get; }
        public Point2d? FixtureIntersection { get; }
    }

    /// <summary>Sensitivity to explicitly sampled rigid poses. Observed lines remain fixed in the input image.
    /// The extrema cover only the supplied probes. An unsupported probe prevents publishing aggregate limits.</summary>
    public sealed class CaliperPoseSensitivity
    {
        private CaliperPoseSensitivity(List<CaliperPoseObservation> probes, bool section)
        {
            if(probes.Count==0) throw new ArgumentException("Supply at least one fixture pose.");
            Probes=probes.AsReadOnly();
            if (section && probes.All(p=>p.Section.IsMeasured))
            {
                MinimumWidthPx=probes.Min(p=>p.Section.WidthPx.Value);
                MaximumWidthPx=probes.Max(p=>p.Section.WidthPx.Value);
            }
            if (!section && probes.All(p=>p.FixtureIntersection.HasValue))
            {
                MinimumFixtureCoordinate=new Point2d(probes.Min(p=>p.FixtureIntersection.Value.X),probes.Min(p=>p.FixtureIntersection.Value.Y));
                MaximumFixtureCoordinate=new Point2d(probes.Max(p=>p.FixtureIntersection.Value.X),probes.Max(p=>p.FixtureIntersection.Value.Y));
            }
        }
        public IReadOnlyList<CaliperPoseObservation> Probes {get;}
        public double? MinimumWidthPx {get;}
        public double? MaximumWidthPx {get;}
        public Point2d? MinimumFixtureCoordinate {get;}
        public Point2d? MaximumFixtureCoordinate {get;}

        public static CaliperPoseSensitivity SectionWidths(CaliperMeasurementEvidence first, CaliperMeasurementEvidence second,
            Point2d referenceCenter, Point2d referenceDirection, double maximumParallelAngleDegrees, double maximumLocalSupportPx,
            IEnumerable<MatchingCoordinateTransform> poses, CancellationToken cancellationToken=default(CancellationToken))
        {
            if(poses==null) throw new ArgumentNullException(nameof(poses));
            if(!Finite(referenceDirection.X)||!Finite(referenceDirection.Y)||referenceDirection.X==0 && referenceDirection.Y==0)
                throw new ArgumentOutOfRangeException(nameof(referenceDirection));
            double angle=Math.Atan2(referenceDirection.Y,referenceDirection.X);
            var probes=new List<CaliperPoseObservation>();
            foreach(var pose in poses)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RequireRigid(pose);
                Point2d center=pose.TransformPoint(referenceCenter);
                // The transform follows OpenCV's image convention (positive match angle rotates toward negative Y).
                double theta=angle-Math.IEEERemainder(pose.AngleDegrees,360)*Math.PI/180;
                var direction=new Point2d(Math.Cos(theta),Math.Sin(theta));
                var width=CaliperSectionWidth.Measure(first,second,center,direction,maximumParallelAngleDegrees,maximumLocalSupportPx);
                probes.Add(new CaliperPoseObservation(pose,width,null,null));
            }
            return new CaliperPoseSensitivity(probes,true);
        }

        public static CaliperPoseSensitivity Intersections(CaliperMeasurementEvidence first, CaliperMeasurementEvidence second,
            IEnumerable<MatchingCoordinateTransform> poses, CancellationToken cancellationToken=default(CancellationToken))
        {
            if(poses==null) throw new ArgumentNullException(nameof(poses));
            var observed=CaliperPairGeometry.IntersectLines(first,second);
            var probes=new List<CaliperPoseObservation>();
            foreach(var pose in poses)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RequireRigid(pose);
                Point2d? fixture=observed.IsMeasured ? pose.InverseTransformPoint(observed.Intersection.Value) : (Point2d?)null;
                if(fixture.HasValue && (!Finite(fixture.Value.X)||!Finite(fixture.Value.Y)))
                    throw new ArgumentOutOfRangeException(nameof(poses),"The inverse coordinate exceeds the finite pixel range.");
                probes.Add(new CaliperPoseObservation(pose,null,observed,fixture));
            }
            return new CaliperPoseSensitivity(probes,false);
        }

        private static bool Finite(double v)=>!double.IsNaN(v)&&!double.IsInfinity(v);
        private static void RequireRigid(MatchingCoordinateTransform pose)
        {
            if(pose==null||pose.Scale!=1) throw new ArgumentException("Fixture sensitivity requires explicit rigid poses.",nameof(pose));
        }
    }
}
