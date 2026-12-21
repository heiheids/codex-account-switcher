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
    // Profiles can also opt in to size monitoring without changing the request body.
    internal sealed class OutputRelay : IDisposable
    {
        readonly int maxBody, limitMiB;
        readonly bool monitor;
        readonly HttpListener listener = new HttpListener();
        readonly HttpClient upstream;
        readonly int? limit;
        public string Status => limitMiB + " MiB 上限  ·  " + (monitor ? "监测开启" : "仅记录 413") +
            (limit.HasValue ? "  ·  最大输出 " + limit + " tokens" : "");
        public readonly string BaseUrl, LocalKey;

        public static OutputRelay Start(ApiProfile profile, int port = 0, string localKey = null)
        {
            if (!profile.NeedsRelay || profile.MaxOutputTokens <= 0 || profile.BodyLimitMiB < 1 || profile.BodyLimitMiB > 256)
                throw new ArgumentException("无效的转发设置。请编辑 API 后重新启用。");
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
            throw new IOException("无法启动本机转发，请检查端口或权限，或关闭监测并清空最大输出后重新启用。");
        }

        OutputRelay(ApiProfile profile, Uri endpoint, int port, string key)
        {
            BaseUrl = "http://127.0.0.1:" + port;
            LocalKey = key;
            limit = profile.MaxOutputTokens;
            limitMiB = profile.BodyLimitMiB;
            maxBody = limitMiB * 1024 * 1024;
            monitor = profile.MonitorRequests;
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
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var data = json.DeserializeObject(body) as Dictionary<string, object>;
            if (data == null) throw new ArgumentException("Expected a JSON request object");
            if (data.TryGetValue("max_output_tokens", out var previous) && previous is int n && n > 0)
                maximum = Math.Min(maximum, n);
            data["max_output_tokens"] = maximum;
            return json.Serialize(data);
        }

        // The usual Codex body has no max_output_tokens. Append in the original UTF-8 buffer so
        // a large image is not decoded to UTF-16, deserialized and then serialized a second time.
        static readonly byte[] LimitName = Encoding.ASCII.GetBytes("\"max_output_tokens\"");
        static void SetLimit(MemoryStream bytes, int maximum)
        {
            byte[] data = bytes.GetBuffer();
            int first = 0, last = (int)bytes.Length - 1;
            while (first <= last && data[first] <= 32) first++;
            while (last > first && data[last] <= 32) last--;
            if (first >= last || data[first] != '{' || data[last] != '}') throw new ArgumentException();
            for (int i = first; i + LimitName.Length < last; i++)
            {
                if (data[i] != '"') continue;
                int j = 0;
                while (j < LimitName.Length && data[i+j] == LimitName[j]) j++;
                if (j != LimitName.Length) continue;
                var limited = Encoding.UTF8.GetBytes(LimitBody(Encoding.UTF8.GetString(data, 0, (int)bytes.Length), maximum));
                bytes.SetLength(0);
                bytes.Write(limited, 0, limited.Length);
                return;
            }
            int prev = last - 1;
            while (prev > first && data[prev] <= 32) prev--;
            byte[] suffix = Encoding.ASCII.GetBytes((prev == first ? "" : ",") + "\"max_output_tokens\":" + maximum + "}");
            bytes.SetLength(last);
            bytes.Position = last;
            bytes.Write(suffix, 0, suffix.Length);
        }

        async Task TooLarge(HttpListenerResponse output, string path, long size)
        {
            RequestHealth.Record(path, size, 413, true, limitMiB, monitor);
            output.StatusCode = 413;
            output.Headers["X-CAS-413-Source"] = "local";
            output.ContentType = "application/json; charset=utf-8";
            var message = new JavaScriptSerializer().Serialize(new { error = new {
                type = "request_too_large", code = "cas_local_limit",
                message = "切换器本机请求体超过 " + limitMiB + " MiB，未发送至上游。请减少附件或调整 API 的请求体上限。"
            } });
            byte[] data = Encoding.UTF8.GetBytes(message);
            output.ContentLength64 = data.Length;
            await output.OutputStream.WriteAsync(data, 0, data.Length).ConfigureAwait(false);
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
                if (input.ContentLength64 > maxBody) { await TooLarge(output, path, input.ContentLength64).ConfigureAwait(false); return; }
                var buffer = new byte[16384];
                using var bytes = new MemoryStream(input.ContentLength64 > 0 ? (int)input.ContentLength64 + 64 : buffer.Length);
                {
                    int count;
                    while ((count = await input.InputStream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                    {
                        if (bytes.Length + count > maxBody) { await TooLarge(output, path, bytes.Length + count).ConfigureAwait(false); return; }
                        bytes.Write(buffer, 0, count);
                    }
                }
                if (limit.HasValue && path == "/responses")
                {
                    try { SetLimit(bytes, limit.Value); }
                    catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                    { output.StatusCode = 400; return; }
                }
                if (bytes.Length > maxBody) { await TooLarge(output, path, bytes.Length).ConfigureAwait(false); return; }
                // Construct the upstream URI from a fixed allowlist, never from a client-supplied host.
                using (var request = new HttpRequestMessage(HttpMethod.Post, path.Substring(1) + input.Url.Query))
                {
                    request.Content = new ByteArrayContent(bytes.GetBuffer(), 0, (int)bytes.Length);
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    foreach (var name in new[] { "Accept", "User-Agent", "OpenAI-Beta", "session_id", "conversation_id", "x-codex-turn-state", "x-codex-turn-metadata", "x-client-request-id" })
                        if (input.Headers[name] != null) request.Headers.TryAddWithoutValidation(name, input.Headers[name]);
                    using (var response = await upstream.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        output.StatusCode = (int)response.StatusCode;
                        RequestHealth.Record(path, bytes.Length, output.StatusCode, false, limitMiB, monitor);
                        if (output.StatusCode == 413) output.Headers["X-CAS-413-Source"] = "upstream";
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
