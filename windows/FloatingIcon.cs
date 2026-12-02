using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Bingliao
{
    internal static class FloatingIcon
    {
        internal const int Size = 80;
        internal const int LayeredStyle = 0x80000; // WS_EX_LAYERED
        private static readonly Bitmap Brand = new Bitmap(typeof(FloatingIcon), "Brand.png");
        private static readonly Bitmap Floating = new Bitmap(typeof(FloatingIcon), "Floating.png");

        internal static bool Contains(Point point)
        {
            // Shadow opacity stays below half, so only the visible silhouette accepts clicks.
            return point.X >= 0 && point.X < Size && point.Y >= 0 && point.Y < Size
                && Floating.GetPixel(point.X, point.Y).A >= 128;
        }

        internal static void DrawBrand(Graphics graphics, Rectangle bounds)
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(Brand, bounds);
        }

        internal static Bitmap Render(bool unread)
        {
            var image = Floating.Clone(new Rectangle(0, 0, Size, Size), PixelFormat.Format32bppPArgb);
            if (!unread) return image;
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillEllipse(Brushes.White, 53, 15, 12, 12);
                using (var fill = new SolidBrush(Color.FromArgb(218, 66, 81)))
                    graphics.FillEllipse(fill, 55, 17, 8, 8);
            }
            return image;
        }

        // WinForms regions have a binary edge. Present premultiplied pixels directly to the compositor.
        internal static void Present(IntPtr window, bool unread)
        {
            using (var image = Render(unread))
            {
                IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
                if (dc == IntPtr.Zero) throw new Win32Exception();
                IntPtr bitmap = IntPtr.Zero, previous = IntPtr.Zero;
                try
                {
                    bitmap = image.GetHbitmap(Color.FromArgb(0));
                    previous = SelectObject(dc, bitmap);
                    var size = image.Size;
                    var origin = Point.Empty;
                    var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 };
                    if (!UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref origin, 0, ref blend, 2))
                        throw new Win32Exception();
                }
                finally
                {
                    if (previous != IntPtr.Zero) SelectObject(dc, previous);
                    if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                    DeleteDC(dc);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BlendFunction { internal byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr position, ref Size size,
            IntPtr source, ref Point origin, int colorKey, ref BlendFunction blend, int flags);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr handle);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    }
}
