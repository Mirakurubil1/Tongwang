using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Bingliao
{
    internal sealed class UnreadTracker
    {
        private readonly Dictionary<long, long> recent = new Dictionary<long, long>();
        private bool observed;

        internal Room[] Observe(Room[] rooms, long beingRead)
        {
            var fresh = new List<Room>();
            foreach (var room in rooms)
            {
                long high = room.last_incoming_id ?? room.unread;
                long previous;
                recent.TryGetValue(room.id, out previous);
                if (observed && room.id != beingRead && room.unread > 0 && high > previous) fresh.Add(room);
                recent[room.id] = high;
            }
            observed = true;
            return fresh.ToArray();
        }

        internal void Reset()
        {
            recent.Clear();
            observed = false;
        }
    }

    internal sealed partial class DesktopWindow
    {
        private readonly DesktopSettings saved = DesktopSettings.Load();
        private readonly HostProcess host = new HostProcess();
        private readonly LocalNode node = new LocalNode();
        private readonly UnreadTracker unread = new UnreadTracker();
        private readonly Dictionary<long, DraftText> drafts = new Dictionary<long, DraftText>();
        private readonly List<ChatMessage> MessageList = new List<ChatMessage>();
        private ChatApi api;
        private ChatApi refreshing;
        private ChatState snapshot;
        private PeopleDialog peopleDialog;
        private string origin;
        private bool localHost;
        private bool onMesh;
        private bool connecting;
        private bool busy;
        private bool healthy;
        private bool roomLoaded;
        private bool hasOlder;
        private bool loadingOlder;
        private bool changingDraft;
        private bool markingRead;
        private bool openingImage;
        private long activeRoom;
        private long clearedThrough;
        private long readThrough;
        private int roomVersion;

        private Person[] People { get { return snapshot == null ? new Person[0] : (snapshot.people ?? new Person[0]); } }
        private Room[] Rooms { get { return snapshot == null ? new Room[0] : (snapshot.rooms ?? new Room[0]); } }
        private Room SelectedRoom { get { return Rooms.FirstOrDefault(room => room.id == activeRoom); } }
        private string InviteAddress { get { return snapshot == null ? null : LanAddress.Shareable(origin, snapshot.entry); } }

        private Person Peer(Room room)
        {
            if (room == null || room.kind != "direct" || room.members == null) return null;
            return People.FirstOrDefault(person => room.members.Contains(person.id));
        }

        private string DisplayRoom(Room room)
        {
            if (room.kind == "group") return room.name;
            var other = Peer(room);
            return String.IsNullOrEmpty(room.name) ? (other == null ? "私聊" : other.name) : room.name;
        }

        private string PreviewRoom(Room room)
        {
            var other = Peer(room);
            string message = room.file_name != null ? "文件 · " + room.file_name : room.body;
            string preview = String.IsNullOrWhiteSpace(message) ? "暂无消息" : message.Replace('\r', ' ').Replace('\n', ' ');
            return other != null && !String.IsNullOrEmpty(room.name) ? other.name + " · " + preview : preview;
        }

        private async Task ChangeConnectionAsync()
        {
            if (connecting || busy) return;
            using (var dialog = new ConnectDialog(saved))
            {
                if (OpenDialog(() => dialog.ShowDialog(this)) == DialogResult.OK)
                    await ConnectAsync(dialog.Origin, dialog.Nickname, dialog.IsHost);
            }
        }

        private async Task ConnectLocalAsync(bool editName)
        {
            if (connecting || busy) return;
            connecting = true;
            connection.Text = "正在加入局域网…";
            UpdateControls();
            ChatApi candidate = null;
            try
            {
                string previousIdentity = String.IsNullOrEmpty(saved.Origin) ? null : saved.GetToken(saved.Origin);
                var ready = await node.StartAsync(previousIdentity);
                if (IsDisposed) { node.Dispose(); return; }
                var destination = "http://127.0.0.1:" + ready.port;
                candidate = new ChatApi(destination, ready.token);
                string name = null;
                try { name = (await candidate.StateAsync(0, 0, 0)).me.name; }
                catch (ChatApiError error) { if (error.Status != 401) throw; }
                if (editName || String.IsNullOrWhiteSpace(name))
                {
                    using (var dialog = new NicknameDialog(name ?? saved.Nickname))
                    {
                        if (OpenDialog(() => dialog.ShowDialog(this)) != DialogResult.OK)
                        {
                            connection.Text = name == null ? "请先设置昵称" : name;
                            return;
                        }
                        name = dialog.Nickname;
                    }
                    string previous = saved.Host && !String.IsNullOrEmpty(saved.Origin) ? saved.GetToken(saved.Origin) : null;
                    await candidate.SetLocalNameAsync(name, previous);
                }
                if (IsDisposed) return;
                host.Dispose();
                Adopt(candidate, destination, true, false);
                if (node.CliWarning != null) ShowNote("CLI 注册遇到问题：" + node.CliWarning, true);
                candidate = null;
            }
            catch (Exception error)
            {
                if (!IsDisposed) { connection.Text = "加入失败"; ShowNote(Problem(error), true); }
            }
            finally
            {
                if (candidate != null) candidate.Dispose();
                connecting = false;
                if (!IsDisposed) UpdateControls();
            }
            if (!IsDisposed && api != null) await RefreshAsync();
        }

        private void Adopt(ChatApi candidate, string destination, bool mesh, bool asHost)
        {
            if (api != null) api.Dispose();
            api = candidate;
            origin = destination;
            onMesh = mesh;
            localHost = asHost;
            healthy = true;
            unread.Reset();
            notificationRoom = 0;
            SetTabUnread(0);
            snapshot = null;
            expandedFolders.Clear();
            drafts.Clear();
            SelectRoom(0, false);
        }

        private async Task ConnectAsync(string destination, string nickname, bool asHost)
        {
            if (connecting || busy) return;
            ChatApi candidate = null;
            bool hostedBefore = host.Running;
            connecting = true;
            connection.Text = "正在连接…";
            UpdateControls();
            try
            {
                destination = ChatApi.Normalize(destination);
                if (asHost) await host.StartAsync(new Uri(destination).Port);
                if (IsDisposed) return;
                candidate = new ChatApi(destination, saved.GetToken(destination));
                await candidate.ConnectAsync(nickname);
                if (IsDisposed) return;

                Adopt(candidate, destination, false, asHost);
                candidate = null;
                if (!asHost) host.Dispose();
                try { saved.Save(origin, nickname, localHost, api.Token); }
                catch (IOException) { ShowNote("已连接，这次的身份无法保存。", true); }
                catch (UnauthorizedAccessException) { ShowNote("已连接，这次的身份无法保存。", true); }
                catch (System.Security.Cryptography.CryptographicException) { ShowNote("已连接，这次的身份无法保存。", true); }
            }
            catch (Exception error)
            {
                if (!hostedBefore && asHost) host.Dispose();
                if (!IsDisposed)
                {
                    connection.Text = api == null ? "未连接 · " + Problem(error) : "切换失败 · " + Problem(error);
                    ShowNote(Problem(error), true);
                }
            }
            finally
            {
                if (candidate != null) candidate.Dispose();
                connecting = false;
                if (!IsDisposed) UpdateControls();
            }
            if (!IsDisposed && api != null) await RefreshAsync();
        }

        private async Task RefreshAsync()
        {
            var current = api;
            if (current == null || connecting || current == refreshing || IsDisposed) return;
            refreshing = current;
            int version = roomVersion;
            long roomId = activeRoom;
            long after = MessageList.Count == 0 ? 0 : MessageList[MessageList.Count - 1].id;
            bool moreDeltas = false;
            try
            {
                var incoming = await current.StateAsync(roomId, after, 0);
                if (api != current || IsDisposed || connecting) return;
                snapshot = incoming;
                if (peopleDialog != null) peopleDialog.SetPeople(People);
                healthy = true;
                connection.Text = onMesh ? (incoming.me.name + (incoming.network_ready ? "  ·  局域网在线" : "  ·  等待局域网")) :
                    localHost ? (InviteAddress ?? "旧版主机") : (incoming.me.name + "  ·  " + origin.Replace("http://", ""));
                tooltip.SetToolTip(connection, onMesh ? incoming.network_error : origin);
                var currentRoom = SelectedRoom;
                NotifyRooms(unread.Observe(Rooms, Viewing ? activeRoom : 0));
                SetTabUnread(Rooms.Sum(room => room.unread));

                if (roomId != 0 && version == roomVersion)
                {
                    if (currentRoom == null || incoming.messages == null)
                        SelectRoom(0, false);
                    else if (roomLoaded && currentRoom.cleared_to != clearedThrough && after > 0)
                    {
                        ResetTimeline();
                        moreDeltas = true;
                    }
                    else
                    {
                        bool newTimeline = !roomLoaded;
                        roomLoaded = true;
                        clearedThrough = currentRoom.cleared_to;
                        if (after == 0) hasOlder = incoming.more;
                        var added = incoming.messages.Where(item => item.id > after).ToArray();
                        MessageList.AddRange(added);
                        if (newTimeline || added.Length > 0)
                            ShowMessages(!newTimeline, newTimeline ? MessageList.Count : added.Length);
                        moreDeltas = after > 0 && incoming.more;
                    }
                }
                UpdateControls();
                RebuildNavigation();
                TryMarkRead();
                QueueImagePreviews();
            }
            catch (Exception error)
            {
                if (api != current || IsDisposed) return;
                healthy = false;
                connection.Text = error is ChatApiError && ((ChatApiError)error).Status == 401
                    ? "身份已失效，请重新连接。" : "连接中断 · 正在重试";
                UpdateControls();
            }
            finally { if (refreshing == current) refreshing = null; }
            if (!IsDisposed && (moreDeltas || version != roomVersion) && api == current)
                BeginInvoke((Action)(async delegate { await RefreshAsync(); }));
        }

        private void SelectRoom(long roomId, bool reveal)
        {
            if (reveal || roomId == 0) roomToReveal = roomId;
            bool changed = roomId != activeRoom || roomId == 0;
            if (changed)
            {
                activeRoom = roomId;
                roomVersion++;
                readThrough = 0;
                ResetTimeline();
                changingDraft = true;
                DraftText existing;
                draft.Text = drafts.TryGetValue(roomId, out existing) ? existing.Body : "";
                draft.SelectionStart = draft.TextLength;
                changingDraft = false;
                ShowNote(null);
                UpdateControls();
            }
            if (reveal && search.TextLength > 0) search.Clear();
            if (changed || reveal) RebuildNavigation();
            if (roomId > 0 && IsHandleCreated) BeginInvoke((Action)(async delegate { await RefreshAsync(); }));
        }

        private void ResetTimeline()
        {
            MessageList.Clear();
            roomLoaded = false;
            clearedThrough = 0;
            hasOlder = false;
            ShowMessages(false, 0);
        }

        private void UpdateControls()
        {
            var room = SelectedRoom;
            var other = Peer(room);
            bool available = api != null && healthy && !connecting;
            bool writable = available && room != null && roomLoaded && !busy;
            skillButton.Enabled = node.Root != null;
            bool hasReference = room != null && !String.IsNullOrEmpty(room.ai_ref);
            copyRoom.Visible = aiToggle.Visible = hasReference;
            if (!hasReference && aiExpanded) ShowAiDetails(false);
            aiRoom.Text = hasReference ? DisplayRoom(room) : "";
            aiIdentity.Text = hasReference ? snapshot.me.name : "";
            string reference = hasReference ? room.ai_ref : "";
            if (aiReference.Text != reference) aiReference.Text = reference;
            roomMore.Visible = room != null;
            connectButton.Enabled = !busy && !connecting;
            startButton.Enabled = available && !busy;
            deleteButton.Visible = room != null;
            deleteButton.Enabled = writable;
            topicButton.Visible = other != null;
            topicButton.Enabled = writable;
            attachButton.Enabled = writable;
            draft.Enabled = room != null && roomLoaded;
            sendButton.Enabled = writable && !String.IsNullOrWhiteSpace(draft.Text);
            older.Enabled = available && !loadingOlder;
            roomTitle.Text = room == null ? "选择会话" : DisplayRoom(room);
            roomCaption.Text = room == null ? "" : other == null ? (room.members == null ? "群聊" : room.members.Length + " 位成员 · 群聊")
                : ((String.IsNullOrEmpty(room.name) ? "私聊" : other.name) + "  ·  " + LanAddress.Display(other.ip, InviteAddress) + (other.online ? "  ·  在线" : "  ·  离线"));
            placeholder.Text = api == null ? "设置昵称后，并聊会自动发现局域网里的人员。"
                : activeRoom == 0 ? "从左侧选择会话，或点「发起会话」开始聊天。"
                : roomLoaded ? "还没有消息，打个招呼吧。" : "正在读取会话…";
        }

        private void ShowNote(string value, bool error = false)
        {
            operationNote.Text = value ?? "Enter 发送 · Shift + Enter 换行";
            operationNote.ForeColor = error ? Theme.Red : Theme.Muted;
        }

        private void DraftChanged()
        {
            if (changingDraft) return;
            if (activeRoom > 0) drafts[activeRoom] = new DraftText(draft.Text);
            if (!busy) ShowNote(null);
            UpdateControls();
        }

        private async Task WorkAsync(Func<ChatApi, Task> operation, string progress = null)
        {
            if (busy || connecting || api == null || !healthy) return;
            busy = true;
            if (progress != null) ShowNote(progress);
            UpdateControls();
            try { await operation(api); }
            catch (Exception error) { if (!IsDisposed) ShowNote(Problem(error), true); }
            finally
            {
                busy = false;
                if (!IsDisposed) UpdateControls();
            }
            if (!IsDisposed) await RefreshAsync();
        }

        private DialogResult ShowPeopleDialog(PeopleDialog dialog)
        {
            peopleDialog = dialog;
            try { dialog.SetPeople(People); return OpenDialog(() => dialog.ShowDialog(this)); }
            finally { peopleDialog = null; }
        }

        private async Task StartRoomAsync(Person person)
        {
            if (!healthy || connecting || busy || snapshot == null) return;
            using (var dialog = new StartRoomDialog(person, Rooms, snapshot.me.name))
            {
                if (ShowPeopleDialog(dialog) != DialogResult.OK) return;
                await WorkAsync(async current =>
                {
                    long id = dialog.IsGroup
                        ? await current.MakeGroupAsync(dialog.GroupName, dialog.MemberIds)
                        : await current.OpenDirectAsync(dialog.PersonId, dialog.TopicName);
                    SelectRoom(id, true);
                });
            }
        }

        private async Task SendDraftAsync()
        {
            long roomId = activeRoom;
            DraftText text;
            if (!roomLoaded || !drafts.TryGetValue(roomId, out text) || String.IsNullOrWhiteSpace(text.Body)) return;
            await WorkAsync(async current =>
            {
                await current.SendAsync(roomId, text.Body, text.Nonce);
                DraftText later;
                if (drafts.TryGetValue(roomId, out later) && later == text)
                {
                    drafts.Remove(roomId);
                    if (activeRoom == roomId) { changingDraft = true; draft.Clear(); changingDraft = false; }
                }
                if (activeRoom == roomId) { ScrollBottom(); ShowNote(null); }
            }, "正在发送…");
        }

        private async Task AttachAsync()
        {
            if (!roomLoaded || activeRoom == 0 || busy || !healthy) return;
            string filename;
            long roomId = activeRoom;
            using (var picker = new OpenFileDialog { Title = "发送文件", CheckFileExists = true })
            {
                if (OpenDialog(() => picker.ShowDialog(this)) != DialogResult.OK) return;
                filename = picker.FileName;
            }
            await WorkAsync(async current =>
            {
                await current.UploadAsync(roomId, filename);
                ShowNote("文件已发送。");
                if (activeRoom == roomId) ScrollBottom();
            }, "正在传输 " + Path.GetFileName(filename) + "…");
        }

        private async Task OpenImageAsync(ChatMessage message)
        {
            if (openingImage || busy || !healthy || api == null) return;
            var current = api;
            int version = roomVersion;
            openingImage = true;
            ShowNote("正在打开图片…");
            try
            {
                using (var image = await ImageAttachment.LoadAsync(current, message.id, ImageAttachment.ViewerSize, CancellationToken.None))
                {
                    if (IsDisposed || api != current || version != roomVersion) return;
                    ShowNote(null);
                    using (var preview = new ImagePreviewDialog(message.file_name, image, Screen.FromControl(this).WorkingArea.Size))
                    {
                        if (OpenDialog(() => preview.ShowDialog(this)) == DialogResult.OK)
                            await DownloadAsync(message);
                    }
                }
            }
            catch (Exception)
            {
                if (!IsDisposed && api == current && version == roomVersion)
                    ShowNote("图片预览失败，可点文件名下载原图。", true);
            }
            finally { openingImage = false; }
        }

        private async Task DownloadAsync(ChatMessage message)
        {
            if (busy || !healthy) return;
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            string name = new string(message.file_name.Select(letter => invalid.Contains(letter) ? '_' : letter).ToArray()).TrimEnd(' ', '.');
            if (String.IsNullOrEmpty(name)) name = "附件";
            string filename;
            using (var picker = new SaveFileDialog { Title = "保存附件", FileName = name, OverwritePrompt = true })
            {
                if (OpenDialog(() => picker.ShowDialog(this)) != DialogResult.OK) return;
                filename = picker.FileName;
            }
            await WorkAsync(async current =>
            {
                await current.DownloadAsync(message.id, filename);
                ShowNote("文件已保存。");
            }, "正在保存附件…");
        }

        private async Task DeleteRoomAsync()
        {
            var room = SelectedRoom;
            if (room == null || busy || !healthy) return;
            var result = OpenDialog(() => MessageBox.Show(this, "清除你这边「" + DisplayRoom(room) + "」的会话和历史？收到新消息时，会话会重新出现。",
                "删除会话", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2));
            if (result != DialogResult.OK) return;
            await WorkAsync(async current =>
            {
                await current.DeleteAsync(room.id);
                drafts.Remove(room.id);
                if (snapshot != null) snapshot.rooms = Rooms.Where(item => item.id != room.id).ToArray();
                if (room.id == activeRoom) SelectRoom(0, false);
                ShowNote("会话已删除。");
            });
        }

        private async Task ReadOlderAsync()
        {
            var current = api;
            if (current == null || loadingOlder || !hasOlder || MessageList.Count == 0) return;
            int version = roomVersion;
            long before = MessageList[0].id;
            loadingOlder = true;
            UpdateControls();
            try
            {
                var olderPage = await current.StateAsync(activeRoom, 0, before);
                if (api != current || version != roomVersion || IsDisposed || olderPage.messages == null || MessageList.Count == 0 || MessageList[0].id != before) return;
                int previousHeight = timeline.DisplayRectangle.Height;
                int previousY = -timeline.AutoScrollPosition.Y;
                MessageList.InsertRange(0, olderPage.messages);
                hasOlder = olderPage.more;
                ShowMessages(false, MessageList.Count);
                timeline.AutoScrollPosition = new Point(0, Math.Max(0, previousY + timeline.DisplayRectangle.Height - previousHeight));
            }
            catch (Exception error) { if (!IsDisposed) ShowNote(Problem(error), true); }
            finally { loadingOlder = false; if (!IsDisposed) UpdateControls(); }
        }

        private async void TryMarkRead()
        {
            var current = api;
            var room = SelectedRoom;
            if (current == null || markingRead || !healthy || !Viewing || room == null || room.unread == 0 || MessageList.Count == 0) return;
            long last = MessageList[MessageList.Count - 1].id;
            if (last <= readThrough) return;
            markingRead = true;
            try
            {
                await current.ReadAsync(room.id, last);
                if (api == current && activeRoom == room.id) readThrough = last;
            }
            catch (HttpRequestException) { }
            catch (ChatApiError) { }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally { markingRead = false; }
        }

        private void ReleaseConnection()
        {
            var current = api;
            api = null;
            if (current != null) current.Dispose();
            host.Dispose();
            node.Dispose();
        }

        private static string Problem(Exception error)
        {
            if (error is HttpRequestException || error is OperationCanceledException) return "无法连接主机，请检查局域网地址和服务状态。";
            return error.Message;
        }

        private sealed class DraftText
        {
            internal readonly string Body;
            internal readonly string Nonce = Guid.NewGuid().ToString("N");
            internal DraftText(string body) { Body = body; }
        }
    }
}
