using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Bingliao
{
    internal static class CommandLine
    {
        // Preserve a Windows argument through CreateProcess, including trailing backslashes.
        internal static string Arg(string value)
        {
            var text = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') text.Append('\\', slashes * 2 + 1);
                else text.Append('\\', slashes);
                slashes = 0;
                text.Append(c);
            }
            return text.Append('\\', slashes * 2).Append('"').ToString();
        }

        private static int Main(string[] args)
        {
            try
            {
                string bin = AppDomain.CurrentDomain.BaseDirectory;
                string pointer = Path.Combine(bin, "runtime.path");
                string root = File.Exists(pointer) ? File.ReadAllText(pointer) : Path.GetFullPath(Path.Combine(bin, ".."));
                var text = new StringBuilder("-X utf8 -B ").Append(Arg(Path.Combine(root, "cli.py")));
                foreach (string argument in args) text.Append(' ').Append(Arg(argument));
                var info = new ProcessStartInfo(Path.Combine(root, "runtime", "python.exe"), text.ToString()) { UseShellExecute = false };
                string desktop = Path.Combine(bin, "desktop.path");
                if (File.Exists(desktop)) info.EnvironmentVariables["TONGWANG_DESKTOP"] = File.ReadAllText(desktop);
                else if (File.Exists(Path.Combine(root, "Tongwang.exe"))) info.EnvironmentVariables["TONGWANG_DESKTOP"] = Path.Combine(root, "Tongwang.exe");
                using (var child = Process.Start(info))
                {
                    child.WaitForExit();
                    return child.ExitCode;
                }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }
    }
}
