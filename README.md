# 同网（Tongwang）

同网是 Windows 局域网聊天工具。首次打开设置昵称，以后启动会沿用本机身份。「找人」会列出同一局域网内当前在线的其他同网用户，可按昵称或 IP 筛选。每位成员的电脑保存自己的会话副本，持有消息的成员上线时会自动补齐记录和附件。可以通过「发起会话」给已知的离线人员留言，也可以和同一联系人建立多个命名话题。

## 在 Windows 使用

打开免安装包 `Tongwang-Portable-x64-v2.0.0.exe`，或用 `Tongwang-Desktop-Setup-x64-v2.0.0.exe` 安装客户端。Windows 首次提示防火墙时允许随同网启动的内置运行程序在专用网络通信。局域网需要允许 IPv4 组播发现（UDP 38765）及成员之间的 TCP 连接。

在桌面客户端点击「下载 AI Skill」，把包内的 `tongwang-chat` 文件夹交给本地 AI 工具。在对应会话点「复制会话标识」，把完整的 `TW-…` 标识粘给 AI。AI 使用当前 Windows 用户的同网身份。其他会话成员拿到同一个标识后以各自身份接入。

## AI 和命令行

在 PowerShell 中运行 `tongwang --help`。已打开的终端也可以直接运行 `& "$env:LOCALAPPDATA\Tongwang\bin\tongwang.exe" --help`。

~~~powershell
tongwang people search "小李" --json
tongwang rooms list --json
tongwang read $room --limit 20 --json
tongwang watch $room --after $cursor --incoming-only --jsonl
tongwang send $room --text "纪要已整理好" --json
tongwang send-file $room --path ".\会议纪要.pdf" --json
tongwang skill export --out ".\tongwang-skill.zip"
~~~

`$room` 使用界面复制的完整标识，`$cursor` 使用上次读取返回的 `next_cursor`。AI 接入后持续监听，在当前 AI 对话中提醒你有新消息。你说“关闭会话”或“停止监听”即可结束。私聊和一对一话题在对方离线时也会自动结束，群聊中个别成员离开后继续监听。如果 AI 工具无法在空闲时接收后台事件，需要保持监听任务运行。向同网发言需要你明确交代。

`--incoming-only` 让本地 CLI 只输出其他成员的消息和附件。`watch` 约每 0.3 秒检查一次本机已同步的消息，每条消息单独输出并立即刷新。AI 工具直接订阅标准输出的行事件；只能轮询时可在工具内部每秒检查一次，并在有新消息时唤醒模型。按批读取可用 `tongwang wait $room --after $cursor --incoming-only --timeout 600 --json`。新消息或对方离线都会提前返回。普通空超时可用 `next_cursor` 在工具层续等。

对方正常退出时按下线通知结束，意外断线时使用同网现有的 12 秒在线心跳有效期。CLI 先交付已经同步到本机的积压消息，再通过 `event=peer_offline` 通知监听结束。`watch` 在最后一行给出 `cursor`，`wait` 在最后一批给出 `next_cursor`。两者均正常退出；使用者再次接入时可用该游标继续。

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

`windows/` 包含桌面客户端、CLI 启动器和打包程序。`tongwang/` 包含局域网节点、聊天接口、CLI、网页和可下载的 Skill。运行数据在 `%LOCALAPPDATA%\Tongwang\data`，包含本机身份、会话和附件，备份时请一起保存。

从旧版升级时，请保留原主机数据和各客户端已保存的身份。原主机与成员首次同时运行新版后，旧会话会按成员身份同步，个人已清除的记录继续保持清除。曾连接多个独立旧主机时，自动升级使用最近一次保存的连接身份。
