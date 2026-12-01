# 同网（Tongwang）

同网是一款 Windows 局域网聊天工具，支持桌面悬浮窗、消息提醒、群聊、文件传输，以及同一个联系人下的多个独立私聊话题。

一台电脑在客户端选择「本机作为主机」。同一局域网内的其他电脑选择「连接其他主机」，输入主机的局域网 IPv4 和端口。默认端口为 `8765`。

## 从源码构建

在 Windows 10 或 11 x64 上使用 64 位 CPython 3.13 和系统提供的 .NET Framework 4.x 编译器。在项目根目录运行以下命令。

```powershell
python -m pip install Pillow
python windows/build.py --portable
```

生成的免安装单文件是 `outputs/Tongwang-Portable-x64-v1.1.1.exe`。双击可以打开桌面客户端。作为主机时，EXE 会在当前用户下缓存内置运行组件。若要生成传统安装包，运行 `python windows/build.py`。

- `windows/` 包含 Windows 客户端、安装程序和构建脚本。
- `tongwang/` 包含局域网服务端、SQLite 存储逻辑和浏览器兼容界面。
- 运行 `python -B verify_api.py` 可检查会话、附件和 IP 显示。构建传统安装包后，在 PowerShell 中运行 `./windows/verify.ps1` 可检查安装、运行环境及客户端协议。

请在可信局域网内使用。主机的聊天数据保存在 `%LOCALAPPDATA%\Tongwang\data`。
