using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using NAudio.Wave;

namespace RiffDesk {
    // A single beat of the linked recording, centred around the edited hit.
    sealed class BeatSlice : IReplaySource {
        public WaveFormat WaveFormat {get;private set;}
        public readonly byte[] Pcm;
        public readonly int Index,Steps,Highlight;
        public double Seconds {get{return Pcm.Length/(double)WaveFormat.AverageBytesPerSecond;}}
        int cursor;
        public BeatSlice(Score song,int t,int step,int mode):this(song,t,step,mode,1){}
        public BeatSlice(Score song,int t,int step,int mode,int length){
            Highlight=Math.Max(1,Math.Min(length,song.Bars*16-step));
            Steps=Math.Min(song.Bars*16,Math.Max(4,Highlight+2));
            int start=Math.Max(0,Math.Min(song.Bars*16-Steps,step-1));
            Index=step-start;
            var clip=mode==0 || mode>=3?song.BeatPreview(t,mode):Studio.PracticeMix(song,mode,t);
            int bar=start/16;
            using(var source=new StemStream(clip,bar,Math.Min((start%16+Steps+15)/16,clip.Bars-bar))){
                WaveFormat=source.WaveFormat;
                double grid=StemStream.Rate*15.0/clip.RecordingTempo;
                int skip=(int)Math.Round(grid*(start%16))*4;
                int bytes=(int)Math.Round(grid*Steps)*4;
                var block=new byte[skip+bytes];
                int got=source.Read(block,0,block.Length);
                if(got<block.Length-4)throw new IOException("分轨选段不完整。");
                Pcm=new byte[bytes];
                Buffer.BlockCopy(block,skip,Pcm,0,bytes);
            }
        }
        public void Dispose(){}
        public void Rewind(){cursor=0;}
        public int Read(byte[] buffer,int offset,int count){
            int n=Math.Min(Pcm.Length-cursor,count);
            Buffer.BlockCopy(Pcm,cursor,buffer,offset,n);cursor+=n;return n;
        }
    }
    sealed class BeatScope : Control {
        readonly Palette colors;
        readonly Timer tick=new Timer{Interval=32};
        PlaybackFeed playback;
        BeatSlice audio;
        float[] peaks;
        float cursor=-1;
        public bool DoubleStrike;
        public int Pulse,SecondPulse;
        public bool Playing {get{return playback!=null;}}
        public bool Ready {get{return audio!=null;}}
        public Action<string> Failed;
        public Action<bool,int> Picked;
        protected override void OnMouseDown(MouseEventArgs e){
            base.OnMouseDown(e);
            if(Picked==null || audio==null || e.Button!=MouseButtons.Left || Width==0)return;
            double pos=(double)e.X*audio.Steps/Width-audio.Index;
            bool second=DoubleStrike && pos>=.25;
            double delta=pos-(second?.5:0);
            if(Math.Abs(delta)<=(DoubleStrike?.25:.5))Picked(second,(int)Math.Round(delta*120));
        }
        public BeatScope(Palette palette){
            colors=palette;DoubleBuffered=true;ResizeRedraw=true;
            tick.Tick+=(sender,args)=>{
                if(playback==null)return;
                try{cursor=(float)(playback.Elapsed*.5/audio.Seconds);Invalidate();}
                catch(Exception ex){Stop();Failed(ex.Message);}
            };
        }
        public void LoadBeat(Score song,int track,int step,int mode,int length=1){
            Stop();audio=null;peaks=null;Invalidate();
            audio=new BeatSlice(song,track,step,mode,length);
            var pcm=audio.Pcm;
            int frames=pcm.Length/4,peak=0;
            peaks=new float[frames];
            for(int f=0;f<frames;f++){
                int n=Math.Max(Math.Abs((int)BitConverter.ToInt16(pcm,f*4)),Math.Abs((int)BitConverter.ToInt16(pcm,f*4+2)));
                peaks[f]=n;peak=Math.Max(peak,n);
            }
            for(int f=0;f<frames;f++)peaks[f]/=Math.Max(40,peak);
            Invalidate();
        }
        public void Play(){
            if(!Ready)return;
            Stop();audio.Rewind();
            var feed=new PlaybackFeed(new PracticeAudio(audio,audio.Seconds,.5),true);
            playback=feed;
            try{
                feed.Start(error=>{
                    if(IsDisposed || playback!=feed)return;
                    Stop();Failed(error==null?"已停止":error.Message);
                });
                tick.Start();
            }catch{Stop();throw;}
        }
        public void Stop(){
            tick.Stop();cursor=-1;
            if(playback!=null){var p=playback;playback=null;p.Dispose();}
            Invalidate();
        }
        protected override void Dispose(bool disposing){
            if(disposing){Stop();tick.Dispose();}
            base.Dispose(disposing);
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.Clear(colors.Alternate);
            if(audio==null || peaks==null || Width<10)return;
            int y=Height/2;
            int x0=Width*audio.Index/audio.Steps,x1=Width*(audio.Index+audio.Highlight)/audio.Steps;
            using(var wash=new SolidBrush(Palette.Mix(colors.Paper,colors.Accent,12)))
            using(var wave=new Pen(Palette.Mix(colors.Muted,colors.Ink,24)))
            using(var bright=new Pen(colors.Accent))
            using(var rule=new Pen(colors.Line)){
                g.FillRectangle(wash,x0,0,x1-x0,Height);
                for(int x=0;x<Width;x++){
                    float high=0;
                    for(int i=x*peaks.Length/Width;i<(x+1)*peaks.Length/Width;i++)high=Math.Max(high,peaks[i]);
                    int h=Math.Max(1,(int)(high*(y-LogicalToDeviceUnits(9))));
                    g.DrawLine(x>=x0 && x<x1?bright:wave,x,y-h,x,y+h);
                }
                for(int i=0;i<=audio.Steps*2;i++){
                    int x=Width*i/(audio.Steps*2);
                    if(i%2==0)g.DrawLine(rule,x,0,x,Height);
                    else g.DrawLine(rule,x,0,x,Height/10);
                }
                using(var flag=new SolidBrush(colors.Accent)){
                    int unit=Width/audio.Steps;
                    int first=Math.Max(0,x0+(int)Math.Round(Pulse*unit/120.0));
                    int second=x0+(int)Math.Round((60+SecondPulse)*unit/120.0);
                    foreach(int mark in DoubleStrike?new[]{first,second}:new[]{first}){
                        g.DrawLine(bright,mark,0,mark,Height);
                        g.FillPolygon(flag,new[]{new Point(mark,0),new Point(mark+LogicalToDeviceUnits(9),0),new Point(mark,LogicalToDeviceUnits(9))});
                    }
                }
                if(cursor>=0)using(var head=new Pen(colors.Ink,LogicalToDeviceUnits(2)))g.DrawLine(head,cursor*Width,0,cursor*Width,Height);
            }
        }
    }
}
