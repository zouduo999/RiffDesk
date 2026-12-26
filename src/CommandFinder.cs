using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Studio {
        sealed class StudioCommand {
            public readonly string Title,Group;public readonly Action Execute;
            public StudioCommand(string title,string group,Action run){Title=title;Group=group;Execute=run;}
            public override string ToString(){return Title;}
        }
        void FindCommand(){
            var commands=new List<StudioCommand>{
                new StudioCommand("打开工程","工程",Open),new StudioCommand("保存工程","工程",()=>Save(false)),
                new StudioCommand("自动保存与历史版本","工程",()=>ShowDrafts(false)),
                new StudioCommand("音频分轨与扒谱","工程",ChooseTranscription),
                new StudioCommand("从分轨生成 TAB 和鼓谱","工程",ScoreFromStems),
                new StudioCommand("校准节拍 · BPM、起拍与节拍器试听 · Ctrl + Shift + B","工程",CalibrateBeat),
                new StudioCommand("导出多轨乐谱 · MusicXML","工程",ExportBandScore),
            new StudioCommand("导出多轨 MIDI · Ctrl + M","工程",ExportBandMidi),
                new StudioCommand("导出鼓谱 MIDI · Ctrl + Shift + M","工程",ExportDrumMidi),
            new StudioCommand("鼓谱校对与半速复听 · Ctrl + Shift + G","编曲",ReviewDrums),
                new StudioCommand("混音台","混音",OpenMixer),
                new StudioCommand("拆分鼓组与鼓件混音 · F2","混音",DrumPanel),
                new StudioCommand("打开鼓件 WAV 文件夹","混音",OpenDrumFiles),
                new StudioCommand("定位三十二分双击 · Shift + F4","编曲",NextDouble),
                new StudioCommand("吉他与贝斯调弦 · Ctrl + U","编曲",TuneStrings),
                new StudioCommand("分轨净听 / 原分轨 · Ctrl + Shift + L","编曲",ToggleClarity),
                new StudioCommand("从原分轨重新净听","编曲",RebuildClarity),
                new StudioCommand("本拍三连音 / 还原 · Ctrl + Shift + 3","编曲",ToggleDrumTriplet),
                new StudioCommand("复核三连音与变速 · Ctrl + Shift + T","编曲",NextRhythmHint),
                new StudioCommand("吉他校谱与指法 · Ctrl + G","编曲",ReviewGuitar),
                new StudioCommand("人声校谱与复听 · Ctrl + Shift + V","编曲",ReviewVocal),
                new StudioCommand("复核吉他大跨度和弦 · F4","编曲",NextStretch),
                new StudioCommand("原声循环校谱与慢放 · Ctrl + R","播放",PracticePanel),
                new StudioCommand("音符奏法与鼓点双击 · Ctrl + T","编曲",NoteDetails),
                new StudioCommand("交换选段声部 · 人声或吉他 · Ctrl + J","编曲",SwapParts),
                new StudioCommand("重听循环选段 · Ctrl + Shift + R","播放",RepeatPractice),
                new StudioCommand("独听本轨 · F5","播放",PlayScoreClip),
                new StudioCommand("全部使用分轨原声","播放",AllRecordings),
                new StudioCommand("从这里跟原曲播放 · Shift + F8","播放",FollowOriginal),
                new StudioCommand("定位下一处人声重叠 · F7","播放",NextVocalOverlap),
                new StudioCommand("同一小节换人试听 · Shift + F9","播放",NextVoice),
                new StudioCommand("试听当前分轨 · F9","播放",PlayStem),
                new StudioCommand("打开分轨 WAV 文件夹","工程",OpenStems),
                new StudioCommand("对照原曲 · 从当前小节试听","播放",PlayReference),
                new StudioCommand("导入 WAV 原声 · Ctrl + Shift + W","工程",ChooseWaves),
                new StudioCommand("导出音频与乐谱 · Ctrl + E","工程",Export),new StudioCommand("添加乐器轨","轨道",AddInstrument),
                new StudioCommand("添加小节","编曲",AddBar),new StudioCommand("复制小节","编曲",DuplicateBar),
                new StudioCommand("从当前小节播放","播放",()=>PlayFrom(grid.Bar)),new StudioCommand("停止播放","播放",Stop),
                new StudioCommand(focusScore?"显示总览":"专注写谱","视图",()=>SetFocusScore(!focusScore)),
                new StudioCommand("创作助手","创作",Assist),
                new StudioCommand("切换深色 / 浅色","视图",Look)
            };
            for(int i=0;i<song.Names.Length;i++){
                int target=i;commands.Add(new StudioCommand(song.Names[i],"切换轨道",()=>track.SelectedIndex=target));
            }
            StudioCommand selected=null;
            using(var d=new Form{Text="查找命令或轨道",Font=Font,StartPosition=FormStartPosition.CenterParent,
                FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,KeyPreview=true}){
                d.AutoScaleDimensions=new SizeF(96,96);d.AutoScaleMode=AutoScaleMode.Dpi;
                d.ClientSize=new Size(456,336);d.Padding=new Padding(13);d.BackColor=palette.Panel;
                var query=new TextBox{Dock=DockStyle.Top,AccessibleName="搜索命令或轨道",Font=new Font(Font.FontFamily,13)};
                var results=new ListBox{Dock=DockStyle.Fill,DrawMode=DrawMode.OwnerDrawFixed,IntegralHeight=false,
                    AccessibleName="搜索结果",BorderStyle=BorderStyle.None,BackColor=palette.Paper,ForeColor=palette.Ink};
                results.ItemHeight=LogicalToDeviceUnits(30);d.Controls.Add(results);d.Controls.Add(query);
                results.DrawItem+=(s,e)=>{
                    if(e.Index<0)return;
                    var item=(StudioCommand)results.Items[e.Index];bool active=(e.State&DrawItemState.Selected)!=0;
                    using(var b=new SolidBrush(active?palette.Accent:palette.Paper))e.Graphics.FillRectangle(b,e.Bounds);
                    var r=Rectangle.Inflate(e.Bounds,-LogicalToDeviceUnits(8),0);
                    TextRenderer.DrawText(e.Graphics,item.Group,Font,r,active?palette.OnAccent:palette.Muted,TextFormatFlags.Right|TextFormatFlags.VerticalCenter);
                    r.Width-=LogicalToDeviceUnits(79);
                    TextRenderer.DrawText(e.Graphics,item.Title,Font,r,active?palette.OnAccent:palette.Ink,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
                };
                Action filter=()=>{
                    results.BeginUpdate();results.Items.Clear();
                    string term=query.Text.Trim();
                    results.Items.AddRange(commands.Where(c=>(c.Group+" "+c.Title).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0).ToArray());
                    if(results.Items.Count>0)results.SelectedIndex=0;
                    results.EndUpdate();
                };
                Action accept=()=>{selected=results.SelectedItem as StudioCommand;if(selected!=null)d.DialogResult=DialogResult.OK;};
                results.MouseDoubleClick+=(s,e)=>{if(results.IndexFromPoint(e.Location)>=0)accept();};
                query.TextChanged+=(s,e)=>filter();filter();
                d.KeyDown+=(s,e)=>{
                    if(e.KeyCode==Keys.Escape)d.DialogResult=DialogResult.Cancel;
                    else if(e.KeyCode==Keys.Enter)accept();
                    else if(query.Focused && (e.KeyCode==Keys.Up || e.KeyCode==Keys.Down) && results.Items.Count>0)
                        results.SelectedIndex=Math.Max(0,Math.Min(results.Items.Count-1,results.SelectedIndex+(e.KeyCode==Keys.Down?1:-1)));
                    else return;
                    e.SuppressKeyPress=true;
                };
                d.Shown+=(s,e)=>query.Focus();
                if(d.ShowDialog(this)!=DialogResult.OK)return;
            }
            if(selected!=null)selected.Execute();
        }
    }
}
