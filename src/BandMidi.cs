using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace RiffDesk {
    // Type 1 SMF. The tempo track and all parts share the same 480 PPQ clock.
    static class BandMidi {
        sealed class Tone {
            public int On,Off,Key,Power,Lane;
            public string Lyric;
        }
        sealed class Event {
            public int At,Sequence;
            public byte[] Data;
        }
        static void Meta(Stream s,int type,string text){
            byte[] data=Encoding.UTF8.GetBytes(text);
            DrumMidi.Bytes(s,255,(byte)type);
            DrumMidi.Var(s,data.Length);DrumMidi.Bytes(s,data);
        }
        static void Chunk(Stream output,MemoryStream body,int remaining){
            DrumMidi.Var(body,remaining);
            DrumMidi.Bytes(body,255,47,0);
            DrumMidi.Bytes(output,Encoding.ASCII.GetBytes("MTrk"));
            DrumMidi.Big(output,checked((int)body.Length),4);
            body.WriteTo(output);
        }
        static List<Tone> Part(Score song,int track,bool live,int shift,int end,bool lyrics){
            int kind=song.Kinds[track];
            int[] tuning=song.Tuning(kind);
            int[] next=Enumerable.Repeat(end,tuning.Length).ToArray();
            var list=new List<Tone>();
            foreach(var h in song.PerformedNotes(track).Reverse()){
                int t=(live?h.StartTick:h.Step*120)+shift;
                int on=Math.Max(0,t);
                int off=Math.Min(next[h.Row],t+120*h.Length);
                next[h.Row]=on;
                if(off<=on)continue;
                int pitch=tuning[h.Row]+h.Fret;
                if(pitch<0 || pitch>127)throw new InvalidDataException("音高超出 MIDI 范围。");
                list.Add(new Tone{On=on,Off=off,Key=pitch,Power=(int)Math.Round(PlayingStyle.Strength(h)*1.27),
                    Lyric=kind==4 && lyrics?h.Lyric:null});
            }
            // Unisons on different strings need independent note-off events.
            // Allocate an auxiliary channel only while two identical pitches overlap.
            int[,] until=new int[128,6];
            foreach(var h in list.OrderBy(n=>n.On).ThenBy(n=>n.Key)){
                int lane=0;
                while(lane<6 && until[h.Key,lane]>h.On)lane++;
                if(lane>=6)throw new InvalidDataException("同音重叠超出乐器弦数。");
                h.Lane=lane;
                until[h.Key,lane]=h.Off;
            }
            return list;
        }
        static int Channel(int position){return position<9?position:position+1;}
        public static byte[] Encode(Score song,int[] ids,bool live,bool align,bool instruments,bool lyrics){
            if(ids==null || ids.Length==0 || ids.Length>65534 || ids.Distinct().Count()!=ids.Length ||
                ids.Any(t=>t<0 || t>=song.Kinds.Length))throw new InvalidDataException("请选择要导出的音符轨道。");
            int tempo=align?song.RecordingTempo:song.Bpm;
            int shift=align?(int)Math.Round(song.ReferenceOrigin*tempo*8):0;
            int end=Math.Max(1,song.Bars*1920+shift);
            int port=0,melodic=0,percussion=0;
            using(var output=new MemoryStream()){
                DrumMidi.Bytes(output,Encoding.ASCII.GetBytes("MThd"));DrumMidi.Big(output,6,4);
                DrumMidi.Big(output,1,2);DrumMidi.Big(output,ids.Length+1,2);DrumMidi.Big(output,480,2);
                using(var time=new MemoryStream()){
                    DrumMidi.Var(time,0);Meta(time,3,"Tempo");
                    DrumMidi.Bytes(time,0,255,81,3);DrumMidi.Big(time,(int)Math.Round(60000000.0/tempo),3);
                    DrumMidi.Bytes(time,0,255,88,4,4,2,24,8);
                    Chunk(output,time,end);
                }
                foreach(int t in ids){
                    int kind=song.Kinds[t];
                    var messages=new List<Event>();
                    int thisPort=port;
                    var programChannels=new List<int>();
                    if(kind==2){
                        thisPort=percussion++;
                        foreach(var hit in DrumMidi.Schedule(song,t,live,shift,end)){
                            messages.Add(new Event{At=hit.Tick,Sequence=hit.Value==0?0:2,
                                Data=new[]{(byte)(hit.Value>0?0x99:0x89),(byte)hit.Note,(byte)hit.Value}});
                        }
                    }else{
                        var tones=Part(song,t,live,shift,end,lyrics);
                        if(tones.Count==0)throw new InvalidDataException("「"+song.Names[t]+"」没有在导出范围内的音符。");
                        int required=1+tones.Max(n=>n.Lane);
                        if(melodic+required>15){melodic=0;port++;}
                        thisPort=port;
                        for(int j=0;j<required;j++)programChannels.Add(Channel(melodic+j));
                        melodic+=required;
                        foreach(var note in tones){
                            int channel=programChannels[note.Lane];
                            if(!string.IsNullOrWhiteSpace(note.Lyric)){
                                using(var word=new MemoryStream()){
                                    Meta(word,5,note.Lyric);
                                    messages.Add(new Event{At=note.On,Sequence=1,Data=word.ToArray()});
                                }
                            }
                            messages.Add(new Event{At=note.On,Sequence=2,
                                Data=new[]{(byte)(0x90+channel),(byte)note.Key,(byte)note.Power}});
                            messages.Add(new Event{At=note.Off,Sequence=0,
                                Data=new[]{(byte)(0x80+channel),(byte)note.Key,(byte)0}});
                        }
                    }
                    if(thisPort>127)throw new InvalidDataException("轨道过多，请分组导出。");
                    using(var body=new MemoryStream()){
                        DrumMidi.Var(body,0);Meta(body,3,song.Names[t]);
                        DrumMidi.Bytes(body,0,255,33,1,(byte)thisPort);
                        if(instruments && kind!=2){
                            byte program=new byte[]{29,34,0,0,53}[kind];
                            foreach(int channel in programChannels)DrumMidi.Bytes(body,0,(byte)(0xC0+channel),program);
                        }
                        int now=0;
                        foreach(var message in messages.OrderBy(m=>m.At).ThenBy(m=>m.Sequence)){
                            DrumMidi.Var(body,message.At-now);now=message.At;
                            DrumMidi.Bytes(body,message.Data);
                        }
                        Chunk(output,body,end-now);
                    }
                }
                return output.ToArray();
            }
        }
    }

    sealed partial class Studio {
        void ExportBandMidi(){
            var counts=song.Notes.GroupBy(n=>n.Track).ToDictionary(g=>g.Key,g=>g.Sum(n=>n.Second>0?2:1));
            int[] ids=counts.Keys.OrderBy(t=>t).ToArray();
            if(ids.Length==0){Status("没有可导出的音符。按 Ctrl + Shift + I 从分轨生成谱面。");return;}
            using(var d=Dialog("导出多轨 MIDI",532,489)){
                d.AutoScaleMode=AutoScaleMode.None;
                var header=new Label{Text="选择声部",Bounds=new Rectangle(20,12,200,33),TextAlign=ContentAlignment.MiddleLeft,Font=new Font(d.Font,FontStyle.Bold)};
                var all=new StudioButton("全部"){AutoSize=false,Bounds=new Rectangle(305,12,86,31)};
                var one=new StudioButton("只选当前轨"){AutoSize=false,Bounds=new Rectangle(399,12,113,31),Enabled=counts.ContainsKey(grid.Track)};
                var tracks=new CheckedListBox{CheckOnClick=true,IntegralHeight=false,BorderStyle=BorderStyle.FixedSingle,
                    Bounds=new Rectangle(20,55,492,166),AccessibleName="选择 MIDI 轨道",HorizontalScrollbar=true};
                foreach(int t in ids)tracks.Items.Add(song.Names[t]+"     ·     "+counts[t]+" 个音符",true);
                var live=new CheckBox{Text="保留演奏时差",Checked=true,Bounds=new Rectangle(21,231,225,32)};
                var align=new CheckBox{Text="对齐原曲起拍和速度",Checked=false,Enabled=song.ReferenceBpm>0,Bounds=new Rectangle(265,231,247,32)};
                var instruments=new CheckBox{Text="写入 GM 乐器音色编号",Checked=true,Bounds=new Rectangle(21,269,239,32)};
                var words=new CheckBox{Text="写入手填歌词",Checked=song.Notes.Any(n=>song.Kinds[n.Track]==4 && !string.IsNullOrWhiteSpace(n.Lyric)),Bounds=new Rectangle(265,269,246,32)};
                var info=new Label{Bounds=new Rectangle(20,308,492,55),TextAlign=ContentAlignment.MiddleLeft};
                var hint=new Label{Text="每个声部独立一轨，鼓组用第 10 通道。\nMIDI 不含原声、插件、弦号和品位。",Bounds=new Rectangle(20,367,492,54),TextAlign=ContentAlignment.MiddleLeft};
                var save=new StudioButton("导出 MIDI"){DialogResult=DialogResult.OK,Bounds=new Rectangle(374,432,138,39),AutoSize=false};
                var cancel=new StudioButton("取消"){DialogResult=DialogResult.Cancel,Bounds=new Rectangle(267,432,96,39),AutoSize=false};
                d.Controls.AddRange(new Control[]{header,all,one,tracks,live,align,instruments,words,info,hint,save,cancel});
                d.CancelButton=cancel;d.AcceptButton=save;
                var withWords=new HashSet<int>(song.Notes.Where(n=>song.Kinds[n.Track]==4 && !string.IsNullOrWhiteSpace(n.Lyric)).Select(n=>n.Track));
                Action<int,bool> refresh=(changing,value)=>{
                    var selected=ids.Where((id,k)=>k==changing?value:tracks.GetItemChecked(k)).ToArray();
                    save.Enabled=selected.Length>0;words.Enabled=selected.Any(t=>withWords.Contains(t));
                    instruments.Enabled=selected.Any(t=>song.Kinds[t]!=2);
                    string pos=align.Checked?"对齐原曲，首小节偏移 "+song.ReferenceOrigin.ToString("+0.000;-0.000;0")+" 秒":"从第一小节开始";
                    info.Text=selected.Length+" 条声部   /   "+selected.Sum(t=>counts[t])+" 个音符   /   "+(align.Checked?song.RecordingTempo:song.Bpm)+" BPM\n"+
                        (live.Checked?"保留起音与双击":"按谱面和三连音对齐")+"   ·   "+pos;
                };
                tracks.ItemCheck+=(s,e)=>refresh(e.Index,e.NewValue==CheckState.Checked);
                all.Click+=(s,e)=>{for(int i=0;i<ids.Length;i++)tracks.SetItemChecked(i,true);};
                one.Click+=(s,e)=>{for(int i=0;i<ids.Length;i++)tracks.SetItemChecked(i,ids[i]==grid.Track);};
                live.CheckedChanged+=(s,e)=>refresh(-1,false);align.CheckedChanged+=(s,e)=>refresh(-1,false);
                d.Load+=(s,e)=>{
                    tracks.BackColor=palette.Panel;tracks.ForeColor=palette.Ink;
                    info.ForeColor=palette.Accent;hint.ForeColor=palette.Muted;
                    save.BackColor=palette.Accent;save.ForeColor=palette.OnAccent;refresh(-1,false);
                };
                FitDrumDialog(d,532,489);
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                var chosen=tracks.CheckedIndices.Cast<int>().Select(i=>ids[i]).ToArray();
                string title=path==null?DefaultSongName():Path.GetFileNameWithoutExtension(path);
                using(var file=new SaveFileDialog{Title="保存多轨 MIDI",Filter="标准 MIDI 文件 (*.mid)|*.mid",DefaultExt="mid",FileName=title+" · 多轨.mid"}){
                    if(file.ShowDialog(this)!=DialogResult.OK)return;
                    try{
                        Score.WriteSafe(file.FileName,BandMidi.Encode(song,chosen,live.Checked,align.Checked,instruments.Checked,words.Checked));
                        Status("已导出 "+chosen.Length+" 条 MIDI 声部 · "+Path.GetFileName(file.FileName));
                    }catch(Exception ex){Error(ex);}
                }
            }
        }
    }
}
