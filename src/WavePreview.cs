using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RiffDesk {
    [DataContract]
    sealed class WaveSummary {
        [DataMember] public double Seconds {get;set;}
        [DataMember] public int Rate {get;set;}
        [DataMember] public int Channels {get;set;}
        [DataMember] public int[] Peaks {get;set;}
        static WaveSummary PcmPreview(string source){
            using(var input=new NAudio.Wave.WaveFileReader(source)){
                var f=input.WaveFormat;
                if(f.Encoding!=NAudio.Wave.WaveFormatEncoding.Pcm || f.BitsPerSample!=16 ||
                    f.SampleRate<1 || f.Channels<1 || f.Channels>8 || f.BlockAlign!=2*f.Channels)return null;
                int stride=f.BlockAlign,peak=1;
                long samples=input.Length/stride;
                if(samples==0)return null;
                var levels=new int[360];var bytes=new byte[8192*stride];
                for(int i=0;i<levels.Length;i++){
                    long a=i*samples/levels.Length,b=(i+1)*samples/levels.Length;
                    if(input.Position!=a*stride)input.Position=a*stride;
                    int count=input.Read(bytes,0,(int)Math.Min(8192,b-a)*stride);
                    int local=0;
                    for(int off=0;off+1<count;off+=2)local=Math.Max(local,Math.Abs((int)BitConverter.ToInt16(bytes,off)));
                    levels[i]=local;peak=Math.Max(peak,local);
                }
                for(int i=0;i<levels.Length;i++)levels[i]=(int)Math.Round(100*Math.Sqrt(levels[i]/(double)peak));
                return new WaveSummary{Seconds=samples/(double)f.SampleRate,Channels=f.Channels,Rate=f.SampleRate,Peaks=levels};
            }
        }
        public static WaveSummary Load(string source) {
            if(string.Equals(Path.GetExtension(source),".wav",StringComparison.OrdinalIgnoreCase)){
                try{var result=PcmPreview(source);if(result!=null)return result;}
                catch(IOException){}catch(FormatException){}catch(ArgumentException){}
            }
            string app=AppDomain.CurrentDomain.BaseDirectory;
            var args="-B -X utf8 \""+Path.Combine(app,"扒谱.py")+"\" --preview \""+source+"\"";
            var start=new ProcessStartInfo(TranscriptionJob.Interpreter(false),args){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=app,RedirectStandardError=true,RedirectStandardOutput=true};
            using(var process=Process.Start(start)){
                process.BeginErrorReadLine();
                var read=process.StandardOutput.ReadToEndAsync();
                if(!process.WaitForExit(15000)){process.Kill();return null;}
                if(process.ExitCode!=0)return null;
                using(var data=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(read.Result)))
                    return (WaveSummary)new DataContractJsonSerializer(typeof(WaveSummary)).ReadObject(data);
            }
        }
    }
    sealed class WavePreview : Control {
        readonly Palette colors;
        readonly string fileName;
        WaveSummary wave;
        public WavePreview(Palette palette,string file) {
            DoubleBuffered=true;ResizeRedraw=true;TabStop=false;
            colors=palette;fileName=file;AccessibleName=Path.GetFileName(file);
            BackColor=colors.Panel;
        }
        public async void LoadWave(){
            try{wave=await Task.Run(()=>WaveSummary.Load(fileName));}
            catch(Exception){wave=null;}
            if(!IsDisposed)Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            var g=e.Graphics;
            int inset=LogicalToDeviceUnits(14),w=Width-2*inset;
            if(w<20)return;
            var textRect=new Rectangle(inset,LogicalToDeviceUnits(7),w,LogicalToDeviceUnits(26));
            var flags=TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix;
            using(var title=new Font(Font,FontStyle.Bold))
                TextRenderer.DrawText(g,Path.GetFileName(fileName),title,textRect,colors.Ink,flags);
            int mid=Height/2+LogicalToDeviceUnits(3),amplitude=LogicalToDeviceUnits(19);
            using(var axis=new Pen(colors.Line))g.DrawLine(axis,inset,mid,Width-inset,mid);
            string meta=Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
            if(wave!=null && wave.Peaks!=null && wave.Peaks.Length>0){
                int stride=Math.Max(2,LogicalToDeviceUnits(2));
                using(var ink=new Pen(colors.Accent,Math.Max(1,stride-1))){
                    for(int x=0;x<w;x+=stride){
                        int level=Math.Max(1,amplitude*wave.Peaks[x*wave.Peaks.Length/w]/100);
                        g.DrawLine(ink,inset+x,mid-level,inset+x,mid+level);
                    }
                }
                meta+="   ·   "+(wave.Rate/1000.0).ToString("0.##")+" kHz   ·   "+(wave.Channels==1?"单声道":wave.Channels==2?"立体声":wave.Channels+" 声道");
                string duration=TimeSpan.FromSeconds(wave.Seconds).ToString(@"mm\:ss");
                textRect.Y=Height-LogicalToDeviceUnits(30);
                TextRenderer.DrawText(g,duration,Font,textRect,colors.Muted,flags|TextFormatFlags.Right);
            }
            textRect.Y=Height-LogicalToDeviceUnits(30);
            TextRenderer.DrawText(g,meta,Font,textRect,colors.Muted,flags);
        }
    }

    sealed class PartChoice : CheckBox {
        readonly Palette palette;
        readonly Color tone;
        public PartChoice(string name,Palette colors,int track){
            Text=name;Checked=true;AutoSize=false;Cursor=Cursors.Hand;
            palette=colors;tone=track==5?Palette.Mix(colors.Tracks[1],colors.Tracks[4],40):colors.Tracks[track];
            SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.Clear(palette.Paper);g.SmoothingMode=SmoothingMode.AntiAlias;
            var fill=Checked?Palette.Mix(palette.Paper,tone,14):palette.Panel;
            using(var outline=StudioButton.Outline(new RectangleF(1,1,Width-3,Height-3),LogicalToDeviceUnits(6)))
            using(var brush=new SolidBrush(fill))
            using(var border=new Pen(Checked?tone:palette.Line,Focused?2:1)){
                g.FillPath(brush,outline);g.DrawPath(border,outline);
            }
            string label=(Checked?"✓  ":"")+Text;
            TextRenderer.DrawText(g,label,Font,ClientRectangle,Checked?palette.Ink:palette.Muted,
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
        }
    }
}
