using System;
using System.IO;
using System.Linq;
using System.Text;

namespace RiffDesk {
    static class Audio {
        public const int Rate=22050;
        const double Circle=Math.PI*2;
        static int Frame(double step,int bpm) {return (int)Math.Round(step*Rate*15/bpm);}
        public static MemoryStream PlaybackStream(byte[] wav,int bar,int bpm){
            if(bar==0)return new MemoryStream(wav,false);
            int rate=BitConverter.ToInt32(wav,24),align=BitConverter.ToInt16(wav,32);
            int offset=44+align*(int)Math.Round(bar*240.0*rate/bpm),length=wav.Length-offset;
            var clip=new MemoryStream(length+44);
            clip.Write(wav,0,44);clip.Write(wav,offset,length);
            using(var writer=new BinaryWriter(clip,Encoding.ASCII,true)){
                clip.Position=4;writer.Write(length+36);clip.Position=40;writer.Write(length);
            }
            clip.Position=0;return clip;
        }
        public static byte[] Render(Score score) {
            return StemStream.Needed(score)?StemStream.Render(score):RenderInstruments(score);
        }
        internal static byte[] RenderInstruments(Score score,System.Threading.CancellationToken token=default(System.Threading.CancellationToken)){
            int end=Frame(score.Bars*16,score.Bpm);
            var mix=new float[end];
            var gains=new float[score.Kinds.Length];
            for(int track=0;track<gains.Length;track++){
                if(!score.IsAudible(track))continue;
                float level=(float)Math.Pow(10,score.GainDb[track]/20.0);
                if(!score.FromRecording(track))gains[track]=level;
            }
            float[] scratch=null;
            var ordered=score.PerformedNotes().ToArray();
            Array.Reverse(ordered);
            var next=new int[score.Kinds.Length,6];
            var samples=new System.Collections.Generic.Dictionary<string,float[]>();
            var words=new System.Collections.Generic.Dictionary<string,double[,]>();
            var previous=new System.Collections.Generic.Dictionary<Hit,int>();
            var sameString=new Hit[score.Kinds.Length,6];
            for(int i=ordered.Length-1;i>=0;i--){
                var current=ordered[i];
                if(current.Technique==3 && sameString[current.Track,current.Row]!=null)
                    previous[current]=sameString[current.Track,current.Row].Fret;
                sameString[current.Track,current.Row]=current;
            }
            foreach(var written in ordered) {
                token.ThrowIfCancellationRequested();
                var n=written;
                if(written.Technique==10 || written.Technique==11){n=written.Clone();n.Velocity=PlayingStyle.Strength(written);}
                int kind=score.Kinds[n.Track];
                float gain=gains[n.Track];
                if(gain==0 || PluginBank.IsPlugin(kind,score.Tone[n.Track])) continue;
                int start=Frame(n.StartTick/120.0,score.Bpm), tone=Samples.EffectiveTone(score,n);
                int limit=next[n.Track,n.Row]==0?end:next[n.Track,n.Row];
                next[n.Track,n.Row]=start;
                int tail=kind==2?(int)(Rate*(n.Row<2?.7:.32)):Frame(n.Length,score.Bpm);
                if(kind==2 && tone>=2) tail=Rate*3;
                int count=Math.Min(limit-start,tail);
                int mid=0;
                if(n.Second>0){mid=Frame(n.SecondTick/120.0,score.Bpm);count=Math.Min(count,mid-start);}
                var random=new Random(17+n.Row*391+n.Step*31+n.Track);
                // Apply gain after synthesis to preserve velocity-dependent sample selection.
                float[] target=mix;
                int offset=start;
                if(kind<2 && n.Technique>0){
                    int prior=previous.ContainsKey(n)?previous[n]:-1;
                    double factor=n.Technique==3 && prior>n.Fret?Math.Pow(2,(prior-n.Fret)/12.0):1.15;
                    int size=(int)Math.Ceiling(count*factor)+2;
                    if(scratch==null || scratch.Length<size)scratch=new float[size];
                    else Array.Clear(scratch,0,size);
                    if(tone>=3)Samples.Mix(scratch,0,size,n,score,samples);
                    else StringSound(scratch,0,size,n,tone,random,kind,score.Tuning(kind)[n.Row]);
                    Perform(mix,start,count,n,prior,scratch,size,gain);
                    continue;
                }
                if(gain!=1){
                    if(scratch==null || scratch.Length<count)scratch=new float[count];
                    else Array.Clear(scratch,0,count);
                    target=scratch;offset=0;
                }
                if(kind==4 && MelodyOnly(score,n)) Synth(target,offset,count,n,5);
                else if(kind==4) Voice.Sing(target,offset,count,n,score.VoiceProfile,words);
                else if((kind==0 && tone>=3) || (kind==1 && tone>=3) || (kind==2 && tone>=2) || (kind==3 && tone==3))
                    Samples.Mix(target,offset,count,n,score,samples);
                else if(kind==3) Synth(target,offset,count,n,tone);
                else if(kind==2) Drum(target,offset,count,n,tone,random);
                else StringSound(target,offset,count,n,tone,random,kind,score.Tuning(kind)[n.Row]);
                if(gain!=1)for(int i=0;i<count;i++)mix[start+i]+=scratch[i]*gain;
                if(mid>0 && mid<limit){
                    var extra=PlayingStyle.Grace(n);
                    count=Math.Min(tail,limit-mid);
                    if(scratch==null || scratch.Length<count)scratch=new float[count];
                    else Array.Clear(scratch,0,count);
                    if(tone>=2)Samples.Mix(scratch,0,count,extra,score,samples);
                    else Drum(scratch,0,count,extra,tone,random);
                    for(int i=0;i<count;i++)mix[mid+i]+=scratch[i]*gain;
                }
            }
            for(int t=0;t<score.Kinds.Length;t++){
                token.ThrowIfCancellationRequested();
                if(gains[t]==0 || !PluginBank.IsPlugin(score.Kinds[t],score.Tone[t]))continue;
                if(gains[t]==1){PluginBank.Mix(score,t,mix);continue;}
                if(scratch==null || scratch.Length!=end)scratch=new float[end];
                else Array.Clear(scratch,0,end);
                PluginBank.Mix(score,t,scratch);
                for(int i=0;i<end;i++)mix[i]+=scratch[i]*gains[t];
            }
            using(var m=new MemoryStream(44+end*2))
            using(var w=new BinaryWriter(m)) {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36+end*2); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate*2); w.Write((short)2); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(end*2);
                for(int i=0;i<end;i++) w.Write((short)(30000*Math.Tanh(mix[i])));
                return m.ToArray();
            }
        }
        static bool MelodyOnly(Score score,Hit note){
            return string.IsNullOrWhiteSpace(note.Lyric);
        }
        public static float PeakAt(byte[] wav,double second){
            if(wav==null || wav.Length<46)return 0;
            int bps=BitConverter.ToInt32(wav,28);
            int start=44+2*(int)Math.Max(0,Math.Min((wav.Length-44)/2,second*bps/2));
            int end=Math.Min(wav.Length,start+bps/25),peak=0;
            for(int i=start;i+1<end;i+=2)peak=Math.Max(peak,Math.Abs((int)(short)(wav[i]|(wav[i+1]<<8))));
            return peak/32768f;
        }
        // Source recordings bypass this path. Change the playback rate of a
        // single rendered note for pitch curves, leaving the project clock alone.
        static void Perform(float[] mix,int start,int count,Hit hit,int previous,float[] sound,int size,float gain){
            double pos=0,low=0;
            int art=hit.Technique;
            for(int i=0;i<count && pos<size-1;i++){
                double time=i/(double)Rate,amount=0,level=1;
                double pct=i/(double)Math.Max(1,count-1);
                int left=(int)pos;
                double v=sound[left]+(sound[left+1]-sound[left])*(pos-left);
                if(art==4 || art==5){
                    double p=Math.Max(0,Math.Min(1,(pct-.14)/.49));
                    amount=(art-3)*p*p*(3-2*p);
                }else if(art==6)amount=.28*Math.Sin(time*Circle*5.5)*Math.Min(1,time/.065);
                else if(art==3 && previous>=0){
                    double p=Math.Min(1,Math.Max(time/.105,pct/.65));
                    amount=(previous-hit.Fret)*(1-p*p*(3-2*p));
                }
                if(art==1 || art==2 || art==3 || art==9){
                    level=(art==2?.79:art==9?.95:.88)*Math.Min(1,time/(art==9?.002:.009));
                }else if(art==7){
                    low+=.34*(v-low);v=.8*low+.2*v;level=1.1*Math.Exp(-time/.052);
                }else if(art==8){
                    low+=.08*(v-low);v-=low;level=Math.Exp(-time/.016);
                }
                mix[start+i]+=(float)(v*gain*level*Math.Min(1,(count-i)/64.0));
                pos+=amount==0?1:Math.Pow(2,amount/12);
            }
        }
        static void Synth(float[] mix,int start,int count,Hit n,int tone){
            double hz=440*Math.Pow(2,(36+n.Fret-69)/12.0), phase=0,low=0;
            for(int i=0;i<count;i++){
                phase+=hz/Rate;phase-=Math.Floor(phase);
                double wave=tone==1?(phase<.32?.57:-.35):tone==2?(Math.Sin(phase*Circle)+.35*Math.Sin(phase*Circle*2))*.6:2*phase-1;
                double seconds=i/(double)Rate,angle=phase*Circle;
                if(tone==5)wave=(Math.Sin(angle+1.4*Math.Exp(-seconds*6)*Math.Sin(2*angle))+.18*Math.Sin(3*angle))*Math.Exp(-seconds*1.7);
                if(tone==6)wave=.55*Math.Sin(angle)+.26*Math.Sin(2*angle)+.16*Math.Sin(3*angle)+.08*Math.Sin(4*angle);
                if(tone==7)wave=(wave+.55*(2*((seconds*hz*1.003)%1)-1)+.45*(2*((seconds*hz*.997)%1)-1))*.48*Math.Min(1,seconds*10);
                low+=(wave-low)*(tone==2?.12:.28);double fade=Math.Min(1,i/(tone==2?1600.0:70))*Math.Min(1,(count-i)/200.0);
                mix[start+i]+=(float)(low*fade*n.Velocity*.006);
            }
        }
        static void StringSound(float[] mix,int start,int count,Hit n,int tone,Random rand,int kind,int openPitch) {
            double hz=440*Math.Pow(2,(openPitch+n.Fret-69)/12.0);
            int size=Math.Max(2,(int)Math.Round(Rate/hz-.5));
            var delay=new double[size]; double mean=0;
            for(int i=0;i<size;i++) {delay[i]=2*rand.NextDouble()-1; mean+=delay[i];}
            for(int i=0;i<size;i++) delay[i]-=mean/size;
            bool bass=kind==1; int head=0;
            double damping=!bass && tone==2?.95:.998, phase=0, inc=Circle*hz/Rate;
            for(int i=0;i<count;i++) {
                int k=head+1==size?0:head+1; double pluck=delay[head];
                delay[head]=.5*damping*(pluck+delay[k]); head=k;
                double fundamental=Math.Sin(phase); phase+=inc;
                double v;
                if(bass) v=tone==2 ? .5*fundamental+.1*Math.Sin(phase*2)+.08*Math.Sin(phase*3)
                    : .46*fundamental+(tone==1?.68:.32)*pluck;
                else {
                    v=.8*pluck+.14*fundamental;
                    if(tone!=0) v=.57*Math.Tanh(4.5*v);
                }
                double fade=Math.Min(1,i/32.0)*Math.Min(1,(count-i)/96.0);
                double env=Math.Exp(-i/(Rate*(!bass && tone==2?.065:.8)));
                mix[start+i]+=(float)(v*fade*env*n.Velocity/100);
            }
        }
        static void Drum(float[] mix,int start,int count,Hit n,int tone,Random rand) {
            double phase=0,previous=0;
            for(int i=0;i<count;i++) {
                double t=i/(double)Rate, noise=rand.NextDouble()*2-1;
                double high=(noise-previous)*.5; previous=noise;
                double v;
                if(n.Row==5 || n.Row==3) {
                    double floor=n.Row==5?(tone==0?54:44):115;
                    phase+=Circle*(floor+130*Math.Exp(-t*45))/Rate;
                    v=Math.Sin(phase)*Math.Exp(-t*(tone==0?16:10))+.18*noise*Math.Exp(-t*200);
                } else if(n.Row==4) v=(.56*noise+.4*Math.Sin(Circle*(tone==0?177:215)*t))*Math.Exp(-t*21);
                else {
                    double decay=n.Row==2?95:(n.Row==1?13:7);
                    v=(.48*high+.09*Math.Sin(Circle*3983*t)*Math.Sin(Circle*5711*t))*Math.Exp(-t*decay);
                }
                mix[start+i]+=(float)(v*.85*n.Velocity/100*Math.Min(1,(count-i)/60.0));
            }
        }
    }
}
