using System;
using System.Drawing;
using System.Windows.Forms;

namespace RiffDesk {
    // A whole-song navigator. Each bin counts attacks in the corresponding sixteenth.
    sealed class SongOverview : Control {
        Score source;
        int version=-1,selectedBar,playing=-1;
        int[] density=new int[0];int peak=1;
        public Action<int> Choose;
        public Palette Colors;
        public SongOverview(){
            DoubleBuffered=true;ResizeRedraw=true;TabStop=true;Cursor=Cursors.Hand;
            AccessibleName="全曲导航，点击或用左右键定位小节";AccessibleRole=AccessibleRole.Slider;
        }
        public void UpdateScore(Score score,int revision,int bar,int step){
            if(source!=score || version!=revision || density.Length!=score.Bars*16){
                density=new int[score.Bars*16];peak=1;
                foreach(var n in score.Notes)if(!score.FromRecording(n.Track) && score.IsAudible(n.Track))peak=Math.Max(peak,++density[n.Step]);
                for(int t=0;t<score.Kinds.Length;t++)if(score.FromRecording(t) && score.IsAudible(t)){
                    for(int i=0;i<density.Length;i++){
                        density[i]+=score.Peak(t,i/16.0,(i+1)/16.0);
                        peak=Math.Max(peak,density[i]);
                    }
                }
                source=score;version=revision;
            }
            selectedBar=bar;playing=step;Invalidate();
        }
        const int Pad=6;
        int At(int x){return Math.Max(0,Math.Min(source.Bars-1,(x-Pad)*source.Bars/Math.Max(1,Width-2*Pad)));}
        void Seek(int x){if(source!=null && Choose!=null)Choose(At(x));}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button==MouseButtons.Left){Focus();Capture=true;Invalidate();}}
        protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(Capture && e.Button==MouseButtons.Left)Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);if(Capture && e.Button==MouseButtons.Left)Seek(e.X);Capture=false;Invalidate();}
        protected override bool IsInputKey(Keys key){return key==Keys.Left || key==Keys.Right || base.IsInputKey(key);}
        protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);if(source!=null && (e.KeyCode==Keys.Left || e.KeyCode==Keys.Right)){
            Choose(Math.Max(0,Math.Min(source.Bars-1,selectedBar+(e.KeyCode==Keys.Left?-1:1))));e.Handled=true;
        }}
        protected override void OnPaint(PaintEventArgs e){
            if(Colors==null || source==null || Width<20)return;
            var g=e.Graphics;g.Clear(Colors.Panel);int w=Width-2*Pad,h=Height;
            float span=w/(float)source.Bars;int x=Pad+(int)(selectedBar*span);
            using(var b=new SolidBrush(Palette.Mix(Colors.Panel,Colors.Accent,17)))g.FillRectangle(b,x,0,Math.Max(2,span),h);
            using(var b=new SolidBrush(Colors.Accent))g.FillRectangle(b,x,h-2,Math.Max(2,span),2);
            int count=Math.Min(density.Length,Math.Max(1,w/3));
            using(var b=new SolidBrush(Colors.Muted))for(int i=0;i<count;i++){
                int v=0;for(int t=i*density.Length/count;t<(i+1)*density.Length/count;t++)v=Math.Max(v,density[t]);
                float level=v==0?1:(h-6)*(.23f+.77f*v/peak);
                g.FillRectangle(b,Pad+i*w/(float)count,(h-level)/2,Math.Max(1,w/(float)count-2),level);
            }
            if(playing>=0)using(var p=new Pen(Colors.Accent,2)){float px=Pad+w*playing/(float)density.Length;g.DrawLine(p,px,0,px,h);}
            if(Capture)using(var p=new Pen(Colors.Ink,2)){int px=PointToClient(Cursor.Position).X;g.DrawLine(p,px,0,px,h);}
            if(Focused)ControlPaint.DrawFocusRectangle(g,ClientRectangle,Colors.Ink,Colors.Panel);
        }
    }
}
