using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Bingliao
{
    internal static class AppPaths
    {
        internal const string Product = "并聊";
        internal const string Version = "2.0.2";
        internal const string Marker = ".tongwang-install";
        internal const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Tongwang";
        internal static string Local { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
        internal static string Programs { get { return Path.Combine(Local, "Programs"); } }
        internal static string Install { get { return Path.Combine(Programs, "Tongwang"); } }
        internal static string Data { get { return Environment.GetEnvironmentVariable("TONGWANG_DATA_DIR") ?? Path.Combine(Local, "Tongwang", "data"); } }
        internal static string UserRoot { get { return String.IsNullOrEmpty(Environment.GetEnvironmentVariable("TONGWANG_DATA_DIR")) ? Path.Combine(Local, "Tongwang") : Path.Combine(Data, "client"); } }
        internal static string DesktopLink { get { return Link(Environment.SpecialFolder.DesktopDirectory); } }
        internal static string StartLink { get { return Link(Environment.SpecialFolder.Programs); } }

        private static string Link(Environment.SpecialFolder folder)
        {
            string root = Environment.GetFolderPath(folder);
            if (String.IsNullOrWhiteSpace(root)) throw new IOException("找不到快捷方式目录。");
            return Path.Combine(root, Product + ".lnk");
        }

        internal static string Quote(string path)
        {
            return "\"" + path + "\"";
        }

        internal static void ShowProblem(string message)
        {
            MessageBox.Show(message, Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal sealed class AppLock : IDisposable
    {
        private readonly Mutex mutex = new Mutex(false, @"Local\Tongwang-4e552855-C2A7-433A-8081");
        internal readonly bool Acquired;

        internal AppLock()
        {
            try { Acquired = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { Acquired = true; }
        }

        public void Dispose()
        {
            if (Acquired) mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
