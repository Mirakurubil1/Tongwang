using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Bingliao
{
    public sealed class LocalEndpoint
    {
        public int port { get; set; }
        public string name { get; set; }
        public string token { get; set; }
    }

    internal sealed class LocalNode : IDisposable
    {
        private Process process;
        private LocalEndpoint endpoint;
        internal string Root { get; private set; }
        internal string CliWarning { get; private set; }

        internal async Task<LocalEndpoint> StartAsync(string previousToken)
        {
            if (endpoint != null && process != null && !process.HasExited) return endpoint;
            Dispose();
            Root = await Task.Run(() =>
            {
#if PORTABLE
                var root = PortablePayload.Prepare();
#else
                var root = AppDomain.CurrentDomain.BaseDirectory;
#endif
                try { CliRegistration.Publish(root, Application.ExecutablePath); }
                catch (IOException error) { CliWarning = error.Message; }
                catch (UnauthorizedAccessException error) { CliWarning = error.Message; }
                catch (System.Security.SecurityException error) { CliWarning = error.Message; }
                return root;
            });
            var ready = new TaskCompletionSource<LocalEndpoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var errors = new StringBuilder();
            var child = new Process();
            child.StartInfo = new ProcessStartInfo(Path.Combine(Root, "runtime", "python.exe"),
                "-X utf8 -B " + AppPaths.Quote(Path.Combine(Root, "node.py")) + " --managed --data-dir " + AppPaths.Quote(AppPaths.Data))
            {
                WorkingDirectory = Root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            if (!String.IsNullOrEmpty(previousToken))
                child.StartInfo.EnvironmentVariables["TONGWANG_PREVIOUS_TOKEN"] = previousToken;
            child.OutputDataReceived += delegate(object sender, DataReceivedEventArgs evt)
            {
                if (evt.Data == null) { ready.TrySetResult(null); return; }
                try
                {
                    var value = new JavaScriptSerializer().Deserialize<LocalEndpoint>(evt.Data);
                    if (value != null && value.port > 0 && !String.IsNullOrEmpty(value.token)) ready.TrySetResult(value);
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            };
            child.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs evt)
            {
                if (!String.IsNullOrEmpty(evt.Data)) lock (errors) { if (errors.Length < 1500) errors.AppendLine(evt.Data); }
            };
            try
            {
                child.Start();
                process = child;
                child.BeginErrorReadLine();
                child.BeginOutputReadLine();
                var completed = await Task.WhenAny(ready.Task, Task.Delay(15000));
                if (completed == ready.Task && (endpoint = await ready.Task) != null) return endpoint;
                string error;
                lock (errors) error = errors.ToString();
                throw new IOException("局域网服务启动失败。" + error);
            }
            catch { Dispose(); throw; }
        }


        public void Dispose()
        {
            endpoint = null;
            var child = process;
            process = null;
            if (child == null) return;
            try
            {
                if (!child.HasExited)
                {
                    child.StandardInput.Close();
                    if (!child.WaitForExit(3500) && !child.HasExited) child.Kill();
                }
            }
            catch (InvalidOperationException) { }
            catch (IOException) { }
            finally { child.Dispose(); }
        }
    }
}
