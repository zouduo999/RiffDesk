using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RiffDesk {
    [DataContract]
    sealed class TranscriptionJob {
        [DataMember] public string File;
        [DataMember] public int Bpm;
        [DataMember] public int Tuning;
        [DataMember] public int[] Tracks;
        [DataMember] public bool Isolated;
        [DataMember] public bool SplitKit;
        [DataMember] public bool Precision, Clarity;
        [DataMember] public bool MultiModel=true;
        [DataMember] public bool ReviewTab;
        [DataMember] public bool SmartGrid=true;
        [DataMember] public bool ProbeBeat,LockedGrid;
        [DataMember] public string GuitarMode="auto";
        [DataMember] public bool VocalFocus=true;
        [DataMember] public string VocalEngine="auto";
        [DataMember] public bool SmartVocal=true;
        [DataMember] public bool StemOnly=true;
        [DataMember(EmitDefaultValue=false)] public Score Project;
        public int[] Changed;
        public BeatProposal Proposal;
        [DataMember] public string SingerMode="auto";
        [DataMember] public int MaxBars=Score.MaxBars;

        internal static string Interpreter(bool preferGpu=true){
            return RuntimePaths.Python(preferGpu);
        }
        static bool Analyze(string python,string worker,string temp,IProgress<string> progress,CancellationToken cancel,bool canRetry){
            string app=AppDomain.CurrentDomain.BaseDirectory;
            var start=new ProcessStartInfo(python,"-B -X utf8 \""+worker+"\" \""+temp+"\""){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=app,
                StandardOutputEncoding=Encoding.UTF8,RedirectStandardOutput=true,
                StandardErrorEncoding=Encoding.UTF8,RedirectStandardError=true};
            start.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
            RuntimePaths.Configure(start);
            using(var process=new Process{StartInfo=start}){
                string lastError=null;
                process.OutputDataReceived+=(s,e)=>{if(!string.IsNullOrWhiteSpace(e.Data))progress.Report(e.Data);};
                process.ErrorDataReceived+=(s,e)=>{if(!string.IsNullOrWhiteSpace(e.Data))lastError=e.Data;};
                cancel.ThrowIfCancellationRequested();
                process.Start();
                using(cancel.Register(()=>{try{if(!process.HasExited)process.Kill();}catch(InvalidOperationException){} })){
                    process.BeginOutputReadLine();process.BeginErrorReadLine();process.WaitForExit();
                }
                cancel.ThrowIfCancellationRequested();
                if(process.ExitCode==2 && canRetry)return false;
                if(process.ExitCode!=0){
                    string report=Path.Combine(temp,"error.txt");
                    string message=System.IO.File.Exists(report)?System.IO.File.ReadAllText(report,Encoding.UTF8):lastError;
                    throw new InvalidDataException(string.IsNullOrWhiteSpace(message)?"扒谱进程意外结束。":message);
                }
            }
            return true;
        }
        public Score Run(IProgress<string> progress,CancellationToken cancel){
            string app=AppDomain.CurrentDomain.BaseDirectory;
            string worker=Path.Combine(app,"扒谱.py");
            if(!System.IO.File.Exists(worker))throw new FileNotFoundException("应用目录中缺少扒谱.py。");
            string root=Path.Combine(app,"分轨音频");
            string id=Guid.NewGuid().ToString("N");
            string temp=Path.Combine(root,".分析中-"+id);
            Directory.CreateDirectory(temp);
            try{
                using(var file=System.IO.File.Create(Path.Combine(temp,"input.json")))
                    new DataContractJsonSerializer(typeof(TranscriptionJob)).WriteObject(file,this);
                string preferred=Interpreter(SplitKit || Project==null && (!Isolated || (Tracks.Contains(4) && SingerMode!="combined"))),fallback=Interpreter(false);
                if(!Analyze(preferred,worker,temp,progress,cancel,preferred!=fallback)){
                    progress.Report("正在改用本机 CPU 重新分析…");
                    Analyze(fallback,worker,temp,progress,cancel,false);
                }
                if(ProbeBeat){
                    cancel.ThrowIfCancellationRequested();
                    using(var file=System.IO.File.OpenRead(Path.Combine(temp,"clock.json")))
                        Proposal=(BeatProposal)new DataContractJsonSerializer(typeof(BeatProposal)).ReadObject(file);
                    if(Proposal==null || Proposal.Tempo<40 || Proposal.Tempo>280 || double.IsNaN(Proposal.Offset) ||
                       Proposal.Offset>1 || Proposal.Offset< -240.0/Proposal.Tempo-.00051)
                        throw new InvalidDataException("节拍建议超出了工程范围。");
                    return Project;
                }
                var score=Score.Decode(System.IO.File.ReadAllBytes(Path.Combine(temp,"result.riff")));
                cancel.ThrowIfCancellationRequested();
                if(Project!=null && !Clarity){
                    if(SplitKit){
                        if(score.DrumKit==null)throw new InvalidDataException("没有生成鼓件分轨。");
                        string from=Path.Combine(temp,"audio");
                        string to=Path.Combine(root,"鼓件 · "+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+id.Substring(0,6));
                        score.DrumKit.Link(from,to);
                        cancel.ThrowIfCancellationRequested();
                        Directory.Move(from,to);
                    }
                    Changed=System.IO.File.ReadAllText(Path.Combine(temp,"changed.txt")).Split(',').Select(int.Parse).ToArray();
                    return score;
                }
                if(score.StemFiles==null || score.StemFiles.All(string.IsNullOrEmpty))
                    throw new InvalidDataException("没有识别到所选声部，请换一段录音。");
                string title=Clarity?"分轨净听":Path.GetFileNameWithoutExtension(File);
                if(title.Length>68)title=title.Substring(0,68);
                string target=Path.Combine(root,title+" · "+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+id.Substring(0,6));
                var folder=Path.Combine(temp,"audio");
                for(int i=0;i<score.StemFiles.Length;i++){
                    string name=score.StemFiles[i];
                    if(name==null)continue;
                    if(Path.GetFileName(name)!=name || !System.IO.File.Exists(Path.Combine(folder,name)))
                        throw new InvalidDataException("导入时缺少分轨文件。");
                    score.StemFiles[i]=Path.Combine(target,name);
                }
                cancel.ThrowIfCancellationRequested();
                if(Clarity){
                    score.AlternateStems=(string[])Project.StemFiles.Clone();
                    score.ClarityOn=true;score.ClarityRevision=2;
                }else if(score.DrumKit!=null)score.DrumKit.Link(folder,target);
                Directory.Move(folder,target);
                return score;
            }finally{
                try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }

    sealed partial class Studio {
        readonly StudioButton referenceButton=new StudioButton("试听  ▾");
        static readonly string[] transcribeExtensions={".wav",".flac",".mp3",".ogg",".aif",".aiff"};
        static bool IsTranscriptionAudio(string file){return transcribeExtensions.Contains(Path.GetExtension(file),StringComparer.OrdinalIgnoreCase);}
        void ChooseTranscription(){
            using(var d=new OpenFileDialog{Title="选择要分轨或扒谱的音频",Filter="音频文件|"+string.Join(";",transcribeExtensions.Select(x=>"*"+x))}){
                if(d.ShowDialog(this)==DialogResult.OK)TranscribeAudio(d.FileName);
            }
        }
        void TranscribeAudio(string file){
            bool canSeparate=RuntimePaths.Installed("5c90dfd2-34c22ccb.th");
            bool canDuet=RuntimePaths.Installed(@"duet\unmixx.ckpt");
            bool canKit=RuntimePaths.HasKit;
            bool canVoice=RuntimePaths.HasVocalModel;
            bool canMelody=RuntimePaths.Installed(@"GAME\encoder.onnx");
            bool canFT=RuntimePaths.Installed("d12395a8-e57c48e6.th") || RuntimePaths.Installed("f7e0c4bc-ba3fe64a.th");
            if(!canSeparate && !RuntimePaths.Installed("basic-pitch-icassp2022.onnx")){
                string hint="分轨与自动扒谱需要音频组件。请先关闭本窗口，运行程序旁的 Install-Audio.cmd。安装完成后可离线使用。";
                if(String.Equals(Path.GetExtension(file),".wav",StringComparison.OrdinalIgnoreCase)){
                    if(MessageBox.Show(this,hint+"\n\n现在直接导入这条 WAV 录音？","导入音频",MessageBoxButtons.YesNo,MessageBoxIcon.Information)==DialogResult.Yes)OpenWaves(new[]{file});
                }else MessageBox.Show(this,hint,"安装音频组件",MessageBoxButtons.OK,MessageBoxIcon.Information);
                return;
            }
            using(var form=Dialog("音频分轨与扒谱",568,518))
            using(var cancel=new CancellationTokenSource()){
                form.AutoScaleMode=AutoScaleMode.None;
                form.ClientSize=new Size(LogicalToDeviceUnits(568),LogicalToDeviceUnits(518));
                Action<Control,int,int,int,int> place=(c,x,y,w,h)=>{
                    c.AutoSize=false;
                    c.Bounds=new Rectangle(LogicalToDeviceUnits(x),LogicalToDeviceUnits(y),LogicalToDeviceUnits(w),LogicalToDeviceUnits(h));
                    form.Controls.Add(c);
                };
                var preview=new WavePreview(palette,file);
                place(preview,20,16,528,110);
                form.Shown+=(s,e)=>preview.LoadWave();
                place(new Label{Text="提取声部",Font=new Font(Font,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft},20,134,96,28);
                var drumOnly=new StudioButton("只扒鼓谱");
                var bandPreset=new StudioButton("全乐队");
                place(drumOnly,119,132,104,30);place(bandPreset,231,132,89,30);
                var isolated=new CheckBox{Text="已经是单独声部",Visible=false};
                place(isolated,350,134,198,28);
                var partCount=new Label{Text="已选 6 个声部",TextAlign=ContentAlignment.MiddleRight};
                place(partCount,350,134,198,28);
                string[] labels={"吉他","贝斯","鼓组","钢琴","人声","其他伴奏"};
                var checks=new CheckBox[labels.Length];
                for(int i=0;i<labels.Length;i++){
                    checks[i]=new PartChoice(labels[i],palette,i);
                    place(checks[i],20+178*(i%3),166+42*(i/3),171,37);
                }
                var automatic=new CheckBox{Text="自动测速",Checked=true};
                place(automatic,20,258,90,30);
                var speed=new NumericUpDown{Enabled=false,Minimum=40,Maximum=280,Value=120,AccessibleName="手动速度"};
                place(speed,107,259,61,30);
                place(new Label{Text="BPM",TextAlign=ContentAlignment.MiddleCenter,UseMnemonic=false},168,258,50,30);
                var smartGrid=new CheckBox{Text="校准拍位",Checked=true,AccessibleName="用原曲核对节拍和小节线"};
                place(smartGrid,222,258,90,30);
                automatic.CheckedChanged+=(s,e)=>speed.Enabled=!automatic.Checked;
                place(new Label{Text="弦乐调弦",TextAlign=ContentAlignment.MiddleRight},313,258,82,30);
                var tuning=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="吉他和贝斯调弦"};
                tuning.Items.Add("自动估计");tuning.Items.AddRange(StringSetup.Names);tuning.SelectedIndex=0;
                StyleSelector(tuning);place(tuning,405,259,143,30);
                place(new Label{Text="吉他分轨",TextAlign=ContentAlignment.MiddleLeft},20,301,76,30);
                var guitars=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="吉他分轨方式"};
                guitars.Items.AddRange(new[]{"自动识别双吉他","按左右声道拆分","按主音与节奏拆分","合为一把吉他"});
                guitars.SelectedIndex=0;StyleSelector(guitars);place(guitars,98,301,181,30);
                place(new Label{Text="人声分轨",TextAlign=ContentAlignment.MiddleLeft},299,301,74,30);
                var singers=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="人声分轨方式"};
                singers.Items.AddRange(new[]{"自动识别（1–3 人）","双人演唱","三人演唱","合并人声"});
                singers.SelectedIndex=canDuet?0:3;StyleSelector(singers);place(singers,375,301,173,30);
                var notation=new CheckBox{Text="同时生成可编辑谱面",Checked=true};
                place(notation,20,346,189,29);
                var splitKit=new CheckBox{Text="细分鼓组",Checked=false,AccessibleName="细分鼓组为底鼓、军鼓、镲片和通鼓"};
                place(splitKit,214,346,105,29);
                var quality=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="乐器分离质量"};
                quality.Items.AddRange(new[]{"快速 · 单次","精细 · 三次"});if(canFT)quality.Items.Add("精细 · 双模型");
                quality.SelectedIndex=canFT?2:1;StyleSelector(quality);
                var qualityLabel=new Label{Text="分离",TextAlign=ContentAlignment.MiddleRight};
                place(qualityLabel,319,346,59,29);place(quality,389,346,159,30);
                var vocalLabel=new Label{Text="人声提取",TextAlign=ContentAlignment.MiddleLeft};
                var vocalEngine=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="人声提取模型"};
                vocalEngine.Items.AddRange(new[]{"自动 · 优先显卡","专用 · 允许 CPU","轻量 · Demucs"});
                vocalEngine.SelectedIndex=canVoice?0:2;StyleSelector(vocalEngine);
                place(vocalLabel,20,385,75,30);place(vocalEngine,98,385,182,30);
                var melody=new CheckBox{Text="智能人声谱 · 非商用模型",AccessibleName="智能人声谱",Checked=true};
                place(melody,303,385,245,30);
                var meter=new ProgressBar{Visible=false};
                place(meter,20,419,528,5);
                var message=new Label{Text="本机离线分析",AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,AccessibleName="扒谱状态"};
                place(message,20,425,528,31);
                var begin=new StudioButton("开始分轨");var abort=new StudioButton("取消");
                place(begin,416,460,132,38);place(abort,312,460,94,38);
                form.AcceptButton=begin;form.CancelButton=abort;
                form.Load+=(s,e)=>{
                    partCount.ForeColor=qualityLabel.ForeColor=palette.Muted;message.ForeColor=palette.Accent;
                    begin.BackColor=palette.Accent;begin.ForeColor=palette.OnAccent;
                    begin.FlatAppearance.MouseOverBackColor=Palette.Mix(palette.Accent,palette.OnAccent,9);
                };
                // The modal window stays alive until the worker exits, even if the user closes it mid-analysis.
                Score result=null;bool running=false;
                Action cancelJob=()=>{
                    if(!running){form.DialogResult=DialogResult.Cancel;return;}
                    abort.Enabled=false;message.Text="正在取消…";cancel.Cancel();
                };
                abort.DialogResult=DialogResult.None;abort.Click+=(s,e)=>cancelJob();
                form.FormClosing+=(s,e)=>{if(running){e.Cancel=true;cancelJob();}};
                Action enableStart=()=>{
                    int count=checks.Count(c=>c.Checked);
                    drumOnly.Enabled=bandPreset.Enabled=!running;
                    begin.Enabled=!running && count>0;
                    foreach(var choice in checks)choice.Enabled=!running;
                    isolated.Visible=count==1;isolated.Enabled=!running;
                    partCount.Visible=count!=1;partCount.Text="已选 "+count+" 个声部";
                    if(count!=1)isolated.Checked=false;
                    smartGrid.Enabled=automatic.Enabled=!running;speed.Enabled=!running && !automatic.Checked;
                    tuning.Enabled=!running && (checks[0].Checked || checks[1].Checked);
                    guitars.Enabled=!running && checks[0].Checked;
                    singers.Enabled=canDuet && !running && checks[4].Checked;
                    melody.Enabled=canMelody && !running && notation.Checked && checks[4].Checked;
                    bool cleanInstrument=quality.SelectedIndex==2 && checks.Take(3).Any(c=>c.Checked);
                    vocalEngine.Enabled=vocalLabel.Enabled=canVoice && !running && (checks[4].Checked || cleanInstrument) && !isolated.Checked;
                    vocalLabel.Text=checks[4].Checked?"人声提取":"抑制串音";
                    qualityLabel.Enabled=quality.Enabled=!running && !isolated.Checked && checks.Where((c,i)=>i!=4).Any(c=>c.Checked);
                    if(!running){
                        if(isolated.Checked)message.Text="独立声部直接使用你的录音，跳过混音分离。";
                        else if(vocalEngine.Enabled && vocalEngine.SelectedIndex==1)
                            message.Text="专用人声模型优先使用显卡。没有可用显卡时，CPU 处理会很慢。";
                        else if(vocalEngine.Enabled && vocalEngine.SelectedIndex==2)
                            message.Text="使用 Demucs 分轨，跳过专用人声模型。";
                        else if(!quality.Enabled)message.Text=count==0?"请选择需要提取的声部。":"自动优先使用显卡，无法调用时用 Demucs 提取人声。";
                        else if(quality.SelectedIndex==2 && (checks[1].Checked || checks[2].Checked))
                            message.Text=canVoice?"先抑制人声，再用专用模型复核鼓组和贝斯。":"使用六声部模型和鼓组、贝斯专用模型。人声将合并输出。";
                        else if(quality.SelectedIndex==0)message.Text="单次分析乐器，适合先听分轨效果。";
                        else message.Text="对乐器做三次错位分析，再对齐合并。";
                    }
                    notation.Enabled=!running;splitKit.Enabled=canKit && !running && checks[2].Checked;
                };
                if(!canKit)splitKit.Visible=false;
                if(!canMelody){melody.Checked=false;melody.Visible=false;}
                if(!canDuet)singers.Items[3]="合并人声";
                foreach(var check in checks)check.CheckedChanged+=(s,e)=>enableStart();
                isolated.CheckedChanged+=(s,e)=>enableStart();
                quality.SelectedIndexChanged+=(s,e)=>enableStart();
                vocalEngine.SelectedIndexChanged+=(s,e)=>enableStart();
                notation.CheckedChanged+=(s,e)=>enableStart();
                melody.CheckedChanged+=(s,e)=>{
                    if(!running)message.Text=melody.Checked?"使用本地 GAME 模型识别人声旋律，核对音高和起音。":"使用经典音高检测，跳过 GAME 模型。";
                };
                enableStart();
                Action<bool> preset=drums=>{
                    for(int i=0;i<checks.Length;i++)checks[i].Checked=!drums || i==2;
                    isolated.Checked=false;notation.Checked=true;quality.SelectedIndex=canFT?2:1;splitKit.Checked=canKit && drums;
                    vocalEngine.SelectedIndex=canVoice?0:2;
                    enableStart();
                    message.Text=drums?"只提取鼓组，细分四路鼓件并生成可编辑鼓谱。":"提取全部声部并生成谱面，可按需勾选细分鼓组。";
                };
                drumOnly.Click+=(s,e)=>preset(true);
                bandPreset.Click+=(s,e)=>preset(false);
                begin.Click+=async (s,e)=>{
                    if(!AllowLeave())return;
                    var job=new TranscriptionJob{File=file,Isolated=isolated.Checked,
                        GuitarMode=new[]{"auto","stereo","voices","single"}[guitars.SelectedIndex],
                        Precision=quality.Enabled && quality.SelectedIndex>0,MultiModel=quality.Enabled && quality.SelectedIndex==2,
                        SmartVocal=canMelody && melody.Checked,VocalFocus=vocalEngine.Enabled,VocalEngine=new[]{"auto","studio","light"}[vocalEngine.SelectedIndex],StemOnly=!notation.Checked,SplitKit=canKit && checks[2].Checked && splitKit.Checked,
                        SingerMode=new[]{"auto","duet","trio","combined"}[singers.SelectedIndex],
                        Bpm=automatic.Checked?0:(int)speed.Value,SmartGrid=smartGrid.Checked,Tuning=tuning.SelectedIndex-1,
                        Tracks=Enumerable.Range(0,checks.Length).Where(i=>checks[i].Checked).ToArray()};
                    running=true;enableStart();
                    meter.Visible=true;meter.Style=ProgressBarStyle.Marquee;message.Text="正在启动本地分轨引擎…";
                    try{
                        var progress=new Progress<string>(value=>{if(running && !cancel.IsCancellationRequested)message.Text=value;});
                        result=await Task.Run(()=>job.Run(progress,cancel.Token));
                        running=false;form.DialogResult=cancel.IsCancellationRequested?DialogResult.Cancel:DialogResult.OK;
                    }catch(OperationCanceledException){running=false;form.DialogResult=DialogResult.Cancel;}
                    catch(Exception ex){
                        running=false;meter.Visible=false;enableStart();
                        message.Text="分析中断，可调整设置后重试。";
                        MessageBox.Show(form,ex.Message,"音频分轨与扒谱",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    }
                };
                Stop();
                if(form.ShowDialog(this)!=DialogResult.OK || result==null)return;
                FinishDrafts(!dirty);Stop();showWave.Clear();song=result;path=null;dirty=true;revision++;cachedSong=null;cachedMix=null;
                undo.Clear();undoBytes=0;grid.Bar=grid.Row=grid.Column=0;
                syncing=true;track.SelectedIndex=0;
                int first=song.FirstNotation();
                modes[0]=modes[1]=modes[2]=0;Sync();
                if(first>=0)track.SelectedIndex=first;
                if(song.Bars>32)arrange.SetZoom(16);Checkpoint();
                int stems=song.StemFiles.Count(f=>f!=null);
                Status(stems+" 条分轨 · "+VocalReviewHint()+(string.IsNullOrWhiteSpace(song.BeatSummary)?"":song.BeatSummary+" · ")+DrumReviewHint()+(song.RhythmHints!=null && song.RhythmHints.Length>0?"节奏复核 "+song.RhythmHints.Length+" 段 Ctrl + Shift + T · ":"")+(song.Notes.Count>0?song.Notes.Count+" 个音符 · ":"")+(string.IsNullOrEmpty(song.SeparationInfo)?"":song.SeparationInfo+" · ")+(song.Kinds.Count(k=>k==0)>1?"双吉他 · ":"")+"F9 听当前分轨");
            }
        }
    }
}
