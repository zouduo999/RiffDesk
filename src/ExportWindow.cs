using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Studio {
        void Export(){ExportWindow(ExportKind.Wave);}
        static string ChooseOutput(IWin32Window owner,ExportKind kind,string label){
            if(kind==ExportKind.Stems){
                using(var folder=new FolderBrowserDialog{Description="选择存放分轨的上级文件夹，将新建一个独立文件夹。"}){
                    if(folder.ShowDialog(owner)!=DialogResult.OK)return null;
                    return Path.Combine(folder.SelectedPath,label+" - WAV "+DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                }
            }
            string extension=ExportService.Extension(kind);
            using(var save=new SaveFileDialog{Title="导出到",Filter=extension.Substring(1).ToUpperInvariant()+" 文件|*"+extension,
                DefaultExt=extension.Substring(1),FileName=label+extension,AddExtension=true,OverwritePrompt=true,RestoreDirectory=true}){
                return save.ShowDialog(owner)==DialogResult.OK?save.FileName:null;
            }
        }
        void ExportWindow(ExportKind initial){
            if(Playing || referenceActive)PauseTransport();
            string title=path==null?DefaultSongName():Path.GetFileNameWithoutExtension(path);
            bool hasAudio=song.SourceDuration>0 && song.StemFiles!=null;
            bool requestNotes=false;
            using(var d=Dialog("导出音频与乐谱",572,447)){
                d.AutoScaleMode=AutoScaleMode.None;
                var heading=new Label{Text=title,Font=new Font(Font.FontFamily,15,FontStyle.Bold),AutoEllipsis=true,Bounds=new Rectangle(22,18,526,36)};
                var kind=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(113,71,431,32),AccessibleName="导出格式"};
                var trackList=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(113,115,431,32),AccessibleName="导出范围"};
                var bounds=new CheckBox{Text="对齐原曲时间轴，保留第一拍之前的声音",Bounds=new Rectangle(112,155,436,31),Checked=hasAudio};
                var detail=new Label{Bounds=new Rectangle(24,200,522,68)};
                var line=new ProgressBar{Minimum=0,Maximum=100,Bounds=new Rectangle(25,276,519,8),Style=ProgressBarStyle.Continuous};
                var note=new Label{AutoEllipsis=true,Bounds=new Rectangle(24,300,520,70)};
                var reveal=new StudioButton("打开文件夹"){AutoSize=false,Visible=false,Bounds=new Rectangle(24,386,126,36)};
                var scoreNow=new StudioButton("从分轨生成谱面…"){AutoSize=false,Visible=false,Bounds=new Rectangle(24,386,163,36)};
                var run=new StudioButton("导出…"){AutoSize=false,Bounds=new Rectangle(408,386,136,36)};
                var close=new StudioButton("关闭"){AutoSize=false,Bounds=new Rectangle(300,386,96,36)};
                d.Controls.AddRange(new Control[]{heading,
                    new Label{Text="文件格式",Bounds=new Rectangle(24,75,88,29)},kind,
                    new Label{Text="导出范围",Bounds=new Rectangle(24,119,88,29)},trackList,
                    bounds,detail,line,note,reveal,scoreNow,close,run});
                kind.Items.AddRange(new[]{"WAV    音频 / 混音","WAV    每轨一个文件","PDF    练习谱 · 适合打印","MusicXML    可编辑乐谱","MIDI    多轨音符与力度"});
                string[] help={
                    "44.1 kHz 立体声 PCM 16 位。混音跟随音量、静音和独奏，单轨导出忽略这些设置。当前选用分轨原声时，修改音符不会改变原声。",
                    "每个有内容的轨道保存为单独的立体声 WAV，同一起点、等长。忽略轨道静音、独奏和增益，保留声部编辑与鼓件混音。",
                    "按轨分页的 A4 练习谱。弦乐使用 TAB，鼓组分六行，旋律按音高标注。需要完整记谱和奏法时，请选 MusicXML。",
                    "可用 MuseScore 等软件继续编辑。包含吉他和贝斯 TAB、鼓谱、键盘和人声旋律。仅导出有音符的声部。",
                    "标准 MIDI 1 型，保留分轨、演奏时值、力度与歌词。需精调导出参数时，可从主界面按 Ctrl + M。"};
                string saved=null;
                CancellationTokenSource job=null;
                int ticket=0;
                Action update=()=>{
                    if(kind.SelectedIndex<0 || trackList.SelectedIndex<0)return;
                    var format=(ExportKind)kind.SelectedIndex;
                    int selection=trackList.SelectedIndex-1;
                    var ids=ExportService.Tracks(song,format,selection);
                    detail.Text=help[(int)format];
                    bool music=format>=ExportKind.Pdf;
                    bounds.Enabled=hasAudio && (!music || format==ExportKind.Midi);
                    bounds.Visible=hasAudio && (!music || format==ExportKind.Midi);
                    bool empty=ids.Length==0;
                    run.Enabled=!empty;scoreNow.Visible=empty && music && song.StemFiles!=null;
                    reveal.Visible=false;line.Value=0;
                    note.ForeColor=empty?palette.Accent:palette.Muted;
                    note.Text=empty?(music?"还没有可导出的音符。请先写谱，或从已分好的音轨生成谱面。":"没有可导出的声音。请检查静音、独奏，或选择有内容的单轨。"):
                        ids.Length+" 条轨道   /   "+song.Bars+" 小节   /   "+song.Notes.Count(n=>ids.Contains(n.Track))+" 个音符";
                };
                kind.SelectedIndexChanged+=(s,e)=>{
                    int old=trackList.SelectedIndex;
                    trackList.Items.Clear();
                    trackList.Items.Add(kind.SelectedIndex==0?"整曲混音 · 可听轨道":kind.SelectedIndex==1?"全部有声音的轨道":"全部有音符的轨道");
                    for(int t=0;t<song.Names.Length;t++)trackList.Items.Add((t+1).ToString("00")+"    "+song.Names[t]+(t==grid.Track?"    · 当前轨":""));
                    trackList.SelectedIndex=Math.Max(0,old);update();
                };
                trackList.SelectedIndexChanged+=(s,e)=>update();
                kind.SelectedIndex=(int)initial;
                scoreNow.Click+=(s,e)=>{requestNotes=true;d.Close();};
                reveal.Click+=(s,e)=>{
                    try{Process.Start(new ProcessStartInfo(Directory.Exists(saved)?saved:Path.GetDirectoryName(saved)){UseShellExecute=true});}
                    catch(Exception ex){note.Text=ex.Message;}
                };
                close.Click+=(s,e)=>{if(job!=null)job.Cancel();else d.Close();};
                d.FormClosing+=(s,e)=>{if(job!=null){job.Cancel();e.Cancel=true;}};
                d.Shown+=(s,e)=>{detail.ForeColor=palette.Muted;update();};
                d.AcceptButton=run;d.CancelButton=close;
                run.Click+=async(s,e)=>{
                    if(job!=null)return;
                    var format=(ExportKind)kind.SelectedIndex;
                    int which=trackList.SelectedIndex-1;
                    bool original=bounds.Enabled && bounds.Checked;
                    string label=ExportService.FileLabel(title+(which<0?"":" - "+song.Names[which]));
                    string file=ChooseOutput(d,format,label);if(file==null)return;
                    var cts=new CancellationTokenSource();job=cts;
                    int work=++ticket;
                    run.Enabled=kind.Enabled=trackList.Enabled=bounds.Enabled=false;
                    reveal.Visible=false;close.Text="取消";line.Value=0;
                    note.Text="正在准备导出…";note.ForeColor=palette.Accent;
                    IProgress<int> report=new Progress<int>(p=>{
                        if(work==ticket && job==cts && !d.IsDisposed){line.Value=p;note.Text="正在导出    "+p+" %";}
                    });
                    try{
                        byte[] data=song.Encode();
                        await Task.Run(()=>ExportService.Export(data,format,title,file,which,original,report.Report,cts.Token));
                        saved=file;line.Value=100;reveal.Visible=true;note.Text="导出完成\r\n"+file;
                        Status("已导出 · "+file);
                    }catch(OperationCanceledException){note.Text="已取消导出，原有文件保留。";line.Value=0;}
                    catch(Exception ex){note.Text="导出未完成 · "+ex.Message;line.Value=0;}
                    finally{
                        job=null;cts.Dispose();run.Enabled=kind.Enabled=trackList.Enabled=true;
                        bounds.Enabled=hasAudio && (format<ExportKind.Pdf || format==ExportKind.Midi);close.Text="关闭";
                    }
                };
                d.ShowDialog(this);
            }
            if(requestNotes)ScoreFromStems();
        }
    }
}
