using System;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Drawing.Drawing2D;
namespace RiffDesk {
    sealed partial class Grid {
        public int View,Octave=3,Accidental;
        public Action<int,int,bool> PitchEdit;
        static readonly int[] Natural={0,2,4,5,7,9,11};
        static readonly string[] Names={"C","D","E","F","G","A","B"};
        const int Lanes=18;
        float Gap{get{return Math.Max(4,(Height-LogicalToDeviceUnits(80))/Lanes);}}
        float Y(int line){return LogicalToDeviceUnits(47)+(Lanes-1-line)*Gap;}
        int Pitch(int line){return 12*(Octave+1+line/7)+Natural[line%7];}
        int Locate(int midi){int i=0;while(i<Lanes-1 && Pitch(i+1)<=midi)i++;return i;}
        internal void FocusPitch(int midi){Row=Locate(midi);Invalidate();}
        void PaintPitch(Graphics g){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            int bottom=Kind==1?12*(Octave+1)+7:12*(Octave+2)+4;
            int shift=(bottom-(Kind==1?43:64))/12;
            string clef=(Kind==1?"低音谱":"高音谱")+(shift==0?"":" " + (shift>0?"+":"")+shift+"oct");
            for(int i=0;i<Lanes;i++){
                int midi=Pitch(i);bool staff=View==1 && midi>=bottom && midi<=bottom+(Kind==1?14:13) && (Array.IndexOf(Natural,midi%12)+7*(midi/12)-
                    (Array.IndexOf(Natural,bottom%12)+7*(bottom/12)))%2==0;
                using(var pen=new Pen(staff?Colors.Muted:Color.FromArgb(40,ForeColor),staff?1.6f:1f)){
                    if(View==2 || staff)g.DrawLine(pen,MarginX,Y(i),Width-12,Y(i));
                }
                string note=View==2?((i%7)+1).ToString():Names[i%7];
                if(i%7==0 || View==2 || staff)Label(g,note+(View==1?(Octave+i/7).ToString():""),
                    new Rectangle(5,(int)Y(i)-Font.Height/2,MarginX-8,Font.Height+1),i%7==0?Accent:Colors.Muted);
            }
            Label(g,View==1?clef:"1 = C",new Rectangle(0,0,MarginX,LogicalToDeviceUnits(32)),Accent);
            for(int c=0;c<16;c++){
                int x=(int)(MarginX+c*CellW);
                using(var pen=new Pen(Color.FromArgb(c%4==0?105:36,ForeColor)))g.DrawLine(pen,x,31,x,Height-14);
                if(c%4==0)Label(g,"拍 "+(1+c/4),new Rectangle(x,0,(int)CellW,LogicalToDeviceUnits(30)),Accent);
                if(PlayStep==Bar*16+c)using(var b=new SolidBrush(Color.FromArgb(76,Colors.Tracks[2])))g.FillRectangle(b,x,30,CellW,Height-44);
            }
            foreach(var n in Song.Notes.Where(h=>h.Track==Track && h.Step/16==Bar)){
                int midi=Song.Tuning(Kind)[n.Row]+n.Fret,line=Locate(midi),step=n.Step%16;
                float x=MarginX+(step+.44f)*CellW,y=Y(line);
                if(midi<Pitch(0) || midi>Pitch(Lanes-1)+1){Label(g,midi<Pitch(0)?"↓":"↑",new Rectangle((int)x-12,midi<Pitch(0)?Height-19:25,24,18),Accent);continue;}
                bool sharp=midi!=Pitch(line);
                using(var b=new SolidBrush(Accent))using(var pen=new Pen(Accent,1.7f)){
                    if(View==1){
                        int delta=Array.IndexOf(Natural,Pitch(line)%12)+7*(Pitch(line)/12)-(Array.IndexOf(Natural,bottom%12)+7*(bottom/12));
                        if(delta<0 || delta>8){
                            int direction=delta<0?-1:1,first=delta<0?-2:10;
                            for(int j=first;direction*j<=direction*delta;j+=2*direction){
                                float ly=y+(delta-j)*Gap;g.DrawLine(pen,x-10,ly,x+10,ly);
                            }
                        }
                        if(n.Length>=8)g.DrawEllipse(pen,x-6,y-3,12,7);else g.FillEllipse(b,x-6,y-3,12,7);
                        if(n.Length<16){g.DrawLine(pen,x+6,y,x+6,y-21);if(n.Length<4)g.DrawLine(pen,x+6,y-21,x+12,y-15);
                            if(n.Length==1)g.DrawLine(pen,x+6,y-17,x+12,y-11);}
                        if(sharp)g.DrawString("♯",Font,b,x-20,y-12);
                    } else {
                        string degree=(sharp?"♯":"")+((line%7)+1);
                        Label(g,degree,new Rectangle((int)x-LogicalToDeviceUnits(16),(int)y-Font.Height/2,LogicalToDeviceUnits(32),Font.Height+2),Accent);
                        int oct=Pitch(line)/12-5;
                        for(int j=0;j<Math.Abs(oct);j++)g.FillEllipse(b,x-1,y+(oct>0?-1:1)*(10+j*3),2,2);
                    }
                    if(n.Length>1)g.DrawLine(pen,x+9,y+5,Math.Min(Width-15,MarginX+(step+n.Length)*CellW-3),y+5);
                    if(Kind==4 && n.VocalCheck!=0){
                        using(var mark=new SolidBrush(Colors.Tracks[2]))g.FillEllipse(mark,x+10,y+3,6,6);
                    }
                    if(Kind==4 && !string.IsNullOrEmpty(n.Lyric))g.DrawString(n.Lyric,Font,b,x-6,y+8);
                }
            }
            if(Focused)using(var pen=new Pen(ForeColor))g.DrawRectangle(pen,MarginX+Column*CellW,Y(Math.Max(0,Math.Min(17,Row)))-Gap/2,CellW,Gap);
        }
        void PitchClick(MouseEventArgs e){
            int c=(int)Math.Floor((e.X-MarginX)/CellW),r=(int)Math.Round((Y(0)-e.Y)/Gap);
            if(c<0||c>=16||r<0||r>=Lanes)return;
            Column=c;Row=r;
            if(Kind==4 && e.Button==MouseButtons.Left && (ModifierKeys&Keys.Control)!=0 && Details!=null)
                Details();
            else if((e.Button==MouseButtons.Left || e.Button==MouseButtons.Right) && PitchEdit!=null)
                PitchEdit(Pitch(r)+Accidental,c,e.Button==MouseButtons.Right);
            Invalidate();
        }
        void PitchKey(KeyEventArgs e){
            switch(e.KeyCode){
                case Keys.Left:Column=Math.Max(0,Column-1);break;
                case Keys.Right:Column=Math.Min(15,Column+1);break;
                case Keys.Up:Row=Math.Min(Lanes-1,Row+1);break;
                case Keys.Down:Row=Math.Max(0,Row-1);break;
                case Keys.Enter:case Keys.Delete:PitchEdit(Pitch(Row)+Accidental,Column,e.KeyCode==Keys.Delete);break;
                default:return;
            }
            Invalidate();e.SuppressKeyPress=true;
        }
    }
}
