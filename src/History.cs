using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CodexAccountSwitcher
{
    // Shared-provider convention: see THIRD-PARTY-NOTICES.md. No changes to account ownership.
    internal sealed class ThreadIndex : IDisposable
    {
        const string Lib="winsqlite3.dll";
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] file,out IntPtr db,int flags,IntPtr vfs);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_prepare16_v2(IntPtr db,[MarshalAs(UnmanagedType.LPWStr)] string sql,int len,out IntPtr stmt,IntPtr tail);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int i);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_text16(IntPtr stmt,int i,[MarshalAs(UnmanagedType.LPWStr)] string text,int len,IntPtr destructor);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_changes(IntPtr db);
        IntPtr db;
        static void Check(int rc) { if(rc!=0) throw new IOException("无法操作会话索引（SQLite "+rc+"），请退出 Codex 并检查版本。"); }
        public ThreadIndex(bool write) {
            var config=Path.Combine(Paths.Home,"config.toml");
            if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME")) || (File.Exists(config) && Regex.IsMatch(File.ReadAllText(config),@"(?m)^\s*['""]?sqlite_home['""]?\s*=")))
                throw new IOException("发现自定义 SQLite 路径，暂不支持统一此历史库。");
            var file=Path.Combine(Paths.Home,"state_5.sqlite");
            if(!File.Exists(file)) throw new IOException("未找到本机 state_5.sqlite。仅支持标准 Codex 历史目录。");
            History.CheckPath(file);
            try { Check(sqlite3_open_v2(Encoding.UTF8.GetBytes(file+"\0"),out db,write?2:1,IntPtr.Zero)); }
            catch { Dispose(); throw; }
        }
        public void Dispose(){ if(db!=IntPtr.Zero) sqlite3_close(db); db=IntPtr.Zero; }
        public void Run(string sql,Action<Func<int,string>> row=null,params string[] values) {
            IntPtr stmt; Check(sqlite3_prepare16_v2(db,sql,-1,out stmt,IntPtr.Zero));
            try {
                for(int i=0;i<values.Length;i++) Check(sqlite3_bind_text16(stmt,i+1,values[i],-1,new IntPtr(-1)));
                int rc; while((rc=sqlite3_step(stmt))==100) row?.Invoke(i=>Marshal.PtrToStringUni(sqlite3_column_text16(stmt,i)));
                if(rc!=101) Check(rc);
            } finally {sqlite3_finalize(stmt);}
        }
        public List<HistoryItem> Read() {
            var rows=new List<HistoryItem>();
            Run("SELECT id,rollout_path,model_provider,creator_user_id,creator_account_id FROM threads WHERE archived=0 AND (model_provider IN ('openai','custom') OR model_provider GLOB 'cas_*')",c=>{
                var path=c(1)??"";
                if(path.StartsWith(@"\\?\")) path=path.Substring(4);
                if(History.Valid(c(2)) || c(2)=="custom") rows.Add(new HistoryItem {Id=c(0),FilePath=path,Provider=c(2),Owner=c(3)+"/"+c(4)});
            });
            if(rows.Select(x=>x.Owner).Distinct().Count()>1) throw new IOException("检测到多个账号范围，已停止批量操作，避免混用不同账号的历史。");
            return rows;
        }
        public void Update(HistoryItem item,string target) {
            Run("UPDATE threads SET model_provider=? WHERE id=? AND model_provider=? AND archived=0",null,target,item.Id,item.Provider);
            if(sqlite3_changes(db)!=1) throw new IOException("会话已变更，请重新检查。");
        }
    }

    internal sealed class HistoryItem
    {
        public string Id,FilePath,Provider,Owner,Original;
        public long Size,Stamp;
        public string Temp,Undo;
        public bool Eligible,Restorable,Pending;
        public bool Official => Provider=="openai";
        public string Ledger => Path.Combine(History.Folder,Id+".route");
        public bool Included(bool restore,bool official,bool api) => restore ? Restorable : Eligible && (Official?official:api);
    }

    internal static class History
    {
        static readonly Regex Legacy=new Regex(@"\Acas_[a-f0-9]{32}\z");
        static readonly Regex Field=new Regex("\"model_provider\"\\s*:\\s*\"([a-z0-9_]+)\"");
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        public static bool Valid(string id) => id=="openai" || Legacy.IsMatch(id??"");
        public static string Folder => Path.Combine(Paths.Home,"cas-history-backups");
        internal static void CheckPath(string file) {
            var home=Path.GetFullPath(Paths.Home).TrimEnd('\\');
            var path=Path.GetFullPath(file);
            if(!path.StartsWith(home+"\\",StringComparison.OrdinalIgnoreCase)) throw new IOException("非标准会话路径，已中止。");
            for(var part=path;part!=null && part.Length>home.Length;part=Path.GetDirectoryName(part))
                if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0) throw new IOException("不支持链接目录中的历史记录。");
        }
        static List<HistoryItem> Inspect(ThreadIndex db) {
            var rows=db.Read(); var root=Path.GetFullPath(Path.Combine(Paths.Home,"sessions"))+"\\";
            if(Directory.Exists(Folder)) CheckPath(Folder);
            foreach(var r in rows) {
                Guid id;
                if(!Guid.TryParseExact(r.Id,"D",out id)) continue;
                if(File.Exists(r.Ledger)) {
                    CheckPath(r.Ledger); r.Original=File.ReadAllText(r.Ledger).Trim();
                    if(!Valid(r.Original)) throw new IOException("备份记录无效，未改动历史。");
                }
                if(r.Provider=="custom" && r.Original==null) continue;
                if(!File.Exists(r.FilePath) || !Path.GetFullPath(r.FilePath).StartsWith(root,StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(r.FilePath).StartsWith("rollout-") || !r.FilePath.EndsWith("-"+r.Id+".jsonl",StringComparison.OrdinalIgnoreCase)) continue;
                CheckPath(r.FilePath);
                var info=new FileInfo(r.FilePath); r.Size=info.Length; r.Stamp=info.LastWriteTimeUtc.Ticks;
                if(r.Original!=null && r.Provider!="custom" && r.Original!=r.Provider) throw new IOException("发现外部更改的供应商，已停止以保护备份。");
                r.Restorable=r.Original!=null;
                r.Eligible=r.Provider!="custom";
                r.Pending=r.Restorable && r.Eligible;
            }
            return rows;
        }
        public static List<HistoryItem> Inspect(){using(var db=new ThreadIndex(false)) return Inspect(db);}
        // 单个会话文件超过阈值，续聊时请求体可能被网关以 413 拒绝。
        public static bool HasLargeSessions(long thresholdBytes = 20L * 1024 * 1024)
        {
            try { return Inspect().Any(x => x.Size > thresholdBytes); }
            catch { return false; }
        }
        static void Verify(HistoryItem row) {
            var info=new FileInfo(row.FilePath);
            if(info.Length!=row.Size || info.LastWriteTimeUtc.Ticks!=row.Stamp) throw new IOException("会话文件已变化，请退出 Codex 后重新检查。");
        }
        // Stream the large body without decoding it. Only the session_meta header is edited.
        static void Stage(HistoryItem row,string target) {
            Verify(row);
            using(var src=new FileStream(row.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read,65536))
            using(var bytes=new MemoryStream()) {
                int b; while((b=src.ReadByte())!=-1 && b!=10) {
                    if(bytes.Length>=8*1024*1024) throw new IOException("会话头超出支持范围，未迁移。");
                    bytes.WriteByte((byte)b);
                }
                var line=Utf8.GetString(bytes.ToArray());
                var root=Json.Deserialize<Dictionary<string,object>>(line.TrimStart('\ufeff'));
                var meta=(Dictionary<string,object>)root["payload"];
                var old=(string)meta["model_provider"]; var match=Field.Match(line);
                if((string)root["type"]!="session_meta" || (string)meta["id"]!=row.Id || !match.Success || match.NextMatch().Success || match.Groups[1].Value!=old ||
                   (old!=row.Provider && !(row.Restorable && (old==row.Original || old=="custom")))) throw new IOException("会话头和索引不一致，未覆盖历史。");
                if(old==target) return;
                var group=match.Groups[1]; var prefix=Utf8.GetBytes(line.Remove(group.Index,group.Length).Insert(group.Index,target));
                row.Temp=Path.Combine(Folder,Guid.NewGuid().ToString("N")+".tmp");
                using(var output=new FileStream(row.Temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    output.Write(prefix,0,prefix.Length); if(b==10) output.WriteByte(10); src.CopyTo(output,1024*1024); output.Flush(true);
                }
            }
        }
        internal static int Change(List<HistoryItem> approved,bool restore,Func<bool> running) {
            if(running() || !ApiConfig.Unified && !restore) throw new IOException("请退出 Codex，统一前先开启统一历史。");
            Directory.CreateDirectory(Folder); CheckPath(Folder);
            var prepared=new List<HistoryItem>(); var swapped=new Stack<HistoryItem>();
            using(var db=new ThreadIndex(true)) {
                db.Run("BEGIN IMMEDIATE");
                try {
                    var index=Inspect(db).ToDictionary(x=>x.Id);
                    foreach(var a in approved) {
                        HistoryItem r;
                        if(!index.TryGetValue(a.Id,out r) || r.Owner!=a.Owner || r.FilePath!=a.FilePath || r.Provider!=a.Provider || r.Original!=a.Original || !r.Included(restore,true,true)) throw new IOException("会话范围发生变化，请重新检查。");
                        prepared.Add(r); var target=restore?r.Original:"custom";
                        try { Stage(r,target); }
                        catch(Exception ex) when(ex is KeyNotFoundException || ex is InvalidCastException || ex is FormatException || ex is NullReferenceException) {
                            throw new IOException("会话头格式不受支持："+Path.GetFileName(r.FilePath)+"。已停止处理。",ex);
                        }
                        db.Update(r,target);
                    }
                    if(running() || !restore && !ApiConfig.Unified) throw new IOException("Codex 已启动或配置已变更，操作取消。");
                    foreach(var r in prepared) {
                        Verify(r);
                        if(!r.Restorable) Paths.AtomicWrite(r.Ledger,r.Provider);
                        if(r.Temp==null) continue;
                        r.Undo=Path.Combine(Folder,r.Id+"-"+Guid.NewGuid().ToString("N")+".bak");
                        File.Replace(r.Temp,r.FilePath,r.Undo); swapped.Push(r);
                    }
                    db.Run("COMMIT");
                } catch {
                    bool failed=false;
                    foreach(var r in swapped) try { File.Replace(r.Undo,r.FilePath,null); } catch { failed=true; }
                    if(failed) throw new IOException("回滚未完成，请勿启动 Codex，先使用恢复备份。");
                    foreach(var r in prepared.Where(x=>!x.Restorable)) if(File.Exists(r.Ledger)) File.Delete(r.Ledger);
                    throw;
                } finally { foreach(var r in prepared) if(r.Temp!=null && File.Exists(r.Temp)) try{ File.Delete(r.Temp); }catch(IOException){} }
            }
            if(restore) foreach(var r in prepared) {
                File.Delete(r.Ledger);
                if(r.Undo!=null && File.Exists(r.Undo)) try { File.Delete(r.Undo); } catch(IOException) {}
            }
            return prepared.Count;
        }
    }
}
