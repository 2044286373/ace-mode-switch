using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LocalAceSwitch
{
    internal static class TrayArtwork
    {
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);
        internal static Icon Create(TrayTone tone)
        {
            // Preserve the two sliders from the application mark at 16px.
            var color = tone == TrayTone.Daily ? Color.FromArgb(16,167,107) :
                tone == TrayTone.Ace ? Color.FromArgb(40,123,236) :
                tone == TrayTone.Warning ? Color.FromArgb(255,202,52) : Color.FromArgb(112,135,151);
            using (var image = new Bitmap(32,32))
            using (var g = Graphics.FromImage(image))
            using (var face = new SolidBrush(color))
            using (var shape = new GraphicsPath())
            using (var line = new Pen(Color.FromArgb(211,255,255,255),2.6f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                shape.AddArc(1,1,14,14,180,90);
                shape.AddArc(17,1,14,14,270,90);
                shape.AddArc(17,17,14,14,0,90);
                shape.AddArc(1,17,14,14,90,90);
                shape.CloseFigure();
                g.FillPath(face,shape);
                if (tone == TrayTone.Warning)
                {
                    g.FillRectangle(Brushes.Black,14,6,4,12);
                    g.FillEllipse(Brushes.Black,13.5f,21,5,5);
                }
                else
                {
                    line.StartCap = line.EndCap = LineCap.Round;
                    g.DrawLine(line,6,11,26,11);
                    g.DrawLine(line,6,21,26,21);
                    int x = tone == TrayTone.Ace ? 7 : 17;
                    g.FillEllipse(Brushes.White,x,7,8,8);
                    g.FillEllipse(Brushes.White,24-x,17,8,8);
                }
                IntPtr native = image.GetHicon();
                try { return (Icon)Icon.FromHandle(native).Clone(); }
                finally { DestroyIcon(native); }
            }
        }
    }
}
