using System;
using System.Text;
using System.Linq;
using System.Threading;
using System.IO;
using System.Xml.Linq;

namespace RiffDesk {
    // Optional integration test. Run after installing the CPU audio components.
    static class Workflow {
        sealed class Log : IProgress<string> { public void Report(string line){Console.WriteLine(line);} }
        [STAThread] static int Main(string[] args){
            Console.OutputEncoding=Encoding.UTF8;
            try{
                var root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"verify-"+Guid.NewGuid().ToString("N").Substring(0,8));
                Directory.CreateDirectory(root);
                string path;
                if(args.Length==0){
                    path=Path.Combine(root,"demo.wav");
                    var demo=Score.Demo();demo.Bars=4;
                    var notes=demo.Notes.ToArray();
                    for(int bar=1;bar<4;bar++)foreach(var h in notes){
                        var copy=h.Clone();copy.Step+=16*bar;
                        if(copy.Track<2)copy.Fret+=bar;
                        demo.Notes.Add(copy);
                    }
                    ExportService.Export(demo.Encode(),ExportKind.Wave,"demo",path,-1,false,null,CancellationToken.None);
                    string guitar=Path.Combine(root,"guitar.wav");
                    ExportService.Export(demo.Encode(),ExportKind.Wave,"guitar",guitar,0,false,null,CancellationToken.None);
                    var single=new TranscriptionJob{File=guitar,Tracks=new[]{0},Isolated=true,StemOnly=false,
                        GuitarMode="single",Bpm=120,SmartGrid=false};
                    var tab=single.Run(new Log(),CancellationToken.None);
                    if(tab.Notes.Count==0 || tab.Kinds.Length!=1 || tab.Kinds[0]!=0)throw new Exception("Missing guitar transcription.");
                    ExportService.Export(tab.Encode(),ExportKind.Xml,"guitar",Path.Combine(root,"guitar.musicxml"),0,false,null,CancellationToken.None);
                    if(!XDocument.Load(Path.Combine(root,"guitar.musicxml")).Descendants("fret").Any())
                        throw new Exception("Missing guitar TAB.");
                }else path=Path.GetFullPath(args[0]);
                var job=new TranscriptionJob{File=path,Tracks=new[]{0,1,2,3,4,5},Bpm=args.Length==0?120:0,Tuning=-1,StemOnly=false,
                    Precision=true,MultiModel=true,VocalFocus=true,SmartVocal=false,SingerMode="combined"};
                var s=job.Run(new Log(),CancellationToken.None);
                Console.WriteLine("{0} bars, {1} tracks and {2} notes",s.Bars,s.Kinds.Length,s.Notes.Count);
                // Near-silent model outputs are intentionally omitted. A synthesized demo is
                // not guaranteed to be recognised as a six-instrument recording.
                if(s.StemFiles.Count(File.Exists)<2 || s.StemFiles.Any(f=>!File.Exists(f)) ||
                    !s.Notes.Any(n=>s.Kinds[n.Track]==2))throw new Exception("Expected distinct stems and drum hits.");
                if(args.Length>0 && !s.Notes.Any(n=>s.Kinds[n.Track]==0))throw new Exception("Expected guitar notes in the band fixture.");
                var data=s.Encode();
                File.WriteAllBytes(Path.Combine(root,"check.riff"),data);
                foreach(var kind in new[]{ExportKind.Pdf,ExportKind.Xml,ExportKind.Midi,ExportKind.Wave}){
                    var name=Path.Combine(root,"check"+ExportService.Extension(kind));
                    ExportService.Export(data,kind,"RiffDesk",name,-1,kind==ExportKind.Wave,null,CancellationToken.None);
                    if(new FileInfo(name).Length<45)throw new Exception("No output for "+kind);
                }
                var xml=XDocument.Load(Path.Combine(root,"check.musicxml"));
                if((args.Length>0 && !xml.Descendants("fret").Any()) || !xml.Descendants("unpitched").Any())throw new Exception("Incomplete score");
                Console.WriteLine("Verified split, TAB, drum notation, MIDI, PDF and mix. Output in "+root);return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
