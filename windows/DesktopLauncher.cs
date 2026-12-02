using System;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("并聊桌面聊天")]
[assembly: System.Reflection.AssemblyProduct("并聊")]
[assembly: System.Reflection.AssemblyVersion("2.0.1.0")]

namespace Bingliao
{
    internal static class Launcher
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var appLock = new AppLock())
            {
                if (!appLock.Acquired)
                {
                    AppPaths.ShowProblem("并聊已运行，或正在安装。请查看桌面浮窗或系统托盘图标。");
                    return;
                }
                Application.Run(new DesktopWindow());
            }
        }
    }
}
