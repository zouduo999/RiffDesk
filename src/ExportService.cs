using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace RiffDesk {
    enum ExportKind { Wave, Stems, Pdf, Xml, Midi }

    static class ExportService {
        public static string Extension(ExportKind kind){
            switch(kind){
                case ExportKind.Wave:return ".wav";
                case ExportKind.Pdf:return ".pdf";
                case ExportKind.Xml:return ".musicxml";
                case ExportKind.Midi:return ".mid";
                default:return "";
            }
        }
        public static string FileLabel(string name){
            var clean=new string((name??"").Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c).Take(88).ToArray()).Trim().TrimEnd('.');
            return String.IsNullOrWhiteSpace(clean)?"RiffDesk":clean;
        }
        public static int[] Tracks(Score s,ExportKind kind,int selected){
            bool music=kind!=ExportKind.Wave && kind!=ExportKind.Stems;
            var written=new HashSet<int>(s.Notes.Select(n=>n.Track));
            return Enumerable.Range(0,s.Kinds.Length).Where(t=>(selected<0 || selected==t)
                && (written.Contains(t) || !music && s.FromRecording(t))
                && (selected>=0 || kind!=ExportKind.Wave || s.IsAudible(t))).ToArray();
        }
        static void CheckDestination(Score score,string path,ExportKind kind){
            if(!String.Equals(Path.GetExtension(path),Extension(kind),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("文件扩展名应为 "+Extension(kind));
            if(kind!=ExportKind.Wave)return;
            var protectedFiles=new List<string>{score.ReferenceFile};
            if(score.OriginalInputs!=null)protectedFiles.AddRange(score.OriginalInputs);
            if(score.StemFiles!=null)protectedFiles.AddRange(score.StemFiles);
            if(score.AlternateStems!=null)protectedFiles.AddRange(score.AlternateStems);
            if(score.DrumKit!=null && score.DrumKit.Files!=null)protectedFiles.AddRange(score.DrumKit.Files);
            foreach(var original in protectedFiles){
                if(!String.IsNullOrWhiteSpace(original) && String.Equals(Path.GetFullPath(original),path,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("这个文件正被工程用作音源，请换一个导出文件名。");
            }
        }
        // A cancelled render or a disk error must never truncate an earlier export.
        static void Atomic(string path,CancellationToken token,Action<Stream> render){
            var temp=Path.Combine(Path.GetDirectoryName(path),".riffdesk-"+Guid.NewGuid().ToString("N")+".tmp");
            try{
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072)){
                    render(output);
                    output.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        static void WriteWave(Stream file,Score snapshot,int selected,bool original,Action<int> progress,CancellationToken token){
            if(selected>=0){
                for(int t=0;t<snapshot.Kinds.Length;t++){
                    snapshot.Solo[t]=false;snapshot.Mute[t]=t!=selected;
                }
                snapshot.GainDb[selected]=0;
            }
            if(!original && !StemStream.Needed(snapshot))snapshot.ReferenceBpm=0;
            using(var audio=new StemStream(snapshot,0,snapshot.Bars,0,original,token))
            using(var header=new BinaryWriter(file,Encoding.ASCII,true)){
                int bytes=checked(audio.Frames*4);
                header.Write(0x46464952);header.Write(bytes+36);header.Write(0x45564157);
                header.Write(0x20746D66);header.Write(16);header.Write((short)1);header.Write((short)2);
                header.Write(StemStream.Rate);header.Write(StemStream.Rate*4);
                header.Write((short)4);header.Write((short)16);header.Write(0x61746164);header.Write(bytes);
                byte[] block=new byte[262144];
                int written=0,percent=-1;
                bool audible=false;
                while(written<bytes){
                    token.ThrowIfCancellationRequested();
                    int n=audio.Read(block,0,block.Length);
                    if(n<=0)throw new EndOfStreamException("音频渲染提前结束。");
                    if(!audible)for(int i=0;i<n && !audible;i++)audible=block[i]!=0;
                    file.Write(block,0,n);written+=n;
                    int now=(int)(100L*written/bytes);
                    if(now!=percent){percent=now;progress(now);}
                }
                if(!audible)throw new InvalidDataException("导出范围内没有声音，请检查音源、静音、独奏和时间范围。");
            }
        }
        // The batch is first rendered into a unique sibling folder. Its contents
        // become visible together and no existing folder can be overwritten.
        static void Stems(string path,byte[] data,Score score,int[] tracks,bool original,Action<int> progress,CancellationToken token){
            if(Directory.Exists(path) || File.Exists(path))throw new IOException("同名文件夹已经存在，请换一个名称。");
            var temp=Path.Combine(Path.GetDirectoryName(path),".riffdesk-"+Guid.NewGuid().ToString("N"));
            var owned=new List<string>();
            Directory.CreateDirectory(temp);
            try{
                for(int i=0;i<tracks.Length;i++){
                    int id=tracks[i];
                    token.ThrowIfCancellationRequested();
                    string wav=Path.Combine(temp,(id+1).ToString("00")+" - "+FileLabel(score.Names[id])+".wav");
                    using(var file=new FileStream(wav,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        owned.Add(wav);
                        WriteWave(file,Score.Decode(data),id,original,p=>progress((i*100+p)/tracks.Length),token);
                    }
                }
                token.ThrowIfCancellationRequested();Directory.Move(temp,path);
            }finally{
                if(Directory.Exists(temp)){
                    foreach(string f in owned)if(File.Exists(f))File.Delete(f);
                    if(!Directory.EnumerateFileSystemEntries(temp).Any())Directory.Delete(temp);
                }
            }
        }
        public static void Export(byte[] data,ExportKind kind,string title,string destination,int selected,bool original,Action<int> progress,CancellationToken token){
            token.ThrowIfCancellationRequested();
            var score=Score.Decode(data);
            string path=Path.GetFullPath(destination);
            if(progress==null)progress=p=>{};
            var tracks=Tracks(score,kind,selected);
            if(tracks.Length==0)throw new InvalidDataException(kind<=ExportKind.Stems?
                "没有可导出的音轨，请检查静音、独奏和音量。":"还没有音符。请先使用「从分轨生成谱面」或写入音符。");
            if(kind==ExportKind.Stems)Stems(path,data,score,tracks,original,progress,token);
            else{
                CheckDestination(score,path,kind);
                Atomic(path,token,file=>{
                    if(kind==ExportKind.Wave)WriteWave(file,score,selected,original,progress,token);
                    else if(kind==ExportKind.Pdf)PracticePdf.Write(file,score,title,tracks,progress,token);
                    else {
                        var buffer=kind==ExportKind.Xml?BandXml.Write(score,title,tracks):
                            BandMidi.Encode(score,tracks,true,original,true,true);
                        file.Write(buffer,0,buffer.Length);
                    }
                });
            }
            progress(100);
        }
    }
}
