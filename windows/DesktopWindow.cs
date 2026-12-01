using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Tongwang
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
        private const int TabWidth = 132;
        private const int TabHeight = 46;
        private readonly Panel tab = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Green, Cursor = Cursors.Hand };
        private readonly Label badge = new Label { TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.FromArgb(206, 68, 68), ForeColor = Color.White };
        private readonly Panel frame = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Visible = false };
        private readonly Label connection = Theme.Label("未连接", true);
        private readonly Label roomTitle = Theme.Label("选择会话");
        private readonly Label roomCaption = Theme.Label("", true);
        private readonly Label placeholder = Theme.Label("正在加入局域网。", true);
        private readonly Label operationNote = Theme.Label("", true);
        private readonly Button roomsButton = Theme.Button("会话", true);
        private readonly Button peopleButton = Theme.Button("人员");
        private readonly Button groupButton = Theme.Button("＋ 新建群聊");
        private readonly Button deleteButton = Theme.Button("删除会话");
        private readonly Button topicButton = Theme.Button("新话题");
        private readonly Button connectButton = Theme.Button("昵称");
        private readonly Button skillButton = Theme.Button("下载 Skill");
        private readonly Button copyRoom = Theme.Button("复制会话标识");
        private readonly Button pinButton = Theme.Button("固定");
        private readonly Button older = Theme.Button("查看更早的消息");
        private readonly Button sendButton = Theme.Button("发送", true);
        private readonly Button attachButton = Theme.Button("文件");
        private readonly ListBox navigation = new ListBox { DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 56, IntegralHeight = false, BorderStyle = BorderStyle.None };
        private readonly TextBox search = new TextBox { BorderStyle = BorderStyle.FixedSingle };
        private readonly Composer draft = new Composer { Multiline = true, AcceptsReturn = true, MaxLength = 4000, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle };
        private readonly FlowLayoutPanel timeline = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Canvas };
        private readonly Panel thread = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Canvas };
        private readonly Timer hoverTimer = new Timer { Interval = 80 };
        private readonly Timer pollTimer = new Timer { Interval = 1250 };
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly ToolTip tooltip = new ToolTip();
        private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        private readonly ToolStripMenuItem trayPin = new ToolStripMenuItem("固定聊天窗");
        private Rectangle resting;
        private Point? dragStart;
        private Rectangle dragFrame;
        private Rectangle dragTab;
        private bool moved;
        private bool pinned;
        private bool hoverArmed = true;
        private bool expanded;
        private bool selecting;
        private bool devices;
        private bool resizingMessages;
        private int modalDepth;
        private int hoverTicks;
        private DateTime keepOpenUntil;
        private long notificationRoom;
        private string navKey;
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
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            var work = Screen.PrimaryScreen.WorkingArea;
            resting = FloatingPlacement.Clamp(new Rectangle(work.Right - TabWidth - 13, work.Bottom - 224, TabWidth, TabHeight), work);
            Bounds = resting;
            MakeTab();
            MakeFrame();
            Controls.Add(frame);
            Controls.Add(tab);
            MakeTray();
            WireEvents();
            AdjustRegion();
            UpdateControls();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        private void MakeTab()
        {
            var title = new Label { Text = "同网", ForeColor = Color.White, BackColor = Color.Transparent, Font = new Font(Font.FontFamily, 12, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
            title.SetBounds(14, 4, 61, 38);
            badge.SetBounds(76, 13, 37, 20);
            badge.Visible = false;
            tab.Controls.Add(title);
            tab.Controls.Add(badge);
            foreach (var interactive in new Control[] { tab, title, badge })
            {
                EnableDrag(interactive);
                interactive.ContextMenuStrip = trayMenu;
                tooltip.SetToolTip(interactive, "移入展开聊天 · 拖动移动浮窗");
            }
        }

        private void MakeFrame()
        {
            var brand = Theme.Label("同网");
            brand.Font = new Font(Font.FontFamily, 14f, FontStyle.Bold);
            brand.Margin = new Padding(12, 0, 0, 0);
            var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 47, ColumnCount = 7, RowCount = 1, BackColor = Color.White, Padding = new Padding(0, 2, 8, 2) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var width in new[] { 82, 62, 60, 60, 2 }) header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            header.Controls.Add(brand, 0, 0);
            header.Controls.Add(connection, 1, 0);
            header.Controls.Add(skillButton, 2, 0);
            header.Controls.Add(connectButton, 3, 0);
            header.Controls.Add(pinButton, 4, 0);
            var fold = Theme.Button("收起");
            header.Controls.Add(fold, 5, 0);
            foreach (Control item in header.Controls) item.Dock = DockStyle.Fill;
            foreach (var item in new[] { skillButton, connectButton, pinButton, fold }) item.Margin = new Padding(3, 7, 3, 7);
            EnableDrag(brand);
            EnableDrag(connection);
            fold.Click += delegate { SetPinned(false); Collapse(); };

            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, 1, 0, 0), BackColor = Theme.Line };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 224));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.Controls.Add(MakeSidebar(), 0, 0);
            body.Controls.Add(MakeConversation(), 1, 0);
            frame.Controls.Add(body);
            frame.Controls.Add(header);
        }

        private Control MakeSidebar()
        {
            var sidebar = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Margin = new Padding(0, 0, 1, 0), Padding = new Padding(10, 9, 10, 9), BackColor = Color.White };
            sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            var tabs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            tabs.Controls.Add(roomsButton, 0, 0);
            tabs.Controls.Add(peopleButton, 1, 0);
            roomsButton.Dock = peopleButton.Dock = DockStyle.Fill;
            sidebar.Controls.Add(tabs, 0, 0);
            search.Dock = DockStyle.Fill;
            search.Margin = new Padding(3, 7, 3, 4);
            search.AccessibleName = "搜索会话或人员";
            sidebar.Controls.Add(search, 0, 1);
            navigation.Dock = DockStyle.Fill;
            navigation.Margin = Padding.Empty;
            navigation.AccessibleName = "会话或人员列表";
            sidebar.Controls.Add(navigation, 0, 2);
            groupButton.Dock = DockStyle.Fill;
            sidebar.Controls.Add(groupButton, 0, 3);
            return sidebar;
        }

        private Control MakeConversation()
        {
            var pane = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White };
            var heading = new TableLayoutPanel { Dock = DockStyle.Top, Height = 59, ColumnCount = 4, RowCount = 2, Padding = new Padding(12, 6, 10, 5), BackColor = Color.White };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 85));
            heading.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            heading.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            roomTitle.Dock = roomCaption.Dock = DockStyle.Fill;
            roomTitle.Font = new Font(Font.FontFamily, 12, FontStyle.Bold);
            roomCaption.Font = captionFont;
            heading.Controls.Add(roomTitle, 0, 0);
            heading.Controls.Add(roomCaption, 0, 1);
            heading.Controls.Add(copyRoom, 1, 0);
            heading.Controls.Add(topicButton, 2, 0);
            heading.Controls.Add(deleteButton, 3, 0);
            heading.SetRowSpan(copyRoom, 2);
            heading.SetRowSpan(topicButton, 2);
            heading.SetRowSpan(deleteButton, 2);
            copyRoom.Dock = topicButton.Dock = deleteButton.Dock = DockStyle.Fill;
            copyRoom.Margin = topicButton.Margin = deleteButton.Margin = new Padding(3, 7, 3, 7);
            deleteButton.ForeColor = Theme.Red;

            timeline.Padding = new Padding(8, 6, 4, 6);
            thread.Controls.Add(timeline);
            placeholder.Dock = DockStyle.Fill;
            placeholder.TextAlign = ContentAlignment.MiddleCenter;
            placeholder.BackColor = Theme.Canvas;
            thread.Controls.Add(placeholder);

            var compose = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 79, ColumnCount = 3, RowCount = 2, Padding = new Padding(8, 4, 8, 3) };
            compose.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 53));
            compose.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            compose.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            compose.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            compose.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            attachButton.Dock = draft.Dock = sendButton.Dock = DockStyle.Fill;
            draft.AccessibleName = "输入消息";
            compose.Controls.Add(attachButton, 0, 0);
            compose.Controls.Add(draft, 1, 0);
            compose.Controls.Add(sendButton, 2, 0);
            operationNote.Dock = DockStyle.Fill;
            operationNote.Font = captionFont;
            compose.Controls.Add(operationNote, 1, 1);
            compose.SetColumnSpan(operationNote, 2);

            pane.Controls.Add(thread);
            pane.Controls.Add(compose);
            pane.Controls.Add(heading);
            return pane;
        }

        private void MakeTray()
        {
            tray.Icon = Icon;
            tray.Text = "同网";
            tray.ContextMenuStrip = trayMenu;
            trayMenu.Items.Add("打开会话", null, delegate { Expand(true); });
            trayMenu.Items.Add(trayPin);
            trayPin.Click += delegate { SetPinned(!pinned); if (pinned) Expand(true); };
            trayMenu.Items.Add("自动加入局域网", null, async delegate { Expand(true); await ConnectLocalAsync(false); });
            trayMenu.Items.Add("旧版主机连接", null, async delegate { Expand(true); await ChangeConnectionAsync(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("退出同网", null, delegate { Close(); });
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
                hoverTimer.Start();
                pollTimer.Start();
                await ConnectLocalAsync(false);
            };
            SizeChanged += delegate { AdjustRegion(); };
            connectButton.Click += async delegate { await ConnectLocalAsync(true); };
            copyRoom.Click += delegate { if (SelectedRoom != null) CopyText(SelectedRoom.ai_ref, "会话识别信息已复制，可粘贴给 AI。"); };
            skillButton.Click += delegate
            {
                using (var picker = new SaveFileDialog { Title = "下载同网 AI Skill", FileName = "tongwang-skill.zip", Filter = "Skill 压缩包|*.zip" })
                {
                    if (OpenDialog(() => picker.ShowDialog(this)) != DialogResult.OK) return;
                    try { File.Copy(Path.Combine(node.Root, "tongwang-skill.zip"), picker.FileName, true); ShowNote("Skill 已保存。"); }
                    catch (Exception error) { ShowNote(error.Message, true); }
                }
            };
            pinButton.Click += delegate { SetPinned(!pinned); };
            roomsButton.Click += delegate { UseDevices(false); };
            peopleButton.Click += delegate { UseDevices(true); };
            groupButton.Click += async delegate { await NewGroupAsync(); };
            topicButton.Click += async delegate { await OpenPeerAsync(Peer(SelectedRoom)); };
            deleteButton.Click += async delegate { await DeleteRoomAsync(); };
            older.Click += async delegate { await ReadOlderAsync(); };
            sendButton.Click += async delegate { await SendDraftAsync(); };
            attachButton.Click += async delegate { await AttachAsync(); };
            search.TextChanged += delegate { RebuildNavigation(); };
            navigation.DrawItem += DrawNavigation;
            navigation.SelectedIndexChanged += delegate
            {
                if (!selecting && !devices && navigation.SelectedItem is NavItem) SelectRoom(((NavItem)navigation.SelectedItem).Id, false);
            };
            navigation.MouseClick += async delegate(object sender, MouseEventArgs args)
            {
                int index = navigation.IndexFromPoint(args.Location);
                if (devices && index >= 0 && args.Button == MouseButtons.Left)
                    await OpenPeerAsync(People.FirstOrDefault(person => person.id == ((NavItem)navigation.Items[index]).Id));
            };
            navigation.KeyDown += async delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode != Keys.Enter || !devices || !(navigation.SelectedItem is NavItem)) return;
                args.SuppressKeyPress = true;
                await OpenPeerAsync(People.FirstOrDefault(person => person.id == ((NavItem)navigation.SelectedItem).Id));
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
                if (args.KeyCode != Keys.Escape || modalDepth != 0) return;
                SetPinned(false);
                Collapse();
                args.SuppressKeyPress = true;
            };
            timeline.Resize += delegate { FitMessageCards(); };
            timeline.Scroll += delegate { TryMarkRead(); };
            Activated += delegate { TryMarkRead(); };
        }

        private void HoverTick()
        {
            if (dragStart.HasValue || modalDepth > 0 || trayMenu.Visible) return;
            bool inside = Bounds.Contains(Cursor.Position);
            if (!expanded)
            {
                if (!inside) { hoverArmed = true; hoverTicks = 0; }
                else if (hoverArmed && ++hoverTicks >= 2) Expand(false);
            }
            else if (inside || pinned || DateTime.UtcNow < keepOpenUntil || (draft.Focused && ContainsFocus)) hoverTicks = 0;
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
                Bounds = FloatingPlacement.Expand(resting, Screen.FromRectangle(resting).WorkingArea, new Size(824, 534));
                tab.Hide();
                frame.Show();
                frame.BringToFront();
                FitMessageCards();
            }
            if (activate)
            {
                keepOpenUntil = DateTime.UtcNow.AddSeconds(4);
                Activate();
            }
            TryMarkRead();
        }

        internal void Collapse()
        {
            if (!expanded) return;
            expanded = false;
            hoverArmed = false;
            hoverTicks = 0;
            frame.Hide();
            tab.Show();
            tab.BringToFront();
            Bounds = FloatingPlacement.Clamp(resting, Screen.FromRectangle(resting).WorkingArea);
        }

        private void EnableDrag(Control handle)
        {
            handle.MouseDown += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Left) return;
                moved = false;
                dragStart = Cursor.Position;
                dragFrame = Bounds;
                dragTab = resting;
                handle.Capture = true;
            };
            handle.MouseMove += delegate
            {
                if (!dragStart.HasValue) return;
                Point pointer = Cursor.Position;
                int dx = pointer.X - dragStart.Value.X;
                int dy = pointer.Y - dragStart.Value.Y;
                if (!moved && Math.Abs(dx) + Math.Abs(dy) < 5) return;
                moved = true;
                var work = Screen.FromPoint(pointer).WorkingArea;
                var placed = FloatingPlacement.Clamp(new Rectangle(dragFrame.X + dx, dragFrame.Y + dy, dragFrame.Width, dragFrame.Height), work);
                Bounds = placed;
                resting = expanded ? FloatingPlacement.Clamp(new Rectangle(dragTab.X + placed.X - dragFrame.X, dragTab.Y + placed.Y - dragFrame.Y, TabWidth, TabHeight), work) : placed;
            };
            handle.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Left || !dragStart.HasValue) return;
                dragStart = null;
                handle.Capture = false;
                if (!moved && !expanded) Expand(true);
            };
            handle.MouseCaptureChanged += delegate { if (!handle.Capture) dragStart = null; };
        }

        private void AdjustRegion()
        {
            if (Width < 17 || Height < 17) return;
            using (var curve = new GraphicsPath())
            {
                int corner = expanded ? 14 : 24;
                curve.AddArc(0, 0, corner, corner, 180, 90);
                curve.AddArc(Width - corner, 0, corner, corner, 270, 90);
                curve.AddArc(Width - corner, Height - corner, corner, corner, 0, 90);
                curve.AddArc(0, Height - corner, corner, corner, 90, 90);
                curve.CloseFigure();
                var prior = Region;
                Region = new Region(curve);
                if (prior != null) prior.Dispose();
            }
        }

        private void UseDevices(bool enabled)
        {
            devices = enabled;
            roomsButton.BackColor = devices ? Color.White : Theme.Green;
            roomsButton.ForeColor = devices ? Theme.Green : Color.White;
            peopleButton.BackColor = devices ? Theme.Green : Color.White;
            peopleButton.ForeColor = devices ? Color.White : Theme.Green;
            if (search.TextLength > 0) search.Clear();
            RebuildNavigation();
        }

        private void RebuildNavigation()
        {
            string query = search.Text.Trim();
            IEnumerable<NavItem> rows = devices
                ? People.OrderByDescending(person => person.online).ThenBy(person => person.name).Select(person => new NavItem(person.id, person.name, LanAddress.Display(person.ip, InviteAddress) + (person.online ? "  ·  在线" : "  ·  离线"), 0))
                : Rooms.Select(room => new NavItem(room.id, DisplayRoom(room), PreviewRoom(room), room.unread));
            var filtered = rows.Where(row => (row.Title + " " + row.Detail).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
            var key = (devices ? "D" : "R") + activeRoom + "|" + String.Join("\x1e", filtered.Select(item => item.Key));
            if (key == navKey) return;
            navKey = key;
            selecting = true;
            int priorTop = navigation.Items.Count > 0 ? navigation.TopIndex : 0;
            navigation.BeginUpdate();
            try
            {
                navigation.Items.Clear();
                navigation.Items.AddRange(filtered);
                if (!devices)
                {
                    int index = Array.FindIndex(filtered, item => item.Id == activeRoom);
                    if (index >= 0) navigation.SelectedIndex = index;
                }
                if (filtered.Length > 0) navigation.TopIndex = Math.Min(priorTop, filtered.Length - 1);
            }
            finally { navigation.EndUpdate(); selecting = false; }
        }

        private void DrawNavigation(object sender, DrawItemEventArgs args)
        {
            if (args.Index < 0 || args.Index >= navigation.Items.Count) return;
            var item = (NavItem)navigation.Items[args.Index];
            var box = args.Bounds;
            bool chosen = (args.State & DrawItemState.Selected) != 0;
            using (var surface = new SolidBrush(chosen ? Theme.Pale : Color.White)) args.Graphics.FillRectangle(surface, box);
            var avatar = new Rectangle(box.X + 7, box.Y + 10, 31, 34);
            using (var ink = new SolidBrush(Theme.Pale)) args.Graphics.FillEllipse(ink, avatar);
            string initial = String.IsNullOrEmpty(item.Title) ? "·" : System.Globalization.StringInfo.GetNextTextElement(item.Title);
            TextRenderer.DrawText(args.Graphics, initial, titleFont, avatar, Theme.Green, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            var bounds = new Rectangle(box.X + 46, box.Y + 7, Math.Max(48, box.Width - (item.Unread > 0 ? 82 : 51)), 21);
            TextRenderer.DrawText(args.Graphics, item.Title, titleFont, bounds, Theme.Ink, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
            bounds.Y += 21;
            TextRenderer.DrawText(args.Graphics, item.Detail, captionFont, bounds, Theme.Muted, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
            if (item.Unread > 0)
            {
                var counter = new Rectangle(box.Right - 33, box.Y + 17, 30, 20);
                using (var ink = new SolidBrush(Theme.Green)) args.Graphics.FillEllipse(ink, counter);
                TextRenderer.DrawText(args.Graphics, CountText(item.Unread), captionFont, counter, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            if ((args.State & DrawItemState.Focus) != 0) args.DrawFocusRectangle();
        }

        private void FitMessageCards()
        {
            if (!expanded || resizingMessages) return;
            resizingMessages = true;
            timeline.SuspendLayout();
            try
            {
                int width = Math.Max(120, timeline.ClientSize.Width - 35);
                foreach (Control item in timeline.Controls)
                {
                    var card = item as MessageCard;
                    if (card != null) card.Fit(width);
                }
            }
            finally { timeline.ResumeLayout(); resizingMessages = false; }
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
                    card.CopyClicked += delegate { CopyText(message.body, "消息已复制。"); };
                    timeline.Controls.Add(card);
                }
                older.Visible = hasOlder;
                placeholder.Visible = MessageList.Count == 0;
                if (placeholder.Visible) placeholder.BringToFront();
                else timeline.BringToFront();
            }
            finally { timeline.ResumeLayout(); }
            FitMessageCards();
            if (follow) ScrollBottom();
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
            tray.ShowBalloonTip(4500, "同网 · 新消息", heading, ToolTipIcon.None);
        }

        private static string CountText(int value) { return value > 99 ? "99+" : value.ToString(); }

        protected override void OnFormClosed(FormClosedEventArgs args)
        {
            hoverTimer.Dispose();
            pollTimer.Dispose();
            tray.Visible = false;
            tray.Dispose();
            trayMenu.Dispose();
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
            internal NavItem(long id, string title, string detail, int unread) { Id = id; Title = title; Detail = detail; Unread = unread; }
            internal string Key { get { return Id + ":" + Title + ":" + Detail + ":" + Unread; } }
            public override string ToString() { return Title + " " + Detail; }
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
        private readonly Control bubble;
        private readonly bool own;
        private readonly ContextMenuStrip context;
        internal event EventHandler FileClicked;
        internal event EventHandler CopyClicked;

        internal MessageCard(ChatMessage message, bool own, Font bodyFont, Font detailFont)
        {
            this.own = own;
            Margin = new Padding(4, 2, 4, 7);
            sender = Theme.Label((own ? "你" : message.sender) + "  " + DateTimeOffset.FromUnixTimeSeconds(message.created_at).LocalDateTime.ToString("MM-dd HH:mm"), true);
            sender.Font = detailFont;
            if (message.file_name != null)
            {
                var file = Theme.Button("↓  " + message.file_name + "  ·  " + SizeText(message.file_size ?? 0));
                file.TextAlign = ContentAlignment.MiddleLeft;
                file.AutoEllipsis = true;
                file.Click += delegate { if (FileClicked != null) FileClicked(this, EventArgs.Empty); };
                bubble = file;
            }
            else
            {
                var messageBody = Theme.Label(message.body ?? "");
                messageBody.AutoEllipsis = false;
                messageBody.Font = bodyFont;
                messageBody.Padding = new Padding(9, 5, 9, 5);
                messageBody.BackColor = own ? Theme.Pale : Color.White;
                bubble = messageBody;
                context = new ContextMenuStrip();
                context.Items.Add("复制消息", null, delegate { if (CopyClicked != null) CopyClicked(this, EventArgs.Empty); });
                bubble.ContextMenuStrip = context;
            }
            Controls.Add(sender);
            Controls.Add(bubble);
        }

        internal void Fit(int width)
        {
            bool file = bubble is Button;
            int max = Math.Min(500, Math.Max(110, width * 4 / 5));
            var measured = TextRenderer.MeasureText(bubble.Text, bubble.Font, new Size(Math.Max(60, max - 20), 20000),
                TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            int bubbleWidth = Math.Min(max, Math.Max(file ? 170 : 54, measured.Width + 21));
            int bubbleHeight = file ? 37 : Math.Max(30, measured.Height + 14);
            int x = own ? width - bubbleWidth - 2 : 2;
            Size = new Size(width, bubbleHeight + 23);
            var captionWidth = Math.Min(width - 3, Math.Max(170, bubbleWidth));
            sender.TextAlign = own ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft;
            sender.SetBounds(own ? width - captionWidth - 2 : 2, 0, captionWidth, 21);
            bubble.SetBounds(x, 22, bubbleWidth, bubbleHeight);
        }

        private static string SizeText(long count)
        {
            if (count < 1024) return count + " B";
            return count < 1048576 ? (count / 1024.0).ToString("0.0") + " KB" : (count / 1048576.0).ToString("0.0") + " MB";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && context != null) context.Dispose();
            base.Dispose(disposing);
        }
    }
}
