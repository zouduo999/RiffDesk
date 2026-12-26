using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Wave;

namespace RiffDesk {
    // Read a region directly for native PCM files. The offline decoder supplies
    // the same file abstraction for MP3, FLAC, OGG, AIFF and floating-point WAV.
    sealed class OriginalSection : IReplaySource {
        readonly WaveFileReader reader;
        readonly string scratch;
        readonly long first, silence, total;
        long cursor;
        public WaveFormat WaveFormat {get{return reader.WaveFormat;}}
        public double Seconds {get{return total/(double)WaveFormat.AverageBytesPerSecond;}}
        public OriginalSection(WaveFileReader file,double start,double seconds,string ownedFolder){
            reader=file;scratch=ownedFolder;
            int rate=WaveFormat.SampleRate,align=WaveFormat.BlockAlign;
            long offset=(long)Math.Round(start*rate)*align;
            first=Math.Max(0,offset);silence=Math.Max(0,-offset);
            total=Math.Min((long)Math.Round(seconds*rate)*align,reader.Length-first+silence);
            if(first>=reader.Length || total<=0)throw new InvalidDataException("当前小节超出了原曲长度。");
            Rewind();
        }
        public void Rewind(){reader.Position=first;cursor=0;}
        public int Read(byte[] data,int offset,int count){
            int n=(int)Math.Min(count,total-cursor);
            int pad=(int)Math.Min(n,Math.Max(0,silence-cursor));
            if(pad>0)Array.Clear(data,offset,pad);
            int got=pad+(n==pad?0:reader.Read(data,offset+pad,n-pad));
            cursor+=got;
            return got;
        }
        public void Dispose(){
            reader.Dispose();
            if(scratch!=null)Directory.Delete(scratch,true);
        }
    }

    // Query the device cursor instead of advancing the score by queued bytes.
    sealed class PlaybackFeed : IWaveProvider, IDisposable {
        readonly IReplaySource source;
        readonly bool repeat;
        readonly object gate=new object();
        WaveOutEvent device;
        bool closed;
        public WaveFormat WaveFormat { get{return source.WaveFormat;} }
        public float Level {get;private set;}
        public PlaybackFeed(IReplaySource audio,bool loop){source=audio;repeat=loop;}
        public int Read(byte[] data,int offset,int count){
            lock(gate){
                if(closed)return 0;
                int got=0;
                bool rewound=false;
                while(got<count){
                    int n=source.Read(data,offset+got,count-got);
                    got+=n;
                    if(!repeat || got==count)break;
                    if(n==0 && rewound)break;
                    rewound=true;
                    source.Rewind();
                    if(count-got<WaveFormat.BlockAlign)break;
                }
                int peak=0;
                for(int p=offset;p+1<offset+got;p+=2)peak=Math.Max(peak,Math.Abs((int)(short)(data[p]|data[p+1]<<8)));
                Level=peak/32768f;
                return got;
            }
        }
        public void Start(Action<Exception> finished){
            device=new WaveOutEvent{DesiredLatency=90,NumberOfBuffers=3};
            device.PlaybackStopped+=(s,e)=>{if(!closed)finished(e.Exception);};
            device.Init(this);
            device.Play();
        }
        public double Elapsed {
            get{
                double t=device.GetPosition()/(double)WaveFormat.AverageBytesPerSecond;
                if(!repeat)return t;
                return t%source.Seconds;
            }
        }
        public void Dispose(){
            lock(gate){if(closed)return;closed=true;}
            try{if(device!=null)device.Dispose();}
            finally{((IDisposable)source).Dispose();}
        }
    }

    sealed partial class Studio {
        PlaybackFeed feed;
        bool preparing;
        int playTempo;
        string playbackLabel;
        double playScale=1;
        int loopBars;
        bool rewindAtEnd;
        async void StartFeed(int first,int tempo,string message,Func<IReplaySource> create,double speed=1,int selection=0,int offset=0,bool restart=false){
            int request=generation;
            bool repeat=selection>0 || loop.Checked;
            preparing=true;Status("准备播放…");
            try{
                var pending=await Task.Run(()=>new PlaybackFeed(create(),repeat));
                if(request!=generation || IsDisposed){pending.Dispose();return;}
                preparing=false;feed=pending;playScale=speed;loopBars=selection;playbackLabel=message;playTempo=tempo;firstPlayStep=first*16+offset;rewindAtEnd=restart;
                feed.Start(error=>{
                    if(IsDisposed || generation!=request)return;
                    if(error==null && restart)Rewind();else Stop();
                    if(error!=null)Error(error);
                });
                watch.Restart();timer.Start();Tick();Status(message);
            }catch(Exception ex){
                if(request==generation && !IsDisposed){Stop();Error(ex);}
            }
        }
        static OriginalSection OpenOriginal(ReferenceRequest request){
            WaveFileReader file=null;
            string folder=null;
            try{
                if(string.Equals(Path.GetExtension(request.File),".wav",StringComparison.OrdinalIgnoreCase)){
                    try{file=new WaveFileReader(request.File);}
                    catch(FormatException){file=null;}
                    catch(InvalidDataException){file=null;}
                    if(file!=null){
                        var f=file.WaveFormat;
                        if(f.Encoding==WaveFormatEncoding.Pcm && f.BitsPerSample==16 && f.Channels<=2)
                            return new OriginalSection(file,request.Start,request.Seconds,null);
                        file.Dispose();file=null;
                    }
                }
                folder=DecodeOriginal(request);
                file=new WaveFileReader(Path.Combine(folder,"clip.wav"));
                return new OriginalSection(file,0,request.Seconds,folder);
            }catch{
                if(file!=null)file.Dispose();
                if(folder!=null)Directory.Delete(folder,true);
                throw;
            }
        }
        void FollowOriginal(){
            FollowAt(SelectedStep);
        }
        void FollowAt(int step){
            if(!EnsureOriginal())return;
            Stop();PositionCursor(step);followingOriginal=true;
            int tempo=song.RecordingTempo;
            double seconds=15.0/tempo;
            var request=new ReferenceRequest{File=song.ReferenceFile,Start=song.ReferenceOrigin+step*seconds,
                Seconds=(song.Bars*16-step)*seconds};
            StartFeed(step/16,tempo,"原曲跟谱 · 空格暂停",()=>OpenOriginal(request),1,0,step%16,true);
        }
        void AllRecordings(){
            if(song.StemFiles==null){Status("先导入音频分轨");return;}
            var ids=Enumerable.Range(0,song.Kinds.Length).Where(song.HasStem).ToArray();
            if(ids.Any(t=>!File.Exists(song.StemFiles[t]))){Status("有分轨 WAV 缺失 · 请在试听菜单查看分轨结果");return;}
            if(ids.Any(t=>!song.FromRecording(t))){Mark();song.PreferRecordings(false);Sync();}
            Status("已选分轨原声 · 保留谱面、音量和静音设置");
        }
    }
}
