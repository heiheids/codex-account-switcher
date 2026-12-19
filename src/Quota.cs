using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace CodexAccountSwitcher
{
    // Separate membership of the active profile from the server's current allowance.
    internal sealed class Quota
    {
        public readonly string Availability, Balance, Detail;
        public readonly long ResetAt;
        public readonly bool? Usable;

        public Quota(string availability, string balance = "未知", bool? usable = null, long resetAt = 0, string detail = "")
        {
            Availability = availability;
            Balance = balance;
            Usable = usable;
            ResetAt = resetAt;
            Detail = detail;
        }

        public bool Due(long now) => ResetAt > 0 && now >= ResetAt;

        public string Countdown(long now)
        {
            if (ResetAt == 0) return "—";
            if (Due(now)) return "待复查";
            var left = TimeSpan.FromSeconds(ResetAt - now);
            return (left.Days > 0 ? left.Days + " 天 " : "") + left.ToString(@"hh\:mm\:ss");
        }

        static object Get(Map map, string key) => map != null && map.TryGetValue(key, out var value) ? value : null;
        static double? Number(object value)
        {
            if (value is int || value is long || value is decimal || value is double)
            {
                var n = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (n >= 0 && !double.IsInfinity(n)) return n;
            }
            return null;
        }

        static long Deadline(Map window, long now)
        {
            var time = Number(Get(window, "reset_at"));
            if (time > 0 && time < 253402300800L) return (long)time.Value;
            var seconds = Number(Get(window, "reset_after_seconds"));
            return seconds > 0 && seconds <= int.MaxValue ? now + (long)seconds.Value : 0;
        }

        // Only the main Codex limit is relevant. Per-model and code-review buckets are independent.
        public static Quota Parse(string body, long now)
        {
            var data = new JavaScriptSerializer().DeserializeObject(body) as Map;
            var rate = Get(data, "rate_limit") as Map;
            var allowed = Get(rate, "allowed") as bool?;
            var reached = Get(rate, "limit_reached") as bool?;
            var spend = Get(data, "spend_control") as Map;
            var capped = Get(spend, "reached") as bool? == true;
            var credits = Get(data, "credits") as Map;
            bool extra = Get(credits, "unlimited") as bool? == true || Get(credits, "has_credits") as bool? == true;
            var used = new List<double>();
            var blocks = new List<long>();
            var details = new List<string>();
            long next = 0;
            foreach (var name in new[] { "primary_window", "secondary_window" })
            {
                var window = Get(rate, name) as Map;
                var percent = Number(Get(window, "used_percent"));
                if (!percent.HasValue || percent > 100) continue;
                long reset = Deadline(window, now);
                if (reset > now && (next == 0 || reset < next)) next = reset;
                if (percent == 100) blocks.Add(reset);
                used.Add(percent.Value);
                var duration = Number(Get(window, "limit_window_seconds"));
                string title = duration == 18000 ? "5 小时" : duration == 604800 ? "每周" : name == "primary_window" ? "主周期" : "次周期";
                details.Add(title + "已用 " + percent.Value.ToString("0.##") + "%" + (reset > 0 ?
                    "，重置于 " + DateTimeOffset.FromUnixTimeSeconds(reset).ToLocalTime().ToString("MM-dd HH:mm:ss") : ""));
            }
            if (extra) details.Add("账号另有可用点数");
            if (capped) blocks.Add(Deadline(Get(spend, "individual_limit") as Map, now));
            var detail = string.Join("\n", details);
            bool depleted = used.Contains(100) || reached == true;
            bool blocked = capped || allowed == false || (depleted && !(extra && allowed == true));
            // A zero extra-credit balance alone says nothing about the included allowance.
            string balance = depleted ? (extra ? "套餐已尽 · 有点数" : "是 · 已用尽") :
                used.Count > 0 ? "否 · 余 " + (100 - used.Max()).ToString("0.##") + "%" :
                allowed == true && reached == false ? "否" : "未知";
            if (blocked)
            {
                // All blocking windows must reopen. Never substitute the length of a window for a reset time.
                long reset = blocks.Count == 0 || blocks.Contains(0L) ? 0 : blocks.Max();
                if (reset > 0 && reset <= now) return new Quota("待复查", detail: detail);
                return new Quota(capped ? "消费受限" : "不可用", balance, false, reset, detail);
            }
            if (allowed == true || used.Count > 0)
                return new Quota(depleted ? "可用点数" : "可用", balance, true, next, detail);
            return new Quota("缺少用量数据");
        }
    }

    internal static class QuotaClient
    {
        static readonly HttpClient Client = CreateClient();
        static readonly SemaphoreSlim Slots = new SemaphoreSlim(3);

        static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            return new HttpClient(new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 512 * 1024 };
        }

        public static async Task<Quota> ReadAsync(AuthInfo info, CancellationToken token, HttpClient client = null)
        {
            await Slots.WaitAsync(token);
            try
            {
                // Never use a profile's third-party base URL, refresh token, or API key here.
                using (var request = new HttpRequestMessage(HttpMethod.Get, "https://chatgpt.com/backend-api/wham/usage"))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", info.AccessToken);
                    request.Headers.Add("ChatGPT-Account-Id", info.AccountId);
                    request.Headers.Accept.ParseAdd("application/json");
                    request.Headers.UserAgent.ParseAdd("CodexAccountSwitcher/1.2");
                    using (var response = await (client ?? Client).SendAsync(request, token))
                    {
                        switch ((int)response.StatusCode)
                        {
                            case 401: return new Quota("需重新登录");
                            case 403: return new Quota("查询被拒绝");
                            case 429: return new Quota("查询过频");
                        }
                        if (!response.IsSuccessStatusCode) return new Quota("查询失败", detail: "HTTP " + (int)response.StatusCode);
                        return Quota.Parse(await response.Content.ReadAsStringAsync(), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new Quota("查询超时"); }
            catch (HttpRequestException) { return new Quota("网络异常"); }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException || ex is InvalidOperationException)
            { return new Quota("数据异常"); }
            finally { Slots.Release(); }
        }
    }
}
