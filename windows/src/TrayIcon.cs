// Corner - the tray icon: the hot-corner picture (HotIcon.cs), the same one the Full Mode window shows on the taskbar.
// Always the white one, in light mode and in dark mode (the user's choice, 2026-11-30). Written by hand (HotIcon.cs and Logo.cs are generated).
using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace Corner
{
    partial class Shell
    {
        bool? trayDark; // the mode the tray's picture was last put there in (ApplyLogo replaces it when the mode changes)

        /// Puts the white hot-corner picture in the tray. Called after every ApplyLogo (Logo.cs), which puts the logo there.
        void ApplyTrayIcon()
        {
            if (tray == null || trayDark == Logo.Dark) return;
            try
            {
                var ms = new MemoryStream();
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(HotIcon.Image(false)));
                enc.Save(ms);
                ms.Position = 0;
                using (var big = new System.Drawing.Bitmap(ms))
                using (var small = new System.Drawing.Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(small))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.DrawImage(big, new System.Drawing.Rectangle(0, 0, 32, 32));
                    }
                    tray.Icon = System.Drawing.Icon.FromHandle(small.GetHicon());
                }
                trayDark = Logo.Dark;
            }
            catch (Exception ex) { Store.Log(ex); }
        }
    }
}
