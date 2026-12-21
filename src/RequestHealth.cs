using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CodexAccountSwitcher
{
    // Read only the scalar, top-level fields relevant to request sizing. Never display raw TOML.
    internal sealed class CodexSettings
    {
        public int? Context, Compact, ToolLimit, PostTurnPercent;
        public string Model, Effort;
        static readonly Regex Field = new Regex(@"^['"" ]*(model|model_reasoning_effort|model_context_window|model_auto_compact_token_limit|tool_output_token_limit|model_post_turn_compact_threshold_percent)['"" ]*\s*=\s*(?:['""]([a-zA-Z0-9_./:-]{1,100})['""]|([0-9_]+))\s*(?:#.*)?$");

        public static CodexSettings Parse(string text)
        {
            var result = new CodexSettings();
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("#")) continue;
                if (line.StartsWith("[") || line.Contains("\"\"\"") || line.Contains("'''")) break;
                var match = Field.Match(line);
                if (!match.Success) continue;
                string key = match.Groups[1].Value;
                if (key == "model") result.Model = match.Groups[2].Value;
                if (key == "model_reasoning_effort") result.Effort = match.Groups[2].Value;
                if (!int.TryParse(match.Groups[3].Value.Replace("_", ""), out int number)) continue;
                switch (key)
                {
                    case "model_context_window": result.Context = number; break;
                    case "model_auto_compact_token_limit": result.Compact = number; break;
                    case "tool_output_token_limit": result.ToolLimit = number; break;
                    case "model_post_turn_compact_threshold_percent": result.PostTurnPercent = number; break;
                }
            }
            return result;
        }

        static string Count(int? value) => value?.ToString("N0") ?? "未指定";
        public int SuggestedLimit => Context > 0 ? Math.Max(1, (int)((long)Context.Value * 75 / 100)) : 96000;
        public string Summary => "模型  " + (Model ?? "未指定") + "     推理  " + (Effort ?? "未指定") +
            "\n上下文  " + Count(Context) + "     自动压缩  " + Count(Compact) + "     工具输出  " + Count(ToolLimit) +
            "\n回合结束压缩  " + (PostTurnPercent.HasValue ? PostTurnPercent + "%" : "未指定") +
            "     " + (Context > 0 ? "按 75% 建议  " : "上下文未知，建议  ") + Count(SuggestedLimit) + " tokens";
    }

    internal sealed class RequestEvent
    {
        public long Sequence;
        public string Description;
        public string Advice;
    }

    internal static class RequestHealth
    {
        static readonly object Gate = new object();
        static readonly Queue<string> History = new Queue<string>();
        static RequestEvent error;
        static long sequence;
        static string summary;
        public static RequestEvent LastError { get { lock (Gate) return error; } }
        public static string[] Entries { get { lock (Gate) return History.Reverse().ToArray(); } }
        public static string Settings { get { lock (Gate) return summary; } }

        static void Add(string message)
        {
            if (History.Count >= 100) History.Dequeue();
            History.Enqueue(DateTime.Now.ToString("HH:mm:ss") + "   " + message);
        }

        public static void ObserveSettings()
        {
            string value;
            try { value = ApiConfig.InspectSettings().Summary; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            { value = "暂时无法读取 Codex 配置"; }
            lock (Gate)
            {
                if (summary == value) return;
                if (summary != null) Add("配置变化  ·  " + value.Replace("\n", "   "));
                summary = value;
            }
        }

        public static void Record(string path, long bytes, int code, bool local, int limitMiB, bool monitor)
        {
            if (!monitor && code != 413) return;
            var size = bytes < 1024 ? bytes + " B" : bytes < 1048576 ? (bytes / 1024d).ToString("0.0") + " KiB" : (bytes / 1048576d).ToString("0.00") + " MiB";
            string text = (local ? "本机" : "上游") + " HTTP " + code + "   ·   " + path + "   ·   " + size;
            lock (Gate)
            {
                if (code == 413)
                {
                    string advice = local ? "超过本机 " + limitMiB + " MiB 上限。请减少附件，或在编辑 API 中调高上限后重新启用。"
                        : "上游拒绝了请求。提高本机上限无效。请减少图片或附件，下调压缩阈值，或联系服务商检查网关大小限制。";
                    if (path == "/responses/compact") advice += " 压缩请求本身已过大，请新建会话。";
                    error = new RequestEvent { Sequence = ++sequence, Description = text, Advice = advice };
                }
                Add(text);
            }
        }
    }

    internal sealed class RequestDialog : Form
    {
        readonly Label settings = new Label { AutoEllipsis = true };
        readonly Label warning = new Label { ForeColor = Color.FromArgb(158, 69, 22), AutoEllipsis = true };
        readonly ListBox history = new ListBox { HorizontalScrollbar = true, IntegralHeight = false };
        readonly Timer timer = new Timer { Interval = 1500 };
        string last;

        public RequestDialog()
        {
            Text = "请求诊断";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(740, 475);
            MinimumSize = new Size(690, 465);
            BackColor = Color.White;
            var heading = new Label { Text = "Codex 配置  ·  只读跟踪顶层参数，实际运行值可能受启动参数或 profile 影响", AutoSize = true, Location = new Point(16, 14) };
            settings.SetBounds(16, 46, 706, 92);
            warning.SetBounds(16, 142, 706, 74);
            var note = new Label { Text = "最近 100 条  ·  仅本次运行，大小以请求字节计，不等于 token 数", AutoSize = true, Location = new Point(16, 222) };
            history.SetBounds(16, 250, 708, 209);
            settings.Anchor = warning.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            history.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.AddRange(new Control[] { heading, settings, warning, note, history });
            RequestHealth.ObserveSettings();
            UpdateView();
            timer.Tick += (s,e) => UpdateView();
            timer.Start();
            Disposed += (s,e) => timer.Dispose();
        }

        void UpdateView()
        {
            settings.Text = RequestHealth.Settings + "\n本机转发  " + ApiConfig.RelayStatus;
            var alert = RequestHealth.LastError;
            warning.Text = alert == null ? "本次运行未捕获 413。要查看请求大小，请在 API 设置中勾选监测并重新启用。"
                : "最近一次 413：" + alert.Description + "\n" + alert.Advice;
            var entries = RequestHealth.Entries;
            string key = string.Join("\n", entries);
            if (key == last) return;
            last = key;
            history.BeginUpdate();
            history.Items.Clear();
            history.Items.AddRange(entries);
            history.EndUpdate();
        }
    }
}
