using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
using System.Xml.Linq;
using System.Collections.Generic;

namespace RiffDesk {
    static class Checks {
        static string dir;
        static int passed;
        static string FileIn(string name){return Path.Combine(dir,name);}
        static void Require(bool value,string label){
            if(!value)throw new Exception("Check failed: "+label);
            Console.WriteLine("PASS "+label);passed++;
        }
        static void Export(Score s,ExportKind type,string name,int t=-1,bool original=false){
            ExportService.Export(s.Encode(),type,"RiffDesk   /   编曲练习",FileIn(name),t,original,null,CancellationToken.None);
        }
        static void MatchingAudio(IReplaySource source,byte[] reference,int offset,string name){
            using(source){
                var block=new byte[16384];
                int got=source.Read(block,0,block.Length);
                Require(got>0 && reference.Skip(offset).Take(got).SequenceEqual(block.Take(got)),name+" seek");
                source.Rewind();var again=new byte[got];
                Require(source.Read(again,0,got)==got && again.SequenceEqual(block.Take(got)),name+" repeat");
            }
        }
        static Score Demo(){
            var s=Score.Demo();s.Bars=4;s.Bpm=137;
            s.Put(0,0,14,12,5,90);s.Put(0,1,15,14,6,83);
            s.Put(3,0,17,25,5,80);s.Put(4,0,31,30,7,96);
            s.Put(0,3,35,10,2,82);s.Put(0,5,44,0,4,88);
            s.Put(2,4,18,0,1,94);s.At(2,4,18).Second=67;
            foreach(int i in new[]{20,21,23}){
                s.Put(2,3,i,0,1,80);s.At(2,3,i).Pulse=DrumRhythm.Position(i);
            }
            return s;
        }
        static void InstrumentChecks(){
            var s=Demo();
            s.Tone[0]=4;s.Tone[1]=3;s.Tone[2]=2;
            var data=Audio.Render(s);
            Require(data.Skip(44).Any(b=>b!=0),"instruments without sample library");
            int seek=35;
            MatchingAudio(Studio.PreviewSection(data,seek,s.Bpm),data,44+2*(int)Math.Round(seek*15.0/s.Bpm*Audio.Rate),"score");
            Export(s,ExportKind.Wave,"mix.wav");
            var wav=File.ReadAllBytes(FileIn("mix.wav"));
            Require(Encoding.ASCII.GetString(wav,0,4)=="RIFF" && BitConverter.ToInt32(wav,40)==wav.Length-44 &&
                BitConverter.ToInt32(wav,24)==44100 && BitConverter.ToInt16(wav,22)==2,"stereo WAV header");
            Require(wav.Skip(44).Any(b=>b!=0) && wav.Length==44+4*(int)Math.Round(4*240.0/137*44100),"WAV timeline");
            s.At(4,0,31).Lyric="梦";
            Export(s,ExportKind.Xml,"score.musicxml");Export(s,ExportKind.Xml,"voice.musicxml",4);
            var xml=XDocument.Load(FileIn("score.musicxml"));
            Require(xml.Descendants("part").Count()==5 && xml.Descendants("measure").Count()==20,"XML all parts");
            Require(xml.Descendants("lyric").Single().Value=="梦" && xml.Descendants("fret").Any(x=>x.Value=="14"),"lyrics and frets");
            Require(xml.Descendants("tuplet").Count()==2 && xml.Descendants("type").Count(n=>n.Value=="32nd")==2,"drum triplet and doubles");
            var voice=XDocument.Load(FileIn("voice.musicxml"));
            Require(voice.Descendants("part").Count()==1 && !voice.Descendants("technical").Any() && voice.Descendants("tie").Count()>=2,"single vocal track and ties");
            Export(s,ExportKind.Pdf,"sheets.pdf");
            Require(File.ReadAllBytes(FileIn("sheets.pdf")).Length>10000,"PDF vector score");
            Export(s,ExportKind.Midi,"score.mid");
            Require(Encoding.ASCII.GetString(File.ReadAllBytes(FileIn("score.mid")),0,4)=="MThd","standard MIDI");
            File.WriteAllBytes(FileIn("example.riff"),s.Encode());
        }
        static void RecordingChecks(){
            var s=new Score{Bars=4,Bpm=137,ReferenceBpm=137,ReferenceOrigin=.12345,SourceDuration=6.4015,
                StemFiles=new string[5],UseStem=new bool[5]};
            s.StemFiles[0]=FileIn("mix.wav");s.UseStem[0]=true;
            var bytes=File.ReadAllBytes(s.StemFiles[0]);
            int step=31;
            int from=(int)Math.Round((s.ReferenceOrigin+step*15.0/s.RecordingTempo)*StemStream.Rate);
            MatchingAudio(new StemStream(s,1,3,15),bytes,44+from*4,"recording");
            Export(s,ExportKind.Wave,"bounded.wav",0,true);
            var full=File.ReadAllBytes(FileIn("bounded.wav"));
            Require(full.Length==44+4*(int)Math.Round(s.SourceDuration*44100) &&
                full.Skip(44).SequenceEqual(bytes.Skip(44).Take(full.Length-44)),"sample-identical pre-roll and tail");
            s.Put(1,3,16,5,6,88);s.Mute[0]=true;s.GainDb[1]=-60;
            Require(ExportService.Tracks(s,ExportKind.Wave,-1).Length==0,"mixer mute");
            Export(s,ExportKind.Stems,"parts",-1,true);
            var paths=Directory.GetFiles(FileIn("parts"),"*.wav");
            Require(paths.Length==2 && paths.All(p=>new FileInfo(p).Length==full.Length),"equal-length batch, independent of mixer");
            bool refused=false;
            try{Export(s,ExportKind.Wave,"mix.wav",0,true);}catch(IOException){refused=true;}
            Require(refused && File.ReadAllBytes(FileIn("mix.wav")).SequenceEqual(bytes),"source protection");
            string safe=FileIn("prior.wav");File.WriteAllText(safe,"keep");
            bool cancelled=false;
            using(var token=new CancellationTokenSource()){
                try{ExportService.Export(s.Encode(),ExportKind.Wave,"x",safe,0,true,p=>token.Cancel(),token.Token);}
                catch(OperationCanceledException){cancelled=true;}
            }
            Require(cancelled && File.ReadAllText(safe)=="keep" && !Directory.EnumerateFiles(dir,"*.tmp").Any(),"cancel preserves prior export");
            s.StemFiles[0]=FileIn("absent.wav");
            refused=false;
            try{Export(s,ExportKind.Wave,"prior.wav",0,true);}catch(FileNotFoundException){refused=true;}
            Require(refused && File.ReadAllText(safe)=="keep","missing source rollback");
        }
        static void ImportChecks(){
            var path=FileIn("48k - 鼓组.wav");
            using(var writer=new NAudio.Wave.WaveFileWriter(path,new NAudio.Wave.WaveFormat(48000,16,1))){
                for(int n=0;n<48000;n++)writer.WriteSample((float)(Math.Sin(n*2*Math.PI*220/48000)*.5));
            }
            var source=FileIn("mix.wav");
            var batch=WaveImport.Read(new[]{path,source},new[]{2,0},137,dir,CancellationToken.None,i=>{});
            Require(batch.Kinds.Length==2 && batch.FromRecording(0) && batch.FromRecording(1) && batch.Bars==4,"new recording project");
            var converted=File.ReadAllBytes(batch.StemFiles[0]);
            using(var wav=new NAudio.Wave.WaveFileReader(batch.StemFiles[0])){
                Require(Math.Abs(wav.Length-44100*4)<=8 && wav.WaveFormat.Channels==2 && wav.WaveFormat.SampleRate==44100 && converted.Skip(64).Any(v=>v!=0),"48 kHz mono to stereo");
            }
            Export(batch,ExportKind.Wave,"roundtrip.wav",1,true);
            Require(File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(FileIn("roundtrip.wav"))),"PCM16 import and export identical");
            Export(batch,ExportKind.Wave,"short.wav",0,true);
            var pad=File.ReadAllBytes(FileIn("short.wav"));
            Require(pad.Length==new FileInfo(source).Length && pad.Skip(44+44100*4+20).All(v=>v==0),"short track padded to longest duration");
            Require(batch.StemPeaks[0].Max()==100 && batch.StemPeaks[1].Max()==100,"waveform peaks");
            bool caught=false;
            try{Export(batch,ExportKind.Wave,Path.GetFileName(path),0,true);}catch(IOException){caught=true;}
            Require(caught,"protect imported original");
            var silent=new Score();silent.Put(0,0,0,0,1,90);
            silent.Mute[0]=true;caught=false;
            try{Export(silent,ExportKind.Wave,"empty.wav");}catch(InvalidDataException){caught=true;}
            Require(caught && !File.Exists(FileIn("empty.wav")),"no empty mix export");
        }
        static void Existing(string path){
            var s=Score.Decode(File.ReadAllBytes(path));s.PreferRecordings(true);
            Console.WriteLine("Project {0} bars, {1} tracks, {2} notes, {3:0.###}s",s.Bars,s.Kinds.Length,s.Notes.Count,s.SourceDuration);
            var formats=new[]{ExportKind.Wave,ExportKind.Midi,ExportKind.Pdf,ExportKind.Xml};
            foreach(var type in formats){
                var name="full"+ExportService.Extension(type);
                Export(s,type,name,-1,type==ExportKind.Wave || type==ExportKind.Midi);
                Require(new FileInfo(FileIn(name)).Length>100,"long session "+type);
            }
            int at=s.Bars/2;
            using(var clip=new StemStream(s,at,s.Bars-at,7)){
                var block=new byte[32768];
                Require(clip.Read(block,0,block.Length)>0 && block.Any(b=>b!=0),"long session mid-song playback");
            }
        }
        [STAThread] static int Main(string[] args){
            Console.OutputEncoding=Encoding.UTF8;
            dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"checks-"+Guid.NewGuid().ToString("N").Substring(0,8));
            Directory.CreateDirectory(dir);Console.WriteLine("Test output: "+dir);
            try{
                if(args.Length==0){InstrumentChecks();RecordingChecks();ImportChecks();}
                else Existing(args[0]);
                Console.WriteLine("OK "+passed+" checks");return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
