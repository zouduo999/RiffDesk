using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RiffDesk {
    sealed class StudioButton : Button {
        bool over,down;
        public StudioButton(string caption){
            Text=caption;AutoSize=true;MinimumSize=new Size(56,30);
            Margin=new Padding(2,3,2,3);Padding=new Padding(5,0,5,0);
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;
            SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);
        }
        public static GraphicsPath Outline(RectangleF r,float radius){
            var shape=new GraphicsPath();float d=Math.Min(Math.Min(r.Width,r.Height),radius*2);
            if(d<=1){shape.AddRectangle(r);return shape;}
            shape.AddArc(r.X,r.Y,d,d,180,90);shape.AddArc(r.Right-d,r.Y,d,d,270,90);
            shape.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);shape.AddArc(r.X,r.Bottom-d,d,d,90,90);shape.CloseFigure();return shape;
        }
        protected override void OnMouseEnter(EventArgs e){over=true;base.OnMouseEnter(e);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){over=down=false;base.OnMouseLeave(e);Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){down=true;base.OnMouseDown(e);Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){down=false;base.OnMouseUp(e);Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.Clear(Parent==null?SystemColors.Control:Parent.BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
            var color=down?FlatAppearance.MouseDownBackColor:over?FlatAppearance.MouseOverBackColor:BackColor;
            if(color.IsEmpty)color=BackColor;
            using(var path=Outline(new RectangleF(1,1,Width-2,Height-2),6))
            using(var b=new SolidBrush(color))g.FillPath(b,path);
            TextRenderer.DrawText(g,Text,Font,ClientRectangle,Enabled?ForeColor:SystemColors.GrayText,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-4,-4),ForeColor,color);
        }
    }

    sealed partial class Studio {
        readonly TableLayoutPanel shell=new TableLayoutPanel(),editor=new TableLayoutPanel();
        readonly FlowLayoutPanel inspector=new FlowLayoutPanel();
        readonly Label editTitle=new Label();
        readonly Control[] pitchFields=new Control[2];
        readonly SongOverview overview=new SongOverview();
        readonly StudioButton focusButton=new StudioButton("专注写谱");
        bool focusScore;
        Panel arrangementPanel;
        FlowLayoutPanel transport,arrangeHeading,editHeading;
        static FlowLayoutPanel Ribbon(){
            return new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty,Padding=Padding.Empty};
        }
        void Section(FlowLayoutPanel host,string title){
            var label=new Label{Text=title,Width=170,Height=27,TextAlign=ContentAlignment.MiddleLeft,
                Font=new Font(Font,FontStyle.Bold),Margin=new Padding(1,9,0,2)};
            host.Controls.Add(label);
        }
        Control InspectorField(FlowLayoutPanel host,string title,Control input){
            var row=new Panel{Size=new Size(183,32),Margin=Padding.Empty};
            row.Controls.Add(new Label{Text=title,Bounds=new Rectangle(0,0,61,29),TextAlign=ContentAlignment.MiddleLeft});
            input.Location=new Point(63,3);input.Width=116;input.AccessibleName=title;
            var combo=input as ComboBox;if(combo!=null){combo.DropDownStyle=ComboBoxStyle.DropDownList;StyleSelector(combo);}
            row.Controls.Add(input);host.Controls.Add(row);return row;
        }
        Control NumberField(string label,NumericUpDown control,int min,int max,int value){
            control.Minimum=min;control.Maximum=max;control.Value=value;control.BorderStyle=BorderStyle.FixedSingle;
            return InspectorField(inspector,label,control);
        }
        static void StyleSelector(ComboBox box){
            box.FlatStyle=FlatStyle.Flat;box.DrawMode=DrawMode.OwnerDrawFixed;box.ItemHeight=21;
            box.DrawItem+=(s,e)=>{
                if(e.Index<0)return;
                bool selected=(e.State&DrawItemState.Selected)!=0 && (e.State&DrawItemState.ComboBoxEdit)==0;
                var bg=selected?SystemColors.Highlight:box.BackColor;
                using(var brush=new SolidBrush(bg))e.Graphics.FillRectangle(brush,e.Bounds);
                var bounds=e.Bounds;bounds.X+=4;bounds.Width-=4;
                TextRenderer.DrawText(e.Graphics,box.GetItemText(box.Items[e.Index]),box.Font,bounds,
                    selected?SystemColors.HighlightText:box.ForeColor,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
                e.DrawFocusRectangle();
            };
        }
        void BuildWorkspace(){
            shell.Dock=DockStyle.Fill;shell.ColumnCount=2;shell.RowCount=3;shell.Margin=Padding.Empty;
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,214));shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute,48));shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));shell.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
            Controls.Add(shell);stage.Dock=DockStyle.Top;stage.Height=60;Controls.Add(stage);
            transport=Ribbon();transport.Padding=new Padding(14,5,0,0);shell.Controls.Add(transport,0,0);shell.SetColumnSpan(transport,2);
            var file=new StudioButton("工程  ▾");transport.Controls.Add(file);
            var menu=new ContextMenuStrip();
            MenuItem(menu,"查找命令…    Ctrl+K",FindCommand);menu.Items.Add(new ToolStripSeparator());
            MenuItem(menu,"新建工程",()=>NewSong(false));MenuItem(menu,"打开工程…",Open);MenuItem(menu,"保存",()=>Save(false));MenuItem(menu,"另存为…",()=>Save(true));
            MenuItem(menu,"自动保存与历史版本…",()=>ShowDrafts(false));
            menu.Items.Add(new ToolStripSeparator());MenuItem(menu,"导入 WAV 录音…    Ctrl+Shift+W",ChooseWaves);MenuItem(menu,"音频分轨与扒谱…    Ctrl+I",ChooseTranscription);
            MenuItem(menu,"吉他与贝斯调弦…    Ctrl+U",TuneStrings);
            MenuItem(menu,"从分轨生成谱面…    Ctrl+Shift+I",ScoreFromStems);
            MenuItem(menu,"校准节拍…    Ctrl+Shift+B",CalibrateBeat);
            MenuItem(menu,"导出多轨乐谱 · MusicXML…",ExportBandScore);
            MenuItem(menu,"导出多轨 MIDI…    Ctrl + M",ExportBandMidi);
            MenuItem(menu,"导出鼓谱 MIDI…    Ctrl + Shift + M",ExportDrumMidi);
            MenuItem(menu,"混音台    F3",OpenMixer);MenuItem(menu,"示例乐段",()=>NewSong(true));MenuItem(menu,"导出音频与乐谱…    Ctrl+E",Export);MenuItem(menu,"切换深色 / 浅色",Look);
            file.ContextMenuStrip=menu;file.Click+=(s,e)=>menu.Show(file,new Point(0,file.Height));
            Btn(transport,"保存",()=>Save(false));var saveShortcut=transport.Controls[transport.Controls.Count-1];Btn(transport,"撤销",Undo);Divider(transport);
            transportPlay.Click+=(s,e)=>Play();transport.Controls.Add(transportPlay);Btn(transport,"■ 停止",StopTransport);Check(transport,loop,"循环");
            Num(transport,"BPM",bpm,40,280,120);Num(transport,"小节",bar,1,1,1);Divider(transport);
            Btn(transport,"回到开头",Rewind);Btn(transport,"导入 WAV",ChooseWaves);var wavesShortcut=transport.Controls[transport.Controls.Count-1];Btn(transport,"导出…",Export);
            transport.Resize+=(s,e)=>{
                bool compact=transport.ClientSize.Width<LogicalToDeviceUnits(995);
                saveShortcut.Visible=!compact;wavesShortcut.Visible=transport.ClientSize.Width>=LogicalToDeviceUnits(1070);
                transport.Padding=new Padding(compact?4:14,5,0,0);
                bpm.Width=bar.Width=LogicalToDeviceUnits(compact?46:62);
                foreach(Control c in transport.Controls){
                    if(c is StudioButton)c.Padding=new Padding(compact?0:5,0,compact?0:5,0);
                    else if(c.GetType()==typeof(Panel))c.Margin=new Padding(compact?3:9,8,compact?3:9,2);
                }
            };

            inspector.FlowDirection=FlowDirection.TopDown;inspector.WrapContents=false;inspector.AutoScroll=true;
            inspector.Padding=new Padding(13,4,0,12);inspector.Dock=DockStyle.Fill;inspector.Margin=Padding.Empty;shell.Controls.Add(inspector,0,1);
            Section(inspector,"轨道设置");InspectorField(inspector,"轨道",track);track.Items.AddRange(Score.Tracks);track.SelectedIndex=0;
            InspectorField(inspector,"音色",tone);tone.Items.AddRange(Score.Tones[0]);tone.SelectedIndex=0;
            mute.Text="静音本轨";mute.AutoSize=true;mute.Margin=new Padding(63,1,0,4);inspector.Controls.Add(mute);
            var sources=Ribbon();sources.Size=new Size(180,36);sources.Dock=DockStyle.None;inspector.Controls.Add(sources);
            Btn(sources,"音源…",SourceMenu);Btn(sources,"创作助手",Assist);
            Section(inspector,"音符参数");
            NumberField("品位",fret,0,24,0);NumberField("时值(格)",length,1,16,1);NumberField("力度",velocity,1,100,85);
            pitchFields[0]=NumberField("起始八度",octave,0,6,3);pitchFields[1]=InspectorField(inspector,"记号",sign);sign.Items.AddRange(new[]{"本位","升 ♯"});sign.SelectedIndex=0;
            extra=new FlowLayoutPanel{FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=Padding.Empty};
            inspector.Controls.Add(extra);Section(extra,"人声");InspectorField(extra,"歌词",lyric);lyric.Text="啊";lyric.MaxLength=24;
            InspectorField(extra,"唱法",feel);feel.Items.AddRange(feelings);feel.SelectedIndex=0;
            Btn(extra,"参考人声 WAV",Reference);Btn(extra,"清除参考",ClearReference);

            editor.ColumnCount=1;editor.RowCount=5;editor.Dock=DockStyle.Fill;editor.Padding=new Padding(16,0,16,0);editor.Margin=Padding.Empty;
            foreach(int height in new[]{46,170,51,0,30})editor.RowStyles.Add(height==0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,height));
            editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));shell.Controls.Add(editor,1,1);
            editor.Resize+=(s,e)=>ResizeArrangement();
            grid.SeekWave=b=>SeekTo(b*16);
            arrangeHeading=Ribbon();editor.Controls.Add(arrangeHeading,0,0);HeaderLabel(arrangeHeading,new Label(),"编曲总览");
            Btn(arrangeHeading,"分轨 / 扒谱",ChooseTranscription);
            Btn(arrangeHeading,"混音台",OpenMixer);Btn(arrangeHeading,"＋ 乐器",AddInstrument);
            Btn(arrangeHeading,"＋ 小节",AddBar);
            var bars=new StudioButton("更多  ▾");arrangeHeading.Controls.Add(bars);var actions=new ContextMenuStrip();
            MenuItem(actions,"音符奏法与鼓点双击    Ctrl + T",NoteDetails);
            MenuItem(actions,"复制小节",DuplicateBar);MenuItem(actions,"扩展至…",ExtendBars);bars.ContextMenuStrip=actions;bars.Click+=(s,e)=>actions.Show(bars,new Point(0,bars.Height));
            MenuItem(actions,"对照原曲 · 从当前小节试听    F8",PlayReference);
            var compare=new ContextMenuStrip();
            MenuItem(compare,"分轨净听 / 原分轨    Ctrl + Shift + L",ToggleClarity);
            MenuItem(compare,"从原分轨重新净听…",RebuildClarity);
            MenuItem(compare,"原声循环校谱与慢放    Ctrl + R",PracticePanel);
            MenuItem(compare,"重听循环选段    Ctrl + Shift + R",RepeatPractice);
            MenuItem(compare,"交换选段声部    Ctrl + J",SwapParts);
            MenuItem(compare,"鼓谱校对与半速复听    Ctrl + Shift + G",ReviewDrums);
            MenuItem(compare,"拆分鼓组与鼓件混音    F2",DrumPanel);
            MenuItem(compare,"打开鼓件 WAV 文件夹",OpenDrumFiles);
            MenuItem(compare,"本拍三连音 / 还原    Ctrl + Shift + 3",ToggleDrumTriplet);
            MenuItem(compare,"复核三连音与变速    Ctrl + Shift + T",NextRhythmHint);
            MenuItem(compare,"定位三十二分双击    Shift + F4",NextDouble);
            MenuItem(compare,"吉他校谱与指法    Ctrl + G",ReviewGuitar);
            MenuItem(compare,"人声校谱与复听    Ctrl + Shift + V",ReviewVocal);
            MenuItem(compare,"复核吉他大跨度和弦    F4",NextStretch);
            MenuItem(compare,"从这里独听本轨    F5",PlayScoreClip);
            MenuItem(compare,"全部使用分轨原声",AllRecordings);
            MenuItem(compare,"从这里跟原曲播放    Shift + F8",FollowOriginal);
            MenuItem(compare,"试听四小节分轨    F9",PlayStem);
            MenuItem(compare,"对照原曲    F8",PlayReference);
            MenuItem(compare,"定位下一处人声重叠    F7",NextVocalOverlap);
            MenuItem(compare,"同一小节换人试听    Shift + F9",NextVoice);
            MenuItem(compare,"打开分轨 WAV 文件夹",OpenStems);
            MenuItem(compare,"查看分轨结果",ShowStems);
            MenuItem(compare,"从分轨生成谱面    Ctrl + Shift + I",ScoreFromStems);
            MenuItem(compare,"校准节拍    Ctrl + Shift + B",CalibrateBeat);
            referenceButton.ContextMenuStrip=compare;
            referenceButton.Click+=(s,e)=>compare.Show(referenceButton,new Point(0,referenceButton.Height));arrangeHeading.Controls.Add(referenceButton);
            foreach(Control child in arrangeHeading.Controls){
                if(child is StudioButton){
                    child.Padding=Padding.Empty;((StudioButton)child).AutoSizeMode=AutoSizeMode.GrowAndShrink;
                    child.MinimumSize=new Size(62,32);child.Margin=new Padding(2,3,2,3);
                }
            }
            arrangementPanel=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
            arrangementPanel.Controls.Add(arrange);overview.Dock=DockStyle.Bottom;overview.Height=18;
            overview.Choose=b=>SeekTo(b*16);
            arrangementPanel.Controls.Add(overview);editor.Controls.Add(arrangementPanel,0,1);arrange.Navigate=(t,b)=>{track.SelectedIndex=t;SeekTo(b*16);};
            arrange.AuditionTrack=(t,b)=>{track.SelectedIndex=t;PlayFrom(b,t);};
            arrange.StopAudition=Stop;
            arrange.CopyPart=CopyTrackBar;arrange.ClearPart=ClearTrackBar;arrange.PastePart=PasteTrackBar;
            arrange.CanPaste=CanPasteTrack;
            arrange.ToggleMute=t=>{Mark();song.Mute[t]=!song.Mute[t];Sync();};arrange.Append=AddBar;arrange.Duplicate=DuplicateBar;arrange.PlayHere=()=>PlayFrom(grid.Bar);
            editHeading=Ribbon();editor.Controls.Add(editHeading,0,2);HeaderLabel(editHeading,editTitle,"谱面");
            editTitle.AutoSize=false;editTitle.Size=new Size(178,30);editTitle.AutoEllipsis=true;
            notation.AccessibleName="谱面";notation.Width=85;notation.DropDownStyle=ComboBoxStyle.DropDownList;StyleSelector(notation);notation.Margin=new Padding(3,7,10,0);editHeading.Controls.Add(notation);
            phraseButton=new StudioButton("连写 TAB…");phraseButton.Click+=(s,e)=>TypePhrase();editHeading.Controls.Add(phraseButton);
            reviewButton.Click+=(s,e)=>{if(grid.Kind==2)ReviewDrums();else if(grid.Kind==4)ReviewVocal();else ReviewGuitar();};editHeading.Controls.Add(reviewButton);
            drumButton.Click+=(s,e)=>DrumPanel();editHeading.Controls.Add(drumButton);
            scoreButton.Click+=(s,e)=>ScoreFromStems();editHeading.Controls.Add(scoreButton);
            focusButton.Click+=(s,e)=>SetFocusScore(!focusScore);editHeading.Controls.Add(focusButton);
            grid.Dock=DockStyle.Fill;grid.Margin=Padding.Empty;grid.Song=song;grid.Edit=Edit;grid.TypedFret=CommitTypedFret;
            grid.Details=NoteDetails;grid.Inspect=InspectNote;grid.MoveHit=MoveNote;
            editor.Controls.Add(grid,0,3);WireNotation();
            helpStrip=Ribbon();editor.Controls.Add(helpStrip,0,4);hint=Caption(helpStrip,"");hint.Margin=new Padding(0,5,0,0);
            info.Dock=DockStyle.Fill;info.TextAlign=ContentAlignment.MiddleLeft;info.Margin=new Padding(14,0,0,0);shell.Controls.Add(info,0,2);shell.SetColumnSpan(info,2);
        }
        void ResizeArrangement(){
            if(focusScore || editor.RowStyles.Count<2)return;
            bool audio=song.StemFiles!=null;
            int reserve=LogicalToDeviceUnits(46+51+30+48+12)+(audio?4:6)*(grid.Font.Height+8);
            int limit=audio?Math.Max(170,55+song.Kinds.Length*25):170;
            editor.RowStyles[1].Height=Math.Max(LogicalToDeviceUnits(112),Math.Min(LogicalToDeviceUnits(limit),editor.ClientSize.Height-reserve));
        }
        void SetFocusScore(bool enabled){
            focusScore=enabled;editor.SuspendLayout();
            arrangeHeading.Visible=arrangementPanel.Visible=!enabled;
            editor.RowStyles[0].Height=enabled?0:LogicalToDeviceUnits(46);
            if(enabled)editor.RowStyles[1].Height=0;else ResizeArrangement();
            focusButton.Text=enabled?"显示总览":"专注写谱";editor.ResumeLayout(true);grid.Focus();
        }
        static void MenuItem(ContextMenuStrip menu,string text,Action action){menu.Items.Add(text,null,(s,e)=>action());}
        void HeaderLabel(FlowLayoutPanel host,Label label,string title){
            host.Padding=new Padding(0,5,0,0);
            label.Text=title;label.Font=new Font(Font.FontFamily,13,FontStyle.Bold);label.AutoSize=true;
            label.TextAlign=ContentAlignment.MiddleLeft;label.Margin=new Padding(0,3,18,2);host.Controls.Add(label);
        }
        static void Divider(FlowLayoutPanel p){p.Controls.Add(new Panel{Width=1,Height=21,Margin=new Padding(9,8,9,2)});}
        void StyleWorkspace(){
            overview.Colors=palette;overview.Invalidate();
            var chrome=Palette.Mix(palette.Paper,palette.Ink,5);shell.BackColor=chrome;editor.BackColor=palette.Paper;
            palette.Style(inspector);inspector.ForeColor=palette.Ink;inspector.BackColor=chrome;extra.BackColor=chrome;
            foreach(Control row in inspector.Controls)row.BackColor=chrome;
            palette.Style(transport);transport.BackColor=chrome;
            foreach(Control child in transport.Controls)if(child.GetType()==typeof(Panel))child.BackColor=palette.Line;
            foreach(var strip in new[]{arrangeHeading,editHeading,helpStrip}){
                palette.Style(strip);strip.BackColor=palette.Paper;
            }
            stage.Colors=palette;stage.Invalidate();
            info.ForeColor=palette.Muted;hint.ForeColor=palette.Muted;editTitle.ForeColor=palette.Accent;
        }
    }
}
