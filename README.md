# Codex Account Switcher

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform: Windows](https://img.shields.io/badge/Platform-Windows-0078D6.svg)
![Size: ~70 KB](https://img.shields.io/badge/Size-~70%20KB-success.svg)

A tiny, portable, single-file Windows GUI for switching between multiple **OpenAI Codex** accounts (CLI / Codex Desktop / IDE extension) without logging out and back in every time.

![Preview](docs/icon.png)

> **[中文说明](#中文说明) / [English](#english)**

---

## English

### Features

- **Save current account** — one click reads `~/.codex/auth.json` and stores it as a named snapshot (email, plan, optional note)
- **Switch instantly** — click a row, press `切换选中账号` (or double-click), and the snapshot is written back to `auth.json`; the previously active account is auto-saved first, so you never lose it
- **Add / Import / Delete** — import any `auth.json` backup, rename notes, delete snapshots
- **Shows the active account** — `● 当前生效` marker in the list; status bar shows what Codex is currently using
- **Safety guard** — refuses to switch while Codex is running, so it cannot corrupt the login state
- **Tray resident** — closing the window minimizes to the system tray instead of exiting
- **Copy a single directory** — accounts are stored next to the exe (`codex-accounts.json`, plain JSON), so you can carry the whole thing on a USB stick
- **Portable** — single ~70 KB exe, no installer, no .NET runtime download (uses the built-in .NET Framework 4.x, Windows 7+)

### Usage

1. Log in to account **A** in Codex (CLI `codex login` or the Desktop app), run `CodexAccountSwitcher.exe`, click **＋ 保存当前账号**
2. **Fully quit Codex** (including the tray icon), log in to account **B**, click **＋ 保存当前账号** again
3. From now on: quit Codex → select the account → click **切换选中账号** (or double-click the row)

> Snapshots are keyed by ChatGPT account ID (`chatgpt_account_id`), so the same email in two workspaces is treated as two accounts.

### Notes

- Switching replaces `~/.codex/auth.json`. Codex import of `CODEX_HOME` is respected.
- Codex **must be fully exited** before switching — the app checks for running `codex` / `Codex` processes and blocks the switch otherwise.
- The `codex-accounts.json` file contains login tokens. Treat it like a password. Never commit it or share it.
- Do not use the same account on two machines at once: Codex refresh tokens are single-use, so concurrent use can log one side out.

### Build from source

```bat
csc /nologo /target:winexe /optimize+ /platform:x64 ^
    /win32icon:src\app.ico /win32manifest:src\app.manifest ^
    /resource:src\app.ico,CodexAccountSwitcher.app.ico ^
    /out:CodexAccountSwitcher.exe ^
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll /r:System.Core.dll ^
    src\Program.cs
```

`csc.exe` ships with .NET Framework 4.x (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`) or Visual Studio Build Tools. To regenerate the icon from `src\IconGen.cs`:

```bat
csc /nologo /target:exe /r:System.Drawing.dll /out:IconGen.exe src\IconGen.cs
IconGen.exe .
```

### License

[MIT](LICENSE)

---

## 中文说明

### 功能

- **保存当前账号** — 一键读取 `~/.codex/auth.json`，存成带备注的快照（自动解析邮箱、套餐）
- **一键切换** — 选中账号点「切换选中账号」（或双击），快照写回 `auth.json`；切换前当前账号会**自动保存**，不会丢
- **添加 / 导入 / 删除** — 可导入任意 `auth.json` 备份、改备注、删除快照
- **当前生效标识** — 列表里标 `● 当前生效`，底部显示 Codex 当前账号
- **防误操作** — 检测到 Codex 正在运行会阻止切换，避免写坏登录态
- **托盘常驻** — 关闭窗口只缩到系统托盘，不退出
- **整个文件夹拷走** — 账号存在 exe 同目录的 `codex-accounts.json`（明文 JSON），U 盘带走即用
- **免安装** — 单文件约 70 KB，无需安装、无需下载运行时（用系统自带的 .NET Framework 4.x，Win7+ 可用）

### 使用

1. 在 Codex 里登录账号 **A**（CLI `codex login` 或桌面版），运行 `CodexAccountSwitcher.exe`，点 **＋ 保存当前账号**
2. **完全退出 Codex**（含托盘图标），登录账号 **B**，再点 **＋ 保存当前账号**
3. 以后切号：先退出 Codex → 选中账号 → 点 **切换选中账号**（或双击该行）

> 快照按 ChatGPT 账号 ID（`chatgpt_account_id`）区分，所以同一邮箱的两个工作区算两个账号。

### 注意

- 切换会覆盖 `~/.codex/auth.json`，支持 `CODEX_HOME` 环境变量
- 切换前**必须完全退出 Codex**——程序会检测 `codex` / `Codex` 进程，运行中会阻止切换
- `codex-accounts.json` 里是登录 token，等同密码，不要提交到仓库或外传
- 别在两台机器上同时用同一个账号快照：Codex 的 refresh token 是一次性的，会互相顶掉登录态

### 从源码构建

```bat
csc /nologo /target:winexe /optimize+ /platform:x64 ^
    /win32icon:src\app.ico /win32manifest:src\app.manifest ^
    /resource:src\app.ico,CodexAccountSwitcher.app.ico ^
    /out:CodexAccountSwitcher.exe ^
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll /r:System.Core.dll ^
    src\Program.cs
```

`csc.exe` 可用 .NET Framework 4.x 自带的（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）或 Visual Studio Build Tools。重新生成图标：

```bat
csc /nologo /target:exe /r:System.Drawing.dll /out:IconGen.exe src\IconGen.cs
IconGen.exe .
```

### 开源协议

[MIT](LICENSE)
