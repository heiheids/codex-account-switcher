using System;
using System.Collections.Generic;
using System.Drawing;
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

    internal sealed class ApiEditor : Form
    {
        readonly TextBox name = new TextBox(), url = new TextBox(), key = new TextBox(), context = new TextBox();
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
            BackColor = Color.White; ClientSize = new Size(510,455); MaximizeBox = MinimizeBox = false;
            Controls.Add(new Label { Text = "OpenAI Responses 兼容接口  ·  地址示例：https://api.example.com/v1", AutoSize=true, Location=new Point(20,16), ForeColor=Color.SlateGray });
            Row("配置名称", name, 52); Row("Base URL",url,94); Row("API Key",key,136);
            key.UseSystemPasswordChar = true;
            Row("模型 ID",model,178,268); fetch.SetBounds(392,176,94,30); Controls.Add(fetch);
            tip.SetBounds(116,209,375,24); tip.Text="点击获取模型，或直接输入模型 ID"; Controls.Add(tip);
            Row("上下文", context,239,150); Controls.Add(new Label { Text="tokens（留空使用默认值）", AutoSize=true, Location=new Point(275,243) });
            Row("推理等级",effort,281,200); effort.Items.AddRange(ApiProfile.Levels); effort.Items.Add("不发送");
            vision.Location = new Point(116,322); Controls.Add(vision);
            Controls.Add(new Label {Text="密钥列表使用 Windows 加密。启用时密钥会写入 Codex 配置文件。",AutoSize=true,Location=new Point(20,360),ForeColor=Color.SlateGray});
            var ok = new Button { Text="保存", BackColor=Color.FromArgb(0,105,194), ForeColor=Color.White, FlatStyle=FlatStyle.Flat };
            var cancel = new Button {Text="取消",DialogResult=DialogResult.Cancel};
            ok.SetBounds(294,400,92,34); cancel.SetBounds(394,400,92,34); Controls.AddRange(new Control[]{ok,cancel}); AcceptButton=ok; CancelButton=cancel;
            name.Text=p?.Name; url.Text=p?.Url; key.Text=p?.Secret; model.Text=p?.Model; context.Text=p?.Context; vision.Checked=p?.Vision ?? false;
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
                    int n; string size=context.Text.Trim();
                    if(size!="" && (!int.TryParse(size,out n) || n<=0)) throw new ArgumentException("上下文必须为正整数。");
                    if(string.IsNullOrWhiteSpace(model.Text) || model.Text.Any(char.IsControl) || key.Text.Trim().Any(char.IsWhiteSpace)) throw new ArgumentException("请填写模型 ID，密钥中不能有空格。");
                    Result=new ApiProfile {Id=p?.Id ?? Guid.NewGuid().ToString("N"), Revision=Guid.NewGuid().ToString("N"),Name=string.IsNullOrWhiteSpace(name.Text)?new Uri(address).Host:name.Text.Trim(),Url=address,Secret=key.Text.Trim(),Model=model.Text.Trim(),Context=size==""?"":int.Parse(size).ToString(),Vision=vision.Checked,Effort=effort.SelectedIndex==ApiProfile.Levels.Length?"":(string)effort.SelectedItem};
                    DialogResult=DialogResult.OK;
                } catch(Exception ex) { MessageBox.Show(this,ex.Message,Text); }
            };
        }
    }
}
