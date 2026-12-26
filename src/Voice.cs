using System;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Speech.AudioFormat;
using System.Collections.Generic;

namespace RiffDesk {
    // Channel vocoder. The lyric supplies changing band energies, the score supplies pitch.
    static class Voice {
        const int Bands=20, Hop=110;
        static double Center(int band){return 95*Math.Pow(8000.0/95,band/(Bands-1.0));}
        sealed class Filter {
            readonly double b,a1,a2;double x1,x2,y1,y2;
            public Filter(double hz) {
                double w=2*Math.PI*hz/Audio.Rate,alpha=Math.Sin(w)/6;
                b=alpha/(1+alpha);a1=-2*Math.Cos(w)/(1+alpha);a2=(1-alpha)/(1+alpha);
            }
            public double Run(double x) {
                double y=b*(x-x2)-a1*y1-a2*y2;x2=x1;x1=x;y2=y1;y1=y;return y;
            }
        }
        static double[,] Analyze(float[] src) {
            var energy=new double[(src.Length+Hop-1)/Hop,Bands];
            for(int b=0;b<Bands;b++){
                var filter=new Filter(Center(b));double smoothed=0;
                for(int i=0;i<src.Length;i++){
                    double x=filter.Run(src[i]);smoothed=.985*smoothed+.015*x*x;
                    if(i%Hop==Hop-1 || i==src.Length-1)energy[i/Hop,b]=Math.Sqrt(smoothed);
                }
            }
            return energy;
        }
        public static double[] Profile(float[] src){
            var e=Analyze(src);var shape=new double[5];double sum=0;
            for(int i=0;i<e.GetLength(0);i++)for(int b=0;b<Bands;b++){shape[b/4]+=e[i,b];sum+=e[i,b];}
            if(sum<.005)throw new InvalidDataException("录音太安静，请选一段清晰的人声。");
            for(int b=0;b<5;b++)shape[b]=.6+Math.Min(1.2,Math.Sqrt(5*shape[b]/sum)*.65);
            return shape;
        }
        static double[,] Pronounce(string lyric) {
            using(var speech=new SpeechSynthesizer())using(var stream=new MemoryStream()){
                var desired=lyric.Any(c=>c>127)?"zh":"en";
                var v=speech.GetInstalledVoices().FirstOrDefault(x=>x.Enabled && x.VoiceInfo.Culture.TwoLetterISOLanguageName==desired);
                if(v!=null)speech.SelectVoice(v.VoiceInfo.Name);
                speech.SetOutputToWaveStream(stream);speech.Speak(lyric);speech.SetOutputToNull();
                var src=Samples.Read(stream.ToArray(),12);int first=0,last=src.Length-1;
                while(first<last && Math.Abs(src[first])<.007)first++;
                while(last>first && Math.Abs(src[last])<.007)last--;
                if(last-first<100)throw new InvalidDataException("该歌词没有可发音的内容，请输入汉字或英文。");
                return Analyze(src.Skip(Math.Max(0,first-150)).Take(last-first+300).ToArray());
            }
        }
        public static void Sing(float[] mix,int start,int count,Hit n,double[] profile,Dictionary<string,double[,]> cache) {
            string word=string.IsNullOrWhiteSpace(n.Lyric)?"啊":n.Lyric;
            double[,] env;if(!cache.TryGetValue(word,out env))cache[word]=env=Pronounce(word);
            double pitch=440*Math.Pow(2,(Score.Strings[4][0]+n.Fret-69)/12.0);
            var filters=Enumerable.Range(0,Bands).Select(b=>new Filter(Center(b))).ToArray();
            double phase=0;var rand=new Random(77+n.Step);
            for(int i=0;i<count;i++){
                double t=i/(double)Audio.Rate;
                double vibrato=n.Feeling==3?.022:n.Feeling==1?.006:.011;
                phase+=pitch*(1+vibrato*Math.Sin(t*32)*Math.Min(1,t*5))/Audio.Rate;phase-=Math.Floor(phase);
                double saw=2*phase-1, noise=2*rand.NextDouble()-1;
                int frame=Math.Min(env.GetLength(0)-1,(int)((long)i*env.GetLength(0)/count));double sample=0;
                for(int b=0;b<Bands;b++){
                    double breath=b>=14?.7:n.Feeling==1?.24:.045;
                    double bright=n.Feeling==2?(.85+b*.055):1;
                    sample+=filters[b].Run(saw*(1-breath)+breath*noise)*env[frame,b]*bright*(profile==null?1:profile[b/4]);
                }
                double attack=Math.Min(1,i/(n.Feeling==1?260.0:60.0));
                mix[start+i]+=(float)(Math.Tanh(sample*28)*.82*attack*Math.Min(1,(count-i)/120.0)*n.Velocity/100);
            }
        }
    }
}
