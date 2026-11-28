#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.FirstInspection;

internal sealed record CaliperFrameEvidence(bool Success, string ErrorName, string Message, double InternalElapsedMilliseconds, double TotalExecuteMilliseconds,
    CaliperMeasurementEvidence? Measurement, PhysicalCaliperEvidence Physical, IReadOnlyList<VisionToolOverlay> Overlays);

// One FrameSession worker owns Inspect; the Host releases this owner only after Stop is complete.
internal sealed class CaliperFrameInspector : IDisposable
{
    private readonly RotatedCaliperTool tool;
    private readonly SimilarityCalibration? calibration;
    private bool disposed;

    internal CaliperFrameInspector(SimilarityCalibration? calibration, bool diagnostics = false)
    {
        this.calibration = calibration;
        tool = new RotatedCaliperTool { UseDiagnosticOverlays = diagnostics };
    }

    internal FrameInspection Inspect(FrameSnapshot frame, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        token.ThrowIfCancellationRequested();
        byte[] gray = frame.CreateGray8();
        using Mat image = new Mat(frame.Settings.Height, frame.Settings.Width, MatType.CV_8UC1);
        Marshal.Copy(gray, 0, image.Data, gray.Length);
        tool.SetProperty(new RotatedCaliperToolProperty
        {
            CenterX = (frame.Settings.Width - 1) / 2.0, CenterY = (frame.Settings.Height - 1) / 2.0,
            AngleDegrees = 0, StationCount = 9, StationPitch = 3, ScanLength = 16, ScanSampleCount = 17,
            TangentWidth = 2, TangentSampleCount = 3, MinimumContrast = 5,
            Polarity = CaliperPolarity.Rising, QualityGateEnabled = true, MinimumPointCount = 9,
            MaximumRmsResidual = .25, MaximumResidual = .5
        });
        long started = Stopwatch.GetTimestamp();
        using VisionToolResult result = tool.Execute(image, token);
        HostOutcome outcome = HostOutcome.Caliper(result, tool.LatestMeasurement);
        PhysicalCaliperEvidence physical = calibration?.Apply(frame.Context, tool.LatestMeasurement) ?? PhysicalCaliperEvidence.Missing(tool.LatestMeasurement);
        VisionToolOverlay[] overlays = result.Overlays.Select(overlay =>
        {
            VisionToolOverlay copy = new VisionToolOverlay { Kind = overlay.Kind, Label = overlay.Label, Bounds = overlay.Bounds, Center = overlay.Center, Start = overlay.Start, End = overlay.End, Angle = overlay.Angle };
            copy.Points.AddRange(overlay.Points); return copy;
        }).ToArray();
        return new FrameInspection(outcome, new CaliperFrameEvidence(result.Success, result.ErrorName, result.Message, result.Elapsed.TotalMilliseconds, Stopwatch.GetElapsedTime(started).TotalMilliseconds, tool.LatestMeasurement, physical, overlays));
    }
    public void Dispose() { if (!disposed) { tool.Dispose(); disposed = true; } }
}
