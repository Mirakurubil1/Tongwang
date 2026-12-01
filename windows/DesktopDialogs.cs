using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Tongwang
{
    internal static class Theme
    {
        internal static readonly Color Canvas = Color.FromArgb(248, 248, 252);
        internal static readonly Color Ink = Color.FromArgb(40, 38, 55);
        internal static readonly Color Muted = Color.FromArgb(99, 96, 117);
        internal static readonly Color Line = Color.FromArgb(226, 224, 235);
        internal static readonly Color Accent = Color.FromArgb(77, 59, 130);
        internal static readonly Color Action = Color.FromArgb(227, 220, 255);
        internal static readonly Color Pale = Color.FromArgb(240, 237, 250);
        internal static readonly Color Red = Color.FromArgb(168, 56, 58);

        internal static Button Button(string text, bool primary = false)
        {
            return new RoundedButton { Text = text, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                BackColor = primary ? Action : Color.White, ForeColor = primary ? Accent : Ink, Cursor = Cursors.Hand };
        }

        internal static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int size = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            if (size < 2) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.Left, bounds.Top, size, size, 180, 90);
            path.AddArc(bounds.Right - size, bounds.Top, size, size, 270, 90);
            path.AddArc(bounds.Right - size, bounds.Bottom - size, size, size, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - size, size, size, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static Label Label(string text, bool muted = false)
        {
            return new Label { Text = text, ForeColor = muted ? Muted : Ink, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true, UseMnemonic = false };
        }
    }

    internal sealed class RoundedButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 3 || Height < 3) return;
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            bool hover = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
            Color fill = !Enabled ? Theme.Canvas : !hover ? BackColor : BackColor == Theme.Action ? Color.FromArgb(215, 205, 249) : Theme.Pale;
            e.Graphics.Clear(Parent == null ? Color.White : Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Rounded(box, 7))
            using (var brush = new SolidBrush(fill))
            using (var border = new Pen(Focused && ShowFocusCues ? Theme.Accent : Theme.Line))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.DrawPath(border, path);
            }
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            flags |= TextAlign == ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
            box.Inflate(-5, 0);
            TextRenderer.DrawText(e.Graphics, Text, Font, box, Enabled ? ForeColor : Theme.Muted, flags);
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

    internal abstract class PeopleDialog : ChatDialog
    {
        protected Person[] Known = new Person[0];

        protected PeopleDialog(string title, int width, int height) : base(title, width, height) { }

        internal void SetPeople(Person[] people)
        {
            var ordered = people.OrderByDescending(p => p.online).ThenBy(p => p.name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.id).ToArray();
            if (ordered.Length == Known.Length && ordered.Zip(Known, (a, b) =>
                a.id == b.id && a.name == b.name && a.online == b.online && a.ip == b.ip).All(equal => equal)) return;
            Known = ordered;
            PeopleChanged();
        }

        protected abstract void PeopleChanged();

        protected static bool Matches(Person person, string query)
        {
            return (person.name + " " + person.ip).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        protected void FormatPeople(ListControl list)
        {
            list.FormattingEnabled = true;
            list.Format += delegate(object sender, ListControlConvertEventArgs e)
            {
                var person = e.ListItem as Person;
                if (person == null) return;
                e.Value = person.name + "  ·  " + PersonDetail(person);
            };
        }

        protected string PersonDetail(Person person)
        {
            string details = (person.online ? "在线" : "离线") + "  ·  " + person.ip;
            return Known.Any(p => p.id != person.id && p.name == person.name && p.ip == person.ip)
                ? details + "  ·  #" + person.id : details;
        }
    }

    internal sealed class FindPersonDialog : PeopleDialog
    {
        private readonly SearchBox query = new SearchBox();
        private readonly ListBox matches = new ListBox { IntegralHeight = false, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 48 };
        private readonly Label hint = Theme.Label("", true);
        private readonly Button start = Theme.Button("发起私聊", true);
        internal Person SelectedPerson { get { return matches.SelectedItem as Person; } }

        internal FindPersonDialog() : base("找人", 424, 376)
        {
            Add(Theme.Label("局域网在线人员"), 20, 14, 384, 24);
            query.SetHint("按昵称或 IP 筛选");
            query.AccessibleName = "按昵称或 IP 筛选";
            Add(query, 20, 43, 384, 29);
            matches.AccessibleName = "局域网在线人员";
            FormatPeople(matches);
            matches.DrawItem += DrawPerson;
            Add(matches, 20, 82, 384, 240);
            hint.TextAlign = ContentAlignment.MiddleCenter;
            Add(hint, 20, 82, 384, 240);
            AddCancel(219, 330);
            Add(start, 302, 330, 102, 32);
            start.DialogResult = DialogResult.OK;
            AcceptButton = start;
            query.TextChanged += delegate { RefreshMatches(true); };
            matches.SelectedIndexChanged += delegate { start.Enabled = SelectedPerson != null; };
            matches.DoubleClick += delegate { if (start.Enabled) start.PerformClick(); };
            Shown += delegate { query.Focus(); };
            PeopleChanged();
        }

        private void DrawPerson(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= matches.Items.Count) return;
            var person = (Person)matches.Items[e.Index];
            var box = e.Bounds;
            bool chosen = (e.State & DrawItemState.Selected) != 0;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillRectangle(Brushes.White, box);
            using (var path = Theme.Rounded(new Rectangle(box.X + 1, box.Y + 1, box.Width - 3, box.Height - 3), 7))
            using (var fill = new SolidBrush(chosen ? Theme.Pale : Color.White))
            using (var edge = new Pen(chosen ? Theme.Action : Theme.Line))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(edge, path);
            }
            var avatar = new Rectangle(box.X + 10, box.Y + 8, 31, 31);
            using (var brush = new SolidBrush(Theme.Action)) e.Graphics.FillEllipse(brush, avatar);
            string initial = String.IsNullOrEmpty(person.name) ? "·" : System.Globalization.StringInfo.GetNextTextElement(person.name);
            var line = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(e.Graphics, initial, Font, avatar, Theme.Accent, line | TextFormatFlags.HorizontalCenter);
            var text = new Rectangle(box.X + 49, box.Y + 3, box.Width - 60, 22);
            TextRenderer.DrawText(e.Graphics, person.name, Font, text, Theme.Ink, line);
            text.Y += 19;
            TextRenderer.DrawText(e.Graphics, PersonDetail(person), Font, text, Theme.Muted, line);
            if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
        }

        protected override void PeopleChanged()
        {
            RefreshMatches(false);
        }

        private void RefreshMatches(bool filterChanged)
        {
            string filter = query.Text.Trim();
            var people = Known.Where(p => p.online && Matches(p, filter)).ToArray();
            var selected = SelectedPerson;
            int index = Array.FindIndex(people, p => selected != null && p.id == selected.id);
            if (index < 0 && people.Length > 0 && (filterChanged || matches.Items.Count == 0)) index = 0;
            int top = matches.Items.Count == 0 ? 0 : matches.TopIndex;
            matches.BeginUpdate();
            try
            {
                matches.Items.Clear();
                matches.Items.AddRange(people);
                matches.SelectedIndex = index;
                if (!filterChanged && people.Length > 0) matches.TopIndex = Math.Min(Math.Max(0, top), people.Length - 1);
            }
            finally { matches.EndUpdate(); }
            hint.Text = filter.Length == 0 ? "当前局域网没有其他人在线。" : "没有匹配的在线人员。";
            hint.Visible = people.Length == 0;
            matches.Visible = people.Length > 0;
            start.Enabled = SelectedPerson != null;
        }
    }

    internal sealed class StartRoomDialog : PeopleDialog
    {
        private readonly Button directTab = Theme.Button("私聊");
        private readonly Button groupTab = Theme.Button("群聊");
        private readonly Panel direct = new Panel();
        private readonly Panel group = new Panel();
        private readonly ComboBox recipient = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox topic = new ComboBox { MaxLength = 36 };
        private readonly TextBox groupTitle = new TextBox { MaxLength = 36 };
        private readonly SearchBox query = new SearchBox();
        private readonly CheckedListBox results = new CheckedListBox { CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.None };
        private readonly FlowLayoutPanel chips = new FlowLayoutPanel { AutoScroll = true, WrapContents = true };
        private readonly Label memberNote = Theme.Label("", true);
        private readonly Label directHint = Theme.Label("", true);
        private readonly Button submit = Theme.Button("打开私聊", true);
        private readonly HashSet<long> selected = new HashSet<long>();
        private readonly Room[] rooms;
        private readonly string myName;
        private long initialId;
        private bool updating;
        internal bool IsGroup { get; private set; }
        internal long PersonId { get { var p = recipient.SelectedItem as Person; return p == null ? 0 : p.id; } }
        internal string TopicName { get { return topic.Text.Trim(); } }
        internal string GroupName { get { return groupTitle.Text.Trim(); } }
        internal long[] MemberIds { get { return selected.ToArray(); } }

        internal StartRoomDialog(Person person, Room[] rooms, string myName) : base("发起会话", 436, 295)
        {
            initialId = person == null ? 0 : person.id;
            this.rooms = rooms;
            this.myName = myName;
            Add(directTab, 20, 18, 196, 34);
            Add(groupTab, 220, 18, 196, 34);
            Add(direct, 20, 65, 396, 180);
            Add(group, 20, 65, 396, 298);
            Place(direct, Theme.Label("聊天对象"), 0, 0, 396, 23);
            recipient.AccessibleName = "聊天对象";
            FormatPeople(recipient);
            Place(direct, recipient, 0, 28, 396, 30);
            Place(direct, Theme.Label("话题名称（选填）"), 0, 72, 396, 24);
            topic.AccessibleName = "话题名称";
            Place(direct, topic, 0, 102, 396, 30);
            Place(direct, directHint, 0, 139, 396, 26);
            Place(group, Theme.Label("群聊名称"), 0, 0, 396, 23);
            groupTitle.AccessibleName = "群聊名称";
            Place(group, groupTitle, 0, 28, 396, 30);
            Place(group, Theme.Label("添加成员"), 0, 65, 396, 24);
            query.SetHint("搜索昵称");
            Place(group, query, 0, 96, 396, 28);
            results.AccessibleName = "匹配成员";
            FormatPeople(results);
            Place(group, results, 0, 129, 396, 70);
            chips.AccessibleName = "已选成员";
            Place(group, chips, 0, 130, 396, 43);
            Place(group, memberNote, 0, 178, 396, 26);

            var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Color.White };
            var cancel = Theme.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;
            Place(footer, cancel, 221, 8, 75, 33);
            Place(footer, submit, 306, 8, 110, 33);
            Controls.Add(footer);
            footer.BringToFront();
            submit.DialogResult = DialogResult.OK;
            AcceptButton = submit;
            directTab.Click += delegate { SetMode(false); };
            groupTab.Click += delegate { SetMode(true); };
            recipient.SelectedIndexChanged += delegate { if (!updating) { UpdateTopics(); UpdateSubmit(); } };
            groupTitle.TextChanged += delegate { UpdateSubmit(); };
            query.TextChanged += delegate { RefreshResults(); };
            results.ItemCheck += ToggleMember;
            SetMode(false);
            Shown += delegate { if (PersonId == 0) recipient.Focus(); else topic.Focus(); };
        }

        private static void Place(Control parent, Control control, int x, int y, int width, int height)
        {
            control.SetBounds(x, y, width, height);
            parent.Controls.Add(control);
        }

        private void SetMode(bool groupMode)
        {
            IsGroup = groupMode;
            direct.Visible = !groupMode;
            group.Visible = groupMode;
            directTab.BackColor = groupMode ? Color.White : Theme.Action;
            groupTab.BackColor = groupMode ? Theme.Action : Color.White;
            submit.Text = groupMode ? "创建群聊" : "打开私聊";
            RefreshResults();
            UpdateSubmit();
            if (groupMode) groupTitle.Focus();
        }

        protected override void PeopleChanged()
        {
            long id = PersonId == 0 ? initialId : PersonId;
            string typed = topic.Text;
            updating = true;
            try
            {
                recipient.Items.Clear();
                recipient.Items.AddRange(Known);
                recipient.SelectedIndex = Array.FindIndex(Known, p => p.id == id);
                if (PersonId != 0) initialId = 0;
                selected.RemoveWhere(value => !Known.Any(p => p.id == value));
                UpdateTopics();
                if (PersonId == id) topic.Text = typed;
            }
            finally { updating = false; }
            RefreshResults();
            UpdateSubmit();
        }

        private void UpdateTopics()
        {
            topic.Items.Clear();
            var names = rooms.Where(r => r.kind == "direct" && r.members != null && r.members.Contains(PersonId) && !String.IsNullOrEmpty(r.name))
                .Select(r => r.name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
            topic.Items.AddRange(names);
            topic.Text = "";
        }

        private void RefreshResults()
        {
            string filter = query.Text.Trim();
            var matches = filter.Length == 0 ? new Person[0] : Known.Where(p => Matches(p, filter)).ToArray();
            updating = true;
            results.BeginUpdate();
            try
            {
                results.Items.Clear();
                foreach (var p in matches) results.Items.Add(p, selected.Contains(p.id));
            }
            finally { results.EndUpdate(); updating = false; }
            results.Visible = matches.Length > 0;
            chips.Top = matches.Length > 0 ? 201 : 130;
            memberNote.Top = chips.Bottom + 2;
            memberNote.Text = query.Text.Trim().Length > 0 && matches.Length == 0 ? "没有匹配的成员" : myName + "（我）将自动加入。";
            ClientSize = new Size(436, IsGroup ? memberNote.Bottom + group.Top + 59 : 295);
            RefreshChips();
        }

        private void ToggleMember(object sender, ItemCheckEventArgs e)
        {
            if (updating) return;
            var person = (Person)results.Items[e.Index];
            if (e.NewValue == CheckState.Checked)
            {
                if (selected.Count >= 99) { e.NewValue = CheckState.Unchecked; memberNote.Text = "最多可选择 99 位成员。"; return; }
                selected.Add(person.id);
            }
            else selected.Remove(person.id);
            RefreshChips();
            UpdateSubmit();
        }

        private void RefreshChips()
        {
            chips.SuspendLayout();
            try
            {
                foreach (Control item in chips.Controls.Cast<Control>().ToArray()) item.Dispose();
                foreach (var person in Known.Where(p => selected.Contains(p.id)))
                {
                    var remove = Theme.Button(person.name + "  ×");
                    remove.AccessibleName = "移除 " + person.name;
                    remove.BackColor = Theme.Pale;
                    remove.Height = 27;
                    remove.Width = Math.Min(155, Math.Max(60, TextRenderer.MeasureText(remove.Text, Font).Width + 16));
                    long id = person.id;
                    remove.Click += delegate { selected.Remove(id); RefreshResults(); UpdateSubmit(); };
                    chips.Controls.Add(remove);
                }
            }
            finally { chips.ResumeLayout(); }
        }

        private void UpdateSubmit()
        {
            directHint.Text = Known.Length == 0 ? "还没有发现其他人员。" : "话题留空进入默认私聊，也可以选择已有话题。";
            submit.Enabled = IsGroup ? GroupName.Length > 0 && selected.Count > 0 : PersonId > 0;
        }
    }
}
