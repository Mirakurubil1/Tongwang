using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Tongwang
{
    internal static class Theme
    {
        internal static readonly Color Canvas = Color.FromArgb(247, 250, 247);
        internal static readonly Color Ink = Color.FromArgb(27, 46, 38);
        internal static readonly Color Muted = Color.FromArgb(87, 108, 97);
        internal static readonly Color Line = Color.FromArgb(223, 234, 225);
        internal static readonly Color Green = Color.FromArgb(33, 93, 70);
        internal static readonly Color Pale = Color.FromArgb(232, 242, 233);
        internal static readonly Color Red = Color.FromArgb(168, 56, 58);

        internal static Button Button(string text, bool primary = false)
        {
            var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = primary ? Green : Color.White,
                ForeColor = primary ? Color.White : Green, Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Line;
            return button;
        }

        internal static Label Label(string text, bool muted = false)
        {
            return new Label { Text = text, ForeColor = muted ? Muted : Ink, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true, UseMnemonic = false };
        }
    }

    internal class ChatDialog : Form
    {
        protected ChatDialog(string title, int width, int height)
        {
            Text = title;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            ClientSize = new Size(width, height);
            BackColor = Color.White;
            ForeColor = Theme.Ink;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
        }

        protected void Add(Control control, int x, int y, int width, int height)
        {
            control.SetBounds(x, y, width, height);
            Controls.Add(control);
        }

        protected void AddCancel(int x, int y)
        {
            var cancel = Theme.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            Add(cancel, x, y, 74, 32);
            CancelButton = cancel;
        }
    }

    internal sealed class NicknameDialog : ChatDialog
    {
        private readonly TextBox field = new TextBox { MaxLength = 24 };
        internal string Nickname { get { return field.Text.Trim(); } }

        internal NicknameDialog(string previous) : base("设置同网昵称", 340, 142)
        {
            Add(Theme.Label("同事可以通过这个昵称找到你。"), 18, 10, 304, 28);
            field.Text = previous ?? "";
            field.AccessibleName = "你的昵称";
            Add(field, 18, 43, 304, 30);
            AddCancel(148, 91);
            var save = Theme.Button("保存并上线", true);
            Add(save, 226, 91, 96, 32);
            save.Enabled = Nickname.Length > 0;
            field.TextChanged += delegate { save.Enabled = Nickname.Length > 0; };
            save.DialogResult = DialogResult.OK;
            AcceptButton = save;
            Shown += delegate { field.Focus(); field.SelectAll(); };
        }
    }

    internal sealed class ConnectDialog : ChatDialog
    {
        private readonly RadioButton create = new RadioButton { Text = "本机作为主机" };
        private readonly RadioButton join = new RadioButton { Text = "连接其他主机" };
        private readonly Label field = Theme.Label("");
        private readonly TextBox address = new TextBox();
        private readonly TextBox nickname = new TextBox { MaxLength = 24 };
        private readonly Label error = Theme.Label("");
        private string remoteAddress;
        private string localPort;

        internal string Origin { get; private set; }
        internal string Nickname { get { return nickname.Text.Trim(); } }
        internal bool IsHost { get { return create.Checked; } }

        internal ConnectDialog(DesktopSettings saved) : base("连接局域网", 418, 237)
        {
            Uri prior;
            localPort = saved.Host && Uri.TryCreate(saved.Origin, UriKind.Absolute, out prior) ? prior.Port.ToString() : "8765";
            remoteAddress = !saved.Host ? (saved.Origin ?? "").Replace("http://", "") : "";
            nickname.Text = saved.Nickname ?? "";
            Add(create, 21, 15, 174, 30);
            Add(join, 192, 15, 179, 30);
            Add(field, 21, 59, 91, 27);
            Add(address, 118, 60, 277, 28);
            Add(Theme.Label("昵称"), 21, 101, 90, 27);
            Add(nickname, 118, 101, 277, 28);
            error.ForeColor = Theme.Red;
            Add(error, 21, 140, 374, 32);
            AddCancel(222, 184);
            var commit = Theme.Button("连接", true);
            Add(commit, 307, 184, 88, 32);
            AcceptButton = commit;
            create.Checked = saved.Host || String.IsNullOrWhiteSpace(saved.Origin);
            join.Checked = !create.Checked;
            SetMode(false);
            create.CheckedChanged += delegate { SetMode(true); };
            commit.Click += delegate
            {
                try
                {
                    if (Nickname.Length == 0) throw new ArgumentException("请输入昵称。");
                    int port;
                    if (IsHost && (!Int32.TryParse(address.Text, out port) || port < 1024 || port > 65535))
                        throw new ArgumentException("主机端口应在 1024–65535 之间。");
                    Origin = ChatApi.Normalize(IsHost ? "127.0.0.1:" + address.Text.Trim() : address.Text);
                    DialogResult = DialogResult.OK;
                }
                catch (ArgumentException problem) { error.ForeColor = Theme.Red; error.Text = problem.Message; }
            };
        }

        private void SetMode(bool retain)
        {
            if (retain)
            {
                if (IsHost) remoteAddress = address.Text;
                else localPort = address.Text;
            }
            field.Text = IsHost ? "监听端口" : "主机 IP 和端口";
            address.Text = IsHost ? localPort : remoteAddress;
            error.Text = IsHost ? "其他设备可使用主机窗口里显示的连接地址。" : "例如 192.168.1.23:8765。";
            error.ForeColor = Theme.Muted;
        }
    }

    internal sealed class TopicDialog : ChatDialog
    {
        internal long SelectedId { get; private set; }
        internal string NewTopic { get; private set; }

        internal TopicDialog(Person peer, Room[] threads) : base("与 " + peer.name + " 聊天", 416, 280)
        {
            var items = new ListBox { BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, DisplayMember = "Label" };
            foreach (var thread in threads)
            {
                var caption = String.IsNullOrEmpty(thread.name) ? "私聊" : thread.name;
                if (thread.unread > 0) caption += "  ·  " + thread.unread + " 条未读";
                items.Items.Add(new Choice { Id = thread.id, Label = caption });
            }
            Add(Theme.Label(threads.Length > 0 ? "已有对话" : "还没有私聊，可以先新建一个话题。", true), 20, 13, 375, 24);
            Add(items, 20, 43, 376, 92);
            var open = Theme.Button("打开会话");
            open.Enabled = false;
            Add(open, 302, 145, 94, 30);
            items.SelectedIndexChanged += delegate { open.Enabled = items.SelectedItem != null; };
            Action choose = delegate
            {
                var selected = items.SelectedItem as Choice;
                if (selected == null) return;
                SelectedId = selected.Id;
                DialogResult = DialogResult.OK;
            };
            open.Click += delegate { choose(); };
            items.DoubleClick += delegate { choose(); };
            Add(Theme.Label("新话题"), 20, 195, 65, 28);
            var title = new TextBox { MaxLength = 36 };
            Add(title, 88, 196, 308, 29);
            AddCancel(222, 234);
            var make = Theme.Button("新建", true);
            make.Enabled = false;
            Add(make, 302, 234, 94, 32);
            title.TextChanged += delegate { make.Enabled = !String.IsNullOrWhiteSpace(title.Text); };
            make.Click += delegate { NewTopic = title.Text.Trim(); DialogResult = DialogResult.OK; };
            AcceptButton = make;
            ActiveControl = title;
        }
    }

    internal sealed class GroupDialog : ChatDialog
    {
        private readonly TextBox title = new TextBox { MaxLength = 36 };
        private readonly CheckedListBox list = new CheckedListBox { CheckOnClick = true, DisplayMember = "Label", IntegralHeight = false };
        internal string GroupTitle { get { return title.Text.Trim(); } }
        internal long[] People { get { return list.CheckedItems.Cast<Choice>().Select(item => item.Id).ToArray(); } }

        internal GroupDialog(Person[] people, string inviteAddress) : base("新建群聊", 416, 324)
        {
            Add(Theme.Label("群聊名称"), 20, 17, 81, 29);
            Add(title, 107, 18, 289, 29);
            Add(Theme.Label("选择成员", true), 20, 56, 376, 27);
            Add(list, 20, 87, 376, 178);
            foreach (var person in people) list.Items.Add(new Choice { Id = person.id, Label = person.name + "  ·  " + LanAddress.Display(person.ip, inviteAddress) });
            AddCancel(210, 278);
            var create = Theme.Button("创建群聊", true);
            Add(create, 295, 278, 101, 32);
            create.Click += delegate
            {
                if (GroupTitle.Length > 0 && People.Length > 0 && People.Length <= 99) DialogResult = DialogResult.OK;
                else AppPaths.ShowProblem("请填写群聊名称，并选择 1–99 位成员。");
            };
            AcceptButton = create;
        }
    }

    internal sealed class Choice
    {
        public long Id { get; set; }
        public string Label { get; set; }
        public override string ToString() { return Label; }
    }
}
