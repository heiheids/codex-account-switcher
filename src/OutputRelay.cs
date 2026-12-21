using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CodexAccountSwitcher
{
    // Codex has no provider setting for the Responses max_output_tokens field.
    // Only profiles that opt into this limit use the loopback relay.
    internal sealed class OutputRelay : IDisposable
    {
        const int MaxBody = 32 * 1024 * 1024;
        readonly HttpListener listener = new HttpListener();
        readonly HttpClient upstream;
        readonly int limit;
        public readonly string BaseUrl, LocalKey;

        public static OutputRelay Start(ApiProfile profile, int port = 0, string localKey = null)
        {
            if (profile.MaxOutputTokens == null || profile.MaxOutputTokens <= 0)
                throw new ArgumentException("无效的最大输出设置。请编辑 API 后重新启用。");
            var endpoint = ApiProfile.Endpoint(profile.Url);
            var random = new Random();
            for (int i = 0; i < 12; i++)
            {
                try
                {
                    return new OutputRelay(profile, endpoint, port == 0 ? random.Next(49152, 65536) : port,
                        localKey ?? Guid.NewGuid().ToString("N"));
                }
                catch (HttpListenerException) { if (port != 0) break; }
            }
            throw new IOException("无法启动本机输出限制转发，请检查端口或权限，或清空最大输出后重新启用。");
        }

        OutputRelay(ApiProfile profile, Uri endpoint, int port, string key)
        {
            BaseUrl = "http://127.0.0.1:" + port;
            LocalKey = key;
            limit = profile.MaxOutputTokens.Value;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            upstream = new HttpClient(new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            }) { BaseAddress = endpoint, Timeout = TimeSpan.FromMinutes(10) };
            try
            {
                if (!string.IsNullOrEmpty(profile.Secret))
                    upstream.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", profile.Secret);
                listener.Prefixes.Add(BaseUrl + "/");
                listener.Start();
                _ = ListenAsync();
            }
            catch { Dispose(); throw; }
        }

        async Task ListenAsync()
        {
            try
            {
                while (listener.IsListening)
                {
                    var context = await listener.GetContextAsync().ConfigureAwait(false);
                    _ = ForwardAsync(context);
                }
            }
            catch (ObjectDisposedException) { }
            catch (HttpListenerException) { }
        }

        internal static string LimitBody(string body, int maximum)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = MaxBody };
            var data = json.DeserializeObject(body) as Dictionary<string, object>;
            if (data == null) throw new ArgumentException("Expected a JSON request object");
            if (data.TryGetValue("max_output_tokens", out var previous) && previous is int n && n > 0)
                maximum = Math.Min(maximum, n);
            data["max_output_tokens"] = maximum;
            return json.Serialize(data);
        }

        async Task ForwardAsync(HttpListenerContext context)
        {
            var input = context.Request;
            var output = context.Response;
            bool started = false;
            try
            {
                if (!IPAddress.IsLoopback(input.RemoteEndPoint.Address) || input.Headers["Authorization"] != "Bearer " + LocalKey)
                { output.StatusCode = 401; return; }
                string path = input.Url.AbsolutePath.TrimEnd('/');
                if (input.HttpMethod != "POST" || (path != "/responses" && path != "/responses/compact"))
                { output.StatusCode = 404; return; }
                if (!string.IsNullOrEmpty(input.Headers["Content-Encoding"])) { output.StatusCode = 415; return; }
                if (input.ContentLength64 > MaxBody) { output.StatusCode = 413; return; }
                var buffer = new byte[16384];
                string body;
                using (var bytes = new MemoryStream())
                {
                    int count;
                    while ((count = await input.InputStream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                    {
                        if (bytes.Length + count > MaxBody) { output.StatusCode = 413; return; }
                        bytes.Write(buffer, 0, count);
                    }
                    body = Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
                }
                if (path == "/responses")
                {
                    try { body = LimitBody(body, limit); }
                    catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                    { output.StatusCode = 400; return; }
                }
                // Construct the upstream URI from a fixed allowlist, never from a client-supplied host.
                using (var request = new HttpRequestMessage(HttpMethod.Post, path.Substring(1) + input.Url.Query))
                {
                    request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    foreach (var name in new[] { "Accept", "User-Agent", "OpenAI-Beta", "session_id", "conversation_id", "x-codex-turn-state", "x-codex-turn-metadata", "x-client-request-id" })
                        if (input.Headers[name] != null) request.Headers.TryAddWithoutValidation(name, input.Headers[name]);
                    using (var response = await upstream.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        output.StatusCode = (int)response.StatusCode;
                        output.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
                        foreach (var name in new[] { "x-request-id", "x-codex-turn-state", "retry-after" })
                            if (response.Headers.TryGetValues(name, out var values)) output.Headers[name] = string.Join(", ", values);
                        output.SendChunked = true;
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            int count;
                            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                            {
                                started = true;
                                await output.OutputStream.WriteAsync(buffer, 0, count).ConfigureAwait(false);
                                await output.OutputStream.FlushAsync().ConfigureAwait(false);
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Do not log requests, credentials or model output.
                if (started) output.Abort();
                else output.StatusCode = 502;
            }
            finally { output.Close(); }
        }

        public void Dispose()
        {
            listener.Close();
            upstream.Dispose();
        }
    }
}
