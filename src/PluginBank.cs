using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Microsoft.Win32;

namespace RiffDesk {
    static class PluginBank {
        [DataContract] sealed class Job{
            [DataMember] public string Mode,Plugin;
            [DataMember] public int Frames;
            [DataMember] public List<int[]> Events=new List<int[]>();
        }
        static string ListPath {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RiffDesk","本机乐器.txt");}}
        public static string[] Known(){return File.Exists(ListPath)?File.ReadAllLines(ListPath):new string[0];}
        public static bool IsPlugin(int track,int tone){return track<4 && tone==Score.PluginIndex(track);}
        public static bool Trusted(string file){
            return !string.IsNullOrEmpty(file) && File.Exists(ListPath) && File.ReadAllLines(ListPath).Contains(file,StringComparer.OrdinalIgnoreCase);
        }
        public static void Trust(string file){
            if(Trusted(file))return;Directory.CreateDirectory(Path.GetDirectoryName(ListPath));File.AppendAllText(ListPath,file+Environment.NewLine,Encoding.UTF8);
        }
        static byte[] Execute(Job job,string state){
            if(!PluginCatalog.IsPluginPath(job.Plugin))throw new FileNotFoundException("请重新选择本机 VST3 乐器。");
            string temp=Path.Combine(Path.GetTempPath(),"RiffVST_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
            string app=AppDomain.CurrentDomain.BaseDirectory;
            try{
                using(var f=File.Create(Path.Combine(temp,"input.json")))new DataContractJsonSerializer(typeof(Job)).WriteObject(f,job);
                if(!string.IsNullOrEmpty(state))File.WriteAllBytes(Path.Combine(temp,"state.bin"),Convert.FromBase64String(state));
                string python=RuntimePaths.Python(false);
                var psi=new ProcessStartInfo(python,"-X utf8 \""+Path.Combine(app,"插件渲染.py")+"\" \""+temp+"\""){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=app};
                using(var proc=Process.Start(psi)){
                    if(!proc.WaitForExit(job.Mode=="edit"?1200000:120000)){proc.Kill();proc.WaitForExit();throw new IOException("插件等待超时。");}
                    if(proc.ExitCode!=0){
                        string err=Path.Combine(temp,"error.txt");
                        throw new IOException(File.Exists(err)?File.ReadAllText(err):"插件未能启动。请检查插件安装和本机 Python 3.12。");
                    }
                }
                return File.ReadAllBytes(Path.Combine(temp,job.Mode=="render"?"output.wav":"state.bin"));
            }finally{
                foreach(string name in new[]{"input.json","state.bin","output.wav","error.txt"})File.Delete(Path.Combine(temp,name));
                if(Directory.GetFileSystemEntries(temp).Length==0)Directory.Delete(temp);
            }
        }
        public static string Configure(string plugin,string state,bool edit){
            return Convert.ToBase64String(Execute(new Job{Mode=edit?"edit":"check",Plugin=plugin},state));
        }
        public static void Mix(Score song,int track,float[] mix){
            var notes=song.PerformedNotes(track).ToArray();if(notes.Length==0)return;
            if(!Trusted(song.Plugins[track]))throw new IOException("请在「音源…」中选择并启用此工程引用的本机插件。");
            var job=new Job{Mode="render",Plugin=song.Plugins[track],Frames=mix.Length};
            int[] drums=DrumMidi.Pitch;double step=Audio.Rate*15.0/song.Bpm;
            var nextStep=new int[6];
            foreach(var n in notes.Reverse()){
                int next=nextStep[n.Row];nextStep[n.Row]=n.StartTick;
                int end=n.StartTick+n.Length*120;
                if(n.Second>0)end=Math.Max(end,n.SecondTick+30);
                if(next>0)end=Math.Min(end,next);
                int pitch=song.Kinds[track]==2?drums[n.Row]:song.Tuning(song.Kinds[track])[n.Row]+n.Fret;
                job.Events.Add(new[]{(int)Math.Round(n.StartTick*step/120),pitch,(int)(PlayingStyle.Strength(n)*1.27)});
                if(n.Second>0){
                    int mid=(int)Math.Round(n.SecondTick*step/120);
                    job.Events.Add(new[]{mid-1,pitch,0});
                    job.Events.Add(new[]{mid,pitch,(int)(n.Second*1.27)});
                }
                job.Events.Add(new[]{Math.Min(mix.Length-1,(int)Math.Round(end*step/120)-(song.Kinds[track]==2?1:0)),pitch,0});
            }
            var sound=Samples.Read(Execute(job,song.PluginStates[track]),1+mix.Length/Audio.Rate);
            for(int i=0;i<Math.Min(sound.Length,mix.Length);i++)mix[i]+=sound[i];
        }
    }
}
