using System;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("并聊桌面聊天")]
[assembly: System.Reflection.AssemblyProduct("并聊")]
[assembly: System.Reflection.AssemblyVersion("2.0.3.0")]

namespace Bingliao
{
    internal static class Launcher
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
#if PORTABLE
            if (PortableUpdate.TryApply(args)) return;
#endif
            using (var appLock = new AppLock())
            {
                if (!appLock.Acquired)
                {
                    AppPaths.ShowProblem("并聊已运行，或正在安装。请查看桌面浮窗或系统托盘图标。");
                    return;
                }
                using (var window = new DesktopWindow())
                {
#if PORTABLE
                    window.Shown += delegate { PortableUpdate.Finish(args); };
#endif
                    Application.Run(window);
                }
            }
        }
    }
}
