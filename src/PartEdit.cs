using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RiffDesk {
    // One source index per sixteenth note. Only edited tracks carry a map.
    // Each column is a permutation, so no source is lost or heard twice.
    static class PartEdit {
        public static void Validate(Score s){
            var map=s.StemMap;
            if(map==null)return;
            if(map.Length!=s.Kinds.Length || s.StemFiles==null)throw new InvalidDataException("声部编辑缺少分轨录音。");
            int steps=0;
            var tracks=Enumerable.Range(0,map.Length).Where(t=>map[t]!=null).ToArray();
            foreach(int t in tracks){
                if(steps==0)steps=map[t].Length;
                if(steps<1 || steps>Score.MaxBars*16 || map[t].Length!=steps || !s.HasStem(t) ||
                   (s.Kinds[t]!=0 && s.Kinds[t]!=4))throw new InvalidDataException("声部编辑范围无效。");
            }
            var seen=new int[map.Length];
            for(int n=0;n<steps;n++)foreach(int t in tracks){
                int src=map[t][n];
                if(src<0 || src>=map.Length || map[src]==null || s.Kinds[t]!=s.Kinds[src] || seen[src]==n+1)
                    throw new InvalidDataException("声部编辑的轨道对应关系无效。");
                seen[src]=n+1;
            }
        }
        public static Score Exchange(Score song,int a,int b,int start,int end){
            if(start<0 || end>song.Bars*16 || start>=end || a==b || !song.HasStem(a) || !song.HasStem(b) ||
               song.Kinds[a]!=song.Kinds[b] || (song.Kinds[a]!=0 && song.Kinds[a]!=4))
                throw new ArgumentException("请选择同一类型的两条人声或吉他录音及有效的时间范围。");
            var s=Score.Decode(song.Encode());
            var map=s.StemMap??new int[s.Kinds.Length][];
            int size=Math.Max(s.Bars*16,map.Where(m=>m!=null).Select(m=>m.Length).DefaultIfEmpty(0).Max());
            for(int t=0;t<map.Length;t++){
                if(map[t]==null && t!=a && t!=b)continue;
                int n=map[t]==null?0:map[t].Length;
                Array.Resize(ref map[t],size);
                for(;n<size;n++)map[t][n]=t;
            }
            for(int n=start;n<end;n++){
                int saved=map[a][n];map[a][n]=map[b][n];map[b][n]=saved;
            }
            foreach(int t in new[]{a,b})if(map[t].All(v=>v==t))map[t]=null;
            s.StemMap=map.Any(row=>row!=null)?map:null;
            foreach(var hit in s.Notes)if(hit.Step>=start && hit.Step<end){
                if(hit.Track==a)hit.Track=b;
                else if(hit.Track==b)hit.Track=a;
            }
            if(s.StemPeaks!=null && s.SourceDuration>0){
                int[] x=s.StemPeaks[a],y=s.StemPeaks[b];
                if(x!=null && y!=null && x.Length==y.Length){
                    double scale=x.Length/s.SourceDuration;
                    int lo=(int)Math.Round((s.ReferenceOrigin+start*15.0/s.RecordingTempo)*scale);
                    int hi=(int)Math.Round((s.ReferenceOrigin+end*15.0/s.RecordingTempo)*scale);
                    for(int p=Math.Max(0,lo);p<Math.Min(x.Length,hi);p++){int tmp=x[p];x[p]=y[p];y[p]=tmp;}
                }
            }
            Validate(s);return s;
        }
    }

    // Equal, complementary ramps suppress clicks at an edit while keeping
    // identical gain on both stereo channels. Segments use global grid time.
    sealed class PartEnvelope {
        const int Fade=110;
        readonly List<int> starts=new List<int>(),stops=new List<int>();
        public readonly float[] Values;
        public PartEnvelope(Score score,int target,int source,int first,int size,bool sourceBounds=false){
            Values=new float[size];
            var map=score.StemMap[target];
            double frames=StemStream.Rate*15.0/score.RecordingTempo;
            int origin=sourceBounds?-(int)Math.Round(score.ReferenceOrigin*StemStream.Rate):(int)Math.Round(frames*first*16);
            bool on=source==target;
            if(on)starts.Add(int.MinValue/4);
            for(int n=0;n<=map.Length;n++){
                bool audible=(n<map.Length?map[n]:target)==source;
                if(audible==on)continue;
                int at=(int)Math.Round(frames*n)-origin;
                if(audible)starts.Add(at);
                else stops.Add(at);
                on=audible;
            }
            if(on)stops.Add(int.MaxValue/4);
        }
        public bool Fill(int frame,int count){
            Array.Clear(Values,0,count);
            int index=stops.BinarySearch(frame-Fade);
            if(index<0)index=~index;
            bool active=false;
            for(;index<starts.Count && starts[index]-Fade<frame+count;index++){
                int left=starts[index]-frame,right=stops[index]-frame;
                int stop=Math.Min(count,right+Fade);
                for(int i=Math.Max(0,left-Fade);i<stop;i++){
                    int delta=Math.Min(i-left,right-i);
                    Values[i]=delta>=Fade?1:(delta+Fade)/(2f*Fade);
                }
                active=true;
            }
            return active;
        }
    }

    sealed partial class Studio {
        void SwapParts(){
            int t=grid.Track;
            if(!song.HasStem(t) || (grid.Kind!=4 && grid.Kind!=0)){
                Status("先选中一条人声或吉他录音，再按 Ctrl + J");return;
            }
            var partners=Enumerable.Range(0,song.Kinds.Length).Where(i=>i!=t && song.Kinds[i]==grid.Kind && song.HasStem(i)).ToArray();
            if(partners.Length==0){Status("需要两条同类录音才可交换。请先分出多条人声或吉他。");return;}
            int here=grid.Bar;
            int count=1;
            if(practiceProject==song && here>=practiceFirst && here<practiceFirst+practiceCount){
                here=practiceFirst;count=practiceCount;
            }
            Stop();
            using(var d=Dialog("交换选段声部",530,335)){
                d.AutoScaleMode=AutoScaleMode.None;
                d.ClientSize=new Size(LogicalToDeviceUnits(530),LogicalToDeviceUnits(335));
                var one=new Label{Text=song.Names[t],Bounds=new Rectangle(20,19,202,36),TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
                var other=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(277,21,232,36)};
                foreach(int p in partners)other.Items.Add(song.Names[p]);
                other.SelectedIndex=0;
                Action<string,int,int,int> caption=(label,x,y,w)=>d.Controls.Add(new Label{Text=label,Bounds=new Rectangle(x,y,w,34),TextAlign=ContentAlignment.MiddleLeft});
                caption("⇄",233,18,40);caption("小节",105,66,85);caption("格（每小节 16 格）",247,66,220);
                caption("从",21,104,76);caption("到（含）",21,153,85);
                var startBar=new NumericUpDown{Minimum=1,Maximum=song.Bars,Value=here+1,Bounds=new Rectangle(105,106,109,32)};
                var endBar=new NumericUpDown{Minimum=1,Maximum=song.Bars,Value=here+count,Bounds=new Rectangle(105,155,109,32)};
                var startStep=new NumericUpDown{Minimum=1,Maximum=16,Value=1,Bounds=new Rectangle(247,106,100,32)};
                var endStep=new NumericUpDown{Minimum=1,Maximum=16,Value=16,Bounds=new Rectangle(247,155,100,32)};
                var a=new StudioButton("试听 A"){AutoSize=false,Bounds=new Rectangle(369,99,140,39)};
                var b=new StudioButton("试听 B"){AutoSize=false,Bounds=new Rectangle(369,148,140,39)};
                var note=new Label{Bounds=new Rectangle(20,199,489,71)};
                var apply=new StudioButton("交换选段"){AutoSize=false,Bounds=new Rectangle(374,279,135,39),DialogResult=DialogResult.OK};
                var cancel=new StudioButton("取消"){AutoSize=false,Bounds=new Rectangle(261,279,101,39),DialogResult=DialogResult.Cancel};
                d.Controls.AddRange(new Control[]{one,other,startBar,startStep,endBar,endStep,a,b,note,apply,cancel});
                if(DeviceDpi!=96)foreach(Control c in d.Controls)c.Scale(new SizeF(DeviceDpi/96f,DeviceDpi/96f));
                d.AcceptButton=apply;d.CancelButton=cancel;
                using(var monitor=new System.Media.SoundPlayer()){
                    MemoryStream playing=null;
                    Action stop=()=>{
                        if(playing!=null){monitor.Stop();monitor.Stream=null;playing.Dispose();playing=null;}
                        a.Text="试听 "+(song.Names[t].Length<=6?song.Names[t]:"左侧轨道");
                        string name=song.Names[partners[other.SelectedIndex]];
                        b.Text="试听 "+(name.Length<=6?name:"右侧轨道");
                    };
                    Func<int> first=()=>(int)((startBar.Value-1)*16+startStep.Value-1);
                    Func<int> last=()=>(int)((endBar.Value-1)*16+endStep.Value);
                    Action refresh=()=>{
                        stop();
                        int len=last()-first();
                        apply.Enabled=a.Enabled=b.Enabled=len>0;
                        note.Text=len<=0?"结束位置不能早于起始位置。":
                            "选中 "+len+" 格，交换录音和在选段内起音的音符。原始 WAV 保留。试听当前归属，最多 4 小节。应用后可用 Ctrl + Z 撤销。";
                    };
                    foreach(var num in new[]{startBar,startStep,endBar,endStep})num.ValueChanged+=(s,e)=>refresh();
                    other.SelectedIndexChanged+=(s,e)=>refresh();
                    Action<int,StudioButton> listen=(id,button)=>{
                        bool was=button.Text=="停止试听";stop();if(was)return;
                        try{
                            int start=first(),frames=(int)Math.Round(Math.Min(64,last()-start)*15.0/song.RecordingTempo*StemStream.Rate);
                            int skip=(int)Math.Round(start%16*15.0/song.RecordingTempo*StemStream.Rate);
                            var clip=PracticeMix(song,0,id);
                            clip.StemStartBar=start/16;clip.Bars=Math.Min(5,song.Bars-clip.StemStartBar);
                            var bytes=StemStream.Render(clip);
                            int n=Math.Min(frames*4,bytes.Length-44-skip*4);
                            Buffer.BlockCopy(bytes,44+skip*4,bytes,44,n);
                            Buffer.BlockCopy(BitConverter.GetBytes(n+36),0,bytes,4,4);
                            Buffer.BlockCopy(BitConverter.GetBytes(n),0,bytes,40,4);
                            playing=new MemoryStream(bytes,0,44+n,false);
                            monitor.Stream=playing;monitor.Load();monitor.PlayLooping();button.Text="停止试听";
                        }catch(Exception ex){stop();Error(ex);}
                    };
                    a.Click+=(s,e)=>listen(t,a);b.Click+=(s,e)=>listen(partners[other.SelectedIndex],b);
                    d.Load+=(s,e)=>{one.ForeColor=palette.Accent;apply.BackColor=palette.Accent;apply.ForeColor=palette.OnAccent;refresh();};
                    d.FormClosed+=(s,e)=>stop();
                    if(d.ShowDialog(this)!=DialogResult.OK)return;
                    int p=partners[other.SelectedIndex];
                    try{
                        var revised=PartEdit.Exchange(song,t,p,first(),last());
                        bool remember=practiceProject==song;
                        Mark();song=revised;if(remember)practiceProject=song;
                        Sync();bar.Value=first()/16+1;
                        Status("已交换 "+song.Names[t]+" 与 "+song.Names[p]+" 的选段 · Ctrl + Z 撤销");
                    }catch(Exception ex){Error(ex);}
                }
            }
        }
    }
}
