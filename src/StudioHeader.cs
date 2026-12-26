using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;

namespace RiffDesk {
    // The lower strip is a project-wide scrubber. Commit one seek on release
    // so dragging across a long song never opens hundreds of audio devices.
    sealed class StageHeader : Control {
        public Palette Colors=Palette.Default();
        public string ProjectTitle="";
        public Action<int> Seek;
        public int Steps=16;
        public float Level {get; private set;}
        int step, tempo=120, preview=-1;
        bool running;
        public StageHeader(){
            DoubleBuffered=true;ResizeRedraw=true;
            AccessibleName="播放进度，拖动底部进度条跳转";
        }
        public void SetTransport(int current,int bpm,bool playing,float peak){
            step=current;tempo=Math.Max(1,bpm);running=playing;
            Level=Math.Max(0,Math.Min(1,peak));Invalidate();
        }
        int Px(int n){return LogicalToDeviceUnits(n);}
        int Locate(int x){
            return Math.Max(0,Math.Min(Steps-1,(int)Math.Round((x-Px(18))*Steps/(double)Math.Max(1,Width-Px(36)))));
        }
        protected override void OnMouseDown(MouseEventArgs e){
            base.OnMouseDown(e);
            if(e.Button==MouseButtons.Left && e.Y>=Height-Px(18)){Capture=true;preview=Locate(e.X);Invalidate();}
        }
        protected override void OnMouseMove(MouseEventArgs e){
            base.OnMouseMove(e);Cursor=Capture || e.Y>=Height-Px(18)?Cursors.Hand:Cursors.Default;
            if(Capture && preview>=0){preview=Locate(e.X);Invalidate();}
        }
        protected override void OnMouseUp(MouseEventArgs e){
            base.OnMouseUp(e);if(preview<0)return;
            int target=Locate(e.X);preview=-1;Capture=false;Invalidate();if(Seek!=null)Seek(target);
        }
        protected override void OnMouseCaptureChanged(EventArgs e){
            base.OnMouseCaptureChanged(e);if(!Capture){preview=-1;Invalidate();}
        }
        void Write(Graphics g,string text,Font font,Color color,int left,int width){
            if(width>0)TextRenderer.DrawText(g,text,font,new Rectangle(left,0,width,Height-Px(13)),color,
                TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix);
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;var p=Colors;g.Clear(p.Paper);
            int shown=preview<0?step:preview, pad=Px(18), width=Width-2*pad, y=Height-Px(10);
            int x=pad+(int)Math.Round(width*shown/(double)Math.Max(1,Steps));
            using(var fg=new SolidBrush(p.Accent))
            using(var dim=new SolidBrush(Palette.Mix(p.Paper,p.Ink,20)))
            using(var logo=new Font(Font.FontFamily,14,FontStyle.Bold))
            using(var clock=new Font("Consolas",14,FontStyle.Bold)){
                g.FillRectangle(dim,pad,y,width,Px(3));g.FillRectangle(fg,pad,y,x-pad,Px(3));
                g.FillEllipse(fg,x-Px(5),y-Px(3),Px(10),Px(10));
                int[] profile={8,18,12,26,15,7};
                for(int i=0;i<profile.Length;i++)g.FillRectangle(fg,pad+i*Px(4),Px(24)-Px(profile[i])/2,Px(2),Px(profile[i]));
                Write(g,"RiffDesk",logo,p.Ink,Px(52),Px(104));
                Write(g,ProjectTitle,Font,p.Muted,Px(164),Width-Px(653));
                double time=shown*15.0/tempo;
                string stamp=String.Format("{0:00}:{1:00}.{2}",(int)time/60,(int)time%60,(int)(time*10)%10);
                Write(g,preview>=0?"定位":running?"播放中":"就绪",Font,p.Accent,Width-Px(470),Px(60));
                Write(g,stamp,clock,p.Ink,Width-Px(402),Px(126));
                Write(g,String.Format("{0} 小节  {1}.{2} 拍",1+shown/16,1+shown%16/4,1+shown%4),Font,p.Muted,Width-Px(268),Px(143));
                for(int i=0;i<16;i++)g.FillRectangle(i<Level*16?fg:dim,Width-Px(114)+Px(i*6),Px(17),Px(4),Px(14));
            }
        }
    }
    sealed partial class Studio {
        static string SettingsFile{get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RiffDesk","display.txt");}}
        readonly string settingsFile;
        Palette palette;
        bool light;
        void ApplyColors(){
            palette=light?new Palette(Color.FromArgb(247,249,252),Color.FromArgb(0,112,105)):Palette.Default();
            BackColor=palette.Paper;ForeColor=palette.Ink;
            StyleWorkspace();
            grid.Colors=arrange.Colors=palette;
            grid.BackColor=arrange.BackColor=palette.Paper;grid.ForeColor=arrange.ForeColor=palette.Ink;
            Invalidate(true);
        }
        void LoadLook(){
            try{light=File.Exists(settingsFile) && File.ReadAllText(settingsFile).Trim()=="light";}catch(IOException){}
            ApplyColors();
        }
        void Look(){
            light=!light;ApplyColors();
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settingsFile)));
                Score.WriteSafe(settingsFile,System.Text.Encoding.UTF8.GetBytes(light?"light":"dark"));
            }catch(Exception ex){Status("无法保存显示偏好 · "+ex.Message);}
        }
    }
}
