using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Bingliao
{
    internal static class FloatingPlacement
    {
        internal static Rectangle Clamp(Rectangle frame, Rectangle work)
        {
            frame.Width = Math.Min(frame.Width, work.Width);
            frame.Height = Math.Min(frame.Height, work.Height);
            frame.X = Math.Max(work.Left, Math.Min(frame.X, work.Right - frame.Width));
            frame.Y = Math.Max(work.Top, Math.Min(frame.Y, work.Bottom - frame.Height));
            return frame;
        }

        internal static Rectangle Expand(Rectangle tab, Rectangle work, Size wanted)
        {
            int x = tab.Left + tab.Width / 2 >= work.Left + work.Width / 2 ? tab.Right - wanted.Width : tab.Left;
            int y = tab.Top + tab.Height / 2 >= work.Top + work.Height / 2 ? tab.Bottom - wanted.Height : tab.Top;
            return Clamp(new Rectangle(x, y, wanted.Width, wanted.Height), work);
        }
    }

    internal sealed partial class DesktopWindow : Form
    {
        private const string TabHint = "双击展开聊天，按住左键拖动";
        private readonly Panel frame = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Visible = false };
        private readonly Label connection = Theme.Label("未连接", true);
        private readonly Label roomTitle = Theme.Label("选择会话");
        private readonly Label roomCaption = Theme.Label("", true);
        private readonly Label placeholder = Theme.Label("正在加入局域网。", true);
        private readonly Label operationNote = Theme.Label("", true);
        private readonly Button startButton = Theme.Button("＋ 发起会话", true);
        private readonly ToolStripMenuItem deleteButton = new ToolStripMenuItem("删除本地会话");
        private readonly ToolStripMenuItem topicButton = new ToolStripMenuItem("打开或新建话题");
        private readonly ContextMenuStrip roomMenu = new ContextMenuStrip();
        private readonly Button roomMore = Theme.Button("···");
        private readonly ToolStripMenuItem connectButton = new ToolStripMenuItem("设置昵称");
        private readonly Button skillButton = Theme.Button("↓  下载 AI Skill", true);
        private readonly Button copyRoom = Theme.Button("复制会话标识");
        private readonly Button aiToggle = Theme.Button("AI 接入");
        private readonly TableLayoutPanel aiDetails = new TableLayoutPanel();
        private readonly Label aiRoom = Theme.Label("");
        private readonly Label aiIdentity = Theme.Label("");
        private readonly TextBox aiReference = new TextBox { ReadOnly = true, BorderStyle = BorderStyle.None };
        private bool aiExpanded;
        private readonly Button pinButton = Theme.Button("固定");
        private readonly Button maximizeButton = Theme.Button("最大化");
        private readonly Button older = Theme.Button("查看更早的消息");
        private readonly Button sendButton = Theme.Button("发送", true);
        private readonly Button attachButton = Theme.Button("文件");
        private readonly ListBox navigation = new ListBox { DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 56, IntegralHeight = false, BorderStyle = BorderStyle.None };
        private readonly SearchBox search = new SearchBox { BorderStyle = BorderStyle.None };
        private readonly Label navEmpty = Theme.Label("", true);
        private readonly Composer draft = new Composer { Multiline = true, AcceptsReturn = true, MaxLength = 4000, BorderStyle = BorderStyle.None };
        private readonly FlowLayoutPanel timeline = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Canvas };
        private readonly Panel thread = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Canvas };
        private readonly Timer hoverTimer = new Timer { Interval = 80 };
        private readonly Timer messageResizeTimer = new Timer();
        private readonly Timer pollTimer = new Timer { Interval = 1250 };
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly ToolTip tooltip = new ToolTip();
        private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        private readonly ToolStripMenuItem trayPin = new ToolStripMenuItem("固定聊天窗");
        private Rectangle resting;
        private Size expandedSize = new Size(824, 534);
        private bool reopenMaximized;
        private bool sizingWindow;
        private Point? dragStart;
        private Rectangle dragFrame;
        private Rectangle dragTab;
        private bool moved;
        private bool pinned;
        private bool expanded;
        private bool selecting;
        private bool resizingMessages;
        private int fittedMessageWidth;
        private int thumbnailRequests;
        private int modalDepth;
        private int hoverTicks;
        private DateTime keepOpenUntil;
        private long notificationRoom;
        private string tabUnread = "";
        private Icon unreadTrayIcon;
        private string navKey;
        private long roomToReveal;
        private readonly HashSet<string> expandedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Font captionFont;
        private readonly Font titleFont;

        internal DesktopWindow()
        {
            Text = AppPaths.Product;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Microsoft YaHei UI", 9f);
            captionFont = new Font(Font.FontFamily, 8f);
            titleFont = new Font(Font.FontFamily, 10f, FontStyle.Bold);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.White;
            ForeColor = Theme.Ink;
            FormBorderStyle = FormBorderStyle.None;
            MinimumSize = new Size(FloatingIcon.Size, FloatingIcon.Size);
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            var work = Screen.PrimaryScreen.WorkingArea;
            resting = FloatingPlacement.Clamp(new Rectangle(work.Right - FloatingIcon.Size - 3, work.Bottom - 231, FloatingIcon.Size, FloatingIcon.Size), work);
            Bounds = resting;
            AccessibleName = AppPaths.Product;
            EnableDrag(this);
            SetTabInteraction();
            MakeFrame();
            Controls.Add(frame);
            MakeTray();
            WireEvents();
            UpdateControls();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var style = base.CreateParams;
                if (!expanded) style.ExStyle |= FloatingIcon.LayeredStyle;
                else style.Style |= 0x00040000; // WS_THICKFRAME gives the expanded window native resize borders.
                return style;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!expanded) FloatingIcon.Present(Handle, tabUnread);
        }

        protected override void WndProc(ref Message message)
        {
            if (!expanded && message.Msg == 0x0084) // WM_NCHITTEST
            {
                long coords = message.LParam.ToInt64();
                var screen = new Point(unchecked((short)coords), unchecked((short)(coords >> 16)));
                if (!FloatingIcon.Contains(PointToClient(screen)))
                {
                    message.Result = new IntPtr(-1); // HTTRANSPARENT
                    return;
                }
            }
            base.WndProc(ref message);
        }

        private void SetTabInteraction()
        {
            Cursor = expanded ? Cursors.Default : Cursors.Hand;
            AccessibleDescription = expanded ? null : TabHint;
            ContextMenuStrip = expanded ? null : trayMenu;
            tooltip.SetToolTip(this, AccessibleDescription);
        }

        private void SetTabUnread(int count)
        {
            string text = count > 0 ? CountText(count) : "";
            string description = count > 0 ? AppPaths.Product + " · " + count + " 条未读" : AppPaths.Product;
            if (description != tray.Text) AccessibleName = tray.Text = description;
            if (text == tabUnread) return;
            var nextIcon = text.Length > 0 ? FloatingIcon.CreateTrayIcon(text) : null;
            tray.Icon = nextIcon ?? Icon;
            if (unreadTrayIcon != null) unreadTrayIcon.Dispose();
            unreadTrayIcon = nextIcon;
            tabUnread = text;
            if (!expanded && IsHandleCreated) FloatingIcon.Present(Handle, text);
        }

        private Control BrandMark()
        {
            var mark = new Panel();
            mark.Paint += delegate(object sender, PaintEventArgs e) {
                int size = Math.Min(32, Math.Min(mark.Width, mark.Height));
                FloatingIcon.DrawBrand(e.Graphics, new Rectangle((mark.Width - size) / 2, (mark.Height - size) / 2, size, size));
            };
            return mark;
        }

        private void MakeFrame()
        {
            var mark = BrandMark();
            var brand = Theme.Label("并聊");
            brand.Font = new Font(Font.FontFamily, 14f, FontStyle.Bold);
            var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 54, ColumnCount = 6, RowCount = 1, BackColor = Color.White, Padding = new Padding(12, 0, 10, 0) };
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var width in new[] { 76, 64, 60 }) header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            header.Controls.Add(mark, 0, 0);
            header.Controls.Add(brand, 1, 0);
            header.Controls.Add(connection, 2, 0);
            connection.Padding = new Padding(16, 0, 0, 0);
            connection.Paint += delegate(object sender, PaintEventArgs e) {
                bool online = healthy && (!onMesh || (snapshot != null && snapshot.network_ready));
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(online ? Color.FromArgb(59, 137, 93) : Theme.Muted))
                    e.Graphics.FillEllipse(brush, 2, (connection.Height - 7) / 2, 7, 7);
            };
            header.Controls.Add(pinButton, 3, 0);
            var fold = Theme.Button("收起");
            header.Controls.Add(maximizeButton, 4, 0);
            header.Controls.Add(fold, 5, 0);
            foreach (Control item in header.Controls) item.Dock = DockStyle.Fill;
            foreach (var item in new[] { pinButton, maximizeButton, fold }) item.Margin = new Padding(3, 11, 3, 11);
            foreach (Control handle in new Control[] { header, mark, brand, connection })
            {
                EnableDrag(handle);
                handle.DoubleClick += delegate { ToggleMaximize(); };
            }
            maximizeButton.Click += delegate { ToggleMaximize(); };
            fold.Click += delegate { SetPinned(false); Collapse(); };

            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, 1, 0, 0), BackColor = Theme.Line };
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 214));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.Controls.Add(MakeSidebar(), 0, 0);
            body.Controls.Add(MakeConversation(), 1, 0);
            body.SizeChanged += delegate {
                body.ColumnStyles[0].Width = body.Width < 740 ? 166 : 214;
            };
            frame.Controls.Add(body);
            frame.Controls.Add(header);
        }

        private Control MakeSidebar()
        {
            var sidebar = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 1, Margin = new Padding(0, 0, 1, 0), Padding = new Padding(10, 11, 10, 10), BackColor = Color.White };
            sidebar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            var title = Theme.Label("会话");
            title.Font = new Font(Font.FontFamily, 13, FontStyle.Bold);
            title.Dock = DockStyle.Fill;
            sidebar.Controls.Add(title, 0, 0);
            startButton.AccessibleName = "发起会话";
            startButton.Dock = DockStyle.Fill;
            sidebar.Controls.Add(startButton, 0, 1);
            var searchField = new InputSurface(true) { Dock = DockStyle.Fill, Padding = new Padding(28, 6, 8, 0), Margin = new Padding(3, 4, 3, 7) };
            search.Dock = DockStyle.Top;
            search.BackColor = Theme.Canvas;
            search.SetHint("搜索 IP 或会话");
            searchField.Controls.Add(search);
            searchField.Click += delegate { search.Focus(); };
            sidebar.Controls.Add(searchField, 0, 2);
            var list = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            navigation.Dock = DockStyle.Fill;
            navigation.Margin = Padding.Empty;
            navigation.AccessibleName = "按 IP 分组的会话列表";
            navEmpty.Dock = DockStyle.Fill;
            navEmpty.TextAlign = ContentAlignment.MiddleCenter;
            list.Controls.Add(navigation);
            list.Controls.Add(navEmpty);
            sidebar.Controls.Add(list, 0, 3);
            skillButton.Dock = DockStyle.Fill;
            skillButton.AccessibleName = "下载 AI Skill";
            skillButton.ForeColor = Theme.Accent;
            sidebar.Controls.Add(skillButton, 0, 4);
            return sidebar;
        }

        private Control MakeConversation()
        {
            var pane = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White };
            var heading = new TableLayoutPanel { Dock = DockStyle.Top, Height = 65, ColumnCount = 4, RowCount = 2, Padding = new Padding(15, 5, 10, 5), BackColor = Color.White };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 89));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 41));
            heading.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            heading.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            roomTitle.Dock = roomCaption.Dock = DockStyle.Fill;
            roomTitle.Font = new Font(Font.FontFamily, 13, FontStyle.Bold);
            roomCaption.Font = captionFont;
            heading.Controls.Add(roomTitle, 0, 0);
            heading.Controls.Add(roomCaption, 0, 1);
            heading.Controls.Add(copyRoom, 1, 0);
            heading.Controls.Add(aiToggle, 2, 0);
            heading.Controls.Add(roomMore, 3, 0);
            foreach (var action in new[] { copyRoom, aiToggle, roomMore })
            {
                heading.SetRowSpan(action, 2);
                action.Dock = DockStyle.Fill;
                action.Margin = new Padding(3, 11, 3, 11);
            }
            copyRoom.ForeColor = Theme.Accent;
            tooltip.SetToolTip(copyRoom, "复制当前会话的识别信息，粘贴到本地 AI 对话。");
            aiToggle.AccessibleName = "AI 接入";
            roomMore.AccessibleName = "更多会话操作";
            tooltip.SetToolTip(roomMore, roomMore.AccessibleName);
            roomMenu.Items.Add(topicButton);
            roomMenu.Items.Add(deleteButton);
            deleteButton.ForeColor = Theme.Red;

            timeline.Padding = new Padding(14, 9, 4, 8);
            thread.Controls.Add(timeline);
            placeholder.Dock = DockStyle.Fill;
            placeholder.TextAlign = ContentAlignment.MiddleCenter;
            placeholder.BackColor = Theme.Canvas;
            thread.Controls.Add(placeholder);

            var compose = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 83, ColumnCount = 3, RowCount = 2, Padding = new Padding(11, 8, 11, 3) };
            compose.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56));
            compose.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            compose.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            compose.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            compose.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            attachButton.Dock = draft.Dock = sendButton.Dock = DockStyle.Fill;
            draft.AccessibleName = "输入消息";
            compose.Controls.Add(attachButton, 0, 0);
            var input = new InputSurface(false) { Dock = DockStyle.Fill, Margin = new Padding(4, 3, 4, 3), Padding = new Padding(8, 6, 6, 4) };
            draft.BackColor = Theme.Canvas;
            draft.ForeColor = Theme.Ink;
            input.Controls.Add(draft);
            var cue = Theme.Label("输入消息…", true);
            cue.Dock = DockStyle.Fill;
            cue.BackColor = Theme.Canvas;
            cue.TextAlign = ContentAlignment.TopLeft;
            input.Controls.Add(cue);
            cue.BringToFront();
            EventHandler updateCue = delegate { cue.Visible = draft.TextLength == 0 && !draft.Focused; };
            draft.TextChanged += updateCue;
            draft.GotFocus += updateCue;
            draft.LostFocus += updateCue;
            cue.Click += delegate { draft.Focus(); };
            input.Click += delegate { draft.Focus(); };
            compose.Controls.Add(input, 1, 0);
            compose.Controls.Add(sendButton, 2, 0);
            operationNote.Dock = DockStyle.Fill;
            operationNote.Font = captionFont;
            compose.Controls.Add(operationNote, 1, 1);
            compose.SetColumnSpan(operationNote, 2);

            pane.Controls.Add(thread);
            pane.Controls.Add(compose);
            MakeAiDetails();
            pane.Controls.Add(aiDetails);
            pane.Controls.Add(heading);
            return pane;
        }

        private void MakeAiDetails()
        {
            aiDetails.Dock = DockStyle.Top;
            aiDetails.Height = 96;
            aiDetails.BackColor = Theme.Pale;
            aiDetails.Padding = new Padding(16, 7, 15, 6);
            aiDetails.ColumnCount = 4;
            aiDetails.RowCount = 3;
            aiDetails.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 73));
            aiDetails.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
            aiDetails.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 73));
            aiDetails.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
            foreach (var height in new[] { 28, 28, 25 }) aiDetails.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            aiDetails.Controls.Add(Theme.Label("当前会话", true), 0, 0);
            aiDetails.Controls.Add(aiRoom, 1, 0);
            aiDetails.Controls.Add(Theme.Label("发言身份", true), 2, 0);
            aiDetails.Controls.Add(aiIdentity, 3, 0);
            aiDetails.Controls.Add(Theme.Label("会话标识", true), 0, 1);
            aiReference.AccessibleName = "当前会话标识";
            aiReference.BackColor = Theme.Pale;
            aiReference.ForeColor = Theme.Accent;
            aiReference.Font = new Font("Consolas", 9f);
            aiDetails.Controls.Add(aiReference, 1, 1);
            aiDetails.SetColumnSpan(aiReference, 3);
            var hint = Theme.Label("复制标识后，粘贴到装有并聊 Skill 的本地 AI 对话。", true);
            hint.Font = captionFont;
            aiDetails.Controls.Add(hint, 0, 2);
            aiDetails.SetColumnSpan(hint, 4);
            foreach (Control item in aiDetails.Controls) item.Dock = DockStyle.Fill;
            aiReference.Dock = DockStyle.None;
            aiReference.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            ShowAiDetails(false);
        }

        private void ShowAiDetails(bool show)
        {
            aiExpanded = show;
            aiDetails.Visible = show;
            aiToggle.Text = show ? "AI 接入 ▴" : "AI 接入 ▾";
            aiToggle.BackColor = show ? Theme.Action : Color.White;
            aiToggle.ForeColor = Theme.Accent;
            aiToggle.AccessibleDescription = show ? "收起当前会话的 AI 接入详情" : "展开当前会话的 AI 接入详情";
        }

        private void MakeTray()
        {
            tray.Icon = Icon;
            tray.Text = "并聊";
            tray.ContextMenuStrip = trayMenu;
            trayMenu.Items.Add("打开会话", null, delegate { Expand(true); });
            trayMenu.Items.Add(trayPin);
            trayPin.Click += delegate { SetPinned(!pinned); if (pinned) Expand(true); };
            trayMenu.Items.Add("自动加入局域网", null, async delegate { Expand(true); await ConnectLocalAsync(false); });
            trayMenu.Items.Add(connectButton);
            trayMenu.Items.Add("旧版主机连接", null, async delegate { Expand(true); await ChangeConnectionAsync(); });
#if PORTABLE
            UseUpdates();
#endif
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("退出并聊", null, delegate { Close(); });
            tray.DoubleClick += delegate { Expand(true); };
            tray.BalloonTipClicked += delegate
            {
                Expand(true);
                if (notificationRoom > 0) SelectRoom(notificationRoom, true);
            };
            tray.Visible = true;
        }

        private void WireEvents()
        {
            hoverTimer.Tick += delegate { HoverTick(); };
            pollTimer.Tick += async delegate { await RefreshAsync(); };
            Shown += async delegate
            {
                pollTimer.Start();
                await ConnectLocalAsync(false);
            };
            ResizeBegin += delegate { sizingWindow = true; };
            ResizeEnd += delegate { sizingWindow = false; hoverTicks = 0; FitMessageCards(); QueueImagePreviews(); };
            SizeChanged += delegate { maximizeButton.Text = WindowState == FormWindowState.Maximized ? "还原" : "最大化"; };
            connectButton.Click += async delegate { await ConnectLocalAsync(true); };
            copyRoom.Click += delegate { if (SelectedRoom != null) CopyText(SelectedRoom.ai_ref, "会话识别信息已复制，可粘贴给 AI。"); };
            aiToggle.Click += delegate { ShowAiDetails(!aiExpanded); };
            roomMore.Click += delegate { roomMenu.Show(roomMore, new Point(0, roomMore.Height)); };
            skillButton.Click += delegate
            {
                using (var picker = new SaveFileDialog { Title = "下载并聊 AI Skill", FileName = "bingliao-skill.zip", Filter = "Skill 压缩包|*.zip" })
                {
                    if (OpenDialog(() => picker.ShowDialog(this)) != DialogResult.OK) return;
                    try { File.Copy(Path.Combine(node.Root, "bingliao-skill.zip"), picker.FileName, true); ShowNote("Skill 已保存。"); }
                    catch (Exception error) { ShowNote(error.Message, true); }
                }
            };
            pinButton.Click += delegate { SetPinned(!pinned); };
            startButton.Click += async delegate { await StartRoomAsync(null); };
            topicButton.Click += async delegate { await StartRoomAsync(Peer(SelectedRoom)); };
            deleteButton.Click += async delegate { await DeleteRoomAsync(); };
            older.Click += async delegate { await ReadOlderAsync(); };
            sendButton.Click += async delegate { await SendDraftAsync(); };
            attachButton.Click += async delegate { await AttachAsync(); };
            search.TextChanged += delegate { RebuildNavigation(); };
            navigation.DrawItem += DrawNavigation;
            navigation.SelectedIndexChanged += delegate
            {
                var item = navigation.SelectedItem as NavItem;
                if (!selecting && item != null && !item.IsFolder) SelectRoom(item.Id, false);
            };
            navigation.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                int index = navigation.IndexFromPoint(e.Location);
                if (e.Button == MouseButtons.Left && index >= 0)
                    ToggleNavigationFolder((NavItem)navigation.Items[index]);
            };
            navigation.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                var item = navigation.SelectedItem as NavItem;
                if (item == null || !item.IsFolder || (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Space)) return;
                e.SuppressKeyPress = true;
                ToggleNavigationFolder(item);
            };
            draft.TextChanged += delegate { DraftChanged(); };
            draft.KeyDown += async delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode != Keys.Enter || args.Shift || draft.Composing) return;
                args.SuppressKeyPress = true;
                if (sendButton.Enabled) await SendDraftAsync();
            };
            KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode != Keys.Escape || modalDepth != 0 || roomMenu.Visible) return;
                if (aiExpanded) { ShowAiDetails(false); aiToggle.Focus(); args.SuppressKeyPress = true; return; }
                SetPinned(false);
                Collapse();
                args.SuppressKeyPress = true;
            };
            messageResizeTimer.Tick += delegate { FitMessageCards(); QueueImagePreviews(); };
            timeline.Resize += delegate
            {
                if (!expanded || !frame.Visible) return;
                if (MessageWidth == fittedMessageWidth) { QueueImagePreviews(); return; }
                messageResizeTimer.Stop();
                messageResizeTimer.Interval = sizingWindow ? 80 : 1;
                messageResizeTimer.Start();
            };
            timeline.Scroll += delegate { TryMarkRead(); QueueImagePreviews(); };
            timeline.MouseWheel += delegate { QueueImagePreviews(); };
            Activated += delegate { TryMarkRead(); };
        }

        private void HoverTick()
        {
            if (!expanded || sizingWindow || dragStart.HasValue || modalDepth > 0 || trayMenu.Visible || roomMenu.Visible) return;
            if (Bounds.Contains(Cursor.Position) || pinned || DateTime.UtcNow < keepOpenUntil || (draft.Focused && ContainsFocus)) hoverTicks = 0;
            else if (++hoverTicks >= 9) Collapse();
        }

        private void SetPinned(bool value)
        {
            pinned = value;
            pinButton.Text = pinned ? "取消固定" : "固定";
            trayPin.Checked = pinned;
        }

        internal void Expand(bool activate)
        {
            if (!expanded)
            {
                expanded = true;
                hoverTicks = 0;
                var work = Screen.FromRectangle(resting).WorkingArea;
                MinimumSize = new Size(Math.Min(640, work.Width), Math.Min(420, work.Height));
                UpdateStyles();
                SetTabInteraction();
                Bounds = FloatingPlacement.Expand(resting, work, expandedSize);
                frame.Show();
                frame.BringToFront();
                if (reopenMaximized) ToggleMaximize();
                FitMessageCards();
                hoverTimer.Start();
            }
            if (activate)
            {
                keepOpenUntil = DateTime.UtcNow.AddSeconds(4);
                Activate();
            }
            TryMarkRead();
            QueueImagePreviews();
        }

        internal void Collapse()
        {
            if (!expanded) return;
            hoverTimer.Stop();
            messageResizeTimer.Stop();
            frame.Hide();
            reopenMaximized = WindowState == FormWindowState.Maximized;
            if (reopenMaximized) WindowState = FormWindowState.Normal;
            expandedSize = Size;
            expanded = false;
            MinimumSize = new Size(FloatingIcon.Size, FloatingIcon.Size);
            UpdateStyles();
            SetTabInteraction();
            Bounds = FloatingPlacement.Clamp(resting, Screen.FromRectangle(resting).WorkingArea);
            FloatingIcon.Present(Handle, tabUnread);
        }

        private void EnableDrag(Control handle)
        {
            bool openOnRelease = false;
            handle.MouseDown += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Left || WindowState == FormWindowState.Maximized) return;
                openOnRelease = !expanded && handle == this && args.Clicks == 2 && !moved;
                moved = false;
                dragStart = handle.PointToScreen(args.Location);
                dragFrame = Bounds;
                dragTab = resting;
                handle.Capture = true;
            };
            handle.MouseMove += delegate(object sender, MouseEventArgs args)
            {
                if (!dragStart.HasValue) return;
                Point pointer = handle.PointToScreen(args.Location);
                int dx = pointer.X - dragStart.Value.X;
                int dy = pointer.Y - dragStart.Value.Y;
                if (!moved && Math.Abs(dx) + Math.Abs(dy) < 5) return;
                moved = true;
                var work = Screen.FromPoint(pointer).WorkingArea;
                var placed = FloatingPlacement.Clamp(new Rectangle(dragFrame.X + dx, dragFrame.Y + dy, dragFrame.Width, dragFrame.Height), work);
                Bounds = placed;
                resting = expanded ? FloatingPlacement.Clamp(new Rectangle(dragTab.X + placed.X - dragFrame.X, dragTab.Y + placed.Y - dragFrame.Y, dragTab.Width, dragTab.Height), work) : placed;
            };
            handle.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Left || !dragStart.HasValue) return;
                dragStart = null;
                handle.Capture = false;
                if (openOnRelease && !moved) Expand(true);
            };
            handle.MouseCaptureChanged += delegate { if (!handle.Capture) dragStart = null; };
        }

        private void ToggleMaximize()
        {
            if (WindowState == FormWindowState.Maximized)
            {
                WindowState = FormWindowState.Normal;
                return;
            }
            var screen = Screen.FromControl(this);
            var work = screen.WorkingArea;
            work.Offset(-screen.Bounds.X, -screen.Bounds.Y);
            MaximizedBounds = work;
            WindowState = FormWindowState.Maximized;
        }

        private string RoomFolder(Room room)
        {
            if (room.kind == "group") return "群聊";
            var person = Peer(room);
            string address = person == null ? null : LanAddress.Display(person.ip, InviteAddress);
            return String.IsNullOrWhiteSpace(address) ? "未知 IP" : address.Trim();
        }

        private void ToggleNavigationFolder(NavItem item)
        {
            if (!item.IsFolder) return;
            if (!expandedFolders.Add(item.Title)) expandedFolders.Remove(item.Title);
            RebuildNavigation();
        }

        private void RebuildNavigation()
        {
            var rooms = Rooms;
            var reveal = roomToReveal == 0 ? null : rooms.FirstOrDefault(room => room.id == roomToReveal);
            if (reveal != null)
            {
                expandedFolders.Add(RoomFolder(reveal));
                roomToReveal = 0;
            }

            string query = search.Text.Trim();
            var rows = new List<NavItem>();
            foreach (var folder in rooms.GroupBy(RoomFolder, StringComparer.OrdinalIgnoreCase))
            {
                bool folderMatches = folder.Key.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
                var matches = folder.Select(room => new NavItem(room.id, DisplayRoom(room), PreviewRoom(room), room.unread))
                    .Where(item => folderMatches || (item.Title + " " + item.Detail).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)
                    .ToArray();
                if (matches.Length == 0) continue;

                bool open = expandedFolders.Contains(folder.Key);
                var names = folder.Select(Peer).Where(person => person != null)
                    .Select(person => person.name).Where(name => !String.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
                string detail = matches.Length + " 个会话";
                if (names.Length > 0) detail += " · " + String.Join("、", names);
                rows.Add(new NavItem(0, folder.Key, detail, matches.Sum(item => item.Unread), open));
                if (open) rows.AddRange(matches);
            }

            var key = activeRoom + "|" + String.Join("\x1e", rows.Select(item => item.Key));
            navEmpty.Text = query.Length > 0 ? "没有匹配的会话" : "点击「发起会话」开始聊天";
            navEmpty.Visible = rows.Count == 0;
            if (navEmpty.Visible) navEmpty.BringToFront();
            if (key == navKey && reveal == null) return;
            navKey = key;

            var selected = navigation.SelectedItem as NavItem;
            int priorTop = navigation.Items.Count > 0 ? navigation.TopIndex : 0;
            selecting = true;
            navigation.BeginUpdate();
            try
            {
                navigation.Items.Clear();
                navigation.Items.AddRange(rows.ToArray());
                int index = reveal != null || selected == null ? -1 : rows.FindIndex(item => item.Identity == selected.Identity);
                if (index < 0 && activeRoom > 0) index = rows.FindIndex(item => item.Id == activeRoom);
                if (index >= 0) navigation.SelectedIndex = index;
                if (rows.Count > 0 && reveal == null) navigation.TopIndex = Math.Min(priorTop, rows.Count - 1);
            }
            finally { navigation.EndUpdate(); selecting = false; }
        }

        private void DrawNavigation(object sender, DrawItemEventArgs args)
        {
            if (args.Index < 0 || args.Index >= navigation.Items.Count) return;
            var item = (NavItem)navigation.Items[args.Index];
            var box = args.Bounds;
            bool chosen = item.IsFolder ? (args.State & DrawItemState.Selected) != 0 : item.Id == activeRoom;
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            args.Graphics.FillRectangle(Brushes.White, box);
            int indent = item.IsFolder ? 0 : 14;
            if (chosen) using (var shape = Theme.Rounded(new Rectangle(box.X + 1 + indent, box.Y + 2, box.Width - 2 - indent, box.Height - 4), 8))
            using (var fill = new SolidBrush(Theme.Pale)) args.Graphics.FillPath(fill, shape);
            int x = box.X + 12 + indent, y = box.Y + 16;
            if (item.IsFolder)
            {
                using (var pen = new Pen(Theme.Accent, 1.7f))
                {
                    pen.LineJoin = LineJoin.Round;
                    var arrow = item.Expanded
                        ? new[] { new Point(x + 2, y + 7), new Point(x + 7, y + 12), new Point(x + 12, y + 7) }
                        : new[] { new Point(x + 5, y + 5), new Point(x + 10, y + 10), new Point(x + 5, y + 15) };
                    args.Graphics.DrawLines(pen, arrow);
                }
            }
            else
            {
                using (var icon = new GraphicsPath())
                using (var pen = new Pen(chosen ? Theme.Accent : Theme.Muted, 1.6f))
                {
                    icon.AddArc(x, y, 8, 8, 180, 90);
                    icon.AddArc(x + 11, y, 8, 8, 270, 90);
                    icon.AddArc(x + 11, y + 6, 8, 8, 0, 90);
                    icon.AddLine(x + 8, y + 14, x + 4, y + 17);
                    icon.AddLine(x + 4, y + 17, x + 4, y + 14);
                    icon.AddArc(x, y + 6, 8, 8, 90, 90);
                    icon.CloseFigure();
                    pen.LineJoin = LineJoin.Round;
                    args.Graphics.DrawPath(pen, icon);
                }
            }
            var bounds = new Rectangle(box.X + 39 + indent, box.Y + 7, Math.Max(48, box.Width - indent - (item.Unread > 0 ? 75 : 44)), 21);
            TextRenderer.DrawText(args.Graphics, item.Title, titleFont, bounds, Theme.Ink, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
            bounds.Y += 21;
            TextRenderer.DrawText(args.Graphics, item.Detail, captionFont, bounds, Theme.Muted, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
            if (item.Unread > 0)
            {
                var counter = new Rectangle(box.Right - 33, box.Y + 17, 30, 20);
                using (var ink = new SolidBrush(Theme.Accent)) args.Graphics.FillEllipse(ink, counter);
                TextRenderer.DrawText(args.Graphics, CountText(item.Unread), captionFont, counter, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            if ((args.State & DrawItemState.Focus) != 0) args.DrawFocusRectangle();
        }

        private int MessageWidth { get { return Math.Max(120, timeline.ClientSize.Width - 35); } }

        private void FitMessageCards()
        {
            messageResizeTimer.Stop();
            int width = MessageWidth;
            if (!expanded || !frame.Visible || resizingMessages || width == fittedMessageWidth) return;
            resizingMessages = true;
            timeline.SuspendLayout();
            try
            {
                foreach (Control item in timeline.Controls)
                {
                    var card = item as MessageCard;
                    if (card != null) card.Fit(width);
                }
                fittedMessageWidth = width;
            }
            finally { timeline.ResumeLayout(); resizingMessages = false; }
        }

        private void QueueImagePreviews()
        {
            if (!expanded || !healthy || api == null || !timeline.Visible || thumbnailRequests >= 2) return;
            var visible = timeline.ClientRectangle;
            foreach (var card in timeline.Controls.OfType<MessageCard>()
                .Where(card => card.NeedsPreview && card.Bounds.IntersectsWith(visible)).Take(2 - thumbnailRequests).ToArray())
                LoadImageThumbnail(card, api);
        }

        private async void LoadImageThumbnail(MessageCard card, ChatApi current)
        {
            card.BeginPreview();
            thumbnailRequests++;
            Bitmap bitmap = null;
            using (var cancellation = new System.Threading.CancellationTokenSource())
            {
                EventHandler cancel = delegate { cancellation.Cancel(); };
                card.Disposed += cancel;
                try
                {
                    bitmap = await ImageAttachment.LoadAsync(current, card.MessageId, ImageAttachment.ThumbnailSize, cancellation.Token);
                    if (IsDisposed || card.IsDisposed || api != current) return;
                    bool follow = NearBottom();
                    card.SetPreview(bitmap);
                    bitmap = null;
                    card.Fit(card.Width);
                    if (follow) ScrollBottom();
                }
                catch (Exception) { /* Keep the download button usable if preview fails. */ }
                finally
                {
                    card.Disposed -= cancel;
                    if (bitmap != null) bitmap.Dispose();
                    thumbnailRequests--;
                    if (!IsDisposed) QueueImagePreviews();
                }
            }
        }

        private void ShowMessages(bool append, int added)
        {
            bool follow = !append || NearBottom();
            timeline.SuspendLayout();
            try
            {
                if (!append)
                {
                    timeline.Controls.Remove(older);
                    foreach (Control item in timeline.Controls.Cast<Control>().ToArray()) item.Dispose();
                    older.Width = 148;
                    older.Height = 28;
                    older.Margin = new Padding(9, 4, 0, 7);
                    timeline.Controls.Add(older);
                }
                foreach (var message in MessageList.Skip(Math.Max(0, MessageList.Count - added)))
                {
                    var card = new MessageCard(message, message.sender_id == (snapshot == null ? 0 : snapshot.me.id), Font, captionFont);
                    if (!String.IsNullOrEmpty(message.file_name)) card.FileClicked += async delegate { await DownloadAsync(message); };
                    if (card.NeedsPreview) card.ImageClicked += async delegate { await OpenImageAsync(message); };
                    card.CopyClicked += delegate { CopyText(message.body, "消息已复制。"); };
                    timeline.Controls.Add(card);
                }
                older.Visible = hasOlder;
                placeholder.Visible = MessageList.Count == 0;
                if (placeholder.Visible) placeholder.BringToFront();
                else timeline.BringToFront();
            }
            finally { timeline.ResumeLayout(); }
            fittedMessageWidth = 0;
            FitMessageCards();
            if (follow) ScrollBottom();
            QueueImagePreviews();
        }

        private bool NearBottom()
        {
            return timeline.DisplayRectangle.Height + timeline.AutoScrollPosition.Y - timeline.ClientSize.Height < 65;
        }

        private void ScrollBottom()
        {
            if (timeline.Controls.Count > 0)
                timeline.AutoScrollPosition = new Point(0, Math.Max(0, timeline.DisplayRectangle.Height - timeline.ClientSize.Height));
        }

        private bool Viewing { get { return expanded && (ContainsFocus || Bounds.Contains(Cursor.Position)) && NearBottom() && modalDepth == 0; } }

        private DialogResult OpenDialog(Func<DialogResult> show)
        {
            modalDepth++;
            try { return show(); }
            finally { modalDepth--; hoverTicks = 0; }
        }

        private void CopyText(string value, string note)
        {
            if (String.IsNullOrEmpty(value)) return;
            try { Clipboard.SetText(value); ShowNote(note); }
            catch (System.Runtime.InteropServices.ExternalException) { ShowNote("剪贴板暂不可用。", true); }
        }

        private void NotifyRooms(Room[] fresh)
        {
            if (fresh.Length == 0) return;
            notificationRoom = fresh[0].id;
            string heading = fresh.Length > 1 ? fresh.Length + " 个会话有新消息" : DisplayRoom(fresh[0]);
            tray.ShowBalloonTip(4500, "并聊 · 新消息", heading, ToolTipIcon.None);
        }

        private static string CountText(int value) { return value > 99 ? "99+" : value.ToString(); }

        protected override void OnFormClosed(FormClosedEventArgs args)
        {
#if PORTABLE
            StopUpdates();
#endif
            hoverTimer.Dispose();
            messageResizeTimer.Dispose();
            pollTimer.Dispose();
            tray.Visible = false;
            tray.Dispose();
            if (unreadTrayIcon != null) unreadTrayIcon.Dispose();
            trayMenu.Dispose();
            roomMenu.Dispose();
            tooltip.Dispose();
            ReleaseConnection();
            captionFont.Dispose();
            titleFont.Dispose();
            base.OnFormClosed(args);
        }

        private sealed class NavItem
        {
            internal readonly long Id;
            internal readonly string Title, Detail;
            internal readonly int Unread;
            internal readonly bool Expanded;

            internal NavItem(long id, string title, string detail, int unread, bool expanded = false)
            {
                Id = id; Title = title; Detail = detail; Unread = unread; Expanded = expanded;
            }

            internal bool IsFolder { get { return Id == 0; } }
            internal string Identity { get { return IsFolder ? "folder:" + Title : "room:" + Id; } }
            internal string Key { get { return Identity + ":" + Title + ":" + Detail + ":" + Unread + ":" + Expanded; } }

            public override string ToString()
            {
                return (IsFolder ? (Expanded ? "已展开 " : "已折叠 ") : "") + Title + " " + Detail;
            }
        }
    }

    internal sealed class InputSurface : Panel
    {
        private readonly bool searchIcon;

        internal InputSurface(bool searchIcon)
        {
            this.searchIcon = searchIcon;
            BackColor = Theme.Canvas;
            DoubleBuffered = true;
            ResizeRedraw = true;
            Enter += delegate { Invalidate(); };
            Leave += delegate { Invalidate(); };
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Color.White : Parent.BackColor);
            if (Width < 3 || Height < 3) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 7))
            using (var brush = new SolidBrush(BackColor))
            using (var pen = new Pen(ContainsFocus ? Theme.Accent : Theme.Line))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.DrawPath(pen, path);
            }
            if (searchIcon) using (var pen = new Pen(Theme.Muted, 1.4f))
            {
                int top = (Height - 12) / 2;
                e.Graphics.DrawEllipse(pen, 9, top, 8, 8);
                e.Graphics.DrawLine(pen, 16, top + 7, 21, top + 12);
            }
        }
    }

    internal sealed class SearchBox : TextBox
    {
        private string cue;
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, string text);

        internal void SetHint(string hint)
        {
            cue = hint;
            if (String.IsNullOrEmpty(AccessibleName)) AccessibleName = hint;
            if (IsHandleCreated) SendMessage(Handle, 0x1501, new IntPtr(1), hint);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (cue != null) SendMessage(Handle, 0x1501, new IntPtr(1), cue);
        }
    }

    internal sealed class Composer : TextBox
    {
        internal bool Composing { get; private set; }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x010D) Composing = true;
            if (message.Msg == 0x010E) Composing = false;
            base.WndProc(ref message);
        }
    }

    internal sealed class MessageCard : Panel
    {
        private readonly Label sender;
        private readonly Control senderAvatar;
        private readonly Control bubble;
        private readonly MarkdownBody body;
        private readonly PictureBox thumbnail;
        private readonly bool own;
        private readonly ContextMenuStrip context;
        private bool previewRequested;
        internal readonly long MessageId;
        internal bool NeedsPreview { get { return thumbnail != null && !previewRequested; } }
        internal event EventHandler FileClicked;
        internal event EventHandler ImageClicked;
        internal event EventHandler CopyClicked;

        internal MessageCard(ChatMessage message, bool own, Font bodyFont, Font detailFont)
        {
            this.own = own;
            MessageId = message.id;
            Margin = new Padding(4, 2, 4, 7);
            sender = Theme.Label((own ? "你" : message.sender) + "  " + DateTimeOffset.FromUnixTimeSeconds(message.created_at).LocalDateTime.ToString("MM-dd HH:mm"), true);
            sender.Font = detailFont;
            if (!own)
            {
                senderAvatar = new BubbleSurface { Text = String.IsNullOrEmpty(message.sender) ? "·" : System.Globalization.StringInfo.GetNextTextElement(message.sender),
                    Font = bodyFont, ForeColor = Theme.Accent, BackColor = Theme.Action, CornerRadius = 15 };
                Controls.Add(senderAvatar);
            }
            if (message.file_name != null)
            {
                var file = Theme.Button("↓  " + message.file_name + "  ·  " + SizeText(message.file_size ?? 0));
                file.TextAlign = ContentAlignment.MiddleLeft;
                file.AutoEllipsis = true;
                file.Click += delegate { if (FileClicked != null) FileClicked(this, EventArgs.Empty); };
                bubble = file;
                if (ImageAttachment.CanPreview(message))
                {
                    thumbnail = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Visible = false,
                        Cursor = Cursors.Hand, AccessibleName = "查看图片 " + message.file_name };
                    thumbnail.Click += delegate { if (ImageClicked != null) ImageClicked(this, EventArgs.Empty); };
                    Controls.Add(thumbnail);
                }
            }
            else
            {
                bubble = new BubbleSurface { BackColor = own ? Theme.Action : Color.White };
                body = new MarkdownBody(message.body ?? "", bodyFont, bubble.BackColor);
                bubble.Controls.Add(body);
                context = new ContextMenuStrip();
                context.Items.Add("复制消息", null, delegate { if (CopyClicked != null) CopyClicked(this, EventArgs.Empty); });
                bubble.ContextMenuStrip = context;
                body.ContextMenuStrip = context;
            }
            Controls.Add(sender);
            Controls.Add(bubble);
        }

        internal void BeginPreview() { previewRequested = true; }

        internal void SetPreview(Bitmap image)
        {
            var previous = thumbnail.Image;
            thumbnail.Image = image;
            thumbnail.Visible = true;
            if (previous != null) previous.Dispose();
        }

        internal void Fit(int width)
        {
            int left = own ? 2 : 38;
            int max = Math.Min(width - left - 2, Math.Min(780, width * 9 / 10));
            int bubbleWidth, bubbleHeight;
            if (body != null)
            {
                Size text = body.Fit(max - 24);
                body.SetBounds(12, 8, text.Width, text.Height);
                bubbleWidth = text.Width + 24;
                bubbleHeight = text.Height + 16;
            }
            else
            {
                bubbleWidth = Math.Min(max, Math.Max(170, TextRenderer.MeasureText(bubble.Text, bubble.Font).Width + 21));
                bubbleHeight = 37;
            }
            int x = own ? width - bubbleWidth - 2 : left;
            int bubbleTop = 22;
            int contentWidth = bubbleWidth;
            if (thumbnail != null && thumbnail.Image != null)
            {
                var size = ImageAttachment.Fit(thumbnail.Image.Size, new Size(max, ImageAttachment.ThumbnailSize.Height));
                thumbnail.SetBounds(own ? width - size.Width - 2 : left, bubbleTop, size.Width, size.Height);
                bubbleTop += size.Height + 6;
                contentWidth = Math.Max(contentWidth, size.Width);
            }
            Size = new Size(width, bubbleTop + bubbleHeight + 1);
            if (senderAvatar != null) senderAvatar.SetBounds(2, 6, 29, 29);
            var captionWidth = Math.Min(width - left, Math.Max(170, contentWidth));
            sender.TextAlign = own ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft;
            sender.SetBounds(own ? width - captionWidth - 2 : left, 0, captionWidth, 21);
            bubble.SetBounds(x, bubbleTop, bubbleWidth, bubbleHeight);
        }

        private sealed class BubbleSurface : Panel
        {
            internal int CornerRadius = 8;

            internal BubbleSurface() { DoubleBuffered = ResizeRedraw = true; }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(Parent == null ? Theme.Canvas : Parent.BackColor);
                if (Width < 3 || Height < 3) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var shape = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), CornerRadius))
                using (var brush = new SolidBrush(BackColor)) e.Graphics.FillPath(brush, shape);
                if (Text.Length > 0)
                    TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private static string SizeText(long count)
        {
            if (count < 1024) return count + " B";
            return count < 1048576 ? (count / 1024.0).ToString("0.0") + " KB" : (count / 1048576.0).ToString("0.0") + " MB";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && context != null) context.Dispose();
            if (disposing && thumbnail != null && thumbnail.Image != null)
            {
                var image = thumbnail.Image;
                thumbnail.Image = null;
                image.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
