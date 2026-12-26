using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Media;
using System.Collections.Generic;
namespace RiffDesk {
    sealed partial class Studio {
        FlowLayoutPanel extra,helpStrip;Label hint;
        readonly ComboBox notation=new ComboBox(),sign=new ComboBox(),feel=new ComboBox();
        readonly NumericUpDown octave=new NumericUpDown();
        readonly TextBox lyric=new TextBox();
        readonly int[] modes={0,0,0,2,1}, ranges={3,1,2,3,3};
        readonly string[] feelings={"自然","轻柔气声","有力","颤音"};
        long undoBytes;
        readonly Dictionary<int,bool> showWave=new Dictionary<int,bool>();
        void WireNotation(){
            grid.PitchEdit=EditPitch;
            notation.SelectedIndexChanged+=(s,e)=>{
                if(syncing || notation.SelectedIndex<0)return;
                bool wave=song.HasStem(grid.Track) && notation.SelectedIndex==notation.Items.Count-1;
                showWave[grid.Track]=wave;
                if(!wave)modes[grid.Kind]=notation.SelectedIndex+(grid.Kind>=3?1:0);
                Sync();
            };
            octave.ValueChanged+=(s,e)=>{if(!syncing){ranges[grid.Kind]=(int)octave.Value;grid.Octave=(int)octave.Value;grid.Invalidate();}};
            sign.SelectedIndexChanged+=(s,e)=>{grid.Accidental=sign.SelectedIndex;grid.Invalidate();};
        }
        void SyncNotation(){
            int t=grid.Kind;notation.Items.Clear();
            bool linked=song.HasStem(grid.Track);
            bool raw=song.FromRecording(grid.Track);
            bool wave;
            if(!showWave.TryGetValue(grid.Track,out wave))wave=raw && !song.Notes.Any(n=>n.Track==grid.Track);
            grid.WaveMode=linked && wave;
            length.Enabled=!grid.WaveMode && t!=2;velocity.Enabled=!grid.WaveMode;
            bool printed=linked;
            notation.Items.AddRange(t==2?(printed?new[]{"鼓谱","鼓机"}:new[]{"鼓机","鼓谱"}):
                t<2?(printed?new[]{"TAB 谱","五线谱","简谱","TAB 格"}:new[]{"TAB 格","五线谱","简谱","TAB 谱"}):new[]{"五线谱","简谱"});
            if(linked)notation.Items.Add("波形");
            notation.Enabled=true;
            if(grid.WaveMode){
                grid.ScorePaper=false;notation.SelectedIndex=notation.Items.Count-1;
                extra.Visible=phraseButton.Visible=fret.Parent.Visible=false;
                foreach(Control field in pitchFields)field.Visible=false;
                editTitle.Text=song.Names[grid.Track]+" · 波形";
                hint.Text=t==4 && RecordedVoices().Length>1?"F7 定位重叠   ·   F9 听本轨   ·   Shift + F9 换人   ·   F8 听原曲":"点击波形定位小节。可在上方切换到谱面，播放音源保持不变。";
                return;
            }
            notation.SelectedIndex=t>=3?modes[t]-1:modes[t];
            grid.View=t==2 || (t<2 && modes[t]==3)?0:modes[t];
            grid.ScorePaper=t<=2 && grid.View==0 && (printed==(modes[t]==0));
            grid.Octave=ranges[t];octave.Value=grid.Octave;
            bool pitch=grid.View!=0;octave.Enabled=sign.Enabled=pitch;fret.Enabled=t<2 && !pitch;
            phraseButton.Visible=t<2 && !pitch;
            extra.Visible=t==4;
            foreach(Control field in pitchFields)field.Visible=pitch;
            fret.Parent.Visible=t<2 && !pitch;
            editTitle.Text=song.Names[grid.Track]+(raw?" · 原声":" · 谱面");
            hint.Text=t==2 && grid.ScorePaper?"× 是镲片，带圆圈是开镲，实心音符是鼓。点按改鼓点。F5 听谱面，F9 听分轨。":
                grid.ScorePaper && printed && t==1?"点按写音，右键擦除，Shift + 拖动移音。F5 听贝斯谱面，F9 听分轨。":
                grid.ScorePaper && printed && t==0?"点按写音，右键擦除，Shift + 拖动移音。F5 听谱面，F9 听分轨，F4 复核大跨度和弦。":
                t==2?"点格子切换鼓点，Shift + 拖动可改位置或鼓件，每四格是一拍。":
                t==4?"先填一个字或音节，选唱法，再点谱面写音。再次点击同一个音可修改歌词和唱法。":
                pitch?"横向选时间，纵向选音高。用记号输入升音，右键擦除。上下箭头提示当前八度范围以外的音。":
                "Shift + 点击读取音符，Shift + 拖动移音。数字输品位，回车写入并前进，右键擦除。";
            if(raw)hint.Text=(t==2?"× 为镲片，实心符头为鼓。":t<2?"Shift + 拖动移音，右键擦除。":"")+"改谱保留原声。F5 独听，F9 听四小节，Shift + F8 跟原曲。";
            if(grid.View==0 && t<3)hint.Text=t==2?
                "小圆点标出待复听的鼓点。Ctrl + 单击改力度与落点，Shift + F4 查双击，Ctrl + Shift + M 导出 MIDI。":
                "Ctrl + 单击改奏法，Shift + 拖动换弦，数字键输品位，回车前进。Ctrl + R 慢放，Ctrl + G 校对音符与指法。";
            if(t==4)hint.Text="小圆点标出待复听的人声。Ctrl + 单击校对音高、歌词和起音。Ctrl + Shift + V 定位，F9 听原声。";
            if(t==4 && song.VoiceProfile!=null)hint.Text+="  已载入参考音色。";
        }
        void EditPitch(int midi,int col,bool erase){
            int t=grid.Track,step=grid.Bar*16+col;
            var at=song.Notes.Where(n=>n.Track==t && n.Step==step).ToList();
            var old=at.FirstOrDefault(n=>song.Tuning(grid.Kind)[n.Row]+n.Fret==midi);
            if(grid.Kind==4 && at.Count==1){
                var sung=at[0];
                if(erase){
                    if(old==null && !(grid.Accidental==0 && midi+1==36+sung.Fret &&
                        Array.IndexOf(new[]{1,3,6,8,10},(midi+1)%12)>=0))return;
                    Mark();song.Notes.Remove(sung);
                }else{
                    if(midi<36 || midi>96){Status("人声音域为 C2 到 C7。");return;}
                    Mark();sung.Fret=midi-36;sung.ClearReview();
                }
                grid.Invalidate();Status("已更新人声旋律 · Ctrl + T 可校对歌词和起音");return;
            }
            if(erase){
                if(old==null)return;Mark();song.Notes.Remove(old);
            } else{
                int row=old!=null?old.Row:-1;
                if(row<0){
                    var choices=Enumerable.Range(0,song.Tuning(grid.Kind).Length)
                        .Where(r=>midi>=song.Tuning(grid.Kind)[r] && midi-song.Tuning(grid.Kind)[r]<=(grid.Kind>=3?60:24))
                        .Where(r=>grid.Kind>=3 || at.All(n=>n.Row!=r)).OrderBy(r=>midi-song.Tuning(grid.Kind)[r]).ToList();
                    if(choices.Count==0){Status("此音超出可用品位或音域，请换一个音高或格子");return;}row=choices[0];
                }
                Mark();song.Put(t,row,step,midi-song.Tuning(grid.Kind)[row],(int)length.Value,(int)velocity.Value);
                if(grid.Kind==4){var n=song.At(t,row,step);n.Lyric=string.IsNullOrWhiteSpace(lyric.Text)?"啊":lyric.Text.Trim();n.Feeling=feel.SelectedIndex;}
            }
            grid.Invalidate();Status("");
        }
        bool HasCustom(){return grid.Kind==2?song.Samples.Skip(song.Slot(grid.Track,0)).Take(6).Any(x=>x!=null):grid.Kind<4 && song.Samples[song.Slot(grid.Track,0)]!=null;}
        Form Dialog(string title,int w,int h){
            var form=new Form{Text=title,ClientSize=new Size(w,h),Font=new Font("Microsoft YaHei UI",10),
                StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false};
            form.Load+=(s,e)=>palette.Style(form);return form;
        }
        static FlowLayoutPanel Body(Form f){
            var p=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),AutoScroll=true};f.Controls.Add(p);return p;
        }
        static void Break(FlowLayoutPanel p){p.SetFlowBreak(p.Controls[p.Controls.Count-1],true);}
        static void Accept(FlowLayoutPanel p,Form f,string text){
            var b=new StudioButton(text){DialogResult=DialogResult.OK};p.Controls.Add(b);f.AcceptButton=b;
        }
        static string AskWav(IWin32Window owner,string title){
            using(var d=new OpenFileDialog{Filter="WAV 音频|*.wav",Title=title})return d.ShowDialog(owner)==DialogResult.OK?d.FileName:null;
        }
        void SourceMenu(){
            using(var d=Dialog("轨道音源",410,148)){
                var p=Body(d);Caption(p,"当前轨道 · "+song.Names[grid.Track]);Break(p);
                Btn(p,"导入 WAV",()=>{d.Close();ImportSample();});
                if(grid.Kind<4){
                    Btn(p,"加载 VST3",()=>{d.Close();BindPlugin(false);});
                    if(!string.IsNullOrEmpty(song.Plugins[grid.Track]))Btn(p,"插件面板",()=>{d.Close();BindPlugin(true);});
                }
                d.ShowDialog(this);
            }
        }
        void BindPlugin(bool editor){
            if(!song.Instruments().Any()){Status("请先添加一条乐器轨");return;}
            int t=grid.Kind==4?song.Instruments().First():grid.Track;
            string plugin=song.Plugins[t];
            if(!editor){
                using(var d=new PluginLibrary(song.Names[t],plugin)){
                    palette.Style(d);if(d.ShowDialog(this)==DialogResult.OK)plugin=d.Selection;else return;
                }
            }
            ApplyPlugin(t,plugin,editor);
        }
        void ApplyPlugin(int t,string plugin,bool editor){
            if(t<0 || song.Kinds[t]==4){Status("请先添加一条乐器轨");return;}
            try{
                if(editor && !PluginBank.Trusted(plugin))throw new IOException("请先用「加载 VST3」重新选择本机插件。");
                UseWaitCursor=true;
                string state=PluginBank.Configure(plugin,string.Equals(plugin,song.Plugins[t],StringComparison.OrdinalIgnoreCase)?song.PluginStates[t]:null,editor);
                PluginBank.Trust(plugin);Mark();song.Plugins[t]=plugin;song.PluginStates[t]=state;
                if(song.HasStem(t)){song.UseStem[t]=false;showWave[t]=false;}song.Tone[t]=Score.PluginIndex(song.Kinds[t]);track.SelectedIndex=t;Sync();Status("已加载 "+Path.GetFileName(plugin));
            }catch(Exception ex){Error(ex);}finally{UseWaitCursor=false;}
        }
        void ImportSample(){
            if(grid.Kind==4){Reference();return;}
            int t=grid.Track;string file=AskWav(this,"选择乐器单音或单个鼓件（使用前 8 秒）");if(file==null)return;
            try{
                int row=0,root=60;
                using(var d=Dialog("采样映射",410,125)){
                    var p=Body(d);var drum=new ComboBox();var key=new NumericUpDown();
                    if(grid.Kind==2)Combo(p,"替换鼓件",drum,Score.Rows[2]);else Num(p,"录音原音高（MIDI，C4 = 60）",key,0,127,grid.Kind==1?40:60);
                    Break(p);Accept(p,d,"应用采样");if(d.ShowDialog(this)!=DialogResult.OK)return;
                    if(grid.Kind==2)row=drum.SelectedIndex;else root=(int)key.Value;
                }
                var pcm=Samples.FromFile(file,8);
                if(pcm.Length<32)throw new InvalidDataException("采样过短。");
                Mark();int slot=song.Slot(t,row);song.Samples[slot]=Samples.Pack(pcm);song.Roots[slot]=root;
                if(song.HasStem(t)){song.UseStem[t]=false;showWave[t]=false;}song.Tone[t]=Score.PluginIndex(song.Kinds[t])-1;Sync();Status("已嵌入采样 · "+Path.GetFileName(file));
            }catch(Exception ex){Error(ex);}
        }
        void Reference(){
            string file=AskWav(this,"选择清晰的单人人声 WAV（分析前 12 秒）");if(file==null)return;
            try{var shape=Voice.Profile(Samples.FromFile(file,12));Mark();song.VoiceProfile=shape;Sync();Status("已应用参考录音的频谱特征");}catch(Exception ex){Error(ex);}
        }
        void ClearReference(){if(song.VoiceProfile!=null){Mark();song.VoiceProfile=null;Sync();}}
        void Assist(){
            using(var d=Dialog("离线创作助手",510,238)){
                var p=Body(d);var style=new ComboBox();var target=new ComboBox();var density=new NumericUpDown();
                var ids=song.Instruments();if(ids.Length==0){Status("请先添加一条乐器轨");return;}
                Combo(p,"风格",style,new[]{"金属","数字摇滚","电子乐"});Combo(p,"生成轨",target,ids.Select(i=>song.Names[i]).ToArray());target.SelectedIndex=Math.Max(0,Array.IndexOf(ids,grid.Track));Break(p);
                Num(p,"密度",density,20,100,65);Break(p);
                var desc=Caption(p,"根据当前小节的重音和已有旋律生成一条可编辑声部。");Break(p);
                var msg=Caption(p,"先试听，再决定是否写入新的小节。");Break(p);
                var random=new Random();List<Hit> result=null;byte[] rendered=null;
                Func<Score> proposal=()=>{
                    var preview=Score.Decode(song.Encode());int barIndex=grid.Bar;preview.StemStartBar=barIndex;
                    result=Composer.Suggest(song,barIndex,ids[target.SelectedIndex],style.SelectedIndex,(int)density.Value,random);
                    preview.Notes=preview.Notes.Where(n=>n.Step/16==barIndex && n.Track!=ids[target.SelectedIndex]).ToList();
                    foreach(var n in preview.Notes)n.Step%=16;
                    Array.Clear(preview.Solo,0,preview.Solo.Length);
                    preview.Bars=1;preview.Mute[ids[target.SelectedIndex]]=false;preview.Notes.AddRange(result);return preview;
                };
                using(var sound=new SoundPlayer()){
                    MemoryStream mem=null;
                    Action invalidate=()=>{result=null;rendered=null;sound.Stop();msg.Text="参数已变更，可重新试听。";};
                    style.SelectedIndexChanged+=(s,e)=>invalidate();target.SelectedIndexChanged+=(s,e)=>invalidate();density.ValueChanged+=(s,e)=>invalidate();
                    Btn(p,"生成并试听",()=>{try{Stop();sound.Stop();var clip=proposal();rendered=Audio.Render(clip);if(mem!=null)mem.Dispose();mem=new MemoryStream(rendered);sound.Stream=mem;sound.Play();msg.Text="已生成 "+result.Count+" 个音符，可直接采用或再生成。";}catch(Exception ex){Error(ex);}});
                    Accept(p,d,"采用到新小节");var answer=d.ShowDialog(this);sound.Stop();if(mem!=null)mem.Dispose();
                    if(answer!=DialogResult.OK)return;
                    if(song.Bars>=Score.MaxBars){Status("已满 " + Score.MaxBars + " 小节，请在较短的工程中追加声部");return;}
                    if(result==null)proposal();
                    int oldBar=grid.Bar,newBar=song.Bars;Mark();
                    var backing=song.Notes.Where(n=>n.Step/16==oldBar && n.Track!=ids[target.SelectedIndex]).ToArray();
                    foreach(var n in backing){
                        int step=newBar*16+n.Step%16;song.Put(n.Track,n.Row,step,n.Fret,n.Length,n.Velocity);
                        var copy=song.At(n.Track,n.Row,step);copy.CopyStyle(n);
                    }
                    foreach(var n in result)song.Put(n.Track,n.Row,newBar*16+n.Step,n.Fret,n.Length,n.Velocity);
                    song.Bars++;song.Mute[ids[target.SelectedIndex]]=false;grid.Bar=newBar;track.SelectedIndex=ids[target.SelectedIndex];Sync();Status("已追加一个小节，可继续编辑或撤销");
                }
            }
        }
    }
}
