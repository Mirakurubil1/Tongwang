using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Xml;

namespace Bingliao
{
    // The two icon sources use the same 256-unit viewBox, filled paths, and ellipses.
    internal static class RasterizeIcon
    {
        private static float Number(string value)
        {
            return Single.Parse(value, CultureInfo.InvariantCulture);
        }

        private static float Attribute(XmlElement element, string name) { return Number(element.GetAttribute(name)); }

        private static PointF Point(string[] tokens, ref int index)
        {
            return new PointF(Number(tokens[index++]), Number(tokens[index++]));
        }

        private static void FillPath(Graphics graphics, Brush brush, string data)
        {
            var tokens = data.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            using (var path = new GraphicsPath(FillMode.Winding))
            {
                PointF current = PointF.Empty;
                for (int index = 0; index < tokens.Length; )
                {
                    switch (tokens[index++])
                    {
                        case "M": path.StartFigure(); current = Point(tokens, ref index); break;
                        case "L":
                            var end = Point(tokens, ref index);
                            path.AddLine(current, end);
                            current = end;
                            break;
                        case "C":
                            var first = Point(tokens, ref index);
                            var second = Point(tokens, ref index);
                            var finish = Point(tokens, ref index);
                            path.AddBezier(current, first, second, finish);
                            current = finish;
                            break;
                        case "Z": path.CloseFigure(); break;
                        default: throw new ArgumentException("Unsupported command in the app icon path.");
                    }
                }
                graphics.FillPath(brush, path);
            }
        }

        private static void Main(string[] args)
        {
            const int size = 512;
            var svg = new XmlDocument { XmlResolver = null };
            svg.Load(args[0]);
            if (svg.DocumentElement.GetAttribute("viewBox") != "0 0 256 256")
                throw new ArgumentException("App icons must use a 256-unit square viewBox.");

            using (var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.ScaleTransform(2, 2);
                foreach (XmlElement element in svg.DocumentElement.ChildNodes)
                {
                    // The app fills this bubble with the current count.
                    if (element.GetAttribute("id") == "count-example") continue;
                    using (var brush = new SolidBrush(ColorTranslator.FromHtml(element.GetAttribute("fill"))))
                    {
                        if (element.LocalName == "path") FillPath(graphics, brush, element.GetAttribute("d"));
                        else if (element.LocalName == "ellipse")
                        {
                            float rx = Attribute(element, "rx"), ry = Attribute(element, "ry");
                            graphics.FillEllipse(brush, Attribute(element, "cx") - rx, Attribute(element, "cy") - ry, 2 * rx, 2 * ry);
                        }
                        else throw new ArgumentException("Unsupported shape in the app icon.");
                    }
                }
                bitmap.Save(args[1], ImageFormat.Png);
            }
        }
    }
}
