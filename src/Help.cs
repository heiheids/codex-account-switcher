using System;
using System.Drawing;
using System.Windows.Forms;

namespace CodexAccountSwitcher
{
    internal sealed class HelpDialog : Form
    {
        private const string Guide = @"Codex 账号切换  —  详细使用说明

════════════════════════════════════════
一、快速开始（三步）
════════════════════════════════════════
1. 登录账号 A → 打开本程序 → 点「保存当前账号」
2. 完全退出 Codex（含托盘图标）→ 登录账号 B → 再点「保存当前账号」
3. 以后切号：完全退出 Codex → 选中条目 → 点「切换选中账号」（或双击）

※ 切换前必须先完全退出 Codex，程序检测到 Codex 运行时也会阻止切换。

════════════════════════════════════════
二、主界面按钮说明
════════════════════════════════════════
【保存当前账号】
  读取当前 Codex 的登录凭证（~/.codex/auth.json），保存为一个账号快照。
  自动解析邮箱、套餐（Plus/Pro/Team 等），可填写备注方便区分。

【导入 auth.json…】
  从备份文件或另一台电脑导出的 auth.json 导入账号。

【＋ 添加 API】
  添加第三方 API 配置（详见第四节）。

【恢复原配置 / 切回官方】
  未开启统一历史时：恢复切换到 API 之前的原始 Codex 配置。
  开启统一历史时：切回官方账号路由（custom → 官方）。

【在线查询额度 / 刷新】
  默认关闭。勾选后，程序使用已保存的官方账号向 ChatGPT 查询 Codex 用量。
  窗口可见时每 5 分钟更新，点「刷新」可立即重查。查询不会切换账号或续期登录。
  「当前生效」表示已选用的账号。「当前可用」反映服务端最近一次返回的额度状态。
  可用时倒计时指向下一次重置。受限时指向预计恢复时间，多个周期用尽时取最晚时间。
  倒计时归零会重新查询。剩余比例取各周期最低值，悬停可查看各周期详情。
  额外点数单独提示。查询失败时额度显示未知。API Key 和第三方 API 不支持查询。
  「刷新」也会重新扫描 Codex 当前登录状态、API 列表和会话历史。

【切换选中账号 / 启用选中 API】
  普通账号：把该账号凭证写回 auth.json 完成切换。
  第三方 API：把 Codex 配置切换到该 API。

【修改备注 / 编辑 API】
  选中普通账号时显示「修改备注」；选中 API 条目时显示「编辑 API」，
  可修改地址、密钥、模型、上下文、识图、推理等级。

【删除】
  删除选中的账号快照或 API 配置（不影响当前登录）。

【打开数据目录】
  打开程序所在目录，账号数据保存在此。

【历史管理】
  统一历史会话、迁移旧会话、恢复备份（详见第五节）。

【统一 Codex 会话历史】复选框（右上角）
  让官方账号和第三方 API 共用同一个供应商标识。
  开启后会自动弹出历史管理窗口；只开启开关不会改动旧对话。

════════════════════════════════════════
三、多账号切换
════════════════════════════════════════
• 每个账号保存为一个快照，列表标注「● 当前生效」。
• 切换前当前登录的账号会自动保存，不会丢失。
• 同一邮箱在不同工作区（不同 chatgpt_account_id）算两个账号。
• 切换完成需重新打开 Codex（桌面版/CLI）生效。

════════════════════════════════════════
四、第三方 API 配置
════════════════════════════════════════
点「＋ 添加 API」填写：
  • 配置名称：自定义名称（可留空，默认用域名）
  • Base URL：OpenAI Responses 兼容地址，例如
      https://api.example.com/v1
    （按服务商要求包含 /v1；工具会自动忽略 /models、/responses 等后缀）
  • API Key：你的密钥（列表使用 Windows 加密保存）
  • 获取模型：修改地址或密钥后，点击模型输入框会自动请求
      GET {Base URL}/models
    也可手动输入模型 ID。获取失败会在下方显示具体原因。
  • 上下文：可选，默认单位 M（1 M = 1,000,000 tokens），留空使用默认值。
  • 最大输出：默认单位 K（1 K = 1,000 tokens），不能超过已填的上下文。
    两项均可切换到 tokens，或直接输入 0.5M、8.192K，右侧显示实际 token 数。
    设置最大输出时本机转发添加 max_output_tokens，服务商需支持该参数。
  • 413 推荐设置：0.128 M 上下文、75% 提前压缩、128 MiB 上限并开启监测。
    保存后完全退出 Codex，重新启用 API，再启动 Codex。原压缩阈值更小时沿用原值。
  • 监测请求或设置最大输出时需保持切换器运行。关闭监测且清空最大输出可直连。
  • 请求诊断：只读跟踪顶层配置，显示压缩建议及最近 100 条记录，不保存请求正文。
  • 识图：勾选后允许图片输入（需服务商和模型支持）
  • 推理等级：low / medium / high / xhigh / max / ultra / persistent
    默认与 GPT-6.3-Astra 相同（low）；服务商不支持时选「不发送」

保存后在列表中选中该 API，点「启用选中 API」。
只支持 Chat Completions 的接口需要服务商提供 Responses 兼容端点。

※ config.toml 中含直连密钥或本机转发令牌，请勿分享。

════════════════════════════════════════
五、统一 Codex 会话历史
════════════════════════════════════════
目的：官方账号和第三方 API 共用同一个供应商标识（custom），
      切换后再继续对话不会提示「已达使用上限」或供应商不匹配。

步骤：
  1. 完全退出 Codex
  2. 勾选「统一 Codex 会话历史」→ 弹出历史管理窗口
  3. 勾选「已有官方会话」「本工具之前创建的第三方 API 会话」
  4. 点「立即统一历史」，确认并等待完成
  5. 启用你的 API，重启 Codex，即可继续原来的对话

说明：
  • 程序会自动备份原会话文件和供应商记录到
    ~/.codex/cas-history-backups（含聊天内容，切勿外传）
  • 只修改会话索引和会话头中的供应商标识，不改聊天正文
  • 新产生的未统一会话会在主界面显示「待统一(N)」，需手动处理
  • 支持跳过归档、缺失或不支持的会话
  • 中途失败会自动回滚已完成的修改

恢复备份：
  在「历史管理」中点击「恢复备份」，把会话恢复为迁移前的原始供应商。
  恢复后请关闭统一历史开关，并选择对应原供应商继续对话。
  已恢复的会话不会丢失迁移后新增的消息。

════════════════════════════════════════
六、常见问题
════════════════════════════════════════
Q：切换后提示「已达使用上限」？
A：旧会话仍绑定原供应商。开启统一历史并迁移旧会话，或新建对话。

Q：续聊时报 413 Payload Too Large？
A：查看「请求诊断」。本机 413 可调整请求体上限（1–256 MiB）；上游 413
   需减少附件、提前压缩或联系服务商。若压缩本身也失败，请新建会话。
   仅经过本机转发的请求可以定位来源；压缩 token 阈值不等于字节限制。

Q：模型获取失败？
A：检查 Base URL 是否需要 /v1、密钥是否正确、接口是否按 Responses
   协议兼容。新版已修复 HTTPS 连接问题并显示具体错误原因。

Q：切换时提示 Codex 正在运行？
A：完全退出 Codex（包括系统托盘图标），再点切换。

Q：数据保存在哪里？
A：账号列表保存在程序同目录 codex-accounts.json（明文，含 token）；
   API 列表保存在 api-profiles.dat（Windows 加密）；
   历史备份保存在 ~/.codex/cas-history-backups。

Q：程序能随身带走吗？
A：可以，把 exe 和同目录的账号数据一起复制到 U 盘即可。
   注意同一账号不要在两台电脑同时登录，否则登录态会互相顶掉。

════════════════════════════════════════
七、注意事项
════════════════════════════════════════
• 切换前必须完全退出 Codex，否则可能写坏登录态。
• 账号快照和 API 密钥等同于登录凭证，请勿外传或提交到仓库。
• 继续历史对话时，历史上下文可能发送给当前 API 服务商，请确保可信。
• 程序使用系统自带 .NET Framework 4.x，无需安装额外运行库。
";
        public HelpDialog()
        {
            Text = "使用说明";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 560);
            MinimumSize = new Size(600, 420);
            BackColor = Color.White;

            var box = new RichTextBox
            {
                ReadOnly = true,
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Fill,
                Font = new Font("Microsoft YaHei UI", 9.5f),
                BackColor = Color.White,
                ForeColor = Color.FromArgb(30, 32, 40),
                Text = Guide,
                DetectUrls = false,
                WordWrap = true,
                ScrollBars = RichTextBoxScrollBars.Vertical
            };
            // 加粗标题行
            string[] lines = Guide.Split('\n');
            int pos = 0;
            foreach (string line in lines)
            {
                if (line.StartsWith("Codex 账号切换") || line.StartsWith("═") || (line.StartsWith("【") && line.EndsWith("】")))
                {
                    box.Select(pos, line.Length);
                    box.SelectionFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
                }
                pos += line.Length + 1;
            }
            box.Select(0, 0);

            var closeBtn = new Button
            {
                Text = "关闭",
                Size = new Size(90, 32),
                Dock = DockStyle.Right,
                DialogResult = DialogResult.Cancel
            };
            var panel = new Panel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8, 8, 12, 8) };
            panel.Controls.Add(closeBtn);

            Controls.Add(box);
            Controls.Add(panel);
            AcceptButton = closeBtn;
            CancelButton = closeBtn;
        }
    }
}
