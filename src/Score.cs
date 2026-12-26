using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Collections.Generic;

namespace RiffDesk {
    [DataContract]
    public class Hit {
        [DataMember] public int Track;
        [DataMember] public int Step;
        [DataMember] public int Row;
        [DataMember] public int Fret;
        [DataMember] public int Length;
        [DataMember] public int Velocity;
        [DataMember(EmitDefaultValue=false)] public string Lyric;
        [DataMember] public int Feeling;
        [DataMember(EmitDefaultValue=false)] public int Technique;
        [DataMember(EmitDefaultValue=false)] public int Second;
        [DataMember(EmitDefaultValue=false)] public int Pulse, SecondPulse, DrumCheck, VocalCheck;
        public int StartTick {get{return Math.Max(0,Step*120+Pulse);}}
        public int SecondTick {get{return Step*120+60+SecondPulse;}}
        [DataMember(EmitDefaultValue=false)] public int Review, Suggestion, SuggestLength;
        public bool Flagged {get{return Review!=0 || Suggestion!=0;}}
        public void ClearReview(){Review=Suggestion=SuggestLength=DrumCheck=VocalCheck=0;}
        public Hit Clone(){return (Hit)MemberwiseClone();}
        public void CopyStyle(Hit source){
            Lyric=source.Lyric;Feeling=source.Feeling;
            Technique=source.Technique;Second=source.Second;Pulse=source.Pulse;SecondPulse=source.SecondPulse;
        }
    }

    [DataContract]
    public class Score {
        [DataMember] public int Version = 2;
        public const int MaxBars=512;
        [DataMember] public int Bpm = 120;
        [DataMember] public int Bars = 1;
        [DataMember] public int[] Tone = Enumerable.Range(0,5).Select(RiffDesk.Samples.DefaultTone).ToArray();
        [DataMember] public bool[] Mute = new bool[5];
        [DataMember] public bool[] Solo = new bool[5];
        [DataMember] public int[] GainDb = new int[5];
        [DataMember] public string[] Samples = new string[10];
        [DataMember] public int[] Roots = {60,40,36,60,60,60,60,60,60,60};
        [DataMember] public double[] VoiceProfile;
        [DataMember] public string[] Plugins=new string[4], PluginStates=new string[4];
        [DataMember] public List<Hit> Notes = new List<Hit>();
        public static readonly string[] Tracks = {"电吉他", "电贝斯", "鼓机", "合成器", "人声"};
        public static readonly string[][] Tones = {
            new []{"干净拨弦", "过载节奏", "短促闷音","实录吉他","实录过载","自定义 WAV","VST3 乐器"},
            new []{"圆润指弹", "拨片贝斯", "合成低音","实录贝斯","自定义 WAV","VST3 乐器"},
            new []{"摇滚鼓组", "电子鼓组","实录鼓组","自定义鼓组","VST3 乐器"},
            new []{"明亮锯齿","脉冲主音","柔和铺底","自定义 WAV","VST3 乐器","电钢琴","风琴","弦乐合奏"}, new []{"歌声合成"}
        };
        // Open pitches are shared by guitar or bass tracks in this project.
        [DataMember(EmitDefaultValue=false)] public int[] GuitarTuning, BassTuning;
        [DataMember(EmitDefaultValue=false)] public string ReferenceFile;
        [DataMember(EmitDefaultValue=false)] public string[] OriginalInputs;
        [DataMember(EmitDefaultValue=false)] public double ReferenceOrigin;
        [DataMember(EmitDefaultValue=false)] public bool MixedRecording;
        [DataMember(EmitDefaultValue=false)] public string BeatSummary;
        [DataMember(EmitDefaultValue=false)] public double? BeatOriginHint;
        [DataMember(EmitDefaultValue=false)] public int ReferenceBpm;
        [DataMember(EmitDefaultValue=false)] public string[] StemFiles;
        [DataMember(EmitDefaultValue=false)] public string[] AlternateStems;
        [DataMember(EmitDefaultValue=false)] public bool ClarityOn;
        [DataMember(EmitDefaultValue=false)] public int ClarityRevision;
        [DataMember(EmitDefaultValue=false)] public bool[] UseStem;
        [DataMember(EmitDefaultValue=false)] public int[][] StemPeaks;
        [DataMember(EmitDefaultValue=false)] public int[][] StemMap;
        [DataMember(EmitDefaultValue=false)] public double SourceDuration;
        [DataMember(EmitDefaultValue=false)] public string SeparationInfo, DrumAnalysis, VocalAnalysis;
        [DataMember(EmitDefaultValue=false)] public bool ClassicVocal;
        [DataMember(EmitDefaultValue=false)] public int[][] RhythmHints;
        [DataMember(EmitDefaultValue=false)] public int RhythmTrack;
        [DataMember(EmitDefaultValue=false)] public DrumLayers DrumKit;
        [DataMember(EmitDefaultValue=false)] public int PlaybackRevision=1;
        internal int StemStartBar;
        public int RecordingTempo {get{return ReferenceBpm>0?ReferenceBpm:Bpm;}}
        public int FirstNotation(){
            return Enumerable.Range(0,Kinds.Length).FirstOrDefault(t=>Kinds[t]<=2 && Notes.Any(n=>n.Track==t));
        }
        // A read-only, single-track audition does not need to serialize all notes,
        // mixer settings and wave peaks. Only the playback arrays are private.
        internal Score BeatPreview(int t,int mode){
            var clip=(Score)MemberwiseClone();
            bool guitarPair=mode==7 && Kinds[t]==0;
            bool vocalGroup=mode==8 && Kinds[t]==4;
            if(mode>=3 && !guitarPair && !vocalGroup){
                if(DrumKit==null || DrumKit.Track!=t || mode>6)throw new InvalidDataException("找不到对应鼓件。");
                clip=DrumKit.MixerDraft(this);t=mode-3;
            }
            if(!clip.HasStem(t))throw new InvalidDataException("本轨未关联录音。");
            int count=clip.Kinds.Length;
            clip.DrumKit=null;clip.Notes=new List<Hit>();
            clip.Solo=new bool[count];clip.Solo[t]=true;clip.Mute=new bool[count];
            clip.GainDb=new int[count];clip.UseStem=new bool[count];clip.UseStem[t]=true;
            if(guitarPair || vocalGroup){
                for(int i=0;i<count;i++)if(clip.Kinds[i]==Kinds[t] && clip.HasStem(i)){
                    clip.Solo[i]=true;clip.UseStem[i]=true;
                }
            }
            return clip;
        }
        public void PreferRecordings(bool migrate){
            if(StemFiles==null)return;
            for(int t=0;t<Kinds.Length;t++){
                if(!HasStem(t))continue;
                // Preserve explicitly assigned VST and sample tracks in legacy projects.
                int plugin=PluginIndex(Kinds[t]);
                if(migrate && plugin>=0 && (Tone[t]==plugin || Tone[t]==plugin-1))continue;
                UseStem[t]=true;
            }
            PlaybackRevision=1;
        }
        public bool HasStem(int track){
            return StemFiles!=null && !string.IsNullOrEmpty(StemFiles[track]);
        }
        public bool FromRecording(int track){
            return HasStem(track) && UseStem[track];
        }
        public int Peak(int track,double beginBar,double endBar){
            if(StemPeaks==null || StemPeaks[track]==null || SourceDuration<=0)return 0;
            var data=StemPeaks[track];double factor=data.Length/SourceDuration;
            double seconds=240.0/(ReferenceBpm==0?Bpm:ReferenceBpm);
            int start=(int)Math.Floor((ReferenceOrigin+beginBar*seconds)*factor);
            int end=(int)Math.Ceiling((ReferenceOrigin+endBar*seconds)*factor);
            int peak=0;
            for(int i=Math.Max(0,start);i<Math.Min(data.Length,end);i++)peak=Math.Max(peak,data[i]);
            return peak;
        }
        public int[] Tuning(int kind) {
            if(kind==0 && GuitarTuning!=null)return GuitarTuning;
            if(kind==1 && BassTuning!=null)return BassTuning;
            return Strings[kind];
        }
        public string[] RowLabels(int kind) {
            if(kind>1 || (kind==0?GuitarTuning:BassTuning)==null)return Rows[kind];
            string[] names={"C","C♯","D","D♯","E","F","F♯","G","G♯","A","B♭","B"};
            return Tuning(kind).Select((pitch,i)=>(i+1)+" 弦 · "+names[pitch%12]).ToArray();
        }
        static bool ValidTuning(int[] values,int count){
            return values==null || (values.Length==count && values.All(p=>p>=16 && p<=90)
                && Enumerable.Range(1,count-1).All(i=>values[i]<values[i-1]));
        }
        public static readonly int[][] Strings = {new []{64,59,55,50,45,40}, new []{43,38,33,28},null,new []{36},new []{36}};
        public static readonly string[][] Rows = {
            new []{"1 弦 · E","2 弦 · B","3 弦 · G","4 弦 · D","5 弦 · A","6 弦 · E"},
            new []{"1 弦 · G","2 弦 · D","3 弦 · A","4 弦 · E"},
            new []{"吊镲","开镲","闭镲","通鼓","军鼓","底鼓"}, new []{"旋律"}, new []{"演唱"}
        };
        [DataMember(EmitDefaultValue=false)] public int[] GenericTracks;
        [DataMember] public int[] Kinds={0,1,2,3,4};
        [DataMember] public string[] Names=(string[])Tracks.Clone();
        public int Slot(int track,int row){
            if(Version==4)return track*6+(Kinds[track]==2?row:0);
            return track<5?RiffDesk.Samples.Slot(track,row):10+6*(track-5)+(Kinds[track]==2?row:0);
        }
        public bool IsAudible(int track){
            return !Mute[track] && GainDb[track]>-60 && (Solo[track] || Array.IndexOf(Solo,true)<0);
        }
        public int AddInstrument(int kind,string name){
            if(kind<0 || kind>3 || string.IsNullOrWhiteSpace(name))throw new ArgumentException("请选择乐器类型并输入轨道名称。");
            int t=Kinds.Length,count=t+1;
            Array.Resize(ref Kinds,count);Array.Resize(ref Names,count);Kinds[t]=kind;Names[t]=name.Trim();
            Array.Resize(ref Mute,count);Array.Resize(ref Tone,count);Tone[t]=RiffDesk.Samples.DefaultTone(kind);
            Array.Resize(ref Solo,count);Array.Resize(ref GainDb,count);
            if(StemFiles!=null){Array.Resize(ref StemFiles,count);Array.Resize(ref UseStem,count);}
            if(AlternateStems!=null)Array.Resize(ref AlternateStems,count);
            if(StemMap!=null)Array.Resize(ref StemMap,count);
            if(StemPeaks!=null)Array.Resize(ref StemPeaks,count);
            Array.Resize(ref Plugins,count);Array.Resize(ref PluginStates,count);
            Array.Resize(ref Samples,Version==4?6*count:10+6*(count-5));Array.Resize(ref Roots,Samples.Length);
            if(Version!=4)Version=3;return t;
        }
        public int[] Instruments(){return Enumerable.Range(0,Kinds.Length).Where(i=>Kinds[i]!=4).ToArray();}
        public static int PluginIndex(int kind){return Array.IndexOf(Tones[kind],"VST3 乐器");}
        public Hit At(int track,int row,int step) {
            return Notes.Find(n => n.Track==track && n.Row==row && n.Step==step);
        }
        public void Put(int track,int row,int step,int fret,int length,int velocity) {
            var n=At(track,row,step);
            if(n==null) { n=new Hit(); Notes.Add(n); }
            n.ClearReview();n.Pulse=n.SecondPulse=0;n.Track=track; n.Row=row; n.Step=step; n.Fret=fret; n.Length=length; n.Velocity=velocity;
        }
        // A late double and the next early stroke may straddle the same tick.
        // Keep their order and a short retrigger gap without changing the written notes.
        public IEnumerable<Hit> PerformedNotes(int track=-1){
            int[,] earliest=new int[Kinds.Length,6];
            foreach(var hit in Notes.Where(h=>track<0 || h.Track==track).OrderBy(h=>h.Step)){
                var n=hit;
                if(Kinds[n.Track]==2){
                    int start=earliest[n.Track,n.Row];
                    if(n.StartTick<start){n=hit.Clone();n.Pulse=start-n.Step*120;}
                    earliest[n.Track,n.Row]=n.Second>0?n.SecondTick+4:0;
                }
                yield return n;
            }
        }
        public static Score Demo() {
            var s=new Score();
            foreach(int i in new[]{0,2,3,6,8,10,12,14}) {
                int f=i<8?0:(i<12?3:5);
                s.Put(0,5,i,f,1,90); s.Put(0,4,i,f+2,1,74);
                s.Put(1,3,i,f,1,88); s.Put(2,5,i,0,1,90);
            }
            for(int i=0;i<16;i+=2) s.Put(2,2,i,0,1,i%4==0?80:54);
            s.Put(2,4,4,0,1,98); s.Put(2,4,12,0,1,98);
            return s;
        }
        void Validate() {
            // An incomplete first bar may begin before the recording. Legacy
            // scores allowed up to one second either side of the file start.
            double lower=-Math.Max(1.0,240.0/Math.Max(40,RecordingTempo)+.00051);
            if(double.IsNaN(ReferenceOrigin) || ReferenceOrigin>1 || ReferenceOrigin<lower ||
                (BeatOriginHint.HasValue && (double.IsNaN(BeatOriginHint.Value) || BeatOriginHint>1 || BeatOriginHint<lower)) ||
                (ReferenceBpm!=0 && (ReferenceBpm<40 || ReferenceBpm>280)))
                throw new InvalidDataException("原曲的时间定位无效。");
            if(RhythmHints!=null && (RhythmHints.Length>MaxBars*4 || RhythmHints.Any(h=>h==null || h.Length!=3 ||
                h[0]<0 || h[1]<=h[0] || h[1]>16*MaxBars || (h[2]!=0 && (h[2]<40 || h[2]>280)))))
                throw new InvalidDataException("节奏复核位置无效。");
            if(!ValidTuning(GuitarTuning,6) || !ValidTuning(BassTuning,4))throw new InvalidDataException("工程的弦乐器调弦无效。");
            if(Version==1 && Tone!=null && Tone.Length==3 && Mute!=null && Mute.Length==3) { Array.Resize(ref Tone,5); Array.Resize(ref Mute,5); Samples=new string[10]; Roots=new Score().Roots; Version=2; }
            if(Plugins==null)Plugins=new string[4]; if(PluginStates==null)PluginStates=new string[4];
            if(Version==2){Kinds=new[]{0,1,2,3,4};Names=(string[])Tracks.Clone();}
            if(Kinds==null || Names==null || Kinds.Length<(Version==4?1:5) || Names.Length!=Kinds.Length)throw new InvalidDataException("轨道列表无效。");
            int count=Kinds.Length;
            if(StemFiles!=null && (StemFiles.Length!=count || UseStem==null || UseStem.Length!=count ||
                StemFiles.Any(f=>f!=null && !string.Equals(Path.GetExtension(f),".wav",StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException("分轨录音信息无效。");
            if(ClarityOn && AlternateStems==null || AlternateStems!=null && (StemFiles==null ||
                AlternateStems.Length!=count || Enumerable.Range(0,count).Any(i=>
                (AlternateStems[i]==null)!=(StemFiles[i]==null) || AlternateStems[i]!=null &&
                !string.Equals(Path.GetExtension(AlternateStems[i]),".wav",StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException("净听版本的分轨录音信息无效。");
            if(StemFiles==null)UseStem=null;
            if(DrumKit!=null)DrumKit.Validate(this);
            PartEdit.Validate(this);
            if(double.IsNaN(SourceDuration) || SourceDuration<0 || SourceDuration>86400 ||
               StemPeaks!=null && (StemPeaks.Length!=count || StemPeaks.Any(a=>a!=null && (a.Length<1 || a.Length>8192 || a.Any(v=>v<0 || v>100)))))
                throw new InvalidDataException("分轨波形数据无效。");
            if(Solo==null)Solo=new bool[count];
            if(GainDb==null)GainDb=new int[count];
            if(Solo.Length!=count || GainDb.Length!=count || GainDb.Any(db=>db < -60 || db > 6))
                throw new InvalidDataException("工程的混音设置无效。");
            for(int t=0;t<count;t++)if((Version==4?Kinds[t]<0 || Kinds[t]>4:t<5?Kinds[t]!=t:Kinds[t]<0 || Kinds[t]>3) || string.IsNullOrWhiteSpace(Names[t]))throw new InvalidDataException("乐器类型无效。");
            int pluginCount=Version==2?4:count;
            if(Plugins.Length!=pluginCount || PluginStates.Length!=pluginCount)throw new InvalidDataException("插件轨道数据无效。");
            if((Version!=2 && Version!=3 && Version!=4) || Bpm<40 || Bpm>280 || Bars<1 || Bars>MaxBars || Tone==null || Tone.Length!=count ||
               Mute==null || Mute.Length!=count || Notes==null || Notes.Count>(long)Bars*16*6*count || Samples==null || Samples.Length!=(Version==4?count*6:10+6*(count-5)) || Roots==null || Roots.Length!=Samples.Length)
                throw new InvalidDataException("工程格式或参数无法识别。");
            if(VoiceProfile!=null && VoiceProfile.Length!=5) throw new InvalidDataException("参考音色数据无效。");
            for(int t=0;t<count;t++) if(Tone[t]<0 || Tone[t]>=Tones[Kinds[t]].Length) throw new InvalidDataException("未知音色。");
            var keys=new HashSet<int>();
            foreach(var n in Notes) {
                if(n==null || n.Track<0 || n.Track>=count || n.Row<0 || n.Row>=Rows[Kinds[n.Track]].Length ||
                   n.Step<0 || n.Step>=Bars*16 || n.Fret<0 || n.Fret>(Kinds[n.Track]>=3?60:24) || n.Feeling<0 || n.Feeling>3 || (n.Lyric!=null && n.Lyric.Length>24) || n.Length<1 || n.Length>16 ||
                   (Kinds[n.Track]!=2 && (n.DrumCheck!=0 || n.SecondPulse!=0 ||
                     (Kinds[n.Track]!=0 && Kinds[n.Track]!=4 && n.Pulse!=0))) ||
                   n.VocalCheck<0 || n.VocalCheck>7 || (n.VocalCheck!=0 && Kinds[n.Track]!=4) ||
                   n.DrumCheck<0 || n.DrumCheck>1 || n.Pulse< -59 || n.Pulse>59 ||
                   (n.Second==0?n.SecondPulse!=0:n.Pulse< -29 || n.Pulse>29 || n.SecondPulse< -29 || n.SecondPulse>29) ||
                   (n.SuggestLength!=0 && (n.SuggestLength<2 || n.SuggestLength>16 || n.Suggestion<4 || n.Suggestion>5)) ||
                   (n.Flagged && (Kinds[n.Track]!=0 || n.Review<0 || n.Review>63 ||
                     (n.Suggestion!=0 && (n.Suggestion<4 || n.Suggestion>6)))) ||
                   !PlayingStyle.Valid(n,Kinds[n.Track]) || n.Velocity<1 || n.Velocity>100 || !keys.Add((n.Step*count+n.Track)*6+n.Row))
                    throw new InvalidDataException("工程含有无效音符。");
            }
        }
        public byte[] Encode() {
            using(var m=new MemoryStream()) { new DataContractJsonSerializer(typeof(Score)).WriteObject(m,this); return m.ToArray(); }
        }
        public static Score Decode(byte[] bytes) {
            using(var m=new MemoryStream(bytes)) {
                var s=(Score)new DataContractJsonSerializer(typeof(Score)).ReadObject(m);
                s.Validate(); return s;
            }
        }
        public static void WriteSafe(string path,byte[] data) {
            string temp=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),Guid.NewGuid().ToString("N")+".tmp");
            try {
                File.WriteAllBytes(temp,data);
                if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
    }
}
