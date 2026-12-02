using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

internal static class VerifyPortable
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static string Cli(string root, string data, string args)
    {
        var info = new ProcessStartInfo(Path.Combine(root, "bin", "bingliao.exe"), args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.EnvironmentVariables["TONGWANG_DATA_DIR"] = data;
        using (var child = Process.Start(info))
        {
            string result = child.StandardOutput.ReadToEnd();
            Check(child.WaitForExit(8000) && child.ExitCode == 0, result + child.StandardError.ReadToEnd());
            return result;
        }
    }

    private static void FirstRun(Type type, string root, string fixture)
    {
        string data = Path.Combine(fixture, "mesh-desktop");
        string peerData = Path.Combine(fixture, "mesh-contact");
        Environment.SetEnvironmentVariable("TONGWANG_DATA_DIR", data);
        Environment.SetEnvironmentVariable("TONGWANG_INTERFACE", "127.0.0.1");
        using (var probe = new UdpClient(0))
            Environment.SetEnvironmentVariable("TONGWANG_DISCOVERY_PORT", ((System.Net.IPEndPoint)probe.Client.LocalEndPoint).Port.ToString());
        var parser = new System.Web.Script.Serialization.JavaScriptSerializer();
        var peerSelf = parser.Deserialize<System.Collections.Generic.Dictionary<string,object>>(Cli(root, peerData, "profile set-name Peer --json"));
        var pi = new ProcessStartInfo(Path.Combine(root, "runtime", "python.exe"), "-X utf8 -B \"" + Path.Combine(root, "node.py") + "\" --managed")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        pi.EnvironmentVariables["TONGWANG_DATA_DIR"] = peerData;
        using (var peer = Process.Start(pi))
        using (var window = (Form)Activator.CreateInstance(type, true))
        using (var timer = new Timer { Interval = 150 })
        {
            Check(peer.StandardOutput.ReadLineAsync().Wait(15000), "Packaged peer failed to start");
            int step = 0;
            string roomRef = null;
            Exception failure = null;
            var watch = Stopwatch.StartNew();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            timer.Tick += delegate
            {
                try
                {
                    if (watch.Elapsed.TotalSeconds > 40) throw new Exception("Desktop flow timeout at step " + step);
                    var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.GetType().Name == "NicknameDialog");
                    if (step == 0 && dialog != null)
                    {
                        dialog.Opacity = 0;
                        var save = (Button)dialog.AcceptButton;
                        Check(!save.Enabled, "Empty nickname was accepted");
                        dialog.Controls.OfType<TextBox>().Single().Text = "桌面验收";
                        step++;
                        save.PerformClick();
                    }
                    if (step == 1 && (bool)type.GetField("healthy",flags).GetValue(window))
                    {
                        string peers = Cli(root, data, "people list --json");
                        if (!peers.Contains((string)peerSelf["id"])) return;
                        var created = parser.Deserialize<System.Collections.Generic.Dictionary<string,object>>(
                            Cli(root, data, "rooms direct " + peerSelf["id"] + " --topic 验收 --json"));
                        roomRef = (string)created["ref"];
                        step++;
                    }
                    if (step == 2)
                    {
                        var rooms = (Array)type.GetProperty("Rooms",flags).GetValue(window,null);
                        if (rooms.Length == 0) return;
                        var room = rooms.GetValue(0);
                        Check((string)room.GetType().GetProperty("ai_ref").GetValue(room,null) == roomRef, "GUI and CLI room refs differ");
                        type.GetMethod("SelectRoom",flags).Invoke(window,new object[]{room.GetType().GetProperty("id").GetValue(room,null), true});
                        step++;
                    }
                    if (step == 3 && (bool)type.GetField("roomLoaded",flags).GetValue(window))
                    {
                        var compact = window.Bounds;
                        Check(compact.Width == compact.Height && compact.Width <= 80, "Windows resized the visible circular float to " + compact.Size);
                        type.GetMethod("Expand",flags).Invoke(window,new object[]{false});
                        var start = (Button)type.GetField("startButton",flags).GetValue(window);
                        Check(type.GetField("findButton",flags) == null, "The duplicate Find button is still present");
                        Check(start.Visible && start.Parent.ClientRectangle.Contains(start.Bounds), "Start conversation is clipped in the sidebar");
                        var reference = (TextBox)type.GetField("aiReference",flags).GetValue(window);
                        var toggle = (Button)type.GetField("aiToggle",flags).GetValue(window);
                        Check(!reference.Visible, "AI details opened automatically in the float");
                        toggle.PerformClick();
                        Check(reference.Visible && reference.Text == roomRef, "AI details did not reveal the selected room reference");
                        Check(((Button)type.GetField("copyRoom",flags).GetValue(window)).Enabled, "Copy reference unavailable in chat");
                        Check(((Button)type.GetField("skillButton",flags).GetValue(window)).Enabled, "Skill download unavailable");
                        Check(Cli(root,data,"whoami --json").Contains("桌面验收"), "GUI did not share identity with packaged CLI");
                        string exported = Path.Combine(fixture, "downloaded Skill.zip");
                        Cli(root,data,"skill export --out \"" + exported + "\" --json");
                        Check(File.ReadAllBytes(exported).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"bingliao-skill.zip"))), "Skill packages differ");
                        type.GetMethod("Collapse",flags).Invoke(window, null);
                        Check(window.Bounds == compact, "The visible float lost its circular size or position after closing chat");
                        step++;
                        timer.Stop();
                        window.Close();
                    }
                }
                catch (Exception e)
                {
                    failure = e;
                    timer.Stop();
                    foreach (var modal in Application.OpenForms.Cast<Form>().Where(f => f != window).ToArray()) modal.Close();
                    window.Close();
                }
            };
            try { timer.Start(); Application.Run(window); }
            finally
            {
                peer.StandardInput.Close();
                if (!peer.WaitForExit(8000)) peer.Kill();
            }
            if (failure != null) throw failure;
            Check(step == 4, "Desktop flow ended early");
        }
        Console.WriteLine("PASS: packaged desktop requires a nickname, discovers its peer, shares the room and identity with CLI, exports the same Skill.");
    }

    [STAThread]
    private static void Main(string[] args)
    {
        string fixture = args[1];
        string emptyFolder = Path.Combine(fixture, "single-file");
        Directory.CreateDirectory(emptyFolder);
        string singleFile = Path.Combine(emptyFolder, "Bingliao.exe");
        File.Copy(args[0], singleFile);
        var portable = Assembly.LoadFrom(singleFile);
        Check(portable.EntryPoint.DeclaringType.FullName == "Bingliao.Launcher", "The EXE should open the client and not Setup");
        var product = (AssemblyProductAttribute)Attribute.GetCustomAttribute(portable, typeof(AssemblyProductAttribute));
        Check(product.Product == "并聊", "The portable EXE has the wrong product name");

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var windowType = portable.GetType("Bingliao.DesktopWindow", true);
        using (var window = (Form)Activator.CreateInstance(windowType, true))
        {
            window.CreateControl();
            Check(window.TopMost && window.Width == window.Height && window.Width <= 80, "The standalone EXE did not load the compact circular float");
            window.Close();
        }

        string cache = Path.Combine(fixture, "isolated cache");
        var extract = portable.GetType("Bingliao.PortablePayload", true).GetMethod("Extract", BindingFlags.Static | BindingFlags.NonPublic);
        Func<string> prepare = delegate
        {
            using (var resource = portable.GetManifestResourceStream("Bingliao.portable"))
                return (string)extract.Invoke(null, new object[] { resource, cache });
        };
        string installed = prepare();
        string python = Path.Combine(installed, "runtime", "python.exe");
        Check(File.Exists(python), "Embedded runtime was not unpacked");
        var lastWrite = File.GetLastWriteTimeUtc(python);
        Check(prepare() == installed && File.GetLastWriteTimeUtc(python) == lastWrite, "An existing cache should be reused");
        File.Delete(python);
        Check(prepare() == installed && File.Exists(python), "A missing component should be restored");
        Check(Directory.GetDirectories(cache).Length == 1, "Abandoned extraction directories");
        Check(Directory.GetFiles(emptyFolder).Length == 1, "The client should leave its own folder untouched");
        Console.WriteLine("PASS: actual single EXE loads the desktop client and reuses or repairs the cached runtime.");

        var cliRegistration = portable.GetType("Bingliao.CliRegistration", true);
        const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
        string savedData = Environment.GetEnvironmentVariable("TONGWANG_DATA_DIR");
        string cliData = Path.Combine(fixture, "cli-registration");
        Environment.SetEnvironmentVariable("TONGWANG_DATA_DIR", cliData);
        try
        {
            cliRegistration.GetMethod("Publish", methods).Invoke(null, new object[] { installed, singleFile });
            string bin = Path.Combine(cliData, "client", "bin");
            Check(File.ReadAllBytes(Path.Combine(bin, "bingliao.exe")).SequenceEqual(File.ReadAllBytes(Path.Combine(bin, "tongwang.exe"))),
                "The legacy CLI command should continue to use the current launcher");
            cliRegistration.GetMethod("Remove", methods).Invoke(null, new object[] { installed });
            Check(!Directory.Exists(bin), "CLI cleanup left a published alias behind");
        }
        finally { Environment.SetEnvironmentVariable("TONGWANG_DATA_DIR", savedData); }
        Console.WriteLine("PASS: the Bingliao command and legacy Tongwang alias are published together.");

        string data = Path.Combine(fixture, "chat data");
        string server = Path.Combine(installed, "server.py");
        using (var worker = Process.Start(new ProcessStartInfo(python, "-X utf8 -B \"" + server + "\" --managed --host 127.0.0.1 --port 0 --data-dir \"" + data + "\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        }))
        {
            worker.StandardInput.Close();
            if (!worker.WaitForExit(10000))
            {
                worker.Kill();
                throw new Exception("The bundled host failed to return");
            }
            string stdout = worker.StandardOutput.ReadToEnd();
            string stderr = worker.StandardError.ReadToEnd();
            Check(worker.ExitCode == 0 && stdout.Contains("http://127.0.0.1:") && File.Exists(Path.Combine(data, "chat.sqlite3")), stderr);
        }
        Console.WriteLine("PASS: the extracted host starts and stops with its embedded interpreter and SQLite.");
        FirstRun(windowType, installed, fixture);
    }
}
