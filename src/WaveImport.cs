using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RiffDesk {
    static class WaveImport {
        public static int Guess(string path){
            var name=Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            string[][] tags={new[]{"bass","贝斯","贝司"},new[]{"drum","kick","snare","鼓"},new[]{"vocal","vox","人声","演唱"},
                new[]{"guitar","gtr","吉他"}};
            int[] kinds={1,2,4,0};
            for(int i=0;i<tags.Length;i++)if(tags[i].Any(name.Contains))return kinds[i];
            return 3;
        }
        const int Rate=44100;
        // Normalise file format only. No peak scaling, trimming or alignment changes.
        static int[] ConvertWave(string path,string output,double length,int bins,CancellationToken token){
            var peaks=new float[bins];
            using(var reader=new WaveFileReader(path)){
                ISampleProvider input=reader.ToSampleProvider();
                if(input.WaveFormat.Channels==1)input=new MonoToStereoSampleProvider(input);
                if(input.WaveFormat.SampleRate!=Rate)input=new WdlResamplingSampleProvider(input,Rate);
                using(var wave=new WaveFileWriter(output,new WaveFormat(Rate,16,2))){
                    int pos=0,got;
                    var samples=new float[32768];
                    var data=new byte[samples.Length*2];
                    while((got=input.Read(samples,0,samples.Length))>0){
                        token.ThrowIfCancellationRequested();
                        for(int i=0;i<got;i++){
                            float value=samples[i];
                            if(float.IsNaN(value) || float.IsInfinity(value))throw new InvalidDataException("WAV 包含无效采样值。");
                            int bucket=Math.Min(bins-1,(int)((pos+i/2)*(double)bins/(length*Rate)));
                            peaks[bucket]=Math.Max(peaks[bucket],Math.Abs(value));
                            int pcm=(int)Math.Round(32768*Math.Max(-1,Math.Min(1,value)));
                            if(pcm>32767)pcm=32767;
                            data[i*2]=(byte)pcm;data[i*2+1]=(byte)(pcm>>8);
                        }
                        wave.Write(data,0,got*2);
                        pos+=got/2;
                    }
                }
            }
            var max=Math.Max(1e-5,peaks.Max());
            return peaks.Select(p=>(int)Math.Round(100*Math.Sqrt(p/max))).ToArray();
        }
        public static Score Read(string[] paths,int[] kinds,int tempo,string root,CancellationToken token,Action<int> progress){
            int n=paths.Length;
            if(n==0 || n!=kinds.Length || kinds.Any(k=>k<0 || k>4) || tempo<40 || tempo>280)
                throw new ArgumentException("无效的轨道或速度。");
            double length=0;
            foreach(string path in paths){
                using(var input=new WaveFileReader(path)){
                    if(input.TotalTime.TotalSeconds<=0 || input.WaveFormat.Channels<1 || input.WaveFormat.Channels>2)
                        throw new InvalidDataException("请使用单声道或双声道 WAV 音频。");
                    length=Math.Max(length,input.Length/(double)input.WaveFormat.AverageBytesPerSecond);
                }
            }
            int bars=Math.Max(1,(int)Math.Ceiling((length-.5/Rate)*tempo/240-1e-8));
            if(bars>Score.MaxBars)throw new InvalidDataException("录音超过 "+Score.MaxBars+" 小节，请调整 BPM 或分段导入。");
            var score=new Score{Version=4,Bpm=tempo,ReferenceBpm=tempo,Bars=bars,SourceDuration=length,
                Kinds=(int[])kinds.Clone(),Names=paths.Select(Path.GetFileNameWithoutExtension).ToArray(),
                Tone=kinds.Select(Samples.DefaultTone).ToArray(),Mute=new bool[n],Solo=new bool[n],GainDb=new int[n],
                Plugins=new string[n],PluginStates=new string[n],Samples=new string[6*n],Roots=Enumerable.Repeat(60,6*n).ToArray(),
                ReferenceFile=n==1?Path.GetFullPath(paths[0]):null,OriginalInputs=paths.Select(Path.GetFullPath).ToArray(),
                StemPeaks=new int[n][],StemFiles=new string[n],UseStem=Enumerable.Repeat(true,n).ToArray()};
            token.ThrowIfCancellationRequested();
            string id=Guid.NewGuid().ToString("N");
            string temp=Path.Combine(root,".import-"+id);
            string ready=Path.Combine(root,"WAV "+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+id.Substring(0,8));
            Directory.CreateDirectory(temp);
            var owned=new List<string>();
            try{
                for(int t=0;t<n;t++){
                    string name=(t+1).ToString("00")+" - "+ExportService.FileLabel(score.Names[t])+".wav";
                    string wav=Path.Combine(temp,name);owned.Add(wav);
                    score.StemFiles[t]=Path.Combine(ready,name);
                    score.StemPeaks[t]=ConvertWave(paths[t],wav,length,Math.Max(512,bars*16),token);
                    progress(t+1);
                }
                token.ThrowIfCancellationRequested();
                score=Score.Decode(score.Encode());
                Directory.Move(temp,ready);return score;
            }finally{
                if(Directory.Exists(temp)){
                    foreach(var file in owned)if(File.Exists(file))File.Delete(file);
                    if(!Directory.EnumerateFileSystemEntries(temp).Any())Directory.Delete(temp);
                }
            }
        }
    }

    sealed partial class Studio {
        void ChooseWaves(){
            using(var d=new OpenFileDialog{Title="选择一条或多条已录好的音轨",Multiselect=true,Filter="WAV 音频|*.wav"}){
                if(d.ShowDialog(this)==DialogResult.OK)OpenWaves(d.FileNames);
            }
        }
        void OpenWaves(string[] paths){
            if(paths.Length==0)return;
            if(Playing || referenceActive)PauseTransport();
            var kinds=paths.Select(WaveImport.Guess).ToArray();
            Score loaded=null;
            using(var d=Dialog("导入 WAV 音轨",565,415)){
                d.AutoScaleMode=AutoScaleMode.None;
                var title=new Label{Text="每个文件独立一轨，从同一时间开始。",Bounds=new Rectangle(22,19,510,32)};
                var files=new ListBox{Bounds=new Rectangle(24,58,516,175),IntegralHeight=false,BackColor=palette.Panel,ForeColor=palette.Ink,HorizontalScrollbar=true};
                var pick=new ComboBox{Bounds=new Rectangle(112,248,174,32),DropDownStyle=ComboBoxStyle.DropDownList};
                pick.Items.AddRange(new[]{"吉他","贝斯","鼓组","键盘 / 其他","人声"});
                var tempo=new NumericUpDown{Bounds=new Rectangle(445,247,91,32),Minimum=40,Maximum=280,Value=bpm.Value};
                var state=new Label{Text="类型用于后续记谱。将新建工程，并在分轨音频目录保存录音副本。",Bounds=new Rectangle(22,296,520,54)};
                var ok=new StudioButton("导入"){Bounds=new Rectangle(415,357,123,35),AutoSize=false};
                var cancel=new StudioButton("取消"){Bounds=new Rectangle(300,357,101,35),AutoSize=false};
                d.Controls.AddRange(new Control[]{title,files,pick,tempo,state,ok,cancel,
                    new Label{Text="当前轨类型",Bounds=new Rectangle(22,251,90,32)},new Label{Text="BPM",Bounds=new Rectangle(394,251,48,32)}});
                Func<int,string> label=t=>(t+1).ToString("00")+"    "+pick.Items[kinds[t]]+"    /    "+Path.GetFileName(paths[t]);
                for(int t=0;t<paths.Length;t++)files.Items.Add(label(t));
                files.SelectedIndexChanged+=(s,e)=>{if(files.SelectedIndex>=0)pick.SelectedIndex=kinds[files.SelectedIndex];};
                pick.SelectedIndexChanged+=(s,e)=>{
                    int t=files.SelectedIndex;
                    if(t>=0 && pick.SelectedIndex>=0 && kinds[t]!=pick.SelectedIndex){kinds[t]=pick.SelectedIndex;files.Items[t]=label(t);}
                };
                files.SelectedIndex=0;
                CancellationTokenSource cts=null;
                d.FormClosing+=(s,e)=>{if(cts!=null){e.Cancel=true;cts.Cancel();}};
                cancel.Click+=(s,e)=>d.Close();d.CancelButton=cancel;d.AcceptButton=ok;
                ok.Click+=async(s,e)=>{
                    if(cts!=null || !AllowLeave())return;
                    cts=new CancellationTokenSource();
                    ok.Enabled=files.Enabled=pick.Enabled=tempo.Enabled=false;
                    state.Text="正在导入录音…";
                    int speed=(int)tempo.Value;string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"分轨音频");
                    IProgress<int> feedback=new Progress<int>(i=>{if(cts!=null)state.Text="正在导入   "+i+" / "+paths.Length;});
                    try{loaded=await Task.Run(()=>WaveImport.Read(paths,kinds,speed,root,cts.Token,feedback.Report));}
                    catch(OperationCanceledException){state.Text="已取消，当前工程保持不变。";}
                    catch(Exception ex){state.Text="导入未完成 · "+ex.Message;}
                    finally{cts.Dispose();cts=null;ok.Enabled=files.Enabled=pick.Enabled=tempo.Enabled=true;}
                    if(loaded!=null)d.Close();
                };
                d.ShowDialog(this);
            }
            if(loaded==null)return;
            FinishDrafts(!dirty);SetLoadedScore(loaded,null);dirty=true;Checkpoint();
            Status("已导入 "+paths.Length+" 条录音 · 点击进度条定位，空格播放，Ctrl + E 导出");
        }
    }
}
