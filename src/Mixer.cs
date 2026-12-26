using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RiffDesk {
    // Reserve most of the travel for the useful range near unity gain.
    sealed class GainFader : Control {
        readonly NumericUpDown level;
        readonly Palette colors;
        readonly Color tint;
        public bool Audible=true;
        public GainFader(NumericUpDown input,Palette palette,Color color){
            level=input;colors=palette;tint=color;
            DoubleBuffered=true;ResizeRedraw=true;TabStop=false;
            Cursor=Cursors.Hand;AccessibleRole=AccessibleRole.Slider;AccessibleName=input.AccessibleName;
            level.ValueChanged+=(s,e)=>Invalidate();
        }
        int Inset {get{return LogicalToDeviceUnits(8);}}
        int X(int db){
            double fraction=db < -24?(db+60)/108.0:1.0/3+(db+24)/45.0;
            return Inset+(int)Math.Round(fraction*(Width-2*Inset));
        }
        void Adjust(int x){
            double f=Math.Max(0,Math.Min(1,(x-Inset)/(double)Math.Max(1,Width-2*Inset)));
            level.Value=(int)Math.Round(f<1.0/3?108*f-60:45*f-39);
        }
        protected override void OnMouseDown(MouseEventArgs e){
            base.OnMouseDown(e);
            if(e.Button==MouseButtons.Left){Capture=true;Adjust(e.X);}
            if(e.Button==MouseButtons.Right)level.Value=0;
        }
        protected override void OnMouseMove(MouseEventArgs e){
            base.OnMouseMove(e);if(Capture && e.Button==MouseButtons.Left)Adjust(e.X);
        }
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);Capture=false;}
        protected override void OnPaint(PaintEventArgs e){
            Graphics g=e.Graphics;
            int value=(int)level.Value, x=X(value), y=Height/2;
            var ink=Audible?tint:colors.Muted;
            using(var ruler=new Pen(colors.Line))
            using(var rail=new Pen(Palette.Mix(colors.Paper,colors.Ink,16),LogicalToDeviceUnits(5)))
            using(var fill=new Pen(ink,LogicalToDeviceUnits(5)))
            using(var knob=new SolidBrush(ink)){
                foreach(int tick in new[]{-60,-48,-36,-24,-18,-12,-6,0,6}){
                    int h=LogicalToDeviceUnits(tick==0?12:7);
                    g.DrawLine(ruler,X(tick),y-h,X(tick),y+h);
                }
                g.DrawLine(rail,Inset,y,Width-Inset,y);
                g.DrawLine(fill,Inset,y,x,y);
                using(var path=StudioButton.Outline(new Rectangle(x-LogicalToDeviceUnits(6),y-LogicalToDeviceUnits(11),
                    LogicalToDeviceUnits(12),LogicalToDeviceUnits(22)),LogicalToDeviceUnits(3)))g.FillPath(knob,path);
                using(var line=new Pen(Palette.TextOn(ink)))g.DrawLine(line,x,y-LogicalToDeviceUnits(6),x,y+LogicalToDeviceUnits(6));
            }
        }
    }

    sealed partial class Studio {
        void OpenMixer(){MixChannels(false);}
        void MixChannels(bool kit){
            Stop();
            var draft=kit?song.DrumKit.MixerDraft(song):Score.Decode(song.Encode());
            int start=grid.Bar, span=Math.Min(4,draft.Bars-start), count=draft.Kinds.Length;
            using(var dialog=Dialog(kit?"鼓件混音 · F2":"混音台",720,Math.Min(522,148+count*56)))
            using(var tip=new ToolTip()){
                dialog.AutoScaleMode=AutoScaleMode.None;
                int height=Math.Min(476,112+count*56);
                dialog.ClientSize=new Size(LogicalToDeviceUnits(720),LogicalToDeviceUnits(height));
                var rows=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,WrapContents=false,
                    FlowDirection=FlowDirection.TopDown,Padding=new Padding(12,3,8,4)};
                var header=new Label{Dock=DockStyle.Top,Height=42,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(16,0,0,0)};
                var bottom=Ribbon();bottom.Dock=DockStyle.Bottom;bottom.Height=54;bottom.Padding=new Padding(12,5,0,0);
                dialog.Controls.Add(rows);dialog.Controls.Add(header);dialog.Controls.Add(bottom);
                var preview=new StudioButton("▶ 试听第 "+(start+1)+"–"+(start+span)+" 小节");
                var clear=new StudioButton("清除独奏");
                var reset=new StudioButton("全部复位");
                var apply=new StudioButton(kit?"应用到鼓组":"应用混音"){DialogResult=DialogResult.OK};
                var cancel=new StudioButton("取消"){DialogResult=DialogResult.Cancel};
                bottom.Controls.AddRange(new Control[]{preview,clear,reset,apply,cancel});
                dialog.AcceptButton=apply;dialog.CancelButton=cancel;
                var gains=new NumericUpDown[count];
                var mutes=new CheckBox[count];var solos=new CheckBox[count];var faders=new GainFader[count];
                var labels=new Label[count];
                string playLabel=preview.Text;
                SoundPlayer listening=null;MemoryStream audio=null;
                int generationId=0;
                Action endPreview=()=>{
                    generationId++;
                    if(listening!=null){listening.Stop();listening.Dispose();listening=null;}
                    if(audio!=null){audio.Dispose();audio=null;}
                    preview.Text=playLabel;
                };
                bool updating=false;
                Action refresh=()=>{
                    if(updating)return;
                    endPreview();
                    int audible=0;
                    for(int i=0;i<count;i++){
                        bool hear=draft.IsAudible(i);
                        if(hear)audible++;
                        Color color=palette.Tracks[draft.Kinds[i]];
                        labels[i].ForeColor=hear?color:palette.Muted;
                        faders[i].Audible=hear;faders[i].Invalidate();
                        foreach(CheckBox box in new[]{mutes[i],solos[i]}){
                            Color active=box==solos[i]?color:palette.Ink;
                            box.BackColor=box.Checked?active:palette.Button;
                            box.ForeColor=box.Checked?Palette.TextOn(active):palette.Ink;
                            box.FlatAppearance.CheckedBackColor=active;
                            box.FlatAppearance.MouseOverBackColor=Palette.Mix(box.BackColor,box.ForeColor,10);
                        }
                    }
                    header.Text=kit?"鼓组原声   ·   "+audible+" / 4 路    镲片含踩镲，音量推子右键复位。回主窗按 F9 对照。":"可听轨道  "+audible+" / "+count+"       右键推子回到 0 dB，−60 dB 关闭输出";
                    clear.Enabled=draft.Solo.Contains(true);
                };
                for(int i=0;i<count;i++){
                    int index=i;
                    var strip=new Panel{Size=new Size(665,50),Margin=new Padding(1,3,1,3),
                        BackColor=!kit && i==grid.Track?Palette.Mix(palette.Paper,palette.Accent,7):palette.Paper};
                    rows.Controls.Add(strip);
                    labels[i]=new Label{Text=draft.Names[i]+(kit?(song.DrumKit.Levels[i]<-28?" · 较弱":""):(draft.FromRecording(i)?" · 原声":"")),AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,Bounds=new Rectangle(12,8,138,34)};
                    tip.SetToolTip(labels[i],kit?draft.Names[i]+" · 相对整轨 "+song.DrumKit.Levels[i]+" dB，微弱部分可能为串音":draft.Names[i]);
                    gains[i]=new NumericUpDown{Bounds=new Rectangle(533,12,67,28),Minimum=-60,Maximum=6,Value=draft.GainDb[i],
                        TextAlign=HorizontalAlignment.Right,AccessibleName=draft.Names[i]+" 音量 dB"};
                    faders[i]=new GainFader(gains[i],palette,palette.Tracks[draft.Kinds[i]]){Bounds=new Rectangle(158,2,234,46)};
                    tip.SetToolTip(faders[i],"拖动调节音量，右键复位");
                    mutes[i]=MixerSwitch("静音",draft.Names[i],draft.Mute[i],400);
                    solos[i]=MixerSwitch("独奏",draft.Names[i],draft.Solo[i],464);
                    strip.Controls.AddRange(new Control[]{labels[i],gains[i],faders[i],mutes[i],solos[i],
                        new Label{Text="dB",TextAlign=ContentAlignment.MiddleLeft,Bounds=new Rectangle(607,8,44,34)}});
                    gains[i].ValueChanged+=(s,e)=>{draft.GainDb[index]=(int)gains[index].Value;refresh();};
                    mutes[i].CheckedChanged+=(s,e)=>{draft.Mute[index]=mutes[index].Checked;refresh();};
                    solos[i].CheckedChanged+=(s,e)=>{draft.Solo[index]=solos[index].Checked;refresh();};
                }
                clear.Click+=(s,e)=>{updating=true;foreach(var choice in solos)choice.Checked=false;updating=false;refresh();};
                reset.Click+=(s,e)=>{
                    updating=true;
                    for(int i=0;i<count;i++){gains[i].Value=0;mutes[i].Checked=solos[i].Checked=false;}
                    updating=false;refresh();
                };
                preview.Click+=async (s,e)=>{
                    if(listening!=null){endPreview();return;}
                    var part=Score.Decode(draft.Encode());
                    part.StemStartBar=start;
                    part.Bars=span;part.Notes.RemoveAll(n=>n.Step/16<start || n.Step/16>=start+span);
                    foreach(var n in part.Notes)n.Step-=start*16;
                    if(!part.Notes.Any(n=>part.IsAudible(n.Track)) && !Enumerable.Range(0,count).Any(t=>part.IsAudible(t) && part.FromRecording(t))){
                        header.Text="当前片段没有可听音符，请检查独奏和静音。";return;
                    }
                    int request=++generationId;preview.Enabled=false;preview.Text="准备试听…";
                    try{
                        byte[] wave=await Task.Run(()=>Audio.Render(part));
                        if(request!=generationId || dialog.IsDisposed)return;
                        audio=new MemoryStream(wave,false);listening=new SoundPlayer(audio);
                        listening.Load();listening.PlayLooping();preview.Text="■ 停止试听";
                    }catch(Exception ex){
                        if(request==generationId && !dialog.IsDisposed){endPreview();Error(ex);}
                    }finally{if(!dialog.IsDisposed)preview.Enabled=true;}
                };
                float scale=DeviceDpi/96f;
                if(DeviceDpi!=96){
                    foreach(Control child in dialog.Controls)child.Scale(new SizeF(scale,scale));
                }
                dialog.Shown+=(s,e)=>{refresh();rows.ScrollControlIntoView(labels[kit?0:grid.Track].Parent);};
                dialog.FormClosed+=(s,e)=>endPreview();
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                if(kit){
                    var bus=song.DrumKit;
                    if(bus.GainDb.SequenceEqual(draft.GainDb) && bus.Mute.SequenceEqual(draft.Mute) &&
                       bus.Solo.SequenceEqual(draft.Solo) && song.FromRecording(bus.Track))return;
                    Mark();bus.GainDb=draft.GainDb;bus.Mute=draft.Mute;bus.Solo=draft.Solo;
                    song.UseStem[bus.Track]=true;Sync();
                    Status(bus.Active?"已应用鼓件混音 · F9 听原始鼓组":"鼓件已复位 · 播放原始鼓组");return;
                }
                if(song.GainDb.SequenceEqual(draft.GainDb) && song.Mute.SequenceEqual(draft.Mute) && song.Solo.SequenceEqual(draft.Solo))return;
                Mark();song.GainDb=draft.GainDb;song.Mute=draft.Mute;song.Solo=draft.Solo;
                Sync();Status("混音已应用");
            }
        }
        static CheckBox MixerSwitch(string title,string name,bool selected,int left){
            return new CheckBox{Text=title,AccessibleName=name+" "+title,Appearance=Appearance.Button,
                FlatStyle=FlatStyle.Flat,FlatAppearance={BorderSize=0},TextAlign=ContentAlignment.MiddleCenter,
                Bounds=new Rectangle(left,10,58,30),Checked=selected,Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
        }
    }
}
