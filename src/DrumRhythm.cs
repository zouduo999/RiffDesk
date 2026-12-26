using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

namespace RiffDesk {
    // Each drum staff has two independent voices. One hand may be playing
    // straight eighths while the other voice plays a complete triplet.
    static class DrumRhythm {
        public static int VoiceBeat(int step,int row){return (step/4)*2+(row>=3?1:0);}
        public static int Position(int step){return step%4==1?40:step%4==3?-40:0;}
        public static bool Shape(IEnumerable<Hit> hits,bool requireTiming){
            int mask=0;
            foreach(var h in hits){
                if(h.Second>0 || h.Length!=1 || h.Step%4==2)return false;
                if(requireTiming && Math.Abs(h.Pulse-Position(h.Step))>17)return false;
                mask|=1<<(h.Step%4);
            }
            return mask==11;
        }
        public static HashSet<int> Triplets(IEnumerable<Hit> oneTrack){
            var result=new HashSet<int>();
            foreach(var beat in oneTrack.GroupBy(h=>VoiceBeat(h.Step,h.Row)))
                if(Shape(beat,true))result.Add(beat.Key);
            return result;
        }
        public static int WrittenTick(Hit h,HashSet<int> triplets){
            return h.Step*120+(triplets.Contains(VoiceBeat(h.Step,h.Row))?Position(h.Step):0);
        }
    }
    sealed partial class Studio {
        void ToggleDrumTriplet(){
            if(grid.Kind!=2 || grid.WaveMode){Status("请在鼓谱上选中一拍，再切换三连音。");return;}
            int step=grid.Bar*16+grid.Column;
            int id=DrumRhythm.VoiceBeat(step,grid.Row);
            var block=song.Notes.Where(h=>h.Track==grid.Track && DrumRhythm.VoiceBeat(h.Step,h.Row)==id).ToArray();
            if(!DrumRhythm.Shape(block,false)){
                Status("在一拍的第 1、2、4 格写入三个普通鼓点。镲片和鼓分别成组，不能有双击。");return;
            }
            bool remove=DrumRhythm.Shape(block,true);
            Mark();
            foreach(var h in block){h.Pulse=remove?0:DrumRhythm.Position(h.Step);h.DrumCheck=0;}
            grid.Invalidate();Status((remove?"已贴回十六分格线":"已改为等间距八分三连音")+" · 保留原声 · Ctrl + Z 撤销");
        }
    }
}
