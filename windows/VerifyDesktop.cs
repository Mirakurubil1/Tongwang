using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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
            foreach (var small in new[] { new Rectangle(-1910, 6, 132, 46), new Rectangle(-784, 660, 132, 46) })
            {
                var large = FloatingPlacement.Expand(small, stage, new Size(824, 534));
                Check(stage.Contains(large) && large.Contains(small), "Expanding moved the tab outside the chat or monitor");
            }
            VerifyChat(arguments[0], arguments[1], arguments[2]).GetAwaiter().GetResult();

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var window = new DesktopWindow())
            {
                window.CreateControl();
                var initial = window.Bounds;
                Check(window.TopMost && initial.Width == 132, "Float should start compact and always on top");
                window.Expand(false);
                Check(window.Width > 500 && window.Height > 300, "Chat did not expand");
                window.Collapse();
                Check(window.Bounds == initial, "Float did not return to its original bounds");
                window.Close();
            }
            Console.WriteLine("PASS: Windows float construction, expansion and collapse.");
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
