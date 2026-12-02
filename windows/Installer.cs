using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("并聊安装程序")]
[assembly: AssemblyProduct("并聊")]
[assembly: AssemblyVersion("2.0.2.0")]

namespace Bingliao
{
    internal static class Installation
    {
        internal static void RequireOwnedFolder(string folder)
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                !File.Exists(Path.Combine(folder, AppPaths.Marker)))
                throw new IOException("发现同名目录，请先将它移出安装路径。");
        }

        internal static void RemoveSiblingTree(string parent, string folder)
        {
            string intended = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar);
            string candidate = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
            if (!String.Equals(Path.GetDirectoryName(candidate), intended, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(candidate).StartsWith("Tongwang-", StringComparison.Ordinal))
                throw new IOException("无法确认清理目录。");
            if (Directory.Exists(candidate)) Directory.Delete(candidate, true);
        }

        internal static void CleanTemporaryFolder(string parent, string folder)
        {
            try { RemoveSiblingTree(parent, folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

#if !UNINSTALLER
        internal static void Extract(Stream payload, string destination)
        {
            if (payload == null) throw new IOException("安装包缺少程序文件。");
            string root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (var archive = new ZipArchive(payload, ZipArchiveMode.Read, true))
            {
                foreach (var entry in archive.Entries)
                {
                    var file = Path.GetFullPath(Path.Combine(root, entry.FullName));
                    if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || entry.Name.Length == 0)
                        throw new IOException("安装包中的文件路径无效。");
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using (var content = entry.Open())
                    using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        content.CopyTo(output);
                }
            }
            RequireOwnedFolder(destination);
            if (!File.Exists(Path.Combine(destination, "Tongwang.exe")) ||
                !File.Exists(Path.Combine(destination, "runtime", "python.exe")))
                throw new IOException("安装包中的程序文件不完整。");
        }

        internal static void Install(Stream payload, string destination, Action integrate)
        {
            var parent = Path.GetDirectoryName(destination);
            var key = Guid.NewGuid().ToString("N");
            var fresh = Path.Combine(parent, "Tongwang-stage-" + key);
            var backup = Path.Combine(parent, "Tongwang-previous-" + key);
            Directory.CreateDirectory(fresh);
            try
            {
                Extract(payload, fresh);
                if (Directory.Exists(destination))
                {
                    RequireOwnedFolder(destination);
                    Directory.Move(destination, backup);
                }
                try
                {
                    Directory.Move(fresh, destination);
                    try { integrate(); }
                    catch
                    {
                        Directory.Move(destination, fresh);
                        throw;
                    }
                }
                catch
                {
                    if (Directory.Exists(backup)) Directory.Move(backup, destination);
                    throw;
                }
                CleanTemporaryFolder(parent, backup);
            }
            finally { CleanTemporaryFolder(parent, fresh); }
        }

        internal static void AddShellEntries()
        {
            var target = Path.Combine(AppPaths.Install, "Tongwang.exe");
            CreateLink(AppPaths.StartLink, target);
            CreateLink(AppPaths.DesktopLink, target);
            using (var key = Registry.CurrentUser.CreateSubKey(AppPaths.RegistryPath))
            {
                key.SetValue("DisplayName", AppPaths.Product);
                key.SetValue("DisplayVersion", AppPaths.Version);
                key.SetValue("DisplayIcon", target + ",0");
                key.SetValue("InstallLocation", AppPaths.Install);
                key.SetValue("UninstallString", AppPaths.Quote(Path.Combine(AppPaths.Install, "Uninstall.exe")));
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            CliRegistration.Publish(AppPaths.Install, target);
        }

        private static void CreateLink(string path, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            object shortcut = null;
            try
            {
                shortcut = ((dynamic)shell).CreateShortcut(path);
                dynamic link = shortcut;
                link.TargetPath = target;
                link.WorkingDirectory = Path.GetDirectoryName(target);
                link.Description = "并聊 · 局域网聊天";
                link.IconLocation = target + ",0";
                link.Save();
            }
            finally
            {
                if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
                Marshal.FinalReleaseComObject(shell);
            }
        }
#endif
    }

#if UNINSTALLER
    internal static class Uninstaller
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            try
            {
                int parentId;
                if (args.Length == 2 && args[0] == "--finish" && Int32.TryParse(args[1], out parentId))
                {
                    try
                    {
                        using (var parent = Process.GetProcessById(parentId))
                            if (!parent.WaitForExit(6000)) throw new IOException("请先关闭卸载程序，再试一次。");
                    }
                    catch (ArgumentException) { }
                    Remove();
                    return;
                }

                if (MessageBox.Show("卸载并聊？聊天记录和附件会保留。", AppPaths.Product,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                Installation.RequireOwnedFolder(AppPaths.Install);
                var temporary = Path.Combine(Path.GetTempPath(), "Tongwang-uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(Application.ExecutablePath, temporary);
                using (var process = Process.GetCurrentProcess())
                    Process.Start(new ProcessStartInfo(temporary, "--finish " + process.Id) { UseShellExecute = false });
            }
            catch (Exception error) { AppPaths.ShowProblem("卸载未完成。" + error.Message); }
        }

        private static void Remove()
        {
            using (var appLock = new AppLock())
            {
                if (!appLock.Acquired) throw new IOException("请先关闭并聊服务窗口，再卸载。");
                Installation.RequireOwnedFolder(AppPaths.Install);
                var removed = Path.Combine(AppPaths.Programs, "Tongwang-removed-" + Guid.NewGuid().ToString("N"));
                Directory.Move(AppPaths.Install, removed);
                try
                {
                    File.Delete(AppPaths.StartLink);
                    File.Delete(AppPaths.DesktopLink);
                    Registry.CurrentUser.DeleteSubKeyTree(AppPaths.RegistryPath, false);
                    CliRegistration.Remove(AppPaths.Install);
                }
                catch
                {
                    Directory.Move(removed, AppPaths.Install);
                    throw;
                }
                Installation.CleanTemporaryFolder(AppPaths.Programs, removed);
                MessageBox.Show("并聊已卸载。聊天记录和附件已保留。", AppPaths.Product);
            }
        }
    }
#else
    internal static class Setup
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool launch;
            using (var appLock = new AppLock())
            {
                if (!appLock.Acquired)
                {
                    AppPaths.ShowProblem("请先从托盘菜单退出并聊，再安装。");
                    return;
                }
                using (var window = new SetupWindow())
                    launch = window.ShowDialog() == DialogResult.OK && window.LaunchAfterInstall;
            }
            if (launch)
            {
                try { Process.Start(new ProcessStartInfo(Path.Combine(AppPaths.Install, "Tongwang.exe")) { UseShellExecute = true }); }
                catch (Exception error) { AppPaths.ShowProblem("并聊已安装，请从桌面或开始菜单打开。" + error.Message); }
            }
        }
    }

    internal sealed class SetupWindow : Form
    {
        private readonly Button action = new Button { Text = "安装" };
        private readonly Label detail = new Label();
        private readonly CheckBox launch = new CheckBox { Checked = true, Text = "安装后打开并聊" };
        private bool installing;
        private bool installed;

        internal bool LaunchAfterInstall { get { return launch.Checked; } }

        internal SetupWindow()
        {
            Text = "安装并聊 " + AppPaths.Version;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Microsoft YaHei UI", 9);
            ClientSize = new Size(454, 205);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            var heading = new Label { Text = "安装并聊", Font = new Font(Font.FontFamily, 15, FontStyle.Bold) };
            heading.SetBounds(22, 16, 413, 33);
            detail.Text = "安装到当前 Windows 账户，并添加桌面和开始菜单快捷方式。";
            detail.SetBounds(24, 62, 405, 51);
            launch.SetBounds(24, 145, 180, 35);
            action.SetBounds(334, 145, 95, 34);
            Controls.AddRange(new Control[] { heading, detail, launch, action });
            AcceptButton = action;
            action.Click += RunInstall;
            FormClosing += delegate(object sender, FormClosingEventArgs args) { args.Cancel = installing; };
        }

        private async void RunInstall(object sender, EventArgs args)
        {
            if (installed)
            {
                DialogResult = DialogResult.OK;
                return;
            }
            installing = true;
            action.Enabled = false;
            detail.Text = "正在安装并聊…";
            try
            {
                await Task.Run(() =>
                {
                    using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("Bingliao.payload"))
                        Installation.Install(payload, AppPaths.Install, Installation.AddShellEntries);
                });
                installed = true;
                detail.Text = "安装完成。可从桌面或开始菜单打开并聊。";
                action.Text = "完成";
            }
            catch (Exception error)
            {
                detail.Text = "安装未完成。可重试或关闭此窗口。";
                AppPaths.ShowProblem(error.Message);
            }
            finally
            {
                installing = false;
                action.Enabled = true;
            }
        }
    }
#endif
}
