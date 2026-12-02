using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Bingliao
{
    internal static class FloatingIcon
    {
        internal const int Size = 80;
        internal const int LayeredStyle = 0x80000; // WS_EX_LAYERED
        private static readonly Bitmap Brand = new Bitmap(typeof(FloatingIcon), "Brand.png");
        private static readonly Bitmap Floating = new Bitmap(typeof(FloatingIcon), "Floating.png");
        private static readonly Bitmap FloatingUnread = new Bitmap(typeof(FloatingIcon), "FloatingUnread.png");
        private static readonly Rectangle Artwork = new Rectangle(10, 7, 60, 60);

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

        internal static Bitmap Render(string count)
        {
            var source = count.Length == 0 ? Floating : FloatingUnread;
            var image = source.Clone(new Rectangle(0, 0, Size, Size), PixelFormat.Format32bppPArgb);
            if (count.Length == 0) return image;
            using (var graphics = Graphics.FromImage(image))
            using (var font = new Font("Segoe UI", count.Length == 1 ? 13f : count.Length == 2 ? 11.5f : 9f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var ink = new SolidBrush(Color.FromArgb(40, 32, 82)))
            using (var alignment = StringFormat.GenericTypographic)
            {
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                alignment.Alignment = StringAlignment.Center;
                alignment.LineAlignment = StringAlignment.Center;
                alignment.FormatFlags |= StringFormatFlags.NoWrap;
                var bubble = new RectangleF(Artwork.X + 150 * Artwork.Width / 256f, Artwork.Y + 49 * Artwork.Height / 256f,
                    84 * Artwork.Width / 256f, 56 * Artwork.Height / 256f);
                graphics.DrawString(count, font, ink, bubble, alignment);
            }
            return image;
        }

        internal static Icon CreateTrayIcon(string count)
        {
            int size = SystemInformation.SmallIconSize.Width;
            using (var image = Render(count))
            using (var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    graphics.DrawImage(image, new Rectangle(0, 0, size, size), Artwork, GraphicsUnit.Pixel);
                }
                IntPtr handle = bitmap.GetHicon();
                try
                {
                    using (var icon = Icon.FromHandle(handle)) return (Icon)icon.Clone();
                }
                finally { DestroyIcon(handle); }
            }
        }

        // WinForms regions have a binary edge. Present premultiplied pixels directly to the compositor.
        internal static void Present(IntPtr window, string count)
        {
            using (var image = Render(count))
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
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    }
}
