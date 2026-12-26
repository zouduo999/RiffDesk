using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RiffDesk {
    static class PlayingStyle {
        public static readonly string[] Names={"普通","击弦  H","勾弦  P","滑入此音  S","推弦  半音","推弦  全音","揉弦  ~","掌根闷音  PM","哑音  ×","点弦  T","重音  >","轻击  ( )"};
        public static readonly string[] Symbols={"","H","P","S","½","B","~","PM","×","T",">","( )"};
        public static bool Valid(Hit n,int kind){
            return (n.Second==0 || (kind==2 && n.Second>0 && n.Second<=100 && n.Length==1)) &&
                (n.Technique==0 || (kind<2 && n.Technique>=1 && n.Technique<=9) ||
                    (kind==2 && (n.Technique==10 || n.Technique==11)));
        }
        public static string Caption(Hit n){
            if(n.Technique==8)return "×";
            return n.Fret+Symbols[n.Technique];
        }
        public static int Strength(Hit h){
            return h.Technique==10?Math.Min(100,h.Velocity+15):h.Technique==11?Math.Max(1,h.Velocity/2):h.Velocity;
        }
        public static Hit Grace(Hit hit){
            var copy=hit.Clone();copy.Second=0;copy.Technique=0;copy.Velocity=hit.Second;return copy;
        }
        public static bool Connects(int art,int prior,int current){
            return art==1?prior<current:art==2?prior>current:art==3 && prior!=current;
        }
    }
    sealed partial class Studio {
        void NextDouble(){
            var list=song.Notes.Where(n=>n.Second>0).OrderBy(n=>n.Step).ThenBy(n=>n.Track).ThenBy(n=>n.Row).ToList();
            if(list.Count==0){Status("当前鼓谱没有三十二分双击。按 Ctrl + 单击可手动添加。");return;}
            int cursor=grid.Bar*16+grid.Column;
            int i=list.FindIndex(n=>n.Step>cursor || (n.Step==cursor && (n.Track>grid.Track || n.Track==grid.Track && n.Row>grid.Row)));
            if(i<0)i=0;
            var hit=list[i];
            Stop();syncing=true;track.SelectedIndex=hit.Track;grid.Row=hit.Row;grid.Bar=hit.Step/16;grid.Column=hit.Step%16;
            showWave[hit.Track]=false;modes[2]=song.HasStem(hit.Track)?0:1;Sync();grid.Focus();
            Status("双击 "+(i+1)+" / "+list.Count+" · "+song.RowLabels(2)[hit.Row]+" · 第 "+(grid.Column+1)+" 格 · Ctrl + T 编辑 · Shift + F4 下一处");
        }
        void NoteDetails(){
            if(grid.Kind==4){EditVocalNote();return;}
            if(grid.Kind>2 || grid.WaveMode || grid.View!=0){Status("请先切到 TAB 或鼓谱，在音符上按 Ctrl + 单击");return;}
            int t=grid.Track,row=grid.Row,step=grid.Bar*16+grid.Column;
            bool drum=grid.Kind==2,guitar=grid.Kind==0;
            var old=song.At(t,row,step);
            var prev=song.Notes.Where(n=>n.Track==t && n.Row==row && n.Step<step).OrderByDescending(n=>n.Step).FirstOrDefault();
            var note=old!=null?old.Clone():new Hit{Track=t,Step=step,Row=row,Velocity=(int)velocity.Value,
                Length=drum?1:(int)length.Value,Fret=drum?0:(int)fret.Value};
            Stop();
            bool linkedAudio=song.HasStem(t);int offset=(drum || guitar)?46:0,more=(linkedAudio?139:0)+offset;
            using(var d=Dialog(drum?"鼓点与双击":"弦乐奏法",480,326+more)){
                d.AutoScaleMode=AutoScaleMode.None;
                d.ClientSize=new Size(LogicalToDeviceUnits(480),LogicalToDeviceUnits(326+more));
                Func<string,int,int,int,Label> label=(text,x,y,w)=>{
                    var l=new Label{Text=text,Bounds=new Rectangle(x,y,w,32),TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
                    d.Controls.Add(l);return l;
                };
                var header=label(song.Names[t]+"   /   "+song.RowLabels(grid.Kind)[row]+"   /   第 "+(grid.Bar+1)+" 小节 · 第 "+(grid.Column+1)+" 格",21,10,438);
                label("奏法",21,58,70);label("力度",21,110,68);
                int[] ids=drum?new[]{0,10,11}:Enumerable.Range(0,10).ToArray();
                var pick=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(96,59,362,35)};
                foreach(int id in ids)pick.Items.Add(PlayingStyle.Names[id]);pick.SelectedIndex=Array.IndexOf(ids,note.Technique);
                var power=new NumericUpDown{Minimum=1,Maximum=100,Value=note.Velocity,Bounds=new Rectangle(96,110,111,32)};
                var pitch=new NumericUpDown{Maximum=24,Value=note.Fret,Bounds=new Rectangle(345,110,113,32),Visible=!drum};
                var dur=new NumericUpDown{Minimum=1,Maximum=16,Value=note.Length,Bounds=new Rectangle(96,159,111,32),Visible=!drum};
                var twice=new CheckBox{Text="双击  ·  两个三十二分音符",Checked=note.Second>0,Bounds=new Rectangle(226,108,242,35),Visible=drum};
                var second=new NumericUpDown{Minimum=1,Maximum=100,Value=note.Second>0?note.Second:note.Velocity,Bounds=new Rectangle(345,158,113,32),Visible=drum};
                var timing=new NumericUpDown{Minimum=-59,Maximum=59,Value=note.Pulse,Bounds=new Rectangle(96,202,111,32),Visible=drum || guitar,AccessibleName=guitar?"拨弦偏移":"第一击偏移"};
                var timing2=new NumericUpDown{Minimum=-29,Maximum=29,Value=note.SecondPulse,Bounds=new Rectangle(345,202,113,32),Visible=drum,AccessibleName="第二击偏移"};
                if(drum){
                    label("第二击力度",226,158,114);
                    label("首击偏移",21,202,75);label("第二击偏移",226,202,114);
                    var zero=new StudioButton("回到格线"){AutoSize=false,Bounds=new Rectangle(21,155,186,34)};
                    zero.Click+=(s,e)=>{timing.Value=timing2.Value=0;};d.Controls.Add(zero);
                }
                else{label("品位",266,110,75);label("时值",21,158,70);label("格   ·   每格为十六分音符",224,158,239);}
                Label offsetInfo=null;
                if(guitar){
                    label("拨弦偏移",21,202,75);
                    offsetInfo=label("",216,202,128);
                    var reset=new StudioButton("回到格线"){AutoSize=false,Bounds=new Rectangle(345,200,113,34)};
                    reset.Click+=(s,e)=>{timing.Value=0;};
                    d.Controls.Add(reset);
                }
                var hint=new Label{Bounds=new Rectangle(21,207,438,54)};
                var ok=new StudioButton(old==null?"写入音符":"应用"){Bounds=new Rectangle(329,271,129,38),AutoSize=false,DialogResult=DialogResult.OK};
                var cancel=new StudioButton("取消"){Bounds=new Rectangle(217,271,96,38),AutoSize=false,DialogResult=DialogResult.Cancel};
                d.Controls.AddRange(new Control[]{pick,power,pitch,dur,twice,timing,timing2,second,hint,ok,cancel});
                hint.Top+=more;ok.Top+=more;cancel.Top+=more;
                BeatScope scope=null;
                if(linkedAudio){
                    scope=new BeatScope(palette){Bounds=new Rectangle(21,198+offset,437,83)};
                    var source=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(21,296+offset,230,33)};
                    var listen=new StudioButton("半速循环这一拍"){AutoSize=false,Bounds=new Rectangle(261,290+offset,197,41)};
                    source.Items.Add(drum?"鼓组原声":"本轨原声");
                    source.AccessibleName=guitar?"吉他原声对照":"试听来源";
                    var peers=Enumerable.Range(0,song.Kinds.Length)
                        .Where(i=>guitar && i!=t && song.Kinds[i]==0 && song.HasStem(i)).ToArray();
                    if(peers.Length>0){
                        source.Items.Add("吉他合听");
                        foreach(int i in peers)source.Items.Add("对照 · "+song.Names[i]);
                    }
                    int channel=row==5?0:row==4?1:row==3?3:2;
                    if(drum && song.DrumKit!=null && song.DrumKit.Track==t)
                        source.Items.Add("只听"+DrumLayers.Labels[channel]);
                    d.Controls.AddRange(new Control[]{scope,source,listen});
                    if(drum || guitar)scope.Picked=(secondHit,value)=>{
                        var box=secondHit?timing2:timing;box.Value=Math.Min(box.Maximum,Math.Max(box.Minimum,value));
                    };
                    scope.Failed=message=>{hint.Text=message;listen.Text="半速循环这一拍";};
                    source.SelectedIndexChanged+=(s,e)=>{
                        try{
                            bool again=guitar && scope.Playing;
                            listen.Text="半速循环这一拍";
                            int picked=source.SelectedIndex;
                            int target=guitar && picked>=2?peers[picked-2]:t;
                            int mode=picked==1?(drum?3+channel:7):0;
                            scope.LoadBeat(song,target,step,mode);
                            if(again){scope.Play();listen.Text="停止试听";}
                            if(!drum && !guitar)hint.Text="高亮区是当前格，三角标记为谱面起音位置。循环试听只播放录音。";
                        }catch(Exception ex){hint.Text=ex.Message;}
                        listen.Enabled=scope.Ready;
                    };
                    listen.Click+=(s,e)=>{
                        try{
                            if(scope.Playing)scope.Stop();else scope.Play();
                            listen.Text=scope.Playing?"停止试听":"半速循环这一拍";
                        }catch(Exception ex){scope.Failed(ex.Message);}
                    };
                    d.FormClosed+=(s,e)=>scope.Stop();
                    d.Shown+=(s,e)=>source.SelectedIndex=guitar?0:source.Items.Count-1;
                }
                FitDrumDialog(d,480,326+more);
                Action refresh=()=>{
                    int a=ids[pick.SelectedIndex];
                    second.Enabled=timing2.Enabled=twice.Checked;
                    timing.Minimum=step==0?0:twice.Checked?-29:-59;
                    timing.Maximum=twice.Checked?29:59;
                    if(scope!=null){
                        scope.DoubleStrike=twice.Checked;scope.Pulse=(int)timing.Value;scope.SecondPulse=(int)timing2.Value;scope.Invalidate();
                    }
                    double ms=125.0/song.RecordingTempo;
                    if(guitar)offsetInfo.Text=(ms*(int)timing.Value).ToString("+0.0;-0.0;0")+" ms";
                    bool linked=a>=1 && a<=3;
                    ok.Enabled=!linked || (prev!=null && PlayingStyle.Connects(a,prev.Fret,(int)pitch.Value));
                    hint.Text=!ok.Enabled?"请检查同弦前一个音。击弦要升高，勾弦要降低，滑音需改变品位。":
                        drum?"每格 120 份，负值提前。首击 "+(ms*(int)timing.Value).ToString("+0.0;-0.0;0")+" ms"+
                            (twice.Checked?"，第二击 "+(ms*(int)timing2.Value).ToString("+0.0;-0.0;0")+" ms":"")+
                            (linkedAudio?"。点击波形微调，原声不变。":"。只改变音符回放和 MIDI。"):
                        linked?"连接前一个音（"+prev.Fret+" 品）与当前音。谱面标记会随 MusicXML 导出。":
                        guitar?"负值提前，正值延后。"+(linkedAudio?"点击波形微调拨弦，原声保持不变。":"每格 120 份，只改变音符回放时间。"):
                        "Ctrl + 单击可直接打开这个窗口。编辑只更新谱面，原声录音保持不变。";
                };
                timing.ValueChanged+=(s,e)=>refresh();timing2.ValueChanged+=(s,e)=>refresh();
                pick.SelectedIndexChanged+=(s,e)=>refresh();twice.CheckedChanged+=(s,e)=>refresh();pitch.ValueChanged+=(s,e)=>refresh();
                d.AcceptButton=ok;d.CancelButton=cancel;
                d.Load+=(s,e)=>{header.ForeColor=palette.Accent;ok.BackColor=palette.Accent;ok.ForeColor=palette.OnAccent;refresh();};
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                note.ClearReview();note.Technique=ids[pick.SelectedIndex];note.Second=drum && twice.Checked?(int)second.Value:0;
                if(drum || guitar){note.Pulse=(int)timing.Value;note.SecondPulse=twice.Checked?(int)timing2.Value:0;}
                note.Fret=(int)pitch.Value;note.Velocity=(int)power.Value;note.Length=drum?1:(int)dur.Value;
                Mark();if(old!=null)song.Notes.Remove(old);song.Notes.Add(note);
                grid.Focus();grid.Invalidate();InspectNote(note);
                Status((note.Second>0?"三十二分双击 · ":"")+PlayingStyle.Names[note.Technique]+" · 已更新谱面");
            }
        }
    }
}
