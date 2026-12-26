using System;
using System.Drawing;
using System.Windows.Forms;
namespace RiffDesk {
    sealed class Palette {
        public static Palette Default(){return new Palette(Color.FromArgb(17,23,32),Color.FromArgb(79,218,194));}
        public readonly Color Paper, Accent, Ink, Panel, Button, Line, Muted, Alternate, OnAccent;
        public readonly Color[] Tracks;
        public static Color Mix(Color a,Color b,int percent){
            int inv=100-percent;
            return Color.FromArgb((a.R*inv+b.R*percent)/100,(a.G*inv+b.G*percent)/100,(a.B*inv+b.B*percent)/100);
        }
        static double Channel(byte value){
            double c=value/255.0;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);
        }
        static double Luminance(Color c){return .2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);}
        public static double Contrast(Color a,Color b){
            double x=Luminance(a)+.05,y=Luminance(b)+.05;return Math.Max(x,y)/Math.Min(x,y);
        }
        public static Color TextOn(Color surface){return Contrast(Color.White,surface)>Contrast(Color.Black,surface)?Color.White:Color.Black;}
        static Color Readable(Color chosen,Color surface,double ratio){
            var end=TextOn(surface);
            for(int i=0;i<100;i+=5){var c=Mix(chosen,end,i);if(Contrast(c,surface)>=ratio)return c;}
            return end;
        }
        public Palette(Color paper,Color accent){
            Paper=paper;Ink=Mix(TextOn(paper),paper,12);Accent=Readable(accent,paper,5.1);OnAccent=TextOn(Accent);
            Panel=Mix(paper,Ink,4);Button=Mix(paper,Ink,9);Alternate=Mix(paper,Accent,3);
            Line=Mix(paper,Ink,39);Muted=Readable(Mix(paper,Ink,66),Panel,4.5);
            Color[] hues={Accent,Color.DeepSkyBlue,Color.DarkOrange,Color.MediumOrchid,Color.MediumSeaGreen};
            Tracks=new Color[hues.Length];
            for(int i=0;i<hues.Length;i++)Tracks[i]=Readable(hues[i],Panel,4.6);
        }
        public void Style(Control c){
            var button=c as Button;
            if(button!=null){
                bool primary=button.DialogResult==DialogResult.OK || button.Text.Contains("▶") ||
                    button.Text=="加载到轨道" || button.Text=="导出…" || button.Text=="加载";
                button.FlatStyle=FlatStyle.Flat;button.UseVisualStyleBackColor=false;
                button.BackColor=primary?Accent:Button;button.ForeColor=primary?OnAccent:Ink;
                button.FlatAppearance.BorderSize=0;
                button.FlatAppearance.MouseOverBackColor=primary?Mix(Accent,OnAccent,8):Mix(Button,Accent,16);
                button.FlatAppearance.MouseDownBackColor=button.FlatAppearance.MouseOverBackColor;
            }else if(c is TextBoxBase || c is ComboBox || c is ListView || c is NumericUpDown){
                c.BackColor=Paper;c.ForeColor=Ink;return;
            }else if(c is Label){
                c.ForeColor=c.Font.Size>=14?Accent:Ink;
            }else if(c is CheckBox){
                c.ForeColor=Ink;
            }else if(c is Form || c is TableLayoutPanel || c is FlowLayoutPanel){
                c.BackColor=(c is FlowLayoutPanel)?Panel:Paper;c.ForeColor=Ink;
            }
            foreach(Control child in c.Controls)Style(child);
        }
    }
}
