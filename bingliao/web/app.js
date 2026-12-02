"use strict";

const $ = (id) => document.getElementById(id);
const clock = new Intl.DateTimeFormat("zh-CN", { hour: "2-digit", minute: "2-digit", hourCycle: "h23" });
const calendar = new Intl.DateTimeFormat("zh-CN", { year: "numeric", month: "long", day: "numeric" });
const shortDate = new Intl.DateTimeFormat("zh-CN", { month: "numeric", day: "numeric" });
const draftHint = "Enter 发送 · Shift + Enter 换行";
const wideWorkspace = matchMedia("(min-width: 1080px)");
const state = {
  me: null,
  people: [],
  rooms: [],
  entry: location.origin,
  roomId: 0,
  aiExpanded: null,
  generation: 0,
  messages: [],
  clearedTo: null,
  more: false,
  loaded: false,
  navKey: "",
  drafts: new Map(),
  pending: new Set(),
  read: new Map(),
};
let pollTimer;
let pollRequest;
let toastTimer;
let deletingRoom = 0;
let roomForm;

function element(tag, className, content) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (content !== undefined) node.textContent = content;
  return node;
}

class ApiError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

async function api(path, options) {
  const response = await fetch(path, options);
  if (!response.ok) {
    const result = await response.json().catch(() => ({}));
    throw new ApiError(response.status, result.error || "服务暂时无法完成操作。");
  }
  return response.json();
}

function post(path, body) {
  return api(path, {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Tongwang": "1" },
    body: JSON.stringify(body),
  });
}

function errorText(error) {
  return error instanceof ApiError ? error.message : "无法连接服务，请检查网络后再试。";
}

function showError(id, content = "") {
  const node = $(id);
  node.textContent = content;
  node.hidden = !content;
}

function toast(content) {
  clearTimeout(toastTimer);
  const node = $("toast");
  node.textContent = content;
  node.hidden = false;
  toastTimer = setTimeout(() => { node.hidden = true; }, 3200);
}

function connection(lost, data) {
  const node = $("connection");
  const waiting = Boolean(data?.local_mesh && !data.network_ready);
  node.dataset.lost = String(lost || waiting);
  node.lastElementChild.textContent = lost ? "连接中断" : waiting ? "等待局域网" : data?.local_mesh ? "局域网在线" : "已连接";
}

function setAvatar(node, name, id, online = false, group = false) {
  node.textContent = group ? "群" : Array.from(name)[0]?.toUpperCase() || "·";
  node.dataset.tone = String(id % 4);
  node.dataset.online = String(online);
  node.setAttribute("aria-hidden", "true");
}

function avatar(name, id, online, group) {
  const node = element("span", "avatar");
  setAvatar(node, name, id, online, group);
  return node;
}

function peerFor(room) {
  return state.people.find((person) => room.members.includes(person.id));
}

function roomName(room) {
  return room.name || peerFor(room)?.name || "私聊";
}

function updateProfile() {
  const me = state.me;
  setAvatar($("my-avatar"), me.name, me.id);
  $("my-name").textContent = me.name;
  $("my-ip").textContent = me.ip;
  $("entry-address").textContent = state.entry;
}

function roomItem(title, detail) {
  const button = element("button", "list-item");
  button.type = "button";
  const symbol = element("span", "room-symbol");
  symbol.setAttribute("aria-hidden", "true");
  symbol.append(element("i", "icon icon-chat"));
  const copy = element("span", "list-copy");
  copy.append(element("strong", "", title), element("small", "", detail));
  button.append(symbol, copy);
  return button;
}

function dateOf(stamp) {
  return new Date(stamp * 1000);
}

function listTime(stamp) {
  const date = dateOf(stamp);
  return calendar.format(date) === calendar.format(new Date()) ? clock.format(date) : shortDate.format(date);
}

function renderNavigation() {
  const query = $("search").value.trim().toLocaleLowerCase();
  const key = JSON.stringify([query, state.roomId, state.rooms, state.people]);
  if (key === state.navKey) return;
  state.navKey = key;
  const list = $("navigation-list");
  const focusKey = list.contains(document.activeElement) ? document.activeElement.dataset.key : undefined;
  const fragment = document.createDocumentFragment();
  for (const room of state.rooms) {
    const title = roomName(room);
    if (!title.toLocaleLowerCase().includes(query)) continue;
    const preview = room.file_name ? `文件 · ${room.file_name}` : room.body || "还没有消息";
    const group = room.kind === "group";
    const detail = group && room.last_author ? `${room.last_author}：${preview}` : preview;
    const button = roomItem(title, detail);
    button.dataset.key = `room-${room.id}`;
    if (room.id === state.roomId) button.setAttribute("aria-current", "true");
    if (room.last_at || room.unread) {
      const meta = element("span", "list-meta");
      if (room.last_at) meta.append(element("span", "", listTime(room.last_at)));
      if (room.unread) {
        const badge = element("span", "unread", room.unread > 99 ? "99+" : String(room.unread));
        badge.setAttribute("aria-label", `${room.unread} 条未读`);
        meta.append(badge);
      }
      button.append(meta);
    }
    button.addEventListener("click", () => selectRoom(room.id));
    fragment.append(button);
  }
  if (!fragment.childElementCount) {
    fragment.append(element("p", "list-empty", query ? "没有匹配的会话。" : "点击「发起会话」开始聊天。"));
  }
  list.replaceChildren(fragment);
  if (focusKey) list.querySelector(`[data-key="${focusKey}"]`)?.focus({ preventScroll: true });
}

function updateAiDetails(room) {
  const available = Boolean(room?.ai_ref);
  const open = available && (state.aiExpanded ?? wideWorkspace.matches);
  $("copy-room").hidden = $("ai-toggle").hidden = !available;
  $("ai-toggle").setAttribute("aria-expanded", String(open));
  $("ai-details").hidden = !open;
  $("conversation").dataset.aiOpen = String(open);
  $("ai-room").textContent = available ? roomName(room) : "";
  $("ai-identity").textContent = available ? state.me.name : "";
  const reference = room?.ai_ref || "";
  if ($("ai-reference").textContent !== reference) $("ai-reference").textContent = reference;
  const slot = $(open ? "ai-skill" : "nav-skill");
  const download = $("skill-download");
  if (download.parentElement !== slot) slot.append(download);
}

function updateHeader(room) {
  updateAiDetails(room);
  const title = roomName(room);
  const group = room.kind === "group";
  const peer = group ? null : peerFor(room);
  let detail = `${room.members.length} 位成员 · 群聊`;
  if (!group) detail = peer ? `${room.name ? peer.name + " · " : ""}${peer.ip} · ${peer.online ? "在线" : "离线"}` : "私聊";
  setAvatar($("room-avatar"), title, peer?.id ?? room.id, peer?.online, group);
  $("room-name").textContent = title;
  $("room-detail").textContent = detail;
}

function resetTimeline() {
  state.messages = [];
  state.clearedTo = null;
  state.more = false;
  state.loaded = false;
  $("messages").replaceChildren();
  $("older").hidden = true;
  $("older").disabled = false;
  $("thread-empty").hidden = true;
}

function selectRoom(id, refresh = true) {
  if (state.roomId !== id) {
    state.roomId = id;
    state.generation += 1;
    resetTimeline();
    $("workspace").dataset.chat = String(Boolean(id));
    $("empty").hidden = Boolean(id);
    $("conversation").hidden = !id;
    const room = state.rooms.find((entry) => entry.id === id);
    if (!room) updateAiDetails(null);
    if (id) {
      if (room) {
        updateHeader(room);
      } else {
        $("room-name").textContent = "正在打开会话…";
        $("room-detail").textContent = "";
        setAvatar($("room-avatar"), "·", 0);
      }
    }
    $("draft").value = state.drafts.get(id)?.body || "";
    setComposerNote();
    updateComposer();
    renderNavigation();
  }
  if (refresh) refreshNow();
}

function nearBottom() {
  const timeline = $("timeline");
  return timeline.scrollHeight - timeline.clientHeight - timeline.scrollTop < 70;
}

function scrollToBottom() {
  $("timeline").scrollTop = $("timeline").scrollHeight;
}

function fileSize(size) {
  if (size < 1024) return `${size} B`;
  if (size < 1024 ** 2) return `${(size / 1024).toFixed(1)} KB`;
  return `${(size / 1024 ** 2).toFixed(1)} MB`;
}

function messageNode(message) {
  const own = state.me.id === message.sender_id;
  const row = element("article", own ? "message own" : "message");
  const content = element("div", "message-content");
  const byline = element("div", "message-byline");
  const time = element("time", "", clock.format(dateOf(message.created_at)));
  time.dateTime = dateOf(message.created_at).toISOString();
  byline.append(element("strong", "", own ? "你" : message.sender), time);
  content.append(byline);
  if (message.file_name) {
    const link = element("a", "file-link");
    link.href = `/api/file/${message.id}`;
    link.download = message.file_name;
    const symbol = element("span", "file-symbol", "↓");
    symbol.setAttribute("aria-hidden", "true");
    const info = element("span", "file-info");
    info.append(element("strong", "", message.file_name), element("small", "", `${fileSize(message.file_size)} · 下载`));
    link.append(symbol, info);
    content.append(link);
  } else {
    content.append(element("div", "bubble", message.body));
  }
  row.append(avatar(message.sender, message.sender_id), content);
  return row;
}

function renderMessages(messages, previous = null, replace = false) {
  const fragment = document.createDocumentFragment();
  let lastDay = previous ? calendar.format(dateOf(previous.created_at)) : "";
  for (const message of messages) {
    const day = calendar.format(dateOf(message.created_at));
    if (day !== lastDay) fragment.append(element("div", "day-label", day));
    lastDay = day;
    fragment.append(messageNode(message));
  }
  if (replace) $("messages").replaceChildren(fragment);
  else $("messages").append(fragment);
  $("older").hidden = !state.more;
  $("thread-empty").hidden = state.messages.length > 0;
}

function displayState(data, requestedAfter) {
  state.me = data.me;
  $("skill-download").hidden = !data.local_mesh;
  document.querySelector(".invite").hidden = Boolean(data.local_mesh);
  $("copy-mobile").hidden = Boolean(data.local_mesh);
  const people = data.people.sort((a, b) => Number(b.online) - Number(a.online) || a.name.localeCompare(b.name, "zh-CN") || a.id - b.id);
  const directoryChanged = JSON.stringify(people) !== JSON.stringify(state.people);
  state.people = people;
  state.rooms = data.rooms;
  state.entry = ["localhost", "127.0.0.1"].includes(location.hostname) ? data.entry || location.origin : location.origin;
  $("gate").hidden = true;
  $("workspace").hidden = false;
  updateProfile();
  if (directoryChanged && $("find-dialog").open) renderFinder();
  if (directoryChanged && $("start-dialog").open) updateRecipients();

  const room = state.rooms.find((entry) => entry.id === state.roomId);
  if (room && data.messages) {
    updateHeader(room);
    if (state.loaded && room.cleared_to !== state.clearedTo && requestedAfter) {
      resetTimeline();
      renderNavigation();
      return true;
    }
    const previous = state.messages.at(-1);
    const fresh = !state.loaded;
    const follow = fresh || nearBottom();
    state.loaded = true;
    state.clearedTo = room.cleared_to;
    if (fresh) state.more = data.more;
    const messages = data.messages.filter((message) => message.id > (previous?.id || 0));
    state.messages.push(...messages);
    if (fresh || messages.length) {
      renderMessages(messages, previous, fresh);
      if (follow) scrollToBottom();
    }
    updateComposer();
    markRead();
  } else if (state.roomId) {
    selectRoom(0, false);
  }
  renderNavigation();
  return Boolean(requestedAfter && data.more);
}

async function refreshNow() {
  clearTimeout(pollTimer);
  pollRequest?.abort();
  const request = new AbortController();
  pollRequest = request;
  const room = state.roomId;
  const after = state.messages.at(-1)?.id || 0;
  let delay = document.hidden ? 5000 : 1300;
  try {
    const data = await api(`/api/state?room=${room}&after=${after}`, { signal: request.signal });
    if (request.signal.aborted) return;
    connection(false, data);
    if (displayState(data, after)) delay = 0;
  } catch (error) {
    if (request.signal.aborted) return;
    if (error.status === 401) {
      if (state.me) {
        state.me = null;
        state.people = [];
        state.rooms = [];
        state.drafts.clear();
        state.read.clear();
        selectRoom(0, false);
        for (const dialog of document.querySelectorAll("dialog[open]")) dialog.close();
      }
      $("workspace").hidden = true;
      $("gate").hidden = false;
      return;
    }
    if (state.me) connection(true);
    else showError("join-error", errorText(error));
    delay = 3200;
  }
  if (pollRequest === request) pollTimer = setTimeout(refreshNow, delay);
}

function markRead() {
  const last = state.messages.at(-1)?.id;
  const room = state.rooms.find((entry) => entry.id === state.roomId);
  if (!room?.unread || !last || document.hidden || !nearBottom() || last <= (state.read.get(room.id) || 0)) return;
  state.read.set(room.id, last);
  post(`/api/rooms/${room.id}/read`, { id: last }).catch(() => {
    if (state.read.get(room.id) === last) state.read.delete(room.id);
  });
}

async function loadOlder() {
  const first = state.messages[0];
  if (!first || !state.more) return;
  const generation = state.generation;
  const clearedTo = state.clearedTo;
  const timeline = $("timeline");
  const button = $("older");
  button.disabled = true;
  try {
    const data = await api(`/api/state?room=${state.roomId}&before=${first.id}`);
    if (generation !== state.generation || clearedTo !== state.clearedTo || !data.messages) return;
    const height = timeline.scrollHeight;
    const offset = timeline.scrollTop;
    state.messages.unshift(...data.messages);
    state.more = data.more;
    renderMessages(state.messages, null, true);
    timeline.scrollTop = offset + timeline.scrollHeight - height;
  } catch (error) {
    toast(errorText(error));
  } finally {
    if (generation === state.generation) button.disabled = false;
  }
}

function nonce() {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), (byte) => byte.toString(16).padStart(2, "0")).join("");
}

function setComposerNote(content = draftHint, error = false) {
  const note = $("composer-note");
  note.textContent = content;
  note.dataset.error = String(error);
}

function updateComposer() {
  const draft = $("draft");
  const pending = state.pending.has(state.roomId);
  $("send").disabled = !state.loaded || pending || !draft.value.trim();
  $("attach").disabled = !state.loaded || pending;
  $("delete-room").disabled = !state.loaded || pending;
  draft.style.height = "0px";
  draft.style.height = `${Math.min(draft.scrollHeight + 2, 128)}px`;
}

function rememberDraft() {
  if (!state.roomId) return;
  state.drafts.set(state.roomId, { body: $("draft").value, nonce: nonce() });
  setComposerNote();
  updateComposer();
}

async function sendText(event) {
  event.preventDefault();
  const room = state.roomId;
  const draft = state.drafts.get(room);
  if (!state.loaded || state.pending.has(room) || !draft?.body.trim()) return;
  state.pending.add(room);
  setComposerNote("正在发送…");
  updateComposer();
  try {
    await post(`/api/rooms/${room}/send`, draft);
    if (state.drafts.get(room) === draft) {
      state.drafts.delete(room);
      if (state.roomId === room) $("draft").value = "";
    }
    if (state.roomId === room) {
      setComposerNote();
      scrollToBottom();
    }
    refreshNow();
  } catch (error) {
    if (state.roomId === room) setComposerNote(errorText(error), true);
    else toast(errorText(error));
  } finally {
    state.pending.delete(room);
    updateComposer();
  }
}

function upload(file, room, messageId) {
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest();
    request.open("POST", `/api/rooms/${room}/file`);
    request.responseType = "json";
    request.setRequestHeader("Content-Type", "application/octet-stream");
    request.setRequestHeader("X-Tongwang", "1");
    request.setRequestHeader("X-File-Name", encodeURIComponent(file.name));
    request.setRequestHeader("X-Message-Id", messageId);
    request.upload.addEventListener("progress", (event) => {
      if (event.lengthComputable && state.roomId === room) {
        setComposerNote(`正在传输 ${file.name} · ${Math.round(event.loaded * 100 / event.total)}%`);
      }
    });
    request.addEventListener("load", () => {
      if (request.status >= 200 && request.status < 300) resolve();
      else reject(new ApiError(request.status, request.response?.error || "文件传输失败。"));
    });
    request.addEventListener("error", reject);
    request.send(file);
  });
}

async function sendFile(event) {
  const file = event.target.files[0];
  event.target.value = "";
  const room = state.roomId;
  if (!file || !state.loaded || state.pending.has(room)) return;
  if (file.size > 100 * 1024 * 1024) {
    setComposerNote("文件不能超过 100 MB。", true);
    return;
  }
  state.pending.add(room);
  setComposerNote(`正在传输 ${file.name}…`);
  updateComposer();
  try {
    await upload(file, room, nonce());
    if (state.roomId === room) {
      setComposerNote("文件已发送。");
      scrollToBottom();
    } else {
      toast(`已发送 ${file.name}`);
    }
    refreshNow();
  } catch (error) {
    if (state.roomId === room) setComposerNote(errorText(error), true);
    else toast(errorText(error));
  } finally {
    state.pending.delete(room);
    updateComposer();
  }
}

function matchesPerson(person, filter) {
  return (person.name + " " + person.ip).toLocaleLowerCase().includes(filter);
}

function personDetail(person) {
  const duplicate = state.people.some(other => other.id !== person.id && other.name === person.name && other.ip === person.ip);
  return [person.online ? "在线" : "离线", person.ip, duplicate ? "#" + person.id : ""].filter(Boolean).join(" · ");
}

function renderFinder() {
  const filter = $("find-query").value.trim().toLocaleLowerCase();
  const people = state.people.filter(person => person.online && matchesPerson(person, filter));
  const list = $("find-results");
  const focusedId = list.contains(document.activeElement) ? document.activeElement.dataset.person : null;
  list.replaceChildren();
  if (!people.length) {
    list.append(element("p", "list-empty", filter ? "没有匹配的在线人员。" : "当前局域网没有其他人在线。"));
  }
  for (const person of people) {
    const row = element("div", "find-result");
    const info = element("div", "list-copy");
    info.append(element("strong", "", person.name), element("small", "", personDetail(person)));
    const button = element("button", "primary", "发起私聊");
    button.type = "button";
    button.dataset.person = String(person.id);
    button.addEventListener("click", () => { $("find-dialog").close(); openStart(person.id); });
    row.append(avatar(person.name, person.id, person.online), info, button);
    list.append(row);
  }
  if (focusedId) (list.querySelector('[data-person="' + focusedId + '"]') || $("find-query")).focus({ preventScroll: true });
}

function updateTopics() {
  const id = Number($("recipient").value);
  const rooms = state.rooms.filter(room => room.kind === "direct" && room.members.includes(id) && room.name);
  $("known-topics").replaceChildren(...rooms.map(room => new Option(room.name, room.name)));
}

function updateRecipients() {
  const field = $("recipient");
  const id = field.value;
  field.replaceChildren(new Option(state.people.length ? "选择聊天对象" : "还没有发现其他人员", ""));
  for (const person of state.people) field.add(new Option(person.name + " · " + personDetail(person), String(person.id)));
  field.value = id;
  const known = new Set(state.people.map(person => person.id));
  for (const selected of roomForm.members) if (!known.has(selected)) roomForm.members.delete(selected);
  updateTopics();
  renderMembers();
  updateStart();
}

function renderChips() {
  const chips = $("selected-members");
  chips.replaceChildren();
  for (const person of state.people.filter(p => roomForm.members.has(p.id))) {
    const remove = element("button", "member-chip", person.name + "  ×");
    remove.type = "button";
    remove.title = personDetail(person);
    remove.setAttribute("aria-label", "移除 " + person.name);
    remove.addEventListener("click", () => {
      roomForm.members.delete(person.id);
      renderMembers();
      updateStart();
      $("member-query").focus();
    });
    chips.append(remove);
  }
}

function renderMembers() {
  const filter = $("member-query").value.trim().toLocaleLowerCase();
  const results = $("member-results");
  const people = filter ? state.people.filter(person => matchesPerson(person, filter)) : [];
  results.replaceChildren();
  results.hidden = !filter;
  if (filter && !people.length) results.append(element("p", "list-empty", "没有匹配的成员。"));
  for (const person of people) {
    const label = element("label", "");
    const check = element("input", "");
    check.type = "checkbox";
    check.checked = roomForm.members.has(person.id);
    check.addEventListener("change", () => {
      if (check.checked && roomForm.members.size >= 99) {
        check.checked = false;
        showError("start-error", "最多可选择 99 位成员。");
        return;
      }
      if (check.checked) roomForm.members.add(person.id);
      else roomForm.members.delete(person.id);
      showError("start-error");
      renderChips();
      updateStart();
    });
    label.append(check, element("span", "", person.name), element("small", "", personDetail(person)));
    results.append(label);
  }
  renderChips();
}

function updateStart() {
  const group = roomForm.kind === "group";
  $("direct-mode").setAttribute("aria-pressed", String(!group));
  $("group-mode").setAttribute("aria-pressed", String(group));
  $("direct-fields").hidden = group;
  $("group-fields").hidden = !group;
  $("direct-fields").disabled = group || roomForm.busy;
  $("group-fields").disabled = !group || roomForm.busy;
  $("direct-mode").disabled = $("group-mode").disabled = roomForm.busy;
  $("confirm-start").textContent = group ? "创建群聊" : "打开私聊";
  $("confirm-start").disabled = roomForm.busy || (group ? !$("group-name").value.trim() || !roomForm.members.size : !$("recipient").value);
}

function openStart(personId) {
  roomForm = { kind: "direct", members: new Set(), busy: false, requestId: nonce(), requestBody: "" };
  $("start-form").reset();
  showError("start-error");
  $("group-self").textContent = state.me.name + "（我）将自动加入。";
  updateRecipients();
  $("recipient").value = personId ? String(personId) : "";
  updateTopics();
  updateStart();
  $("start-dialog").showModal();
  $(personId ? "topic-name" : "recipient").focus();
}

async function submitRoom(event) {
  event.preventDefault();
  const form = roomForm;
  if (form.busy || $("confirm-start").disabled) return;
  let body;
  if (form.kind === "direct") {
    body = { kind: "direct", person: Number($("recipient").value), name: $("topic-name").value.trim() };
  } else {
    body = { kind: "group", name: $("group-name").value.trim(), people: [...form.members].sort((a, b) => a - b) };
    const signature = JSON.stringify(body);
    if (signature !== form.requestBody) { form.requestId = nonce(); form.requestBody = signature; }
    body.request_id = form.requestId;
  }
  showError("start-error");
  form.busy = true;
  updateStart();
  try {
    const result = await post("/api/rooms", body);
    if (form === roomForm && $("start-dialog").open) {
      $("start-dialog").close();
      $("search").value = "";
      selectRoom(result.id);
    } else refreshNow();
  } catch (error) {
    if (form === roomForm && $("start-dialog").open) showError("start-error", errorText(error));
    else toast(errorText(error));
  } finally {
    form.busy = false;
    if (form === roomForm) updateStart();
  }
}

function openDelete() {
  const room = state.rooms.find((entry) => entry.id === state.roomId);
  if (!room) return;
  deletingRoom = room.id;
  $("delete-explanation").textContent = `删除后，你这里将清空「${roomName(room)}」的历史。其他成员的记录会保留，收到新消息时，会话将重新出现。`;
  showError("delete-error");
  $("delete-dialog").showModal();
}

async function deleteRoom(event) {
  event.preventDefault();
  const room = deletingRoom;
  const button = $("confirm-delete");
  if (button.disabled) return;
  button.disabled = true;
  showError("delete-error");
  try {
    await post(`/api/rooms/${room}/delete`, {});
    $("delete-dialog").close();
    state.drafts.delete(room);
    state.rooms = state.rooms.filter((entry) => entry.id !== room);
    if (state.roomId === room) selectRoom(0, false);
    renderNavigation();
    refreshNow();
    toast("会话已删除。");
  } catch (error) {
    showError("delete-error", errorText(error));
  } finally {
    button.disabled = false;
  }
}

async function copyValue(address, label) {
  let copied = false;
  try {
    if (navigator.clipboard) {
      await navigator.clipboard.writeText(address);
      copied = true;
    }
  } catch {
    copied = false;
  }
  if (!copied) {
    const node = element("textarea", "");
    node.value = address;
    node.readOnly = true;
    Object.assign(node.style, { position: "fixed", opacity: "0", inset: "0 auto auto 0" });
    document.body.append(node);
    node.select();
    try {
      copied = document.execCommand("copy");
    } catch {
      copied = false;
    } finally {
      node.remove();
    }
  }
  toast(copied ? `${label}已复制。` : address);
}

$("join-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const button = event.currentTarget.querySelector("button");
  button.disabled = true;
  showError("join-error");
  try {
    await post("/api/join", { name: $("nickname").value });
    await refreshNow();
  } catch (error) {
    showError("join-error", errorText(error));
  } finally {
    button.disabled = false;
  }
});
$("find-people").addEventListener("click", () => {
  $("find-query").value = "";
  renderFinder();
  $("find-dialog").showModal();
  $("find-query").focus();
});
$("find-query").addEventListener("input", renderFinder);
$("search").addEventListener("input", renderNavigation);
$("copy-address").addEventListener("click", () => copyValue(state.entry, "连接地址"));
$("copy-mobile").addEventListener("click", () => copyValue(state.entry, "连接地址"));
$("copy-room").addEventListener("click", () => {
  const room = state.rooms.find(item => item.id === state.roomId);
  if (room?.ai_ref) copyValue(room.ai_ref, "会话识别信息");
});
$("ai-toggle").addEventListener("click", () => {
  state.aiExpanded = $("ai-details").hidden;
  updateAiDetails(state.rooms.find((room) => room.id === state.roomId));
});
wideWorkspace.addEventListener("change", () => {
  state.aiExpanded = null;
  updateAiDetails(state.rooms.find((room) => room.id === state.roomId));
});
$("back").addEventListener("click", () => { selectRoom(0); $("search").focus(); });
$("older").addEventListener("click", loadOlder);
$("timeline").addEventListener("scroll", markRead, { passive: true });
$("attach").addEventListener("click", () => $("file-input").click());
$("file-input").addEventListener("change", sendFile);
$("draft").addEventListener("input", rememberDraft);
$("draft").addEventListener("keydown", (event) => {
  if (event.key === "Enter" && !event.shiftKey && !event.isComposing && event.keyCode !== 229) {
    event.preventDefault();
    if (!$("send").disabled) $("composer").requestSubmit();
  }
});
$("composer").addEventListener("submit", sendText);
$("start-room").addEventListener("click", () => openStart(null));
for (const kind of ["direct", "group"]) {
  $(kind + "-mode").addEventListener("click", () => {
    roomForm.kind = kind;
    showError("start-error");
    updateStart();
    $(kind === "group" ? "group-name" : "recipient").focus();
  });
}
$("recipient").addEventListener("change", () => { $("topic-name").value = ""; updateTopics(); updateStart(); });
$("group-name").addEventListener("input", updateStart);
$("member-query").addEventListener("input", renderMembers);
$("start-form").addEventListener("submit", submitRoom);
$("delete-room").addEventListener("click", openDelete);
$("delete-form").addEventListener("submit", deleteRoom);
for (const button of document.querySelectorAll("[data-close]")) {
  button.addEventListener("click", () => button.closest("dialog").close());
}
document.addEventListener("visibilitychange", () => { if (!document.hidden) refreshNow(); });
window.addEventListener("online", refreshNow);
async function start() {
  const ticket = new URLSearchParams(location.hash.slice(1)).get("local");
  if (ticket) {
    history.replaceState(null, "", location.pathname);
    try {
      await api("/api/local/session", {method: "POST", headers: {"X-Tongwang": "1", "X-Tongwang-Launch": ticket}});
    } catch (error) {
      showError("join-error", errorText(error));
      return;
    }
  }
  await refreshNow();
}
start();
