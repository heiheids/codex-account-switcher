using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CodexAccountSwitcher
{
    public sealed class ApiProfile
    {
        public string Id, Name, Url, Model, Secret, Context, Effort, Revision;
        public int? MaxOutputTokens;
        public int CompactPercent = 75, BodyLimitMiB = 128;
        public bool MonitorRequests;
        internal bool NeedsRelay => MaxOutputTokens.HasValue || MonitorRequests;

        internal int? CompactLimit(CodexSettings original)
        {
            if (CompactPercent == 0) return original.Compact;
            if (CompactPercent < 1 || CompactPercent > 100) throw new ArgumentException("压缩阈值必须为 1–100%。");
            // A context from another model must not drive this profile's threshold.
            if (!int.TryParse(Context, out int size) && Model == original.Model) size = original.Context ?? 0;
            int limit = size > 0 ? Math.Max(1, (int)((long)size * CompactPercent / 100)) : 96000;
            return original.Compact > 0 ? Math.Min(limit, original.Compact.Value) : limit;
        }
        // Display preferences only. Stored amounts always use whole tokens, including legacy profiles.
        public bool ContextInMillions, OutputInThousands;
        public bool Vision;
        public static readonly string[] Levels = { "low", "medium", "high", "xhigh", "max", "ultra", "persistent" };
        public static string FileName => Path.Combine(Paths.ExeDir, "api-profiles.dat");
        public static List<ApiProfile> Load()
        {
            if (!File.Exists(FileName)) return new List<ApiProfile>();
            var data = ProtectedData.Unprotect(File.ReadAllBytes(FileName), null, DataProtectionScope.CurrentUser);
            return new JavaScriptSerializer().Deserialize<List<ApiProfile>>(Encoding.UTF8.GetString(data)) ?? throw new InvalidDataException("API 列表损坏");
        }
        public static void Save(List<ApiProfile> profiles)
        {
            var data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(profiles));
            Paths.WriteAllBytes(FileName, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
        }
        public static Uri Endpoint(string value)
        {
            Uri u;
            if (!Uri.TryCreate(value.Trim().TrimEnd('/') + "/", UriKind.Absolute, out u) ||
                !(u.Scheme == "https" || (u.Scheme == "http" && u.IsLoopback)) || u.UserInfo != "" || u.Query != "" || u.Fragment != "")
                throw new ArgumentException("请输入 HTTPS API 根地址（本机可用 HTTP），不要带参数或密钥。");
            return new Uri(Regex.Replace(u.AbsoluteUri, @"/(models|responses|chat/completions)/$", "/", RegexOptions.IgnoreCase));
        }
        public static string Failure(Exception ex)
        {
            for (var cause=ex; cause!=null; cause=cause.InnerException) {
                if(cause is OperationCanceledException) return "请求超时，请检查网络或代理";
                var web=cause as System.Net.WebException;
                if(web==null) continue;
                switch(web.Status) {
                    case System.Net.WebExceptionStatus.TrustFailure: return "HTTPS 证书验证失败";
                    case System.Net.WebExceptionStatus.SecureChannelFailure: return "TLS 安全连接失败，请检查证书或代理";
                    case System.Net.WebExceptionStatus.NameResolutionFailure: return "域名解析失败";
                    case System.Net.WebExceptionStatus.ConnectFailure: return "无法连接服务器，请检查端口或代理";
                    default: return "网络错误："+web.Status;
                }
            }
            if(ex is IOException || ex is ArgumentException && ex.Message.StartsWith("请输入")) return ex.Message;
            return "获取失败："+ex.GetBaseException().GetType().Name;
        }
        public static async System.Threading.Tasks.Task<string[]> Models(string url, string key)
        {
            // Standalone csc builds can inherit .NET Framework's SSL3/TLS1.0 defaults.
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            var endpoint=Endpoint(url);
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false,
                AutomaticDecompression=System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate }))
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                client.MaxResponseContentBufferSize = 8 * 1024 * 1024;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("CodexAccountSwitcher/1.1");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
                if (key.Length != 0) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using (var response = await client.GetAsync(new Uri(endpoint, "models")))
                {
                    int status=(int)response.StatusCode;
                    if (status==401 || status==403) throw new IOException("HTTP "+status+"：模型列表访问未获授权");
                    if (status==404) throw new IOException("HTTP 404：模型路径不存在，请核对 /v1 前缀");
                    if (status>=300 && status<400) throw new IOException("HTTP "+status+"：请填写跳转后的 API 地址");
                    if (!response.IsSuccessStatusCode) throw new IOException("HTTP " + status);
                    var body=await response.Content.ReadAsStringAsync();
                    if(body.TrimStart().StartsWith("<")) throw new IOException("返回了网页，请检查 API 路径和 /v1 前缀");
                    object data;
                    try { data=new JavaScriptSerializer {MaxJsonLength=8388608}.DeserializeObject(body); }
                    catch(ArgumentException) { throw new IOException("模型接口返回的不是有效 JSON"); }
                    var root = data as Dictionary<string,object>;
                    if (root != null && !root.TryGetValue("data", out data)) root.TryGetValue("models", out data);
                    var result = new SortedSet<string>(StringComparer.Ordinal);
                    foreach (var item in data as object[] ?? new object[0])
                    {
                        var map = item as Dictionary<string,object>;
                        object id = item;
                        if (map != null && !map.TryGetValue("id",out id)) map.TryGetValue("name",out id);
                        var text = id as string;
                        if (!string.IsNullOrWhiteSpace(text) && text.Length <= 256 && !text.Any(char.IsControl)) result.Add(text);
                    }
                    if (result.Count == 0) throw new IOException("未返回模型");
                    return result.ToArray();
                }
            }
        }
    }

    internal sealed class TokenField
    {
        readonly TextBox input;
        readonly ComboBox unit;
        readonly string suffix, title;
        readonly Label hint;
        public bool Scaled => unit.SelectedIndex == 0;
        public int? Tokens => Parse(input.Text, Scaled ? suffix : "tokens", title);

        internal static int? Parse(string text, string unit, string title)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return null;
            int places = unit == "M" ? 6 : unit == "K" ? 3 : 0;
            // Shift the decimal point exactly, without floating-point rounding or truncation.
            var parts = text.Split('.');
            string fraction = parts.Length == 2 ? parts[1].TrimEnd('0') : "";
            if (parts.Length > 2 || (parts.Length == 2 && (places == 0 || parts[1] == "")) || fraction.Length > places ||
                !int.TryParse(parts[0] + fraction.PadRight(places, '0'), NumberStyles.None, CultureInfo.InvariantCulture, out int tokens) || tokens <= 0)
                throw new ArgumentException(title + "换算后必须是 1 到 2,147,483,647 之间的整数 token。请检查数值和单位。");
            return tokens;
        }

        string Format(int tokens) => Scaled ? (tokens / (suffix == "M" ? 1000000m : 1000m)).ToString("0.######", CultureInfo.InvariantCulture)
            : tokens.ToString(CultureInfo.InvariantCulture);

        public TokenField(Form form, string name, string title, string suffix, int y, string saved, bool scaled)
        {
            this.title = title;
            this.suffix = suffix;
            input = new TextBox { Name = name, AccessibleName = title, Location = new Point(116, y), Width = 116 };
            unit = new ComboBox { Name = name + "Unit", AccessibleName = title + "单位", DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(238, y), Width = 78 };
            unit.Items.AddRange(new[] { suffix, "tokens" });
            unit.SelectedIndex = scaled ? 0 : 1;
            hint = new Label { Location = new Point(322, y + 4), Size = new Size(184, 22), AutoEllipsis = true };
            form.Controls.AddRange(new Control[] { new Label { Text = title, AutoSize = true, Location = new Point(22, y + 4) }, input, unit, hint });
            input.Text = int.TryParse(saved, out var count) ? Format(count) : saved;
            bool typingSuffix = false;
            unit.SelectedIndexChanged += (s,e) => {
                if (typingSuffix) return;
                // Changing the display unit must not change an existing token budget.
                try
                {
                    int? before = Parse(input.Text, Scaled ? "tokens" : suffix, title);
                    if (before.HasValue) input.Text = Format(before.Value);
                }
                catch (ArgumentException) { /* Keep incomplete input editable in the new unit. */ }
                UpdateHint();
            };
            input.TextChanged += (s,e) => {
                string value = input.Text.Trim();
                if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && value.Length > 1 && char.IsDigit(value[value.Length - 2]))
                {
                    typingSuffix = true;
                    unit.SelectedIndex = 0;
                    input.Text = value.Substring(0, value.Length - 1);
                    input.SelectionStart = input.Text.Length;
                    typingSuffix = false;
                }
                UpdateHint();
            };
            UpdateHint();
        }

        void UpdateHint()
        {
            try
            {
                int? tokens = Tokens;
                hint.Text = tokens.HasValue ? "= " + tokens.Value.ToString("N0", CultureInfo.InvariantCulture) + " tokens" : "留空使用默认值";
                hint.ForeColor = Color.SlateGray;
            }
            catch (ArgumentException) { hint.Text = "请检查数值和单位"; hint.ForeColor = Color.Firebrick; }
        }
    }

    internal sealed class ApiEditor : Form
    {
        readonly TextBox name = new TextBox(), url = new TextBox(), key = new TextBox();
        readonly ComboBox model = new ComboBox(), effort = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox vision = new CheckBox { Text = "支持识图（允许图片输入）", AutoSize = true };
        readonly Label tip = new Label { ForeColor = Color.SlateGray, AutoEllipsis = true };
        readonly Button fetch = new Button { Text = "获取模型" };
        public ApiProfile Result;
        void Row(string title, Control control, int y, int w = 370)
        {
            Controls.Add(new Label { Text = title, AutoSize = true, Location = new Point(22,y+4) });
            control.SetBounds(116,y,w,28); Controls.Add(control);
        }
        public ApiEditor(ApiProfile p)
        {
            Text = p == null ? "添加 API" : "编辑 API";
            Font = new Font("Microsoft YaHei UI",9.5f); AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White; ClientSize = new Size(510,626); MaximizeBox = MinimizeBox = false;
            Controls.Add(new Label { Text = "OpenAI Responses 兼容接口  ·  地址示例：https://api.example.com/v1", AutoSize=true, Location=new Point(20,16), ForeColor=Color.SlateGray });
            Row("配置名称", name, 52); Row("Base URL",url,94); Row("API Key",key,136);
            key.UseSystemPasswordChar = true;
            Row("模型 ID",model,178,268); fetch.SetBounds(392,176,94,30); Controls.Add(fetch);
            tip.SetBounds(116,209,375,24); tip.Text="点击获取模型，或直接输入模型 ID"; Controls.Add(tip);
            var context = new TokenField(this, "Context", "上下文", "M", 239, p == null ? "128000" : p.Context, p == null || p.ContextInMillions);
            var output = new TokenField(this, "MaxOutputTokens", "最大输出", "K", 281, p?.MaxOutputTokens?.ToString(), p == null || p.OutputInThousands);
            Row("推理等级",effort,323,130); effort.Items.AddRange(ApiProfile.Levels); effort.Items.Add("不发送");
            vision.Location = new Point(265,325); Controls.Add(vision);
            var early = new CheckBox { Name="EarlyCompact", Text="提前压缩", Checked=p?.CompactPercent != 0, AutoSize=true, Location=new Point(22,371) };
            var percent = new NumericUpDown { Name="CompactPercent", Minimum=1, Maximum=100, Value=p?.CompactPercent > 0 ? Math.Min(100,p.CompactPercent) : 75 };
            percent.SetBounds(116,368,72,28);
            var threshold = new Label { Name="Threshold", Location=new Point(193,372), Size=new Size(305,24), ForeColor=Color.SlateGray };
            var monitor = new CheckBox { Name="MonitorRequests", Text="监测请求大小和 413 来源（本机转发）", AutoSize=true,
                Location=new Point(22,410), Checked=p?.MonitorRequests ?? true };
            var bodyLimit = new NumericUpDown { Name="BodyLimitMiB", Minimum=1, Maximum=256, Value=Math.Max(1, Math.Min(256,p?.BodyLimitMiB ?? 128)) };
            Row("请求体上限",bodyLimit,448,85);
            Controls.AddRange(new Control[]{ early, percent, threshold, monitor,
                new Label { Text="MiB（仅限本机，不能提高上游上限）", AutoSize=true, Location=new Point(210,452), ForeColor=Color.SlateGray },
                new Label { Text="启用监测或设置最大输出后，请保持切换器在托盘运行。", AutoSize=true, Location=new Point(20,494), ForeColor=Color.SlateGray },
                new Label { Text="监测只记录大小、状态和时间，不保存对话、图片或密钥。", AutoSize=true, Location=new Point(20,519), ForeColor=Color.SlateGray } });
            void UpdatePolicy()
            {
                bodyLimit.Enabled = monitor.Checked || Controls["MaxOutputTokens"].Text.Trim() != "";
                percent.Enabled = early.Checked;
                try {
                    var count = context.Tokens;
                    threshold.Text = !early.Checked ? "沿用原配置或 Codex 默认值" : count.HasValue
                        ? "%  ·  约 " + Math.Max(1L,(long)count.Value * (int)percent.Value / 100).ToString("N0") + " tokens（取较早值）"
                        : "%  ·  参考同模型原配置，未知时用 96,000";
                } catch (ArgumentException) { threshold.Text = "请检查上下文"; }
            }
            early.CheckedChanged += (s,e) => UpdatePolicy(); percent.ValueChanged += (s,e) => UpdatePolicy();
            monitor.CheckedChanged += (s,e) => UpdatePolicy(); Controls["MaxOutputTokens"].TextChanged += (s,e) => UpdatePolicy();
            Controls["Context"].TextChanged += (s,e) => UpdatePolicy();
            ((ComboBox)Controls["ContextUnit"]).SelectedIndexChanged += (s,e) => UpdatePolicy();
            UpdatePolicy();
            var recommended = new Button { Name="Recommended413", Text="413 推荐设置", FlatStyle=FlatStyle.Flat, ForeColor=Color.FromArgb(0,95,176) };
            recommended.SetBounds(22,570,132,34);
            recommended.Click += (s,e) => {
                Controls["Context"].Text = "0.128M";
                early.Checked = true; percent.Value = 75;
                monitor.Checked = true; bodyLimit.Value = 128;
            };
            Controls.Add(recommended);
            var ok = new Button { Text="保存", BackColor=Color.FromArgb(0,105,194), ForeColor=Color.White, FlatStyle=FlatStyle.Flat };
            var cancel = new Button {Text="取消",DialogResult=DialogResult.Cancel};
            ok.SetBounds(294,570,92,34); cancel.SetBounds(394,570,92,34); Controls.AddRange(new Control[]{ok,cancel}); AcceptButton=ok; CancelButton=cancel;
            name.Text=p?.Name; url.Text=p?.Url; key.Text=p?.Secret; model.Text=p?.Model; vision.Checked=p?.Vision ?? false;
            effort.SelectedItem=p==null ? "low" : p.Effort=="" ? "不发送" : p.Effort;
            url.TextChanged += (s,e) => { key.Clear(); model.Items.Clear(); model.Text=""; tip.Text="地址已更改，请重新填写密钥和模型"; };
            // Fetch on entry to the model field, never just from opening an existing profile.
            bool dirty = false;
            key.TextChanged += (s,e) => { dirty=true; model.Items.Clear(); };
            url.TextChanged += (s,e) => dirty=true;
            model.Enter += (s,e) => { if(dirty && fetch.Enabled && url.Text.Trim()!="") fetch.PerformClick(); };
            fetch.Click += async (s,e) => {
                dirty=false;
                string address=url.Text, token=key.Text.Trim(); fetch.Enabled=false; tip.Text="正在获取…";
                try {
                    var ids=await ApiProfile.Models(address,token);
                    if (IsDisposed || address!=url.Text || token!=key.Text.Trim()) return;
                    string old=model.Text; model.Items.Clear(); model.Items.AddRange(ids); model.Text=old.Length==0 ? ids[0] : old;
                    tip.Text="已获取 " + ids.Length + " 个模型，可下拉选择或手填"; model.DroppedDown=true;
                } catch(Exception ex) { if(!IsDisposed && address==url.Text && token==key.Text.Trim()) tip.Text=ApiProfile.Failure(ex); }
                finally { if(!IsDisposed) fetch.Enabled=true; }
            };
            ok.Click += (s,e) => {
                try {
                    var address=ApiProfile.Endpoint(url.Text).AbsoluteUri.TrimEnd('/');
                    int? size = context.Tokens, outputLimit = output.Tokens;
                    if (outputLimit > size) throw new ArgumentException("最大输出不能超过上下文长度。");
                    if(string.IsNullOrWhiteSpace(model.Text) || model.Text.Any(char.IsControl) || key.Text.Trim().Any(char.IsWhiteSpace)) throw new ArgumentException("请填写模型 ID，密钥中不能有空格。");
                    Result=new ApiProfile {
                        Id=p?.Id ?? Guid.NewGuid().ToString("N"), Revision=Guid.NewGuid().ToString("N"),
                        Name=string.IsNullOrWhiteSpace(name.Text)?new Uri(address).Host:name.Text.Trim(),
                        Url=address, Secret=key.Text.Trim(), Model=model.Text.Trim(), Vision=vision.Checked,
                        Context=size.ToString(), MaxOutputTokens=outputLimit,
                        CompactPercent=early.Checked ? (int)percent.Value : 0, BodyLimitMiB=(int)bodyLimit.Value, MonitorRequests=monitor.Checked,
                        ContextInMillions=context.Scaled, OutputInThousands=output.Scaled,
                        Effort=effort.SelectedIndex==ApiProfile.Levels.Length?"":(string)effort.SelectedItem
                    };
                    DialogResult=DialogResult.OK;
                } catch(Exception ex) { MessageBox.Show(this,ex.Message,Text); }
            };
        }
    }
}
