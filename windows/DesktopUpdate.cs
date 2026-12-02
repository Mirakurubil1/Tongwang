#if PORTABLE
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Bingliao
{
    internal sealed partial class DesktopWindow
    {
        private readonly ToolStripMenuItem updateMenu = new ToolStripMenuItem("检查更新");
        private readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = 8000 };
        private readonly CancellationTokenSource updateStop = new CancellationTokenSource();
        private PortableUpdate readyUpdate;
        private string readyExecutable;
        private bool checkingUpdate;

        private void UseUpdates()
        {
            trayMenu.Items.Add(updateMenu);
            updateMenu.Click += async delegate
            {
                if (readyUpdate == null) await CheckUpdateAsync(true);
                else RestartForUpdate();
            };
            updateTimer.Tick += async delegate
            {
                updateTimer.Interval = (int)TimeSpan.FromHours(6).TotalMilliseconds;
                await CheckUpdateAsync(false);
            };
            Shown += delegate { updateTimer.Start(); };
        }

        private async Task CheckUpdateAsync(bool manual)
        {
            if (checkingUpdate || readyUpdate != null) return;
            checkingUpdate = true;
            updateMenu.Enabled = false;
            updateMenu.Text = "正在检查更新…";
            var cancellation = updateStop.Token;
            try
            {
                using (var client = PortableUpdate.CreateClient())
                {
                    var update = await PortableUpdate.CheckAsync(client, cancellation);
                    if (cancellation.IsCancellationRequested) return;
                    if (update == null)
                    {
                        if (manual) AppPaths.ShowProblem("当前版本为 " + AppPaths.Version + "，暂无可用更新。");
                        return;
                    }
                    updateMenu.Text = "正在下载 v" + update.Version + "…";
                    readyExecutable = await Task.Run(() => update.DownloadAsync(client, Path.Combine(AppPaths.UserRoot, "updates"), cancellation));
                    if (cancellation.IsCancellationRequested) return;
                    readyUpdate = update;
                    tray.ShowBalloonTip(5000, "并聊 · 更新已下载", "请从托盘菜单选择「重启更新」。", ToolTipIcon.Info);
                }
                if (manual) RestartForUpdate();
            }
            catch (Exception error)
            {
                if (manual && !cancellation.IsCancellationRequested) AppPaths.ShowProblem("暂时无法更新。" + error.Message);
            }
            finally
            {
                checkingUpdate = false;
                if (!cancellation.IsCancellationRequested)
                {
                    updateMenu.Text = readyUpdate == null ? "检查更新" : "重启更新到 v" + readyUpdate.Version;
                    updateMenu.Enabled = true;
                }
            }
        }

        private void RestartForUpdate()
        {
            if (busy || connecting || modalDepth != 0)
            {
                AppPaths.ShowProblem("请先完成当前操作，再从托盘菜单重启更新。");
                return;
            }
            string message = "并聊 v" + readyUpdate.Version + " 已下载。现在重启并更新吗？";
            if (draft.TextLength != 0) message += "\n输入框内未发送的文字将在重启时清空。";
            if (OpenDialog(() => MessageBox.Show(this, message, AppPaths.Product, MessageBoxButtons.YesNo,
                MessageBoxIcon.Information, MessageBoxDefaultButton.Button2)) != DialogResult.Yes) return;
            try
            {
                readyUpdate.Restart(readyExecutable);
                Close();
            }
            catch (Exception error) { AppPaths.ShowProblem("无法重启更新。" + error.Message); }
        }

        private void StopUpdates()
        {
            updateTimer.Dispose();
            updateStop.Cancel();
            updateStop.Dispose();
        }
    }
}
#endif
