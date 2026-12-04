using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenVisionLab.Vision2D.Result
{
    public sealed class PinLayoutSiteEvidence
    {
        internal PinLayoutSiteEvidence(FeatureLayoutSite body, Point2d? tip, bool? displaced, bool? bent)
        { Body = body; RelativeTipErrorPx = tip; BodyDisplaced = displaced; TipBent = bent; }
        public FeatureLayoutSite Body { get; }
        public Point2d? RelativeTipErrorPx { get; }
        public bool? BodyDisplaced { get; }
        public bool? TipBent { get; }
    }

    public sealed class PinSiteEvidence
    {
        internal PinSiteEvidence(int index, FeatureRowSiteStatus status, string id, double? along, double? across, Point2d? tip,
            bool? bodyDisplaced, bool? tipBent)
        {
            SiteIndex = index; BodyStatus = status; BodyId = id; StationErrorPx = along; LateralErrorPx = across; RelativeTipErrorPx = tip;
            BodyDisplaced = bodyDisplaced; TipBent = tipBent;
        }
        public int SiteIndex { get; }
        public FeatureRowSiteStatus BodyStatus { get; }
        public string BodyId { get; }
        public double? StationErrorPx { get; }
        public double? LateralErrorPx { get; }
        /// <summary>Observed tip minus observed body minus nominal tip vector, in source X/Y pixels.</summary>
        public Point2d? RelativeTipErrorPx { get; }
        public bool? BodyDisplaced { get; }
        public bool? TipBent { get; }
    }

    /// <summary>Compares pin bodies and tips in a previously fixtured row. Observed tips use the same body ID;
    /// callers must supply independently validated registration and rotate the nominal tip vector into that frame.
    /// Unmatched or ambiguous bodies have no dimensional decision.</summary>
    public static class PinRowInspection
    {
        public static IReadOnlyList<PinSiteEvidence> Evaluate(FeatureRowInspection row, IReadOnlyDictionary<string, Point2d> tips,
            Point2d nominalTipVectorPx, double bodyTolerancePx, double tipTolerancePx, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            if (tips == null) throw new ArgumentNullException(nameof(tips));
            if (!Finite(nominalTipVectorPx.X) || !Finite(nominalTipVectorPx.Y)) throw new ArgumentOutOfRangeException(nameof(nominalTipVectorPx));
            if (!(bodyTolerancePx >= 0) || !Finite(bodyTolerancePx)) throw new ArgumentOutOfRangeException(nameof(bodyTolerancePx));
            if (!(tipTolerancePx >= 0) || !Finite(tipTolerancePx)) throw new ArgumentOutOfRangeException(nameof(tipTolerancePx));
            cancellationToken.ThrowIfCancellationRequested();
            var bySite = new FeatureRowObservation[row.Sites.Count];
            foreach (var obs in row.Observations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (obs.FirstEligibleSite.HasValue && obs.FirstEligibleSite == obs.LastEligibleSite && obs.InRow)
                    bySite[obs.FirstEligibleSite.Value] = obs;
            }
            var result = new PinSiteEvidence[row.Sites.Count];
            for (int i = 0; i < result.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var site = row.Sites[i]; var body = bySite[i];
                if (site.Status != FeatureRowSiteStatus.Present || body == null)
                { result[i] = new PinSiteEvidence(i, site.Status, null, null, null, null, null, null); continue; }
                double along = body.StationPx - site.PositionPx, across = body.LateralOffsetPx;
                Point2d? tipError = TipError(tips, body.Id, body.Center, nominalTipVectorPx);
                bool? bent = tipError.HasValue ? (bool?)DistanceExceeds(tipError.Value.X, tipError.Value.Y, tipTolerancePx) : null;
                result[i] = new PinSiteEvidence(i, site.Status, body.Id, along, across, tipError, DistanceExceeds(along, across, bodyTolerancePx), bent);
            }
            return Array.AsReadOnly(result);
        }

        /// <summary>Uses the unique drawing IDs from a 2D fixture assignment. Body and tip errors are in source-image pixels;
        /// ambiguous identities, competing poses and missing features cannot produce a bend decision.</summary>
        public static IReadOnlyList<PinLayoutSiteEvidence> Evaluate(FeatureLayoutInspection layout, IReadOnlyDictionary<string, Point2d> tips,
            Point2d nominalTipVectorPx, double bodyTolerancePx, double tipTolerancePx, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (layout == null) throw new ArgumentNullException(nameof(layout));
            if (tips == null) throw new ArgumentNullException(nameof(tips));
            if (!Finite(nominalTipVectorPx.X) || !Finite(nominalTipVectorPx.Y)) throw new ArgumentOutOfRangeException(nameof(nominalTipVectorPx));
            if (!(bodyTolerancePx >= 0) || !Finite(bodyTolerancePx)) throw new ArgumentOutOfRangeException(nameof(bodyTolerancePx));
            if (!(tipTolerancePx >= 0) || !Finite(tipTolerancePx)) throw new ArgumentOutOfRangeException(nameof(tipTolerancePx));
            var result = new List<PinLayoutSiteEvidence>();
            foreach (var site in layout.Sites.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var d = site.ImageErrorPx;
                Point2d? tip = site.ObservedPoint.HasValue ? TipError(tips, site.ObservationId, site.ObservedPoint.Value, nominalTipVectorPx) : null;
                bool? displaced = d.HasValue ? (bool?)DistanceExceeds(d.Value.X, d.Value.Y, bodyTolerancePx) : null;
                bool? bent = tip.HasValue ? (bool?)DistanceExceeds(tip.Value.X, tip.Value.Y, tipTolerancePx) : null;
                result.Add(new PinLayoutSiteEvidence(site, tip, displaced, bent));
            }
            return result.AsReadOnly();
        }

        private static Point2d? TipError(IReadOnlyDictionary<string, Point2d> tips, string id, Point2d center, Point2d nominal)
        {
            if (!tips.TryGetValue(id, out Point2d p)) return null;
            var error = new Point2d(p.X - center.X - nominal.X, p.Y - center.Y - nominal.Y);
            if (!Finite(error.X) || !Finite(error.Y)) throw new ArgumentOutOfRangeException(nameof(tips), "Tip displacement must be representable.");
            return error;
        }

        private static bool DistanceExceeds(double x, double y, double limit)
        {
            double scale = Math.Max(Math.Abs(x), Math.Abs(y));
            return scale > 0 && (scale > limit || Math.Sqrt((x / scale) * (x / scale) + (y / scale) * (y / scale)) > limit / scale);
        }
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
