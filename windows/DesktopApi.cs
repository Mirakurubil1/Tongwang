using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Bingliao
{
    public sealed class Person
    {
        public long id { get; set; }
        public string name { get; set; }
        public string ip { get; set; }
        public bool online { get; set; }
    }

    public sealed class Room
    {
        public string ai_ref { get; set; }
        public long id { get; set; }
        public string name { get; set; }
        public string kind { get; set; }
        public long[] members { get; set; }
        public long cleared_to { get; set; }
        public long? last_incoming_id { get; set; }
        public long? last_at { get; set; }
        public int unread { get; set; }
        public string body { get; set; }
        public string file_name { get; set; }
    }

    public sealed class ChatMessage
    {
        public long id { get; set; }
        public long sender_id { get; set; }
        public string sender { get; set; }
        public long created_at { get; set; }
        public string body { get; set; }
        public string file_name { get; set; }
        public long? file_size { get; set; }
    }

    public sealed class ChatState
    {
        public bool network_ready { get; set; }
        public string network_error { get; set; }
        public Person me { get; set; }
        public Person[] people { get; set; }
        public Room[] rooms { get; set; }
        public ChatMessage[] messages { get; set; }
        public bool more { get; set; }
        public string entry { get; set; }
    }

    public sealed class SavedProfile
    {
        public string Nickname { get; set; }
        public string ProtectedToken { get; set; }
    }

    public sealed class DesktopSettings
    {
        public string Origin { get; set; }
        public string Nickname { get; set; }
        public bool Host { get; set; }
        public Dictionary<string, SavedProfile> Profiles { get; set; }

        public DesktopSettings()
        {
            Profiles = new Dictionary<string, SavedProfile>();
        }

        private static string SettingsPath { get { return Path.Combine(AppPaths.UserRoot, "desktop.json"); } }

        internal static DesktopSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                    return new JavaScriptSerializer().Deserialize<DesktopSettings>(File.ReadAllText(SettingsPath)) ?? new DesktopSettings();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
            return new DesktopSettings();
        }

        internal string GetToken(string origin)
        {
            SavedProfile profile;
            if (Profiles == null || !Profiles.TryGetValue(origin, out profile) || String.IsNullOrEmpty(profile.ProtectedToken)) return null;
            try
            {
                byte[] encrypted = Convert.FromBase64String(profile.ProtectedToken);
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));
            }
            catch (CryptographicException) { return null; }
            catch (FormatException) { return null; }
        }

        internal void Save(string origin, string nickname, bool isHost, string token)
        {
            Origin = origin;
            Nickname = nickname;
            Host = isHost;
            if (Profiles == null) Profiles = new Dictionary<string, SavedProfile>();
            if (!String.IsNullOrEmpty(token))
            {
                byte[] encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
                Profiles[origin] = new SavedProfile { Nickname = nickname, ProtectedToken = Convert.ToBase64String(encrypted) };
            }
            var path = SettingsPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
    }

    internal sealed class ChatApiError : Exception
    {
        internal readonly int Status;
        internal ChatApiError(int status, string message) : base(message) { Status = status; }
    }

    internal static class LanAddress
    {
        private static string ReachableHost(string endpoint)
        {
            Uri uri;
            IPAddress ip;
            return Uri.TryCreate(endpoint, UriKind.Absolute, out uri) && uri.Scheme == "http" &&
                IPAddress.TryParse(uri.Host, out ip) && ip.AddressFamily == AddressFamily.InterNetwork &&
                !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.Any) ? uri.Host : null;
        }

        internal static string Shareable(string connected, string advertised)
        {
            if (ReachableHost(connected) != null) return connected;
            return ReachableHost(advertised) == null ? null : advertised;
        }

        internal static string Display(string peer, string invite)
        {
            IPAddress address;
            return IPAddress.TryParse(peer, out address) && IPAddress.IsLoopback(address) ? ReachableHost(invite) ?? "本机" : peer;
        }
    }

    internal sealed class ChatApi : IDisposable
    {
        internal const long MaximumSize = 100L * 1024 * 1024;
        private readonly HttpClient http;
        private readonly CancellationTokenSource stopped = new CancellationTokenSource();
        internal string Token { get; set; }

        internal ChatApi(string origin, string token, HttpMessageHandler transport = null)
        {
            Token = token;
            http = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false });
            http.BaseAddress = new Uri(origin);
            http.Timeout = Timeout.InfiniteTimeSpan;
        }

        internal static string Normalize(string value)
        {
            value = (value ?? "").Trim();
            if (!value.Contains("://")) value = "http://" + value;
            Uri address;
            IPAddress ip;
            if (!Uri.TryCreate(value, UriKind.Absolute, out address) || address.Scheme != "http" ||
                !String.IsNullOrEmpty(address.UserInfo) || address.AbsolutePath != "/" ||
                !String.IsNullOrEmpty(address.Query) || !String.IsNullOrEmpty(address.Fragment) ||
                !IPAddress.TryParse(address.Host, out ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.Equals(IPAddress.Any))
                throw new ArgumentException("请输入主机的 IPv4 地址，例如 192.168.1.23:8765。");
            int port = address.IsDefaultPort && !Regex.IsMatch(value, @":\d+/?$") ? 8765 : address.Port;
            if (port < 1) throw new ArgumentException("请输入有效端口。");
            return "http://" + ip + ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        internal async Task ConnectAsync(string nickname)
        {
            if (!String.IsNullOrEmpty(Token))
            {
                try { await StateAsync(0, 0, 0); return; }
                catch (ChatApiError error) { if (error.Status != 401) throw; Token = null; }
            }
            await PostAsync("/api/join", new { name = nickname });
            if (String.IsNullOrEmpty(Token)) throw new ChatApiError(0, "主机没有返回有效的登录身份。");
        }

        internal Task SetLocalNameAsync(string name, string previousToken)
        {
            return PostAsync("/api/join", new { name = name, previous_token = previousToken });
        }

        internal Task<ChatState> StateAsync(long room, long after, long before)
        {
            return JsonAsync<ChatState>(HttpMethod.Get, "/api/state?room=" + room + "&after=" + after + "&before=" + before, null);
        }

        internal async Task<long> OpenDirectAsync(long person, string topic)
        {
            var response = await PostAsync("/api/rooms", new { kind = "direct", person = person, name = topic });
            return Convert.ToInt64(response["id"], CultureInfo.InvariantCulture);
        }

        internal async Task<long> MakeGroupAsync(string title, long[] people)
        {
            var response = await PostAsync("/api/rooms", new { kind = "group", name = title, people = people });
            return Convert.ToInt64(response["id"], CultureInfo.InvariantCulture);
        }

        internal Task SendAsync(long room, string body, string nonce)
        {
            return PostAsync(RoomPath(room, "send"), new { body = body, nonce = nonce });
        }

        internal Task ReadAsync(long room, long message)
        {
            return PostAsync(RoomPath(room, "read"), new { id = message });
        }

        internal Task DeleteAsync(long room)
        {
            return PostAsync(RoomPath(room, "delete"), new Dictionary<string, object>());
        }

        private Task<Dictionary<string, object>> PostAsync(string path, object body)
        {
            var serialized = new JavaScriptSerializer().Serialize(body);
            return JsonAsync<Dictionary<string, object>>(HttpMethod.Post, path, new StringContent(serialized, Encoding.UTF8, "application/json"));
        }

        private async Task<T> JsonAsync<T>(HttpMethod method, string path, HttpContent body)
        {
            using (var request = Request(method, path))
            using (var timeout = Limit(TimeSpan.FromSeconds(8)))
            {
                request.Content = body;
                using (var response = await http.SendAsync(request, timeout.Token))
                {
                    await Check(response);
                    IEnumerable<string> cookies;
                    if (response.Headers.TryGetValues("Set-Cookie", out cookies))
                    {
                        var cookie = Regex.Match(String.Join(";", cookies), @"(?:^|;\s*)tongwang=([A-Za-z0-9_-]+)");
                        if (cookie.Success) Token = cookie.Groups[1].Value;
                    }
                    return Serializer().Deserialize<T>(await response.Content.ReadAsStringAsync());
                }
            }
        }

        internal async Task UploadAsync(long room, string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
            using (var request = Request(HttpMethod.Post, RoomPath(room, "file")))
            using (var timeout = Limit(TimeSpan.FromMinutes(5)))
            {
                if (stream.Length > MaximumSize) throw new IOException("单个文件最多 100 MB。");
                request.Headers.TryAddWithoutValidation("X-File-Name", Uri.EscapeDataString(Path.GetFileName(path)));
                request.Headers.TryAddWithoutValidation("X-Message-Id", Guid.NewGuid().ToString("N"));
                request.Content = new StreamContent(stream);
                request.Content.Headers.ContentLength = stream.Length;
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using (var response = await http.SendAsync(request, timeout.Token)) await Check(response);
            }
        }

        internal async Task DownloadAsync(long message, string path)
        {
            var temp = Path.Combine(Path.GetDirectoryName(path), "Bingliao-" + Guid.NewGuid().ToString("N") + ".part");
            try
            {
                using (var request = Request(HttpMethod.Get, "/api/file/" + message))
                using (var timeout = Limit(TimeSpan.FromMinutes(5)))
                using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token))
                {
                    await Check(response);
                    using (var source = await response.Content.ReadAsStreamAsync())
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                    {
                        await source.CopyToAsync(file, 65536, timeout.Token);
                        var declared = response.Content.Headers.ContentLength;
                        if (declared.HasValue && declared.Value != file.Length) throw new IOException("文件未下载完整。");
                    }
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }

        internal async Task<byte[]> ReadAttachmentAsync(long message, int maxBytes, CancellationToken cancellation)
        {
            using (var request = Request(HttpMethod.Get, "/api/file/" + message))
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token, cancellation))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(18));
                using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                {
                    await Check(response).ConfigureAwait(false);
                    var declared = response.Content.Headers.ContentLength;
                    if (declared > maxBytes) throw new InvalidDataException("图片太大，请下载原图查看。");
                    using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var buffer = new MemoryStream(declared.HasValue ? (int)declared.Value : 0))
                    {
                        var chunk = new byte[65536];
                        int count;
                        while ((count = await source.ReadAsync(chunk, 0, chunk.Length, timeout.Token).ConfigureAwait(false)) != 0)
                        {
                            if (buffer.Length + count > maxBytes) throw new InvalidDataException("图片太大，请下载原图查看。");
                            buffer.Write(chunk, 0, count);
                        }
                        if (declared.HasValue && buffer.Length != declared.Value) throw new IOException("图片未下载完整。");
                        return buffer.ToArray();
                    }
                }
            }
        }

        private HttpRequestMessage Request(HttpMethod method, string path)
        {
            var request = new HttpRequestMessage(method, path);
            if (method == HttpMethod.Post) request.Headers.TryAddWithoutValidation("X-Tongwang", "1");
            if (!String.IsNullOrEmpty(Token)) request.Headers.TryAddWithoutValidation("Cookie", "tongwang=" + Token);
            return request;
        }

        private CancellationTokenSource Limit(TimeSpan limit)
        {
            var source = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
            source.CancelAfter(limit);
            return source;
        }

        private static async Task Check(HttpResponseMessage response)
        {
            if (response.IsSuccessStatusCode) return;
            string message = "主机返回错误（" + (int)response.StatusCode + "）。";
            try
            {
                var body = Serializer().Deserialize<Dictionary<string, string>>(await response.Content.ReadAsStringAsync());
                string error;
                if (body != null && body.TryGetValue("error", out error)) message = error;
            }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
            throw new ChatApiError((int)response.StatusCode, message);
        }

        private static string RoomPath(long id, string action) { return "/api/rooms/" + id + "/" + action; }
        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }; }

        public void Dispose()
        {
            stopped.Cancel();
            http.Dispose();
            stopped.Dispose();
        }
    }

    internal sealed class HostProcess : IDisposable
    {
        private Process worker;
        internal int Port { get; private set; }
        internal bool Running { get { return worker != null && !worker.HasExited; } }

        internal async Task StartAsync(int port)
        {
            if (Running && Port == port) return;
            Dispose();
#if PORTABLE
            var root = await Task.Run(() => PortablePayload.Prepare());
#else
            var root = AppDomain.CurrentDomain.BaseDirectory;
#endif
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var errorText = new StringBuilder();
            var next = new Process { EnableRaisingEvents = true };
            next.StartInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(root, "runtime", "python.exe"),
                Arguments = "-X utf8 -B " + AppPaths.Quote(Path.Combine(root, "server.py")) + " --managed --port " + port + " --data-dir " + AppPaths.Quote(AppPaths.Data),
                WorkingDirectory = root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            next.OutputDataReceived += delegate(object sender, DataReceivedEventArgs item)
            {
                if (item.Data != null && item.Data.Contains("http://127.0.0.1:" + port)) ready.TrySetResult(true);
            };
            next.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs item)
            {
                if (!String.IsNullOrEmpty(item.Data)) lock (errorText) { if (errorText.Length < 800) errorText.AppendLine(item.Data); }
            };
            next.Exited += delegate { ready.TrySetResult(false); };
            try
            {
                next.Start();
                worker = next;
                Port = port;
                next.BeginOutputReadLine();
                next.BeginErrorReadLine();
                var completed = await Task.WhenAny(ready.Task, Task.Delay(9000));
                if (completed == ready.Task && await ready.Task) return;
                if (next.HasExited) next.WaitForExit();
                string reason;
                lock (errorText) reason = errorText.ToString().Trim();
                throw new IOException(String.IsNullOrEmpty(reason) ? "主机启动失败。请检查端口是否已被占用。" : reason);
            }
            catch
            {
                if (worker == next) Dispose();
                else next.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            var process = worker;
            worker = null;
            if (process == null) return;
            try
            {
                if (!process.HasExited)
                {
                    process.StandardInput.Close();
                    if (!process.WaitForExit(1600) && !process.HasExited) process.Kill();
                }
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); }
        }
    }
}
