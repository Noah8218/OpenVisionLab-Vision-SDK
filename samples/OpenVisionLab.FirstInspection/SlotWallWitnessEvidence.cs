using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;

namespace OpenVisionLab.FirstInspection;

internal sealed record SlotWallWitnessObservation(int StationId, SlotPoint MaterialPoint, SlotPoint VoidPoint,
    SlotPoint? EdgePoint, double? EdgeContrast, double? MaterialLevel, double? VoidLevel, string Reason)
{
    public bool Supported => Reason == "Supported";
}

internal sealed record SlotWallWitnessTrial(string Selection, SlotWallWitnessObservation[] Stations)
{
    public bool Supported => Stations.All(station => station.Supported);

    internal static SlotWallWitnessTrial Evaluate(string selection, CaliperMeasurementEvidence fit, IEnumerable<SlotWallWitnessProbe> probes,
        SlotWallWitness witness, MatchingCoordinateTransform map, CancellationToken token)
    {
        var retained = fit.UsedPointIds.ToHashSet();
        var observations = new List<SlotWallWitnessObservation>();
        foreach (var probe in probes)
        {
            token.ThrowIfCancellationRequested();
            var station = fit.Stations[probe.StationId];
            Point2d material = map.TransformPoint(probe.Material.ToPoint());
            Point2d opening = map.TransformPoint(probe.Void.ToPoint());
            var normal = station.ScanNormal;
            double m = SlotWallWitness.Dot(material - station.StationCenter, normal);
            double v = SlotWallWitness.Dot(opening - station.StationCenter, normal);
            double? materialLevel = LevelAt(station.Profile, m), voidLevel = LevelAt(station.Profile, v);

            string reason;
            if (!retained.Contains(probe.StationId) || station.EdgePoint is not Point2d edge)
                reason = "StationNotRetained";
            else
            {
                double observed = SlotWallWitness.Dot(edge - station.StationCenter, normal);
                double tone = witness.MaterialIsBrighter ? 1 : -1;
                if (observed <= Math.Min(m, v) || observed >= Math.Max(m, v))
                    reason = "EdgeOutsideWitnessBracket";
                else if (!(tone * (m - v) * station.Contrast > 0))
                    reason = "EdgeDirectionMismatch";
                else if (!materialLevel.HasValue || !voidLevel.HasValue)
                    reason = "MissingSideSamples";
                else if (tone * (materialLevel.Value - voidLevel.Value) < witness.MinimumSideContrast)
                    reason = "InsufficientSideContrast";
                else
                    reason = "Supported";
            }
            observations.Add(new(probe.StationId, SlotPoint.From(material), SlotPoint.From(opening),
                station.EdgePoint is Point2d point ? SlotPoint.From(point) : null, station.Contrast, materialLevel, voidLevel, reason));
        }
        return new(selection, observations.ToArray());
    }

    private static double? LevelAt(CaliperStationProfile? profile, double offset)
    {
        // Interpolate the existing normal profile at the taught position in the current scan.
        if (profile == null) return null;
        double end = profile.StartOffsetPx + (profile.SampleCount - 1) * profile.SampleStepPx;
        if (offset < profile.StartOffsetPx - SlotWallWitness.CoordinateTolerancePx || offset > end + SlotWallWitness.CoordinateTolerancePx)
            return null;
        double index = Math.Clamp((offset - profile.StartOffsetPx) / profile.SampleStepPx, 0, profile.SampleCount - 1);
        int first = (int)Math.Floor(index), second = (int)Math.Ceiling(index);
        double? low = profile.GetGrayLevel(first), high = profile.GetGrayLevel(second);
        return low + (high - low) * (index - first);
    }
}
