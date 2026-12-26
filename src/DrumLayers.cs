using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RiffDesk {
    [DataContract]
    public sealed class DrumLayers {
        public static readonly string[] Labels={"底鼓","军鼓","镲片","通鼓"};
        [DataMember] public int Track;
        [DataMember] public string[] Files;
        [DataMember] public int[] Levels, GainDb;
        [DataMember] public bool[] Mute, Solo;
        public bool Active {get{return Mute.Any(b=>b) || Solo.Any(b=>b) || GainDb.Any(v=>v!=0);}}
        public bool Audible(int i){return !Mute[i] && GainDb[i]>-60 && (Solo[i] || !Solo.Contains(true));}
        public void Validate(Score score){
            if(Track<0 || Track>=score.Kinds.Length || score.Kinds[Track]!=2 || !score.HasStem(Track) ||
               Files==null || Files.Length!=4 || Files.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=4 ||
               Files.Any(f=>string.IsNullOrEmpty(f) || !f.EndsWith(".wav",StringComparison.OrdinalIgnoreCase)) ||
               Mute==null || Mute.Length!=4 || Solo==null || Solo.Length!=4 ||
               Levels==null || Levels.Length!=4 || GainDb==null || GainDb.Length!=4 ||
               GainDb.Any(db=>db< -60 || db>6))throw new InvalidDataException("鼓件混音信息无效。");
        }
        public void Link(string folder,string target){
            for(int i=0;i<4;i++){
                string name=Files[i];
                if(name!=Path.GetFileName(name) || !File.Exists(Path.Combine(folder,name)))
                    throw new InvalidDataException("缺少鼓件录音 · "+Labels[i]);
                Files[i]=Path.Combine(target,name);
            }
        }
        public Score MixerDraft(Score master){
            return new Score{
                Version=4,Bars=master.Bars,Bpm=master.RecordingTempo,ReferenceBpm=master.RecordingTempo,
                ReferenceOrigin=master.ReferenceOrigin,SourceDuration=master.SourceDuration,
                Names=(string[])Labels.Clone(),Kinds=new[]{2,2,2,2},Tone=new int[4],
                Mute=(bool[])Mute.Clone(),Solo=(bool[])Solo.Clone(),GainDb=(int[])GainDb.Clone(),
                StemFiles=(string[])Files.Clone(),UseStem=new[]{true,true,true,true},
                Samples=new string[24],Roots=new int[24]
            };
        }
    }

    sealed partial class Studio {
        readonly StudioButton drumButton=new StudioButton("拆分鼓组");
        int DrumTrack(){
            if(grid.Kind==2 && song.HasStem(grid.Track))return grid.Track;
            return Enumerable.Range(0,song.Kinds.Length).Where(t=>song.Kinds[t]==2 && song.HasStem(t)).DefaultIfEmpty(-1).First();
        }
        void DrumPanel(){
            int t=DrumTrack();
            if(t<0){Status("请先导入带鼓组的分轨工程");return;}
            Stop();
            if(song.DrumKit!=null && song.DrumKit.Track==t && song.DrumKit.Files.All(File.Exists)){
                MixChannels(true);return;
            }
            if(!RuntimePaths.HasKit){Status("细分鼓件需要可选的 DrumSep 模型。仍可从鼓组原声生成鼓谱。");return;}
            if(!File.Exists(song.StemFiles[t])){Status("请先恢复鼓组原声 WAV");return;}
            using(var dialog=Dialog("分离鼓组原声",490,236))
            using(var cancel=new CancellationTokenSource()){
                dialog.AutoScaleMode=AutoScaleMode.None;
                dialog.ClientSize=new Size(LogicalToDeviceUnits(490),LogicalToDeviceUnits(236));
                var title=new Label{Text="底鼓   /   军鼓   /   镲片   /   通鼓",Font=new Font(Font,FontStyle.Bold),Bounds=new Rectangle(20,12,450,32)};
                var desc=new Label{Text="只读取现有鼓组 WAV，保留原鼓谱和其余轨道。镲片包含踩镲。完成后可分别试听和调音。",Bounds=new Rectangle(20,49,450,54)};
                var progress=new ProgressBar{Bounds=new Rectangle(20,110,450,6),Visible=false};
                var status=new Label{Text="DrumSep   ·   本机离线处理",AutoEllipsis=true,Bounds=new Rectangle(20,128,450,31)};
                var go=new StudioButton("开始拆分"){AutoSize=false,Bounds=new Rectangle(335,175,135,39)};
                var stop=new StudioButton("取消"){AutoSize=false,Bounds=new Rectangle(225,175,98,39)};
                dialog.Controls.AddRange(new Control[]{title,desc,progress,status,go,stop});
                if(DeviceDpi!=96)foreach(Control c in dialog.Controls)c.Scale(new SizeF(DeviceDpi/96f,DeviceDpi/96f));
                bool running=false;Score result=null;
                dialog.AcceptButton=go;dialog.CancelButton=stop;stop.DialogResult=DialogResult.None;
                Action abort=()=>{
                    if(!running){dialog.DialogResult=DialogResult.Cancel;return;}
                    cancel.Cancel();stop.Enabled=false;status.Text="正在取消…";
                };
                stop.Click+=(s,e)=>abort();
                dialog.FormClosing+=(s,e)=>{if(running){e.Cancel=true;abort();}};
                dialog.Load+=(s,e)=>{status.ForeColor=palette.Accent;go.BackColor=palette.Accent;go.ForeColor=palette.OnAccent;};
                go.Click+=async(s,e)=>{
                    running=true;go.Enabled=false;progress.Visible=true;status.Text="准备分离鼓件…";
                    try{
                        var job=new TranscriptionJob{Project=song,Tracks=new[]{t},SplitKit=true};
                        var update=new Progress<string>(value=>{
                            if(!running || cancel.IsCancellationRequested)return;
                            status.Text=value;
                            int pct;
                            if(value.EndsWith("%") && int.TryParse(value.TrimEnd('%').Split(' ').Last(),out pct))
                                progress.Value=Math.Min(100,Math.Max(0,pct));
                        });
                        result=await Task.Run(()=>job.Run(update,cancel.Token));
                        running=false;dialog.DialogResult=cancel.IsCancellationRequested?DialogResult.Cancel:DialogResult.OK;
                    }catch(OperationCanceledException){running=false;dialog.DialogResult=DialogResult.Cancel;}
                    catch(Exception ex){running=false;go.Enabled=true;progress.Visible=false;status.Text="原工程保持不变";Error(ex);}
                };
                if(dialog.ShowDialog(this)!=DialogResult.OK || result==null || result.DrumKit==null)return;
                Mark();song=result;Sync();track.SelectedIndex=t;
            }
            Status("已分离四路鼓件 · F2 混音 · F9 对照原鼓组");
            MixChannels(true);
        }
        void OpenDrumFiles(){
            if(song.DrumKit==null){DrumPanel();return;}
            string dir=Path.GetDirectoryName(song.DrumKit.Files[0]);
            try{
                if(!Directory.Exists(dir))throw new DirectoryNotFoundException("找不到鼓件目录，请重新拆分。");
                System.Diagnostics.Process.Start("explorer.exe","\""+Path.GetFullPath(dir)+"\"");
            }catch(Exception ex){Error(ex);}
        }
    }
}
