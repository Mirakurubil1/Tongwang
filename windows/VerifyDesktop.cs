using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Tongwang
{
    internal sealed class FixtureProcess : IDisposable
    {
        private readonly Process process;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1);

        internal FixtureProcess(string python, string fixture)
        {
            process = Process.Start(new ProcessStartInfo(python, "-X utf8 -B " + AppPaths.Quote(fixture))
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                CreateNoWindow = true,
            });
        }

        internal async Task<HttpResponseMessage> Exchange(HttpRequestMessage request, string source, CancellationToken cancel)
        {
            await gate.WaitAsync(cancel);
            try
            {
                var headers = request.Headers.ToDictionary(header => header.Key, header => String.Join(", ", header.Value));
                headers["Host"] = request.RequestUri.Authority;
                var body = new byte[0];
                if (request.Content != null)
                {
                    foreach (var pair in request.Content.Headers) headers[pair.Key] = String.Join(", ", pair.Value);
                    body = await request.Content.ReadAsByteArrayAsync();
                }
                var serializer = new JavaScriptSerializer();
                var wire = new { id = 1, source = source, method = request.Method.Method, path = request.RequestUri.PathAndQuery, headers = headers, body = Convert.ToBase64String(body) };
                await process.StandardInput.WriteLineAsync(serializer.Serialize(wire));
                await process.StandardInput.FlushAsync();
                string result = await process.StandardOutput.ReadLineAsync();
                var reply = serializer.Deserialize<Dictionary<string, object>>(result);
                var response = new HttpResponseMessage((HttpStatusCode)Convert.ToInt32(reply["status"])) { Content = new ByteArrayContent(Convert.FromBase64String((string)reply["body"])) };
                foreach (System.Collections.ArrayList header in (System.Collections.ArrayList)reply["headers"])
                {
                    if (!response.Headers.TryAddWithoutValidation((string)header[0], (string)header[1]))
                        response.Content.Headers.TryAddWithoutValidation((string)header[0], (string)header[1]);
                }
                return response;
            }
            finally { gate.Release(); }
        }

        public void Dispose()
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(2500)) process.Kill();
            process.Dispose();
            gate.Dispose();
        }
    }

    internal sealed class FixtureTransport : HttpMessageHandler
    {
        private readonly FixtureProcess fixture;
        private readonly string ip;
        internal FixtureTransport(FixtureProcess fixture, string ip) { this.fixture = fixture; this.ip = ip; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { return fixture.Exchange(request, ip, cancellationToken); }
    }

    internal static class DesktopCheck
    {
        private const int MouseMove = 0x0200, LeftDown = 0x0201, LeftUp = 0x0202, LeftDoubleClick = 0x0203;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr buttons, IntPtr coordinates);

        private static void Mouse(Control control, int message, int x, int y)
        {
            SendMessage(control.Handle, message, new IntPtr(message == LeftUp ? 0 : 1), new IntPtr((y << 16) | (x & 0xffff)));
        }

        private static void Check(bool result, string message)
        {
            if (!result) throw new Exception(message);
        }

        [STAThread]
        private static void Main(string[] arguments)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Check(ChatApi.Normalize("192.168.1.4") == "http://192.168.1.4:8765", "Missing default LAN port");
            Check(ChatApi.Normalize("http://192.168.1.4:80/") == "http://192.168.1.4:80", "Explicit port not preserved");
            const string lan = "http://192.168.1.4:8765";
            Check(LanAddress.Shareable("http://127.0.0.1:8765", lan) == lan, "Copy should choose LAN address over loopback");
            Check(LanAddress.Display("127.0.0.1", lan) == "192.168.1.4", "Old host should use the LAN address in devices");
            Check(LanAddress.Display("127.0.0.1", null) == "本机", "Local-only mode should show a label");
            Check(LanAddress.Display("192.168.1.19", lan) == "192.168.1.19", "A connected peer's IP should be preserved");
            var stage = new Rectangle(-1920, 0, 1280, 724);
            foreach (var small in new[] { new Rectangle(-1910, 6, 60, 60), new Rectangle(-784, 660, 60, 60) })
            {
                var large = FloatingPlacement.Expand(small, stage, new Size(824, 534));
                Check(stage.Contains(large) && large.Contains(small), "Expanding moved the tab outside the chat or monitor");
            }
            VerifyChat(arguments[0], arguments[1], arguments[2]).GetAwaiter().GetResult();

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            VerifyOnlineFinder();
            VerifyFloatingPixels();
            VerifyMarkdown();
            using (var window = new DesktopWindow())
            {
                window.Show();
                var initial = window.Bounds;
                window.Location = Cursor.Position - new Size(initial.Width / 2, initial.Height / 2);
                var tick = typeof(DesktopWindow).GetMethod("HoverTick", BindingFlags.Instance | BindingFlags.NonPublic);
                for (int i = 0; i < 12; i++) tick.Invoke(window, null);
                Check(window.Size == initial.Size, "Hover opened the compact chat");
                window.Location = initial.Location;

                int center = initial.Width / 2;
                Check(window.TopMost && initial.Width == initial.Height && initial.Width <= 80, "Float should start round and compact");
                Check(window.Region == null, "A binary window region clips the smooth rim and exterior shadow");
                int hitCenter = HitTest(window, center, center), hitShadow = HitTest(window, center, initial.Height - 6);
                Check(hitCenter == 1 && hitShadow == -1 && HitTest(window, 19, 15) == 1 && HitTest(window, center, 15) == -1,
                    "The cat face and ears should accept clicks, while the shadow and gap between the ears should not");
                Mouse(window, LeftDown, center, center);
                Mouse(window, LeftUp, center, center);
                Check(window.Bounds == initial, "A single click opened or moved the chat");
                Mouse(window, LeftDoubleClick, center, center);
                Mouse(window, LeftUp, center, center);
                Check(window.Width > 500 && window.Height > 300, "Double-click did not open the chat");
                var corner = window.PointToClient(new Point(window.Right - 2, window.Bottom - 2));
                Check(HitTest(window, corner.X, corner.Y) == 17, "Expanded bottom-right border cannot resize");
                window.Size = new Size(720, 470);
                var resized = window.Size;
                window.Collapse();
                window.Expand(false);
                Check(window.Size == resized, "Expanded size lost on reopening");
                var maximize = (Button)typeof(DesktopWindow).GetField("maximizeButton", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(window);
                maximize.PerformClick();
                Check(window.WindowState == FormWindowState.Maximized, "Maximize action failed");
                Check(Screen.FromControl(window).WorkingArea == window.Bounds, "Maximized chat must fit the monitor's work area");
                window.Collapse();
                Check(window.Bounds == initial, "Collapsing a maximized window changed the float");
                window.Expand(false);
                Check(window.WindowState == FormWindowState.Maximized, "Reopening lost the maximized state");
                maximize.PerformClick();
                Check(window.WindowState == FormWindowState.Normal && window.Size == resized, "Restore lost the user's size");
                VerifyHistoryResize(window, maximize);
                window.Collapse();
                Check(window.Bounds == initial, "Float did not return to its original bounds");

                Mouse(window, LeftDown, center, center);
                Mouse(window, MouseMove, center - 30, center);
                Mouse(window, LeftUp, center, center);
                var dropped = initial;
                dropped.Offset(-30, 0);
                Check(window.Bounds == dropped, "Dragging should move the compact float and leave it closed");

                Mouse(window, LeftDown, center, center);
                Mouse(window, LeftUp, center, center);
                Mouse(window, LeftDoubleClick, center, center);
                Mouse(window, MouseMove, center - 20, center);
                Mouse(window, LeftUp, center, center);
                dropped.Offset(-20, 0);
                Check(window.Bounds == dropped, "Dragging the second press of a double-click should only move the float");
                window.Close();
            }
            Console.WriteLine("PASS: cat silhouette hit area, hover, single-click, double-click, drag and collapse.");
        }

        private static void VerifyHistoryResize(DesktopWindow window, Button maximize)
        {
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var messages = (List<ChatMessage>)typeof(DesktopWindow).GetField("MessageList", fields).GetValue(window);
            string body = String.Concat(Enumerable.Repeat("核对 **联调结果** 和 `created_at` 字段。", 12));
            for (int i = 0; i < 50; i++)
                messages.Add(new ChatMessage { id = i + 1, sender = "测试", sender_id = 1, body = body });
            typeof(DesktopWindow).GetMethod("ShowMessages", fields).Invoke(window, new object[] { false, messages.Count });
            var timeline = (FlowLayoutPanel)typeof(DesktopWindow).GetField("timeline", fields).GetValue(window);
            var cards = timeline.Controls.OfType<MessageCard>().ToArray();
            int initialWidth = cards[0].Width, initialHeight = cards[0].Height, sizeChanges = 0;
            int initialWindowWidth = window.Width;
            foreach (var card in cards) card.SizeChanged += delegate { sizeChanges++; };

            var elapsed = Stopwatch.StartNew();
            SendMessage(window.Handle, 0x0231, IntPtr.Zero, IntPtr.Zero); // WM_ENTERSIZEMOVE
            for (int step = 0; step < 24; step++) window.Width += 6;
            long dragMilliseconds = elapsed.ElapsedMilliseconds;
            SendMessage(window.Handle, 0x0232, IntPtr.Zero, IntPtr.Zero); // WM_EXITSIZEMOVE
            elapsed.Stop();
            Console.WriteLine("History resize: {0} changes to 50 cards over 24 width steps in {1} ms, final reflow {2} ms.", sizeChanges, dragMilliseconds, elapsed.ElapsedMilliseconds - dragMilliseconds);
            Check(cards.All(card => card.Width > initialWidth && card.Height < initialHeight), "Chat history did not wrap at the final width");
            Check(sizeChanges <= 3 * cards.Length, "Dragging repeatedly reflowed the entire history");

            // Pump the real layout timer while keeping the synthetic conversation independent of the local node.
            typeof(DesktopWindow).GetField("connecting", fields).SetValue(window, true);
            SendMessage(window.Handle, 0x0231, IntPtr.Zero, IntPtr.Zero);
            window.Width = initialWindowWidth;
            WaitForLayout(() => cards.All(card => card.Width == initialWidth && card.Height == initialHeight));
            SendMessage(window.Handle, 0x0232, IntPtr.Zero, IntPtr.Zero);
            maximize.PerformClick();
            WaitForLayout(() => cards.All(card => card.Width > initialWidth && card.Height < initialHeight));
            maximize.PerformClick();
            WaitForLayout(() => cards.All(card => card.Width == initialWidth && card.Height == initialHeight));
        }

        private static void WaitForLayout(Func<bool> ready)
        {
            var timeout = Stopwatch.StartNew();
            while (!ready() && timeout.ElapsedMilliseconds < 5000)
            {
                Application.DoEvents();
                Thread.Sleep(1);
            }
            Check(ready(), "Chat history did not settle at the new window size");
        }

        private static void VerifyMarkdown()
        {
            const string source = "## 联调参数\n\n1. **创建时间**按 `created_at` 查询。" +
                "出组记录包含起止当天，所有接口使用相同的日期筛选。\n2. 参数 pending_disease_id\n\n" +
                "> 请核对环境。\n\n```text\n  {\\b 原样} **code**\n```";
            using (var host = new Form())
            using (var card = new MessageCard(new ChatMessage { body = source, sender = "测试" }, false, host.Font, host.Font))
            {
                host.Controls.Add(card);
                host.CreateControl();
                card.Fit(650);
                var text = card.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<RichTextBox>()).SingleOrDefault();
                Check(text != null, "Formatted message rendered as a plain label");
                Check(text.Text.Contains("pending_disease_id") && text.Text.Contains("  {\\b 原样} **code**") && !text.Text.Contains("##"), "Literal text or Markdown block parsing lost");
                text.Select(text.Text.IndexOf("创建时间"), 4);
                Check(text.SelectionFont.Bold && text.SelectionHangingIndent > 0, "List emphasis or hanging indent lost");
                text.Select(text.Text.IndexOf("created_at"), 5);
                Check(text.SelectionFont.Name == "Consolas", "Inline code font lost");
                int wide = card.Height;
                card.Fit(240);
                Check(card.Height > wide && text.GetPositionFromCharIndex(text.TextLength - 1).Y < text.ClientSize.Height, "Narrow chat cropped the formatted message");
                card.Fit(650);
                Check(card.Height == wide, "Reflow did not restore the original layout");
            }
            Console.WriteLine("PASS: Markdown heading, list, emphasis, code, literal escapes and width reflow.");
        }

        private static void VerifyFloatingPixels()
        {
            using (var icon = FloatingIcon.Render(false))
            using (var unread = FloatingIcon.Render(true))
            {
                int center = icon.Width / 2;
                Check(icon.GetPixel(0, 0).A == 0 && icon.GetPixel(center, icon.Height - 1).A == 0, "Shadow clipped at the window boundary");
                int near = icon.GetPixel(center, 65).A, far = icon.GetPixel(center, 71).A;
                Check(near > far && far > 0 && near < 128, "Missing translucent shadow below the face");
                var rim = from x in Enumerable.Range(12, 28) from y in Enumerable.Range(7, 18)
                          let alpha = icon.GetPixel(x, y).A where alpha > 128 && alpha < 240 select alpha;
                Check(rim.Distinct().Count() >= 6, "The curved edge lost its antialiasing");
                var dot = unread.GetPixel(59, 21);
                Check(dot.R > dot.B && dot != icon.GetPixel(59, 21) && unread.GetPixel(center, center) == icon.GetPixel(center, center),
                    "Unread indicator should be a separate dot over the same brand");
            }
            Console.WriteLine("PASS: smooth alpha rim, fading exterior shadow and unread dot.");
        }

        private static int HitTest(Form window, int x, int y)
        {
            var point = window.PointToScreen(new Point(x, y));
            return SendMessage(window.Handle, 0x0084, IntPtr.Zero, new IntPtr((point.Y << 16) | (point.X & 0xffff))).ToInt32();
        }

        private static void VerifyOnlineFinder()
        {
            var a = new Person { id = 1, name = "阿宁", ip = "192.0.2.11", online = true };
            var b = new Person { id = 2, name = "小陈", ip = "192.0.2.12", online = true };
            var offline = new Person { id = 3, name = "阿南", ip = "192.0.2.13", online = false };
            using (var finder = new FindPersonDialog())
            {
                var list = finder.Controls.OfType<ListBox>().Single();
                var search = finder.Controls.OfType<TextBox>().Single();
                finder.SetPeople(new[] { a, b, offline });
                Check(list.Items.Count == 2 && list.Items.Contains(a) && list.Items.Contains(b), "Opening Find must list all online peers");
                search.Text = "阿";
                Check(list.Items.Count == 1 && finder.SelectedPerson.id == a.id, "Nickname search included an offline peer");
                search.Text = ".12";
                Check(list.Items.Count == 1 && finder.SelectedPerson.id == b.id, "IP filter selected the wrong person");
                search.Clear();
                Check(list.Items.Count == 2, "Clearing the filter did not restore online peers");
                finder.SetPeople(new[] { a, offline });
                Check(list.Items.Count == 1 && list.Items.Contains(a) && finder.SelectedPerson == null, "A departing peer silently redirected the selection");
                finder.SetPeople(new[] { offline });
                Check(list.Items.Count == 0 && !((Button)finder.AcceptButton).Enabled, "Empty online list allowed a chat");
                finder.SetPeople(new[] { offline, b });
                Check(list.Items.Count == 1 && finder.SelectedPerson.id == b.id, "A newly online peer did not appear");
            }
            Console.WriteLine("PASS: live online finder, nickname and IP filters, empty state and selection during presence changes.");
        }

        private static async Task VerifyChat(string python, string fixtureCode, string folder)
        {
            const string origin = "http://192.168.1.4:8765";
            using (var fixture = new FixtureProcess(python, fixtureCode))
            using (var alice = new ChatApi(origin, null, new FixtureTransport(fixture, "192.168.1.12")))
            using (var bob = new ChatApi(origin, null, new FixtureTransport(fixture, "192.168.1.19")))
            {
                await alice.ConnectAsync("小艾");
                await bob.ConnectAsync("小波");
                var a = await alice.StateAsync(0, 0, 0);
                var b = await bob.StateAsync(0, 0, 0);
                Check(a.people.Single().ip == "192.168.1.19" && a.people.Single().name == "小波", "LAN device or encoding lost");
                using (var rejoin = new ChatApi(origin, bob.Token, new FixtureTransport(fixture, "192.168.1.19")))
                {
                    await rejoin.ConnectAsync("新昵称");
                    Check((await rejoin.StateAsync(0, 0, 0)).me.id == b.me.id, "Remembered native token did not reconnect to the same profile");
                }

                long work = await alice.OpenDirectAsync(b.me.id, "งาน 工作");
                long files = await alice.OpenDirectAsync(b.me.id, "文件");
                Check(work != files, "The same person needs separate topics");
                Check(await bob.OpenDirectAsync(a.me.id, "งาน 工作") == work, "A topic should reopen for both members");
                var tracker = new UnreadTracker();
                Check(tracker.Observe((await bob.StateAsync(0, 0, 0)).rooms, 0).Length == 0, "Initial poll emitted old notifications");
                await alice.SendAsync(work, "工作消息\n第二行", Guid.NewGuid().ToString("N"));
                b = await bob.StateAsync(work, 0, 0);
                Check(b.messages.Single().body == "工作消息\n第二行", "Native text exchange failed");
                Check(b.rooms.Single(room => room.id == files).unread == 0, "Unread state crossed conversation boundary");
                Check(tracker.Observe(b.rooms, 0).Single().id == work, "New background message should notify the right topic");
                Check(tracker.Observe(b.rooms, 0).Length == 0, "Duplicate polling triggered another alert");
                await bob.ReadAsync(work, b.messages.Single().id);
                await bob.SendAsync(work, "已读", Guid.NewGuid().ToString("N"));
                Check(tracker.Observe((await bob.StateAsync(0, 0, 0)).rooms, 0).Length == 0, "Own message triggered a notification");

                string local = Path.Combine(folder, "测试 文件.bin");
                string received = Path.Combine(folder, "收到.bin");
                byte[] original = Enumerable.Range(0, 4096).Select(index => (byte)(index % 251)).ToArray();
                File.WriteAllBytes(local, original);
                await alice.UploadAsync(files, local);
                b = await bob.StateAsync(files, 0, 0);
                var attachment = b.messages.Single();
                Check(attachment.file_name == "测试 文件.bin" && attachment.file_size == original.Length, "Native upload lost original name or size");
                Check(tracker.Observe(b.rooms, files).Length == 0, "Currently visible conversation should not alert");
                await bob.DownloadAsync(attachment.id, received);
                Check(File.ReadAllBytes(received).SequenceEqual(original), "Native download was different from upload");
                await bob.DeleteAsync(work);
                b = await bob.StateAsync(0, 0, 0);
                Check(!b.rooms.Any(room => room.id == work) && b.rooms.Any(room => room.id == files), "Delete affected a neighboring topic");
            }
            Console.WriteLine("PASS: Native client JSON/cookie protocol, two topics per peer, file transfer, notifications, and scoped deletion.");
        }
    }
}
