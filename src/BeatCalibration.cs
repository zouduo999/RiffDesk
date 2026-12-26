using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;

namespace RiffDesk {
    [DataContract]
    sealed class BeatProposal {
        [DataMember] public int Tempo{get;set;}
        [DataMember] public double Offset{get;set;}
        [DataMember] public string Description{get;set;}
    }

    sealed class BeatTap {
        readonly double[] strikes=new double[4];
        public int Count{get;private set;}
        public void Clear(){Count=0;}
        public int Push(double seconds){
            if(Count>0){
                double gap=seconds-strikes[Count-1];
                if(gap>1.8 || gap<0)Clear();
                else if(gap<.16)return 0;
            }
            strikes[Count++]=seconds;
            if(Count<4)return 0;
            Clear();
            double[] delta={strikes[1]-strikes[0],strikes[2]-strikes[1],strikes[3]-strikes[2]};
            Array.Sort(delta);
            if(delta[0]<.7*delta[1] || delta[2]>1.3*delta[1])return -1;
            double interval=(3*(strikes[3]-strikes[0])+(strikes[2]-strikes[1]))/10.0;
            int tempo=(int)Math.Round(60/interval);
            return tempo<40 || tempo>280?-1:tempo;
        }
    }

    // A separate candidate score keeps listening, cancellation and failed
    // conversions independent of the song and its undo stack.
    static class BeatGrid {
        public static int Count(Score source,int tempo,double offset){
            if(tempo<40 || tempo>280 || double.IsNaN(offset) || offset>1 || offset< -240.0/tempo-.00051)
                throw new InvalidDataException("起点可提前一小节，或向后移动最多一秒。");
            double duration=source.SourceDuration;
            int old=source.RecordingTempo;
            if(duration<=0)duration=source.Bars*240.0/old+source.ReferenceOrigin;
            double elapsed=duration-Math.Min(source.ReferenceOrigin,0);
            int used=(int)Math.Ceiling(elapsed*old/240-1e-7);
            // Preserve blank measures added after the recording.
            double extra=Math.Max(0,source.Bars-used)*240.0/old;
            int bars=(int)Math.Ceiling((duration-Math.Min(0,offset)+extra)*tempo/240-1e-7);
            if(bars>Score.MaxBars)throw new InvalidDataException("按这个速度会超过 "+Score.MaxBars+" 小节。");
            return Math.Max(1,bars);
        }
        static int Round(double x){return (int)Math.Round(x,MidpointRounding.AwayFromZero);}
        static int[][] MoveParts(Score s,int tempo,double offset,int bars){
            if(s.StemMap==null)return null;
            var output=new int[s.Kinds.Length][];
            var tracks=Enumerable.Range(0,output.Length).Where(t=>s.StemMap[t]!=null).ToArray();
            if(tracks.Length==0)return null;
            var previous=s.StemMap[tracks[0]];
            foreach(int t in tracks)output[t]=Enumerable.Repeat(t,bars*16).ToArray();
            double factor=(double)tempo/s.RecordingTempo;
            double shift=(s.ReferenceOrigin-offset)*tempo/15;
            int from=0;
            for(int i=1;i<=previous.Length;i++){
                if(i<previous.Length && tracks.All(t=>s.StemMap[t][i-1]==s.StemMap[t][i]))continue;
                int a=Math.Max(0,Round(shift+from*factor)),b=Math.Min(bars*16,Round(shift+i*factor));
                if(a>=b && tracks.Any(t=>s.StemMap[t][from]!=t))
                    throw new InvalidDataException("新网格无法保留一段已交换的录音，请调整速度或起点。");
                foreach(int t in tracks)for(int k=a;k<b;k++)output[t][k]=s.StemMap[t][from];
                from=i;
            }
            return output;
        }
        public static Score Listen(Score s,int track,int bpm,double offset){
            var clip=s.BeatPreview(track,0);
            clip.Bars=Count(s,bpm,offset);
            clip.Bpm=clip.ReferenceBpm=bpm;
            clip.ReferenceOrigin=offset;
            clip.StemMap=MoveParts(s,bpm,offset,clip.Bars);
            return clip;
        }
        sealed class Stroke {
            public Hit Hit;
            public int At;
        }
        public static Score Apply(Score source,int tempo,double offset,bool regenerate){
            int bars=Count(source,tempo,offset);
            var dst=Score.Decode(source.Encode());
            double scale=(double)tempo/source.RecordingTempo;
            double shift=(source.ReferenceOrigin-offset)*tempo*8;
            dst.ReferenceBpm=dst.Bpm=tempo;
            dst.ReferenceOrigin=offset;dst.BeatOriginHint=null;
            dst.Bars=bars;
            dst.StemMap=MoveParts(source,tempo,offset,bars);
            dst.RhythmHints=null;
            dst.BeatSummary="手动校拍 · "+tempo+" BPM · 起点 "+offset.ToString("0.000")+" 秒";
            dst.Notes.Clear();
            var occupied=new HashSet<Tuple<int,int,int>>();
            Action<Hit> add=h=>{
                if(h.Step<0 || h.Step+h.Length>16*Score.MaxBars || h.Length>16)
                    throw new InvalidDataException("有音符超出谱面或时值范围。请换一个速度，或勾选从分轨重扒。");
                if(!occupied.Add(Tuple.Create(h.Track,h.Row,h.Step)))
                    throw new InvalidDataException("新网格会把同一行的音符挤在一起。请调整速度，或勾选从分轨重扒。");
                dst.Bars=Math.Max(dst.Bars,(h.Step+h.Length+15)/16);
                dst.Notes.Add(h);
            };
            Func<int,int> move=tick=>{
                int mapped=Round(shift+tick*scale);
                if(mapped< -59)throw new InvalidDataException("起点太靠后，会丢失开头的音符。请把起点前移。");
                return Math.Max(0,mapped);
            };
            for(int track=0;track<source.Kinds.Length;track++){
                if(regenerate && source.HasStem(track))continue;
                if(source.Kinds[track]!=2){
                    foreach(Hit note in source.Notes.Where(h=>h.Track==track)){
                        var next=note.Clone();
                        int at=move(note.StartTick);
                        next.Step=Round(at/120.0);
                        if(source.Kinds[track]==0 || source.Kinds[track]==4)next.Pulse=Math.Max(-59,Math.Min(59,at-120*next.Step));
                        next.Length=Math.Max(1,Round((shift+(note.Step+note.Length)*120*scale)/120.0)-next.Step);
                        if(next.SuggestLength>0)next.SuggestLength=Math.Max(2,Math.Min(16,Round(scale*next.SuggestLength)));
                        add(next);
                    }
                    continue;
                }
                var hits=new List<Stroke>();
                foreach(var note in source.PerformedNotes(track)){
                    var first=note.Clone();
                    first.Second=first.SecondPulse=0;
                    hits.Add(new Stroke{Hit=first,At=move(note.StartTick)});
                    if(note.Second==0)continue;
                    var second=first.Clone();second.Velocity=note.Second;
                    hits.Add(new Stroke{Hit=second,At=move(note.SecondTick)});
                }
                foreach(var group in hits.GroupBy(h=>h.Hit.Row)){
                    var queue=group.OrderBy(h=>h.At).ToArray();
                    for(int i=0;i<queue.Length;i++){
                        var current=queue[i];
                        var h=current.Hit;
                        h.Step=Round(current.At/120.0);
                        int delta=current.At-120*h.Step;
                        h.Pulse=Math.Max(-59,Math.Min(59,delta));
                        if(i+1<queue.Length && Math.Abs(delta)<=29 && h.Length==1){
                            var after=queue[i+1];
                            int push=after.At-(h.Step*120+60);
                            if(Math.Abs(push)<=29 && after.Hit.Length==1 && after.At-current.At>=4){
                                h.Second=after.Hit.Velocity;h.SecondPulse=push;
                                h.DrumCheck=Math.Max(h.DrumCheck,after.Hit.DrumCheck);i++;
                            }
                        }
                        add(h);
                    }
                }
            }
            if(regenerate)dst.DrumAnalysis=null;
            if(source.RhythmHints!=null && !(regenerate && source.RhythmTrack>=0 && source.RhythmTrack<source.Kinds.Length && source.HasStem(source.RhythmTrack))){
                var spans=new List<int[]>();
                foreach(var hint in source.RhythmHints){
                    int a=Math.Max(0,Round(shift/120+hint[0]*scale));
                    int b=Math.Min(dst.Bars*16,Round(shift/120+hint[1]*scale));
                    if(b>a)spans.Add(new[]{a,b,hint[2]});
                }
                dst.RhythmHints=spans.ToArray();
            }
            // Validate all transformed targets, including routing permutations.
            return Score.Decode(dst.Encode());
        }
    }

    sealed class MeterLoop:IReplaySource {
        public WaveFormat WaveFormat {get;private set;}
        public readonly byte[] Data;
        public readonly float[] Peaks=new float[4096];
        public readonly int Bars;
        public double Seconds{get{return Data.Length/(double)WaveFormat.AverageBytesPerSecond;}}
        int cursor;
        public MeterLoop(Score source,int track,int bpm,double offset,int bar,bool clicks){
            var heard=BeatGrid.Listen(source,track,bpm,offset);
            Bars=Math.Min(2,heard.Bars-bar);
            if(bar<0 || Bars<1)throw new ArgumentOutOfRangeException("bar");
            using(var wave=new StemStream(heard,bar,Bars)){
                WaveFormat=wave.WaveFormat;
                Data=new byte[wave.Frames*4];
                if(wave.Read(Data,0,Data.Length)!=Data.Length)
                    throw new InvalidDataException("无法读取选中小节的原声。");
            }
            int frames=Data.Length/4,peak=64;
            for(int i=0;i<frames;i++){
                int a=(int)BitConverter.ToInt16(Data,i*4),b=(int)BitConverter.ToInt16(Data,i*4+2);
                int power=Math.Max(Math.Abs(a),Math.Abs(b));
                int x=(int)((long)i*Peaks.Length/frames);
                if(power>Peaks[x])Peaks[x]=power;
                peak=Math.Max(peak,power);
            }
            for(int i=0;i<Peaks.Length;i++)Peaks[i]=(float)Math.Sqrt(Peaks[i]/peak);
            if(!clicks)return;
            // Short, separately pitched cues are only mixed into this loop.
            double period=60.0*WaveFormat.SampleRate/bpm;
            for(int i=0;i<frames;i++){
                int beat=(int)(i/period);
                double t=(i-beat*period)/WaveFormat.SampleRate;
                bool first=beat%4==0;
                double click=t>=.053?0:Math.Sin(t*2*Math.PI*(first?1510:1010))*
                    Math.Exp(-95*t)*Math.Min(1,2200*t)*(first?7100:5000);
                for(int j=i*4;j<i*4+4;j+=2){
                    int v=(int)(BitConverter.ToInt16(Data,j)*.76+click);
                    Data[j]=(byte)v;Data[j+1]=(byte)(v>>8);
                }
            }
        }
        public void Dispose(){}
        public void Rewind(){cursor=0;}
        public int Read(byte[] data,int offset,int count){
            int n=Math.Min(count,Data.Length-cursor);
            Buffer.BlockCopy(Data,cursor,data,offset,n);cursor+=n;return n;
        }
    }

    sealed class MeterStrip:Control {
        readonly Palette colors;
        readonly System.Windows.Forms.Timer watch=new System.Windows.Forms.Timer{Interval=30};
        MeterLoop loop;
        int bar;
        PlaybackFeed feed;
        double current=-1;
        public Action<int> Shift;
        public Action<string> Error;
        public Action<bool> Transport;
        public bool Playing{get{return feed!=null;}}
        public bool Ready{get{return loop!=null;}}
        public MeterStrip(Palette p){
            colors=p;DoubleBuffered=true;ResizeRedraw=true;
            AccessibleName="节拍波形，单击对齐最近的拍线";
            Cursor=Cursors.Hand;
            watch.Tick+=(s,e)=>{
                try{if(feed!=null){current=feed.Elapsed/loop.Seconds;Invalidate();}}
                catch(Exception ex){Stop();Error(ex.Message);}
            };
        }
        public void Clear(){Stop();loop=null;Invalidate();}
        public void Set(MeterLoop audio,int start){Clear();loop=audio;bar=start;Invalidate();}
        public void Play(){
            if(loop==null)return;
            Stop();loop.Rewind();
            var f=new PlaybackFeed(loop,true);
            feed=f;
            try{
                f.Start(ex=>{
                    if(IsDisposed || feed!=f)return;
                    Stop();if(ex!=null)Error(ex.Message);
                });
                watch.Start();Transport(true);
            }catch{Stop();throw;}
        }
        public void Stop(){
            watch.Stop();current=-1;
            if(feed!=null){var f=feed;feed=null;f.Dispose();if(Transport!=null)Transport(false);}
            Invalidate();
        }
        protected override void Dispose(bool disposing){
            if(disposing){Transport=null;Stop();watch.Dispose();}
            base.Dispose(disposing);
        }
        protected override void OnMouseDown(MouseEventArgs e){
            base.OnMouseDown(e);
            if(e.Button!=MouseButtons.Left || loop==null || Width<1 || Shift==null)return;
            double at=e.X*loop.Bars*4.0/Width;
            Shift((int)Math.Round((at-Math.Round(at))*loop.Seconds*1000/(4*loop.Bars)));
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.Clear(colors.Paper);
            if(loop==null || Width<64 || Height<34)return;
            int count=loop.Bars*4,top=LogicalToDeviceUnits(28),mid=(top+Height)/2;
            using(var lane=new SolidBrush(Palette.Mix(colors.Paper,colors.Accent,8)))
            using(var draw=new Pen(Palette.Mix(colors.Ink,colors.Accent,23)))
            using(var strong=new Pen(colors.Accent,LogicalToDeviceUnits(2)))
            using(var rule=new Pen(Palette.Mix(colors.Muted,colors.Paper,50))){
                for(int j=0;j<count;j+=4)g.FillRectangle(lane,j*Width/count,0,Width/count,Height);
                for(int i=0;i<Width;i++){
                    float high=0;
                    for(int k=i*loop.Peaks.Length/Width;k<(i+1)*loop.Peaks.Length/Width;k++)
                        high=Math.Max(loop.Peaks[k],high);
                    int h=Math.Max(1,(int)(high*(Height-mid-LogicalToDeviceUnits(7))));
                    g.DrawLine(draw,i,mid-h,i,mid+h);
                }
                for(int i=0;i<count;i++){
                    int x=Width*i/count;
                    bool first=i%4==0;
                    g.DrawLine(first?strong:rule,x,0,x,Height);
                    string label=(bar+i/4+1)+"."+(i%4+1);
                    TextRenderer.DrawText(g,label,Font,new Rectangle(x+LogicalToDeviceUnits(6),0,Width/count-5,top),
                        first?colors.Accent:colors.Muted,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
                }
                if(current>=0){
                    int x=(int)(current*Width);
                    g.DrawLine(strong,x,0,x,Height);
                    using(var marker=new SolidBrush(colors.Accent))g.FillEllipse(marker,x-5,top-5,10,10);
                }
            }
        }
    }

    sealed partial class Studio {
        void CalibrateBeat(){
            var ids=Enumerable.Range(0,song.Kinds.Length).Where(song.HasStem).ToArray();
            if(ids.Length==0){Status("先按 Ctrl + I 导入录音或打开带分轨的工程，再校准节拍。");return;}
            Stop();
            var original=song;
            using(var dialog=Dialog("校准节拍   ·   Ctrl + Shift + B",746,482))
            using(var abort=new CancellationTokenSource())
            using(var delay=new System.Windows.Forms.Timer{Interval=140}){
                dialog.AutoScaleMode=AutoScaleMode.None;
                Action<Control,int,int,int,int> put=(control,x,y,w,h)=>{
                    control.AutoSize=false;control.Bounds=new Rectangle(x,y,w,h);
                    dialog.Controls.Add(control);
                };
                Func<string,int,int,int,Label> text=(value,x,y,w)=>{
                    var item=new Label{Text=value,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
                    put(item,x,y,w,31);return item;
                };
                Func<string,int,int,int,StudioButton> button=(caption,x,y,w)=>{
                    var item=new StudioButton(caption);put(item,x,y,w,36);return item;
                };
                var title=text("当前工程     "+original.RecordingTempo+" BPM     ·     "+
                    original.Bars+" 小节",18,15,292);
                title.Font=new Font(Font,FontStyle.Bold);
                var tapping=button("跟拍测速  T",313,12,139);
                var pulses=new BeatTap();
                var time=System.Diagnostics.Stopwatch.StartNew();
                var detect=button("智能校拍",462,12,129);
                var restore=button("恢复原值",601,12,127);
                text("速度",18,63,51);
                var speed=new NumericUpDown{Minimum=40,Maximum=280,Value=original.RecordingTempo,AccessibleName="校拍速度 BPM"};
                put(speed,67,65,73,30);
                var half=button("÷ 2",147,61,54);
                var twice=button("× 2",207,61,54);
                text("起点 (毫秒)",282,63,102);
                var ms=new NumericUpDown{Minimum=-6000,Maximum=1000,Increment=5,DecimalPlaces=1,
                    Value=(decimal)Math.Round(original.ReferenceOrigin*1000,1),AccessibleName="第一小节起点毫秒"};
                put(ms,381,65,106,30);
                var back=button("提前一拍",502,61,109);
                var next=button("推后一拍",619,61,109);
                var strip=new MeterStrip(palette);put(strip,18,110,710,140);
                var choose=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="试听分轨"};
                foreach(var t in ids)choose.Items.Add(original.Names[t]);
                int primary=Array.FindIndex(ids,t=>original.Kinds[t]==2);
                choose.SelectedIndex=primary>=0?primary:Math.Max(0,Array.IndexOf(ids,grid.Track));
                StyleSelector(choose);put(choose,18,267,176,30);
                text("小节",207,264,49);
                var from=new NumericUpDown{Minimum=1,Maximum=original.Bars,Value=grid.Bar+1,AccessibleName="从第几小节试听"};
                put(from,254,267,69,30);
                var earlier=button("‹",332,261,40);
                var later=button("›",378,261,40);
                var clicks=new CheckBox{Text="节拍器",Checked=true,AccessibleName="加入节拍器提示音"};
                put(clicks,439,264,112,31);
                var play=button("循环试听",579,261,149);
                var info=text("点击波形，让最近的拍线对准这里。起点为负值时保留弱起，正值会跳过片头。",18,307,710);
                var build=new CheckBox{Text="从分轨重新扒谱",Checked=false};
                put(build,18,344,178,32);
                var keep=text("",200,344,528);
                var status=new Label{TextAlign=ContentAlignment.MiddleLeft};
                put(status,18,379,700,40);
                var summary=text("",18,427,423);
                var cancel=button("取消",458,424,105);
                var apply=button("应用节拍",578,424,150);
                dialog.CancelButton=cancel;cancel.DialogResult=DialogResult.None;
                FitDrumDialog(dialog,746,478);
                Score result=null;
                bool running=false,changing=false,resume=false;
                Func<int> rate=()=>(int)speed.Value;
                Func<double> offset=()=>ms.Value==(decimal)Math.Round(original.ReferenceOrigin*1000,1)?
                    original.ReferenceOrigin:(double)ms.Value/1000.0;
                strip.Transport=active=>play.Text=active?"停止试听":"循环试听";
                strip.Error=msg=>status.Text=msg;
                Action resetState=()=>{
                    half.Enabled=!running && rate()>=80;
                    twice.Enabled=!running && rate()<=140;
                    earlier.Enabled=!running && from.Value>1;
                    later.Enabled=!running && from.Value<from.Maximum;
                    keep.Text=build.Checked?"重写所有录音轨的谱面。可用 Ctrl + Z 撤销。":
                        "保留音符、歌词和力度，按原声时间重新对齐。";
                    apply.Text=build.Checked?"应用并重扒":"应用节拍";
                };
                Action refresh=()=>{
                    delay.Stop();
                    if(running || dialog.IsDisposed)return;
                    try{
                        int bars=BeatGrid.Count(original,rate(),offset());
                        changing=true;
                        from.Maximum=bars;
                        changing=false;
                        int bar=(int)from.Value-1;
                        var clip=new MeterLoop(original,ids[choose.SelectedIndex],rate(),offset(),bar,clicks.Checked);
                        strip.Set(clip,bar);
                        summary.Text=rate()+" BPM    ·    "+bars+" 小节    ·    "+
                            (offset()<-.05?"弱起 "+(-offset()).ToString("0.000")+" 秒":"起点 "+offset().ToString("0.000")+" 秒");
                        apply.Enabled=play.Enabled=true;
                        resetState();
                        if(resume){resume=false;strip.Play();}
                    }catch(Exception ex){
                        changing=resume=false;play.Enabled=apply.Enabled=false;summary.Text="";
                        status.Text=ex.Message;
                    }
                };
                Action update=()=>{
                    if(changing || running || dialog.IsDisposed)return;
                    resume=resume || strip.Playing;
                    strip.Clear();apply.Enabled=false;
                    delay.Stop();delay.Start();
                    status.Text="只在试听中加入提示音。第一拍音高较高，WAV 不会被修改。";
                    resetState();
                };
                Action<int,double> setClock=(tempo,start)=>{
                    double seconds=offset()+((int)from.Value-1)*240.0/rate();
                    changing=true;
                    if(start< -240.0/tempo)start%=240.0/tempo;
                    speed.Value=tempo;
                    ms.Value=(decimal)Math.Round(Math.Min(1000,Math.Max(-6000,start*1000)),1);
                    from.Maximum=Score.MaxBars;
                    from.Value=Math.Max(1,Math.Min(Score.MaxBars,1+(int)Math.Round((seconds-start)*tempo/240)));
                    changing=false;update();
                };
                Action tap=()=>{
                    if(running)return;
                    int measured=pulses.Push(time.Elapsed.TotalSeconds);
                    tapping.Text=pulses.Count>0?"跟拍   "+pulses.Count+" / 4":"跟拍测速  T";
                    if(measured>0){
                        setClock(measured,offset());
                        status.Text="跟拍测速    "+measured+" BPM    ·    可继续试听或按 T 再测。";
                    }else status.Text=measured<0?"间隔不均匀或超出速度范围，请跟着音乐再按四下。":
                        "跟着四分音符点四下，或按 T 键。还差 "+(4-pulses.Count)+" 下。";
                };
                bool held=false;dialog.KeyPreview=true;
                dialog.KeyDown+=(s,e)=>{
                    if(e.KeyData!=Keys.T)return;
                    e.SuppressKeyPress=true;
                    if(!held){held=true;tap();}
                };
                dialog.KeyUp+=(s,e)=>{if(e.KeyCode==Keys.T)held=false;};
                dialog.Deactivate+=(s,e)=>held=false;
                tapping.Click+=(s,e)=>tap();
                delay.Tick+=(s,e)=>refresh();
                speed.ValueChanged+=(s,e)=>update();ms.ValueChanged+=(s,e)=>update();
                choose.SelectedIndexChanged+=(s,e)=>update();from.ValueChanged+=(s,e)=>update();
                clicks.CheckedChanged+=(s,e)=>update();build.CheckedChanged+=(s,e)=>resetState();
                earlier.Click+=(s,e)=>from.Value=Math.Max(1,from.Value-2);
                later.Click+=(s,e)=>from.Value=Math.Min(from.Maximum,from.Value+2);
                half.Click+=(s,e)=>setClock((rate()+1)/2,offset());
                twice.Click+=(s,e)=>setClock(rate()*2,offset());
                Action<int> shift=direction=>{
                    double step=60.0/rate(),position=offset()+direction*step;
                    // Re-label the downbeat without dropping an opening pickup.
                    if(position>0)position-=step*4;
                    if(position<= -step*4)position+=step*4;
                    setClock(rate(),position);
                };
                back.Click+=(s,e)=>shift(-1);next.Click+=(s,e)=>shift(1);
                strip.Shift=delta=>ms.Value=Math.Max(ms.Minimum,Math.Min(ms.Maximum,ms.Value+delta));
                restore.Click+=(s,e)=>setClock(original.RecordingTempo,original.ReferenceOrigin);
                play.Click+=(s,e)=>{
                    if(strip.Playing){strip.Stop();return;}
                    try{resume=false;if(!strip.Ready)refresh();if(strip.Ready)strip.Play();}
                    catch(Exception ex){status.Text=ex.Message;}
                };
                Action<bool> busy=value=>{
                    running=value;resume=false;delay.Stop();strip.Stop();pulses.Clear();tapping.Text="跟拍测速  T";
                    foreach(Control c in dialog.Controls)if(!(c is Label) && c!=cancel)c.Enabled=!value;
                    resetState();
                };
                Action stop=()=>{
                    if(!running){dialog.DialogResult=DialogResult.Cancel;return;}
                    abort.Cancel();cancel.Enabled=false;status.Text="正在取消…";
                };
                cancel.Click+=(s,e)=>stop();
                dialog.FormClosing+=(s,e)=>{if(running){e.Cancel=true;stop();}};
                dialog.FormClosed+=(s,e)=>{delay.Stop();strip.Stop();};
                var log=new Progress<string>(message=>{if(running && !abort.IsCancellationRequested)status.Text=message;});
                detect.Click+=async(s,e)=>{
                    busy(true);status.Text="从现有录音分析节拍…";
                    try{
                        var job=new TranscriptionJob{Project=original,Tracks=ids,ProbeBeat=true};
                        await Task.Run(()=>job.Run(log,abort.Token));
                        abort.Token.ThrowIfCancellationRequested();
                        busy(false);
                        setClock(job.Proposal.Tempo,job.Proposal.Offset);
                        status.Text=job.Proposal.Description+"    ·    先试听，再应用。";
                    }catch(OperationCanceledException){running=false;dialog.DialogResult=DialogResult.Cancel;}
                    catch(Exception ex){busy(false);refresh();status.Text=ex.Message;}
                };
                apply.Click+=async(s,e)=>{
                    busy(true);
                    try{
                        bool replace=build.Checked;
                        int tempo=rate();double start=offset();
                        if(!replace && tempo==original.RecordingTempo && start==original.ReferenceOrigin){
                            running=false;dialog.DialogResult=DialogResult.Cancel;return;
                        }
                        status.Text="正在核对每一轨的时间…";
                        var updated=await Task.Run(()=>BeatGrid.Apply(original,tempo,start,replace));
                        abort.Token.ThrowIfCancellationRequested();
                        if(replace){
                            var job=new TranscriptionJob{Project=updated,Tracks=ids,StemOnly=false,LockedGrid=true,SmartVocal=!updated.ClassicVocal};
                            updated=await Task.Run(()=>job.Run(log,abort.Token));
                            foreach(int id in ids)if(original.Notes.Any(h=>h.Track==id) && !job.Changed.Contains(id))
                                throw new InvalidDataException("「"+original.Names[id]+"」没有识别到音符，已保留原工程。");
                        }
                        abort.Token.ThrowIfCancellationRequested();
                        running=false;result=updated;dialog.DialogResult=DialogResult.OK;
                    }catch(OperationCanceledException){running=false;dialog.DialogResult=DialogResult.Cancel;}
                    catch(Exception ex){busy(false);refresh();status.Text=ex.Message;}
                };
                dialog.Load+=(s,e)=>{
                    info.ForeColor=keep.ForeColor=palette.Muted;status.ForeColor=palette.Accent;
                    apply.BackColor=palette.Accent;apply.ForeColor=palette.OnAccent;
                    title.ForeColor=palette.Ink;resetState();refresh();
                    if(strip.Ready)status.Text="可直接调整上方速度和起点，或让「智能校拍」从原声重新估计。";
                };
                if(dialog.ShowDialog(this)!=DialogResult.OK || result==null)return;
                double when=original.ReferenceOrigin+(grid.Bar*16+grid.Column)*15.0/original.RecordingTempo;
                int cursorStep=Math.Max(0,Math.Min(result.Bars*16-1,(int)Math.Round((when-result.ReferenceOrigin)*result.RecordingTempo/15)));
                Mark();song=result;grid.Bar=cursorStep/16;grid.Column=cursorStep%16;
                if(build.Checked)foreach(int id in ids)if(song.Notes.Any(h=>h.Track==id))showWave[id]=false;
                Sync();grid.Focus();
                Status("节拍已对齐    "+result.RecordingTempo+" BPM    ·    "+result.Bars+
                    " 小节    ·    原声已保留    ·    Ctrl + Z 撤销");
            }
        }
    }
}
