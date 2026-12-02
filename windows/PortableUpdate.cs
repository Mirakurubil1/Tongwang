using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Bingliao
{
    internal sealed class PortableUpdate
    {
        private const string Repository = "/Mirakurubil1/Tongwang";
        private const int MaxAssetBytes = 128 * 1024 * 1024;
        private const string StagePrefix = ".bingliao-update-";

        internal readonly Version Version;
        internal readonly Uri DownloadUrl;
        internal readonly long Size;
        internal readonly string Sha256;

        private PortableUpdate(Version version, Uri url, long size, string sha256)
        {
            Version = version;
            DownloadUrl = url;
            Size = size;
            Sha256 = sha256;
        }

        private sealed class Release
        {
            public string tag_name { get; set; }
            public bool draft { get; set; }
            public bool prerelease { get; set; }
            public Asset[] assets { get; set; }
        }

        private sealed class Asset
        {
            public string name { get; set; }
            public string browser_download_url { get; set; }
            public string digest { get; set; }
            public long size { get; set; }
        }

        internal static PortableUpdate ReadRelease(string json, Version current)
        {
            var release = new JavaScriptSerializer().Deserialize<Release>(json);
            Version version;
            if (release == null || release.draft || release.prerelease || release.tag_name == null ||
                !Regex.IsMatch(release.tag_name, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z") ||
                !System.Version.TryParse(release.tag_name.Substring(1), out version) || version <= current) return null;

            string name = "Bingliao-Portable-x64-v" + version + ".exe";
            var asset = (release.assets ?? new Asset[0]).SingleOrDefault(item => item != null && item.name == name);
            if (asset == null) return null;
            string expected = "https://github.com" + Repository + "/releases/download/" + release.tag_name + "/" + name;
            if (!String.Equals(asset.browser_download_url, expected, StringComparison.Ordinal) ||
                asset.size <= 0 || asset.size > MaxAssetBytes || !Regex.IsMatch(asset.digest ?? "", @"\Asha256:[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("发布包缺少有效的下载地址或 SHA-256 校验值。");
            return new PortableUpdate(version, new Uri(expected), asset.size, asset.digest.Substring(7).ToLowerInvariant());
        }

        internal static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = false, SslProtocols = SslProtocols.Tls12 };
            var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Bingliao/" + AppPaths.Version);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            return client;
        }

        internal static async Task<PortableUpdate> CheckAsync(HttpClient client, CancellationToken cancellation)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                var endpoint = "https://api.github.com/repos" + Repository + "/releases/latest";
                using (var response = await client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false))
                using (var buffer = new MemoryStream())
                {
                    if (response.StatusCode == HttpStatusCode.NotFound) return null;
                    response.EnsureSuccessStatusCode();
                    await ReadAsync(response.Content, buffer, 512 * 1024, deadline.Token).ConfigureAwait(false);
                    return ReadRelease(Encoding.UTF8.GetString(buffer.ToArray()), new Version(AppPaths.Version));
                }
            }
        }

        private static bool IsReleaseHost(Uri url)
        {
            return url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && url.UserInfo.Length == 0 &&
                (url.Host == "release-assets.githubusercontent.com" || url.Host == "objects.githubusercontent.com");
        }

        internal async Task<string> DownloadAsync(HttpClient client, string cache, CancellationToken cancellation)
        {
            Directory.CreateDirectory(cache);
            string ready = Path.Combine(cache, "Bingliao-" + Version + "-" + Sha256 + ".exe");
            if (HasDigest(ready, Size, Sha256) && HasVersion(ready, Version)) return ready;

            string work = ready + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    deadline.CancelAfter(TimeSpan.FromMinutes(3));
                    Uri url = DownloadUrl;
                    for (int redirect = 0; ; redirect++)
                    {
                        using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false))
                        {
                            int status = (int)response.StatusCode;
                            if (status >= 300 && status < 400)
                            {
                                var location = response.Headers.Location;
                                if (redirect >= 3 || location == null || !location.IsAbsoluteUri || !IsReleaseHost(location))
                                    throw new InvalidDataException("更新包跳转到了无法验证的下载地址。");
                                url = location;
                                continue;
                            }
                            response.EnsureSuccessStatusCode();
                            using (var output = new FileStream(work, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                                await ReadAsync(response.Content, output, Size, deadline.Token).ConfigureAwait(false);
                            break;
                        }
                    }
                }
                ValidateCandidate(work, Version, Size, Sha256);
                if (File.Exists(ready)) File.Replace(work, ready, null);
                else File.Move(work, ready);
                return ready;
            }
            finally { DeleteFile(work); }
        }

        private static async Task ReadAsync(HttpContent content, Stream output, long limit, CancellationToken cancellation)
        {
            if (content.Headers.ContentLength > limit) throw new InvalidDataException("更新响应超出预期大小。");
            using (var input = await content.ReadAsStreamAsync().ConfigureAwait(false))
            using (cancellation.Register(() => input.Dispose()))
            {
                long total = 0;
                var bytes = new byte[65536];
                for (int count; (count = await input.ReadAsync(bytes, 0, bytes.Length, cancellation).ConfigureAwait(false)) != 0; )
                {
                    total += count;
                    if (total > limit) throw new InvalidDataException("更新响应超出预期大小。");
                    await output.WriteAsync(bytes, 0, count, cancellation).ConfigureAwait(false);
                }
            }
        }

        internal static bool HasDigest(string path, long size, string digest)
        {
            if (!File.Exists(path)) return false;
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return file.Length == size && String.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""), digest, StringComparison.OrdinalIgnoreCase);
        }

        internal void Restart(string downloaded)
        {
            string target = Application.ExecutablePath;
            string stage = Path.Combine(Path.GetDirectoryName(target), StagePrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                string next = Path.Combine(stage, "next.exe");
                string helper = Path.Combine(stage, "apply.exe");
                File.Copy(downloaded, next);
                ValidateCandidate(next, Version, Size, Sha256);
                File.Copy(target, helper);
                using (var parent = Process.GetCurrentProcess())
                {
                    var args = "--apply-update " + parent.Id + " " + AppPaths.Quote(Path.GetFileName(target)) + " " + Version + " " + Size + " " + Sha256;
                    Start(helper, args);
                }
            }
            catch { CleanStage(stage); throw; }
        }

        internal static bool TryApply(string[] args)
        {
            if (args.Length == 0 || args[0] != "--apply-update") return false;
            try
            {
                string stage = Path.GetDirectoryName(Application.ExecutablePath);
                int parentId;
                long size;
                Version version;
                if (!IsStage(stage) || Path.GetFileName(Application.ExecutablePath) != "apply.exe" || args.Length != 6 ||
                    !Int32.TryParse(args[1], out parentId) || Path.GetFileName(args[2]) != args[2] ||
                    !args[2].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    !System.Version.TryParse(args[3], out version) || version <= new Version(AppPaths.Version) ||
                    !Int64.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out size) || size <= 0 || size > MaxAssetBytes ||
                    !Regex.IsMatch(args[5], "\\A[0-9a-f]{64}\\z")) throw new InvalidDataException("更新参数无效。");

                string target = Path.Combine(Path.GetDirectoryName(stage), args[2]);
                Process parent;
                try { parent = Process.GetProcessById(parentId); }
                catch (ArgumentException) { parent = null; }
                using (parent)
                {
                    if (parent != null && !parent.WaitForExit(25000)) throw new IOException("并聊尚未退出，暂时无法更新。");
                }

                string next = Path.Combine(stage, "next.exe");
                string backup = Path.Combine(stage, "previous.exe");
                ValidateCandidate(next, version, size, args[5]);
                using (var appLock = new AppLock())
                {
                    if (!appLock.Acquired) throw new IOException("并聊已重新打开，请从托盘重试更新。");
                    if (!HasVersion(target, new Version(AppPaths.Version))) throw new InvalidDataException("找不到先前运行的并聊程序。");
                    File.Replace(next, target, backup);
                }
                try { Start(target, "--finish-update " + Path.GetFileName(stage)); }
                catch
                {
                    File.Replace(backup, target, null);
                    throw;
                }
            }
            catch (Exception error) { AppPaths.ShowProblem("更新失败。" + error.Message); }
            return true;
        }

        private static bool HasVersion(string exe, Version version)
        {
            if (!File.Exists(exe)) return false;
            var info = FileVersionInfo.GetVersionInfo(exe);
            return info.ProductName == AppPaths.Product && info.ProductMajorPart == version.Major &&
                info.ProductMinorPart == version.Minor && info.ProductBuildPart == version.Build;
        }

        private static void ValidateCandidate(string exe, Version version, long size, string digest)
        {
            if (!HasDigest(exe, size, digest) || !HasVersion(exe, version))
                throw new InvalidDataException("更新包与发布的版本或校验值不匹配。");
        }

        private static void Start(string exe, string arguments)
        {
            using (var process = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false }))
                if (process == null) throw new IOException("无法重新打开并聊。");
        }

        internal static void Finish(string[] args)
        {
            if (args.Length != 2 || args[0] != "--finish-update" || Path.GetFileName(args[1]) != args[1]) return;
            string stage = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), args[1]);
            if (!IsStage(stage)) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    if (CleanStage(stage)) break;
                    Thread.Sleep(250);
                }
            });
        }

        private static bool IsStage(string stage)
        {
            return Directory.Exists(stage) && Regex.IsMatch(Path.GetFileName(stage), "\\A" + StagePrefix.Replace(".", "\\.") + "[0-9a-f]{32}\\z") &&
                (File.GetAttributes(stage) & FileAttributes.ReparsePoint) == 0;
        }

        private static bool CleanStage(string stage)
        {
            try
            {
                if (IsStage(stage))
                {
                    File.Delete(Path.Combine(stage, "apply.exe"));
                    File.Delete(Path.Combine(stage, "next.exe"));
                    File.Delete(Path.Combine(stage, "previous.exe"));
                    Directory.Delete(stage);
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static void DeleteFile(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
