using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace RiffDesk {
    sealed class TabPhrase {
        public readonly List<Hit> Notes=new List<Hit>();
        public int End;
        static IEnumerable<Hit> ReadRun(string text,int track,int row,int at,int duration,int velocity,bool staff){
            int pos=0,count=0,prior=-1;
            while(pos<text.Length){
                var m=Regex.Match(text.Substring(pos),@"^([hps/\\]?)([0-9]+|x)(pm|~|t|b[0-9]{1,2})?",RegexOptions.IgnoreCase);
                if(!m.Success || (count>0 && !m.Groups[1].Success) || (count>0 && m.Groups[1].Length==0))
                    throw new FormatException("无法识别「"+text+"」，可输入 5h7p5、7s9 或 7b9。");
                string lead=m.Groups[1].Value.ToLowerInvariant(),tail=m.Groups[3].Value.ToLowerInvariant();
                int f=0;
                bool dead=m.Groups[2].Value.ToLowerInvariant()=="x";
                if(!dead && (m.Groups[2].Length>2 || !int.TryParse(m.Groups[2].Value,out f) || f>24))
                    throw new FormatException("品位范围为 0 至 24。");
                int art=lead=="h"?1:lead=="p"?2:lead!=""?3:0;
                if(art>0 && (tail!="" || dead || prior<0 || !PlayingStyle.Connects(art,prior,f)))
                    throw new FormatException("请检查「"+text+"」的奏法方向，每个音使用一个奏法。");
                if(dead && tail!="")throw new FormatException("哑音单独写 x。");
                if(dead)art=8;
                if(tail=="pm")art=7;
                if(tail=="t")art=9;
                if(tail=="~")art=6;
                if(tail.StartsWith("b")){
                    int amount=int.Parse(tail.Substring(1))-f;
                    if(amount!=1 && amount!=2)throw new FormatException("推弦目标请写高半音或全音，例如 7b8、7b9。");
                    art=amount+3;
                }
                int step=at+(staff?pos+lead.Length:count)*duration;
                if(step+duration>Score.MaxBars*16)throw new FormatException("乐句超出工程上限。");
                yield return new Hit{Track=track,Row=row,Step=step,Fret=f,Length=duration,Velocity=velocity,Technique=art};
                prior=dead?-1:f;count++;pos+=m.Length;
            }
        }
        public static TabPhrase Parse(string text,int track,int strings,int row,int start,int duration,int velocity){
            if(text.IndexOf('|')>=0)return ParseStaff(text,track,strings,start,duration,velocity);
            var phrase=new TabPhrase{End=start};
            foreach(string token in Regex.Split(text.Trim(),@"[\s,，]+")){
                int span=1;
                if(token!="-"){
                    var used=new HashSet<int>();
                    foreach(string part in token.Split('+')){
                        var m=Regex.Match(part,@"^(?:([0-9]+)/)?(.+)$");
                        int str=row;
                        if(!m.Success)throw new FormatException("请检查连写格式。");
                        if(m.Groups[1].Success){
                            if(!int.TryParse(m.Groups[1].Value,out str) || str<1 || str>strings)
                                throw new FormatException("「"+part+"」的弦号应为 1 至 "+strings+"。");
                            str--;
                        }
                        if(!used.Add(str))throw new FormatException("同一拍点的一根弦只能写一个品位。");
                        var run=ReadRun(m.Groups[2].Value,track,str,phrase.End,duration,velocity,false).ToList();
                        phrase.Notes.AddRange(run);span=Math.Max(span,run.Count);
                    }
                }
                phrase.End+=span*duration;
                if(phrase.End>Score.MaxBars*16)throw new FormatException("超出工程小节上限。");
            }
            if(phrase.Notes.Count==0)throw new FormatException("请至少输入一个品位。");
            return phrase;
        }
        static TabPhrase ParseStaff(string text,int track,int strings,int start,int duration,int velocity){
            var lines=Regex.Split(text.Trim(),@"\r?\n").Where(s=>!string.IsNullOrWhiteSpace(s)).ToArray();
            if(lines.Length!=strings)throw new FormatException("请从最细弦到最粗弦粘贴完整的 "+strings+" 行 TAB。");
            var result=new TabPhrase();
            int[] widths=null;
            for(int r=0;r<lines.Length;r++){
                var line=lines[r].Trim();int divider=line.IndexOf('|');
                if(divider<0)throw new FormatException("每行应以弦名和 | 开头。");
                var parts=line.Substring(divider+1).TrimEnd('|').Split('|');
                var sizes=parts.Select(x=>x.Length).ToArray();
                if(widths==null)widths=sizes;
                if(!widths.SequenceEqual(sizes))throw new FormatException("各弦的列数和分隔线需要上下对齐。");
                int pos=start;
                foreach(var part in parts){
                    if(part.Length==0)throw new FormatException("文本 TAB 的小节不能为空。");
                    if((long)pos+(long)part.Length*duration>Score.MaxBars*16)throw new FormatException("文本 TAB 会超出工程上限。");
                    foreach(Match group in Regex.Matches(part,@"[^- ]+"))
                        result.Notes.AddRange(ReadRun(group.Value,track,r,pos+group.Index*duration,duration,velocity,true));
                    pos+=part.Length*duration;
                }
                result.End=pos;
            }
            if(result.Notes.Count==0)throw new FormatException("这份 TAB 里还没有音符。");
            return result;
        }
    }
    sealed partial class Studio{
        Button phraseButton;
        void TypePhrase(){
            if(grid.Kind>=2 || grid.View!=0)return;
            Stop();
            using(var d=Dialog("TAB 乐句连写",714,586)){
                d.AutoScaleMode=AutoScaleMode.None;
                d.ClientSize=new Size(LogicalToDeviceUnits(714),LogicalToDeviceUnits(586));
                var input=new TextBox{Multiline=true,WordWrap=false,ScrollBars=ScrollBars.Both,Font=new Font(FontFamily.GenericMonospace,10),Bounds=new Rectangle(20,91,674,139)};
                var str=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(90,18,132,34)};
                str.Items.AddRange(song.RowLabels(grid.Kind));str.SelectedIndex=grid.Row;
                var dur=new NumericUpDown{Minimum=1,Maximum=16,Value=length.Value,Bounds=new Rectangle(338,18,77,34)};
                var single=new StudioButton("奏法示例"){AutoSize=false,Bounds=new Rectangle(461,13,109,37)};
                var multi=new StudioButton("多弦示例"){AutoSize=false,Bounds=new Rectangle(584,13,110,37)};
                var draft=Score.Decode(song.Encode());
                var prior=draft.Notes.Where(n=>n.Track==grid.Track).ToArray();
                var occupied=new HashSet<int>(prior.Select(n=>n.Step*8+n.Row));
                var paper=new Grid{Song=draft,Track=grid.Track,Bar=grid.Bar,ScorePaper=true,Colors=palette,TabStop=false,
                    Bounds=new Rectangle(20,289,674,218),BackColor=palette.Paper,Enabled=false};
                var feedback=new Label{AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,Bounds=new Rectangle(20,242,488,35)};
                var instruction=new Label{Text="空格分音，- 留空。5h7p5 击勾弦，7s9 滑音，7b9 推弦，5~ 揉弦，0pm 闷音，x 哑音。",
                    Bounds=new Rectangle(20,58,674,31)};
                var before=new StudioButton("‹"){AutoSize=false,Bounds=new Rectangle(521,240,40,36)};
                var after=new StudioButton("›"){AutoSize=false,Bounds=new Rectangle(654,240,40,36)};
                var page=new Label{TextAlign=ContentAlignment.MiddleCenter,Bounds=new Rectangle(561,240,93,36)};
                var apply=new StudioButton("写入乐句"){AutoSize=false,Bounds=new Rectangle(565,528,129,40)};
                var cancel=new StudioButton("取消"){AutoSize=false,DialogResult=DialogResult.Cancel,Bounds=new Rectangle(452,528,98,40)};
                var start=new Label{Text="从第 "+(grid.Bar+1)+" 小节第 "+(grid.Column+1)+" 格写入，Ctrl + Z 整段撤销。",Bounds=new Rectangle(20,535,430,36)};
                d.Controls.AddRange(new Control[]{new Label{Text="默认弦",Bounds=new Rectangle(20,21,68,32)},
                    new Label{Text="每音格数",Bounds=new Rectangle(251,21,82,32)},str,dur,single,multi,instruction,input,
                    feedback,before,after,page,paper,start,apply,cancel});
                d.CancelButton=cancel;
                if(DeviceDpi!=96)foreach(Control c in d.Controls)c.Scale(new SizeF(DeviceDpi/96f,DeviceDpi/96f));
                if(d.Height>Screen.FromControl(this).WorkingArea.Height){
                    d.AutoScroll=true;d.Height=Screen.FromControl(this).WorkingArea.Height-16;
                }
                single.Click+=(s,e)=>{input.Text="0pm 0pm x 5h7p5 5s7 7b9 5~ - 2/7+3/9";input.Focus();};
                multi.Click+=(s,e)=>{
                    input.Lines=grid.Kind==0?new[]{"e|--------|--------|","B|--------|--------|","G|--------|--------|","D|--------|--------|","A|2---5---|--5h7p5-|","E|0-0-3-0-|0-------|"}:
                        new[]{"G|--------|--------|","D|--------|--------|","A|----3---|--5h7p5-|","E|0-0---0-|0-------|"};
                    input.Focus();
                };
                int first=grid.Bar*16+grid.Column;
                TabPhrase parsed=null;
                Action refresh=()=>{
                    int last=parsed==null?grid.Bar:(parsed.End-1)/16;
                    paper.Bar=Math.Max(grid.Bar,Math.Min(last,paper.Bar));paper.Invalidate();
                    before.Enabled=paper.Bar>grid.Bar;after.Enabled=paper.Bar<last;
                    page.Text="第 "+(paper.Bar+1)+" 小节";apply.Enabled=parsed!=null;
                };
                before.Click+=(s,e)=>{paper.Bar--;refresh();};
                after.Click+=(s,e)=>{paper.Bar++;refresh();};
                Action update=()=>{
                    parsed=null;
                    draft.Notes.Clear();
                    try{
                        if(string.IsNullOrWhiteSpace(input.Text))feedback.Text="粘贴一段 TAB 或输入品位，下方实时预览。";
                        else{
                            parsed=TabPhrase.Parse(input.Text,grid.Track,Score.Rows[grid.Kind].Length,str.SelectedIndex,first,(int)dur.Value,(int)velocity.Value);
                            int replaced=parsed.Notes.Count(n=>occupied.Contains(n.Step*8+n.Row));
                            feedback.Text=parsed.Notes.Count+" 个音符    ·    "+parsed.Notes.Count(n=>n.Technique!=0)+" 个奏法标记    ·    "+(replaced==0?"不覆盖已有音符":"将替换 "+replaced+" 个已有音符");
                            draft.Bars=Math.Max(song.Bars,(parsed.End+15)/16);
                            draft.Notes.AddRange(parsed.Notes);
                        }
                    }catch(FormatException ex){feedback.Text=ex.Message;}
                    var keys=new HashSet<int>(draft.Notes.Select(n=>n.Step*8+n.Row));
                    draft.Notes.AddRange(prior.Where(n=>!keys.Contains(n.Step*8+n.Row)));
                    refresh();
                };
                str.SelectedIndexChanged+=(s,e)=>update();dur.ValueChanged+=(s,e)=>update();input.TextChanged+=(s,e)=>update();
                apply.Click+=(s,e)=>{if(parsed!=null)d.DialogResult=DialogResult.OK;};
                d.Shown+=(s,e)=>{feedback.ForeColor=palette.Accent;paper.BackColor=palette.Paper;apply.BackColor=palette.Accent;apply.ForeColor=palette.OnAccent;update();input.Focus();};
                if(d.ShowDialog(this)!=DialogResult.OK || parsed==null)return;
                Mark();song.Bars=Math.Max(song.Bars,(parsed.End+15)/16);
                foreach(var n in parsed.Notes){
                    song.Put(n.Track,n.Row,n.Step,n.Fret,n.Length,n.Velocity);
                    song.At(n.Track,n.Row,n.Step).CopyStyle(n);
                }
                int finalStep=parsed.Notes.Max(n=>n.Step);grid.Bar=finalStep/16;grid.Column=finalStep%16;Sync();grid.Focus();Status("已写入 "+parsed.Notes.Count+" 个音符");
            }
        }
        void CommitTypedFret(int value,bool advance){
            int step=grid.Bar*16+grid.Column,dur=(int)length.Value;
            Mark();song.Put(grid.Track,grid.Row,step,value,dur,(int)velocity.Value);fret.Value=value;
            int next=step+dur;
            if(advance && next<Score.MaxBars*16){
                song.Bars=Math.Max(song.Bars,1+next/16);grid.Bar=next/16;grid.Column=next%16;
            }
            Sync();grid.Focus();
        }
    }
}
