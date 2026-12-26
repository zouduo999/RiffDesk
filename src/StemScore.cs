using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Studio {
        readonly StudioButton scoreButton=new StudioButton("生成谱面");
        static int FretSpan(System.Collections.Generic.IEnumerable<Hit> chord){
            var frets=chord.Where(n=>n.Fret>0).Select(n=>n.Fret).ToArray();
            return frets.Length<2?0:frets.Max()-frets.Min();
        }
        void NextStretch(){
            var chords=song.Notes.Where(n=>song.Kinds[n.Track]==0)
                .GroupBy(n=>new {n.Step,n.Track})
                .Select(g=>new {Note=g.OrderByDescending(n=>n.Fret).First(),Span=FretSpan(g)})
                .Where(g=>g.Span>4).OrderBy(g=>g.Note.Step).ThenBy(g=>g.Note.Track).ToList();
            if(chords.Count==0){Status("当前可见的吉他谱中没有跨度超过 4 品的和弦");return;}
            int step=grid.Bar*16+grid.Column;
            int i=chords.FindIndex(g=>g.Note.Step>step || (g.Note.Step==step && g.Note.Track>grid.Track));
            if(i<0)i=0;
            var chord=chords[i];var hit=chord.Note;
            Stop();syncing=true;track.SelectedIndex=hit.Track;
            grid.Row=hit.Row;grid.Bar=hit.Step/16;grid.Column=hit.Step%16;
            showWave[hit.Track]=false;modes[0]=song.HasStem(hit.Track)?0:3;Sync();grid.Focus();
            Status("复核 "+(i+1)+" / "+chords.Count+" · 第 "+(grid.Bar+1)+" 小节第 "+(grid.Column+1)+" 格 · 跨 "+chord.Span+
                " 品 · F5 独听"+(song.HasStem(hit.Track)?"  F9 听分轨":"")+"  F4 下一处");
        }
        internal static Score ScoreClip(Score original,int t,int start){
            var clip=Score.Decode(original.Encode());
            int offset=start*16;
            clip.Bars=Math.Min(4,clip.Bars-start);
            if(clip.HasStem(t)){
                clip.StemStartBar=start;
                if(clip.ReferenceBpm>0)clip.Bpm=clip.ReferenceBpm;
            }
            for(int i=0;i<clip.Mute.Length;i++){clip.Solo[i]=false;clip.Mute[i]=i!=t;}
            clip.GainDb[t]=0;
            clip.Notes.RemoveAll(n=>n.Track!=t || n.Step+n.Length<=offset || n.Step>=offset+clip.Bars*16);
            foreach(var n in clip.Notes){
                int end=Math.Min(clip.Bars*16,n.Step+n.Length-offset);
                n.Step=Math.Max(0,n.Step-offset);n.Length=end-n.Step;
            }
            return clip;
        }
        void PlayScoreClip(){
            int t=grid.Track,start=grid.Bar;
            if(song.FromRecording(t)){
                if(arrange.Auditioning==t && (feed!=null || preparing))Stop();
                else PlayFrom(start,t);
                return;
            }
            string key="score:"+t+":"+start;
            if(referenceActive && referenceSource==key){Stop();return;}
            Stop();
            try{
                var clip=ScoreClip(song,t,start);
                if(clip.Notes.Count==0){Status("从这里起的 "+clip.Bars+" 小节内没有本轨音符");return;}
                ListenClip(key,song.Names[t]+" · 只听谱面","F5",start,clip.Bars,clip.Bars*240.0/clip.Bpm,()=>Audio.Render(clip));
            }catch(Exception ex){Error(ex);}
        }
        static string PartName(int kind){
            return new[]{"吉他 TAB","贝斯 TAB","鼓谱","旋律谱","人声旋律"}[kind];
        }
        void ScoreFromStems(){
            int[] ids=Enumerable.Range(0,song.Kinds.Length).Where(song.HasStem).ToArray();
            if(ids.Length==0){ChooseTranscription();return;}
            Stop();
            using(var dialog=Dialog("从分轨生成谱面",528,448))
            using(var cancel=new CancellationTokenSource()){
                dialog.AutoScaleMode=AutoScaleMode.None;
                dialog.ClientSize=new Size(LogicalToDeviceUnits(528),LogicalToDeviceUnits(448));
                Action<Control,int,int,int,int> put=(c,x,y,w,h)=>{
                    c.AutoSize=false;
                    c.Bounds=new Rectangle(LogicalToDeviceUnits(x),LogicalToDeviceUnits(y),
                        LogicalToDeviceUnits(w),LogicalToDeviceUnits(h));
                    dialog.Controls.Add(c);
                };
                int[] counts=ids.Select(t=>song.Notes.Count(n=>n.Track==t)).ToArray();
                string head=(song.ReferenceBpm>0?song.ReferenceBpm:song.Bpm)+" BPM    ·    "+song.Bars+" 小节    ·    4/4 拍";
                put(new Label{Text=head,TextAlign=ContentAlignment.MiddleLeft,Font=new Font(Font,FontStyle.Bold)},20,12,335,32);
                var clock=new StudioButton("校准节拍…");
                put(clock,366,9,142,36);
                clock.Click+=(s,e)=>dialog.DialogResult=DialogResult.Retry;
                var choices=new CheckedListBox{CheckOnClick=true,IntegralHeight=false,BorderStyle=BorderStyle.FixedSingle,
                    AccessibleName="选择要扒谱的分轨"};
                put(choices,20,51,488,211);
                for(int i=0;i<ids.Length;i++){
                    int t=ids[i],k=song.Kinds[t];
                    string suffix=counts[i]==0?"":"    ·    已有 "+counts[i]+" 个音符";
                    choices.Items.Add(song.Names[t]+"    →    "+PartName(k)+suffix,counts[i]==0 && k<=2);
                }
                if(choices.CheckedIndices.Count==0 && Array.IndexOf(ids,grid.Track)>=0)
                    choices.SetItemChecked(Array.IndexOf(ids,grid.Track),true);
                var current=new StudioButton("只选当前轨");
                put(current,20,270,127,32);
                current.Enabled=song.HasStem(grid.Track);
                var band=new StudioButton("吉他、贝斯和鼓");
                put(band,155,270,158,32);
                var melody=new CheckBox{Text="智能人声谱 · 非商用",AccessibleName="智能人声谱",Checked=!song.ClassicVocal};
                put(melody,326,270,182,32);
                melody.Visible=ids.Any(t=>song.Kinds[t]==4);
                Func<bool> vocalSelected=()=>choices.CheckedIndices.Cast<int>().Any(i=>song.Kinds[ids[i]]==4);
                melody.Enabled=vocalSelected();
                choices.ItemCheck+=(s,e)=>melody.Enabled=Enumerable.Range(0,ids.Length)
                    .Any(i=>song.Kinds[ids[i]]==4 && (i==e.Index?e.NewValue==CheckState.Checked:choices.GetItemChecked(i)));
                current.Click+=(s,e)=>{for(int i=0;i<ids.Length;i++)choices.SetItemChecked(i,ids[i]==grid.Track);};
                band.Click+=(s,e)=>{for(int i=0;i<ids.Length;i++)choices.SetItemChecked(i,song.Kinds[ids[i]]<=2);};
                var hint=new Label{Text="选中的轨道将播放分轨原声。已有音符会被重写，可用 Ctrl+Z 撤销。",TextAlign=ContentAlignment.MiddleLeft};
                put(hint,20,308,488,46);
                var status=new Label{Text="直接读取已有分轨，无需重新分离。",AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
                put(status,20,355,488,34);
                var start=new StudioButton("开始扒谱");
                var abort=new StudioButton("取消");
                put(start,377,394,131,38);put(abort,274,394,95,38);
                dialog.AcceptButton=start;dialog.CancelButton=abort;abort.DialogResult=DialogResult.None;
                bool running=false;
                dialog.Load+=(s,e)=>{
                    choices.BackColor=palette.Panel;choices.ForeColor=palette.Ink;
                    hint.ForeColor=palette.Muted;status.ForeColor=palette.Accent;
                    start.BackColor=palette.Accent;start.ForeColor=palette.OnAccent;
                };
                Action stop=()=>{
                    if(!running){dialog.DialogResult=DialogResult.Cancel;return;}
                    cancel.Cancel();abort.Enabled=false;status.Text="正在取消…";
                };
                abort.Click+=(s,e)=>stop();
                dialog.FormClosing+=(s,e)=>{if(running){e.Cancel=true;stop();}};
                Score result=null;
                int[] changed=null;
                int requested=0;
                start.Click+=async(s,e)=>{
                    var selected=choices.CheckedIndices.Cast<int>().Select(i=>ids[i]).ToArray();
                    if(selected.Length==0){status.Text="先选择要扒谱的轨道。";return;}
                    foreach(int t in selected)if(!File.Exists(song.StemFiles[t])){
                        status.Text="找不到分轨录音 · "+song.Names[t];return;
                    }
                    requested=selected.Length;
                    melody.Enabled=clock.Enabled=start.Enabled=choices.Enabled=current.Enabled=band.Enabled=false;
                    running=true;status.Text="正在分析分轨…";
                    try{
                        var job=new TranscriptionJob{Project=song,Tracks=selected,StemOnly=false,SmartVocal=melody.Checked};
                        var progress=new Progress<string>(v=>{if(running && !cancel.IsCancellationRequested)status.Text=v;});
                        result=await Task.Run(()=>job.Run(progress,cancel.Token));
                        changed=job.Changed;
                        running=false;dialog.DialogResult=cancel.IsCancellationRequested?DialogResult.Cancel:DialogResult.OK;
                    }catch(OperationCanceledException){running=false;dialog.DialogResult=DialogResult.Cancel;}
                    catch(Exception ex){
                        running=false;melody.Enabled=vocalSelected();clock.Enabled=start.Enabled=choices.Enabled=band.Enabled=true;current.Enabled=song.HasStem(grid.Track);
                        status.Text="没有改动工程，可调整选择后重试。";Error(ex);
                    }
                };
                var action=dialog.ShowDialog(this);
                if(action==DialogResult.Retry){CalibrateBeat();return;}
                if(action!=DialogResult.OK || result==null || changed==null || changed.Length==0)return;
                int pick=changed.Contains(grid.Track)?grid.Track:changed[0];
                Mark();song=result;foreach(int t in changed)showWave[t]=false;grid.Row=grid.Column=0;syncing=true;track.SelectedIndex=pick;
                modes[0]=modes[1]=modes[2]=0;Sync();
                int total=song.Notes.Count(n=>changed.Contains(n.Track));
                Status((changed.Any(t=>song.Kinds[t]==4)?VocalReviewHint():"")+(changed.Any(t=>song.Kinds[t]==2)?DrumReviewHint():"")+"已生成 "+changed.Length+" 条谱面 · "+total+" 个音符"+
                    (requested>changed.Length?" · "+(requested-changed.Length)+" 轨未识别，已保留原内容":"")+" · F9 对照原声");
            }
        }
    }
}
