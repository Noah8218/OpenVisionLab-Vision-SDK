using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    public sealed class WorkPointPoseResult
    {
        internal WorkPointPoseResult(RigidPoseSymmetryEquivalenceResult pose, double?[] displacements, double? peak, double limit)
        {
            Pose = pose; WorkPointErrors = Array.AsReadOnly(displacements); MaximumWorkPointError = peak;
            Accepted = pose.Success && pose.Equivalent && peak.HasValue && peak.Value <= limit;
        }
        public RigidPoseSymmetryEquivalenceResult Pose { get; }
        public IReadOnlyList<double?> WorkPointErrors { get; }
        public double? MaximumWorkPointError { get; }
        public bool Accepted { get; }
    }

    /// <summary>Compares a candidate to an independent model-to-scene reference pose. The same
    /// identified work point is transformed under each pose even when a model symmetry is equivalent.</summary>
    public static class WorkPointPoseComparison
    {
        public static WorkPointPoseResult Evaluate(RigidSurfacePose referencePose, RigidSurfacePose candidatePose,
            RigidPoseSymmetryEquivalenceOptions poseOptions, IReadOnlyList<ThreeDPoint> workPoints,
            double maximumAllowedWorkPointError, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (workPoints == null) throw new ArgumentNullException(nameof(workPoints));
            if (workPoints.Count == 0) throw new ArgumentException("Supply at least one identified point.", nameof(workPoints));
            if (!(maximumAllowedWorkPointError >= 0) || double.IsInfinity(maximumAllowedWorkPointError)) throw new ArgumentOutOfRangeException(nameof(maximumAllowedWorkPointError));
            var pose = new RigidPoseSymmetryEquivalenceTool().Execute(referencePose, candidatePose, poseOptions);
            var errors = new double?[workPoints.Count];
            double? peak = pose.Success ? 0 : (double?)null;
            for (int i = 0; i < workPoints.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var p = workPoints[i];
                if (p == null || !p.IsFinite) throw new ArgumentException("Work point must be finite.", nameof(workPoints));
                if (!pose.Success) continue;
                // Subtract the transforms termwise so a large common scene translation does not hide a small error.
                double x = (candidatePose.M11-referencePose.M11)*p.X + (candidatePose.M12-referencePose.M12)*p.Y + (candidatePose.M13-referencePose.M13)*p.Z + (candidatePose.TranslationX-referencePose.TranslationX);
                double y = (candidatePose.M21-referencePose.M21)*p.X + (candidatePose.M22-referencePose.M22)*p.Y + (candidatePose.M23-referencePose.M23)*p.Z + (candidatePose.TranslationY-referencePose.TranslationY);
                double z = (candidatePose.M31-referencePose.M31)*p.X + (candidatePose.M32-referencePose.M32)*p.Y + (candidatePose.M33-referencePose.M33)*p.Z + (candidatePose.TranslationZ-referencePose.TranslationZ);
                double scale = Math.Max(Math.Abs(x),Math.Max(Math.Abs(y),Math.Abs(z)));
                double length = scale;
                if (scale > 0 && !double.IsInfinity(scale))
                {
                    x /= scale; y /= scale; z /= scale;
                    length = scale * Math.Sqrt(x*x + y*y + z*z);
                }
                if (double.IsInfinity(length) || double.IsNaN(length)) { peak = null; continue; }
                errors[i] = length;
                if (peak.HasValue) peak = Math.Max(peak.Value, length);
            }
            return new WorkPointPoseResult(pose, errors, peak, maximumAllowedWorkPointError);
        }
    }
}
