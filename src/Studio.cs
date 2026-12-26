using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using NAudio.Wave;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("RiffDesk")]
[assembly: System.Reflection.AssemblyProduct("RiffDesk")]
[assembly: System.Reflection.AssemblyVersion("0.1.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.1.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace RiffDesk {
    sealed partial class Studio : Form {
        Score song=new Score();
        string path; bool dirty, syncing;
        readonly Grid grid=new Grid();
        readonly Arrangement arrange=new Arrangement();
        readonly StageHeader stage=new StageHeader();
        readonly ComboBox track=new ComboBox(), tone=new ComboBox();
        readonly NumericUpDown bpm=new NumericUpDown(), bar=new NumericUpDown(), fret=new NumericUpDown(), length=new NumericUpDown(), velocity=new NumericUpDown();
        readonly CheckBox mute=new CheckBox(), loop=new CheckBox();
        readonly Label info=new Label();
        readonly Stack<byte[]> undo=new Stack<byte[]>();
        readonly Timer timer=new Timer(); readonly Stopwatch watch=new Stopwatch();
        int generation;
        readonly StudioButton transportPlay=new StudioButton("▶ 播放");
        bool following,followingOriginal,resumeOriginal;
        int resumeSolo=-1;
        bool Playing { get {return feed!=null || preparing || watch.IsRunning;} }
        int SelectedStep {get{return Math.Max(0,Math.Min(song.Bars*16-1,grid.Bar*16+grid.Column));}}
        int firstPlayStep,revision,cachedRevision,cachedAudition=-1;
        Score cachedSong;
        byte[] cachedMix;
        static readonly Color Bg=Color.FromArgb(29,24,43);
        public Studio() : this(SettingsFile) { }
        internal void OpenProject(string filename){if(AllowLeave())LoadRiff(filename);}
        internal Studio(string settingsPath) {
            settingsFile=settingsPath;
            if(File.Exists(Application.ExecutablePath))Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            SuspendLayout();AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
            Font=new Font("Microsoft YaHei UI",9.5f); BackColor=Bg; ForeColor=Color.WhiteSmoke;
            MinimumSize=new Size(920,660); ClientSize=new Size(Math.Min(1200,Screen.PrimaryScreen.WorkingArea.Width-22),Math.Min(850,Screen.PrimaryScreen.WorkingArea.Height-50)); StartPosition=FormStartPosition.CenterScreen;
            BuildWorkspace();
            track.SelectedIndexChanged+=(s,e)=>{if(!syncing){if(track.SelectedIndex>=0 && song.Kinds[track.SelectedIndex]==4 && length.Value==1)length.Value=4; Sync();}};
            tone.SelectedIndexChanged+=(s,e)=>{if(!syncing && tone.SelectedIndex>=0) {if(song.HasStem(grid.Track) && tone.SelectedIndex==Score.Tones[grid.Kind].Length){Mark();song.UseStem[grid.Track]=true;Sync();return;}
                if(PluginBank.IsPlugin(grid.Kind,tone.SelectedIndex) && string.IsNullOrEmpty(song.Plugins[grid.Track])){Sync();BindPlugin(false);return;} if(Samples.IsCustom(grid.Kind,tone.SelectedIndex) && !HasCustom()){Sync(); ImportSample(); return;} Mark(); song.Tone[grid.Track]=tone.SelectedIndex;if(song.HasStem(grid.Track)){song.UseStem[grid.Track]=false;showWave[grid.Track]=false;}Sync(); Status("已更换本轨音色");}};
            mute.CheckedChanged+=(s,e)=>{if(!syncing){Mark(); song.Mute[grid.Track]=mute.Checked; Sync();}};
            bpm.ValueChanged+=(s,e)=>{if(!syncing){Mark(); song.Bpm=(int)bpm.Value; Status("");}};
            bar.ValueChanged+=(s,e)=>{if(!syncing && !following)SeekTo(((int)bar.Value-1)*16);};
            stage.Seek=SeekTo;
            loop.CheckedChanged+=(s,e)=>Stop();
            timer.Interval=40; timer.Tick+=(s,e)=>Tick();
            FormClosing+=(s,e)=>{if(!AllowLeave()) e.Cancel=true; else Stop();};
            grid.BackColor=Bg;AllowDrop=true;
            DragEnter+=(s,e)=>{if(e.Data.GetDataPresent(DataFormats.FileDrop))e.Effect=DragDropEffects.Copy;};
            DragDrop+=(s,e)=>{var files=(string[])e.Data.GetData(DataFormats.FileDrop);if(files==null || files.Length==0)return;
                if(files.Length>1 && files.All(f=>File.Exists(f) && Path.GetExtension(f).Equals(".wav",StringComparison.OrdinalIgnoreCase))){OpenWaves(files);return;}
                if(files.Length!=1)return;
                if(PluginCatalog.IsPluginPath(files[0]))ApplyPlugin(grid.Kind==4?song.Instruments().DefaultIfEmpty(-1).First():grid.Track,files[0],false);
                else if(File.Exists(files[0]) && string.Equals(Path.GetExtension(files[0]),".riff",StringComparison.OrdinalIgnoreCase)){
                    if(AllowLeave())LoadRiff(files[0]);
                }
                else if(File.Exists(files[0]) && IsTranscriptionAudio(files[0]))TranscribeAudio(files[0]);
                else if(Directory.Exists(files[0])){try{PluginCatalog.RememberFolder(files[0]);BindPlugin(false);}catch(Exception ex){Error(ex);}}};
            LoadLook(); Sync();ResumeLayout(true);StartDrafts();
        }
        static Label Caption(FlowLayoutPanel p,string text) {
            var l=new Label{Text=text,AutoSize=true,Margin=new Padding(9,10,3,0)}; p.Controls.Add(l); return l;
        }
        static void Btn(FlowLayoutPanel p,string text,Action action) {
            var b=new StudioButton(text);b.Click+=(s,e)=>action();p.Controls.Add(b);
        }
        static void Num(FlowLayoutPanel p,string label,NumericUpDown input,int min,int max,int value) {
            Caption(p,label); input.Minimum=min; input.Maximum=max; input.Value=value; input.Width=62; input.Margin=new Padding(3,7,5,0); p.Controls.Add(input);
        }
        static void Combo(FlowLayoutPanel p,string label,ComboBox box,string[] items) {
            Caption(p,label); box.DropDownStyle=ComboBoxStyle.DropDownList; box.Items.AddRange(items); box.SelectedIndex=0;
            box.Margin=new Padding(3,7,12,0); box.Width=125; p.Controls.Add(box);
        }
        static void Check(FlowLayoutPanel p,CheckBox box,string label) {
            box.Text=label; box.AutoSize=true; box.Margin=new Padding(10,10,6,0); p.Controls.Add(box);
        }
        void Sync() {
            referenceButton.Text=song.ClarityOn?"净听  ▾":"试听  ▾";
            referenceButton.Visible=song.StemFiles!=null || !string.IsNullOrEmpty(song.ReferenceFile);
            scoreButton.Visible=song.StemFiles!=null;
            syncing=true; int t=Math.Max(0,Math.Min(song.Kinds.Length-1,track.SelectedIndex));
            if(!track.Items.Cast<string>().SequenceEqual(song.Names)){track.Items.Clear();track.Items.AddRange(song.Names);track.SelectedIndex=t;}
            int kind=song.Kinds[t];
            reviewButton.Visible=kind==0 || kind==2 || kind==4;
            reviewButton.Text=kind==2?"校对鼓谱":kind==4?"校对人声":"校对 TAB";
            drumButton.Visible=kind==2 && song.HasStem(t) && (RuntimePaths.HasKit || song.DrumKit!=null);
            drumButton.Text=song.DrumKit==null?"拆分鼓组":"鼓件混音";
            grid.ClearDigits();
            grid.Song=song; grid.Track=t; grid.Row=Math.Min(grid.Row,Score.Rows[kind].Length-1);
            tone.Items.Clear(); tone.Items.AddRange(Score.Tones[kind].Select((v,i)=>Samples.LibraryTone(kind,i) && !Samples.Installed(kind)?v+" (合成替代)":v).ToArray()); if(kind<4 && !string.IsNullOrEmpty(song.Plugins[t]))tone.Items[Score.PluginIndex(kind)]=Path.GetFileNameWithoutExtension(song.Plugins[t]);if(song.HasStem(t))tone.Items.Add(song.ClarityOn?"分轨净听":"分轨原声");
            tone.SelectedIndex=song.FromRecording(t)?Score.Tones[kind].Length:song.Tone[t];
            if(!focusScore && IsHandleCreated)ResizeArrangement();
            bpm.Enabled=!StemStream.Needed(song) || song.ReferenceBpm==0;
            bpm.Value=bpm.Enabled?song.Bpm:song.RecordingTempo; bar.Maximum=song.Bars; bar.Value=Math.Max(1,Math.Min(grid.Bar+1,song.Bars));
            grid.Bar=(int)bar.Value-1; mute.Checked=song.Mute[t]; length.Enabled=kind!=2; SyncNotation();
            syncing=false; grid.Invalidate(); Status("");
        }
        void Status(string msg) {
            Text=(dirty?"* ":"")+(path==null?(string.IsNullOrEmpty(song.ReferenceFile)?"未命名乐段":DefaultSongName()):Path.GetFileNameWithoutExtension(path))+"  ·  RiffDesk";
            arrange.Revision=revision;arrange.Song=song;arrange.Track=grid.Track;arrange.Bar=grid.Bar;arrange.UpdateViewport();overview.UpdateScore(song,revision,grid.Bar,grid.PlayStep);
            stage.Steps=song.Bars*16;transportPlay.Text=Playing?"Ⅱ 暂停":"▶ 播放";
            stage.SetTransport(grid.PlayStep>=0?grid.PlayStep:SelectedStep,feed!=null?playTempo:(int)bpm.Value,watch.IsRunning,watch.IsRunning?stage.Level:0);stage.ProjectTitle=(dirty?"●  ":"")+(path==null?(string.IsNullOrEmpty(song.ReferenceFile)?"未命名乐段":DefaultSongName()):Path.GetFileNameWithoutExtension(path));stage.Invalidate();
            if(msg=="" && watch.IsRunning)msg=feed!=null?playbackLabel:"播放中";
            info.Text="  "+(failedDraft?"自动保存失败 · ":"")+(msg==""?"就绪":msg)+"     |     第 "+(grid.Bar+1)+" / "+song.Bars+" 小节     |     "+(song.StemFiles==null?song.Notes.Count+" 个音符":song.StemFiles.Count(f=>!string.IsNullOrEmpty(f))+" 条分轨")+"     |     4/4";
        }
        void Mark() {
            Stop();revision++;cachedMix=null;cachedSong=null;
            var snapshot=song.Encode(); if(undo.Count>=80 || undoBytes+snapshot.Length>48*1024*1024){undo.Clear();undoBytes=0;} undo.Push(snapshot);undoBytes+=snapshot.Length;dirty=true;
        }
        void InspectNote(Hit note){
            if(grid.Kind<2)fret.Value=note.Fret;
            length.Value=note.Length;velocity.Value=note.Velocity;
            string detail=grid.Kind==0?" · 拨弦 "+(125.0*note.Pulse/song.RecordingTempo).ToString("+0.0;-0.0;0")+" ms · Ctrl + T 微调":"";
            Status("已读取音符 · 第 "+(note.Step%16+1)+" 格 · 力度 "+note.Velocity+detail);
        }
        void MoveNote(Hit note,int row,int column){
            int step=grid.Bar*16+column;
            if(note.Track!=grid.Track || !song.Notes.Contains(note) || (note.Row==row && step==note.Step))return;
            if(song.At(grid.Track,row,step)!=null){Status("目标格已有音符，请换一个空格");return;}
            int target=0;
            if(grid.Kind<2){
                var tuning=song.Tuning(grid.Kind);
                target=tuning[note.Row]+note.Fret-tuning[row];
                if(target<0 || target>24){Status("目标弦无法演奏这个音，请换一根弦");return;}
            }
            Mark();note.ClearReview();if(note.Step!=step)note.Pulse=note.SecondPulse=0;
            note.Fret=target;note.Step=step;note.Row=row;
            grid.Row=row;grid.Column=column;grid.Invalidate();InspectNote(note);
        }
        void Edit(int r,int c,bool erase) {
            int t=grid.Track, step=grid.Bar*16+c; var n=song.At(t,r,step);
            if(erase && n==null) return;
            Mark();
            if(erase || (grid.Kind==2 && n!=null)) song.Notes.Remove(n);
            else song.Put(t,r,step,grid.Kind==2?0:(int)fret.Value,grid.Kind==2?1:(int)length.Value,(int)velocity.Value);
            grid.Invalidate(); Status("");
        }
        void AddInstrument(){
            using(var d=Dialog("添加乐器轨",460,190)){
                var p=Body(d);var instrument=new ComboBox();var name=new TextBox{Width=205,MaxLength=48};
                string[] choices={"电吉他","电贝斯","鼓机","合成器","电钢琴","风琴","弦乐合奏","通用旋律轨（WAV / VST3）"};
                Combo(p,"乐器",instrument,choices);instrument.Width=215;Break(p);Caption(p,"轨道名称");p.Controls.Add(name);Break(p);
                Action suggest=()=>{string basis=instrument.SelectedIndex==7?"自定义乐器":choices[instrument.SelectedIndex];
                    string value=basis;int suffix=2;while(song.Names.Contains(value))value=basis+" "+suffix++;name.Text=value;};
                instrument.SelectedIndexChanged+=(s,e)=>suggest();suggest();Accept(p,d,"创建轨道");
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                if(string.IsNullOrWhiteSpace(name.Text))suggest();
                int pick=instrument.SelectedIndex;Mark();int id=song.AddInstrument(Math.Min(pick,3),name.Text);
                if(pick>=4 && pick<=6)song.Tone[id]=pick+1;
                if(pick==7){var list=new List<int>(song.GenericTracks??new int[0]);list.Add(id);song.GenericTracks=list.ToArray();}
                Sync();track.SelectedIndex=id;Status("已添加 "+song.Names[id]+" · 可在音源中选择 WAV 或 VST3");
            }
        }
        void ExtendBars(){
            if(song.Bars>=Score.MaxBars){Status("当前工程已达 " + Score.MaxBars + " 小节");return;}
            using(var d=Dialog("扩展工程",330,124)){
                var p=Body(d);var total=new NumericUpDown();
                Num(p,"总小节数",total,song.Bars+1,Score.MaxBars,Math.Min(Score.MaxBars,Math.Max(32,song.Bars+8)));
                Break(p);Accept(p,d,"添加空白小节");if(d.ShowDialog(this)!=DialogResult.OK)return;
                Mark();grid.Bar=song.Bars;song.Bars=(int)total.Value;Sync();
            }
        }
        void DuplicateBar(){
            if(song.Bars>=Score.MaxBars){Status("当前工程最多 " + Score.MaxBars + " 小节");return;}
            int current=grid.Bar,insert=(current+1)*16;
            Mark();var source=song.Notes.FindAll(n=>n.Step/16==current);
            foreach(var n in song.Notes)if(n.Step>=insert)n.Step+=16;
            song.Bars++;
            foreach(var n in source){song.Put(n.Track,n.Row,n.Step+16,n.Fret,n.Length,n.Velocity);
                var copy=song.At(n.Track,n.Row,n.Step+16);copy.CopyStyle(n);}
            grid.Bar=current+1;Sync();Status("已复制整个小节");
        }
        void AddBar() {
            if(song.Bars>=Score.MaxBars){Status("当前工程最多 " + Score.MaxBars + " 小节");return;}
            Mark(); song.Bars++; grid.Bar=song.Bars-1; Sync();
        }
        void Undo() {
            if(undo.Count==0) return;
            Stop();showWave.Clear();var previous=undo.Pop();undoBytes-=previous.Length; song=Score.Decode(previous);revision++;cachedSong=null;cachedMix=null; dirty=true; Sync();
        }
        bool AllowLeave() {
            if(!dirty) return true;
            var choice=MessageBox.Show(this,"保存当前乐段的修改？","RiffDesk",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
            return choice==DialogResult.No || (choice==DialogResult.Yes && Save(false));
        }
        void NewSong(bool demo) {
            if(!AllowLeave()) return;
            FinishDrafts(!dirty);revision++;Stop();showWave.Clear(); song=demo?Score.Demo():new Score(); dirty=demo; path=null; undo.Clear(); undoBytes=0; grid.Bar=grid.Column=grid.Row=0; Sync();
        }
        void Open() {
            if(!AllowLeave()) return;
            using(var d=new OpenFileDialog{Filter="乐段工程 (*.riff)|*.riff",InitialDirectory=path==null?Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"示例工程"):Path.GetDirectoryName(path)}) {
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                LoadRiff(d.FileName);
            }
        }
        internal void LoadRiff(string filename){
            try{
                var loaded=Score.Decode(File.ReadAllBytes(filename));
                FinishDrafts(!dirty);
                SetLoadedScore(loaded,filename);
            }catch(Exception ex){Error(ex);}
        }
        void SetLoadedScore(Score loaded,string filename){
                Stop();showWave.Clear();song=loaded;if(song.PlaybackRevision==0)song.PreferRecordings(true);path=filename;dirty=false;revision++;cachedSong=null;cachedMix=null;
                undo.Clear();undoBytes=0;grid.Bar=grid.Row=grid.Column=0;
                if(song.StemFiles!=null)modes[0]=modes[1]=modes[2]=0;
                Sync();
                int first=song.FirstNotation();
                track.SelectedIndex=first;
                if(song.Bars>32)arrange.SetZoom(16);
                if(song.FromRecording(first))Status("分轨原声 · F5 从此独听 · F9 听四小节 · Shift + F8 跟随原曲");
        }
        string DefaultSongName(){
            if(recoveredName!=null)return recoveredName+" · 恢复";
            return string.IsNullOrWhiteSpace(song.ReferenceFile)?"我的乐段":Path.GetFileNameWithoutExtension(song.ReferenceFile)+(song.Notes.Count==0?" · 分轨":" · 扒谱");
        }
        bool Save(bool choose) {
            string dest=path;
            if(choose || dest==null) using(var d=new SaveFileDialog{Filter="乐段工程 (*.riff)|*.riff",DefaultExt="riff",FileName=dest==null?DefaultSongName()+".riff":Path.GetFileName(dest)}) {
                if(d.ShowDialog(this)!=DialogResult.OK)return false; dest=d.FileName;
            }
            try {Score.WriteSafe(dest,song.Encode());path=dest;Checkpoint();FinishDrafts(true); dirty=false; Status("已保存"); return true;} catch(Exception ex){Error(ex);return false;}
        }
        void Error(Exception ex){MessageBox.Show(this,ex.Message,"RiffDesk",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        void PositionCursor(int step) {
            int bounded=Math.Max(0,Math.Min(song.Bars*16-1,step));
            grid.Bar=bounded/16;grid.Column=bounded%16;
            following=true;
            try{bar.Value=Math.Min(bar.Maximum,grid.Bar+1);}finally{following=false;}
            grid.Invalidate();
        }
        void SeekTo(int step) {
            bool resume=Playing,original=followingOriginal;
            int audition=arrange.Auditioning;
            if(resume || referenceActive)Stop();
            PositionCursor(step);
            if(resume && original)FollowAt(SelectedStep);
            else if(resume)PlayAt(SelectedStep,audition);
            else Status("已定位 · 空格播放");
        }
        void Rewind() {Stop();PositionCursor(0);Status("已回到开头");}
        void PauseTransport() {
            int here=grid.PlayStep,solo=arrange.Auditioning;
            bool original=followingOriginal;
            Stop();if(here>=0)PositionCursor(here);
            resumeSolo=solo;resumeOriginal=original;
            Status("已暂停 · 空格继续");
        }
        void Play() {
            if(Playing || referenceActive){PauseTransport();return;}
            if(resumeOriginal)FollowAt(SelectedStep);else PlayAt(SelectedStep,resumeSolo);
        }
        void StopTransport(){
            int here=Playing && !preparing?firstPlayStep:SelectedStep;
            Stop();PositionCursor(here);Status("已停止");
        }
        void PlayFrom(int startBar) {PlayFrom(startBar,-1);}
        void PlayFrom(int startBar,int audition) {PlayAt(startBar*16,audition);}
        async void PlayAt(int first,int audition) {
            int startBar=first/16,offset=first%16;
            if(first<0 || first>=song.Bars*16)return;
            Stop(); if(song.Notes.Count==0 && !Enumerable.Range(0,song.Kinds.Length).Any(song.FromRecording)) {Status("先点格子写音符，或打开「示例乐段」");return;}
            if(audition>=0 && !song.FromRecording(audition) && !song.Notes.Any(n=>n.Track==audition && n.Step>=startBar*16)){
                Status("该轨道从这里开始没有音符");return;
            }
            PositionCursor(first);arrange.Auditioning=audition;preparing=true;
            int request=generation; Status("准备播放…");
            try {
                if(cachedMix==null || cachedSong!=song || cachedRevision!=revision || cachedAudition!=audition){
                    var snapshot=Score.Decode(song.Encode());
                    if(audition>=0){
                        Array.Clear(snapshot.Solo,0,snapshot.Solo.Length);
                        if(snapshot.GainDb[audition]==-60)snapshot.GainDb[audition]=0;
                        for(int i=0;i<snapshot.Mute.Length;i++)snapshot.Mute[i]=i!=audition;
                    }
                    if(StemStream.Needed(snapshot)){
                        string label=audition>=0?"独听原声 · "+snapshot.Names[audition]:
                            snapshot.Notes.Any(n=>snapshot.IsAudible(n.Track) && !snapshot.FromRecording(n.Track))?"原声与乐器混音":"分轨原声 · 立体声";
                        StartFeed(startBar,snapshot.RecordingTempo,label,()=>new StemStream(snapshot,startBar,snapshot.Bars-startBar,offset),1,0,offset,true);
                        return;
                    }
                    var wav=await Task.Run(()=>Audio.Render(snapshot));if(request!=generation || IsDisposed)return;
                    cachedMix=wav;cachedSong=song;cachedRevision=revision;cachedAudition=audition;
                }
                var data=cachedMix;int tempo=song.Bpm;
                StartFeed(startBar,tempo,audition<0?"播放中":"独听 · "+song.Names[audition],
                    ()=>PreviewSection(data,first,tempo),1,0,offset,true);
            } catch(Exception ex){if(request==generation){Stop();Error(ex);}}
        }
        internal static IReplaySource PreviewSection(byte[] wav,int step,int tempo){
            var reader=new WaveFileReader(new MemoryStream(wav,false));
            try{return new OriginalSection(reader,step*15.0/tempo,reader.TotalTime.TotalSeconds,null);}
            catch{reader.Dispose();throw;}
        }
        void Tick() {
            int tempo=feed==null?song.Bpm:playTempo;
            double elapsed;
            try{elapsed=feed==null?watch.Elapsed.TotalSeconds:feed.Elapsed*playScale;}
            catch(Exception ex){Stop();Error(ex);return;}
            int step=(int)(elapsed*tempo/15);
            bool practice=feed!=null && loopBars>0;
            int span=practice?loopBars*16:song.Bars*16-firstPlayStep;
            if(!practice && !loop.Checked && step>=span){if(rewindAtEnd)Rewind();else Stop();return;}
            grid.PlayStep=firstPlayStep+step%span;arrange.SetPlayStep(grid.PlayStep);
            double seconds=firstPlayStep*15.0/tempo+(elapsed%(span*15.0/tempo));
            stage.SetTransport(grid.PlayStep,tempo,true,feed==null?Audio.PeakAt(cachedMix,seconds):feed.Level);
            overview.UpdateScore(song,revision,grid.PlayStep/16,grid.PlayStep); int num=grid.PlayStep/16+1;
            if(bar.Value!=num){
                following=true;
                try{grid.Bar=num-1;bar.Value=num;}finally{following=false;}
                Status("");
            }
            grid.Invalidate();
        }
        void Stop() {
            StopReference();arrange.Auditioning=-1;
            followingOriginal=resumeOriginal=false;resumeSolo=-1;
            generation++;preparing=false;timer.Stop();string deviceError=null;
            if(feed!=null){
                var current=feed;feed=null;
                try{current.Dispose();}catch(Exception ex){deviceError="关闭播放设备时出现问题 · "+ex.Message;}
            }
            watch.Reset();grid.PlayStep=-1; arrange.SetPlayStep(-1);grid.Invalidate(); Status(deviceError??"");
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys key) {
            if(grid.Focused && key==(Keys.Control|Keys.C)){CopyTrackBar(grid.Track,grid.Bar);return true;}
            if(grid.Focused && key==(Keys.Control|Keys.V)){PasteTrackBar(grid.Track,grid.Bar);return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.L)){ToggleClarity();return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.I)){ScoreFromStems();return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.B)){CalibrateBeat();return true;}
            if(key==(Keys.Control|Keys.I)){ChooseTranscription();return true;}
            if(key==(Keys.Shift|Keys.F4)){NextDouble();return true;}
            if(key==(Keys.Control|Keys.U)){TuneStrings();return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.G)){ReviewDrums();return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.V)){ReviewVocal();return true;}
            if(key==(Keys.Control|Keys.M)){ExportBandMidi();return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.M)){ExportDrumMidi();return true;}
            if(key==(Keys.Control|Keys.G)){ReviewGuitar();return true;}
            if(key==Keys.F4){NextStretch();return true;}
            if(key==Keys.F5){PlayScoreClip();return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.D3)){ToggleDrumTriplet();return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.T)){NextRhythmHint();return true;}
            if(key==(Keys.Control|Keys.T)){NoteDetails();return true;}
            if(key==(Keys.Control|Keys.J)){SwapParts();return true;}
            if(key==(Keys.Control|Keys.R)){PracticePanel();return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.R)){RepeatPractice();return true;}
            if(key==Keys.F2){DrumPanel();return true;}
            if(key==Keys.F3){OpenMixer();return true;}
            if(key==Keys.F7){NextVocalOverlap();return true;}
            if(key==(Keys.Shift|Keys.F9)){NextVoice();return true;}
            if(key==Keys.F9){PlayStem();return true;}
            if(key==(Keys.Shift|Keys.F8)){FollowOriginal();return true;}
            if(key==Keys.F8){PlayReference();return true;}
            if(key==(Keys.Control|Keys.K)){FindCommand();return true;}
            if(key==(Keys.Control|Keys.Shift|Keys.W)){ChooseWaves();return true;}
            if(key==(Keys.Control|Keys.E)){Export();return true;}
            if(key==(Keys.Control|Keys.Home)){Rewind();return true;}
            if(key==Keys.F6){SetFocusScore(!focusScore);return true;}
            if(key==(Keys.Shift|Keys.Space)){PlayFrom(grid.Bar);return true;}
            if(key==(Keys.Control|Keys.L)){BindPlugin(false);return true;}
            if(key==(Keys.Control|Keys.D)){DuplicateBar();return true;}
            if(key==(Keys.Control|Keys.S)){Save(false);return true;}
            if(key==(Keys.Control|Keys.Z)){Undo();return true;}
            if(key==Keys.Space && (Playing || !(ActiveControl is TextBoxBase))) {Play();return true;}
            return base.ProcessCmdKey(ref msg,key);
        }
    }
    static class Program {
        [STAThread] static void Main(string[] args) {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            var window=new Studio();
            if(args.Length==1 && File.Exists(args[0]) && string.Equals(Path.GetExtension(args[0]),".riff",StringComparison.OrdinalIgnoreCase))
                window.Shown+=(s,e)=>window.OpenProject(Path.GetFullPath(args[0]));
            Application.Run(window);
        }
    }
}
