using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RiffDesk {
    sealed class Arrangement : Control {
        public Score Song;
        public int Track,Bar,Revision;
        public int Auditioning=-1;
        public Action<int,int> AuditionTrack;
        public Action StopAudition;
        public Action<int,int> CopyPart,PastePart,ClearPart;
        public Func<int,bool> CanPaste;
        public int VisibleBars {get; private set;}
        Score indexedSong;
        int indexedRevision=-1;
        ILookup<long,Hit> indexedNotes;
        readonly HScrollBar timeline=new HScrollBar();
        readonly VScrollBar trackList=new VScrollBar();
        Score shown;int activeBar=-1,activeTrack=-1;
        int lanes=5;
        protected override void OnResize(EventArgs e){base.OnResize(e);if(Song!=null)UpdateViewport();}
        public void UpdateViewport(){
            if(Song==null)return;
            int old=lanes;
            int room=Height-Header-(Song.Bars>VisibleBars?timeline.Height:0)-3;
            lanes=Math.Max(1,Math.Min(Math.Max(3,Song.Kinds.Length),Math.Min(8,room/Math.Max(Font.Height+3,LogicalToDeviceUnits(18)))));
            timeline.Minimum=trackList.Minimum=0;
            timeline.Maximum=Math.Max(VisibleBars,Song.Bars)-1;trackList.Maximum=Math.Max(lanes,Song.Kinds.Length)-1;
            timeline.LargeChange=VisibleBars;trackList.LargeChange=lanes;trackList.Value=Math.Min(trackList.Value,Math.Max(0,Song.Kinds.Length-lanes));
            timeline.Value=Math.Min(timeline.Value,Math.Max(0,Song.Bars-VisibleBars));
            trackList.Visible=Song.Kinds.Length>lanes;timeline.Visible=Song.Bars>VisibleBars;
            if(activeBar!=Bar || shown!=Song)Reveal(timeline,Bar,VisibleBars);
            if(activeTrack!=Track || shown!=Song || old!=lanes)Reveal(trackList,Track,lanes);
            activeBar=Bar;activeTrack=Track;shown=Song;Invalidate();
        }
        static void Reveal(ScrollBar control,int index,int count){
            if(index<control.Value)control.Value=Math.Max(0,index);
            else if(index>=control.Value+count)control.Value=Math.Max(0,index-count+1);
        }
        void ScrollBy(ScrollBar control,int offset){
            control.Value=Math.Max(0,Math.Min(control.Maximum-control.LargeChange+1,control.Value+offset));
        }
        protected override void OnMouseWheel(MouseEventArgs e){
            if(Song!=null && (ModifierKeys&Keys.Control)!=0){
                double fraction=Math.Max(0,Math.Min(.999,(e.X-LabelWidth)/(double)Math.Max(1,Cell*VisibleBars)));
                SetZoom(e.Delta>0?Math.Max(4,VisibleBars/2):Math.Min(32,VisibleBars*2),fraction);
            }else if(Song!=null)ScrollBy((ModifierKeys&Keys.Shift)!=0? (ScrollBar)trackList:timeline,-Math.Sign(e.Delta));
            base.OnMouseWheel(e);
        }
        public void SetZoom(int bars){
            double position=Bar>=First && Bar<First+VisibleBars?(Bar-First+.5)/VisibleBars:.5;
            SetZoom(bars,position);
        }
        void SetZoom(int bars,double position){
            if(bars!=4 && bars!=8 && bars!=16 && bars!=32)throw new ArgumentOutOfRangeException("bars");
            if(VisibleBars==bars)return;
            int anchor=First+(int)(position*VisibleBars);
            VisibleBars=bars;UpdateViewport();
            if(Song!=null)timeline.Value=Math.Max(0,Math.Min(Math.Max(0,Song.Bars-bars),anchor-(int)(position*bars)));
            Invalidate();
        }
        public Action<int,int> Navigate;
        public Action<int> ToggleMute;
        public Action Duplicate,Append,PlayHere;
        int dragStart,dragFirst;bool dragging;
        int LabelWidth {get{return LogicalToDeviceUnits(150);}}
        int Header {get{return LogicalToDeviceUnits(24);}}
        public Palette Colors=Palette.Default();
        public Arrangement(){
            DoubleBuffered=true;Dock=DockStyle.Fill;Margin=new Padding(0,3,0,5);BackColor=Color.FromArgb(34,27,47);ForeColor=Color.WhiteSmoke;
            timeline.Dock=DockStyle.Bottom;trackList.Dock=DockStyle.Right;Controls.Add(trackList);Controls.Add(timeline);
            timeline.ValueChanged+=(s,e)=>Invalidate();trackList.ValueChanged+=(s,e)=>Invalidate();
            VisibleBars=8;AccessibleName="多轨小节总览";AccessibleDescription="Ctrl 加滚轮缩放，右键试听单轨";Cursor=Cursors.Hand;
        }
        int playStep=-1;
        public void SetPlayStep(int step){if(playStep!=step){playStep=step;Invalidate();}}
        int First {get{return timeline.Value;}}
        float Cell {get{return (Width-LabelWidth-8-(trackList.Visible?trackList.Width:0))/(float)VisibleBars;}}
        int ScrollHeight {get{return timeline.Visible?timeline.Height:0;}}
        float Lane {get{return (Height-Header-ScrollHeight-3)/(float)lanes;}}
        void Caption(Graphics g,string text,Rectangle r,Color color){
            TextRenderer.DrawText(g,text,Font,r,color,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
        }
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);if(Song==null||Lane<4||Cell<2)return;
            var g=e.Graphics;Caption(g,"◀",new Rectangle(LogicalToDeviceUnits(8),0,LogicalToDeviceUnits(25),Header),First>0?Colors.Accent:Colors.Muted);
            Caption(g,(First+1)+" – "+Math.Min(First+VisibleBars,Song.Bars),new Rectangle(LogicalToDeviceUnits(35),0,LogicalToDeviceUnits(84),Header),Colors.Accent);
            Caption(g,"▶",new Rectangle(LogicalToDeviceUnits(119),0,LogicalToDeviceUnits(28),Header),First+VisibleBars<Song.Bars?Colors.Accent:Colors.Muted);
            if(indexedSong!=Song || indexedRevision!=Revision){
                indexedNotes=Song.Notes.ToLookup(n=>NoteGroup(n.Track,n.Step/16));
                indexedSong=Song;indexedRevision=Revision;
            }
            int stride=Cell>=LogicalToDeviceUnits(38)?1:Cell>=LogicalToDeviceUnits(20)?2:4;
            for(int b=First;b<Math.Min(First+VisibleBars,Song.Bars);b++){
                int x=LabelWidth+(int)(Cell*(b-First));
                if(b==Bar)using(var fill=new SolidBrush(Colors.Accent))g.FillRectangle(fill,x,1,(int)Cell-3,Header-3);
                if(b%stride==0 || b==Bar)Caption(g,(b+1).ToString(),new Rectangle(x+1,0,(int)Cell*stride-1,Header),b==Bar?Colors.OnAccent:Colors.Muted);
            }
            for(int t=trackList.Value;t<Math.Min(Song.Kinds.Length,trackList.Value+lanes);t++){
                bool audible=Auditioning>=0?t==Auditioning:Song.IsAudible(t);
                var color=audible?Colors.Tracks[Song.Kinds[t]]:Colors.Muted;int y=Header+(int)((t-trackList.Value)*Lane);
                var label=new Rectangle(0,y,LabelWidth-4,(int)Lane-2);
                using(var fill=new SolidBrush(t==Track?Colors.Button:Colors.Panel))g.FillRectangle(fill,label);
                using(var strip=new SolidBrush(color))g.FillRectangle(strip,0,y,4,label.Height);
                Caption(g,Song.Names[t],new Rectangle(LogicalToDeviceUnits(12),y,LogicalToDeviceUnits(88),label.Height),Colors.Ink);
                Caption(g,Auditioning==t?"独听":!audible?"静音":Song.Solo[t]?"独奏":Song.FromRecording(t)?"原声":"●",new Rectangle(LogicalToDeviceUnits(104),y,LogicalToDeviceUnits(40),label.Height),color);
                for(int b=First;b<First+VisibleBars;b++){
                    int x=LabelWidth+(int)(Cell*(b-First));var box=new Rectangle(x,y,(int)Cell-3,(int)Lane-2);
                    var notes=indexedNotes[NoteGroup(t,b)];
                    if(b<Song.Bars){
                        Color surface=notes.Any()?Palette.Mix(Colors.Paper,color,24):
                            Palette.Mix(Colors.Paper,t==Track?Colors.Accent:Colors.Ink,t==Track?9:4);
                        using(var block=StudioButton.Outline(box,LogicalToDeviceUnits(4)))
                        using(var fill=new SolidBrush(surface))g.FillPath(fill,block);
                    }
                    using(var edge=new Pen(Palette.Mix(Colors.Paper,Colors.Ink,12))){
                        g.DrawLine(edge,x,y,x,box.Bottom);
                        g.DrawLine(edge,x,box.Bottom+1,box.Right,box.Bottom+1);
                    }
                    if(b==Song.Bars && t==Track)Caption(g,"＋",new Rectangle(x+6,y,box.Width-10,box.Height),Colors.Muted);
                    if(b<Song.Bars && Song.FromRecording(t) && !notes.Any()){
                        int w=Math.Max(1,box.Width-4),mid=y+box.Height/2;
                        using(var pen=new Pen(color))for(int i=0;i<w;i++){
                            int peak=Song.Peak(t,b+i/(double)w,b+(i+1)/(double)w);
                            int size=peak*Math.Max(1,box.Height-4)/200;
                            if(peak>0)g.DrawLine(pen,x+2+i,mid-size,x+2+i,mid+Math.Max(1,size));
                        }
                    }else if(notes.Any()){
                        int min=notes.Min(n=>Pitch(n)),max=notes.Max(n=>Pitch(n));
                        using(var pen=new Pen(color,2))foreach(var n in notes){
                            float nx=x+3+(n.Step%16)*(box.Width-6)/16f;
                            float ny=y+box.Height-4-(Pitch(n)-min)*(box.Height-8f)/Math.Max(1,max-min);
                            g.DrawLine(pen,nx,ny,Math.Min(box.Right-2,nx+Math.Max(2,n.Length*(box.Width-6)/16f-1)),ny);
                        }
                    }
                    if(b==Bar && t==Track)using(var block=StudioButton.Outline(box,LogicalToDeviceUnits(4)))using(var line=new Pen(Colors.Accent,2))g.DrawPath(line,block);
                }
            }
            if(playStep>=First*16 && playStep<16*(First+VisibleBars)){
                float px=LabelWidth+(playStep/16f-First)*Cell;
                using(var needle=new Pen(Colors.Accent,LogicalToDeviceUnits(2)))g.DrawLine(needle,px,Header-2,px,Height-ScrollHeight);
            }
        }
        static long NoteGroup(int track,int bar){return ((long)track<<32) | (uint)bar;}
        void ShowMenu(Point point,int track,int bar){
            var menu=new ContextMenuStrip();
            if(track>=0){
                if(track==Auditioning)menu.Items.Add("停止单轨试听",null,(s,a)=>StopAudition());
                else menu.Items.Add("从这里独听 · "+Song.Names[track],null,(s,a)=>AuditionTrack(track,bar));
                menu.Items.Add("从这里播放全部轨道",null,(s,a)=>{Navigate(track,bar);PlayHere();});
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("复制本轨这一小节",null,(s,a)=>CopyPart(track,bar));
                menu.Items.Add("粘贴并替换本轨这一小节",null,(s,a)=>PastePart(track,bar)).Enabled=CanPaste(track);
                menu.Items.Add("清空本轨这一小节",null,(s,a)=>ClearPart(track,bar));
                menu.Items.Add("复制整个小节到后面",null,(s,a)=>{Navigate(track,bar);Duplicate();});
                menu.Items.Add(new ToolStripSeparator());
            }
            var zoom=new ToolStripMenuItem("总览缩放");menu.Items.Add(zoom);
            foreach(int count in new[]{4,8,16,32}){
                int size=count;
                zoom.DropDownItems.Add(new ToolStripMenuItem(size+" 小节",null,(s,a)=>SetZoom(size)){Checked=size==VisibleBars});
            }
            menu.Closed+=(s,a)=>menu.Dispose();menu.Show(this,point);
        }
        int Pitch(Hit n){int kind=Song.Kinds[n.Track];return kind==2?5-n.Row:Song.Tuning(kind)[n.Row]+n.Fret;}
        protected override void OnMouseMove(MouseEventArgs e){
            base.OnMouseMove(e);if(!dragging || Cell<1)return;
            timeline.Value=Math.Max(0,Math.Min(timeline.Maximum-timeline.LargeChange+1,dragFirst+(int)Math.Round((dragStart-e.X)/Cell)));
        }
        protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);if(!Capture)dragging=false;}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);dragging=false;Capture=false;}
        protected override void OnMouseDown(MouseEventArgs e){
            base.OnMouseDown(e);if(Song==null||Lane<=0||Cell<=0)return;
            if(e.Y<Header && e.X>=LabelWidth && e.Button==MouseButtons.Left){dragStart=e.X;dragFirst=First;dragging=true;Capture=true;return;}
            if(e.Y<Header){
                if(e.Button==MouseButtons.Right)ShowMenu(e.Location,-1,-1);
                else if(e.X<LogicalToDeviceUnits(36) && First>0)ScrollBy(timeline,-1);
                else if(e.X>=LogicalToDeviceUnits(110) && e.X<LabelWidth && First+VisibleBars<Song.Bars)ScrollBy(timeline,1);
                return;
            }
            int t=trackList.Value+(int)((e.Y-Header)/Lane);if(t<0||t>=Song.Kinds.Length || e.Y>=Height-ScrollHeight)return;
            if(e.X>=LogicalToDeviceUnits(103) && e.X<LabelWidth && e.Button==MouseButtons.Left){ToggleMute(t);return;}
            int b=e.X<LabelWidth?Bar:First+(int)((e.X-LabelWidth)/Cell);
            if(b==Song.Bars && e.Button==MouseButtons.Left){Append();if(Song.Bars>b)Navigate(t,b);return;}
            if(b<0||b>=Song.Bars)return;
            if(e.Button==MouseButtons.Right)ShowMenu(e.Location,t,b);
            else if(e.Button==MouseButtons.Left)Navigate(t,b);
        }
    }
}
