using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CodexAccountSwitcher
{
    internal sealed class RowInfo
    {
        public Account Account;
        public string Label;
        public string Plan;
        public string Status;
        public string Note;
        public bool IsCurrent;
        public bool IsManual;
        public Quota Usage;
        public long NextCheck;
        public bool Checking;
    }

    internal static class Native
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }

    internal static class ExitFlag
    {
        public static bool Called;
    }

    internal sealed class Account
    {
        public string Id;
        public string Email;
        public string Plan;
        public string Note;
        public string AuthJson;
        internal ApiProfile Api;
        public bool Manual;
        public string ManualKey;
        public DateTime AddedAt;
    }

    internal static class Paths
    {
        public static string Home
        {
            get
            {
                var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
                return string.IsNullOrEmpty(codexHome)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
                    : codexHome;
            }
        }
        public static string AuthFile { get { return Path.Combine(Home, "auth.json"); } }
        public static string DataDir
        {
            get { return Path.Combine(ExeDir, "CodexAccountSwitcher"); }
        }

        public static string ExeDir
        {
            get
            {
                try
                {
                    var m = System.Diagnostics.Process.GetCurrentProcess().MainModule;
                    if (m != null && !string.IsNullOrEmpty(m.FileName)) return Path.GetDirectoryName(m.FileName);
                }
                catch { }
                try
                {
                    var asm = System.Reflection.Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(asm)) return Path.GetDirectoryName(asm);
                }
                catch { }
                return AppDomain.CurrentDomain.BaseDirectory;
            }
        }

        public static void AtomicWrite(string path, string content)
        {
            WriteAllBytes(path, new UTF8Encoding(false).GetBytes(content));
        }

        public static void WriteAllBytes(string path, byte[] data)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllBytes(tmp, data);
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            } finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }

    internal static class Store
    {
        private static List<Account> Normalize(IEnumerable<Account> src)
        {
            var r = new List<Account>();
            if (src == null) return r;
            foreach (var a in src)
            {
                if (a == null) continue;
                if (string.IsNullOrEmpty(a.Id)) a.Id = Guid.NewGuid().ToString("N");
                if (a.AuthJson == null) a.AuthJson = "";
                r.Add(a);
            }
            return r;
        }

        public static List<Account> Clone(List<Account> list)
        {
            var r = new List<Account>();
            if (list == null) return r;
            foreach (var a in list)
            {
                if (a == null) continue;
                r.Add(new Account { Id = a.Id, Email = a.Email, Plan = a.Plan, Note = a.Note, AuthJson = a.AuthJson, Manual = a.Manual, ManualKey = a.ManualKey, AddedAt = a.AddedAt });
            }
            return r;
        }

        public static List<Account> Load()
        {
            try
            {
                var pfile = Path.Combine(Paths.ExeDir, "codex-accounts.json");
                if (!File.Exists(pfile)) return new List<Account>();
                var txt = File.ReadAllText(pfile, Encoding.UTF8);
                var pl = Json.Deserialize<List<Account>>(txt);
                return Normalize(pl);
            }
            catch { return new List<Account>(); }
        }

        public static void Save(List<Account> list)
        {
            try
            {
                Paths.AtomicWrite(Path.Combine(Paths.ExeDir, "codex-accounts.json"), Json.Serialize(Normalize(list)));
            }
            catch (Exception ex) { throw new IOException("账号列表保存失败：" + ex.Message, ex); }
        }
    }
    internal sealed class AuthInfo
    {
        public string Email = "", Plan = "", AccountId = "", Raw = "", Error = "";
        internal string AccessToken;

        public string Fingerprint
        {
            get
            {
                if (string.IsNullOrEmpty(Raw)) return "";
                using (var sha = SHA256.Create())
                {
                    var h = sha.ComputeHash(Encoding.UTF8.GetBytes(Raw));
                    var sb = new StringBuilder();
                    for (int i = 0; i < 12; i++) sb.Append(h[i].ToString("x2"));
                    return sb.ToString();
                }
            }
        }

        public static AuthInfo Parse(string json)
        {
            var r = new AuthInfo { Raw = json ?? "" };
            if (string.IsNullOrWhiteSpace(json)) { r.Error = "文件为空"; return r; }
            Dictionary<string, object> root;
            try { root = Json.Deserialize<Dictionary<string, object>>(json); }
            catch { r.Error = "不是有效的 JSON 文件"; return r; }
            if (root == null) { r.Error = "文件内容为空"; return r; }

            object tokensObj;
            if (root.TryGetValue("tokens", out tokensObj) && tokensObj is Dictionary<string, object>)
            {
                var tokens = (Dictionary<string, object>)tokensObj;
                if (tokens.TryGetValue("access_token", out var access)) r.AccessToken = access as string;
                object idObj;
                if (tokens.TryGetValue("id_token", out idObj) && idObj is string)
                {
                    var claims = JwtClaims(idObj as string);
                    if (claims != null)
                    {
                        object v;
                        if (claims.TryGetValue("email", out v)) r.Email = v as string ?? "";
                        Dictionary<string, object> ai;
                        if (claims.TryGetValue("https://api.openai.com/auth", out v) && v is Dictionary<string, object>)
                        {
                            ai = (Dictionary<string, object>)v;
                            object p;
                            if (ai.TryGetValue("chatgpt_plan_type", out p)) r.Plan = p as string ?? "";
                            if (ai.TryGetValue("chatgpt_account_id", out p)) r.AccountId = p as string ?? "";
                        }
                    }
                }
                if (string.IsNullOrEmpty(r.AccountId) && tokens.TryGetValue("account_id", out var id))
                    r.AccountId = id as string ?? "";
                return r;
            }

            object apiKey;
            if (root.TryGetValue("OPENAI_API_KEY", out apiKey) && apiKey is string && !string.IsNullOrEmpty((string)apiKey))
            {
                r.Plan = "API";
                r.AccountId = "apikey:" + ShaPrefix((string)apiKey);
                r.Email = "";
                return r;
            }

            object mode;
            if (root.TryGetValue("auth_mode", out mode) && mode is string)
            {
                r.Plan = (string)mode;
                r.AccountId = "mode:" + ShaPrefix(json);
                return r;
            }

            r.Error = "无法识别该 auth.json（没有 tokens / API Key）";
            return r;
        }

        private static string ShaPrefix(string s)
        {
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder();
                for (int i = 0; i < 6; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static Dictionary<string, object> JwtClaims(string jwt)
        {
            try
            {
                if (string.IsNullOrEmpty(jwt)) return null;
                var parts = jwt.Split('.');
                if (parts.Length < 2) return null;
                var b = parts[1].Replace('-', '+').Replace('_', '/');
                while (b.Length % 4 != 0) b += "=";
                return Json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Convert.FromBase64String(b)));
            }
            catch { return null; }
        }
    }

    internal sealed class Toast : Form
    {
        private readonly System.Windows.Forms.Timer timer;
        public Toast(string text)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(34, 34, 34);
            var lbl = new Label
            {
                Text = text,
                ForeColor = Color.White,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            Controls.Add(lbl);
            var sz = TextRenderer.MeasureText(text, lbl.Font);
            ClientSize = new Size(Math.Max(180, sz.Width + 40), 44);
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);
            timer = new System.Windows.Forms.Timer { Interval = 2200 };
            timer.Tick += (s, e) => { timer.Stop(); Close(); };
        }
        protected override void OnShown(EventArgs e) { base.OnShown(e); timer.Start(); }
        protected override void OnFormClosed(FormClosedEventArgs e) { timer.Dispose(); base.OnFormClosed(e); }
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;
                cp.ExStyle |= 0x08000000 | 0x80;
                return cp;
            }
        }
    }

    internal sealed class AccountGrid : DataGridView
    {
        static readonly Color Green = Color.FromArgb(0, 111, 75);
        static readonly Color Muted = Color.FromArgb(89, 100, 118);
        static readonly Color Red = Color.FromArgb(183, 43, 43);
        static readonly Color Amber = Color.FromArgb(160, 91, 12);

        public AccountGrid()
        {
            DoubleBuffered = true;
            ReadOnly = true;
            AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = false;
            RowHeadersVisible = MultiSelect = EnableHeadersVisualStyles = false;
            SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            BackgroundColor = Color.White;
            GridColor = Color.FromArgb(229, 234, 241);
            BorderStyle = BorderStyle.FixedSingle;
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            ColumnHeadersHeight = 36;
            RowTemplate.Height = 42;
            DefaultCellStyle = new DataGridViewCellStyle {
                ForeColor = Muted, SelectionForeColor = Muted, SelectionBackColor = Color.FromArgb(228, 241, 255),
                Padding = new Padding(8, 0, 0, 0), WrapMode = DataGridViewTriState.False
            };
            ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
                BackColor = Color.FromArgb(235, 240, 247), ForeColor = Color.FromArgb(56, 72, 93),
                Alignment = DataGridViewContentAlignment.MiddleLeft, Padding = DefaultCellStyle.Padding,
                WrapMode = DataGridViewTriState.False, Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold)
            };
            AddColumn("account", "账号", 280, 145);
            AddColumn("plan", "类型", 90, 64);
            AddColumn("status", "状态", 123, 97);
            AddColumn("availability", "当前可用", 127, 100);
            AddColumn("countdown", "重置倒计时", 144, 120);
            AddColumn("balance", "额度已清零", 143, 119);
            AddColumn("note", "备注", 143, 85);
            Columns["countdown"].ToolTipText = "受限时显示预计恢复倒计时，可用时显示下次重置倒计时";
            Columns["balance"].ToolTipText = "显示套餐额度。多个周期取剩余比例最低的一项";
        }

        private void AddColumn(string name, string title, int weight, int minimum)
        {
            Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = title, FillWeight = weight,
                MinimumWidth = minimum, SortMode = DataGridViewColumnSortMode.NotSortable });
        }

        static void Tint(DataGridViewCell cell, Color color)
        {
            cell.Style.ForeColor = cell.Style.SelectionForeColor = color;
        }

        public void AddAccount(RowInfo info)
        {
            int index = Rows.Add(info.Label, info.Plan, info.Status, null, null, null, info.Note);
            var cells = Rows[index].Cells;
            Tint(cells["account"], info.IsCurrent ? Green : Color.FromArgb(28, 40, 56));
            Tint(cells["status"], info.IsCurrent ? Green : info.IsManual ? Amber : Muted);
        }

        public void ShowUsage(int index, Quota usage, long now)
        {
            var cells = Rows[index].Cells;
            cells["availability"].Value = usage.Availability;
            cells["countdown"].Value = usage.Countdown(now);
            cells["balance"].Value = usage.Balance;
            var color = usage.Usable == true ? Green : usage.Usable == false ? Red : Muted;
            Tint(cells["availability"], color);
            Tint(cells["balance"], usage.Usable == false ? Red : Muted);
            Tint(cells["countdown"], usage.Usable == false ? Amber : Muted);
            foreach (string key in new[] { "availability", "countdown", "balance" }) cells[key].ToolTipText = usage.Detail;
        }
    }

    internal static class Prompt
    {
        public static string Ask(IWin32Window owner, string title, string label, string initial)
        {
            using (var f = new Form())
            {
                f.Text = title;
                f.Font = new Font("Microsoft YaHei UI", 9.5f);
                f.ClientSize = new Size(360, 150);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = false;
                f.MinimizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.BackColor = Color.White;
                var lbl = new Label { Text = label, Location = new Point(18, 16), AutoSize = true, ForeColor = Color.FromArgb(60, 64, 72) };
                var tb = new TextBox { Location = new Point(18, 44), Size = new Size(324, 28), Text = initial ?? "", Font = new Font("Microsoft YaHei UI", 10.5f) };
                var ok = new Button { Text = "保存", Location = new Point(174, 98), Size = new Size(82, 32), DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "取消", Location = new Point(260, 98), Size = new Size(82, 32), DialogResult = DialogResult.Cancel };
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                f.Controls.Add(lbl); f.Controls.Add(tb); f.Controls.Add(ok); f.Controls.Add(cancel);
                return f.ShowDialog(owner) == DialogResult.OK ? tb.Text.Trim() : null;
            }
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly AccountGrid list;
        private readonly System.Net.Http.HttpClient quotaClient;
        private readonly CheckBox online = new CheckBox { Text = "在线查询额度", AutoSize = true };
        private readonly System.Windows.Forms.Timer quotaTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private CancellationTokenSource queries;

        private readonly Label status;
        private readonly NotifyIcon tray;
        private readonly Icon appIcon;
        private readonly Button switchBtn;
        private readonly Button editBtn, restoreBtn, historyBtn;
        private readonly CheckBox unified = new CheckBox { Text="统一 Codex 会话历史", AutoSize=true, AutoCheck=false, Anchor=AnchorStyles.Top | AnchorStyles.Right };
        private bool switching;
        private readonly bool silent;
        private bool applyingSelection;
        private List<RowInfo> rows = new List<RowInfo>();
        private string selectedId;

        private static readonly Color Accent = Color.FromArgb(0, 120, 212);
        private static readonly Color TextMain = Color.FromArgb(28, 32, 40);
        private static readonly Color TextMuted = Color.FromArgb(108, 114, 124);

        public MainForm(bool startHidden, bool silent, System.Net.Http.HttpClient quotaClient = null)
        {
            this.silent = silent;
            this.quotaClient = quotaClient;

            Text = "Codex 账号切换";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1100, 640);
            MinimumSize = new Size(910, 480);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(245, 246, 249);
            appIcon = MakeIcon();
            Icon = appIcon;

            var title = new Label
            {
                Text = "Codex 账号切换",
                Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold),
                ForeColor = TextMain,
                Location = new Point(20, 12),
                AutoSize = true
            };
            Controls.Add(title);
            unified.Location = new Point(ClientSize.Width - 275, 17);
            Controls.Add(unified);
            unified.Click += (s,e) => {
                if(HasCodexRunning()) { SetStatus("请完全退出 Codex 后再更改统一历史设置。",true); return; }
                bool enable=!unified.Checked;
                string notice=enable ? "开启后，官方账号与第三方 API 将使用同一个 custom 供应商标识。\n继续共享对话时，历史消息和代码可能发送到当前服务商。\n\n下一步可选择是否统一旧会话。仅开启此开关不会修改历史。" : "关闭后恢复独立供应商标识。共享模式创建的会话仍绑定 custom，可能需要重新开启才能继续。";
                if(MessageBox.Show(this,notice,"统一 Codex 会话历史",MessageBoxButtons.OKCancel,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
                if(HasCodexRunning() || ApiConfig.Unified==enable) { RefreshList(); return; }
                ApiConfig.SetUnified(enable);
                RefreshList();
                if(enable) OpenHistory();
                else SetStatus("已关闭。需要还原旧会话的原绑定时，请点击「历史管理」→「恢复备份」。");
            };

            var hint = new Label
            {
                Text = "双击账号即可切换，切换前请完全退出 Codex。悬停在额度上可查看各周期用量和重置时间。",
                ForeColor = TextMuted,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Location = new Point(20, 42),
                AutoSize = true
            };
            Controls.Add(hint);

            var addBtn = MakeButton("＋ 保存当前账号", 20, 68, 140);
            addBtn.BackColor = Accent;
            addBtn.ForeColor = Color.White;
            addBtn.FlatAppearance.BorderColor = Accent;
            addBtn.Click += (s, e) => OnSaveCurrent();
            Controls.Add(addBtn);

            var importBtn = MakeButton("导入 auth.json…", 168, 68, 128);
            importBtn.Click += (s, e) => OnImport();
            Controls.Add(importBtn);

            var apiBtn = MakeButton("＋ 添加 API", 304, 68, 106);
            apiBtn.Click += (s,e) => EditApi(null);
            Controls.Add(apiBtn);
            restoreBtn = MakeButton("恢复原配置",418,68,100);
            restoreBtn.Click += (s,e) => SwitchApi(null);
            Controls.Add(restoreBtn);
            var diagnostics = MakeButton("请求诊断",526,68,100);
            diagnostics.Click += (s,e) => { using (var dialog = new RequestDialog()) dialog.ShowDialog(this); };
            Controls.Add(diagnostics);
            online.Location = new Point(ClientSize.Width - 218, 74);
            online.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            online.CheckedChanged += (s, e) => RestartQueries();
            Controls.Add(online);
            var refreshBtn = MakeButton("刷新", ClientSize.Width - 94, 68, 74);
            refreshBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            refreshBtn.Click += (s, e) => RefreshList();
            Controls.Add(refreshBtn);

            list = new AccountGrid
            {
                Location = new Point(20, 114),
                Size = new Size(ClientSize.Width - 40, ClientSize.Height - 202),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            list.CurrentCellChanged += (s, e) =>
            {
                if (applyingSelection) return;
                selectedId = SelectedAccount?.Id;
                UpdateButtons();
            };
            list.CellMouseDoubleClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left && e.RowIndex >= 0) OnSwitch(rows[e.RowIndex].Account);
            };
            list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    var a = SelectedAccount;
                    if (a != null) OnSwitch(a);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };
            Controls.Add(list);

            int actionsY = ClientSize.Height - 72;
            switchBtn = MakeButton("切换选中账号", 20, actionsY, 150);
            switchBtn.BackColor = Color.FromArgb(232, 241, 252);
            switchBtn.FlatAppearance.BorderColor = Accent;
            switchBtn.ForeColor = Color.FromArgb(0, 95, 176);
            switchBtn.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            switchBtn.Click += (s, e) => { var a = SelectedAccount; if (a != null) OnSwitch(a); };
            Controls.Add(switchBtn);

            editBtn = MakeButton("修改备注", 178, actionsY, 94);
            editBtn.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            editBtn.Click += (s,e) => { if(SelectedAccount?.Api != null) EditApi(SelectedAccount.Api); else OnRename(); };
            Controls.Add(editBtn);

            var delBtn = MakeButton("删除", 280, actionsY, 76);
            delBtn.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            delBtn.Click += (s, e) => OnDelete();
            Controls.Add(delBtn);

            var openBtn = MakeButton("打开数据目录", ClientSize.Width - 250, actionsY, 120);
            openBtn.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            openBtn.Click += (s, e) => { try { Process.Start("explorer.exe", Paths.ExeDir); } catch { } };
            Controls.Add(openBtn);
            historyBtn=MakeButton("历史管理",ClientSize.Width - 122,actionsY,102);
            historyBtn.Anchor=AnchorStyles.Bottom | AnchorStyles.Right;
            historyBtn.Click+=(s,e)=>OpenHistory();
            Controls.Add(historyBtn);

            status = new Label
            {
                AutoSize = false,
                Location = new Point(20, ClientSize.Height - 32),
                Size = new Size(ClientSize.Width - 40, 22),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = TextMuted,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(status);

            var helpBtn = MakeButton("帮助", ClientSize.Width - 94, 12, 74);
            helpBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            helpBtn.Click += (s, e) => { using (var dlg = new HelpDialog()) dlg.ShowDialog(this); };
            Controls.Add(helpBtn);

            var menu = new ContextMenuStrip();
            menu.Items.Add("显示主窗口", null, (s, e) => ShowMain());
            menu.Items.Add("保存当前账号", null, (s, e) => { ShowMain(); OnSaveCurrent(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => ExitApp());
            tray = new NotifyIcon { Icon = appIcon, Text = "Codex 账号切换", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => ShowMain();

            quotaTimer.Tick += (s,e) => UpdateQuotas();
            VisibleChanged += (s,e) => RestartQueries();
            Resize += (s,e) => { if (quotaTimer.Enabled != CanQuery) RestartQueries(); };
            Disposed += (s,e) => { queries?.Cancel(); queries?.Dispose(); quotaTimer.Dispose(); };
            RefreshList();
            try { ApiConfig.ResumeRelay(); }
            catch (Exception) { SetStatus("本机转发未启动。请完全退出 Codex，然后重新启用该 API。", true); }
            var monitor = new System.Windows.Forms.Timer { Interval = 2000 };
            long lastAlert = 0;
            monitor.Tick += (s,e) => {
                RequestHealth.ObserveSettings();
                var alert = RequestHealth.LastError;
                if (alert != null && alert.Sequence > lastAlert) {
                    lastAlert = alert.Sequence;
                    SetStatus(alert.Description + "  ·  点击「请求诊断」查看建议", true);
                    if (!Visible) tray.ShowBalloonTip(4000, "Codex 请求过大", alert.Description, ToolTipIcon.Warning);
                }
            };
            monitor.Start();
            Disposed += (s,e) => monitor.Dispose();
            Disposed += (s,e) => ApiConfig.StopRelay();

            if (startHidden)
            {
                Shown += (s, e) => BeginInvoke((Action)(() =>
                {
                    if (silent || rows.Count > 0 || File.Exists(Paths.AuthFile)) Hide();
                }));
            }
        }

        private Account SelectedAccount
        {
            get
            {
                var si = list.CurrentCell?.RowIndex ?? -1;
                return si >= 0 && si < rows.Count ? rows[si].Account : null;
            }
        }
        private void ShowMain()
        {
            RefreshList();
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        private void ExitApp()
        {
            if (ApiConfig.Relaying && MessageBox.Show(this, "退出会停止本机转发，当前 API 将无法连接。下次使用 Codex 前请先启动切换器。\n\n仍要退出吗？",
                "停止本机转发", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            ExitFlag.Called = true;
            tray.Visible = false;
            tray.Dispose();
            Close();
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason != CloseReason.WindowsShutDown && !ExitFlag.Called)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            tray.Visible = false;
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { tray.Visible = false; tray.Dispose(); } catch { }
            base.OnFormClosed(e);
        }

        private Icon MakeIcon()
        {
            try
            {
                var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("CodexAccountSwitcher.app.ico");
                if (stream != null) using (stream) return new Icon(stream, 32, 32);
            }
            catch { }
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (var b = new SolidBrush(Accent)) g.FillEllipse(b, 1, 1, 30, 30);
                    using (var pen = new Pen(Color.White, 3f))
                    {
                        pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                        g.DrawLine(pen, 9, 11, 23, 11);
                        g.DrawLine(pen, 9, 21, 23, 21);
                    }
                }
                var h = bmp.GetHicon();
                var ic = (Icon)Icon.FromHandle(h).Clone();
                Native.DestroyIcon(h);
                return ic;
            }
        }

        private static Button MakeButton(string text, int x, int y, int w)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = TextMain,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
                Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(206, 211, 220);
            return b;
        }

        private void SetStatus(string text, bool error = false)
        {
            status.ForeColor = error ? Color.FromArgb(190, 40, 40) : TextMuted;
            status.Text = text;
        }

        private void UpdateButtons()
        {
            var has = SelectedAccount != null;
            editBtn.Enabled = has;
            editBtn.Text = SelectedAccount?.Api == null ? "修改备注" : "编辑 API";
            switchBtn.Text = SelectedAccount?.Api == null ? "切换选中账号" : "启用选中 API";
            switchBtn.Enabled = has;
            switchBtn.BackColor = has ? Color.FromArgb(232, 241, 252) : Color.FromArgb(238, 239, 242);
            switchBtn.ForeColor = has ? Color.FromArgb(0, 95, 176) : Color.FromArgb(160, 164, 172);
        }

        private static string TryRead(string path)
        {
            try { return File.ReadAllText(path, Encoding.UTF8); }
            catch { return ""; }
        }

        private static string PlanText(Account a)
        {
            var plan = a.Manual ? a.Plan : AuthInfo.Parse(a.AuthJson ?? "").Plan;
            if (string.IsNullOrEmpty(plan)) return "—";
            switch (plan.ToLowerInvariant())
            {
                case "plus": return "Plus";
                case "pro": return "Pro";
                case "team": return "Team";
                case "business": return "Business";
                case "enterprise": return "Enterprise";
                case "edu": return "Edu";
                case "free": return "Free";
                case "api": return "API Key";
                default: return plan;
            }
        }

        private static string AccountKey(AuthInfo info)
        {
            if (!string.IsNullOrEmpty(info.AccountId)) return info.AccountId;
            if (!string.IsNullOrEmpty(info.Email)) return "email:" + info.Email.ToLowerInvariant();
            return "";
        }

        private static string Label(Account a)
        {
            if (!string.IsNullOrEmpty(a.Email)) return a.Email;
            if (a.Manual && !string.IsNullOrEmpty(a.Note)) return a.Note;
            if (a.Manual && !string.IsNullOrEmpty(a.Plan)) return "(" + PlanText(a) + ")";
            return "(未识别账号)";
        }

        private void RefreshList()
        {
            var accounts = Store.Clone(Store.Load());
            var active = ApiConfig.Active;
            unified.Checked=ApiConfig.Unified;
            historyBtn.Text="历史管理";
            if(unified.Checked) {
                try {
                    int pending=History.Inspect().Count(x=>x.Eligible);
                    if(pending>0) historyBtn.Text="待统一 ("+pending+")";
                } catch(Exception) { historyBtn.Text="检查历史"; }
            }
            restoreBtn.Text=unified.Checked?"切回官方":"恢复原配置";
            restoreBtn.Enabled = active != "";
            var curInfo = File.Exists(Paths.AuthFile) ? AuthInfo.Parse(TryRead(Paths.AuthFile)) : null;
            var curKey = curInfo != null && !string.IsNullOrEmpty(curInfo.Raw) && string.IsNullOrEmpty(curInfo.Error) ? AccountKey(curInfo) : "";
            var curHash = curInfo != null && string.IsNullOrEmpty(curInfo.Error) ? curInfo.Fingerprint : "";

            var newRows = new List<RowInfo>();
            var currentId = "";
            foreach (var a in accounts)
            {
                if (a == null) continue;
                var info = a.Manual ? null : AuthInfo.Parse(a.AuthJson ?? "");
                var key = info != null ? AccountKey(info) : (a.ManualKey ?? "");
                var isCurrent = !string.IsNullOrEmpty(curHash) && info != null && info.Fingerprint == curHash;
                if (!isCurrent && !string.IsNullOrEmpty(curKey) && curKey == key) isCurrent = true;
                isCurrent = isCurrent && active == "";
                if (isCurrent) currentId = a.Id;
                newRows.Add(new RowInfo
                {
                    Account = a,
                    Label = Label(a),
                    Plan = PlanText(a),
                    Status = a.Manual ? "仅手动(无凭证)" : (isCurrent ? "● 当前生效" : "已保存"),
                    Note = a.Note ?? "",
                    IsCurrent = isCurrent,
                    IsManual = a.Manual
                });
            }

            string apiStatus = active == "" ? null : "第三方 API（可恢复原配置）";
            string error = null;
            try {
                foreach (var api in ApiProfile.Load()) {
                    bool current = active == api.Id;
                    var entry = new Account {Id = "api:" + api.Id, Api = api};
                    if(current) { currentId=entry.Id; apiStatus=api.Name + " · " + api.Model; }
                    string note = string.Join(" · ", new[] { api.MaxOutputTokens.HasValue ? "输出 ≤ " + api.MaxOutputTokens : null,
                        api.Effort, api.Vision ? "识图" : null }.Where(t => !string.IsNullOrEmpty(t)));
                    newRows.Add(new RowInfo { Account=entry, Label=api.Name + "  /  " + api.Model, Plan="API", Note=note, IsCurrent=current,
                        Status=current ? (ApiConfig.Current(api)?"● 当前生效":"● 待重新启用") : "已保存" });
                }
            } catch(Exception) { error="API 列表无法解密或读取，请检查当前 Windows 用户和数据文件。"; }
            var keptId = selectedId;
            int want = -1;
            if (keptId != null)
            {
                for (int i = 0; i < newRows.Count; i++) if (newRows[i].Account != null && newRows[i].Account.Id == keptId) { want = i; break; }
            }
            if (want < 0 && currentId != "")
            {
                for (int i = 0; i < newRows.Count; i++) if (newRows[i].Account != null && newRows[i].Account.Id == currentId) { want = i; break; }
            }
            if (want < 0 && newRows.Count > 0) want = 0;

            rows = newRows;
            try
            {
                applyingSelection = true;
                list.SuspendLayout();
                list.Rows.Clear();
                foreach (var item in rows) list.AddAccount(item);
                if (want >= 0) list.CurrentCell = list.Rows[want].Cells[0];
            }
            finally
            {
                list.ResumeLayout();
                applyingSelection = false;
            }
            selectedId = SelectedAccount?.Id;
            UpdateButtons();
            var curLabel = curInfo != null && !string.IsNullOrEmpty(curInfo.Email) ? curInfo.Email
                : (curInfo != null && !string.IsNullOrEmpty(curInfo.Plan) ? "(" + curInfo.Plan + ")" : "未登录");
            SetStatus(error ?? string.Format("共 {0} 项 · 当前：{1}", newRows.Count, apiStatus ?? (File.Exists(Paths.AuthFile) ? curLabel : "未登录")),error!=null);
            RestartQueries();
        }

        private bool CanQuery => online.Checked && Visible && WindowState != FormWindowState.Minimized;

        private void RestartQueries()
        {
            queries?.Cancel();
            queries?.Dispose();
            queries = CanQuery ? new CancellationTokenSource() : null;
            quotaTimer.Enabled = CanQuery;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                row.Checking = false;
                row.NextCheck = long.MaxValue;
                if (row.Account.Api != null || row.Plan == "API Key") row.Usage = new Quota("不支持查询", "—");
                else if (row.IsManual) row.Usage = new Quota("无凭证", "—", false);
                else
                {
                    row.Usage = new Quota(CanQuery ? "查询中…" : "未查询");
                    row.NextCheck = 0;
                }
                list.ShowUsage(i, row.Usage, 0);
            }
            if (CanQuery) UpdateQuotas();
        }

        private void UpdateQuotas()
        {
            if (queries == null) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Usage.Due(now))
                {
                    row.Usage = new Quota("复查中…");
                    list.ShowUsage(i, row.Usage, now);
                    row.NextCheck = 0;
                }
                else if (row.Usage.ResetAt > 0) list.Rows[i].Cells["countdown"].Value = row.Usage.Countdown(now);
                if (!row.Checking && now >= row.NextCheck) CheckQuota(i, row, queries.Token);
            }
        }

        private async void CheckQuota(int index, RowInfo row, CancellationToken token)
        {
            row.Checking = true;
            Quota result;
            try
            {
                var info = AuthInfo.Parse(row.Account.AuthJson);
                if (row.IsCurrent)
                {
                    // Codex may have renewed the current login since the snapshot was saved.
                    var live = AuthInfo.Parse(TryRead(Paths.AuthFile));
                    if (live.AccountId != "" && live.AccountId == info.AccountId) info = live;
                }
                result = string.IsNullOrWhiteSpace(info.AccessToken) || string.IsNullOrWhiteSpace(info.AccountId)
                    ? new Quota("缺少登录信息") : await QuotaClient.ReadAsync(info, token, quotaClient);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception) { result = new Quota("查询失败"); }
            // A list reload or a hidden window invalidates every outstanding row index.
            if (token.IsCancellationRequested || IsDisposed) return;
            row.Usage = result;
            row.Checking = false;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            row.NextCheck = now + 300;
            list.ShowUsage(index, result, now);
        }

        private void OnSaveCurrent()
        {
            if (HasCodexRunning())
            {
                if (MessageBox.Show(this, "检测到 Codex 正在运行。\n\n如果它正在刷新登录状态，保存的快照可能不是最新的。\n建议先完全退出 Codex（含托盘图标），再保存。\n\n是否仍然保存？", "提示", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
            }
            if (!File.Exists(Paths.AuthFile))
            {
                MessageBox.Show(this, "未找到当前登录文件：\n" + Paths.AuthFile + "\n\n请先在 Codex 里登录一个账号。", "保存账号", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var raw = TryRead(Paths.AuthFile);
            var info = AuthInfo.Parse(raw);
            if (!string.IsNullOrEmpty(info.Error))
            {
                MessageBox.Show(this, "当前 auth.json 无法识别：" + info.Error, "保存账号", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var key = AccountKey(info);
            if (string.IsNullOrEmpty(key))
            {
                MessageBox.Show(this, "无法从 auth.json 中识别账号", "保存账号", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var accounts = Store.Load();
            var existing = accounts.FirstOrDefault(a => !a.Manual && AccountKey(AuthInfo.Parse(a.AuthJson ?? "")) == key);
            if (existing == null)
                existing = accounts.FirstOrDefault(a => a.Manual && a.ManualKey == key);

            string msg;
            if (existing != null)
            {
                existing.AuthJson = raw;
                existing.Manual = false;
                existing.ManualKey = null;
                existing.Email = info.Email;
                existing.Plan = info.Plan;
                msg = "已更新账号 " + (string.IsNullOrEmpty(info.Email) ? "(API Key)" : info.Email);
            }
            else
            {
                var defaultNote = accounts.Any(a => !string.IsNullOrEmpty(info.Email) && a.Email == info.Email) ? "多工作区" : "";
                var note = AskText("保存账号", "备注（可选，方便区分账号）", defaultNote);
                if (note == null) return;
                accounts.Add(new Account
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Email = info.Email,
                    Plan = info.Plan,
                    Note = note,
                    AddedAt = DateTime.Now,
                    AuthJson = raw
                });
                msg = "已保存账号 " + (string.IsNullOrEmpty(info.Email) ? "(API Key)" : info.Email);
            }
            Store.Save(accounts);
            RefreshList();
            SetStatus(msg);
            new Toast(msg).Show();
        }

        private void OnImport()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要导入的 auth.json";
                dlg.Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*";
                dlg.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var raw = TryRead(dlg.FileName);
                var info = AuthInfo.Parse(raw);
                if (!string.IsNullOrEmpty(info.Error))
                {
                    MessageBox.Show(this, "无法导入：" + info.Error, "导入账号", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                var key = AccountKey(info);
                var accounts = Store.Load();
                var existing = accounts.FirstOrDefault(a => !a.Manual && AccountKey(AuthInfo.Parse(a.AuthJson ?? "")) == key);
                if (existing != null)
                {
                    existing.AuthJson = raw;
                    existing.Email = info.Email;
                    existing.Plan = info.Plan;
                    Store.Save(accounts);
                    RefreshList();
                    SetStatus("已更新导入的账号 " + (string.IsNullOrEmpty(info.Email) ? "(API Key)" : info.Email));
                    return;
                }
                var note = AskText("导入账号", "备注（可选，方便区分账号）", "");
                if (note == null) return;
                accounts.Add(new Account
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Email = info.Email,
                    Plan = info.Plan,
                    Note = note,
                    AddedAt = DateTime.Now,
                    AuthJson = raw
                });
                Store.Save(accounts);
                RefreshList();
                SetStatus("已导入账号 " + (string.IsNullOrEmpty(info.Email) ? "(API Key)" : info.Email));
            }
        }

        private void OnRename()
        {
            var a = SelectedAccount;
            if (a == null) { SetStatus("请先选中一个账号", true); return; }
            var note = AskText("修改备注", "备注 / 标签", a.Note ?? "");
            if (note == null) return;
            var accounts = Store.Load();
            var target = accounts.FirstOrDefault(x => x.Id == a.Id);
            if (target != null) { target.Note = note; Store.Save(accounts); }
            RefreshList();
        }

        private void OnDelete()
        {
            var a = SelectedAccount;
            if (a?.Api != null) {
                if (ApiConfig.Active == a.Api.Id) { SetStatus("请先恢复原配置或启用其他账号，再删除当前 API。",true); return; }
                if (MessageBox.Show(this,"删除 API「"+a.Api.Name+"」？","删除 API",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes) {
                    var profiles=ApiProfile.Load(); profiles.RemoveAll(x=>x.Id==a.Api.Id); ApiProfile.Save(profiles); RefreshList();
                }
                return;
            }
            if (a == null) { SetStatus("请先选中一个账号", true); return; }
            var label = Label(a);
            var extra = a.Manual ? "" : "\n\n注意：删除的是已保存的登录凭证快照，之后需要重新登录或重新导入。";
            if (MessageBox.Show(this, "确定删除账号 " + label + " 吗？" + extra, "删除账号", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            var accounts = Store.Load();
            accounts.RemoveAll(x => x.Id == a.Id);
            Store.Save(accounts);
            RefreshList();
            SetStatus("已删除 " + label);
        }

        private void OpenHistory()
        {
            if(switching) return;
            switching=true;
            try { using(var dlg=new HistoryDialog(HasCodexRunning)) dlg.ShowDialog(this); }
            catch(Exception ex) { MessageBox.Show(this,ex.Message,"历史管理",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
            finally { switching=false; RefreshList(); }
        }

        private void EditApi(ApiProfile old)
        {
            using (var editor = new ApiEditor(old)) {
                if(editor.ShowDialog(this)!=DialogResult.OK) return;
                var p=editor.Result;
                var all=ApiProfile.Load();
                var index=all.FindIndex(x=>x.Id==p.Id);
                if(index<0) all.Add(p); else all[index]=p;
                ApiProfile.Save(all);
                selectedId="api:"+p.Id;
                RefreshList();
                SetStatus("已保存「"+p.Name+"」，点击“启用选中 API”应用设置。");
            }
        }

        private void SwitchApi(ApiProfile p)
        {
            if(HasCodexRunning()) { SetStatus("请完全退出 Codex 后再切换。",true); return; }
            var limitNotice = p?.MaxOutputTokens == null ? "" : "\n最大输出：" + p.MaxOutputTokens + " tokens / 次。";
            if (p?.CompactPercent > 0) limitNotice += "\n提前压缩：" + (string.IsNullOrEmpty(p.Context) ? "最多 96,000 tokens" : p.CompactPercent + "%") + "（保留更早的原阈值）";
            if (p?.NeedsRelay == true) limitNotice += "\n本机转发上限：" + p.BodyLimitMiB + " MiB。请保持切换器运行。";
            if(p!=null && MessageBox.Show(this,"将模型请求和附带的上下文发送到：\n"+p.Url+"\n模型："+p.Model+limitNotice+"\n仅在信任该服务时继续。","启用第三方 API",MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK) return;
            ApiConfig.Apply(p);
            selectedId=p==null?null:"api:"+p.Id;
            RefreshList();
            var next = (p==null?(unified.Checked?"已切回官方":"已恢复原配置"):"已启用 "+p.Name+" · "+p.Model)+(unified.Checked?"，重启后可继续共享对话。":"，请重新打开 Codex 并新建对话。");
            if(p!=null && unified.Checked && History.HasLargeSessions())
                next += "提示：检测到超大历史会话，若续聊报 413，请新建对话。";
            SetStatus(next);
        }

        private void OnSwitch(Account account)
        {
            if (account == null) { SetStatus("请先选中一个账号", true); return; }
            if (switching) return;

            if (account.Api != null) { SwitchApi(account.Api); return; }
            if (account.Manual)
            {
                MessageBox.Show(this, "该条目没有保存登录凭证（保存时本机没有登录 Codex，只记录了账号信息）。\n\n请先在 Codex 中登录该账号，再点「保存当前账号」，或使用「导入 auth.json」。", "无法切换", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var info = AuthInfo.Parse(account.AuthJson ?? "");
            if (!string.IsNullOrEmpty(info.Error))
            {
                MessageBox.Show(this, "该账号快照无效：" + info.Error, "无法切换", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (HasCodexRunning())
            {
                MessageBox.Show(this, "检测到 Codex / Codex Desktop 正在运行。\n\n请先完全退出 Codex（包括系统托盘里的 Codex 图标），\n然后回到本窗口再点击「切换选中账号」。", "无法切换", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var cur = File.Exists(Paths.AuthFile) ? AuthInfo.Parse(TryRead(Paths.AuthFile)) : null;
            if (cur != null && string.IsNullOrEmpty(cur.Error) && AccountKey(cur) != "" && AccountKey(cur) == AccountKey(info))
            {
                if (ApiConfig.Active != "") { SwitchApi(null); return; }
                SetStatus("当前已经是 " + Label(account));
                new Toast("当前已经是 " + Label(account)).Show();
                return;
            }

            switching = true;
            try
            {
                var accounts = Store.Load();
                var accountKey = AccountKey(info);
                var currentKey = cur != null && string.IsNullOrEmpty(cur.Error) ? AccountKey(cur) : "";
                var currentEmail = cur != null ? cur.Email : "";
                var savedCurrent = false;
                var notify = "";

                if (cur != null && !string.IsNullOrEmpty(cur.Raw) && string.IsNullOrEmpty(cur.Error) && (currentKey != "" || currentEmail != ""))
                {
                    var same = accounts.FirstOrDefault(a => !a.Manual && currentKey != "" && AccountKey(AuthInfo.Parse(a.AuthJson ?? "")) == currentKey);
                    if (same == null)
                        same = accounts.FirstOrDefault(a => a.Manual && currentKey != "" && a.ManualKey == currentKey);
                    if (same == null)
                    {
                        accounts.Add(new Account
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Email = currentEmail,
                            Plan = cur.Plan,
                            Note = "切换前自动保存",
                            AddedAt = DateTime.Now,
                            AuthJson = cur.Raw
                        });
                        notify = "（原账号已自动保存）";
                    }
                    else
                    {
                        same.AuthJson = cur.Raw;
                        same.Manual = false;
                        same.ManualKey = null;
                        same.Email = currentEmail;
                        same.Plan = cur.Plan;
                    }
                    savedCurrent = true;
                }

                if (savedCurrent) Store.Save(accounts);
                ApiConfig.Apply(null);
                Paths.AtomicWrite(Paths.AuthFile, account.AuthJson);

                var msg = "已切换到 " + Label(account) + notify;
                RefreshList();
                SetStatus(msg);
                new Toast("已切换到 " + Label(account)).Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "切换失败：" + ex.Message + "\n\n请确认已退出 Codex，且 auth.json 没有被设为只读。", "切换失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetStatus("切换失败：" + ex.Message, true);
            }
            finally
            {
                switching = false;
            }
        }

        private string AskText(string title, string label, string initial)
        {
            return Prompt.Ask(this, title, label, initial);
        }

        private static bool HasCodexRunning()
        {
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        var n = p.ProcessName ?? "";
                        if (n.Equals("codex", StringComparison.OrdinalIgnoreCase) || n.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            return false;
        }
    }

    internal static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            var silent = args.Any(a => a == "--silent" || a == "-s");
            var startHidden = args.Any(a => a == "--hidden" || a == "-h" || a == "-tray");
            var mutex = SingleInstance.TryAcquire();
            if (mutex == null)
            {
                if (!silent) MessageBox.Show("Codex 账号切换已经在运行了（请在系统托盘里找它）。", "Codex 账号切换", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { SetProcessDPIAware(); } catch { }
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try
                {
                    Directory.CreateDirectory(Paths.DataDir);
                    File.AppendAllText(Path.Combine(Paths.DataDir, "error.log"), DateTime.Now.ToString("o") + " " + e.ExceptionObject + "\r\n");
                }
                catch { }
            };
            Application.ThreadException += (s,e) => MessageBox.Show("操作失败："+e.Exception.Message,"Codex 账号切换",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new MainForm(startHidden, silent));
            }
            catch (Exception ex)
            {
                try
                {
                    Directory.CreateDirectory(Paths.DataDir);
                    File.AppendAllText(Path.Combine(Paths.DataDir, "error.log"), DateTime.Now.ToString("o") + " " + ex + "\r\n");
                }
                catch { }
                if (!silent) MessageBox.Show("程序发生错误：\n" + ex.Message, "Codex 账号切换", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            GC.KeepAlive(mutex);
        }
    }

    internal static class SingleInstance
    {
        public static Mutex TryAcquire()
        {
            try
            {
                var m = new Mutex(true, "Local\\CodexAccountSwitcher_single_v1", out bool created);
                if (!created) { m.Dispose(); return null; }
                return m;
            }
            catch { return new Mutex(); }
        }
    }

    internal static class Mono
    {
        public static string ExeDir()
        {
            try
            {
                var m = System.Diagnostics.Process.GetCurrentProcess().MainModule;
                if (m != null && !string.IsNullOrEmpty(m.FileName)) return System.IO.Path.GetDirectoryName(m.FileName);
            }
            catch { }
            try
            {
                var asm = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(asm)) return System.IO.Path.GetDirectoryName(asm);
            }
            catch { }
            return System.IO.Directory.GetCurrentDirectory();
        }
    }
    internal static class Json
    {
        public static string Serialize(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object v)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is string) { WriteString(sb, (string)v); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is DateTime) { WriteString(sb, ((DateTime)v).ToString("o", System.Globalization.CultureInfo.InvariantCulture)); return; }
            if (v is int || v is long || v is double || v is float || v is decimal) { sb.Append(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)); return; }
            var dict = v as IDictionary<string, object>;
            if (dict != null)
            {
                sb.Append('{');
                var first = true;
                foreach (var kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, kv.Key);
                    sb.Append(':');
                    Write(sb, kv.Value);
                }
                sb.Append('}');
                return;
            }
            // 普通对象（如 Account）-> 反射写公共字段
            var type = v.GetType();
            if (!type.IsPrimitive && v is not string && !(v is Delegate) && !(v is Type) && !(v is System.Collections.IEnumerable))
            {
                sb.Append('{');
                var first = true;
                foreach (var f in type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    var fv = f.GetValue(v);
                    if (fv == null) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, f.Name);
                    sb.Append(':');
                    Write(sb, fv);
                }
                sb.Append('}');
                return;
            }
            var enumerable = v as System.Collections.IEnumerable;
            if (enumerable != null)
            {
                sb.Append('[');
                var first = true;
                foreach (var item in enumerable)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Write(sb, item);
                }
                sb.Append(']');
                return;
            }
            sb.Append("null");
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) throw new FormatException("unexpected end");
            var c = s[i];
            if (c == '"') return ParseString(s, ref i);
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == 't') { Expect(s, ref i, "true"); return true; }
            if (c == 'f') { Expect(s, ref i, "false"); return false; }
            if (c == 'n') { Expect(s, ref i, "null"); return null; }
            return ParseNumber(s, ref i);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++;
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException("expected key");
                var k = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("expected :");
                i++;
                var v = ParseValue(s, ref i);
                d[k] = v;
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("unexpected end");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return d; }
                throw new FormatException("expected }");
            }
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var a = new List<object>();
            i++;
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return a; }
            while (true)
            {
                a.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("unexpected end");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return a; }
                throw new FormatException("expected ]");
            }
        }

        private static string ParseString(string s, ref int i)
        {
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                var c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\')
                {
                    if (i >= s.Length) throw new FormatException("bad escape");
                    var e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (i + 4 > s.Length) throw new FormatException("bad unicode");
                            sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                            i += 4;
                            break;
                        default: throw new FormatException("bad escape");
                    }
                }
                else sb.Append(c);
            }
            throw new FormatException("unterminated string");
        }

        private static object ParseNumber(string s, ref int i)
        {
            var start = i;
            while (i < s.Length && ("+-0123456789.eE".IndexOf(s[i]) >= 0)) i++;
            var tok = s.Substring(start, i - start);
            double d;
            if (double.TryParse(tok, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) return d;
            throw new FormatException("bad number");
        }

        private static void Expect(string s, ref int i, string lit)
        {
            if (i + lit.Length > s.Length || string.CompareOrdinal(s, i, lit, 0, lit.Length) != 0) throw new FormatException("unexpected token");
            i += lit.Length;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        public static T Deserialize<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            var i = 0;
            var v = ParseValue(json, ref i);
            if (v == null) return null;
            // 若目标是 List<TItem> 且解析出的是 List<object>，转换为强类型列表
            var targetType = typeof(T);
            if (targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(List<>))
            {
                var itemType = targetType.GetGenericArguments()[0];
                var src = v as System.Collections.IEnumerable;
                if (src != null && !targetType.IsInstanceOfType(v))
                {
                    var list = (System.Collections.IList)Activator.CreateInstance(targetType);
                    foreach (var item in src)
                    {
                        if (item == null) { list.Add(null); continue; }
                        if (itemType.IsInstanceOfType(item)) { list.Add(item); continue; }
                        var dict = item as Dictionary<string, object>;
                        if (dict != null)
                        {
                            var obj = Activator.CreateInstance(itemType);
                            foreach (var f in itemType.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                            {
                                object fv;
                                if (!dict.TryGetValue(f.Name, out fv) || fv == null) continue;
                                if (f.FieldType == typeof(string)) f.SetValue(obj, fv as string ?? "");
                                else if (f.FieldType == typeof(bool)) f.SetValue(obj, fv is bool ? (bool)fv : Convert.ToBoolean(fv));
                                else if (f.FieldType == typeof(DateTime))
                                {
                                    DateTime dt;
                                    if (DateTime.TryParse(fv as string, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out dt)) f.SetValue(obj, dt);
                                }
                                else if (f.FieldType.IsInstanceOfType(fv)) f.SetValue(obj, fv);
                            }
                            list.Add(obj);
                            continue;
                        }
                        list.Add(item);
                    }
                    return (T)(object)list;
                }
            }
            return v as T;
        }
    }
}
