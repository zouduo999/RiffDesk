using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using NAudio.Wave;

namespace RiffDesk {
    interface IReplaySource : IWaveProvider, IDisposable {
        double Seconds {get;}
        void Rewind();
    }

    // Waveform similarity overlap-add. Find one offset for both stereo channels
    // so a hard-panned guitar stays in place throughout the fragment.
    sealed class PracticeAudio : IReplaySource {
        readonly short[] samples;
        int position;
        public WaveFormat WaveFormat {get; private set;}
        public double Seconds {get{return samples.Length*2.0/WaveFormat.AverageBytesPerSecond;}}
        public PracticeAudio(IReplaySource source,double seconds,double speed){
            using(source){
                WaveFormat=source.WaveFormat;
                int channels=WaveFormat.Channels,rate=WaveFormat.SampleRate;
                if(speed<.5 || speed>1 || seconds<=0 || seconds>128 || channels>2 ||
                   WaveFormat.BitsPerSample!=16 || rate<8000 || rate>192000)
                    throw new InvalidDataException("该原声格式或时长不适合循环，请使用常规采样率的录音或缩短选段。");
                int frames=(int)Math.Round(seconds*rate);
                if((long)frames*channels>24000000)throw new InvalidDataException("高采样率原曲请缩短选段。");
                var input=new short[frames*channels];
                var block=new byte[32768];
                int offset=0;
                while(offset<input.Length*2){
                    int got=source.Read(block,0,Math.Min(block.Length,input.Length*2-offset));
                    if(got==0)break;
                    Buffer.BlockCopy(block,0,input,offset,got);offset+=got;
                }
                samples=Stretch(input,rate,channels,speed);
            }
        }
        public void Rewind(){position=0;}
        public void Dispose(){}
        public int Read(byte[] data,int offset,int count){
            int n=Math.Min(count,samples.Length*2-position);
            Buffer.BlockCopy(samples,position,data,offset,n);position+=n;return n;
        }
        internal static short[] Stretch(short[] input,int rate,int channels,double speed){
            if(speed==1)return input;
            int frames=input.Length/channels,length=(int)Math.Round(frames/speed);
            int hop=Math.Max(2,rate/50),search=hop/2,stride=Math.Max(1,rate/11025);
            var output=new short[length*channels];
            Array.Copy(input,output,Math.Min(input.Length,hop*2*channels));
            var ramp=Enumerable.Range(0,hop).Select(i=>.5-.5*Math.Cos(Math.PI*(i+1)/(hop+1))).ToArray();
            for(int dest=hop;dest<length;dest+=hop){
                int count=Math.Min(hop*2,length-dest),blend=Math.Min(hop,count);
                int center=Math.Min(frames-1,(int)Math.Round(dest*speed));
                int begin=Math.Max(0,center-search),end=Math.Min(frames-blend,center+search);
                int step=stride*2*channels,best=center;
                double highest=double.NegativeInfinity,energy=0;
                int target=dest*channels,limit=(dest+blend)*channels;
                for(int k=target;k<limit;k+=step)for(int ch=0;ch<channels;ch++){
                    double value=output[k+ch];energy+=value*value;
                }
                if(energy>0 && begin<=end){
                    for(int pass=0;pass<2;pass++){
                        int left=pass==0?begin:Math.Max(begin,best-stride);
                        int right=pass==0?end:Math.Min(end,best+stride);
                        for(int start=left;start<=right;start+=pass==0?stride:1){
                            double cross=0,power=0;
                            int shift=(start-dest)*channels;
                            for(int k=target;k<limit;k+=step)for(int ch=0;ch<channels;ch++){
                                double a=input[k+shift+ch];cross+=a*output[k+ch];power+=a*a;
                            }
                            double score=2*cross/(energy+power)-.05*Math.Abs(start-center)/search;
                            if(score>highest){best=start;highest=score;}
                        }
                        if(stride==1)break;
                    }
                }
                int available=Math.Min(count,frames-best);
                for(int i=0;i<blend;i++)for(int ch=0;ch<channels;ch++){
                    int p=target+i*channels+ch;
                    int x=i<available?input[(best+i)*channels+ch]:0;
                    output[p]=(short)Math.Round(output[p]+(x-output[p])*ramp[i]);
                }
                if(available>blend)Array.Copy(input,(best+blend)*channels,output,limit,(available-blend)*channels);
            }
            return output;
        }
    }

    sealed partial class Studio {
        static readonly int[] Speeds={50,60,75,85,100};
        int practiceSpeed=75,practiceMode,practiceFirst,practiceCount=2;
        Score practiceProject;
        void RepeatPractice(){
            if(practiceProject!=song || practiceFirst+practiceCount>song.Bars){PracticePanel();return;}
            if(practiceMode==0 && !song.HasStem(grid.Track)){PracticePanel();return;}
            BeginPractice(practiceFirst,practiceCount,practiceSpeed,practiceMode);
        }
        void PracticePanel(){
            if(song.StemFiles==null && string.IsNullOrEmpty(song.ReferenceFile)){Status("请先导入原曲或分轨录音");return;}
            int here=grid.Bar,t=grid.Track;
            bool same=song==practiceProject;
            if(same && here>=practiceFirst && here<practiceFirst+practiceCount)here=practiceFirst;
            Stop();
            using(var dialog=Dialog("原声循环校谱",500,295)){
                dialog.AutoScaleMode=AutoScaleMode.None;
                dialog.ClientSize=new Size(LogicalToDeviceUnits(500),LogicalToDeviceUnits(295));
                var pick=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(106,21,370,34)};
                pick.Items.Add(song.HasStem(t)?"本轨原声  ·  "+song.Names[t]:"本轨没有录音");
                pick.Items.Add("分轨合奏  ·  沿用混音台设置");
                pick.Items.Add("整首原曲中的选段");
                if(song.DrumKit!=null)foreach(var name in DrumLayers.Labels)pick.Items.Add("鼓件独听  ·  "+name);
                int mode=same && practiceMode<pick.Items.Count?practiceMode:0;
                if(mode==0 && !song.HasStem(t))mode=song.StemFiles==null?2:1;
                pick.SelectedIndex=mode;
                var from=new NumericUpDown{Minimum=1,Maximum=song.Bars,Value=here+1,Bounds=new Rectangle(106,76,135,34)};
                var to=new NumericUpDown{Minimum=here+1,Maximum=Math.Min(here+16,song.Bars),Value=Math.Min(here+practiceCount,song.Bars),Bounds=new Rectangle(341,76,135,34)};
                var speed=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(106,128,135,34)};
                foreach(var pct in Speeds)speed.Items.Add(pct+" %");
                speed.SelectedIndex=Array.IndexOf(Speeds,practiceSpeed);
                var duration=new Label{Bounds=new Rectangle(259,130,221,32),TextAlign=ContentAlignment.MiddleRight};
                var hint=new Label{Text="最多 16 小节，慢放保留音高。空格停止，Ctrl + Shift + R 重听选段。",Bounds=new Rectangle(21,178,460,54)};
                var play=new StudioButton("开始循环"){AutoSize=false,Bounds=new Rectangle(345,236,131,40),DialogResult=DialogResult.OK};
                var cancel=new StudioButton("取消"){AutoSize=false,Bounds=new Rectangle(235,236,96,40),DialogResult=DialogResult.Cancel};
                dialog.Controls.AddRange(new Control[]{pick,from,to,speed,duration,hint,play,cancel});
                int i=0;int[] xx={21,21,257,21},yy={20,74,74,127};
                foreach(var label in new[]{"音源","起始小节","结束小节","速度"}){
                    dialog.Controls.Add(new Label{Text=label,Bounds=new Rectangle(xx[i],yy[i],84,34),TextAlign=ContentAlignment.MiddleLeft});i++;
                }
                if(DeviceDpi!=96)foreach(Control c in dialog.Controls)c.Scale(new SizeF(DeviceDpi/96f,DeviceDpi/96f));
                Action refresh=()=>{
                    int bars=(int)(to.Value-from.Value+1);
                    int pct=Speeds[speed.SelectedIndex];
                    duration.Text=bars+" 小节   ·   "+(bars*24000.0/song.RecordingTempo/pct).ToString("0.0")+" 秒 / 轮";
                    play.Enabled=pick.SelectedIndex==0?song.HasStem(t):pick.SelectedIndex!=1 || song.StemFiles!=null;
                };
                from.ValueChanged+=(s,e)=>{
                    int count=Math.Max(1,(int)(to.Value-to.Minimum)+1);
                    to.Maximum=Math.Min(from.Value+15,song.Bars);to.Minimum=from.Value;
                    to.Value=Math.Min(to.Maximum,from.Value+count-1);refresh();
                };
                to.ValueChanged+=(s,e)=>refresh();pick.SelectedIndexChanged+=(s,e)=>refresh();speed.SelectedIndexChanged+=(s,e)=>refresh();
                dialog.AcceptButton=play;dialog.CancelButton=cancel;
                dialog.Load+=(s,e)=>{duration.ForeColor=palette.Accent;play.BackColor=palette.Accent;play.ForeColor=palette.OnAccent;refresh();};
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                BeginPractice((int)from.Value-1,(int)(to.Value-from.Value)+1,Speeds[speed.SelectedIndex],pick.SelectedIndex);
            }
        }
        internal static Score PracticeMix(Score song,int mode,int t){
            var copy=Score.Decode(song.Encode());
            if(mode>=3){
                if(copy.DrumKit==null)throw new InvalidDataException("请先按 F2 拆分鼓组。");
                copy=copy.DrumKit.MixerDraft(copy);t=mode-3;
            }
            copy.Notes.Clear();copy.PreferRecordings(false);
            if(mode!=1){
                for(int i=0;i<copy.Mute.Length;i++){copy.Mute[i]=i!=t;copy.Solo[i]=false;}
                copy.GainDb[t]=0;
            }
            if(!StemStream.Needed(copy))throw new InvalidDataException("选段没有可听的分轨，请检查静音和独奏设置。");
            return copy;
        }
        void BeginPractice(int start,int count,int pct,int mode){
            Stop();
            if(mode==2 && !EnsureOriginal())return;
            int tempo=song.RecordingTempo,t=grid.Track;
            double seconds=count*240.0/tempo,speed=pct/100.0;
            var request=new ReferenceRequest{File=song.ReferenceFile,Start=song.ReferenceOrigin+start*240.0/tempo,Seconds=seconds};
            Score copy=null;
            try{if(mode!=2)copy=PracticeMix(song,mode,t);}
            catch(Exception ex){Status(ex.Message);return;}
            practiceFirst=start;practiceCount=count;practiceProject=song;practiceSpeed=pct;practiceMode=mode;
            string label=mode==0?song.Names[t]:mode==1?"合奏":mode==2?"原曲":DrumLayers.Labels[mode-3];
            string status=label+" · 循环 "+(start+1)+"–"+(start+count)+" · "+pct+"% · 空格停止";
            StartFeed(start,tempo,status,()=>{
                IReplaySource audio=mode==2?(IReplaySource)OpenOriginal(request):new StemStream(copy,start,count);
                return new PracticeAudio(audio,seconds,speed);
            },speed,count);
        }
    }
}
