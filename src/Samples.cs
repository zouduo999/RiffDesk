using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;

namespace RiffDesk {
    static class Samples {
        // Optional sample packs stay outside the portable build. Enumerate once.
        sealed class Sample {
            public string Path;
            public int Kind,Note,Variant;
        }
        static readonly Sample[] bank=LoadBank();
        static Sample[] LoadBank(){
            var files=new List<Sample>();
            var folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"音色库");
            if(!Directory.Exists(folder))return files.ToArray();
            foreach(var file in Directory.GetFiles(folder,"*.wav")){
                var parts=Path.GetFileNameWithoutExtension(file).Split('_');
                int key,v;
                if(parts.Length!=3 || !Int32.TryParse(parts[1],out key) || key<0 || key>127 ||
                   !Int32.TryParse(parts[2],out v) || (v!=0 && v!=1))continue;
                int k=Array.IndexOf(new[]{"g","b","d"},parts[0]);if(k<0)continue;
                files.Add(new Sample{Kind=k,Path=file,Note=key,Variant=v});
            }
            return files.ToArray();
        }
        public static bool Installed(int kind){return bank.Any(a=>a.Kind==kind);}
        public static int DefaultTone(int kind){
            return Installed(kind)?new[]{4,3,2,0,0}[kind]:new[]{1,1,0,0,0}[kind];
        }
        public static bool LibraryTone(int kind,int tone){
            return kind==0 && (tone==3 || tone==4) || kind==1 && tone==3 || kind==2 && tone==2;
        }
        public static int EffectiveTone(Score s,Hit n){
            int kind=s.Kinds[n.Track],tone=s.Tone[n.Track];
            if(IsCustom(kind,tone) && s.Samples[s.Slot(n.Track,n.Row)]!=null)return tone;
            if(!LibraryTone(kind,tone) && !IsCustom(kind,tone))return tone;
            if(kind<3 && bank.Any(a=>a.Kind==kind && (kind!=2 || a.Note==n.Row)))return tone;
            return kind==0 && tone==4 || kind==1?1:0;
        }
        public static float[] Read(byte[] wav,int seconds) {
            using(var m=new MemoryStream(wav))
            using(var r=new BinaryReader(m)) {
                if(Tag(r)!="RIFF") throw new InvalidDataException("请选择 PCM WAV 音频。");
                r.ReadInt32(); if(Tag(r)!="WAVE") throw new InvalidDataException("WAV 文件无效。");
                int fmt=0, channels=0, rate=0,bits=0,align=0,offset=0,size=0;
                while(m.Position+8<=m.Length) {
                    string tag=Tag(r); int len=r.ReadInt32(); long start=m.Position;
                    if(len<0 || start+len>m.Length) throw new InvalidDataException("WAV 数据不完整。");
                    if(tag=="fmt " && len>=16) {fmt=r.ReadUInt16(); channels=r.ReadUInt16(); rate=r.ReadInt32(); r.ReadInt32();align=r.ReadUInt16();bits=r.ReadUInt16();}
                    if(tag=="data") {offset=(int)start;size=len;}
                    m.Position=start+len+(len%2);
                }
                if((fmt!=1 && fmt!=3) || channels<1 || channels>8 || rate<8000 || rate>384000 || align!=channels*(bits/8) ||
                    !(bits==16 || bits==24 || bits==32 || bits==8) || (fmt==3 && bits!=32) || size<align || offset==0)
                    throw new InvalidDataException("支持 8/16/24/32 位 PCM 或 32 位浮点 WAV。");
                int frames=Math.Min(rate*seconds,size/align);
                var input=new float[frames]; m.Position=offset;
                for(int i=0;i<frames;i++) {
                    double sum=0;
                    for(int c=0;c<channels;c++) {
                        if(fmt==3) sum+=r.ReadSingle();
                        else if(bits==8) sum+=(r.ReadByte()-128)/128.0;
                        else if(bits==16) sum+=r.ReadInt16()/32768.0;
                        else if(bits==24) sum+=(r.ReadByte()+(r.ReadByte()<<8)+(r.ReadSByte()<<16))/8388608.0;
                        else sum+=r.ReadInt32()/2147483648.0;
                    }
                    input[i]=(float)(double.IsNaN(sum)?0:Math.Max(-1,Math.Min(1,sum/channels)));
                }
                var output=new float[Math.Max(1,(int)((long)frames*Audio.Rate/rate))];
                for(int i=0;i<output.Length;i++) output[i]=Interp(input,(double)i*rate/Audio.Rate);
                return output;
            }
        }
        static string Tag(BinaryReader r){return Encoding.ASCII.GetString(r.ReadBytes(4));}
        public static float Interp(float[] source,double pos) {
            int i=Math.Min((int)pos,source.Length-1); return (float)(source[i]+(source[Math.Min(source.Length-1,i+1)]-source[i])*(pos-i));
        }
        public static string Pack(float[] buffer) {
            var bytes=new byte[buffer.Length*2]; for(int i=0;i<buffer.Length;i++){
                short v=(short)(32767*buffer[i]);bytes[i*2]=(byte)v;bytes[i*2+1]=(byte)(v>>8);}
            return Convert.ToBase64String(bytes);
        }
        public static int Slot(int track,int row){return track==2?3+row:track==3?2:track;}
        public static bool IsCustom(int track,int tone){return track<4 && tone==Score.PluginIndex(track)-1;}
        public static float[] FromFile(string path,int seconds){
            if(new FileInfo(path).Length>160*1024*1024)throw new InvalidDataException("请先截取一段较短的 WAV（小于 160 MB）。");
            return Read(File.ReadAllBytes(path),seconds);
        }
        public static void Mix(float[] mix,int start,int count,Hit n,Score s,Dictionary<string,float[]> cache) {
            int kind=s.Kinds[n.Track];int midi=kind==2?n.Row:s.Tuning(kind)[n.Row]+n.Fret;
            int tone=s.Tone[n.Track],root=midi; string key; float[] samples;
            if(IsCustom(kind,tone) && s.Samples[s.Slot(n.Track,n.Row)]!=null){
                int slot=s.Slot(n.Track,n.Row); key="user"+slot; root=s.Roots[slot];
                if(!cache.TryGetValue(key,out samples)) {
                    byte[] raw=Convert.FromBase64String(s.Samples[slot]);samples=new float[raw.Length/2];
                    for(int i=0;i<samples.Length;i++) samples[i]=BitConverter.ToInt16(raw,i*2)/32768f;
                    cache[key]=samples;
                }
            } else {
                int variant=n.Velocity<64?0:n.Velocity>88?1:((n.Step+n.Row)%2);
                var nearest=bank.Where(a=>a.Kind==kind && (kind!=2 || a.Note==midi))
                    .OrderBy(a=>Math.Abs(a.Note-midi)).ThenBy(a=>a.Variant!=variant).FirstOrDefault();
                if(nearest==null)throw new FileNotFoundException("找不到随程序提供的实录音色库。");
                root=nearest.Note;key=nearest.Path;
                if(!cache.TryGetValue(key,out samples))cache[key]=samples=FromFile(key,6);
            }
            double ratio=kind==2?1:Math.Pow(2,(midi-root)/12.0);
            count=Math.Min(count,(int)Math.Ceiling(samples.Length/ratio));
            for(int i=0;i<count;i++){
                double v=Interp(samples,i*ratio);
                if(kind==0 && tone==4)v=.7*Math.Tanh(7*v);
                mix[start+i]+=(float)(v*n.Velocity*.012*Math.Min(1,(count-i)/90.0));
            }
        }
    }
}
