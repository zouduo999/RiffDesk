using System;
using System.Collections.Generic;
using System.Linq;

namespace RiffDesk {
    // Each state is an assignment of the same pitches to distinct strings.
    // Overlapping sustains and explicitly linked phrases stay on their strings.
    sealed class Grip {
        public int[] Rows,Frets;
        public double Position,String,Cost,Total;
        public int Span;
        public Grip Parent;
        public Grip(int[] rows,int[] frets,int changed){
            Rows=(int[])rows.Clone();Frets=(int[])frets.Clone();
            var fingers=frets.Where(f=>f>0).ToArray();
            Position=fingers.Length==0?0:fingers.Average();
            String=rows.Average();
            Span=fingers.Length<2?0:fingers.Max()-fingers.Min();
            int holes=rows.Max()-rows.Min()+1-rows.Length;
            int crossing=0;
            for(int i=0;i<rows.Length;i++)for(int j=0;j<i;j++)if(rows[i]<rows[j])crossing++;
            Cost=Span*.55+Math.Max(0,Span-4)*9+holes*.55+crossing*1.8+
                Math.Max(0,Position-12)*.09+changed*.95;
        }
        public double MoveFrom(Grip last,int gap){
            if(gap>8)return 0;
            double dist=last.Position==0 || Position==0?0:Math.Abs(last.Position-Position);
            double travel=Math.Max(0,dist-2);
            return (.12*dist+.17*travel*travel+.24*Math.Abs(String-last.String))/Math.Max(1,gap*.62);
        }
        public override string ToString(){
            return string.Join("  +  ",Rows.Select((r,i)=>(r+1)+"弦"+Frets[i]+"品"))+(Rows.Length>1?"   ·   跨 "+Span+" 品":"");
        }
    }
    sealed class GuitarEvent {
        public Hit[] Notes;
        public int Step {get{return Notes[0].Step;}}
        public bool Locked;
        public Grip Current,Best;
        public List<Grip> Options=new List<Grip>();
        public bool Better {get{return Best!=Current;}}
        public int Reason {get{return Notes.Aggregate(0,(v,n)=>v|n.Review);}}
        public Hit[] Joined=new Hit[0];
        public int Art {get{return Notes.Length==1 && (Notes[0].SuggestLength==0 || Joined.Length>0)?Notes[0].Suggestion:0;}}
        public int ListenLength {get{return Joined.Length>0?Notes[0].SuggestLength:Notes.Max(h=>h.Length);}}
        public void Accept(Score song){
            if(Art==0)return;
            var first=Notes[0];
            first.Technique=Art;
            if(Joined.Length>0){
                first.Length=first.SuggestLength;
                foreach(var n in Joined)song.Notes.Remove(n);
            }
            first.ClearReview();
        }
        static void CheckJoin(GuitarEvent[] events,int i,int[] tuning){
            var e=events[i];
            if(e.Notes.Length!=1 || e.Notes[0].SuggestLength==0)return;
            var first=e.Notes[0];
            if(first.Technique!=0 || first.Fret==0)return;
            int root=tuning[first.Row]+first.Fret,last=root;
            int end=first.Step+first.SuggestLength,pos=first.Step+first.Length;
            for(int j=i-1;j>=0 && events[j].Step+16>e.Step;j--)
                if(events[j].Notes.Any(h=>h.Step+h.Length>e.Step))return;
            var rest=new List<Hit>();
            for(int j=i+1;j<events.Length && events[j].Step<end;j++){
                var part=events[j];
                if(part.Notes.Length!=1 || part.Step!=pos || rest.Count>=2)return;
                var note=part.Notes[0];
                int pitch=tuning[note.Row]+note.Fret;
                if(pitch<=last || note.Technique!=0 || !string.IsNullOrEmpty(note.Lyric))return;
                pos+=note.Length;last=pitch;rest.Add(note);
            }
            if(rest.Count==0 || pos!=end || last-root!=first.Suggestion-3)return;
            e.Joined=rest.ToArray();
            for(int k=i;k<=i+rest.Count;k++)events[k].Locked=true;
        }
        public string Why {
            get{
                int r=Reason;
                var reasons=new List<string>();
                if((r&1)!=0)reasons.Add("录音较弱");
                if((r&2)!=0)reasons.Add("主音高与谱面不符");
                if((r&4)!=0)reasons.Add("和弦跨度大");
                if((r&8)!=0)reasons.Add("快速换把");
                if((r&16)!=0)reasons.Add("同音异弦待选");
                if((r&32)!=0)reasons.Add("起音待确认");
                if(Art!=0)reasons.Add("可能有"+PlayingStyle.Names[Art]);
                return string.Join("、",reasons);
            }
        }
        public override string ToString(){
            return (Step/16+1)+" 小节   "+(Step%16+1)+" 格    "+(Art!=0?"奏法":Reason!=0?"复听":Better?"指法":"原谱");
        }
        public void Apply(Grip grip){
            for(int i=0;i<Notes.Length;i++){
                var h=Notes[i];h.Row=grip.Rows[i];h.Fret=grip.Frets[i];
                if(grip.Span<=4)h.Review&=~4;
                h.Review&=~(8|16);
            }
        }
        void Enumerate(int[] tuning,int index,int[] rows,int[] frets,int changed,int taken){
            if(index==Notes.Length){
                if(changed>0){
                    var grip=new Grip(rows,frets,changed);
                    if(grip.Span<=Math.Max(4,Current.Span-1))Options.Add(grip);
                }
                return;
            }
            var h=Notes[index];int pitch=tuning[h.Row]+h.Fret;
            for(int row=0;row<tuning.Length;row++){
                int f=pitch-tuning[row];
                if((taken & (1<<row))!=0 || f<0 || f>24)continue;
                rows[index]=row;frets[index]=f;
                Enumerate(tuning,index+1,rows,frets,changed+(row==h.Row?0:1),taken | (1<<row));
            }
        }
        public static GuitarEvent[] Plan(Score score,int track){
            int[] tuning=score.Tuning(0);
            var events=score.Notes.Where(n=>n.Track==track).GroupBy(n=>n.Step).OrderBy(g=>g.Key)
                .Select(g=>new GuitarEvent{Notes=g.OrderByDescending(n=>tuning[n.Row]+n.Fret).ThenBy(n=>n.Row).ToArray()}).ToArray();
            if(events.Length==0)return events;
            int[] prev=Enumerable.Repeat(-1,6).ToArray();
            for(int i=0;i<events.Length;i++){
                var e=events[i];
                CheckJoin(events,i,tuning);
                foreach(var h in e.Notes){
                    if(h.Technique!=0 || h.Suggestion!=0)e.Locked=true;
                    if(h.Technique>=1 && h.Technique<=3 && prev[h.Row]>=0)
                        for(int a=prev[h.Row];a<=i;a++)events[a].Locked=true;
                    prev[h.Row]=i;
                }
                for(int j=i-1;j>=0 && events[j].Step+16>e.Step;j--){
                    if(events[j].Notes.Any(n=>n.Step+n.Length>e.Step))events[j].Locked=e.Locked=true;
                }
            }
            GuitarEvent last=null;
            foreach(var e in events){
                int size=e.Notes.Length;
                e.Current=new Grip(e.Notes.Select(n=>n.Row).ToArray(),e.Notes.Select(n=>n.Fret).ToArray(),0);
                e.Options.Add(e.Current);
                if(!e.Locked)e.Enumerate(tuning,0,new int[size],new int[size],0,0);
                e.Options=e.Options.OrderBy(g=>g.Cost).Take(20).ToList();
                if(!e.Options.Contains(e.Current))e.Options.Insert(0,e.Current);
                foreach(var g in e.Options){
                    if(last==null){g.Total=g.Cost;continue;}
                    g.Total=double.MaxValue;
                    foreach(var prior in last.Options){
                        double cost=g.Cost+prior.Total+g.MoveFrom(prior,e.Step-last.Step);
                        if(cost<g.Total){g.Total=cost;g.Parent=prior;}
                    }
                }
                last=e;
            }
            var choice=last.Options.OrderBy(g=>g.Total).First();
            for(int i=events.Length-1;i>=0;i--){events[i].Best=choice;choice=choice.Parent;}
            return events;
        }
    }
}
