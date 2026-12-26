using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RiffDesk {
    sealed partial class Studio {
        static string VocalPitch(int midi){
            string[] names={"C","C♯","D","D♯","E","F","F♯","G","G♯","A","A♯","B"};
            return names[midi%12]+(midi/12-1);
        }
        string VocalReviewHint(){
            int count=song.Notes.Count(h=>h.VocalCheck!=0);
            return count==0?"":"人声 "+count+" 处待复听 · Ctrl + Shift + V · ";
        }
        void ShowVocalNote(Hit hit){
            int midi=hit.Fret+36;
            if(midi<12*(ranges[4]+1) || midi>12*(ranges[4]+1)+30)
                ranges[4]=Math.Max(0,Math.Min(6,midi/12-2));
            syncing=true;
            track.SelectedIndex=hit.Track;
            showWave[hit.Track]=false;
            grid.Bar=hit.Step/16;grid.Column=hit.Step%16;
            Sync();
            grid.FocusPitch(midi);
        }
        void ReviewVocal(){
            bool local=grid.Kind==4;
            int step=grid.Bar*16+grid.Column;
            var notes=song.Notes.Where(n=>song.Kinds[n.Track]==4 && (!local || n.Track==grid.Track))
                .OrderBy(n=>n.Step).ThenBy(n=>n.Track).ToList();
            if(notes.Count==0){
                Status("当前没有人声旋律。已导入人声时可按 Ctrl + Shift + I 从分轨生成谱面。");
                return;
            }
            var pending=notes.Where(n=>n.VocalCheck!=0).ToList();
            if(pending.Count>0)notes=pending;
            var hit=notes.FirstOrDefault(n=>n.Step>=step) ?? notes[0];
            Stop();ShowVocalNote(hit);EditVocalNote();
        }
        void EditVocalNote(){
            int t=grid.Track, step=grid.Bar*16+grid.Column;
            var hit=song.At(t,0,step);
            if(hit==null){
                Status("这一格没有人声音符。请在五线谱或简谱上按 Ctrl 单击音符，也可以点「校对人声」。");
                return;
            }
            Stop();
            bool linked=song.HasStem(t);
            int extra=linked?145:0;
            using(var d=Dialog("人声校谱",516,344+extra)){
                d.AutoScaleMode=AutoScaleMode.None;
                Func<string,int,int,int,Label> label=(s,x,y,w)=>{
                    var box=new Label{Text=s,Bounds=new Rectangle(x,y,w,31),
                        TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false};
                    d.Controls.Add(box);return box;
                };
                var header=label(song.Names[t]+"   /   第 "+(step/16+1)+" 小节   /   第 "+(step%16/4+1)+" 拍   /   第 "+(step%16+1)+" 格",20,10,476);
                header.Font=new Font(d.Font,FontStyle.Bold);
                int check=hit.VocalCheck;
                string why=string.Join("  ·  ",new[]{(check&1)!=0?"基频不稳":"",
                    (check&2)!=0?"音高在两个音之间":"",(check&4)!=0?"同格有多个起音":""}.Where(s=>s.Length>0));
                var issue=label(check==0?"可修改旋律、歌词和唱法":("待复听   /   "+why),20,43,476);
                issue.AccessibleName="人声复听原因";
                label("音高",20,88,59);
                var pitch=new ComboBox{AccessibleName="人声音高",DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(80,88,133,30)};
                for(int i=36;i<=96;i++)pitch.Items.Add(VocalPitch(i)+"   ·   "+i);
                pitch.SelectedIndex=hit.Fret;
                var down=new StudioButton("−"){AutoSize=false,Bounds=new Rectangle(219,86,40,32),AccessibleName="降低半音"};
                var up=new StudioButton("+"){AutoSize=false,Bounds=new Rectangle(263,86,40,32),AccessibleName="升高半音"};
                Action pitchButtons=()=>{up.Enabled=pitch.SelectedIndex<60;down.Enabled=pitch.SelectedIndex>0;};
                pitch.SelectedIndexChanged+=(s,e)=>pitchButtons();
                down.Click+=(s,e)=>pitch.SelectedIndex=Math.Max(0,pitch.SelectedIndex-1);
                up.Click+=(s,e)=>pitch.SelectedIndex=Math.Min(60,pitch.SelectedIndex+1);
                pitchButtons();
                label("时值",323,88,53);
                var duration=new NumericUpDown{AccessibleName="人声时值",Minimum=1,Maximum=16,Value=hit.Length,Bounds=new Rectangle(378,88,84,30)};
                label("格",466,88,35);
                label("歌词",20,132,59);
                var text=new TextBox{AccessibleName="当前音符歌词",MaxLength=24,Text=hit.Lyric??"",Bounds=new Rectangle(80,132,223,30)};
                label("唱法",323,132,53);
                var emotion=new ComboBox{AccessibleName="当前音符唱法",DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(378,132,118,30)};
                emotion.Items.AddRange(feelings);emotion.SelectedIndex=hit.Feeling;
                label("起音",20,176,59);
                var timing=new NumericUpDown{AccessibleName="人声起音偏移",Minimum=step==0?0:-59,Maximum=59,Value=step==0?Math.Max(0,hit.Pulse):hit.Pulse,Bounds=new Rectangle(80,176,73,30)};
                var milliseconds=label("",155,176,83);
                var reset=new StudioButton("归零"){AutoSize=false,Bounds=new Rectangle(239,174,64,32)};
                reset.Click+=(s,e)=>timing.Value=0;
                label("力度",323,176,53);
                var strength=new NumericUpDown{AccessibleName="人声力度",Minimum=1,Maximum=100,Value=hit.Velocity,Bounds=new Rectangle(378,176,118,30)};
                d.Controls.AddRange(new Control[]{pitch,down,up,duration,text,emotion,timing,reset,strength});
                var hint=label("",20,214+extra,476);
                hint.Height=53;
                hint.Text=(linked?"点击波形可微调起音。修改只写入谱面，原声保持不变。":"每格是一个十六分音符，起音负值提前，正值延后。")+"\n每格分为 120 份。歌词可留空，按 Ctrl + Z 可撤销。";
                BeatScope scope=null;
                if(linked){
                    scope=new BeatScope(palette){Bounds=new Rectangle(20,219,476,87),AccessibleName="人声起音波形"};
                    var source=new ComboBox{AccessibleName="人声原声对照",DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(20,320,260,32)};
                    var listen=new StudioButton("半速循环这一拍"){AutoSize=false,Bounds=new Rectangle(291,315,205,39)};
                    var peers=Enumerable.Range(0,song.Kinds.Length).Where(i=>i!=t && song.Kinds[i]==4 && song.HasStem(i)).ToArray();
                    source.Items.Add("本轨原声");
                    if(peers.Length>0){
                        source.Items.Add("人声合听");
                        foreach(int other in peers)source.Items.Add("对照 · "+song.Names[other]);
                    }
                    d.Controls.AddRange(new Control[]{scope,source,listen});
                    scope.Picked=(second,pulse)=>timing.Value=Math.Max(timing.Minimum,Math.Min(timing.Maximum,pulse));
                    scope.Failed=message=>{hint.Text=message;listen.Text="半速循环这一拍";};
                    source.SelectedIndexChanged+=(s,e)=>{
                        int choice=source.SelectedIndex;
                        bool playing=scope.Playing;
                        listen.Text="半速循环这一拍";
                        try{
                            scope.LoadBeat(song,choice>=2?peers[choice-2]:t,step,choice==1?8:0);
                            if(playing){scope.Play();listen.Text="停止试听";}
                        }catch(Exception ex){scope.Failed(ex.Message);}
                        listen.Enabled=scope.Ready;
                    };
                    listen.Click+=(s,e)=>{
                        try{
                            if(scope.Playing)scope.Stop();else scope.Play();
                            listen.Text=scope.Playing?"停止试听":"半速循环这一拍";
                        }catch(Exception ex){scope.Failed(ex.Message);}
                    };
                    d.Shown+=(s,e)=>source.SelectedIndex=0;
                    d.FormClosed+=(s,e)=>scope.Stop();
                }
                Action refresh=()=>{
                    milliseconds.Text=(125.0*(int)timing.Value/song.RecordingTempo).ToString("+0.0;-0.0;0")+" ms";
                    if(scope!=null){scope.Pulse=(int)timing.Value;scope.Invalidate();}
                };
                timing.ValueChanged+=(s,e)=>refresh();refresh();
                var remove=new StudioButton("删除音符"){AutoSize=false,Bounds=new Rectangle(20,284+extra,103,38)};
                var cancel=new StudioButton("取消"){AutoSize=false,Bounds=new Rectangle(260,284+extra,96,38),DialogResult=DialogResult.Cancel};
                var ok=new StudioButton(check!=0?"确认并应用":"应用"){AutoSize=false,Bounds=new Rectangle(365,284+extra,131,38),DialogResult=DialogResult.OK};
                remove.Click+=(s,e)=>d.DialogResult=DialogResult.Abort;
                d.Controls.AddRange(new Control[]{remove,cancel,ok});
                d.AcceptButton=ok;d.CancelButton=cancel;
                d.Load+=(s,e)=>{
                    issue.ForeColor=check!=0?palette.Accent:palette.Muted;
                    ok.BackColor=palette.Accent;ok.ForeColor=palette.OnAccent;
                };
                FitDrumDialog(d,516,344+extra);
                var result=d.ShowDialog(this);
                if(result==DialogResult.Abort){
                    Mark();song.Notes.Remove(hit);Sync();grid.Focus();
                    Status("已删除这一格的人声音符。Ctrl + Z 撤销。");return;
                }
                if(result!=DialogResult.OK)return;
                Mark();hit.Fret=pitch.SelectedIndex;hit.Length=(int)duration.Value;
                hit.Velocity=(int)strength.Value;hit.Pulse=(int)timing.Value;
                hit.Feeling=emotion.SelectedIndex;hit.Lyric=string.IsNullOrWhiteSpace(text.Text)?null:text.Text.Trim();
                hit.ClearReview();
                ShowVocalNote(hit);grid.Focus();
                Status("已校对 "+VocalPitch(hit.Fret+36)+" · "+VocalReviewHint()+"Ctrl + Z 撤销");
            }
        }
    }
}
