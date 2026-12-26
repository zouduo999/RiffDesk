using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Studio {
        void ToggleClarity(){SetClarity(false);}
        void RebuildClarity(){SetClarity(true);}
        void SetClarity(bool rebuild){
            if(song.StemFiles==null || song.StemFiles.Count(f=>!string.IsNullOrEmpty(f))<2){
                Status("净听需要至少两条分轨录音。请先用 Ctrl + I 导入歌曲。");return;
            }
            Stop();
            if(!rebuild && song.AlternateStems!=null && song.AlternateStems.All(f=>f==null || File.Exists(f))){
                Mark();
                var swap=song.StemFiles;song.StemFiles=song.AlternateStems;song.AlternateStems=swap;
                song.ClarityOn=!song.ClarityOn;
            }else{
                var original=song.ClarityOn?song.AlternateStems:song.StemFiles;
                if(original==null || original.Any(f=>f!=null && !File.Exists(f))){
                    Status("原始分轨文件缺失，请先恢复 WAV。当前版本已保留。");return;
                }
                using(var cancel=new CancellationTokenSource())
                using(var d=Dialog("分轨净听   ·   Ctrl + Shift + L",490,210)){
                    d.AutoScaleMode=AutoScaleMode.None;
                    d.ClientSize=new Size(LogicalToDeviceUnits(490),LogicalToDeviceUnits(210));
                    var text=new Label{AutoSize=false,Bounds=new Rectangle(20,12,450,56),
                        Text="正在对照各轨，减少重复的声音。原始录音会保留。完成后再按一次快捷键即可切换版本。",TextAlign=ContentAlignment.MiddleLeft};
                    var progress=new ProgressBar{Bounds=new Rectangle(21,79,448,9),Style=ProgressBarStyle.Marquee};
                    var state=new Label{AutoSize=false,Bounds=new Rectangle(20,102,448,34),Text="准备离线处理…",TextAlign=ContentAlignment.MiddleLeft};
                    var abort=new StudioButton("取消"){Bounds=new Rectangle(357,150,112,39)};
                    d.Controls.AddRange(new Control[]{text,progress,state,abort});
                    if(DeviceDpi!=96)foreach(Control c in d.Controls)c.Scale(new SizeF(DeviceDpi/96f,DeviceDpi/96f));
                    bool busy=true;
                    Action stop=()=>{abort.Enabled=false;state.Text="正在取消…";cancel.Cancel();};
                    abort.Click+=(s,e)=>stop();
                    d.FormClosing+=(s,e)=>{if(busy){e.Cancel=true;stop();}};
                    Score result=null;
                    Exception problem=null;
                    d.Shown+=async(s,e)=>{
                        try{
                            // Rebuild also works when listening to an older processed take.
                            // Start with dry stems and keep the previous pair in undo history.
                            var copy=Score.Decode(song.Encode());
                            copy.StemFiles=(string[])original.Clone();
                            copy.AlternateStems=null;copy.ClarityOn=false;
                            var job=new TranscriptionJob{Clarity=true,Project=copy};
                            var notify=new Progress<string>(msg=>{if(busy && !cancel.IsCancellationRequested)state.Text=msg;});
                            result=await Task.Run(()=>job.Run(notify,cancel.Token));
                        }catch(OperationCanceledException){}
                        catch(Exception ex){problem=ex;}
                        busy=false;d.Close();
                    };
                    d.ShowDialog(this);
                    if(problem!=null){Error(problem);return;}
                    if(result==null){Status("已取消净听，原分轨未变。");return;}
                    Mark();song=result;
                }
            }
            Sync();
            Status(song.ClarityOn?"净听已开启 · F9 试听当前轨 · Ctrl + Shift + L 切回原分轨"+
                (song.DrumKit!=null && song.DrumKit.Active?" · 自定义鼓件混音仍用鼓件原声":""):
                "已恢复原分轨 · Ctrl + Shift + L 切回净听");
        }
    }
}
