using System;
using System.Linq;
using System.Collections.Generic;
namespace RiffDesk {
    static class Composer {
        // Transition counts start with short style phrases and adapt to the user's notes.
        static readonly int[][][] Seeds={
            new[]{new[]{0,0,0,3,0,5,3,0},new[]{0,0,1,0,6,5,3,0}},
            new[]{new[]{0,7,12,10,7,3,5,7},new[]{0,3,7,10,5,8,7,3}},
            new[]{new[]{0,7,10,7,12,7,3,5},new[]{0,3,5,7,10,12,10,7}}
        };
        static void Train(Dictionary<int,List<int>> map,int[] sequence){
            for(int i=1;i<sequence.Length;i++){
                List<int> choices;
                if(!map.TryGetValue(sequence[i-1],out choices))map[sequence[i-1]]=choices=new List<int>();
                choices.Add(sequence[i]);
            }
        }
        public static List<Hit> Suggest(Score song,int bar,int track,int style,int density,Random random){
            int kind=song.Kinds[track];int start=bar*16;
            var melody=song.Notes.Where(n=>song.Kinds[n.Track]!=2 && n.Step/16==bar)
                .OrderBy(n=>n.Step).ThenBy(n=>n.Track).GroupBy(n=>n.Step).Select(g=>g.First()).ToArray();
            var history=song.Notes.Where(n=>n.Track==track && n.Step<=start+15).OrderBy(n=>n.Step).ToArray();
            int root=style==2?48:40;
            if(melody.Length>0){var first=melody[0];root=36+(song.Tuning(song.Kinds[first.Track])[first.Row]+first.Fret)%12;}
            var transition=new Dictionary<int,List<int>>();
            foreach(var phrase in Seeds[style])Train(transition,phrase);
            if(kind!=2){
                int[] seq=history.Select(n=>(song.Tuning(kind)[n.Row]+n.Fret-root+120)%12).ToArray();
                Train(transition,seq);Train(transition,seq);
            }
            var part=new Score();int pitch=0;
            for(int i=0;i<16;i++){
                bool accent=melody.Any(n=>n.Step%16==i);
                double chance=(i%4==0?.87:i%2==0?.46:.11)*density/65.0+(accent?.3:0);
                if(kind==2){
                    if(i%(density>72?1:2)==0)part.Put(track,2,i,0,1,i%4==0?84:55+random.Next(17));
                    if(i==4 || i==12)part.Put(track,4,i,0,1,94);
                    if(i==0 || (style==2 && i%4==0) || random.NextDouble()<chance*.6)part.Put(track,5,i,0,1,90);
                    continue;
                }
                if(i>0 && random.NextDouble()>chance)continue;
                List<int> options;if(!transition.TryGetValue(pitch,out options))options=transition[0];
                if(i!=0)pitch=options[random.Next(options.Count)];
                int midi=root+pitch+(kind==1?-12:kind>=3?12:0);
                int low=song.Tuning(kind).Min();while(midi<low)midi+=12;
                int row=Enumerable.Range(0,song.Tuning(kind).Length).Where(r=>song.Tuning(kind)[r]<=midi)
                    .OrderBy(r=>midi-song.Tuning(kind)[r]).First();
                part.Put(track,row,i,midi-song.Tuning(kind)[row],Math.Min(16-i,style==0?1:2),accent?95:75+random.Next(15));
            }
            return part.Notes;
        }
    }
}
