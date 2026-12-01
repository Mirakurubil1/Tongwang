using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Tongwang
{
    internal static class CliRegistration
    {
        private static string Bin { get { return Path.Combine(AppPaths.UserRoot, "bin"); } }

        internal static void Publish(string root, string desktop)
        {
            Directory.CreateDirectory(Bin);
            string source = Path.Combine(root, "bin", "tongwang.exe");
            string dest = Path.Combine(Bin, "tongwang.exe");
            if (!File.Exists(dest) || !File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(dest)))
            {
                string temp = dest + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.Copy(source, temp);
                    if (File.Exists(dest)) File.Replace(temp, dest, null);
                    else File.Move(temp, dest);
                }
                finally { File.Delete(temp); }
            }
            WritePath(Path.Combine(Bin, "runtime.path"), root);
            WritePath(Path.Combine(Bin, "desktop.path"), desktop);
            UpdatePath(true);
        }

        internal static void Remove(string root)
        {
            string pointer = Path.Combine(Bin, "runtime.path");
            if (!File.Exists(pointer)) return;
            string owner = Path.GetFullPath(File.ReadAllText(pointer)).TrimEnd(Path.DirectorySeparatorChar);
            if (!String.Equals(owner, Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return;
            UpdatePath(false);
            foreach (var name in new[] { "tongwang.exe", "runtime.path", "desktop.path" }) File.Delete(Path.Combine(Bin, name));
            if (!Directory.EnumerateFileSystemEntries(Bin).Any()) Directory.Delete(Bin);
        }

        private static void UpdatePath(bool add)
        {
            if (!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("TONGWANG_DATA_DIR"))) return;
            var path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
            var entries = path.Split(';').Where(p => p.Length > 0).ToList();
            bool contains = entries.Contains(Bin, StringComparer.OrdinalIgnoreCase);
            if (contains == add) return;
            if (add) entries.Add(Bin);
            else entries.RemoveAll(p => String.Equals(p, Bin, StringComparison.OrdinalIgnoreCase));
            Environment.SetEnvironmentVariable("Path", String.Join(";", entries), EnvironmentVariableTarget.User);
        }

        private static void WritePath(string path, string value)
        {
            if (File.Exists(path) && File.ReadAllText(path) == value) return;
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, value, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
    }
}
