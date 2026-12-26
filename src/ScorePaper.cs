using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Grid {
        public bool ScorePaper;
        static readonly float[] DrumHeights={-1.5f,-1f,-.5f,.5f,1.5f,3.5f};
        float PaperGap {
            get{
                int rows=Score.Rows[Kind].Length;
                float available=Height-LogicalToDeviceUnits(32);
                return Math.Max(4,Math.Min(LogicalToDeviceUnits(42),available/(Kind==2?8.6f:rows+1.9f)));
            }
        }
        float PaperTop {
            get{return LogicalToDeviceUnits(30)+(Height-LogicalToDeviceUnits(30))/2f-
                PaperGap*(Kind==2?1.25f:(Score.Rows[Kind].Length-1)*.5f+.45f);}
        }
        float PaperY(int row){return PaperTop+PaperGap*(Kind==2?DrumHeights[row]:row);}
        float PaperX(int col){return MarginX+(col+(Kind==2?.27f:.5f))*CellW;}
        HashSet<int> paperTriplets=new HashSet<int>();
        float PerformedX(int c,int r){
            return PaperX(c)+(Kind==2 && paperTriplets.Contains(DrumRhythm.VoiceBeat(Bar*16+c,r))?
                DrumRhythm.Position(c)*CellW/120f:0f);
        }
        bool PaperHit(Point point,out int row,out int column){
            column=(int)Math.Floor((point.X-MarginX)/CellW);row=0;
            float dist=float.MaxValue;
            for(int r=0;r<Score.Rows[Kind].Length;r++){
                float delta=Math.Abs(point.Y-PaperY(r));
                if(delta<dist){row=r;dist=delta;}
            }
            if(Kind==2 && column>=0 && column<16 && column%4==2 &&
                paperTriplets.Contains(DrumRhythm.VoiceBeat(Bar*16+column,row)) &&
                Math.Abs(point.X-PerformedX(column+1,row))<CellW*.37f)column++;
            return column>=0 && column<16 && dist<=PaperGap*(Kind==2?.8f:.52f);
        }
        void DrawScorePaper(Graphics g){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            bool drums=Kind==2;
            int rows=Score.Rows[Kind].Length;
            float gap=PaperGap,top=PaperTop,right=MarginX+CellW*16;
            float bottom=top+gap*(drums?4:rows-1);
            Color color=Colors.Tracks[Kind];
            var notes=new Hit[rows,16];
            foreach(var n in Song.Notes)if(n.Track==Track && n.Step/16==Bar)notes[n.Row,n.Step%16]=n;
            if(drums)paperTriplets=DrumRhythm.Triplets(notes.Cast<Hit>().Where(n=>n!=null));
            int hoverRow,hoverCol;
            if(!PaperHit(PointToClient(MousePosition),out hoverRow,out hoverCol))hoverCol=-1;
            int active=PlayStep-Bar*16;
            using(var shade=new SolidBrush(Color.FromArgb(39,color)))
            using(var rule=new Pen(Palette.Mix(Colors.Paper,Colors.Ink,42),1))
            using(var beat=new Pen(Color.FromArgb(60,Colors.Muted))){
                if(active>=0 && active<16)g.FillRectangle(shade,MarginX+active*CellW,0,CellW,Height);
                for(int c=0;c<16;c++){
                    var label=new Rectangle((int)(MarginX+c*CellW),3,(int)CellW,Font.Height+6);
                    Label(g,c%4==0?(1+c/4).ToString():new[]{"","e","+","a"}[c%4],label,c%4==0?Colors.Ink:Colors.Muted);
                    if(c%4==0)g.DrawLine(beat,label.Left,label.Bottom,label.Left,Height-4);
                }
                for(int line=0;line<(drums?5:rows);line++)g.DrawLine(rule,MarginX,top+gap*line,right,top+gap*line);
                g.DrawLine(rule,MarginX,top,MarginX,bottom);g.DrawLine(rule,right,top,right,bottom);
            }
            var labels=Song.RowLabels(Kind);
            for(int r=0;r<rows;r++){
                float y=PaperY(r);
                if(drums && gap<2*Font.Height && r<3)y=PaperY(2)+(r-2)*Font.Height;
                Label(g,labels[r],new Rectangle(0,(int)y-Font.Height/2,MarginX-3,Font.Height+1),Colors.Muted);
            }
            if(hoverCol>=0)using(var wash=new SolidBrush(Color.FromArgb(55,color)))
                g.FillEllipse(wash,PerformedX(hoverCol,hoverRow)-CellW*.38f,PaperY(hoverRow)-gap*.26f,CellW*.76f,gap*.52f);
            float rad=Math.Min(CellW*.24f,Math.Max(2.6f,Math.Min(LogicalToDeviceUnits(6),gap*.21f)));
            using(var ink=new SolidBrush(color))
            using(var paper=new SolidBrush(Colors.Paper))
            using(var stem=new Pen(color,Math.Max(1.35f,rad*.28f)))
            using(var beam=new Pen(color,Math.Max(2,rad*.56f))){
                for(int c=0;c<16;c++){
                    for(int r=0;r<rows;r++){
                        float x=PerformedX(c,r);
                        Hit n=notes[r,c];
                        if(n==null)continue;
                        float y=PaperY(r);
                        if(!drums){
                            int w=Math.Min((int)CellW-1,Math.Max(Font.Height+6,LogicalToDeviceUnits(n.Fret>=10?27:19)));
                            int h=Math.Max(8,Math.Min((int)gap-1,Font.Height+6));
                            var rect=new Rectangle((int)x-w/2,(int)y-h/2,w,h);
                            if(n.Length>1)g.DrawLine(stem,x,y+3,Math.Min(right-2,PaperX(c+n.Length)-CellW*.55f),y+3);
                            g.FillRectangle(paper,rect);
                            Label(g,n.Technique==8?"×":n.Fret.ToString(),rect,Colors.Ink);
                            if(n.Flagged){
                                float radius=Math.Max(2,Math.Min(CellW*.077f,gap*.11f));
                                g.FillEllipse(ink,x-w*.5f-radius*1.7f,y-radius,radius*2,radius*2);
                            }
                            if(n.Technique!=0 && n.Technique!=8){
                                string symbol=PlayingStyle.Symbols[n.Technique];
                                int badgeW=(int)Math.Min(CellW*.52f,LogicalToDeviceUnits(25));
                                int badgeH=(int)Math.Min(gap*.75f,LogicalToDeviceUnits(16));
                                using(var small=new Font(Font.FontFamily,Math.Max(7,badgeH*(symbol.Length>1?.66f:.76f)),FontStyle.Bold,GraphicsUnit.Pixel)){
                                    var tag=new Rectangle((int)(x+CellW*.46f)-badgeW,(int)(y-gap*.46f),badgeW,badgeH);
                                    if(tag.Left<rect.Right && gap>Font.Height*1.35f)tag.Y=rect.Top-badgeH+2;
                                    else if(tag.Left<rect.Right)tag.X=rect.Right-2;
                                    g.FillRectangle(ink,tag);
                                    TextRenderer.DrawText(g,symbol,small,tag,Palette.TextOn(color),TextFormatFlags.NoPadding|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                                }
                            }
                        }else{
                            if(n.DrumCheck!=0){
                                float marker=Math.Max(1.6f,rad*.45f);
                                g.FillEllipse(ink,x-2.4f*rad-marker,y-marker,2*marker,2*marker);
                            }
                            int direction=r<3?-1:1;
                            for(int strike=0;strike<(n.Second>0?2:1);strike++){
                                float hx=x+strike*CellW*.5f;
                                float radius=n.Second>0?Math.Min(rad,CellW*.18f):rad;
                                if(r<3){
                                    g.DrawLine(stem,hx-radius,y-radius,hx+radius,y+radius);
                                    g.DrawLine(stem,hx-radius,y+radius,hx+radius,y-radius);
                                    if(r==1)g.DrawEllipse(stem,hx-radius*1.35f,y-radius*1.35f,radius*2.7f,radius*2.7f);
                                }else g.FillEllipse(ink,hx-radius*1.15f,y-radius*.8f,radius*2.3f,radius*1.6f);
                                if(strike==1){
                                    float by=direction<0?top-2.93f*gap:bottom+1.08f*gap;
                                    g.DrawLine(stem,hx-direction*rad,y,hx-direction*rad,by);
                                    for(int j=0;j<3;j++)g.DrawLine(beam,x-direction*rad,by-j*direction*rad*1.15f,hx-direction*rad,by-j*direction*rad*1.15f);
                                }
                            }
                            if(n.Technique==10){
                                g.DrawLine(stem,x-rad,y-2.5f*rad,x+rad,y-2*rad);
                                g.DrawLine(stem,x-rad,y-1.5f*rad,x+rad,y-2*rad);
                            }
                            if(n.Technique==11){
                                g.DrawArc(stem,x-1.8f*rad,y-1.55f*rad,3.6f*rad,3.1f*rad,130,100);
                                g.DrawArc(stem,x-1.8f*rad,y-1.55f*rad,3.6f*rad,3.1f*rad,-50,100);
                            }
                        }
                    }
                }
                // Independent cymbal and drum voices. Beam within each beat.
                for(int voice=0;voice<(drums?2:1);voice++){
                    int direction=drums && voice==0?-1:1;
                    float beamY=direction<0?top-2.93f*gap:bottom+(drums?1.08f:1.04f)*gap;
                    int[] flags=new int[16],spans=new int[16];
                    for(int c=0;c<16;c++){
                        int length=17;
                        float y=direction<0?float.MinValue:float.MaxValue;
                        for(int r=0;r<rows;r++){
                            if(notes[r,c]==null || (drums && (r<3)!=(voice==0)))continue;
                            y=direction<0?Math.Max(y,PaperY(r)):Math.Min(y,PaperY(r));
                            length=Math.Min(length,notes[r,c].Length);
                        }
                        if(length>16)continue;
                        if(drums){
                            int next=c+1;
                            while(next%4!=0){
                                bool found=false;
                                for(int r=voice*3;r<voice*3+3;r++)if(notes[r,next]!=null)found=true;
                                if(found)break;
                                next++;
                            }
                            length=next-c;
                        }
                        spans[c]=length;flags[c]=length>=4?0:length>=2?1:2;
                        if(drums && paperTriplets.Contains(DrumRhythm.VoiceBeat(Bar*16+c,voice*3)))flags[c]=1;
                        float x=PerformedX(c,voice*3)-(drums?direction*rad:0);
                        if(drums || length<16)g.DrawLine(stem,x,drums?y:bottom+.33f*gap,x,beamY);
                        if(length==3 || length==6 || length==12)g.FillEllipse(ink,x+rad,beamY-direction*rad*1.3f,rad*.62f,rad*.62f);
                    }
                    for(int c=0;c<16;c++)for(int level=1;level<=flags[c];level++){
                        float x=PerformedX(c,voice*3)-(drums?direction*rad:0),y=beamY-direction*(level-1)*rad*1.15f;
                        int next=c+spans[c],prior=c-1;
                        while(prior>=0 && prior/4==c/4 && spans[prior]==0)prior--;
                        if(next<16 && next/4==c/4 && flags[next]>=level)
                            g.DrawLine(beam,x,y,PerformedX(next,voice*3)-(drums?direction*rad:0),y);
                        else if(prior<0 || prior/4!=c/4 || prior+spans[prior]!=c || flags[prior]<level){
                            float dx=Math.Min(CellW*.32f,rad*2)*(c%4==3?-1:1);
                            g.DrawLine(beam,x,y,x+dx,y-direction*rad*.65f);
                        }
                    }
                    if(drums)for(int c=0;c<16;c+=4){
                        if(!paperTriplets.Contains(DrumRhythm.VoiceBeat(Bar*16+c,voice*3)))continue;
                        int h=Math.Min(Font.Height,Math.Max(11,(int)(gap*.90)));
                        int mid=(int)Math.Round(PerformedX(c+1,voice*3)-direction*rad);
                        var box=new Rectangle(mid-h/2,(int)beamY-h/2,h,h);
                        g.FillRectangle(paper,box);
                        using(var text=new Font(Font.FontFamily,h*.79f,FontStyle.Bold,GraphicsUnit.Pixel))
                            TextRenderer.DrawText(g,"3",text,box,color,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
                    }
                }
            }
            if(Focused && Row>=0 && Row<rows){
                float x=drums && paperTriplets.Contains(DrumRhythm.VoiceBeat(Bar*16+Column,Row))?PerformedX(Column,Row):MarginX+(Column+.5f)*CellW,y=PaperY(Row);
                int w=Math.Max(6,(int)CellW-5),h=Math.Max(6,(int)(gap*(drums?.56f:.9f)));
                var box=new Rectangle((int)x-w/2,(int)y-h/2,w,h);
                if(digits.Length>0){g.FillRectangle(Brushes.Gold,box);Label(g,digits,box,Color.Black);}
                using(var line=new Pen(Accent,1.6f))g.DrawRectangle(line,box);
            }
        }
    }
}
