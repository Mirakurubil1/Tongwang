"use strict";

const $ = (id) => document.getElementById(id);
const clock = new Intl.DateTimeFormat("zh-CN", { hour: "2-digit", minute: "2-digit", hourCycle: "h23" });
const calendar = new Intl.DateTimeFormat("zh-CN", { year: "numeric", month: "long", day: "numeric" });
const shortDate = new Intl.DateTimeFormat("zh-CN", { month: "numeric", day: "numeric" });
const draftHint = "Enter 发送 · Shift + Enter 换行";
const state = {
  me: null,
  people: [],
  rooms: [],
  entry: location.origin,
  roomId: 0,
  generation: 0,
  messages: [],
  clearedTo: null,
  more: false,
  loaded: false,
  nav: "rooms",
  navKey: "",
  memberKey: "",
  drafts: new Map(),
  pending: new Set(),
  read: new Map(),
};
let pollTimer;
let pollRequest;
let toastTimer;
let deletingRoom = 0;
let startingDirect = false;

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

function connection(lost) {
  const node = $("connection");
  const value = String(lost);
  if (node.dataset.lost !== value) {
    node.dataset.lost = value;
    node.lastElementChild.textContent = lost ? "连接中断" : "已连接";
  }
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
  $("online-count").textContent = state.people.filter((person) => person.online).length;
}

function navigation(tab) {
  state.nav = tab;
  $("room-tab").setAttribute("aria-pressed", String(tab === "rooms"));
  $("device-tab").setAttribute("aria-pressed", String(tab === "people"));
  const search = $("search");
  search.value = "";
  search.placeholder = tab === "rooms" ? "搜索会话" : "搜索昵称或 IP";
  search.setAttribute("aria-label", search.placeholder);
  $("navigation-list").setAttribute("aria-label", tab === "rooms" ? "会话列表" : "设备列表");
  renderNavigation();
}

function item(title, detail, avatarNode) {
  const button = element("button", "list-item");
  button.type = "button";
  const copy = element("span", "list-copy");
  copy.append(element("strong", "", title), element("small", "", detail));
  button.append(avatarNode, copy);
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
  const key = JSON.stringify([state.nav, query, state.roomId, state.rooms, state.people]);
  if (key === state.navKey) return;
  state.navKey = key;
  const list = $("navigation-list");
  const focusKey = list.contains(document.activeElement) ? document.activeElement.dataset.key : undefined;
  const fragment = document.createDocumentFragment();
  if (state.nav === "rooms") {
    for (const room of state.rooms) {
      const title = roomName(room);
      if (!title.toLocaleLowerCase().includes(query)) continue;
      const preview = room.file_name ? `文件 · ${room.file_name}` : room.body || "还没有消息";
      const group = room.kind === "group";
      const detail = group && room.last_author ? `${room.last_author}：${preview}` : preview;
      const peer = group ? null : peerFor(room);
      const button = item(title, detail, avatar(title, peer?.id ?? room.id, peer?.online, group));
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
  } else {
    const people = [...state.people].sort((a, b) => Number(b.online) - Number(a.online) || a.name.localeCompare(b.name, "zh-CN") || a.id - b.id);
    for (const person of people) {
      if (!`${person.name} ${person.ip}`.toLocaleLowerCase().includes(query)) continue;
      const button = item(person.name, `${person.ip} · ${person.online ? "在线" : "离线"}`, avatar(person.name, person.id, person.online));
      button.dataset.key = `person-${person.id}`;
      button.title = `与 ${person.name} 私聊`;
      button.addEventListener("click", () => openDirect(person.id));
      fragment.append(button);
    }
  }
  if (!fragment.childElementCount) {
    let hint = state.nav === "rooms" ? "暂无会话。可在设备列表发起聊天。" : "暂无其他设备加入。";
    if (query) hint = "没有匹配的结果。";
    fragment.append(element("p", "list-empty", hint));
  }
  list.replaceChildren(fragment);
  if (focusKey) list.querySelector(`[data-key="${focusKey}"]`)?.focus({ preventScroll: true });
}

function updateHeader(room) {
  $("copy-room").hidden = !room.ai_ref;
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
  state.people = data.people;
  state.rooms = data.rooms;
  state.entry = ["localhost", "127.0.0.1"].includes(location.hostname) ? data.entry || location.origin : location.origin;
  $("gate").hidden = true;
  $("workspace").hidden = false;
  updateProfile();
  if ($("group-dialog").open) renderGroupPeople();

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
    connection(false);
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

async function openDirect(person) {
  if (startingDirect) return;
  startingDirect = true;
  try {
    const result = await post("/api/rooms", { kind: "direct", person });
    navigation("rooms");
    selectRoom(result.id);
  } catch (error) {
    toast(errorText(error));
  } finally {
    startingDirect = false;
  }
}

function renderGroupPeople() {
  const target = $("group-members");
  const checked = new Set(Array.from(target.querySelectorAll(":checked"), (input) => input.value));
  const key = JSON.stringify(state.people.map(({ id, name, ip }) => [id, name, ip]).sort((a, b) => a[0] - b[0]));
  if (key === state.memberKey) return;
  state.memberKey = key;
  const people = [...state.people].sort((a, b) => a.name.localeCompare(b.name, "zh-CN") || a.id - b.id);
  target.replaceChildren();
  for (const person of people) {
    const label = element("label", "");
    const check = element("input", "");
    check.type = "checkbox";
    check.name = "members";
    check.value = person.id;
    check.checked = checked.has(check.value);
    label.append(check, element("span", "", person.name), element("small", "", person.ip));
    target.append(label);
  }
  if (!people.length) target.append(element("p", "list-empty", "等其他设备加入后，就能选择成员。"));
  updateGroupButton();
}

function updateGroupButton() {
  $("create-group").disabled = $("group-form").dataset.busy === "true" || !$("group-name").value.trim() || !$("group-members").querySelector(":checked");
}

function openGroup() {
  $("group-form").reset();
  showError("group-error");
  renderGroupPeople();
  updateGroupButton();
  $("group-dialog").showModal();
  $("group-name").focus();
}

async function createGroup(event) {
  event.preventDefault();
  const form = $("group-form");
  if (form.dataset.busy === "true") return;
  form.dataset.busy = "true";
  updateGroupButton();
  showError("group-error");
  try {
    const people = new FormData(form).getAll("members").map(Number);
    const result = await post("/api/rooms", { kind: "group", name: $("group-name").value, people });
    $("group-dialog").close();
    navigation("rooms");
    selectRoom(result.id);
  } catch (error) {
    showError("group-error", errorText(error));
  } finally {
    form.dataset.busy = "false";
    updateGroupButton();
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
$("room-tab").addEventListener("click", () => navigation("rooms"));
$("device-tab").addEventListener("click", () => navigation("people"));
$("show-devices").addEventListener("click", () => { navigation("people"); $("device-tab").focus(); });
$("search").addEventListener("input", renderNavigation);
$("copy-address").addEventListener("click", () => copyValue(state.entry, "连接地址"));
$("copy-mobile").addEventListener("click", () => copyValue(state.entry, "连接地址"));
$("copy-room").addEventListener("click", () => {
  const room = state.rooms.find(item => item.id === state.roomId);
  if (room?.ai_ref) copyValue(room.ai_ref, "会话识别信息");
});
$("back").addEventListener("click", () => { selectRoom(0); $("room-tab").focus(); });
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
$("new-group").addEventListener("click", openGroup);
$("group-form").addEventListener("input", updateGroupButton);
$("group-form").addEventListener("submit", createGroup);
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
