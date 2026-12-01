# 同网 · 浏览器与源码运行

Windows 用户可以使用自带运行环境的桌面版。使用源码时，安装 Python 3.10+ 和 `cryptography`，双击 `Start.cmd` 或运行以下命令。

~~~powershell
python node.py --open
~~~

程序打开本机聊天页，首次输入昵称。浏览器和本机 CLI 共用同网身份、会话和附件。每台电脑分别运行同网，客户端在局域网内自动发现彼此。网页可以搜索人员、打开私聊、创建群聊、发送文件、复制当前会话标识和下载 AI Skill。

源码 CLI 可通过 `python cli.py --help` 使用。`TONGWANG_DATA_DIR` 可指定独立数据目录，默认与桌面客户端一致。

旧版集中式浏览器服务仍可用 `python server.py --open` 启动，原数据目录和登录 Cookie 继续有效。升级前请保留原主机的数据目录以及各桌面客户端保存的身份。
