using System;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("同网桌面聊天")]
[assembly: System.Reflection.AssemblyProduct("同网")]
[assembly: System.Reflection.AssemblyVersion("1.1.1.0")]

namespace Tongwang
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
                    AppPaths.ShowProblem("同网已运行，或正在安装。请查看桌面浮窗或系统托盘图标。");
                    return;
                }
                Application.Run(new DesktopWindow());
            }
        }
    }
}
