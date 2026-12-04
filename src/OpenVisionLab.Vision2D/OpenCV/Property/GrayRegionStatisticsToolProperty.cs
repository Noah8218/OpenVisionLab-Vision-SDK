using OpenCvSharp;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.Vision2D.Property
{
    /// <summary>Configures diagnostics on the original 8-bit grayscale input. No conversion or preprocessing is applied.</summary>
    public sealed class GrayRegionStatisticsToolProperty
    {
        /// <summary>False analyzes the entire input image.</summary>
        public bool UseRoi { get; set; }
        /// <summary>Positive, fully in-frame rectangle in input pixel coordinates when UseRoi is true.</summary>
        public Rect Roi { get; set; }
        /// <summary>Pixels at or below this gray level count toward the low fraction. Default 0.</summary>
        public int LowClipThreshold { get; set; }
        /// <summary>Pixels at or above this gray level count toward the high fraction. Default 255.</summary>
        public int HighClipThreshold { get; set; } = 255;

        internal GrayRegionStatisticsToolProperty Copy() => (GrayRegionStatisticsToolProperty)MemberwiseClone();

        internal bool TryValidate(out VisionToolErrorCode error, out string message)
        {
            if (LowClipThreshold < 0 || LowClipThreshold >= HighClipThreshold || HighClipThreshold > 255)
            {
                error = VisionToolErrorCode.InvalidParameter;
                message = "Gray clipping limits must satisfy 0 <= LowClipThreshold < HighClipThreshold <= 255.";
                return false;
            }
            if (UseRoi && (Roi.X < 0 || Roi.Y < 0 || Roi.Width <= 0 || Roi.Height <= 0))
            {
                error = VisionToolErrorCode.InvalidRoi;
                message = "An enabled gray statistics ROI must have a nonnegative origin and positive dimensions.";
                return false;
            }
            error = VisionToolErrorCode.None;
            message = string.Empty;
            return true;
        }
    }
}
