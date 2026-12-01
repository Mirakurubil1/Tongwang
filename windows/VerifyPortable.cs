using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

internal static class VerifyPortable
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        string fixture = args[1];
        string emptyFolder = Path.Combine(fixture, "single-file");
        Directory.CreateDirectory(emptyFolder);
        string singleFile = Path.Combine(emptyFolder, "Tongwang.exe");
        File.Copy(args[0], singleFile);
        var portable = Assembly.LoadFrom(singleFile);
        Check(portable.EntryPoint.DeclaringType.FullName == "Tongwang.Launcher", "The EXE should open the client and not Setup");

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var windowType = portable.GetType("Tongwang.DesktopWindow", true);
        using (var window = (Form)Activator.CreateInstance(windowType, true))
        {
            window.CreateControl();
            Check(window.TopMost && window.Width == 132, "The client did not load its floating window from the standalone EXE");
            window.Close();
        }

        string cache = Path.Combine(fixture, "isolated cache");
        var extract = portable.GetType("Tongwang.PortablePayload", true).GetMethod("Extract", BindingFlags.Static | BindingFlags.NonPublic);
        Func<string> prepare = delegate
        {
            using (var resource = portable.GetManifestResourceStream("Tongwang.portable"))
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
    }
}
