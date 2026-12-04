using OpenCvSharp;

namespace OpenVisionLab.Vision2D.Result
{
    /// <summary>Caliper geometry in a declared rectified local pixel frame, with the mapping back to the observed source image.</summary>
    public sealed class CaliperAffineMeasurement
    {
        internal CaliperAffineMeasurement(Size sourceSize, AffinePixelFrame frame, CaliperMeasurementEvidence measurement)
        { SourceImageSize = sourceSize; Frame = frame; LocalMeasurement = measurement; }

        public Size SourceImageSize { get; }
        public AffinePixelFrame Frame { get; }
        public Point2d ImageOrigin => Frame.ImageOrigin;
        public Point2d ImageXAxis => Frame.ImageXAxis;
        public Point2d ImageYAxis => Frame.ImageYAxis;
        public bool IsReflected => Frame.IsReflected;
        /// <summary>All station coordinates, fit dimensions and residuals are in local pixels. InputImageSize is the declared local extent.</summary>
        public CaliperMeasurementEvidence LocalMeasurement { get; }

        /// <summary>Maps a local coordinate to source pixels; does not imply this point was observed.</summary>
        public Point2d MapToSource(Point2d local) => Frame.MapToSource(local);
    }
}
