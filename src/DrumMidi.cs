using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace RiffDesk {
    // Standard MIDI File, format 0. The editor has 120 ticks per sixteenth.
    static class DrumMidi {
        public static readonly int[] Pitch={49,46,42,45,38,36};
        internal sealed class Event {
            public int Tick,Note,Value;
        }
        internal static void Big(Stream s,int value,int size){
            for(int i=size-1;i>=0;i--)s.WriteByte((byte)(value>>(i*8)));
        }
        internal static void Var(Stream s,int n){
            if(n<0)throw new InvalidDataException("鼓谱时间顺序无效。");
            if(n>127){
                if(n>16383){
                    if(n>2097151)s.WriteByte((byte)(128|(n>>21)));
                    s.WriteByte((byte)(128|(n>>14)));
                }
                s.WriteByte((byte)(128|(n>>7)));
            }
            s.WriteByte((byte)(n&127));
        }
        internal static void Bytes(Stream s,params byte[] bytes){s.Write(bytes,0,bytes.Length);}
        internal static List<Event> Schedule(Score score,int track,bool performed,int shift,int end){
            var events=new List<Event>();
            var triplets=DrumRhythm.Triplets(score.Notes.Where(h=>h.Track==track));
            int[] next=Enumerable.Repeat(end,6).ToArray();
            foreach(var h in score.PerformedNotes(track).Reverse()){
                int row=h.Row,limit=next[row];
                for(int i=h.Second>0?1:0;i>=0;i--){
                    int tick=performed?(i==0?h.StartTick:h.SecondTick):DrumRhythm.WrittenTick(h,triplets)+60*i;
                    int start=Math.Max(0,tick+shift);
                    // A very early attack can precede the original audio. Keep
                    // the first audible hit instead of adding a negative delta.
                    if(limit<=start)continue;
                    int velocity=i==0?PlayingStyle.Strength(h):h.Second;
                    events.Add(new Event{Tick=start,Note=Pitch[row],Value=(int)Math.Round(velocity*1.27)});
                    events.Add(new Event{Tick=Math.Min(limit,start+40),Note=Pitch[row]});
                    limit=start;
                }
                next[row]=limit;
            }
            if(events.Count==0)throw new InvalidDataException("这条轨道还没有鼓点。");
            return events;
        }
        public static byte[] Encode(Score score,int track,bool performed,bool align){
            if(track<0 || track>=score.Kinds.Length || score.Kinds[track]!=2)
                throw new InvalidDataException("请选择鼓组轨道。");
            int bpm=align?score.RecordingTempo:score.Bpm;
            int shift=align?(int)Math.Round(score.ReferenceOrigin*bpm*8):0;
            int end=Math.Max(1,score.Bars*1920+shift);
            var events=Schedule(score,track,performed,shift,end);
            using(var body=new MemoryStream())
            using(var output=new MemoryStream()){
                Bytes(body,0,255,3,5);Bytes(body,Encoding.ASCII.GetBytes("Drums"));
                Bytes(body,0,255,81,3);Big(body,(int)Math.Round(60000000.0/bpm),3);
                Bytes(body,0,255,88,4,4,2,24,8);
                int now=0;
                foreach(var ev in events.OrderBy(e=>e.Tick).ThenBy(e=>e.Value).ThenBy(e=>e.Note)){
                    Var(body,ev.Tick-now);now=ev.Tick;
                    Bytes(body,(byte)(ev.Value>0?0x99:0x89),(byte)ev.Note,(byte)ev.Value);
                }
                Var(body,end-now);Bytes(body,255,47,0);
                Bytes(output,Encoding.ASCII.GetBytes("MThd"));Big(output,6,4);
                Big(output,0,2);Big(output,1,2);Big(output,480,2);
                Bytes(output,Encoding.ASCII.GetBytes("MTrk"));Big(output,(int)body.Length,4);
                body.WriteTo(output);return output.ToArray();
            }
        }
    }
    sealed partial class Studio {
        int[] WrittenDrums(){
            var ids=new HashSet<int>(song.Notes.Select(h=>h.Track));
            return Enumerable.Range(0,song.Kinds.Length).Where(t=>song.Kinds[t]==2 && ids.Contains(t)).ToArray();
        }
        void ExportDrumMidi(){
            var ids=WrittenDrums();
            if(ids.Length==0){Status("请先写入鼓点，或按 Ctrl + Shift + I 生成鼓谱。");return;}
            using(var d=Dialog("导出鼓谱 MIDI",496,285)){
                d.AutoScaleMode=AutoScaleMode.None;
                var tracks=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(19,18,454,31),AccessibleName="鼓组轨道"};
                foreach(int t in ids)tracks.Items.Add(song.Names[t]);
                tracks.SelectedIndex=Math.Max(0,Array.IndexOf(ids,grid.Track));
                var played=new CheckBox{Text="保留演奏时差   ·   取消勾选将对齐谱面和三连音",Checked=true,Bounds=new Rectangle(21,64,450,33)};
                var align=new CheckBox{Text="对齐原音频   ·   保留起拍和原速",Enabled=song.ReferenceBpm>0,Bounds=new Rectangle(21,104,450,33)};
                var info=new Label{Bounds=new Rectangle(22,150,450,61)};
                var save=new StudioButton("另存为…"){AutoSize=false,Bounds=new Rectangle(344,225,129,40),DialogResult=DialogResult.OK};
                var cancel=new StudioButton("取消"){AutoSize=false,Bounds=new Rectangle(230,225,100,40),DialogResult=DialogResult.Cancel};
                d.Controls.AddRange(new Control[]{tracks,played,align,info,save,cancel});d.AcceptButton=save;d.CancelButton=cancel;
                FitDrumDialog(d,496,285);
                Action update=()=>{
                    int t=ids[tracks.SelectedIndex];
                    int count=song.Notes.Where(h=>h.Track==t).Sum(h=>h.Second>0?2:1);
                    info.Text=count+" 次击打   /   "+(align.Checked?song.RecordingTempo:song.Bpm)+" BPM   /   GM 第 10 通道\n"+
                        (align.Checked?"以原录音 0 秒为起点，首小节偏移 "+song.ReferenceOrigin.ToString("0.000")+" 秒。":"第 1 小节对齐文件开头，保留力度和双击。");
                };
                tracks.SelectedIndexChanged+=(s,e)=>update();align.CheckedChanged+=(s,e)=>update();
                d.Load+=(s,e)=>{save.BackColor=palette.Accent;save.ForeColor=palette.OnAccent;update();};
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                int id=ids[tracks.SelectedIndex];
                string title=path==null?DefaultSongName():Path.GetFileNameWithoutExtension(path);
                using(var file=new SaveFileDialog{Title="保存鼓谱 MIDI",Filter="标准 MIDI 文件 (*.mid)|*.mid",DefaultExt="mid",FileName=title+" · 鼓谱.mid"}){
                    if(file.ShowDialog(this)!=DialogResult.OK)return;
                    try{
                        Score.WriteSafe(file.FileName,DrumMidi.Encode(song,id,played.Checked,align.Checked));
                        Status("鼓谱 MIDI 已导出 · "+Path.GetFileName(file.FileName));
                    }catch(Exception ex){Error(ex);}
                }
            }
        }
    }
}
