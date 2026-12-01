using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

namespace Tongwang
{
    internal static class PortablePayload
    {
        internal static string Prepare()
        {
            string cache = Path.Combine(AppPaths.Local, "Tongwang", "runtime-cache");
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Tongwang.portable"))
                return Extract(stream, cache);
        }

        internal static string Extract(Stream embedded, string cache)
        {
            if (embedded == null) throw new IOException("程序缺少主机运行组件。");
            string version;
            using (var hash = SHA256.Create())
                version = BitConverter.ToString(hash.ComputeHash(embedded)).Replace("-", "").ToLowerInvariant();
            embedded.Position = 0;

            cache = Path.GetFullPath(cache);
            string destination = Path.Combine(cache, version);
            using (var archive = new ZipArchive(embedded, ZipArchiveMode.Read, true))
            {
                Directory.CreateDirectory(cache);
                RejectRedirect(cache);
                if (Complete(archive, destination)) return destination;
                string temporary = Path.Combine(cache, "stage-" + Guid.NewGuid().ToString("N"));
                string backup = Path.Combine(cache, "backup-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temporary);
                try
                {
                    foreach (var entry in archive.Entries)
                    {
                        string path = EntryPath(temporary, entry);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        using (var content = entry.Open())
                        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            content.CopyTo(output);
                    }
                    if (Complete(archive, destination)) return destination;
                    if (Directory.Exists(destination))
                    {
                        RejectRedirect(destination);
                        Directory.Move(destination, backup);
                    }
                    try { Directory.Move(temporary, destination); }
                    catch (IOException)
                    {
                        if (Complete(archive, destination)) return destination;
                        if (Directory.Exists(backup) && !Directory.Exists(destination)) Directory.Move(backup, destination);
                        throw;
                    }
                    return destination;
                }
                finally
                {
                    Clean(cache, temporary);
                    Clean(cache, backup);
                }
            }
        }

        private static bool Complete(ZipArchive archive, string destination)
        {
            if (!Directory.Exists(destination)) return false;
            RejectRedirect(destination);
            return archive.Entries.All(entry =>
            {
                var file = new FileInfo(EntryPath(destination, entry));
                return file.Exists && file.Length == entry.Length;
            });
        }

        private static string EntryPath(string root, ZipArchiveEntry entry)
        {
            var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(prefix, entry.FullName));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || entry.Name.Length == 0)
                throw new IOException("主机运行组件中的文件路径无效。");
            return path;
        }

        private static void RejectRedirect(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("主机运行组件的缓存目录被重定向，请恢复原目录后再试。");
        }

        private static void Clean(string parent, string folder)
        {
            var target = Path.GetFullPath(folder);
            if (!String.Equals(Path.GetDirectoryName(target), Path.GetFullPath(parent), StringComparison.OrdinalIgnoreCase) ||
                (!Path.GetFileName(target).StartsWith("stage-", StringComparison.Ordinal) &&
                 !Path.GetFileName(target).StartsWith("backup-", StringComparison.Ordinal))) return;
            try { if (Directory.Exists(target)) Directory.Delete(target, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
