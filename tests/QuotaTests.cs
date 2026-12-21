using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using CodexAccountSwitcher;

internal static class QuotaTests
{
    const long Now = 2000000000;
    static int passed;
    static void Check(bool test, string name)
    {
        if (!test) throw new Exception(name);
        passed++;
    }

    static string Usage(int shortUsed, int weekUsed, bool extra = false)
    {
        bool exhausted = shortUsed == 100 || weekUsed == 100;
        return new JavaScriptSerializer().Serialize(new {
            rate_limit = new {
                allowed = !exhausted || extra, limit_reached = exhausted,
                primary_window = new { used_percent = shortUsed, limit_window_seconds = 18000, reset_after_seconds = 3723 },
                secondary_window = new { used_percent = weekUsed, limit_window_seconds = 604800, reset_after_seconds = 183845 }
            }, credits = new { has_credits = extra, unlimited = false }
        });
    }

    static void TestLimits()
    {
        var available = Quota.Parse(Usage(0, 0), Now);
        Check(available.Usable == true && available.Balance == "否 · 余 100%", "Zero percent used, zero extra credits");
        Check(available.ResetAt == Now + 3723, "Available row counts down to next reset");
        Check(Quota.Parse(Usage(10, 93), Now).Balance == "否 · 余 7%", "Tightest remaining allowance");
        var shortLimit = Quota.Parse(Usage(100, 93), Now);
        Check(shortLimit.Usable == false && shortLimit.Balance.StartsWith("是"), "Only short window exhausted");
        Check(shortLimit.Countdown(Now) == "01:02:03" && shortLimit.Countdown(Now + 1) == "01:02:02", "Second resolution");
        Check(shortLimit.Due(Now + 3723) && shortLimit.Countdown(Now + 3724) == "待复查", "Reset requires recheck");
        Check(Quota.Parse(Usage(13, 100), Now).Countdown(Now) == "2 天 03:04:05", "Only weekly window exhausted");
        Check(Quota.Parse(Usage(100, 100), Now).ResetAt == Now + 183845, "Both windows exhausted");
        var paid = Quota.Parse(Usage(100, 0, true), Now);
        Check(paid.Usable == true && paid.Balance.Contains("有点数"), "Server allows extra credits");
        Check(Quota.Parse("{\"credits\":{\"has_credits\":false}}", Now).Usable == null, "Missing allowance");
        var unknown = Quota.Parse("{\"rate_limit\":{\"allowed\":false,\"limit_reached\":true}}", Now);
        Check(unknown.Usable == false && unknown.ResetAt == 0, "Unknown reset stays unknown");
        var capped = Quota.Parse("{\"spend_control\":{\"reached\":true,\"individual_limit\":{\"reset_at\":2000000070}}}", Now);
        Check(capped.Usable == false && capped.ResetAt == Now + 70, "Spend cap with absolute deadline");
        var old = Quota.Parse("{\"rate_limit\":{\"primary_window\":{\"used_percent\":100,\"reset_at\":1999999999}}}", Now);
        Check(old.Usable == null && old.ResetAt == 0, "Past deadline cannot prove recovery");
    }

    sealed class Responses : HttpMessageHandler
    {
        public int Calls;
        public bool Valid = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            var id = request.Headers.GetValues("ChatGPT-Account-Id").Single();
            Valid &= request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == "https://chatgpt.com/backend-api/wham/usage"
                && request.Headers.Authorization.ToString() == "Bearer demo-" + id;
            var status = id == "expired" ? 401 : id == "busy" ? 429 : 200;
            var body = id == "short" ? Usage(100, 40) : id == "week" ? Usage(35, 100) :
                id == "low" ? Usage(92, 48) : id == "extra" ? Usage(100, 90, true) : Usage(12, 31);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) });
        }
    }

    static Account Demo(string id, string plan, string note)
    {
        var claims = new Dictionary<string, object> { { "https://api.openai.com/auth", new { chatgpt_plan_type = plan, chatgpt_account_id = id } } };
        string payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(claims)));
        return new Account { Id = id, Email = id + "@example.com", Note = note,
            AuthJson = new JavaScriptSerializer().Serialize(new { tokens = new { id_token = "demo." + payload + ".demo", access_token = "demo-" + id } }) };
    }

    static void WaitForResults(AccountGrid grid)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (grid.Rows.Cast<DataGridViewRow>().Any(r => (string)r.Cells["availability"].Value == "查询中…"))
        {
            if (elapsed.ElapsedMilliseconds > 3000) throw new TimeoutException("Mock quota responses");
            Application.DoEvents();
            Thread.Yield();
        }
    }

    static void TestForm()
    {
        // The build script runs the test binary in a new directory for each run.
        if (!Path.GetFileName(Paths.ExeDir).StartsWith("fixture-") || File.Exists(Path.Combine(Paths.ExeDir, "codex-accounts.json")))
            throw new InvalidOperationException("Use tools/build.ps1 test for a fresh fixture");
        Environment.SetEnvironmentVariable("CODEX_HOME", Paths.ExeDir);
        var accounts = new List<Account> { Demo("work", "plus", "日常工作"), Demo("short", "plus", "短周期已用尽"),
            Demo("week", "pro", "周额度已用尽"), Demo("low", "team", "团队工作区"), Demo("extra", "pro", "额外点数"),
            Demo("expired", "plus", "登录过期"), Demo("busy", "free", "稍后再试"),
            new Account { Id = "key", Email = "API Key", AuthJson = "{\"OPENAI_API_KEY\":\"demo\"}" } };
        Store.Save(accounts);
        File.WriteAllText(Paths.AuthFile, accounts[0].AuthJson);
        var mock = new Responses();
        using (var client = new HttpClient(mock))
        using (var form = new MainForm(false, true, client))
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-5000, -5000);
            form.ShowInTaskbar = false;
            form.Show();
            var grid = form.Controls.OfType<AccountGrid>().Single();
            var online = form.Controls.OfType<CheckBox>().Single(x => x.Text == "在线查询额度");
            Check(mock.Calls == 0 && grid.Rows.Count == accounts.Count, "No automatic network traffic");
            Check(grid.ColumnCount == 7 && grid.Rows[0].Cells["status"].Value.ToString().Contains("当前生效"), "Current marker and seven columns");
            online.Checked = true;
            WaitForResults(grid);
            Check(mock.Calls == 7 && mock.Valid, "Per-account read-only requests exclude API keys");
            Check(grid.Rows[0].Cells["availability"].Value.ToString() == "可用", "Available row");
            Check(grid.Rows[1].Cells["availability"].Value.ToString() == "不可用", "Limited row");
            Check(grid.Rows[5].Cells["availability"].Value.ToString() == "需重新登录", "Authentication status");
            Check(grid.Rows[6].Cells["balance"].Value.ToString() == "未知", "HTTP 429 is not exhaustion");
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
                image.Save(Path.Combine(Paths.ExeDir, "..", "preview.png"), ImageFormat.Png);
            }
            form.Size = form.MinimumSize;
            Check(grid.Columns.Cast<DataGridViewColumn>().Sum(c => c.Width) <= grid.Width, "Columns fit minimum width");
            Check(!form.Controls.OfType<Button>().Any(b => grid.Bounds.IntersectsWith(b.Bounds)), "No overlapping buttons");
            grid.CurrentCell = grid.Rows[2].Cells[1];
            form.Controls.OfType<Button>().Single(b => b.Text == "刷新").PerformClick();
            WaitForResults(grid);
            Check(mock.Calls == 14, "Refresh request count: " + mock.Calls);
            Check(grid.CurrentRow.Index == 2, "Selected row after refresh: " + grid.CurrentRow.Index);
            online.Checked = false;
            Check(grid.Rows[0].Cells["availability"].Value.ToString() == "未查询", "Disabling clears old readings");
            Check(File.ReadAllText(Paths.AuthFile) == accounts[0].AuthJson, "No login changes");
        }
    }

    static void TestOutputLimit()
    {
        Check(TokenField.Parse(" ", "K", "") == null, "Blank means direct connection");
        Check(TokenField.Parse(" 8192 ", "tokens", "") == 8192, "Output limit");
        Check(TokenField.Parse("1", "M", "") == 1000000, "Decimal millions");
        Check(TokenField.Parse("0.128", "M", "") == 128000, "Fractional millions");
        Check(TokenField.Parse("0.000001", "M", "") == 1, "Single token in millions");
        Check(TokenField.Parse("32", "K", "") == 32000, "Decimal thousands");
        Check(TokenField.Parse("8.192", "K", "") == 8192, "Fractional thousands");
        Check(TokenField.Parse("2147.483647", "M", "") == int.MaxValue, "Largest supported amount");
        foreach (var input in new[] { "0", "-3", "1.5", "32k", "9999999999999" })
        {
            bool rejected = false;
            try { TokenField.Parse(input, "tokens", ""); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "Reject invalid output: " + input);
        }
        foreach (var input in new[] { "0.0001", "-2", "1.2.3", "2147483.648", "1e3" })
        {
            bool rejected = false;
            try { TokenField.Parse(input, "K", ""); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "No rounding or overflow: " + input);
        }
        var legacy = new JavaScriptSerializer().Deserialize<ApiProfile>("{\"Context\":\"32768\",\"Effort\":\"low\"}");
        Check(legacy.MaxOutputTokens == null, "Old profiles have no limit");
        using (var editor = new ApiEditor(null))
        {
            Check(editor.Controls["MaxOutputTokens"].Text == "", "Add API starts blank");
            Check(editor.Controls["ContextUnit"].Text == "M" && editor.Controls["MaxOutputTokensUnit"].Text == "K", "New display units");
        }
        legacy.Id = Guid.NewGuid().ToString("N");
        legacy.Model = "demo-model"; legacy.Name = "示例 API"; legacy.Url = "https://api.example.com/v1";
        using (var editor = new ApiEditor(legacy))
        {
            editor.StartPosition = FormStartPosition.Manual;
            editor.Location = new Point(-5000, -5000);
            editor.ShowInTaskbar = false;
            editor.Show();
            var context = editor.Controls["Context"];
            var output = editor.Controls["MaxOutputTokens"];
            var contextUnit = (ComboBox)editor.Controls["ContextUnit"];
            var outputUnit = (ComboBox)editor.Controls["MaxOutputTokensUnit"];
            Check(context.Text == "32768" && contextUnit.Text == "tokens", "Legacy raw fields");
            contextUnit.SelectedItem = "M";
            Check(context.Text == "0.032768", "Switching units preserves the amount");
            contextUnit.SelectedItem = "tokens";
            Check(context.Text == "32768", "Exact round-trip to tokens");
            context.Text = "0.5m";
            output.Text = "8.192K";
            Check(context.Text == "0.5" && contextUnit.Text == "M", "Lowercase M suffix");
            Check(output.Text == "8.192" && outputUnit.Text == "K", "K suffix");
            outputUnit.SelectedItem = "tokens";
            Check(output.Text == "8192", "K to raw tokens");
            outputUnit.SelectedItem = "K";
            using (var image = new Bitmap(editor.Width, editor.Height))
            {
                editor.DrawToBitmap(image, new Rectangle(Point.Empty, editor.Size));
                image.Save(Path.Combine(Paths.ExeDir, "..", "api-preview.png"), ImageFormat.Png);
            }
            editor.AcceptButton.PerformClick();
            Check(editor.Result?.MaxOutputTokens == 8192, "Save edited limit");
            Check(editor.Result.Context == "500000", "Context stored in raw tokens");
            ApiProfile.Save(new List<ApiProfile> { editor.Result });
        }
        var profile = ApiProfile.Load().Single();
        using (var editor = new ApiEditor(profile))
        {
            Check(editor.Controls["MaxOutputTokens"].Text == "8.192" && editor.Controls["MaxOutputTokensUnit"].Text == "K", "Saved output unit");
            Check(editor.Controls["Context"].Text == "0.5" && editor.Controls["ContextUnit"].Text == "M", "Saved context unit");
        }
        Check(OutputRelay.LimitBody("{\"max_output_tokens\":128}", 8192).Contains(":128"), "Keep smaller request cap");
        Task.Run(() => TestRelay(profile)).GetAwaiter().GetResult();
    }

    static async Task TestRelay(ApiProfile profile)
    {
        var config = Path.Combine(Paths.Home, "config.toml");
        File.WriteAllText(config, "model = \"default\"\n");
        using (var server = new HttpListener())
        using (var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(6) })
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            profile.Url = "http://127.0.0.1:" + port + "/v1";
            server.Prefixes.Add(profile.Url + "/");
            server.Start();
            profile.Secret = "test-only-key";
            ApiProfile.Save(new List<ApiProfile> { profile });
            try
            {
                ApiConfig.Apply(profile);
                var text = File.ReadAllText(config);
                Check(text.Contains("model_context_window = 500000"), "Codex reads the converted context");
                Check(!text.Contains(profile.Secret) && text.Contains("# cas-output-relay"), "Relay hides upstream secret");
                string host = Regex.Match(text, "base_url = \"([^\"]+)\"").Groups[1].Value;
                string token = Regex.Match(text, "experimental_bearer_token = \"([^\"]+)\"").Groups[1].Value;
                Check(host.StartsWith("http://127.0.0.1:") && token.Length == 32, "Local config only");
                ApiConfig.StopRelay();
                ApiConfig.ResumeRelay();
                Check(ApiConfig.Relaying, "Restore relay after restart");
                using (var denied = await client.PostAsync(host + "/responses", new StringContent("{}")))
                    Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Deny unauthenticated request");
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using (var denied = await client.PostAsync(host + "/unexpected", new StringContent("{}")))
                    Check(denied.StatusCode == HttpStatusCode.NotFound, "Deny unrelated path");
                var request = new HttpRequestMessage(HttpMethod.Post, host + "/responses") {
                    Content = new StringContent("{\"model\":\"demo-model\",\"input\":\"你好\",\"stream\":true}", Encoding.UTF8, "application/json")
                };
                var pending = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                var incoming = server.GetContextAsync();
                if (await Task.WhenAny(incoming, Task.Delay(6000)) != incoming) throw new TimeoutException("No upstream request");
                var ctx = await incoming;
                Check(ctx.Request.RawUrl == "/v1/responses" && ctx.Request.Headers["Authorization"] == "Bearer test-only-key", "Upstream path and auth");
                using (var reader = new StreamReader(ctx.Request.InputStream))
                {
                    var data = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(reader.ReadToEnd());
                    Check((int)data["max_output_tokens"] == 8192 && (string)data["input"] == "你好" && (bool)data["stream"], "Real request body carries limit");
                }
                ctx.Response.ContentType = "text/event-stream";
                ctx.Response.SendChunked = true;
                var chunk = Encoding.UTF8.GetBytes("data: first\n\n");
                await ctx.Response.OutputStream.WriteAsync(chunk, 0, chunk.Length);
                await ctx.Response.OutputStream.FlushAsync();
                using (var response = await pending)
                using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync()))
                {
                    var first = reader.ReadLineAsync();
                    Check(await Task.WhenAny(first, Task.Delay(4000)) == first && await first == "data: first", "Stream before upstream closes");
                    ctx.Response.Close();
                }
                profile.MaxOutputTokens = null;
                ApiConfig.Apply(profile);
                Check(!ApiConfig.Relaying && File.ReadAllText(config).Contains(profile.Url), "Clearing limit restores direct URL");
                ApiConfig.Apply(null);
                Check(File.ReadAllText(config) == "model = \"default\"\n", "Restore original config");
            }
            finally { ApiConfig.StopRelay(); }
        }
    }

    [STAThread]
    static int Main()
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            TestLimits();
            TestForm();
            TestOutputLimit();
            Console.WriteLine("PASS: " + passed + " checks");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
