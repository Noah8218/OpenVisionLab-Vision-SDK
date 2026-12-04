using System;
using System.Collections.Generic;
using System.Threading;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;

namespace OpenVisionLab.Vision3D.FeatureExtraction
{
    /// <summary>A sampling transect at a caller-specified arc distance along the bead centreline, in planar units.</summary>
    public sealed class BeadPathSection
    {
        public BeadPathSection(double pathDistance, double startX, double startY, double endX, double endY)
        {
            PathDistance = pathDistance; StartX = startX; StartY = startY; EndX = endX; EndY = endY;
        }
        public double PathDistance { get; }
        public double StartX { get; }
        public double StartY { get; }
        public double EndX { get; }
        public double EndY { get; }
    }

    public sealed class BeadPathStation
    {
        internal BeadPathStation(BeadPathSection section, HeightMapBeadProfileResult profile) { Section = section; Profile = profile; }
        public BeadPathSection Section { get; }
        public HeightMapBeadProfileResult Profile { get; }
    }

    /// <summary>Consecutive sampled sections with one status. The span is the last minus first
    /// sampled path coordinate. Transition positions between stations are not measured.</summary>
    public sealed class BeadPathRun
    {
        internal BeadPathRun(int first, int last, BeadPathStation[] stations)
        {
            FirstStation = first; LastStation = last; Status = stations[first].Profile.Status;
            SampledSpan = stations[last].Section.PathDistance - stations[first].Section.PathDistance;
        }
        public HeightMapBeadProfileStatus Status { get; }
        public int FirstStation { get; }
        public int LastStation { get; }
        public double SampledSpan { get; }
    }

    public sealed class BeadPathMeasurement
    {
        internal BeadPathMeasurement(BeadPathStation[] stations, List<BeadPathRun> runs)
        {
            Stations = Array.AsReadOnly(stations); Runs = runs.AsReadOnly();
        }
        public IReadOnlyList<BeadPathStation> Stations { get; }
        public IReadOnlyList<BeadPathRun> Runs { get; }
    }

    public static class HeightMapBeadPath
    {
        public static BeadPathMeasurement Measure(HeightMap3D source, IReadOnlyList<BeadPathSection> sections,
            int samplesPerSection, double baseline, HeightMapInputRequirements requirements, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (sections == null) throw new ArgumentNullException(nameof(sections));
            if (sections.Count < 2) throw new ArgumentException("A path requires at least two ordered stations.", nameof(sections));
            if (requirements == null) throw new ArgumentNullException(nameof(requirements));
            if (samplesPerSection < 2) throw new ArgumentOutOfRangeException(nameof(samplesPerSection));
            if (double.IsInfinity(baseline) || double.IsNaN(baseline)) throw new ArgumentOutOfRangeException(nameof(baseline));

            var tool = new HeightMapBeadProfileTool();
            var stations = new BeadPathStation[sections.Count];
            var runs = new List<BeadPathRun>();
            int first = 0;
            for (int i = 0; i < stations.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var section = sections[i];
                if (section == null || !(section.PathDistance >= 0) || double.IsInfinity(section.PathDistance) ||
                    (i > 0 && section.PathDistance <= stations[i - 1].Section.PathDistance))
                    throw new ArgumentException("Path distances must be finite, nonnegative and strictly increasing.", nameof(sections));
                var profile = tool.Execute(source, section.StartX, section.StartY, section.EndX, section.EndY, samplesPerSection, baseline, requirements, cancellationToken);
                stations[i] = new BeadPathStation(section, profile);
                if (i != 0 && stations[first].Profile.Status != profile.Status)
                {
                    runs.Add(new BeadPathRun(first, i - 1, stations));
                    first = i;
                }
            }
            runs.Add(new BeadPathRun(first, stations.Length - 1, stations));
            return new BeadPathMeasurement(stations, runs);
        }
    }
}
