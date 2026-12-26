using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NAudio.Wave;

namespace RiffDesk {
    // The separation worker writes PCM16. Keep the original left/right samples,
    // including nonzero start offsets, all the way to the output device.
    sealed class StemStream : IReplaySource {
        public const int Rate=44100;
        const int Block=4096;
        readonly float[] mix=new float[Block*2];
        readonly List<Input> inputs=new List<Input>();
        readonly object gate=new object();
        readonly int total,initial;
        int cursor;
        bool closed;
        public WaveFormat WaveFormat {get; private set;}
        public double Seconds {get{return Frames/(double)Rate;}}
        public int Frames {get{return total-initial;}}

        sealed class Input : IDisposable {
            readonly WaveFileReader reader;
            readonly byte[] bytes=new byte[(Block+2)*4];
            readonly int origin,channels,stride,factor;
            readonly float gain;
            readonly PartEnvelope envelope;
            public Input(WaveFileReader file,double start,float level,PartEnvelope mask=null){
                envelope=mask;
                reader=file;
                var f=file.WaveFormat;
                if(f.Encoding!=WaveFormatEncoding.Pcm || f.BitsPerSample!=16 ||
                   (f.Channels!=1 && f.Channels!=2) || (f.SampleRate!=Rate && f.SampleRate!=Rate/2) ||
                   f.BlockAlign!=2*f.Channels){
                    reader.Dispose();
                    throw new InvalidDataException("分轨需要单声道或立体声 PCM16 WAV，支持 44.1 或 22.05 kHz。");
                }
                factor=Rate/f.SampleRate;channels=f.Channels;stride=f.BlockAlign;
                origin=(int)Math.Round(start*Rate);gain=level;
            }
            public void Add(float[] sum,int frame,int frames){
                if(envelope!=null && !envelope.Fill(frame,frames))return;
                int pos=origin+frame,skip=Math.Max(0,-pos);
                if(skip>=frames)return;
                pos+=skip;
                long offset=(long)(pos/factor)*stride;
                if(offset>=reader.Length)return;
                int count=frames-skip,phase=pos%factor;
                int needed=factor==1?count:(count+phase)/2+1;
                if(reader.Position!=offset)reader.Position=offset;
                int avail=reader.Read(bytes,0,needed*stride)/stride;
                for(int n=0;n<count;n++){
                    int sample=(n+phase)/factor;
                    if(sample>=avail)break;
                    int a=sample*stride,b=a+(channels-1)*2;
                    float l=(short)(bytes[a]|bytes[a+1]<<8),r=(short)(bytes[b]|bytes[b+1]<<8);
                    if(factor==2 && ((n+phase)&1)!=0 && sample+1<avail){
                        a+=stride;b+=stride;
                        l=(l+(short)(bytes[a]|bytes[a+1]<<8))*.5f;
                        r=(r+(short)(bytes[b]|bytes[b+1]<<8))*.5f;
                    }
                    int j=(n+skip)*2;
                    float level=envelope==null?gain:gain*envelope.Values[n+skip];
                    sum[j]+=l*level;sum[j+1]+=r*level;
                }
            }
            public void Dispose(){reader.Dispose();}
        }

        public static bool Needed(Score s){
            for(int t=0;t<s.Kinds.Length;t++)if(s.IsAudible(t) && s.FromRecording(t))return true;
            return false;
        }
        public StemStream(Score score,int firstBar,int barCount,int skipSteps=0,bool sourceBounds=false,System.Threading.CancellationToken token=default(System.Threading.CancellationToken)){
            WaveFormat=new WaveFormat(Rate,16,2);
            if(firstBar<0 || barCount<1 || firstBar+barCount>score.Bars)
                throw new ArgumentOutOfRangeException("firstBar");
            int bpm=score.RecordingTempo;
            double start=firstBar*240.0/bpm;
            double source=score.ReferenceOrigin+score.StemStartBar*240.0/bpm+start;
            if(skipSteps<0 || skipSteps>15)throw new ArgumentOutOfRangeException("skipSteps");
            int before=(int)Math.Round(start*Rate);
            total=(int)Math.Round((firstBar+barCount)*240.0/bpm*Rate)-before;
            cursor=initial=(int)Math.Round((firstBar*16+skipSteps)*15.0/bpm*Rate)-before;
            if(sourceBounds){
                if(firstBar!=0 || skipSteps!=0 || score.StemStartBar!=0 || score.SourceDuration<=0 ||
                    score.SourceDuration>(int.MaxValue-44)/(Rate*4))throw new InvalidDataException("原声时长无效或超过 WAV 文件上限。");
                source=0;start=-score.ReferenceOrigin;
                total=(int)Math.Round(score.SourceDuration*Rate);
            }
            try{
                for(int t=0;t<score.Kinds.Length;t++){
                    if(!score.IsAudible(t) || !score.FromRecording(t))continue;
                    string path=score.StemFiles[t];
                    if(!File.Exists(path))throw new FileNotFoundException("找不到「"+score.Names[t]+"」的分轨原声，请恢复 WAV 或静音本轨。\n"+path);
                    var kit=score.DrumKit;
                    if(kit!=null && kit.Track==t && kit.Active){
                        for(int i=0;i<4;i++){
                            if(!kit.Audible(i))continue;
                            if(!File.Exists(kit.Files[i]))throw new FileNotFoundException("找不到"+DrumLayers.Labels[i]+"录音。按 F2 重新拆分。");
                            float gain=(float)Math.Pow(10,(score.GainDb[t]+kit.GainDb[i])/20.0);
                            inputs.Add(new Input(new WaveFileReader(kit.Files[i]),source,gain));
                        }
                    }else if(score.StemMap!=null && score.StemMap[t]!=null){
                        float gain=(float)Math.Pow(10,score.GainDb[t]/20.0);
                        foreach(int id in score.StemMap[t].Concat(new[]{t}).Distinct()){
                            var mask=new PartEnvelope(score,t,id,firstBar+score.StemStartBar,Block,sourceBounds);
                            inputs.Add(new Input(new WaveFileReader(score.StemFiles[id]),source,gain,mask));
                        }
                    }else inputs.Add(new Input(new WaveFileReader(path),source,(float)Math.Pow(10,score.GainDb[t]/20.0)));
                }
                // Only explicitly selected instruments and newly written tracks
                // enter the instrument renderer. Never feed it transcribed stems.
                if(score.Notes.Any(n=>score.IsAudible(n.Track) && !score.FromRecording(n.Track))){
                    var draft=Score.Decode(score.Encode());draft.Bpm=bpm;
                    draft.Notes.RemoveAll(n=>draft.FromRecording(n.Track));
                    var notes=Audio.RenderInstruments(draft,token);
                    inputs.Add(new Input(new WaveFileReader(new MemoryStream(notes,false)),start,1f));
                }
            }catch{Dispose();throw;}
        }
        public int Read(byte[] buffer,int offset,int count){
            lock(gate){
                if(closed)return 0;
                int frames=Math.Min(total-cursor,count/4),written=0;
                while(written<frames){
                    int n=Math.Min(Block,frames-written);
                    Array.Clear(mix,0,n*2);
                    foreach(var input in inputs)input.Add(mix,cursor,n);
                    for(int i=0;i<n*2;i+=2){
                        float l=mix[i],r=mix[i+1];
                        float magnitude=Math.Max(Math.Abs(l),Math.Abs(r));
                        // Protect the stereo image on summed peaks, never
                        // normalize or compress a single unity-gain stem.
                        if(magnitude>32767 && (l>32767 || l< -32768 || r>32767 || r< -32768)){
                            float scale=32767/magnitude;l*=scale;r*=scale;
                        }
                        int left=(int)Math.Round(l),right=(int)Math.Round(r);
                        buffer[offset++]=(byte)left;buffer[offset++]=(byte)(left>>8);
                        buffer[offset++]=(byte)right;buffer[offset++]=(byte)(right>>8);
                    }
                    cursor+=n;written+=n;
                }
                return frames*4;
            }
        }
        public void Rewind(){lock(gate){cursor=initial;}}
        public void Dispose(){lock(gate){closed=true;foreach(var input in inputs)input.Dispose();inputs.Clear();}}
        public static byte[] Render(Score score){
            using(var source=new StemStream(score,0,score.Bars)){
                int bytes=source.Frames*4;
                var result=new byte[44+bytes];
                using(var writer=new BinaryWriter(new MemoryStream(result))){
                    writer.Write(0x46464952);writer.Write(bytes+36);writer.Write(0x45564157);
                    writer.Write(0x20746D66);writer.Write(16);writer.Write((short)1);writer.Write((short)2);
                    writer.Write(Rate);writer.Write(Rate*4);writer.Write((short)4);writer.Write((short)16);
                    writer.Write(0x61746164);writer.Write(bytes);
                }
                if(source.Read(result,44,bytes)!=bytes)throw new IOException("原声混音长度不完整。");
                return result;
            }
        }
    }
}
