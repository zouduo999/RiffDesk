using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Studio {
        void FitDrumDialog(Form dialog,int width,int height){
            dialog.ClientSize=new Size(LogicalToDeviceUnits(width),LogicalToDeviceUnits(height));
            if(DeviceDpi!=96)foreach(Control c in dialog.Controls)c.Scale(new SizeF(DeviceDpi/96f,DeviceDpi/96f));
            var area=Screen.FromControl(this).WorkingArea;
            if(dialog.Width>area.Width || dialog.Height>area.Height){
                dialog.AutoScroll=true;
                dialog.Size=new Size(Math.Min(dialog.Width,area.Width),Math.Min(dialog.Height,area.Height));
            }
        }
        string DrumReviewHint(){
            if(string.IsNullOrEmpty(song.DrumAnalysis))return "";
            int n=song.Notes.Count(h=>h.DrumCheck!=0);
            return (n>0?"鼓谱 "+n+" 处待复听":"鼓谱校对")+"  Ctrl + Shift + G · ";
        }
        void ReviewDrums(){
            var ids=WrittenDrums();
            if(ids.Length==0){Status("请先写入鼓点，或按 Ctrl + Shift + I 生成鼓谱。");return;}
            Stop();
            int selected=Math.Max(0,Array.IndexOf(ids,grid.Track)),t=ids[selected];
            int anchor=t==grid.Track?(grid.Bar*16+grid.Column)*6+grid.Row:0;
            bool edit=false;
            using(var d=Dialog("鼓谱校对   ·   Ctrl + Shift + G",850,555)){
                d.AutoScaleMode=AutoScaleMode.None;
                Action<Control,int,int,int,int> place=(c,x,y,width,height)=>{
                    c.AutoSize=false;c.Bounds=new Rectangle(x,y,width,height);d.Controls.Add(c);
                };
                var tracks=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="鼓组轨道"};
                foreach(int id in ids)tracks.Items.Add(song.Names[id]);
                tracks.SelectedIndex=selected;place(tracks,18,17,200,34);
                var filter=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="校对范围"};
                filter.Items.AddRange(new[]{"待复听","三十二分双击","偏离格线","全部鼓点","八分三连音"});
                place(filter,237,17,159,34);
                var kit=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="筛选鼓件"};
                kit.Items.Add("所有鼓件");kit.Items.AddRange(Score.Rows[2]);kit.SelectedIndex=0;
                place(kit,409,17,143,34);
                var totals=new Label{TextAlign=ContentAlignment.MiddleRight};place(totals,563,14,267,34);
                var list=new ListBox{IntegralHeight=false,HorizontalScrollbar=true,AccessibleName="击打位置"};
                place(list,18,63,200,379);
                var title=new Label{AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};place(title,238,58,590,32);
                var paper=new Grid{Song=song,Track=t,ScorePaper=true,Colors=palette,BackColor=palette.Paper,Enabled=false,TabStop=false};
                place(paper,237,94,593,191);
                var scope=new BeatScope(palette){AccessibleName="一拍原声波形"};place(scope,237,297,593,77);
                var record=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="复听声部"};
                place(record,237,394,164,34);
                var play=new StudioButton("半速循环");place(play,411,389,127,40);
                var lane=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="改为鼓件"};
                lane.Items.AddRange(Score.Rows[2]);place(lane,563,394,126,34);
                var change=new StudioButton("更换鼓件");place(change,700,389,130,40);
                var status=new Label{AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
                place(status,18,449,809,32);
                var undoOne=new StudioButton("撤销修改");place(undoOne,18,494,104,40);
                var remove=new StudioButton("删除");place(remove,131,494,87,40);
                var confirm=new StudioButton("确认并下一处");place(confirm,237,494,159,40);
                var details=new StudioButton("细调落点");place(details,408,494,127,40);
                var locate=new StudioButton("回到此处");place(locate,563,494,126,40);
                var close=new StudioButton("关闭"){DialogResult=DialogResult.Cancel};place(close,700,494,130,40);
                d.CancelButton=close;FitDrumDialog(d,850,555);
                Hit focus=null;
                Hit[] items=new Hit[0];
                bool busy=false,hasKit=false;
                int marked=0;
                Action stop=()=>{scope.Stop();play.Text="半速循环";};
                scope.Failed=message=>{stop();status.Text=message;};
                Action load=()=>{
                    stop();play.Enabled=scope.Visible=false;
                    if(focus==null || !song.HasStem(t))return;
                    int channel=focus.Row==5?0:focus.Row==4?1:focus.Row==3?3:2;
                    int mode=hasKit && record.SelectedIndex==1?3+channel:0;
                    try{
                        scope.DoubleStrike=focus.Second>0;
                        scope.Pulse=focus.Pulse;scope.SecondPulse=focus.SecondPulse;
                        scope.LoadBeat(song,t,focus.Step,mode);
                        scope.Visible=play.Enabled=true;
                    }catch(Exception ex){status.Text=ex.Message;}
                };
                Action select=()=>{
                    stop();busy=true;
                    focus=list.SelectedIndex>=0?items[list.SelectedIndex]:null;
                    bool active=focus!=null;
                    paper.Visible=remove.Enabled=locate.Enabled=details.Enabled=lane.Enabled=confirm.Enabled=active;
                    scope.Visible=change.Enabled=play.Enabled=false;
                    record.Enabled=active && hasKit;
                    undoOne.Enabled=marked>0 && undo.Count>0;
                    if(!active){
                        title.Text=filter.SelectedIndex==0?"这个范围没有待复听的鼓点":"这个范围没有鼓点";
                        status.Text="选择其他鼓件，或切到「全部鼓点」继续校对。";lane.SelectedIndex=-1;busy=false;return;
                    }
                    anchor=focus.Step*6+focus.Row;
                    int count=focus.Second>0?2:1;
                    string pos=(125.0*focus.Pulse/song.RecordingTempo).ToString("+0.0;-0.0;0")+" ms";
                    title.Text="第 "+(focus.Step/16+1)+" 小节   /   第 "+(focus.Step%16+1)+" 格     "+
                        Score.Rows[2][focus.Row]+"   ·   力度 "+focus.Velocity+(count==2?" + "+focus.Second:"")+"   ·   首击 "+pos;
                    paper.Track=t;paper.Song=song;paper.Bar=focus.Step/16;paper.PlayStep=focus.Step;paper.Invalidate();
                    lane.SelectedIndex=focus.Row;
                    confirm.Text=focus.DrumCheck!=0?"确认并下一处":"下一处";
                    if(hasKit)record.Items[1]="只听"+(focus.Row<3?"镲片":Score.Rows[2][focus.Row]);
                    status.Text=!song.HasStem(t)?"此轨没有关联原声，仍可修改鼓件和落点。":
                        focus.DrumCheck!=0?"两种检测结果有分歧。听一拍原声，确认这个鼓点是否需要保留。":
                        "波形中的竖线标出实际击打时间。选择「细调落点」可改力度、双击和时间。";
                    busy=false;load();
                };
                Action populate=()=>{
                    busy=true;
                    var all=song.Notes.Where(h=>h.Track==t).ToArray();
                    int mode=filter.SelectedIndex,part=kit.SelectedIndex-1;
                    var triplets=DrumRhythm.Triplets(all);
                    items=all.Where(h=>(part<0 || h.Row==part) &&
                        (mode==3 || mode==0 && h.DrumCheck!=0 || mode==1 && h.Second!=0 ||
                         mode==2 && (h.Pulse!=0 || h.SecondPulse!=0) ||
                         mode==4 && triplets.Contains(DrumRhythm.VoiceBeat(h.Step,h.Row)))).OrderBy(h=>h.Step).ThenBy(h=>h.Row).ToArray();
                    totals.Text=items.Length+" 处   /   待复听 "+all.Count(h=>h.DrumCheck!=0)+"   /   双击 "+all.Count(h=>h.Second>0);
                    list.BeginUpdate();list.Items.Clear();
                    foreach(var h in items)list.Items.Add(string.Format("{0,3}  ·  {1:00}     {2}{3}{4}",h.Step/16+1,h.Step%16+1,
                        Score.Rows[2][h.Row],h.Second>0?" ×2":"",h.DrumCheck!=0?"  •":""));
                    int i=Array.FindIndex(items,h=>h.Step*6+h.Row>=anchor);
                    if(items.Length>0)list.SelectedIndex=i>=0?i:0;
                    list.EndUpdate();busy=false;select();
                };
                Action refresh=()=>{
                    busy=true;t=ids[tracks.SelectedIndex];
                    hasKit=song.DrumKit!=null && song.DrumKit.Track==t && song.HasStem(t);
                    record.Items.Clear();record.Items.Add(song.HasStem(t)?"鼓组原声":"没有原声");
                    if(hasKit)record.Items.Add("只听此鼓件");record.SelectedIndex=hasKit?1:0;
                    kit.SelectedIndex=0;filter.SelectedIndex=song.Notes.Any(h=>h.Track==t && h.DrumCheck!=0)?0:3;
                    busy=false;populate();
                };
                list.SelectedIndexChanged+=(s,e)=>{if(!busy)select();};
                tracks.SelectedIndexChanged+=(s,e)=>{if(!busy){anchor=0;refresh();}};
                kit.SelectedIndexChanged+=(s,e)=>{if(!busy)populate();};
                filter.SelectedIndexChanged+=(s,e)=>{if(!busy)populate();};
                record.SelectedIndexChanged+=(s,e)=>{if(!busy)load();};
                lane.SelectedIndexChanged+=(s,e)=>{change.Enabled=focus!=null && lane.SelectedIndex>=0 && lane.SelectedIndex!=focus.Row;};
                play.Click+=(s,e)=>{
                    try{if(scope.Playing)stop();else{scope.Play();play.Text="停止试听";}}
                    catch(Exception ex){scope.Failed(ex.Message);}
                };
                Action<string> updated=message=>{
                    marked=Math.Min(marked+1,undo.Count);Sync();populate();
                    status.Text=message+"   ·   只更改谱面，原声保留。";
                };
                confirm.Click+=(s,e)=>{
                    if(focus==null)return;
                    if(focus.DrumCheck==0){list.SelectedIndex=(list.SelectedIndex+1)%items.Length;return;}
                    Mark();focus.DrumCheck=0;anchor++;updated("已确认鼓点");
                };
                change.Click+=(s,e)=>{
                    if(focus==null || !change.Enabled)return;
                    if(song.At(t,lane.SelectedIndex,focus.Step)!=null){status.Text="目标鼓件在同一格已有音符，未覆盖。";return;}
                    Mark();focus.Row=lane.SelectedIndex;focus.ClearReview();anchor=focus.Step*6+focus.Row;updated("已改为"+Score.Rows[2][focus.Row]);
                };
                remove.Click+=(s,e)=>{
                    if(focus==null)return;
                    Mark();song.Notes.Remove(focus);updated("已移除这一格的"+Score.Rows[2][focus.Row]);
                };
                undoOne.Click+=(s,e)=>{if(marked>0 && undo.Count>0){stop();Undo();marked--;populate();status.Text="已撤销上一次鼓谱修改。";}};
                Action jump=()=>{
                    if(focus==null)return;
                    stop();syncing=true;track.SelectedIndex=t;
                    grid.Row=focus.Row;grid.Bar=focus.Step/16;grid.Column=focus.Step%16;
                    showWave[t]=false;modes[2]=song.HasStem(t)?0:1;Sync();d.DialogResult=DialogResult.OK;
                };
                locate.Click+=(s,e)=>jump();list.DoubleClick+=(s,e)=>jump();
                details.Click+=(s,e)=>{edit=true;jump();};
                d.FormClosed+=(s,e)=>scope.Stop();
                d.Load+=(s,e)=>{
                    title.ForeColor=palette.Accent;paper.BackColor=palette.Paper;
                    confirm.BackColor=palette.Accent;confirm.ForeColor=palette.OnAccent;
                    refresh();
                };
                if(d.ShowDialog(this)==DialogResult.OK){grid.Focus();if(edit)NoteDetails();}
            }
        }
    }
}
