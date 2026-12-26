using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Studio {
        readonly StudioButton reviewButton=new StudioButton("校对 TAB");
        void ReviewGuitar(){
            var ids=Enumerable.Range(0,song.Kinds.Length).Where(id=>song.Kinds[id]==0 && song.Notes.Any(n=>n.Track==id)).ToArray();
            if(ids.Length==0){Status("请先写入或生成吉他 TAB");return;}
            Stop();
            int selected=Math.Max(0,Array.IndexOf(ids,grid.Track)),t=ids[selected];
            int anchor=t==grid.Track?grid.Bar*16+grid.Column:0;
            using(var d=Dialog("吉他校谱   ·   Ctrl + G",830,550))
            using(var cancel=new CancellationTokenSource()){
                d.AutoScaleMode=AutoScaleMode.None;
                d.ClientSize=new Size(LogicalToDeviceUnits(830),LogicalToDeviceUnits(550));
                Action<Control,int,int,int,int> place=(c,x,y,w,h)=>{
                    c.AutoSize=false;c.Bounds=new Rectangle(x,y,w,h);d.Controls.Add(c);
                };
                var tracks=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
                foreach(int id in ids)tracks.Items.Add(song.Names[id]);
                tracks.SelectedIndex=selected;place(tracks,18,17,204,34);
                var filter=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
                filter.Items.AddRange(new[]{"待复听","可优化指法","奏法建议","全部音符","同音异弦待选","起音待确认"});filter.SelectedIndex=0;
                place(filter,237,17,154,34);
                var scan=new StudioButton("分析本轨原声");place(scan,408,12,155,39);
                var totals=new Label{TextAlign=ContentAlignment.MiddleRight};place(totals,570,14,239,34);
                var list=new ListBox{IntegralHeight=false,HorizontalScrollbar=true};place(list,18,65,204,372);
                var title=new Label{TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};place(title,239,59,570,33);
                var paper=new Grid{Track=t,Bar=0,ScorePaper=true,Colors=palette,BackColor=palette.Paper,TabStop=false,Enabled=false};
                place(paper,237,98,572,194);
                var scope=new BeatScope(palette);place(scope,237,304,425,60);
                var play=new StudioButton("半速听原声");place(play,674,315,135,39);
                var current=new Label{TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};place(current,237,368,572,32);
                var shapes=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};place(shapes,237,406,424,34);
                var change=new StudioButton("应用指法");place(change,674,401,135,39);
                var status=new Label{TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};place(status,18,446,791,35);
                var all=new StudioButton("优化本轨指法");place(all,18,491,158,40);
                var confirm=new StudioButton("保留原谱");place(confirm,237,491,128,40);
                var technique=new StudioButton("采用奏法");place(technique,374,491,141,40);
                var locate=new StudioButton("回到此处");place(locate,555,491,125,40);
                var close=new StudioButton("关闭");place(close,689,491,120,40);
                d.CancelButton=close;close.DialogResult=DialogResult.None;
                if(DeviceDpi!=96)foreach(Control c in d.Controls)c.Scale(new SizeF(DeviceDpi/96f,DeviceDpi/96f));
                if(d.Width>Screen.FromControl(this).WorkingArea.Width || d.Height>Screen.FromControl(this).WorkingArea.Height){
                    d.AutoScroll=true;d.Size=new Size(Math.Min(d.Width,Screen.FromControl(this).WorkingArea.Width-8),Math.Min(d.Height,Screen.FromControl(this).WorkingArea.Height-8));
                }
                GuitarEvent[] plan=null;
                GuitarEvent focus=null;
                Score preview=null;
                bool busy=false,refreshing=false;
                Action silence=()=>{scope.Stop();play.Text="半速听原声";};
                scope.Failed=message=>{silence();status.Text=message;};
                Action display=()=>{
                    if(focus==null || shapes.SelectedIndex<0)return;
                    var grip=(Grip)shapes.SelectedItem;
                    change.Enabled=grip!=focus.Current;
                    preview.Notes.Clear();
                    foreach(var n in song.Notes)if(n.Track==t && n.Step/16==focus.Step/16 && n.Step!=focus.Step)preview.Notes.Add(n);
                    for(int i=0;i<focus.Notes.Length;i++){
                        var n=focus.Notes[i].Clone();n.Row=grip.Rows[i];n.Fret=grip.Frets[i];preview.Notes.Add(n);
                    }
                    paper.Song=preview;paper.Track=t;paper.Bar=focus.Step/16;paper.PlayStep=focus.Step;paper.Invalidate();
                };
                shapes.SelectedIndexChanged+=(s,e)=>display();
                Action select=()=>{
                    silence();
                    focus=list.SelectedItem as GuitarEvent;
                    bool active=focus!=null;
                    paper.Visible=scope.Visible=active;
                    shapes.Items.Clear();
                    play.Enabled=change.Enabled=technique.Enabled=confirm.Enabled=false;
                    locate.Enabled=shapes.Enabled=active;
                    if(!active){
                        title.Text="这里没有待处理的音符";current.Text="";
                        status.Text="可切换到「全部音符」查看其他指法，或分析带录音的吉他轨。";return;
                    }
                    anchor=focus.Step;
                    title.Text="第 "+(anchor/16+1)+" 小节  /  第 "+(anchor%16+1)+" 格     "+(focus.Why.Length>0?focus.Why:focus.Better?"建议减少换把或缩小跨度":"检查当前指法");
                    current.Text="原指法     "+focus.Current;
                    status.Text=focus.Locked?"保留原指法，以免截断延音或拆开已标注的奏法。":
                        (focus.Reason&16)!=0?"音高可在多根弦上弹出。对照前后把位，选择顺手的同音指法。":
                        (focus.Reason&32)!=0?"请半速复听，确认是否有新的拨弦。回到谱面按 Ctrl + T 可微调。":
                        "下拉选择可预览同音指法。应用只改弦位和品位，保留原声、音高、时值和力度。";
                    shapes.Items.Add(focus.Current);
                    if(focus.Better)shapes.Items.Add(focus.Best);
                    foreach(var grip in focus.Options)if(grip!=focus.Best && grip!=focus.Current)shapes.Items.Add(grip);
                    shapes.SelectedIndex=focus.Better?1:0;
                    shapes.Enabled=shapes.Items.Count>1;
                    confirm.Enabled=focus.Notes.Any(n=>n.Flagged);
                    technique.Enabled=focus.Art!=0;
                    technique.Text=focus.Joined.Length>0?"合并为推弦":focus.Art==0?"采用奏法":"采用"+PlayingStyle.Names[focus.Art];
                    if(focus.Joined.Length>0)status.Text="采用后会把连续 "+(focus.Joined.Length+1)+" 个音合为 "+focus.ListenLength+" 格推弦，沿用首音力度。先听原声确认。";
                    scope.Visible=song.HasStem(t);
                    if(song.HasStem(t)){
                        try{
                            scope.Pulse=focus.Notes.Min(h=>h.Pulse);
                            scope.LoadBeat(song,t,anchor,0,focus.ListenLength);play.Enabled=true;
                        }
                        catch(Exception ex){status.Text="无法读取本轨原声 · "+ex.Message;}
                    }
                };
                Action populate=()=>{
                    refreshing=true;
                    int mode=filter.SelectedIndex;
                    var picks=plan.Where(x=>mode==3 || (mode==0 && (x.Art!=0 || x.Reason!=0)) ||
                        (mode==1 && x.Better) || (mode==2 && x.Art!=0) ||
                        (mode==4 && (x.Reason&16)!=0) || (mode==5 && (x.Reason&32)!=0)).ToArray();
                    list.BeginUpdate();list.Items.Clear();list.Items.AddRange(picks);
                    int pos=Array.FindIndex(picks,x=>x.Step>=anchor);
                    if(picks.Length>0)list.SelectedIndex=Math.Max(0,pos);
                    list.EndUpdate();refreshing=false;
                    select();
                };
                Action<bool> refresh=choose=>{
                    plan=GuitarEvent.Plan(song,t);
                    preview=new Score{Kinds=song.Kinds,Names=song.Names,GuitarTuning=song.GuitarTuning,Bars=song.Bars};
                    int count=plan.Count(x=>x.Better),pending=plan.Count(x=>x.Reason!=0 || x.Art!=0);
                    totals.Text=pending+" 处复听   ·   "+count+" 组指法";
                    all.Enabled=count>0;all.Text=count>0?"优化 "+count+" 组指法":"无需优化指法";
                    scan.Enabled=song.HasStem(t);
                    refreshing=true;
                    if(choose)filter.SelectedIndex=pending>0?0:count>0?1:3;
                    refreshing=false;
                    populate();
                };
                list.SelectedIndexChanged+=(s,e)=>{if(!refreshing)select();};
                filter.SelectedIndexChanged+=(s,e)=>{if(!refreshing)populate();};
                tracks.SelectedIndexChanged+=(s,e)=>{t=ids[tracks.SelectedIndex];anchor=0;refresh(true);};
                play.Click+=(s,e)=>{
                    if(scope.Playing){silence();return;}
                    try{scope.Play();play.Text="停止试听";}catch(Exception ex){scope.Failed(ex.Message);}
                };
                Action<string> updated=message=>{
                    Sync();refresh(false);status.Text=message+" · 回主窗后可用 Ctrl + Z 撤销";
                };
                change.Click+=(s,e)=>{
                    if(focus==null || !change.Enabled)return;
                    Mark();focus.Apply((Grip)shapes.SelectedItem);updated("已应用本组指法");
                };
                all.Click+=(s,e)=>{
                    int count=plan.Count(x=>x.Better);
                    if(count==0)return;
                    Mark();foreach(var item in plan)if(item.Better)item.Apply(item.Best);
                    updated("已优化 "+count+" 组同音指法");
                };
                confirm.Click+=(s,e)=>{
                    if(focus==null)return;
                    Mark();foreach(var h in focus.Notes)h.ClearReview();anchor++;updated("已保留原谱并取消此处标记");
                };
                technique.Click+=(s,e)=>{
                    if(focus==null || focus.Art==0)return;
                    Mark();focus.Accept(song);anchor++;updated("已写入奏法");
                };
                locate.Click+=(s,e)=>{
                    if(focus==null)return;
                    syncing=true;track.SelectedIndex=t;
                    grid.Row=focus.Notes[0].Row;grid.Bar=anchor/16;grid.Column=anchor%16;
                    showWave[t]=false;modes[0]=song.HasStem(t)?0:3;Sync();
                    d.DialogResult=DialogResult.OK;
                };
                Action abort=()=>{
                    if(!busy){d.DialogResult=DialogResult.Cancel;return;}
                    cancel.Cancel();close.Enabled=false;status.Text="正在取消…";
                };
                close.Click+=(s,e)=>abort();
                d.FormClosing+=(s,e)=>{if(busy){e.Cancel=true;abort();}};
                d.FormClosed+=(s,e)=>silence();
                scan.Click+=async(s,e)=>{
                    silence();busy=true;
                    foreach(Control c in d.Controls)if(c!=close && c!=status)c.Enabled=false;
                    close.Text="取消分析";status.Text="正在检查本轨，保留已有谱面…";
                    Score result=null;
                    try{
                        var job=new TranscriptionJob{Project=Score.Decode(song.Encode()),Tracks=new[]{t},ReviewTab=true};
                        var progress=new Progress<string>(msg=>{if(busy && !cancel.IsCancellationRequested)status.Text=msg;});
                        result=await Task.Run(()=>job.Run(progress,cancel.Token));
                    }catch(OperationCanceledException){}
                    catch(Exception ex){Error(ex);}
                    busy=false;
                    if(cancel.IsCancellationRequested){d.DialogResult=DialogResult.Cancel;return;}
                    foreach(Control c in d.Controls)if(c!=paper)c.Enabled=true;
                    close.Text="关闭";
                    if(result!=null){
                        Mark();song=result;Sync();anchor=0;
                    }
                    refresh(true);
                    if(result==null)status.Text="分析未完成，已保留原谱。";
                };
                d.Load+=(s,e)=>{
                    list.BackColor=palette.Paper;list.ForeColor=palette.Ink;totals.ForeColor=palette.Accent;
                    title.ForeColor=palette.Accent;paper.BackColor=palette.Paper;scan.BackColor=palette.Accent;scan.ForeColor=palette.OnAccent;
                    refresh(true);
                };
                if(d.ShowDialog(this)==DialogResult.OK)grid.Focus();
            }
        }
    }
}
