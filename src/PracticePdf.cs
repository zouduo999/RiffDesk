using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace RiffDesk {
    // A self-contained A4 practice sheet. Reuse a vector outline for each label
    // so CJK text needs neither a PDF printer nor installed fonts on the reader.
    // MusicXML remains the editable, full-notation output.
    static class PracticePdf {
        const int BarsPerLine=2,Lines=7,PerPage=BarsPerLine*Lines;
        static readonly string[] Names={"C","C#","D","D#","E","F","F#","G","G#","A","A#","B"};
        static string Pitch(int key){return Names[key%12]+(key/12-1);}
        static string N(double x){return x.ToString("0.###",CultureInfo.InvariantCulture);}
        const string Ink="0.08 0.13 0.19",Muted="0.27 0.33 0.39",Accent="0.00 0.39 0.37",Light="0.80 0.84 0.85";

        sealed class LabelShape {
            public int Id;
            public double Width,Height;
            public string Commands;
            public LabelShape(string text,bool bold,int id){
                Id=id;
                using(var family=new FontFamily("Microsoft YaHei UI"))
                using(var path=new GraphicsPath()){
                    path.AddString(text,family,bold?(int)FontStyle.Bold:0,32,PointF.Empty,StringFormat.GenericTypographic);
                    var box=path.GetBounds();Width=box.Width;Height=box.Height;
                    var pts=path.PathPoints;var types=path.PathTypes;
                    var result=new StringBuilder();
                    for(int i=0;i<pts.Length;i++){
                        var type=types[i]&7;
                        int count=type==3?3:1;
                        for(int j=0;j<count;j++){
                            var pt=pts[i+j];
                            result.Append(N(pt.X-box.Left)).Append(' ').Append(N(pt.Y-box.Top)).Append(' ');
                        }
                        i+=count-1;result.Append(type==3?"c ":type==0?"m ":"l ");
                        if((types[i]&128)!=0)result.Append("h ");
                    }
                    Commands=result.Append("f*\n").ToString();
                }
            }
        }
        sealed class Page {
            readonly Dictionary<string,LabelShape> shapes;
            readonly StringBuilder commands=new StringBuilder("q 1 0 0 -1 0 842 cm\n");
            public Page(Dictionary<string,LabelShape> cache){shapes=cache;}
            public void Text(string text,double x,double y,double size,double max,string color,bool bold=false,int align=0){
                if(String.IsNullOrWhiteSpace(text))return;
                string key=(bold?"b":"r")+text;
                LabelShape shape;
                if(!shapes.TryGetValue(key,out shape))shapes[key]=shape=new LabelShape(text,bold,shapes.Count+1);
                double scale=Math.Min(size/32,max/Math.Max(1,shape.Width));
                x-=align*shape.Width*scale/2;y-=shape.Height*scale/2;
                commands.Append("q "+color+" rg "+N(scale)+" 0 0 "+N(scale)+" "+N(x)+" "+N(y)+" cm /L"+shape.Id+" Do Q\n");
            }
            public void Line(double x,double y,double x2,double y2,double weight,string color){
                commands.Append(color+" RG "+N(weight)+" w "+N(x)+" "+N(y)+" m "+N(x2)+" "+N(y2)+" l S\n");
            }
            public void Rect(double x,double y,double w,double h,string color){
                commands.Append(color+" rg "+N(x)+" "+N(y)+" "+N(w)+" "+N(h)+" re f\n");
            }
            public void Head(double x,double y,int row,int technique){
                string color=technique==11?Muted:Ink;
                if(row<=2){
                    Line(x-2,y-2,x+2,y+2,1,color);Line(x+2,y-2,x-2,y+2,1,color);
                    if(row!=1)return;
                }
                double r=row==1?3.1:2.25,a=r*.5523;
                commands.Append(color+" rg "+color+" RG 0.7 w "+N(x-r)+" "+N(y)+" m ");
                double[] xy={-r,-a,-a,-r,0,-r, a,-r,r,-a,r,0, r,a,a,r,0,r, -a,r,-r,a,-r,0};
                for(int i=0;i<24;i+=2){
                    commands.Append(N(x+xy[i])+" "+N(y+xy[i+1])+" ");
                    if(i%6==4)commands.Append("c ");
                }
                commands.Append(row==1 || technique==11?"S\n":"f\n");
                if(technique==10)Line(x-2.2,y-3.7,x+2.2,y-3.7,.95,color);
            }
            public string Finish(){return commands.Append("Q\n").ToString();}
        }
        static void Row(Page p,Score score,int t,int bar,int line,ILookup<int,Hit> notes,HashSet<int> triplets){
            const double left=70,right=558,step=(right-left)/32,dy=10.1;
            int kind=score.Kinds[t];
            bool tab=kind<2,drum=kind==2;
            int height=tab?score.Tuning(kind).Length:drum?6:1;
            double top=124+line*95,first=top+(6-height)*dy*.5;
            double end=first+(height-1)*dy;
            int length=Math.Min(BarsPerLine,score.Bars-bar)*16;
            for(int i=0;i<length;i+=4){
                double x=left+i*step;
                if(i%16==0){
                    p.Text((bar+1+i/16).ToString("000"),x,top-20,8.5,41,Accent,true);
                }
                if((i/4)%2==0)p.Rect(x,top-7,4*step,dy*5+14,"0.957 0.968 0.972");
                p.Text((i%16/4+1).ToString(),x+step/2,top+65,6.5,12,Muted,false,1);
                for(int j=1;j<4;j++)p.Line(x+(j+.5)*step,top+63,x+(j+.5)*step,top+66,.55,Light);
                if(drum && (triplets.Contains((bar*16+i)/2) || triplets.Contains((bar*16+i)/2+1)))
                    p.Text("3",x+2*step,top-11,6.5,20,Accent,true,1);
            }
            for(int i=0;i<height;i++){
                double y=first+i*dy;
                string label=tab?Pitch(score.Tuning(kind)[i]):drum?Score.Rows[2][i]:"旋律";
                p.Text(label,62,y,7.5,25,Muted,true,2);
                p.Line(left,y,left+step*length,y,tab?.54:.4,tab?Muted:Light);
            }
            for(int i=0;i<=length;i+=4){
                double x=left+i*step;
                p.Line(x,tab?first:top-5,x,tab?end:top+5*dy+5,i%16==0?.8:.4,i%16==0?Ink:Light);
            }
            for(int b=bar;b<bar+length/16;b++){
                foreach(var hit in notes[b].OrderBy(n=>n.Step)){
                    double pos=drum?DrumRhythm.WrittenTick(hit,triplets)/120.0:hit.Step;
                    double x=left+(pos-bar*16+.5)*step,y=first+hit.Row*dy;
                    if(drum){
                        if(hit.Second==0)p.Head(x,y,hit.Row,hit.Technique);
                        else {p.Head(x-step/4,y,hit.Row,hit.Technique);p.Head(x+step/4,y,hit.Row,0);}
                    }else if(tab){
                        string fret=hit.Technique==8?"x":hit.Fret.ToString();
                        double width=fret.Length==1?7.4:12;
                        p.Rect(x-width/2,y-4.3,width,8.6,"1 1 1");
                        p.Text(fret,x,y,9.1,width-.55,Ink,true,1);
                        if(hit.Length>1)p.Line(x+width/2,y+2.8,Math.Min(left+length*step,x+(hit.Length-.6)*step),y+2.8,.85,Accent);
                    }else{
                        p.Rect(x-step*.47,y-5,step*.94,10,"1 1 1");
                        p.Text(Pitch(36+hit.Fret),x,y,7.9,step-.8,Ink,true,1);
                        if(hit.Length>1)p.Line(x-3,y+7,Math.Min(left+length*step,x+(hit.Length-.6)*step),y+7,1.3,Accent);
                        if(!String.IsNullOrWhiteSpace(hit.Lyric))
                            p.Text(hit.Lyric,x-step*.45,y+17,7.4,Math.Min(step-.7,left+length*step-x+step*.45),Muted);
                    }
                }
            }
        }
        static string Render(Dictionary<string,LabelShape> labels,Score s,string title,int t,int first,int number,int count,
                             ILookup<int,Hit> notes,HashSet<int> triplets){
            var p=new Page(labels);
            int kind=s.Kinds[t];
            string mode=kind==0?"GUITAR TAB":kind==1?"BASS TAB":kind==2?"DRUM GRID":kind==3?"KEYS":"VOCAL";
            p.Rect(37,30,4,37,Accent);
            p.Text(title,50,39,16,360,Ink,true);
            p.Text(s.Names[t]+"    /    "+mode,50,62,9,345,Accent,true);
            p.Text("RiffDesk",558,37,12.5,128,Ink,true,2);
            p.Text(s.Bpm+" BPM     /     4/4",558,61,8.5,133,Muted,false,2);
            p.Line(37,81,558,81,.75,Ink);
            for(int i=0;i<Lines && first+i*2<s.Bars;i++)Row(p,s,t,first+i*2,i,notes,triplets);
            p.Line(37,770,558,770,.55,Light);
            string hint=kind<2?"数字为品位，x 为哑音。短线表示延音，左侧为各弦空弦音。":
                kind==2?"叉形表示镲片，空心圆表示轻击，上方短线表示重音。数字 3 标记含三连音的拍。":
                "音名后为八度，短线表示延音。";
            p.Text(hint,37,788,8,405,Muted);
            p.Text("每拍四格    /    "+(first+1)+" - "+Math.Min(s.Bars,first+PerPage)+" 小节",37,805,8,300,Muted);
            p.Text(number+"  /  "+count,558,799,9,84,Ink,true,2);
            return p.Finish();
        }
        static void Raw(Stream s,string text){
            byte[] bytes=Encoding.ASCII.GetBytes(text);s.Write(bytes,0,bytes.Length);
        }
        static void Object(Stream s,List<long> positions,string data){
            int id=positions.Count;positions.Add(s.Position);
            Raw(s,id+" 0 obj\n"+data+"\nendobj\n");
        }
        static string StreamData(string options,string content){
            return "<< "+options+" /Length "+Encoding.ASCII.GetByteCount(content)+" >>\nstream\n"+content+"endstream";
        }
        public static void Write(Stream output,Score s,string title,int[] tracks,Action<int> progress,CancellationToken token){
            var labels=new Dictionary<string,LabelShape>();
            var positions=new List<long>{0};
            int count=tracks.Length*((s.Bars+PerPage-1)/PerPage),done=0;
            Raw(output,"%PDF-1.4\n");
            Object(output,positions,"<< /Type /Catalog /Pages 2 0 R >>");
            var children=String.Join(" ",Enumerable.Range(0,count).Select(i=>(3+i*2)+" 0 R"));
            Object(output,positions,"<< /Type /Pages /Kids ["+children+"] /Count "+count+" >>");
            int resources=3+2*count;
            foreach(int t in tracks){
                var notes=s.Notes.Where(n=>n.Track==t).ToArray();
                var lookup=notes.ToLookup(n=>n.Step/16);
                var triplets=s.Kinds[t]==2?DrumRhythm.Triplets(notes):new HashSet<int>();
                for(int bar=0;bar<s.Bars;bar+=PerPage){
                    token.ThrowIfCancellationRequested();
                    string content=Render(labels,s,title,t,bar,done+1,count,lookup,triplets);
                    Object(output,positions,"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources "+resources+
                        " 0 R /Contents "+(4+done*2)+" 0 R >>");
                    Object(output,positions,StreamData("",content));
                    progress(95*(++done)/count);
                }
            }
            var objects=labels.Values.OrderBy(v=>v.Id).ToList();
            Object(output,positions,"<< /XObject << "+String.Join(" ",objects.Select(v=>"/L"+v.Id+" "+(resources+v.Id)+" 0 R"))+" >> >>");
            foreach(var shape in objects){
                token.ThrowIfCancellationRequested();
                Object(output,positions,StreamData("/Type /XObject /Subtype /Form /BBox [-1 -1 "+N(shape.Width+1)+" "+N(shape.Height+1)+"] /Resources << >>",shape.Commands));
            }
            long offset=output.Position;
            Raw(output,"xref\n0 "+positions.Count+"\n0000000000 65535 f \n");
            foreach(long pos in positions.Skip(1))Raw(output,pos.ToString("D10",CultureInfo.InvariantCulture)+" 00000 n \n");
            Raw(output,"trailer\n<< /Size "+positions.Count+" /Root 1 0 R >>\nstartxref\n"+offset+"\n%%EOF\n");
        }
    }
}
