using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Windows.Forms;

namespace RiffDesk {
    static class BandXml {
        static readonly string[] Pitches={"C","C","D","D","E","F","F","G","G","A","A","B"};
        static readonly int[] DrumKeys=DrumMidi.Pitch;
        static readonly string[] DrumSteps={"A","G","G","D","C","F"};
        static readonly string[] Durations={"","16th","eighth","eighth","quarter","","quarter","","half","","","","half","","","","whole"};
        static readonly int[] Values={16,12,8,6,4,3,2,1};
        static XElement Pitch(int midi,int line){
            bool tuning=line!=0;
            var result=new XElement(tuning?"staff-tuning":"pitch");
            if(tuning)result.Add(new XAttribute("line",line));
            string prefix=tuning?"tuning-":"";
            result.Add(new XElement(prefix+"step",Pitches[midi%12]));
            if(new[]{1,3,6,8,10}.Contains(midi%12))result.Add(new XElement(prefix+"alter",1));
            result.Add(new XElement(prefix+"octave",midi/12-1));
            return result;
        }
        sealed class Styles {
            readonly Dictionary<Hit,Hit> from=new Dictionary<Hit,Hit>(),to=new Dictionary<Hit,Hit>();
            public Styles(Hit[] notes){
                foreach(var line in notes.GroupBy(n=>n.Row)){
                    Hit previous=null;
                    foreach(var n in line.OrderBy(h=>h.Step)){
                        if(previous!=null && previous.Technique!=8 && PlayingStyle.Connects(n.Technique,previous.Fret,n.Fret)){
                            from[n]=previous;to[previous]=n;
                        }
                        previous=n;
                    }
                }
            }
            static void Pair(XElement marks,XElement technique,Hit target,string type){
                int a=target.Technique;
                var link=new XElement(a==1?"hammer-on":a==2?"pull-off":"slide",
                    new XAttribute("type",type),new XAttribute("number",target.Row+1));
                if(a==3)marks.Add(link);
                else{
                    if(type=="start")link.Value=a==1?"H":"P";
                    technique.Add(link);
                }
            }
            public void Write(XElement marks,Hit n,bool tiedFrom,bool tiedTo){
                var tech=new XElement("technical",new XElement("string",n.Row+1),new XElement("fret",n.Fret));
                if(!tiedFrom){
                    if(from.ContainsKey(n))Pair(marks,tech,n,"stop");
                    else if(n.Technique>=1 && n.Technique<=3)tech.Add(new XElement("other-technical",PlayingStyle.Symbols[n.Technique]));
                    if(n.Technique==4 || n.Technique==5)tech.Add(new XElement("bend",new XElement("bend-alter",n.Technique-3)));
                    if(n.Technique==6)tech.Add(new XElement("other-technical","vibrato"));
                    if(n.Technique==7)tech.Add(new XElement("other-technical","P.M."));
                    if(n.Technique==9)tech.Add(new XElement("tap","T"));
                }
                if(!tiedTo && to.ContainsKey(n))Pair(marks,tech,to[n],"start");
                marks.Add(tech);
            }
        }
        static XElement Attributes(Score s,int kind,int factor){
            bool drums=kind==2;
            var attr=new XElement("attributes",new XElement("divisions",4*factor),
                new XElement("time",new XElement("beats",4),new XElement("beat-type",4)),
                new XElement("clef",new XElement("sign",drums?"percussion":kind>=3?"G":"TAB"),
                             new XElement("line",drums?3:kind==0?5:kind==1?3:2)));
            if(kind<2){
                var tuning=s.Tuning(kind);
                var staff=new XElement("staff-details",new XElement("staff-lines",tuning.Length));
                for(int i=0;i<tuning.Length;i++)staff.Add(Pitch(tuning[tuning.Length-i-1],i+1));
                attr.Add(staff);
            }
            return attr;
        }
        static void Space(XElement bar,int amount,int voice){
            if(amount>0)bar.Add(new XElement("forward",new XElement("duration",amount),new XElement("voice",voice)));
        }
        static XElement Note(Score s,string id,Hit hit,int size,int voice,bool chord,bool from,bool to,Styles styles,int factor){
            int k=s.Kinds[hit.Track],r=hit.Row;
            var note=new XElement("note",new XAttribute("dynamics",PlayingStyle.Strength(hit)));
            if(chord)note.Add(new XElement("chord"));
            if(k==2)note.Add(new XElement("unpitched",new XElement("display-step",DrumSteps[r]),
                new XElement("display-octave",r==5?4:5)));
            else note.Add(Pitch(s.Tuning(k)[r]+hit.Fret,0));
            note.Add(new XElement("duration",size));
            var marks=new XElement("notations");
            foreach(string tie in new[]{"stop","start"}){
                if(!(tie=="stop"?from:to))continue;
                note.Add(new XElement("tie",new XAttribute("type",tie)));
                marks.Add(new XElement("tied",new XAttribute("type",tie)));
            }
            if(k==2)note.Add(new XElement("instrument",new XAttribute("id",id+"-D"+r)));
            bool triplet=k==2 && factor==6 && size==8;
            note.Add(new XElement("voice",voice),new XElement("type",triplet?"eighth":size<factor?"32nd":Durations[size/factor]));
            if(triplet){
                note.Add(new XElement("time-modification",new XElement("actual-notes",3),new XElement("normal-notes",2)));
                if(!chord && hit.Step%24!=8)
                    marks.Add(new XElement("tuplet",new XAttribute("type",hit.Step%24==0?"start":"stop"),new XAttribute("number",r<3?1:2)));
            }
            if(size==3*factor || size==6*factor || size==12*factor)note.Add(new XElement("dot"));
            if(k==2){
                note.Add(new XElement("stem",r<3?"up":"down"));
                if(r<3 || hit.Technique==11){
                    var head=new XElement("notehead",r==1?"circle-x":r<3?"x":"normal");
                    if(hit.Technique==11)head.SetAttributeValue("parentheses","yes");
                    note.Add(head);
                }
                if(hit.Technique==10)marks.Add(new XElement("articulations",new XElement("accent")));
            }else if(k<2){
                if(hit.Technique==8)note.Add(new XElement("notehead","x"));
                styles.Write(marks,hit,from,to);
            }
            if(marks.HasElements)note.Add(marks);
            if(k==4 && !from && !string.IsNullOrWhiteSpace(hit.Lyric))
                note.Add(new XElement("lyric",new XElement("text",hit.Lyric)));
            return note;
        }
        static void Measure(XElement bar,Score s,int k,string id,int start,Hit[] notes,Styles styles,int factor){
            int width=16*factor;
            if(notes.Length==0){
                bar.Add(new XElement("note",new XElement("rest",new XAttribute("measure","yes")),new XElement("duration",width)));
                return;
            }
            // A group of notes of equal duration is a chord. Unequal sustains
            // need separate voices so exporting a lead does not truncate a bass note.
            var groups=notes.GroupBy(n=>new {n.Step,n.Length,hand=k==2 && n.Row>=3?1:0})
                .OrderBy(q=>q.Key.Step).ThenBy(q=>q.Key.hand).ToArray();
            var lanes=new List<List<Hit[]>>();
            foreach(var group in groups){
                var lane=lanes.FirstOrDefault(l=>l.Last()[0].Step+l.Last()[0].Length<=group.Key.Step
                    && (k!=2 || (l.Last()[0].Row<3)==(group.Key.hand==0)));
                if(lane==null){lane=new List<Hit[]>();lanes.Add(lane);}
                lane.Add(group.OrderByDescending(n=>n.Row).ToArray());
            }
            for(int i=0;i<lanes.Count;i++){
                if(i!=0)bar.Add(new XElement("backup",new XElement("duration",width)));
                int cursor=start,voice=i+1;
                foreach(var group in lanes[i]){
                    int at=Math.Max(start,group[0].Step);
                    int end=Math.Min(s.Bars*width,group[0].Step+group[0].Length);
                    Space(bar,at-cursor,voice);cursor=at;
                    while(cursor<Math.Min(start+width,end)){
                        int left=Math.Min(start+width,end)-cursor;
                        int size=k==2 && factor==6 && group[0].Length==8?8:
                            left<factor?factor/2:Values.First(v=>v*factor<=left)*factor;
                        for(int j=0;j<group.Length;j++)
                            bar.Add(Note(s,id,group[j],size,voice,j!=0,cursor>group[0].Step,cursor+size<end,styles,factor));
                        cursor+=size;
                    }
                }
                Space(bar,start+width-cursor,voice);
            }
        }
        public static byte[] Write(Score song,string title,int[] selection=null){
            var list=new XElement("part-list");
            var root=new XElement("score-partwise",new XAttribute("version","4.0"),
                new XElement("work",new XElement("work-title",title)),list);
            int index=0;
            foreach(int t in Enumerable.Range(0,song.Kinds.Length)){
                if(selection!=null && !selection.Contains(t))continue;
                int k=song.Kinds[t];
                var notes=song.Notes.Where(n=>n.Track==t).ToArray();
                if(notes.Length==0)continue;
                string id="P"+(++index);
                var entry=new XElement("score-part",new XAttribute("id",id),new XElement("part-name",song.Names[t]));
                if(k==2){
                    for(int r=0;r<6;r++)entry.Add(new XElement("score-instrument",new XAttribute("id",id+"-D"+r),
                        new XElement("instrument-name",Score.Rows[2][r])));
                    for(int r=0;r<6;r++)entry.Add(new XElement("midi-instrument",new XAttribute("id",id+"-D"+r),
                        new XElement("midi-channel",10),new XElement("midi-unpitched",DrumKeys[r]+1)));
                }
                list.Add(entry);
                var part=new XElement("part",new XAttribute("id",id));root.Add(part);
                var triplets=k==2?DrumRhythm.Triplets(notes):new HashSet<int>();
                int factor=triplets.Count>0?6:k==2 && notes.Any(n=>n.Second>0)?2:1;
                if(factor>1){
                    var expanded=new List<Hit>();
                    foreach(var hit in notes){
                        var n=hit.Clone();n.Step*=factor;n.Length*=factor;
                        if(triplets.Contains(DrumRhythm.VoiceBeat(hit.Step,hit.Row))){
                            n.Step+=DrumRhythm.Position(hit.Step)/20;n.Length=8;
                        }
                        if(n.Second>0){
                            n.Length=factor/2;
                            var extra=PlayingStyle.Grace(n);extra.Step+=n.Length;
                            expanded.Add(extra);n.Second=0;
                        }
                        expanded.Add(n);
                    }
                    notes=expanded.ToArray();
                }
                int width=16*factor;
                var styles=new Styles(notes);
                var byBar=notes.ToLookup(n=>n.Step/width);
                for(int b=0;b<song.Bars;b++){
                    var bar=new XElement("measure",new XAttribute("number",b+1));
                    if(b==0){
                        bar.Add(Attributes(song,k,factor));
                        if(index==1)bar.Add(new XElement("direction",new XElement("direction-type",
                            new XElement("metronome",new XElement("beat-unit","quarter"),new XElement("per-minute",song.Bpm))),
                            new XElement("sound",new XAttribute("tempo",song.Bpm))));
                    }
                    var events=byBar[b-1].Where(n=>n.Step+n.Length>b*width).Concat(byBar[b]).ToArray();
                    Measure(bar,song,k,id,b*width,events,styles,factor);part.Add(bar);
                }
            }
            if(index==0)throw new InvalidDataException("请先生成或编写谱面。");
            using(var m=new MemoryStream()){
                new XDocument(root).Save(m);return m.ToArray();
            }
        }
    }
    sealed partial class Studio {
        void ExportBandScore(){ExportWindow(ExportKind.Xml);}
    }
}
