using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

namespace RiffDesk {
    // A different journal per open document. A locked marker belongs to a
    // live window. An unlocked marker means the writer did not close normally.
    sealed class DraftStore : IDisposable {
        public class Entry {
            public string File,Title,Key;
            public DateTime Written;
            public bool Pending,Current;
            public override string ToString(){
                return Written.ToString("MM-dd  HH:mm:ss")+"    "+(Pending?"待恢复":Current?"当前草稿":"历史记录")+"    "+Title;
            }
        }
        readonly string root;
        FileStream lease;
        string key;
        public DraftStore(string directory){root=directory;}
        string Marker(string id){return Path.Combine(root,id+".pending");}
        public void Write(byte[] bytes,string title){
            Directory.CreateDirectory(root);
            if(lease==null){
                key=Guid.NewGuid().ToString("N");
                lease=new FileStream(Marker(key),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            }
            string label=new string(title.Where(c=>!char.IsControl(c) && Array.IndexOf(Path.GetInvalidFileNameChars(),c)<0).Take(44).ToArray());
            if(label.Length>0 && char.IsHighSurrogate(label[label.Length-1]))label=label.Substring(0,label.Length-1);
            string name=key+"_"+DateTime.UtcNow.Ticks.ToString("D19")+"_"+label+".riff";
            Score.WriteSafe(Path.Combine(root,name),bytes);
            foreach(var old in Directory.GetFiles(root,key+"_*.riff").OrderByDescending(p=>p).Skip(6))Remove(old);
        }
        static void Remove(string p){try{File.Delete(p);}catch(IOException){}catch(UnauthorizedAccessException){}}
        static bool InUse(string marker){
            try{using(File.Open(marker,FileMode.Open,FileAccess.Read,FileShare.None))return false;}
            catch(FileNotFoundException){return false;}
            catch(IOException){return true;}
            catch(UnauthorizedAccessException){return true;}
        }
        public Entry[] List(){
            if(!Directory.Exists(root))return new Entry[0];
            var entries=new List<Entry>();
            foreach(string file in Directory.GetFiles(root,"*.riff")){
                var name=Path.GetFileNameWithoutExtension(file);
                Guid id;long tick;
                if(name.Length<53 || name[32]!='_' || name[52]!='_' || !Guid.TryParseExact(name.Substring(0,32),"N",out id)
                    || !long.TryParse(name.Substring(33,19),out tick) || tick<0 || tick>DateTime.MaxValue.Ticks)continue;
                string k=name.Substring(0,32);
                bool pending=File.Exists(Marker(k)) && k!=key;
                if(pending && InUse(Marker(k)))continue;
                entries.Add(new Entry{Key=k,Title=name.Substring(53),File=file,Pending=pending,Current=k==key,
                    Written=new DateTime(tick,DateTimeKind.Utc).ToLocalTime()});
            }
            return entries.OrderByDescending(x=>x.Written).ToArray();
        }
        public void Archive(Entry entry){
            if(entry.Pending && !InUse(Marker(entry.Key)))Remove(Marker(entry.Key));
        }
        public void Finish(bool keep){
            if(lease==null)return;
            string id=key;
            lease.Dispose();lease=null;key=null;
            Remove(Marker(id));
            try{
                if(!keep)foreach(var file in Directory.GetFiles(root,id+"_*.riff"))Remove(file);
                long total=0;int count=0;
                foreach(var entry in List().Where(x=>!x.Pending && !x.Current)){
                    total+=new FileInfo(entry.File).Length;
                    if(++count>36 || (count>1 && total>256L*1024*1024))Remove(entry.File);
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        // Disposal without Finish (e.g. a lost parent window) preserves recovery.
        public void Dispose(){if(lease!=null)lease.Dispose();lease=null;key=null;}
    }

    sealed partial class Studio {
        readonly Timer draftClock=new Timer{Interval=12000};
        DraftStore drafts;
        int lastDraft=-1;
        bool failedDraft;
        string recoveredName;
        void StartDrafts(){
            drafts=new DraftStore(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsFile)),"自动恢复"));
            draftClock.Tick+=(s,e)=>Checkpoint();
            Shown+=(s,e)=>{
                draftClock.Start();
                if(settingsFile==SettingsFile)BeginInvoke((Action)(()=>{
                    if(IsDisposed || dirty || path!=null)return;
                    try{if(drafts.List().Any(x=>x.Pending))ShowDrafts(true);}
                    catch(Exception ex){Status("读取恢复目录失败 · "+ex.Message);}
                }));
            };
            FormClosed+=(s,e)=>{draftClock.Stop();drafts.Finish(!dirty);};
            Disposed+=(s,e)=>{draftClock.Dispose();drafts.Dispose();};
        }
        string DraftName(){
            return path!=null?Path.GetFileNameWithoutExtension(path):recoveredName??DefaultSongName();
        }
        void Checkpoint(){
            if(!dirty || revision==lastDraft)return;
            try{
                drafts.Write(song.Encode(),DraftName());lastDraft=revision;
                if(failedDraft)Status("自动保存已恢复");
                failedDraft=false;
            }catch(Exception ex){failedDraft=true;Status("自动保存失败，请手动另存 · "+ex.Message);}
        }
        void FinishDrafts(bool keep){
            drafts.Finish(keep);lastDraft=-1;recoveredName=null;failedDraft=false;
        }
        void ShowDrafts(bool startup){
            Stop();
            if(!startup)Checkpoint();
            try{
                var choices=drafts.List().Where(x=>!startup || x.Pending).ToArray();
                if(choices.Length==0){Status("还没有恢复副本 · 修改工程后每 12 秒自动保存");return;}
                using(var d=Dialog(startup?"检测到未正常关闭的工程":"自动保存与历史版本",620,400)){
                    d.AutoScaleMode=AutoScaleMode.None;
                    d.ClientSize=new Size(LogicalToDeviceUnits(620),LogicalToDeviceUnits(400));
                    var header=new Label{Text="选择一个时间点恢复为新副本，原工程不会被覆盖。",Bounds=new Rectangle(20,14,582,32)};
                    var list=new ListBox{IntegralHeight=false,HorizontalScrollbar=true,Bounds=new Rectangle(20,51,580,222)};
                    var detail=new Label{Bounds=new Rectangle(20,283,580,54)};
                    var use=new StudioButton("恢复为副本"){AutoSize=false,Bounds=new Rectangle(464,345,136,38),DialogResult=DialogResult.OK};
                    var cancel=new StudioButton(startup?"稍后":"关闭"){AutoSize=false,Bounds=new Rectangle(350,345,100,38),DialogResult=DialogResult.Cancel};
                    var history=new StudioButton("将该组转入历史"){AutoSize=false,Bounds=new Rectangle(20,345,170,38)};
                    d.Controls.AddRange(new Control[]{header,list,detail,use,cancel,history});
                    if(DeviceDpi!=96)foreach(Control c in d.Controls)c.Scale(new SizeF(DeviceDpi/96f,DeviceDpi/96f));
                    d.CancelButton=cancel;d.AcceptButton=use;
                    list.Items.AddRange(choices);
                    list.SelectedIndexChanged+=(s,e)=>{
                        var item=list.SelectedItem as DraftStore.Entry;
                        history.Enabled=item!=null && item.Pending;
                        use.Enabled=item!=null;
                        detail.Text=item==null?"":item.Written.ToString("yyyy-MM-dd  HH:mm:ss")+"   ·   "+item.Title+"\n分轨按原路径引用。如某版损坏，可选择更早的时间点。";
                    };
                    history.Click+=(s,e)=>{
                        var item=(DraftStore.Entry)list.SelectedItem;
                        drafts.Archive(item);
                        foreach(var row in choices.Where(x=>x.Key==item.Key))row.Pending=false;
                        list.DataSource=null;list.Items.Clear();list.Items.AddRange(choices);list.SelectedIndex=0;
                    };
                    list.DoubleClick+=(s,e)=>{if(list.SelectedIndex>=0)d.DialogResult=DialogResult.OK;};
                    d.Load+=(s,e)=>{list.BackColor=palette.Paper;list.ForeColor=palette.Ink;use.BackColor=palette.Accent;use.ForeColor=palette.OnAccent;list.SelectedIndex=0;};
                    if(d.ShowDialog(this)!=DialogResult.OK || list.SelectedIndex<0)return;
                    var selected=(DraftStore.Entry)list.SelectedItem;
                    var loaded=Score.Decode(File.ReadAllBytes(selected.File));
                    if(!AllowLeave())return;
                    FinishDrafts(selected.Current || !dirty);
                    SetLoadedScore(loaded,null);
                    recoveredName=selected.Title;dirty=true;Checkpoint();
                    if(!failedDraft){drafts.Archive(selected);Status("已恢复为副本 · Ctrl + S 另存工程");}
                }
            }catch(Exception ex){Status("无法恢复，可尝试更早的版本");Error(ex);}
        }
    }
}
