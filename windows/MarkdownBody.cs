using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Tongwang
{
    // Use RichEdit for both line wrapping and height measurement, including mixed CJK and code fonts.
    internal sealed class MarkdownBody : RichTextBox
    {
        private readonly int naturalWidth;
        private Size contentSize;
        private int measuredWidth;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        internal MarkdownBody(string source, Font font, Color background)
        {
            BorderStyle = BorderStyle.None;
            Font = font;
            BackColor = background;
            ReadOnly = true;
            TabStop = false;
            DetectUrls = false;
            ScrollBars = RichTextBoxScrollBars.None;
            AccessibleRole = AccessibleRole.StaticText;
            ContentsResized += delegate(object sender, ContentsResizedEventArgs e) { contentSize = e.NewRectangle.Size; };
            WordWrap = false;
            Rtf = ChatMarkdown.Format(source);
            RequestContentSize();
            naturalWidth = contentSize.Width + 2;
            WordWrap = true;
        }

        internal Size Fit(int maxWidth)
        {
            int width = Math.Min(maxWidth, Math.Max(34, naturalWidth));
            if (measuredWidth != width)
            {
                Width = width;
                RequestContentSize();
                measuredWidth = width;
            }
            return new Size(width, Math.Max(Font.Height, contentSize.Height) + 2);
        }

        private void RequestContentSize() { SendMessage(Handle, 0x0441, IntPtr.Zero, IntPtr.Zero); } // EM_REQUESTRESIZE

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x020A) // Route the mouse wheel to chat history, including over selected text.
            {
                for (Control c = Parent; c != null; c = c.Parent)
                    if (c is FlowLayoutPanel)
                    {
                        m.Result = SendMessage(c.Handle, m.Msg, m.WParam, m.LParam);
                        return;
                    }
            }
            base.WndProc(ref m);
        }
    }

    internal static class ChatMarkdown
    {
        private static readonly Regex Block = new Regex(@"^(?<indent> *)(?:(?<heading>#{1,6})[ \t]+|(?<marker>[-+*]|\d{1,9}[.)])[ \t]+|(?<quote>>)[ \t]?)");
        private static readonly Regex Fence = new Regex(@"^ {0,3}(?<fence>`{3,}|~{3,})(?<info>.*)$");
        private static readonly Regex Inline = new Regex(
            @"\\(?<escaped>[\\`*_{}\[\]()#+.!>~-])|(?<!`)(?<ticks>`+)(?!`)(?<code>.+?)(?<!`)\k<ticks>(?!`)" +
            @"|(?<bold>\*\*|(?<![A-Za-z0-9_])__)(?!\s)(?<strong>.+?)(?<!\s)\k<bold>" +
            @"|(?<italic>(?<!\*)\*(?!\*)|(?<![A-Za-z0-9_])_(?!_))(?!\s)(?<em>.+?)(?<!\s)\k<italic>");

        internal static string Format(string source)
        {
            var rtf = new StringBuilder(@"{\rtf1\ansi\deff0\uc1{\fonttbl{\f0\fnil Microsoft YaHei UI;}{\f1\fmodern Consolas;}}");
            rtf.Append(@"{\colortbl ;");
            foreach (Color color in new[] { Theme.Ink, Theme.Accent, Theme.Muted, Theme.Pale })
                rtf.AppendFormat(@"\red{0}\green{1}\blue{2};", color.R, color.G, color.B);
            rtf.Append("}");
            string fence = null;
            bool first = true, gap = false;
            foreach (var line in source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var fenceLine = Fence.Match(line);
                if (fenceLine.Success)
                {
                    string marker = fenceLine.Groups["fence"].Value;
                    if (fence == null) { fence = marker; gap = true; continue; }
                    if (marker[0] == fence[0] && marker.Length >= fence.Length && fenceLine.Groups["info"].Value.Trim().Length == 0)
                    { fence = null; gap = true; continue; }
                }
                if (fence == null && String.IsNullOrWhiteSpace(line)) { gap = true; continue; }
                if (!first) rtf.Append(@"\par ");
                rtf.Append(@"\pard\plain\f0\fs20\cf1");
                if (gap && !first) rtf.Append(@"\sb105");
                first = gap = false;
                if (fence != null)
                {
                    rtf.Append(@"\li135\f1\fs19\highlight4 ");
                    Literal(rtf, line);
                    continue;
                }
                var block = Block.Match(line);
                if (block.Groups["heading"].Success)
                {
                    int level = block.Groups["heading"].Length;
                    rtf.Append(level == 1 ? @"\fs29" : level == 2 ? @"\fs25" : @"\fs22");
                    rtf.Append(@"\b\sa65 ");
                }
                else if (block.Groups["marker"].Success)
                {
                    string marker = block.Groups["marker"].Value;
                    int indent = Math.Min(8, block.Groups["indent"].Length) * 90;
                    int hanging = Math.Max(300, marker.Length * 105);
                    rtf.AppendFormat(@"\li{0}\fi-{1}\tx{0}\sa55 {{\cf2 ", indent + hanging, hanging);
                    Literal(rtf, Char.IsDigit(marker[0]) ? marker : "•");
                    rtf.Append(@"}\tab ");
                }
                else if (block.Groups["quote"].Success) rtf.Append(@"\li210\cf3 ");
                else rtf.Append(" ");
                Inlines(rtf, line.Substring(block.Length));
            }
            return rtf.Append("}").ToString();
        }

        private static void Inlines(StringBuilder rtf, string line)
        {
            int start = 0;
            foreach (Match match in Inline.Matches(line))
            {
                Literal(rtf, line.Substring(start, match.Index - start));
                if (match.Groups["escaped"].Success) Literal(rtf, match.Groups["escaped"].Value);
                else if (match.Groups["code"].Success)
                {
                    rtf.Append(@"{\f1\cf2\highlight4 ");
                    Literal(rtf, match.Groups["code"].Value);
                    rtf.Append("}");
                }
                else
                {
                    bool bold = match.Groups["strong"].Success;
                    rtf.Append(bold ? @"{\b " : @"{\i ");
                    Inlines(rtf, match.Groups[bold ? "strong" : "em"].Value);
                    rtf.Append("}");
                }
                start = match.Index + match.Length;
            }
            Literal(rtf, line.Substring(start));
        }

        private static void Literal(StringBuilder rtf, string value)
        {
            foreach (char c in value)
            {
                if (c == '\\' || c == '{' || c == '}') rtf.Append('\\').Append(c);
                else if (c == '\t') rtf.Append(@"\tab ");
                else if (c >= 127 || c < 32) rtf.Append(@"\u").Append(unchecked((short)c)).Append('?');
                else rtf.Append(c);
            }
        }
    }
}
