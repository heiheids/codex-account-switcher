# Codex Account Switcher

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform: Windows](https://img.shields.io/badge/Platform-Windows-0078D6.svg)
![Size: ~95 KB](https://img.shields.io/badge/Size-~95%20KB-success.svg)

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
- **Quota monitor** — enable `在线查询额度` to check the saved ChatGPT accounts against [the usage endpoint used by Codex](https://github.com/openai/codex/blob/main/codex-rs/backend-client/src/client/rate_limit_resets.rs). The table shows availability, a live reset countdown and the lowest remaining percentage across the included windows. The app queries again at reset and every five minutes while visible. API keys and third-party profiles are excluded.
- **Safety guard** — refuses to switch while Codex is running, so it cannot corrupt the login state
- **Tray resident** — closing the window minimizes to the system tray instead of exiting
- **Copy a single directory** — accounts are stored next to the exe (`codex-accounts.json`, plain JSON), so you can carry the whole thing on a USB stick
- **Portable** — single ~95 KB exe, no installer, no .NET runtime download (uses the built-in .NET Framework 4.x, Windows 7+)

### Usage

1. Log in to account **A** in Codex (CLI `codex login` or the Desktop app), run `CodexAccountSwitcher.exe`, click **＋ 保存当前账号**
2. **Fully quit Codex** (including the tray icon), log in to account **B**, click **＋ 保存当前账号** again
3. From now on: quit Codex → select the account → click **切换选中账号** (or double-click the row)

> Snapshots are keyed by ChatGPT account ID (`chatgpt_account_id`), so the same email in two workspaces is treated as two accounts.

### Third-party APIs

**最大输出** optionally caps each Responses request, not the whole conversation. The authenticated loopback relay adds `max_output_tokens` when set. Monitoring also uses this relay; keep the switcher running (the tray is fine). Disable monitoring AND clear the cap to connect directly. The relay supports streaming replies and uncompressed JSON requests (128 MiB by default, adjustable from 1–256 MiB). **413 推荐设置** selects 128,000 context tokens and 75% early compaction. **请求诊断** distinguishes local from upstream 413s and tracks selected root Codex settings read-only. Save, quit Codex, re-enable the profile, and restart Codex to apply changes.

Use **添加 API** with a trusted Responses-compatible base URL (including `/v1` if required). Focusing the model field after changing the endpoint or key requests `GET /models`; manual IDs also work. Set context in tokens, image input and reasoning effort. Defaults follow GPT-6.3-Astra (low); choose 不发送 to omit the effort. **编辑 API** edits the selected profile. Quit Codex, enable the profile and start a new thread. **恢复原配置** restores previous settings. API mode leaves login files alone. It uses `model_catalog_json` and a managed section in `config.toml`; avoid editing that section. The profile file `api-profiles.dat` uses Windows current-user encryption, but the active key is present in plaintext in Codex configuration. Never share that configuration. Chat Completions-only services need a separate adapter.

### Unified Codex history

Quit Codex and check **统一 Codex 会话历史**. In this mode official login and third-party profiles use the same `custom` provider ID. Create a thread once in this mode; when you change providers, restart Codex and resume that thread. Only use trusted providers: resumed content may be sent to them. Enabling the switch alone does not migrate any threads. In **历史管理 / 待统一**, select official (`openai`) and/or previous switcher (`cas_*`) sessions and confirm **立即统一历史**. Startup checks for new candidates without writing. Requires Windows 10/11 with `winsqlite3.dll`, a standard `state_5.sqlite` and local, unarchived JSONL sessions. Only the provider field in the index and session header is changed. Private original files and provider records are kept in `$CODEX_HOME/cas-history-backups` (do not share). **恢复备份** restores the original bindings for eligible backed-up sessions without removing newer messages. Disable shared routing and reselect the corresponding provider to resume restored sessions. Threads created as `custom` are never reassigned by restore. [CC Switch attribution](THIRD-PARTY-NOTICES.md).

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
    /r:System.Net.Http.dll /r:System.Web.Extensions.dll ^
    /resource:THIRD-PARTY-NOTICES.md,ThirdPartyNotices ^
    src\Program.cs src\Quota.cs src\Api.cs src\ApiConfig.cs src\OutputRelay.cs src\RequestHealth.cs src\History.cs src\HistoryDialog.cs src\Help.cs
```

Use Visual Studio 2022 Developer Command Prompt (Roslyn). Regenerate the icon:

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
- **额度监控** — 勾选「在线查询额度」后，可查看每个已保存的官方账号是否可用、距离重置还有多久、额度是否用尽。悬停可看各周期的用量和重置时间。
- **防误操作** — 检测到 Codex 正在运行会阻止切换，避免写坏登录态
- **托盘常驻** — 关闭窗口只缩到系统托盘，不退出
- **整个文件夹拷走** — 账号存在 exe 同目录的 `codex-accounts.json`（明文 JSON），U 盘带走即用
- **免安装** — 单文件约 95 KB，无需安装、无需下载运行时（用系统自带的 .NET Framework 4.x，Win7+ 可用）

### 使用

1. 在 Codex 里登录账号 **A**（CLI `codex login` 或桌面版），运行 `CodexAccountSwitcher.exe`，点 **＋ 保存当前账号**
2. **完全退出 Codex**（含托盘图标），登录账号 **B**，再点 **＋ 保存当前账号**
3. 以后切号：先退出 Codex → 选中账号 → 点 **切换选中账号**（或双击该行）

> 快照按 ChatGPT 账号 ID（`chatgpt_account_id`）区分，所以同一邮箱的两个工作区算两个账号。

### 查看额度

「在线查询额度」每次启动默认关闭。开启后，程序使用每个已保存官方账号的访问令牌向 [Codex 使用的 ChatGPT 用量接口](https://github.com/openai/codex/blob/main/codex-rs/backend-client/src/client/rate_limit_resets.rs)只读查询。查询不切换账号，不调用模型，不续期或写回登录凭证。API Key 和第三方 API 不参与查询。

窗口可见时每 5 分钟更新一次，点「刷新」可立即重查。倒计时每秒更新。可用时显示下一次重置时间，受限时显示预计恢复时间。如果多个周期都已用尽，按最晚解除的限制计算。归零后重新查询确认。剩余百分比取各周期中最低的一个，额外点数单独提示。网络、登录或接口异常时，无法确认的额度显示「未知」。

### 第三方 API

**上下文与最大输出**：上下文默认使用 M（1 M = 1,000,000 tokens），每次请求的最大输出默认使用 K（1 K = 1,000 tokens）。可直接输入 `0.5M`、`8.192K`，右侧实时显示换算后的整数。也可切换至 `tokens` 输入原始值。最大输出不得超过上下文。关闭监测且清空最大输出后重新启用可恢复直连。

启用监测或设置最大输出后，请先启动切换器再使用 Codex，可缩到托盘。切换器只在 `127.0.0.1` 监听，使用独立令牌校验请求，支持流式回复和未压缩 JSON 请求。仅设置最大输出时向 `/responses` 添加 `max_output_tokens`，若请求已有更小的上限则保留较小值。上限可能包含推理 token，实际执行取决于服务商。

### 预防与诊断 413

1. 选中第三方 API → **编辑 API → 413 推荐设置**。这会设置 0.128 M 上下文、75% 提前压缩、128 MiB 本机上限并开启监测，保留最大输出。请核实模型实际支持的上下文。保存后完全退出 Codex，重新启用 API，再启动 Codex。旧直连配置不会自行改为转发。
2. 启用时按上下文比例写入 `model_auto_compact_token_limit`（示例为 96,000），保留原配置中更早的正数阈值。上下文留空时参考原配置的同名模型窗口，未知时采用 96,000。关闭提前压缩表示沿用原配置或 Codex 默认行为，不禁用 Codex 自身压缩。恢复配置时原值还原。
3. **请求诊断**每 2 秒只读检查 `CODEX_HOME/config.toml` 中模型、推理等级、上下文、自动压缩、回合结束压缩和工具输出等顶层值；显示建议，不热改配置，不代表 profile、命令行或运行时最终生效值。最近 100 条记录只保留在内存，不存储密钥、请求正文、附件、回复或 URL 参数。直连与官方账号请求不经过切换器，无法监测其请求体。仅设置输出而未勾选监测时仍提示 413。
4. **本机 413** 表示未发往上游，可减少附件或调整本机上限（1–256 MiB）。**上游 413** 表示网关或服务商拒绝，提高本机上限无效。请减少图片、调低压缩阈值或联系服务商。token 数与实际字节数没有固定换算关系；单次大附件仍可能超限。若 `/responses/compact` 本身返回 413，建议新建会话，旧记录不删除。

点「添加 API」，填写可信的 Responses 兼容地址（按服务商要求包含 `/v1`）和密钥。修改地址或密钥后进入模型框会自动请求 `GET /models`，也可手填。上下文单位为 tokens；识图和推理档位需要服务商支持，默认参照 GPT-6.3-Astra 的 low，不支持时选「不发送」。选中条目点「编辑 API」，保存后需重新启用。完全退出 Codex 后切换，重启并新建对话。点「恢复原配置」可以退出 API 模式。仅支持 Chat Completions 的服务需另行适配。

API 模式不替换登录文件，使用 `model_catalog_json` 和 `config.toml` 的托管区，请勿手动修改该区。`api-profiles.dat` 由 Windows 当前用户加密，启用时密钥会以明文写入 Codex 配置，切勿分享配置。

### 统一 Codex 会话历史

完全退出 Codex，勾选「统一 Codex 会话历史」。官方和第三方均使用 `custom` 标识。在此模式下新建一次会话，以后切换 API 或点「切回官方」后重启 Codex，即可继续这条共享会话。历史上下文可能随请求发送给当前提供商，只选可信服务。

仅开启开关不会改动旧对话。点「历史管理 / 待统一」，选择已有官方会话（`openai`）或本工具以前创建的 API 会话（`cas_*`），确认「立即统一历史」。以后启动只检查未统一的会话，不自动迁移。支持 Windows 10/11 系统 SQLite、标准 `state_5.sqlite` 和未归档的本地 JSONL。只更新索引及会话头中的供应商标识。原文件和原标识保存在 `$CODEX_HOME/cas-history-backups`，备份含聊天内容，切勿外传。

「恢复备份」按备份记录还原符合条件的会话绑定，保留新增消息，不影响原本为 `custom` 的会话。恢复后请关闭共享开关并选择对应原供应商。[CC Switch 来源及许可](THIRD-PARTY-NOTICES.md)。

### 注意

- 切换会覆盖 `~/.codex/auth.json`，支持 `CODEX_HOME` 环境变量
- 切换前**必须完全退出 Codex**——程序会检测 `codex` / `Codex` 进程，运行中会阻止切换
- `codex-accounts.json` 里是登录 token，等同密码，不要提交到仓库或外传
- 别在两台机器上同时用同一个账号快照：Codex 的 refresh token 是一次性的，会互相顶掉登录态

### 从源码构建

安装 .NET SDK 8 后可在 PowerShell 中运行 `./tools/build.ps1 build`。运行 `./tools/build.ps1 test` 可使用虚构账号和模拟接口测试窗体并生成预览。也可以直接使用 Roslyn 编译。

```bat
csc /nologo /target:winexe /optimize+ /platform:x64 ^
    /win32icon:src\app.ico /win32manifest:src\app.manifest ^
    /resource:src\app.ico,CodexAccountSwitcher.app.ico ^
    /out:CodexAccountSwitcher.exe ^
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll /r:System.Core.dll ^
    /r:System.Net.Http.dll /r:System.Web.Extensions.dll ^
    /resource:THIRD-PARTY-NOTICES.md,ThirdPartyNotices ^
    src\Program.cs src\Quota.cs src\Api.cs src\ApiConfig.cs src\OutputRelay.cs src\RequestHealth.cs src\History.cs src\HistoryDialog.cs src\Help.cs
```

请使用 Visual Studio 2022 开发者命令提示符（Roslyn）。重新生成图标：

```bat
csc /nologo /target:exe /r:System.Drawing.dll /out:IconGen.exe src\IconGen.cs
IconGen.exe .
```

### 开源协议

[MIT](LICENSE)

### 帮助（内置使用说明）

主窗口右上方新增 **「帮助」** 按钮，点击即可打开内置的《详细使用说明》。说明内容覆盖：快速开始、主界面按钮、多账号切换、第三方 API 配置、统一历史会话、历史备份恢复、常见问题与注意事项。

源码中说明文本位于 `src/Help.cs`，同时提供独立的 `docs/使用说明.md` 文档供查看。
