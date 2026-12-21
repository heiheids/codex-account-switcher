using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace CodexAccountSwitcher
{
    internal static class ApiConfig
    {
        static string Config => Path.Combine(Paths.Home,"config.toml");
        static string Read() => File.Exists(Config) ? File.ReadAllText(Config,new UTF8Encoding(false,true)) : "";
        const string Saved = "# cas-saved: ";
        // Shared provider convention adapted from CC Switch (see THIRD-PARTY-NOTICES.md).
        const string Mirror = "# cas-unified-official\r\nmodel_provider = \"custom\"\r\nmodel_providers.custom = { name = \"OpenAI\", requires_openai_auth = true, supports_websockets = true, wire_api = \"responses\" }\r\n# cas-end\r\n";
        static readonly Regex Block = new Regex(@"\A# cas-api ([a-f0-9]{32}) ([a-f0-9]{32})\n[\s\S]*?^# cas-end\n", RegexOptions.Multiline);
        static OutputRelay relay;
        internal static bool Relaying => relay != null;
        internal static string RelayStatus => relay == null ? "未运行（直连请求无法测量）" : relay.Status;
        internal static CodexSettings InspectSettings() => CodexSettings.Parse(Normalize(Read()));
        internal static void StopRelay()
        {
            relay?.Dispose();
            relay = null;
        }

        internal static void ResumeRelay()
        {
            var block = Block.Match(Normalize(Read()));
            if (relay != null || !block.Success || !block.Value.Contains("\n# cas-output-relay\n")) return;
            var active = ApiProfile.Load().FirstOrDefault(p => p.Id == block.Groups[1].Value && p.Revision == block.Groups[2].Value);
            var route = Regex.Match(block.Value, @", base_url = ""http://127\.0\.0\.1:(\d{5})"", wire_api = ""responses"", experimental_bearer_token = ""([a-f0-9]{32})"" \}\n# cas-end\n\z");
            if (active?.NeedsRelay != true || !route.Success || !int.TryParse(route.Groups[1].Value, out int port) || port < 49152 || port > 65535)
                throw new IOException("本机转发配置已变更，请重新启用对应的 API。");
            relay = OutputRelay.Start(active, port, route.Groups[2].Value);
        }
        static bool Shared(string text) { var t=Normalize(text); return t.StartsWith(MirrorLf,StringComparison.Ordinal) || Block.Match(t).Value.Contains("\nmodel_provider = \"custom\"\n"); }
        internal static bool Unified => Shared(Read());
        static void CheckShared(string original) {
            if(Regex.IsMatch(original,@"(?m)^\s*(?:\[\s*)?['"" ]*model_providers['"" ]*\s*(?:[=\]]|\.\s*['"" ]*custom['"" ]*\s*[.\]=])"))
                throw new IOException("已有 custom 或内联供应商配置，无法安全共用。未修改原配置。");
        }
        static string Official(string original) {
            CheckShared(original);
            var lines=original.Split('\n');
            for(int i=0;i<lines.Length;i++) {
                var line=lines[i].TrimStart(); if(line.StartsWith("[")) break;
                var m=Root.Match(line); if(!m.Success) continue;
                if(m.Groups[1].Value=="profile") throw new IOException("原配置指定了 profile，不能自动切换官方路由。请先关闭统一历史。");
                if(m.Groups[1].Value!="model_provider") continue;
                if(!Regex.IsMatch(m.Groups[2].Value,@"^['""]openai['""]\s*(?:#.*)?$")) throw new IOException("原配置指定了其他供应商，请先关闭统一历史再恢复原配置。");
                lines[i]=Saved+lines[i];
            }
            return Mirror+string.Join("\n",lines);
        }
        internal static void SetUnified(bool enabled) {
            var before=Read(); var norm=Normalize(before); if(enabled==Shared(norm)) return;
            var original=Original(norm); var block=Block.Match(norm); string result;
            if(!block.Success) result=enabled?Official(original):original;
            else {
                var own="cas_"+block.Groups[1].Value;
                if(enabled) CheckShared(original);
                var from=enabled?own:"custom"; var to=enabled?"custom":own;
                var a="\nmodel_provider = "+Q(from)+"\n"; var b="\nmodel_providers."+from+" = {";
                if(!block.Value.Contains(a)||!block.Value.Contains(b)) throw new IOException("API 托管配置已改变，请重新启用 API 后再试。");
                result=block.Value.Replace(a,"\nmodel_provider = "+Q(to)+"\n").Replace(b,"\nmodel_providers."+to+" = {")+norm.Substring(block.Length);
            }
            if(Read()!=before) throw new IOException("配置已改变，请刷新。");
            if(before.Contains("\r\n")) result=ToEol(Clean(result),"\r\n");
            else result=Clean(result);
            Paths.AtomicWrite(Config,result);
        }
        static readonly Regex Root = new Regex(@"^\s*(?:[""']?)(model|model_provider|model_context_window|model_auto_compact_token_limit|model_reasoning_effort|model_catalog_json|profile|service_tier|model_reasoning_summary|model_verbosity)[""']?\s*=\s*(.*)$");
        internal static string Active => Block.Match(Normalize(Read())).Groups[1].Value;
        internal static bool Current(ApiProfile p) => Block.Match(Normalize(Read())).Groups[2].Value==p.Revision;
        static string Q(string text) => Json.Serialize(text);
        // 把 LF/CRLF/混合换行统一归一化为 LF 再匹配，避免编辑器/工具改写换行导致误判。
        static string Normalize(string text) { return text.Replace("\r\n", "\n").Replace('\r', '\n'); }
        static string MirrorLf => Normalize(Mirror);
        static bool IsMirror(string input) { return Normalize(input).StartsWith(MirrorLf, StringComparison.Ordinal); }
        // 写入前消除空行、重复 \r，保证文件始终是规范 CRLF 或 LF。
        static string Clean(string text) { return Normalize(text); }
        static string ToEol(string text, string eol) { return eol == "\n" ? text : text.Replace("\n", eol); }
        static string Original(string input)
        {
            var text=Normalize(input);
            if(IsMirror(text)) return Regex.Replace(text.Substring(MirrorLf.Length),"^"+Regex.Escape(Saved),"",RegexOptions.Multiline);
            if(!Block.IsMatch(text)) {
                if(text.Contains("# cas-api ") || text.Contains("# cas-unified-official") || text.Contains(Saved)) throw new IOException("配置标记冲突，未修改配置。");
                return text;
            }
            return Regex.Replace(Block.Replace(text,"",1),"^"+Regex.Escape(Saved),"",RegexOptions.Multiline);
        }
        static string Prepare(string original)
        {
            if (Regex.IsMatch(original, @"(?m)^\s*\[\s*model_providers\s*\]")) throw new IOException("请将 [model_providers] 改为按供应商分表后再切换。原文件未改动。");
            var lines=original.Split('\n');
            for(int i=0;i<lines.Length;i++) {
                var line=lines[i].TrimStart();
                if(line.StartsWith("[")) break;
                if(line=="" || line=="\r" || line.StartsWith("#")) continue;
                var m=Root.Match(line);
                if(line.Contains("\"\"\"") || line.Contains("'''") || Regex.IsMatch(line,@"^model_providers\s*=") || Regex.IsMatch(line,@"=\s*[\[{]\s*(#.*)?$")) throw new IOException("顶层存在复杂 TOML 配置，已停止切换以保护原文件。");
                if(m.Success) lines[i]=Saved+lines[i];
            }
            return string.Join("\n",lines);
        }
        static string Catalog(ApiProfile p)
        {
            int? size=p.Context=="" ? (int?)null : int.Parse(p.Context);
            var model=new {slug=p.Model,display_name=p.Model,description=p.Name,default_reasoning_level=p.Effort==""?null:p.Effort,
                supported_reasoning_levels=ApiProfile.Levels.Where(x=>p.Effort!="").Select(x=>new {effort=x,description=x}).ToArray(),
                shell_type="unified_exec",visibility="list",supported_in_api=true,priority=1,base_instructions="You are Codex, a coding assistant. Follow the user's instructions and workspace guidance. Use available tools to inspect, edit, and verify changes.",
                support_verbosity=false,supports_reasoning_summaries=false,truncation_policy=new {mode="tokens",limit=10000},experimental_supported_tools=new string[0],context_window=size,max_context_window=size,
                input_modalities=p.Vision?new[]{"text","image"}:new[]{"text"}};
            return new JavaScriptSerializer().Serialize(new {models=new[]{model}});
        }
        internal static void Apply(ApiProfile p)
        {
            // Start before committing the new config; a bind/write failure leaves the old route alive.
            var next = p?.NeedsRelay == true ? OutputRelay.Start(p) : null;
            try { WriteConfig(p, next); }
            catch { next?.Dispose(); throw; }
            StopRelay();
            relay = next;
        }

        static void WriteConfig(ApiProfile p, OutputRelay next)
        {
            string before=Read(); var norm=Normalize(before);
            if(p==null && !Block.IsMatch(norm) && !norm.Contains("# cas-api ")) return;
            bool shared=Shared(norm);
            string original=Original(norm), result=original;
            if(shared && p==null) result=Official(original);
            if(p!=null) {
                if(shared) CheckShared(original);
                var tail=Prepare(original);
                var file=Path.Combine(Paths.Home,"cas-model-"+p.Revision+".json");
                var provider=shared?"custom":"cas_"+p.Id;
                if(!shared && original.Contains(provider)) throw new IOException("供应商名称冲突，未修改配置。");
                var text=new StringBuilder().AppendLine("# cas-api "+p.Id+" "+p.Revision)
                    .AppendLine("model = "+Q(p.Model)).AppendLine("model_provider = "+Q(provider)).AppendLine("model_catalog_json = "+Q(file));
                if(p.Context!="") text.AppendLine("model_context_window = "+int.Parse(p.Context));
                var compact = p.CompactLimit(CodexSettings.Parse(original));
                if (compact.HasValue) text.AppendLine("model_auto_compact_token_limit = " + compact.Value);
                if(p.Effort!="") text.AppendLine("model_reasoning_effort = "+Q(p.Effort));
                if(next!=null) text.AppendLine("# cas-output-relay");
                text.Append("model_providers."+provider+" = { name = "+Q(p.Name)+", base_url = "+Q(next?.BaseUrl ?? p.Url)+", wire_api = \"responses\"");
                var token = next?.LocalKey ?? p.Secret;
                if(!string.IsNullOrEmpty(token)) text.Append(", experimental_bearer_token = "+Q(token));
                result=text.AppendLine(" }").AppendLine("# cas-end").ToString()+tail;
                Paths.AtomicWrite(file,Catalog(p));
            }
            if(Read()!=before) throw new IOException("配置已被其他程序更改，请刷新后重试。");
            if(before.Contains("\r\n")) result=ToEol(Clean(result),"\r\n");
            else result=Clean(result);
            Paths.AtomicWrite(Config,result);
            var previous=Block.Match(norm).Groups[2].Value;
            if(previous!="" && previous!=p?.Revision) {
                var old=Path.Combine(Paths.Home,"cas-model-"+previous+".json");
                try { if(File.Exists(old)) File.Delete(old); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }
    }
}
