using System.Linq;

namespace RiffDesk {
    sealed partial class Studio {
        Hit[] copiedBar;
        int copiedKind;
        int[] copiedTuning;
        static Hit CopyNote(Hit note,int track,int bar){
            return new Hit{Track=track,Row=note.Row,Step=bar*16+note.Step%16,Fret=note.Fret,
                Length=note.Length,Velocity=note.Velocity,Lyric=note.Lyric,Feeling=note.Feeling,Technique=note.Technique,Second=note.Second,Pulse=note.Pulse,SecondPulse=note.SecondPulse};
        }
        void CopyTrackBar(int trackId,int barIndex){
            var selection=song.Notes.Where(n=>n.Track==trackId && n.Step/16==barIndex)
                .Select(n=>CopyNote(n,trackId,0)).ToArray();
            if(selection.Length==0){Status("所选小节为空");return;}
            copiedKind=song.Kinds[trackId];copiedBar=selection;
            copiedTuning=copiedKind<2?(int[])song.Tuning(copiedKind).Clone():null;
            Status("已复制 "+song.Names[trackId]+" · 第 "+(barIndex+1)+" 小节");
        }
        bool CanPasteTrack(int trackId){
            return copiedBar!=null && song.Kinds[trackId]==copiedKind &&
                (copiedKind>=2 || song.Tuning(copiedKind).SequenceEqual(copiedTuning));
        }
        void PasteTrackBar(int trackId,int barIndex){
            if(!CanPasteTrack(trackId)){Status("请先复制乐器类型和调弦一致的小节");return;}
            Mark();
            song.Notes.RemoveAll(n=>n.Track==trackId && n.Step/16==barIndex);
            song.Notes.AddRange(copiedBar.Select(n=>CopyNote(n,trackId,barIndex)));
            showWave[trackId]=false;arrange.Navigate(trackId,barIndex);Status("已替换本轨小节 · Ctrl+Z 撤销");
        }
        void ClearTrackBar(int trackId,int barIndex){
            if(!song.Notes.Any(n=>n.Track==trackId && n.Step/16==barIndex))return;
            Mark();song.Notes.RemoveAll(n=>n.Track==trackId && n.Step/16==barIndex);
            arrange.Navigate(trackId,barIndex);Status("已清空本轨小节 · Ctrl+Z 撤销");
        }
    }
}
