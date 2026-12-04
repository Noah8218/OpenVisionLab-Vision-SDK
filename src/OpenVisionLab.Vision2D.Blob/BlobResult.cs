using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;

namespace OpenVisionLab.Vision2D.Blob
{
    /// <summary>Describes one labeled blob in source-image coordinates.</summary>
    public class BlobResult
    {
        public int Index { get; set; } = 0;
        public double Area { get; set; } = 0.0D;
        public double Angle { get; set; } = 0.0D;
        /// <summary>Foreground pixel count divided by the axis-aligned bounding box area. Null when not measured.</summary>
        public double? FillFraction { get; set; }
        /// <summary>Pixel-center covariance eccentricity. Null if the component has no spatial variance or was not measured.</summary>
        public double? Eccentricity { get; set; }
        public Point2d Center { get; set; } = new Point2d();
        public Rectangle Bounding { get; set; } = new Rectangle();

        public bool UseDefect { get; set; } = true;

        public BlobResult(int index, double Area, Point2d Center, Rect rt, double dAngle = 0.0D)
        {
            Index = index;
            this.Area = Area;
            this.Center = new Point2d(Math.Round(Center.X, 2), Math.Round(Center.Y, 2));
            Bounding = new Rectangle(rt.X, rt.Y, rt.Width, rt.Height);
            Angle = Math.Round(dAngle, 2);
        }

        public BlobResult()
        {

        }
    }
}
