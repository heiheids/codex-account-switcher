using System;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodexAccountSwitcher
{
    internal sealed class HistoryDialog : Form
    {
        bool busy;
        internal HistoryDialog(Func<bool> running) {
            Text="统一 Codex 会话历史"; Font=new Font("Microsoft YaHei UI",9.5f); AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(548,385); StartPosition=FormStartPosition.CenterParent; BackColor=Color.White;
            FormBorderStyle=FormBorderStyle.FixedDialog; MaximizeBox=MinimizeBox=false;
            var items=History.Inspect();
            var official=new CheckBox{Checked=true,AutoSize=true,Location=new Point(24,70),Text="已有官方会话（"+items.Count(x=>x.Eligible && x.Official)+"）"};
            var api=new CheckBox{Checked=true,AutoSize=true,Location=new Point(24,105),Text="本工具之前创建的第三方 API 会话（"+items.Count(x=>x.Eligible && !x.Official)+"）"};
            var backup=items.Where(x=>x.Restorable).ToList();
            var info=new Label{Bounds=new Rectangle(24,143,500,48),ForeColor=Color.FromArgb(0,96,155)};
            var apply=new Button{Text="立即统一历史",Bounds=new Rectangle(24,324,154,36),BackColor=Color.FromArgb(0,105,194),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};
            var restore=new Button{Text="恢复备份 ("+backup.Count+")",Enabled=backup.Count>0,Bounds=new Rectangle(188,324,154,36)};
            var close=new Button{Text="关闭",Bounds=new Rectangle(434,324,90,36),DialogResult=DialogResult.Cancel};
            var link=new LinkLabel{Text="打开本地备份目录",AutoSize=true,Location=new Point(24,284),Enabled=Directory.Exists(History.Folder)};
            link.Click+=(s,e)=>System.Diagnostics.Process.Start("explorer.exe","\""+History.Folder+"\"");
            Controls.AddRange(new Control[]{new Label{Text="选择要纳入共享模式的旧会话",Font=new Font(Font,FontStyle.Bold),Bounds=new Rectangle(24,23,500,28)},official,api,info,
                new Label{Text="只改供应商标识，不改模型、推理等级或账号归属。跳过归档、缺失和压缩文件。\n备份含原始对话，请勿外传。继续对话时，历史内容可能发送给当前服务商。恢复仅还原原绑定，保留后续新增消息。",Bounds=new Rectangle(24,192,502,88),ForeColor=Color.SaddleBrown},link,apply,restore,close});
            CancelButton=close;
            Action refresh=()=>{
                var selected=items.Where(x=>x.Included(false,official.Checked,api.Checked)).ToList();
                apply.Enabled=selected.Count>0 && ApiConfig.Unified;
                var skipped=items.Count(x=>!x.Eligible && x.Provider!="custom");
                info.Text=(ApiConfig.Unified?"待统一 "+selected.Count+" 个，约需 "+Math.Ceiling(selected.Sum(x=>(double)x.Size)/1048576)+" MB 空间。":"请先在主界面勾选「统一 Codex 会话历史」。")+"\n共享标识："+items.Count(x=>x.Provider=="custom")+" 个  ·  不支持："+skipped+" 个  ·  已有备份："+backup.Count+" 个";
            };
            official.CheckedChanged+=(s,e)=>refresh();api.CheckedChanged+=(s,e)=>refresh();refresh();
            FormClosing+=(s,e)=>{if(busy)e.Cancel=true;};
            Func<bool,Task> run=async undo=>{
                if(running()){MessageBox.Show(this,"请完全退出 Codex，包括托盘程序。关闭窗口后再试。");return;}
                var selected=undo?backup:items.Where(x=>x.Included(false,official.Checked,api.Checked)).ToList();
                string msg=undo?"将还原 "+selected.Count+" 个会话原来的供应商绑定，不回退消息。\n如要退出共享模式，请再关闭主界面的开关，并切回对应的原供应商。":"将备份并统一 "+selected.Count+" 个会话。\n之后继续这些会话时，历史消息和代码可能发送给你选择的第三方 API。";
                if(MessageBox.Show(this,msg+"\n\n处理期间请勿启动 Codex，是否继续？",Text,MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
                busy=true;UseWaitCursor=true;apply.Enabled=restore.Enabled=close.Enabled=official.Enabled=api.Enabled=false;
                info.Text="正在处理会话，请勿启动 Codex…";
                try {
                    int n=await Task.Run(()=>History.Change(selected,undo,running));
                    MessageBox.Show(this,(undo?"已恢复 ":"已统一 ")+n+" 个会话。请重新打开 Codex。",Text);
                } catch(Exception ex) {MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
                finally {busy=false; UseWaitCursor=false; Close();}
            };
            apply.Click+=async (s,e)=>await run(false); restore.Click+=async (s,e)=>await run(true);
        }
    }
}
