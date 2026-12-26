using System;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Studio {
        SoundPlayer referencePlayer;
        MemoryStream referenceStream;
        bool referenceActive;

        [DataContract]
        sealed class ReferenceRequest {
            [DataMember] public string File;
            [DataMember] public double Start, Seconds;
        }
        void StopReference() {
            referenceActive=false;
            if(referencePlayer!=null){referencePlayer.Stop();referencePlayer.Dispose();referencePlayer=null;}
            if(referenceStream!=null){referenceStream.Dispose();referenceStream=null;}
        }
        static string DecodeOriginal(ReferenceRequest request) {
            string app=AppDomain.CurrentDomain.BaseDirectory;
            string folder=Path.Combine(Path.GetTempPath(),"RiffListen_"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                using(var f=File.Create(Path.Combine(folder,"input.json")))
                    new DataContractJsonSerializer(typeof(ReferenceRequest)).WriteObject(f,request);
                string python=TranscriptionJob.Interpreter(false);
                var psi=new ProcessStartInfo(python,"-B -X utf8 \""+Path.Combine(app,"扒谱.py")+"\" --listen \""+folder+"\""){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=app};
                using(var worker=Process.Start(psi)){
                    if(!worker.WaitForExit(30000)){
                        worker.Kill();worker.WaitForExit();throw new IOException("读取原曲超时。");
                    }
                    if(worker.ExitCode!=0){
                        string err=Path.Combine(folder,"error.txt");
                        throw new IOException(File.Exists(err)?File.ReadAllText(err):"无法读取原曲。");
                    }
                }
                return folder;
            } catch {Directory.Delete(folder,true);throw;}
        }
        static byte[] ReadReference(ReferenceRequest request){
            string folder=DecodeOriginal(request);
            try{
                return File.ReadAllBytes(Path.Combine(folder,"clip.wav"));
            } finally {Directory.Delete(folder,true);}
        }
        bool EnsureOriginal() {
            if(string.IsNullOrEmpty(song.ReferenceFile) && song.StemFiles==null){Status("从音频分轨后可按 F8 对照原曲");return false;}
            if(!File.Exists(song.ReferenceFile)){
                using(var pick=new OpenFileDialog{Title="选择对应的原曲音频",FileName=Path.GetFileName(song.ReferenceFile)??"",Filter="音频文件|*.wav;*.flac;*.ogg;*.mp3;*.aif;*.aiff"}){
                    if(pick.ShowDialog(this)!=DialogResult.OK)return false;
                    Mark();song.ReferenceFile=pick.FileName;
                }
            }
            return true;
        }
        void PlayReference(){
            if(EnsureOriginal())ListenSource(song.ReferenceFile,"原曲对照","F8");
        }
        string referenceSource;
        void PlayStem(){
            if(!song.HasStem(grid.Track)){Status("这条轨道没有分轨录音");return;}
            int t=grid.Track,first=grid.Bar;
            string key=song.StemFiles[t];
            if(referenceActive && referenceSource==key){Stop();return;}
            Stop();
            var clip=ScoreClip(song,t,first);clip.UseStem[t]=true;clip.DrumKit=null;
            ListenClip(key,song.Names[t]+" · 分轨原声","F9",first,clip.Bars,clip.Bars*240.0/clip.RecordingTempo,()=>Audio.Render(clip));
        }
        int[] RecordedVoices(){
            var voices=new System.Collections.Generic.List<int>();
            for(int t=0;t<song.Kinds.Length;t++)if(song.Kinds[t]==4 && song.HasStem(t))voices.Add(t);
            return voices.ToArray();
        }
        void NextVoice(){
            int[] voices=RecordedVoices();
            if(voices.Length==0){Status("当前工程没有人声录音");return;}
            int current=Array.IndexOf(voices,grid.Track);
            Stop();
            track.SelectedIndex=voices[(current+1)%voices.Length];
            PlayStem();
        }
        void NextVocalOverlap(){
            int[] voices=RecordedVoices();
            if(voices.Length<2 || song.StemPeaks==null){Status("需要至少两条人声分轨才能定位重叠");return;}
            int best=-1,first=-1,last=-1000,begin=0,run=0,level=0;
            int need=Math.Max(2,(int)Math.Ceiling((song.ReferenceBpm>0?song.ReferenceBpm:song.Bpm)*.25/15));
            // Peaks are square-root scaled. This is a listening aid, not an identity decision.
            for(int i=0;i<song.Bars*16;i++){
                int active=0;
                foreach(int t in voices)if(song.Peak(t,i/16.0,(i+1)/16.0)>=30)active++;
                if(active<2){run=0;continue;}
                if(i-last>need*2 || active>level){begin=i;run=0;level=active;}
                last=i;run++;
                if(run<need)continue;
                int b=begin/16;
                if(first<0)first=b;
                if(b>grid.Bar){best=b;break;}
            }
            if(first<0){Status("未找到明显的重叠段，可手动选择小节试听");return;}
            Stop();bar.Value=(best<0?first:best)+1;
            if(Array.IndexOf(voices,grid.Track)<0)track.SelectedIndex=voices[0];
            Status("可能有人声重叠 · F9 试听本轨 · Shift + F9 换人对照");
        }
        void NextRhythmHint(){
            var hints=song.RhythmHints;
            int t=song.RhythmTrack;
            if(hints==null || t<0 || t>=song.Kinds.Length || song.Kinds[t]!=2){
                Status("请按 Ctrl + Shift + I 从鼓组原声生成鼓谱，检查三连音和局部变速。");return;
            }
            if(hints.Length==0){Status("鼓组原声未发现明显的连续三连音或局部变速。");return;}
            int cursor=grid.Bar*16+grid.Column;
            int i=Array.FindIndex(hints,h=>h[0]>cursor);
            if(i<0)i=0;
            int[] item=hints[i];
            if(item[0]>=song.Bars*16){Status("请从鼓组原声重新生成鼓谱。");return;}
            Stop();syncing=true;track.SelectedIndex=t;grid.Row=0;grid.Bar=item[0]/16;grid.Column=item[0]%16;
            showWave[t]=false;modes[2]=song.HasStem(t)?0:1;Sync();grid.Focus();
            string text=item[2]==0?"疑似三连音":("局部约 "+item[2]+" BPM");
            Status((i+1)+" / "+hints.Length+" · "+text+" · 第 "+(item[0]/16+1)+"–"+((item[1]-1)/16+1)+" 小节 · Ctrl + R 复听 · Ctrl + Shift + T 下一处");
        }
        void ShowStems(){
            if(song.StemFiles==null){Status("当前工程没有分轨录音");return;}
            var lines=new System.Collections.Generic.List<string>();
            for(int t=0;t<song.StemFiles.Length;t++)if(song.HasStem(t)){
                string label=!File.Exists(song.StemFiles[t])?"缺少录音":song.FromRecording(t)?"分轨原声":"乐器音色";
                if(song.ClarityOn && label=="分轨原声")label="分轨净听";
                lines.Add(song.Names[t]+"    ·    "+label);
            }
            if(song.AlternateStems!=null && song.ClarityRevision<2)
                lines.Add("旧版净听可在「试听」菜单中选择「从原分轨重新净听」。");
            if(song.StemMap!=null)lines.Add("已交换部分人声或吉他选段，WAV 文件夹内保留原始录音。");
            if(song.DrumKit!=null)lines.Add("鼓件分轨 · 底鼓、军鼓、镲片、通鼓 · F2 调整");
            if(!string.IsNullOrEmpty(song.DrumAnalysis)){
                lines.Add(song.DrumAnalysis+"  ·  "+DrumReviewHint()+"Ctrl + Shift + M 导出鼓谱 MIDI");
            }
            if(song.RhythmHints!=null && song.RhythmHints.Length>0){
                int triplets=Array.FindAll(song.RhythmHints,h=>h[2]==0).Length;
                lines.Add("节奏复核 · 疑似三连音 "+triplets+" 段，局部变速 "+(song.RhythmHints.Length-triplets)+" 段。");
                lines.Add("Ctrl + Shift + T 逐段定位。完整的八分三连音在鼓谱上标 3，局部变速仅作提示。");
            }
            if(!string.IsNullOrWhiteSpace(song.BeatSummary))lines.Add("\n"+song.BeatSummary);
                if(!string.IsNullOrWhiteSpace(song.SeparationInfo))lines.Add("\n"+song.SeparationInfo);
            if(RecordedVoices().Length>1)lines.Add("\nF7 找下一处人声重叠，Shift + F9 换人试听。");
            lines.Add("\n选中轨道后按 F9 试听，按 F8 对照原曲。");
            MessageBox.Show(this,string.Join("\n",lines),"分轨结果",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        void OpenStems(){
            if(song.StemFiles==null)return;
            foreach(string file in song.StemFiles){
                if(string.IsNullOrWhiteSpace(file) || !File.Exists(file))continue;
                try{Process.Start("explorer.exe","\""+Path.GetDirectoryName(Path.GetFullPath(file))+"\"");}catch(Exception ex){Error(ex);}
                return;
            }
            Status("找不到分轨文件夹");
        }
        void ListenSource(string source,string label,string shortcut){
            if(referenceActive && referenceSource==source){Stop();return;}
            int start=grid.Bar, bars=Math.Min(4,song.Bars-start);
            double barSeconds=240.0/(song.ReferenceBpm>0?song.ReferenceBpm:song.Bpm);
            var clip=new ReferenceRequest{File=source,Start=song.ReferenceOrigin+start*barSeconds,Seconds=bars*barSeconds};
            ListenClip(source,label,shortcut,start,bars,clip.Seconds,()=>ReadReference(clip));
        }
        async void ListenClip(string source,string label,string shortcut,int start,int bars,double duration,Func<byte[]> render){
            Stop();referenceSource=source;referenceActive=true;int request=generation;
            Status("读取"+label+"…");
            try {
                var bytes=await Task.Run(render);
                if(IsDisposed || request!=generation)return;
                referenceStream=new MemoryStream(bytes,false);
                referencePlayer=new SoundPlayer(referenceStream);referencePlayer.Load();referencePlayer.Play();
                Status(label+" · 第 "+(start+1)+" 至 "+(start+bars)+" 小节 · "+shortcut+" 停止");
                await Task.Delay((int)Math.Ceiling(duration*1000));
            } catch(Exception ex){if(!IsDisposed && request==generation)Error(ex);}
            finally {if(!IsDisposed && request==generation){StopReference();Status("");}}
        }
    }
}
