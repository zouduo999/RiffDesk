using System;
using System.Drawing;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Grid : Control {
        public Score Song;
        public int Kind {get{return Song==null?0:Song.Kinds[Track];}}
        public int Track, Bar, PlayStep=-1, Column, Row;
        public Action<int,int,bool> Edit;
        public Action<int> SeekWave;
        public bool WaveMode;
        int WaveOffset {get{return LogicalToDeviceUnits(17);}}
        int WaveWidth {get{return Math.Max(1,Width-2*WaveOffset);}}
        int WaveBar(int x){return Math.Max(0,Math.Min(Song.Bars-1,(x-WaveOffset)*Song.Bars/WaveWidth));}
        void PaintRecording(Graphics g){
            int pad=WaveOffset,w=WaveWidth,center=Height/2,h=Math.Max(2,center-Font.Height-pad);
            var ink=Colors.Tracks[Kind];
            int[] peaks=Song.StemPeaks==null?null:Song.StemPeaks[Track];
            double seconds=240.0/(Song.ReferenceBpm>0?Song.ReferenceBpm:Song.Bpm);
            int first=pad+w*Bar/Song.Bars,last=pad+w*(Bar+1)/Song.Bars;
            using(var shade=new SolidBrush(Color.FromArgb(38,ink)))g.FillRectangle(shade,first,center-h,Math.Max(2,last-first),2*h);
            int stride=Math.Max(1,(int)Math.Ceiling((double)Song.Bars*LogicalToDeviceUnits(55)/w));
            using(var line=new Pen(Color.FromArgb(42,Colors.Muted))){
                for(int i=0;i<Song.Bars;i+=stride){
                    int px=pad+w*i/Song.Bars;
                    g.DrawLine(line,px,center-h,px,center+h);
                    Label(g,(i+1).ToString(),new Rectangle(px-pad,center-h-Font.Height-4,2*pad,Font.Height+2),Colors.Muted);
                }
                g.DrawLine(line,pad,center,pad+w,center);
            }
            if(peaks!=null && Song.SourceDuration>0){
                double factor=peaks.Length/Song.SourceDuration;
                using(var past=new Pen(ink))using(var future=new Pen(Palette.Mix(ink,Colors.Paper,29))){
                    for(int i=0;i<w;i++){
                        double a=factor*(Song.ReferenceOrigin+seconds*Song.Bars*i/w);
                        int lo=Math.Max(0,(int)Math.Floor(a)),hi=Math.Min(peaks.Length,(int)Math.Ceiling(a+factor*seconds*Song.Bars/w)),peak=0;
                        for(int j=lo;j<hi;j++)peak=Math.Max(peak,peaks[j]);
                        int r=peak*h/100;if(r>0)g.DrawLine(i+pad<last?past:future,i+pad,center-r,i+pad,center+r);
                    }
                }
            }
            int x=PlayStep>=0?pad+w*PlayStep/(16*Song.Bars):first;
            using(var line=new Pen(Colors.Ink,2))g.DrawLine(line,x,center-h,x,center+h);
            string display=TimeSpan.FromSeconds(Math.Max(0,Song.ReferenceOrigin+Bar*seconds)).ToString(@"mm\:ss");
            Label(g,display+"  /  "+TimeSpan.FromSeconds(Song.SourceDuration).ToString(@"mm\:ss")+"      ·      F9  听分轨       F8  听原曲",
                new Rectangle(0,center+h+3,Width,Font.Height+4),Colors.Ink);
        }
        public Action<Hit> Inspect;
        public Action<Hit,int,int> MoveHit;
        Hit moving;
        public Action<int,bool> TypedFret;
        string digits="";
        public Action Details;
        public void ClearDigits(){digits="";Invalidate();}
        protected override void OnLostFocus(EventArgs e){ClearDigits();base.OnLostFocus(e);}
        int MarginX {get{return LogicalToDeviceUnits(76);}}
        int TopY {get{return LogicalToDeviceUnits(48);}}
        public Grid() {
            DoubleBuffered=true; TabStop=true; AccessibleName="十六分音符编辑网格"; SetStyle(ControlStyles.Selectable,true);
            BackColor=Color.FromArgb(26,31,38); ForeColor=Color.WhiteSmoke;
        }
        public Palette Colors=Palette.Default();
        Color Accent {get{return Colors.Accent;}}
        float CellW {get{return Math.Max(1,(Width-MarginX-14)/16f);}}
        float CellH {get{return Math.Max(1,Math.Min(LogicalToDeviceUnits(62),(Height-TopY-12)/(float)Score.Rows[Kind].Length));}}
        void Label(Graphics g,string s,Rectangle rect,Color color) {
            TextRenderer.DrawText(g,s,Font,rect,color,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e); if(Song==null) return;
            if(BackgroundImage!=null)using(var wash=new SolidBrush(Color.FromArgb(208,BackColor)))e.Graphics.FillRectangle(wash,ClientRectangle);
            if(WaveMode){PaintRecording(e.Graphics);return;}
            if(ScorePaper){DrawScorePaper(e.Graphics);return;}
            if(View!=0){PaintPitch(e.Graphics);return;}
            var g=e.Graphics;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.None; int rows=Score.Rows[Kind].Length;
            var notes=new Hit[rows,16];
            foreach(var n in Song.Notes) if(n.Track==Track && n.Step/16==Bar) notes[n.Row,n.Step%16]=n;
            var labels=Song.RowLabels(Kind);
            for(int r=0;r<rows;r++) Label(g,labels[r],new Rectangle(0,(int)(TopY+r*CellH),MarginX-4,(int)CellH),Colors.Ink);
            int hoverColumn=-1,hoverRow=-1;
            if(ClientRectangle.Contains(PointToClient(MousePosition))){
                var pt=PointToClient(MousePosition);
                if(pt.X>=MarginX && pt.Y>=TopY){hoverColumn=(int)((pt.X-MarginX)/CellW);hoverRow=(int)((pt.Y-TopY)/CellH);}
            }
            for(int c=0;c<16;c++) {
                int x=(int)(MarginX+c*CellW), w=(int)(MarginX+(c+1)*CellW)-x;
                bool playing=PlayStep==Bar*16+c;
                if(c%4==0)using(var boundary=new Pen(Colors.Line,2))g.DrawLine(boundary,x,TopY-3,x,TopY+rows*CellH);
                if(c%4==0) Label(g,"拍 "+(1+c/4),new Rectangle(x,0,(int)(4*CellW),LogicalToDeviceUnits(22)),Accent);
                Label(g,(1+c%4).ToString(),new Rectangle(x,LogicalToDeviceUnits(23),w,LogicalToDeviceUnits(21)),playing?Accent:Colors.Muted);
                for(int r=0;r<rows;r++) {
                    Rectangle rect=new Rectangle(x+1,(int)(TopY+r*CellH)+1,Math.Max(2,w-2),Math.Max(2,(int)CellH-2));
                    Color cell=c/4%2==0?Colors.Paper:Colors.Alternate;
                    if(playing)cell=Palette.Mix(cell,Accent,20);
                    if(r==hoverRow && c==hoverColumn)cell=Palette.Mix(cell,Accent,18);
                    if(Kind==2){cell=Palette.Mix(cell,Colors.Tracks[2],5);rect.Inflate(-1,-2);}
                    if(BackgroundImage!=null)cell=Color.FromArgb(105,cell);
                    using(var b=new SolidBrush(cell)) g.FillRectangle(b,rect);
                    if(c%4!=0)using(var divider=new Pen(Palette.Mix(Colors.Paper,Colors.Ink,12)))g.DrawLine(divider,x,rect.Top-1,x,rect.Bottom+1);
                    Hit n=notes[r,c];
                    if(n!=null) {
                        int height=Math.Max(4,Math.Min(LogicalToDeviceUnits(29),rect.Height-4));
                        Rectangle inside=new Rectangle(rect.Left+3,rect.Top+(rect.Height-height)/2,Math.Max(3,rect.Width-6),height);
                        using(var shape=StudioButton.Outline(inside,5))using(var b=new SolidBrush(Kind==2?Colors.Tracks[2]:Accent))g.FillPath(b,shape);
                        Label(g,Kind==2?(n.Second>0?"●●":n.Technique==10?">":n.Technique==11?"(●)":"●"):PlayingStyle.Caption(n),new Rectangle(inside.X,rect.Top+(rect.Height-Font.Height-2)/2,inside.Width,Font.Height+2),Palette.TextOn(Kind==2?Colors.Tracks[2]:Accent));
                        if(n.Flagged || n.DrumCheck!=0)using(var flag=new SolidBrush(Palette.TextOn(Accent)))
                            g.FillEllipse(flag,inside.Left+2,inside.Top+2,5,5);
                    } else if(Kind<2) {
                        using(var pen=new Pen(Colors.Line)) g.DrawLine(pen,x,rect.Top+rect.Height/2,x+w,rect.Top+rect.Height/2);
                    }
                    if(Focused && c==Column && r==Row && digits.Length>0){
                        using(var preview=new SolidBrush(Color.Gold))g.FillRectangle(preview,rect);
                        Label(g,digits,rect,Color.Black);
                    }
                    if(Focused && c==Column && r==Row)
                        using(var pen=new Pen(playing?Colors.Tracks[2]:Colors.Ink,2)) g.DrawRectangle(pen,rect);
                }
            }
        }
        bool LocateCell(Point pt,out int row,out int column){
            if(ScorePaper)return PaperHit(pt,out row,out column);
            column=(int)((pt.X-MarginX)/CellW);row=(int)((pt.Y-TopY)/CellH);
            return pt.X>=MarginX && pt.Y>=TopY && column>=0 && column<16 && row>=0 && row<Score.Rows[Kind].Length;
        }
        protected override void OnMouseMove(MouseEventArgs e){
            base.OnMouseMove(e);if(WaveMode)return;
            int row,column;
            if(moving!=null && LocateCell(e.Location,out row,out column)){Column=column;Row=row;}
            if(View==0)Invalidate();
        }
        protected override void OnMouseCaptureChanged(EventArgs e){
            base.OnMouseCaptureChanged(e);
            if(!Capture){moving=null;Cursor=Cursors.Default;}
        }
        protected override void OnMouseUp(MouseEventArgs e){
            var note=moving;moving=null;Capture=false;
            base.OnMouseUp(e);
            int row,column;
            if(note!=null && e.Button==MouseButtons.Left && LocateCell(e.Location,out row,out column))
                MoveHit(note,row,column);
        }
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e); ClearDigits();Focus();
            if(WaveMode){if(e.Button==MouseButtons.Left && SeekWave!=null)SeekWave(WaveBar(e.X));return;}
            if(View!=0){PitchClick(e);return;}
            int r,c;if(!LocateCell(e.Location,out r,out c))return;
            Column=c; Row=r;
            if(e.Button==MouseButtons.Left && (ModifierKeys&Keys.Control)!=0 && Details!=null){
                Details();Invalidate();return;
            }
            if(e.Button==MouseButtons.Left && (ModifierKeys&Keys.Shift)!=0){
                moving=Song.At(Track,r,Bar*16+c);
                if(moving!=null){Inspect(moving);Capture=true;Cursor=Cursors.SizeAll;}
            }else if(e.Button==MouseButtons.Left || e.Button==MouseButtons.Right)Edit(r,c,e.Button==MouseButtons.Right);
            Invalidate();
        }
        protected override bool IsInputKey(Keys key) {
            return key==Keys.Enter || key==Keys.Left || key==Keys.Right || key==Keys.Up || key==Keys.Down || base.IsInputKey(key);
        }
        protected override void OnKeyDown(KeyEventArgs e) {
            if(WaveMode){
                if(SeekWave!=null && (e.KeyCode==Keys.Left || e.KeyCode==Keys.Right)){
                    SeekWave(Math.Max(0,Math.Min(Song.Bars-1,Bar+(e.KeyCode==Keys.Left?-1:1))));
                    e.SuppressKeyPress=true;
                }
                return;
            }
            if(View!=0){PitchKey(e);return;}
            if(Kind<2 && e.Modifiers==Keys.None){
                int k=(int)e.KeyCode, digit=k>=(int)Keys.D0 && k<=(int)Keys.D9?k-(int)Keys.D0:
                    k>=(int)Keys.NumPad0 && k<=(int)Keys.NumPad9?k-(int)Keys.NumPad0:-1;
                if(digit>=0){
                    string candidate=digits+digit;
                    digits=candidate.Length<=2 && int.Parse(candidate)<=24?candidate:digit.ToString();
                    Invalidate();e.SuppressKeyPress=true;return;
                }
                if(digits.Length>0){
                    if(e.KeyCode==Keys.Back){digits=digits.Substring(0,digits.Length-1);Invalidate();e.SuppressKeyPress=true;return;}
                    if(e.KeyCode==Keys.Escape){ClearDigits();e.SuppressKeyPress=true;return;}
                    if(e.KeyCode==Keys.Enter || e.KeyCode==Keys.Left || e.KeyCode==Keys.Right || e.KeyCode==Keys.Up || e.KeyCode==Keys.Down){
                        int value=int.Parse(digits);ClearDigits();TypedFret(value,e.KeyCode==Keys.Enter);
                        if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;return;}
                    }else ClearDigits();
                }
            }
            switch(e.KeyCode) {
                case Keys.Left: Column=Math.Max(0,Column-1); break;
                case Keys.Right: Column=Math.Min(15,Column+1); break;
                case Keys.Up: Row=Math.Max(0,Row-1); break;
                case Keys.Down: Row=Math.Min(Score.Rows[Kind].Length-1,Row+1); break;
                case Keys.Enter: Edit(Row,Column,false); break;
                case Keys.Delete: Edit(Row,Column,true); break;
                default: base.OnKeyDown(e); return;
            }
            e.SuppressKeyPress=true; Invalidate();
        }
        protected override void OnResize(EventArgs e) {base.OnResize(e); Invalidate();}
    }
}
