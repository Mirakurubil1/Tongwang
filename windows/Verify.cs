using System;
using System.IO;
using System.Reflection;

internal static class InstallerTest
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Install(Assembly setup, MethodInfo method, string folder, Action integrate)
    {
        using (var stream = setup.GetManifestResourceStream("Tongwang.payload"))
            method.Invoke(null, new object[] { stream, folder, integrate });
    }

    [STAThread]
    private static void Main(string[] args)
    {
        var setup = Assembly.LoadFrom(args[0]);
        string fixture = args[1];
        string app = Path.Combine(fixture, "Tongwang");
        string data = Path.Combine(fixture, "user-data");
        var implementation = setup.GetType("Tongwang.Installation", true);
        var install = implementation.GetMethod("Install", BindingFlags.Static | BindingFlags.NonPublic);
        Action withoutShellUpdates = () => { };
        Install(setup, install, app, withoutShellUpdates);

        string launcher = Path.Combine(app, "Tongwang.exe");
        Check(File.Exists(launcher), "Launcher missing");
        Check(File.Exists(Path.Combine(app, "Uninstall.exe")), "Uninstaller missing");
        Check(File.Exists(Path.Combine(app, "runtime", "LICENSE.txt")), "Runtime license missing");
        Directory.CreateDirectory(data);
        string marker = Path.Combine(app, "old-installation-sentinel.txt");
        string history = Path.Combine(data, "history-sentinel.txt");
        File.WriteAllText(marker, "old installation");
        File.WriteAllText(history, "chat history");
        try
        {
            Install(setup, install, app, () => { throw new InvalidOperationException("synthetic integration error"); });
            throw new Exception("Expected shell integration to fail");
        }
        catch (TargetInvocationException error)
        {
            Check(error.InnerException.Message == "synthetic integration error", error.ToString());
        }
        Check(File.Exists(marker), "The failed upgrade did not restore the old install");
        Install(setup, install, app, withoutShellUpdates);
        Check(!File.Exists(marker), "A replacement install kept the old program files");
        Check(File.ReadAllText(history) == "chat history", "Reinstall changed user data");
        Check(Directory.GetDirectories(fixture, "Tongwang-*").Length == 0, "Unreleased staging folder");

        string shortcut = Path.Combine(fixture, "test.lnk");
        var linkMethod = implementation.GetMethod("CreateLink", BindingFlags.Static | BindingFlags.NonPublic);
        linkMethod.Invoke(null, new object[] { shortcut, launcher });
        Check(File.Exists(shortcut), "Shortcut missing");
        Console.WriteLine("PASS: Actual installer payload, Windows shortcut creation, reinstall, rollback, and data retention.");
    }
}
