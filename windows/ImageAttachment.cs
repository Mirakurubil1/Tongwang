using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Bingliao
{
    internal static class ImageAttachment
    {
        internal const int ByteLimit = 16 * 1024 * 1024;
        internal static readonly Size ThumbnailSize = new Size(300, 200);
        internal static readonly Size ViewerSize = new Size(1920, 1440);

        private static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff" };

        internal static bool CanPreview(ChatMessage message)
        {
            if (String.IsNullOrEmpty(message.file_name) || message.file_size > ByteLimit) return false;
            foreach (var extension in Extensions)
                if (message.file_name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static async Task<Bitmap> LoadAsync(ChatApi api, long id, Size bounds, CancellationToken cancellation)
        {
            var bytes = await api.ReadAttachmentAsync(id, ByteLimit, cancellation).ConfigureAwait(false);
            return await Task.Run(() => Decode(bytes, bounds), cancellation).ConfigureAwait(false);
        }

        internal static Size Fit(Size image, Size bounds)
        {
            double scale = Math.Min(1, Math.Min((double)bounds.Width / image.Width, (double)bounds.Height / image.Height));
            return new Size(Math.Max(1, (int)Math.Round(image.Width * scale)), Math.Max(1, (int)Math.Round(image.Height * scale)));
        }

        internal static Bitmap Decode(byte[] bytes, Size bounds)
        {
            using (var input = new MemoryStream(bytes, false))
            using (var image = Image.FromStream(input, false, false))
            {
                if ((long)image.Width * image.Height > 48000000)
                    throw new InvalidDataException("图片尺寸过大，请下载原图查看。");
                var size = Fit(image.Size, bounds);
                var bitmap = new Bitmap(size.Width, size.Height);
                try
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        graphics.CompositingMode = CompositingMode.SourceCopy;
                        graphics.DrawImage(image, new Rectangle(Point.Empty, size));
                    }
                    return bitmap;
                }
                catch { bitmap.Dispose(); throw; }
            }
        }
    }

    internal sealed class ImagePreviewDialog : Form
    {
        internal ImagePreviewDialog(string fileName, Image image, Size workArea)
        {
            Text = fileName;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(Math.Min(1000, workArea.Width - 40), Math.Min(760, workArea.Height - 60));
            BackColor = Theme.Canvas;

            var picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = image, AccessibleName = "图片预览" };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(5) };
            var close = Theme.Button("关闭");
            close.DialogResult = DialogResult.Cancel;
            var save = Theme.Button("下载原图", true);
            save.Size = new Size(88, 30);
            save.DialogResult = DialogResult.OK;
            actions.Controls.Add(close);
            actions.Controls.Add(save);
            Controls.Add(picture);
            Controls.Add(actions);
            CancelButton = close;
        }
    }
}
