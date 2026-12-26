using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RiffDesk {
    static class StringSetup {
        // The order is part of the import job format, shared with tuning_scan.py.
        public static readonly string[] Names={"标准 E","Drop D","Drop C","Drop B","标准 E♭","Drop C♯",
            "Drop B♭","Drop A","标准 D","标准 C♯","标准 C","标准 B"};
        static readonly int[] Low={40,38,36,35,39,37,34,33,38,37,36,35};
        static readonly string[] Pitches={"C","C♯","D","E♭","E","F","F♯","G","G♯","A","B♭","B"};
        public static int[] Open(int kind,int idx){
            var standard=Score.Strings[kind];
            int drop=Names[idx].StartsWith("Drop")?2:0;
            return standard.Select((pitch,i)=>pitch+Low[idx]-40+(i==standard.Length-1?0:drop)).ToArray();
        }
        public static string Caption(int[] open){
            return string.Join("    ",open.Reverse().Select(p=>Pitches[p%12]+(p/12-1)));
        }
        public static string Check(Score song,int kind,int[] target,bool keepPitch,out int count){
            int[] current=song.Tuning(kind);
            count=0;
            foreach(var h in song.Notes){
                if(song.Kinds[h.Track]!=kind || current[h.Row]==target[h.Row])continue;
                count++;
                int fret=h.Fret+current[h.Row]-target[h.Row];
                if(keepPitch && (fret<0 || fret>24 || (fret==0 && (h.Technique==4 || h.Technique==5))))
                    return song.Names[h.Track]+"   ·   第 "+(h.Step/16+1)+" 小节，第 "+(h.Step%16+1)+" 格，"+(h.Row+1)+" 弦"+
                        (fret==0?"无法在空弦推弦。":"需要 "+fret+" 品，超出 0–24 品。");
            }
            return null;
        }
        public static void Apply(Score song,int kind,int[] target,bool keepPitch){
            int count;
            string error=Check(song,kind,target,keepPitch,out count);
            if(error!=null)throw new InvalidOperationException(error);
            int[] current=song.Tuning(kind);
            foreach(var h in song.Notes.Where(h=>song.Kinds[h.Track]==kind)){
                if(keepPitch)h.Fret+=current[h.Row]-target[h.Row];
                else if(current[h.Row]!=target[h.Row])h.ClearReview();
                if(h.Fret==0 && (h.Suggestion==4 || h.Suggestion==5))h.Suggestion=h.SuggestLength=0;
            }
            if(kind==0)song.GuitarTuning=(int[])target.Clone();
            else song.BassTuning=(int[])target.Clone();
        }
    }

    sealed partial class Studio {
        void TuneStrings(){
            Stop();
            using(var d=Dialog("吉他与贝斯调弦   ·   Ctrl + U",610,394)){
                d.AutoScaleMode=AutoScaleMode.None;
                d.ClientSize=new Size(LogicalToDeviceUnits(610),LogicalToDeviceUnits(394));
                Action<Control,int,int,int,int> place=(c,x,y,w,h)=>{
                    c.AutoSize=false;c.Bounds=new Rectangle(x,y,w,h);d.Controls.Add(c);
                };
                Func<string,int,int,int,int,Label> label=(text,x,y,w,h)=>{
                    var l=new Label{Text=text,TextAlign=ContentAlignment.MiddleLeft};
                    place(l,x,y,w,h);return l;
                };
                var kind=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="乐器范围"};
                kind.Items.AddRange(new[]{"全部吉他轨","全部贝斯轨"});
                kind.SelectedIndex=grid.Kind==1?1:0;place(kind,22,19,169,34);
                var choose=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="调弦预设"};
                choose.Items.Add("保持当前调弦");choose.Items.AddRange(StringSetup.Names);
                choose.SelectedIndex=0;place(choose,207,19,183,34);
                label("空弦音从低到高",408,17,182,34);
                label("当前",24,68,96,31);
                var before=label("",124,68,460,31);
                label("修改后",24,109,96,31);
                var after=label("",124,109,460,31);
                var preserve=new RadioButton{Text="保持音高，重算同弦品位",Checked=true};
                var transpose=new RadioButton{Text="保留原品位，改变谱面音高"};
                place(preserve,23,156,276,33);place(transpose,306,156,286,33);
                var detail=label("",24,198,562,61);
                label("只调整所选乐器的谱面，原声录音不变。可用 Ctrl + Z 撤销。",24,270,565,44);
                var ok=new StudioButton("应用调弦");place(ok,327,331,134,42);
                var cancel=new StudioButton("取消");place(cancel,474,331,114,42);
                if(DeviceDpi!=96)foreach(Control c in d.Controls)c.Scale(new SizeF(DeviceDpi/96f,DeviceDpi/96f));
                d.CancelButton=cancel;cancel.DialogResult=DialogResult.Cancel;
                int[] target=null;
                Action refresh=()=>{
                    int k=kind.SelectedIndex;
                    var old=song.Tuning(k);
                    target=choose.SelectedIndex<=0?old:StringSetup.Open(k,choose.SelectedIndex-1);
                    before.Text=StringSetup.Caption(old);after.Text=StringSetup.Caption(target);
                    int count;
                    string error=StringSetup.Check(song,k,target,preserve.Checked,out count);
                    ok.Enabled=error==null && !old.SequenceEqual(target);
                    detail.Text=error ?? (!ok.Enabled?"选择一种调弦预设，预览对现有 TAB 的影响。":
                        "将调整 "+song.Kinds.Count(i=>i==k)+" 条轨道，"+count+" 个音符"+(preserve.Checked?"需要更改品位。":"的音高会改变，相关校谱建议将清除。"));
                    detail.ForeColor=error!=null?palette.Accent:before.ForeColor;
                };
                kind.SelectedIndexChanged+=(s,e)=>{choose.SelectedIndex=0;refresh();};
                choose.SelectedIndexChanged+=(s,e)=>refresh();
                preserve.CheckedChanged+=(s,e)=>refresh();
                ok.Click+=(s,e)=>{
                    if(!ok.Enabled)return;
                    Mark();StringSetup.Apply(song,kind.SelectedIndex,target,preserve.Checked);
                    Sync();Status(kind.Text+"已切换到 "+choose.Text+"   ·   Ctrl + Z 撤销");
                    d.DialogResult=DialogResult.OK;
                };
                d.Load+=(s,e)=>{
                    after.ForeColor=palette.Accent;ok.BackColor=palette.Accent;ok.ForeColor=palette.OnAccent;refresh();
                };
                if(d.ShowDialog(this)==DialogResult.OK)grid.Focus();
            }
        }
    }
}
