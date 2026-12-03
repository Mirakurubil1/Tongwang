# 并聊（Bingliao）

并聊是 Windows 局域网多会话聊天工具。可以和同一个人按项目或事项建立多个话题，各自保留消息和附件。左侧按设备 IP 分组，展开后可以选择该设备的会话。通过「发起会话」可以按昵称或 IP 找人，也可以给已知的离线联系人留言。客户端支持桌面悬浮窗、消息提醒、图片预览和文件传输。

## 在 Windows 使用

打开免安装包 `Bingliao-Portable-x64-v2.0.3.exe`，或用 `Bingliao-Desktop-Setup-x64-v2.0.3.exe` 安装客户端。Windows 首次提示防火墙时允许随并聊启动的内置运行程序在专用网络通信。局域网需要允许 IPv4 组播发现（UDP 38765）及成员之间的 TCP 连接。

在桌面客户端点击「下载 AI Skill」，把包内的 `bingliao-chat` 文件夹交给本地 AI 工具。在对应会话点「复制会话标识」，把完整的 `TW-…` 标识粘给 AI。AI 使用当前 Windows 用户的并聊身份。其他会话成员拿到同一个标识后以各自身份接入。

## AI 和命令行

在 PowerShell 中运行 `bingliao --help`。已打开的终端也可以直接运行 `& "$env:LOCALAPPDATA\Tongwang\bin\bingliao.exe" --help`。

~~~powershell
bingliao people search "小李" --json
bingliao rooms list --json
bingliao read $room --limit 20 --json
bingliao watch $room --after $cursor --incoming-only --jsonl
bingliao send $room --text "纪要已整理好" --json
bingliao send-file $room --path ".\会议纪要.pdf" --json
bingliao skill export --out ".\bingliao-skill.zip"
~~~

`$room` 使用界面复制的完整标识，`$cursor` 使用上次读取返回的 `next_cursor`。即使你只说“查看一下会话”，AI 也会先把结果发到当前对话，再保持这一轮等待新消息。你可以明确要求“只读一次”，或在接入后说“停止监听”。私聊和一对一话题在对方离线时也会自动结束，群聊中个别成员离开后继续监听。向并聊发言需要你明确交代。

`--incoming-only` 让本地 CLI 只输出其他成员的消息和附件。`watch` 约每 0.3 秒检查一次本机已同步的消息，每条消息单独输出并立即刷新。AI 工具可以订阅标准输出的行事件，也可以在工具内部轮询并在有新消息时唤醒模型。按批读取可用 `bingliao wait $room --after $cursor --incoming-only --timeout 600 --json`。新消息或对方离线都会提前返回。普通空超时可用 `next_cursor` 在工具层续等。

对方正常退出时按下线通知结束，意外断线时使用并聊的 12 秒在线心跳有效期。CLI 先交付已经同步到本机的积压消息，再通过 `event=peer_offline` 通知监听结束。`watch` 在最后一行给出 `cursor`，`wait` 在最后一批给出 `next_cursor`。再次接入时可用该游标继续。

## 免安装版更新

免安装版在启动后及运行期间检查 GitHub Releases，可在托盘菜单手动检查。新版下载并通过 SHA-256 校验后，选择「重启更新」即可替换原 EXE。原数据目录继续保存昵称、会话和附件。

发布时使用 `v主版本.次版本.修订号` 标签，例如 `v2.0.3`，并上传构建产物 `Bingliao-Portable-x64-v2.0.3.exe`。自动更新只选用带 SHA-256 摘要的正式 Release 附件。

## 构建与验证

Windows 10/11 x64、64 位 CPython 3.10+ 和 .NET Framework 4.x 编译器。最终用户使用内置运行环境。

~~~powershell
python -m pip install Pillow cryptography cffi pycparser
python windows/build.py --portable
python windows/build.py
python -B verify_api.py
python -X utf8 -B verify_mesh.py
.\windows\verify.ps1
~~~

`windows/` 包含桌面客户端、CLI 启动器和打包程序。`bingliao/` 包含局域网节点、聊天接口、CLI、网页和可下载的 Skill。运行数据在 `%LOCALAPPDATA%\Tongwang\data`，包含本机身份、会话和附件，备份时请一起保存。

从「同网」2.0.0 升级到「并聊」时，客户端直接读取原数据目录和已保存的身份。旧的 `tongwang` 命令和 `TW-` 会话标识仍可使用。

从更早的主机连接版本升级时，请保留原主机数据和各客户端已保存的身份。原主机与成员首次同时运行新版后，旧会话会按成员身份同步，个人已清除的记录继续保持清除。曾连接多个独立旧主机时，自动升级使用最近一次保存的连接身份。
