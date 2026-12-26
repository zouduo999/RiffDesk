using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows.Forms;

namespace RiffDesk {
    static class PluginCatalog {
        static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
        static string FolderFile {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RiffDesk","扫描目录.txt");}}
        public static bool IsPluginPath(string path){
            return string.Equals(Path.GetExtension(path),".vst3",StringComparison.OrdinalIgnoreCase) && (File.Exists(path)||Directory.Exists(path));
        }
        public static void RememberFolder(string folder){
            var folders=new HashSet<string>(File.Exists(FolderFile)?File.ReadAllLines(FolderFile):new string[0],Paths);
            if(!folders.Add(Path.GetFullPath(folder)))return;
            Directory.CreateDirectory(Path.GetDirectoryName(FolderFile));
            Score.WriteSafe(FolderFile,System.Text.Encoding.UTF8.GetBytes(string.Join(Environment.NewLine,folders)));
        }
        public static IEnumerable<string> Roots(){
            var roots=new List<string>{Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"VST3"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),"VST3"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Common","VST3")};
            if(File.Exists(FolderFile))roots.AddRange(File.ReadAllLines(FolderFile));
            return roots.Where(Directory.Exists).Distinct(Paths);
        }
        public static List<string> Discover(IEnumerable<string> roots,IEnumerable<string> known,CancellationToken cancel){
            var hits=new HashSet<string>(known.Where(IsPluginPath),Paths);
            var visited=new HashSet<string>(Paths);
            var pending=new Stack<string>(roots.Where(Directory.Exists));
            while(pending.Count>0){
                cancel.ThrowIfCancellationRequested();
                string dir=Path.GetFullPath(pending.Pop());if(!visited.Add(dir))continue;
                if(IsPluginPath(dir)){hits.Add(dir);continue;}
                try{
                    foreach(string f in Directory.EnumerateFileSystemEntries(dir)){
                        cancel.ThrowIfCancellationRequested();
                        if(IsPluginPath(f)){hits.Add(f);continue;}
                        var attributes=File.GetAttributes(f);
                        if((attributes & (FileAttributes.Directory|FileAttributes.ReparsePoint))==FileAttributes.Directory)pending.Push(f);
                    }
                }catch(UnauthorizedAccessException){}catch(IOException){}
            }
            return hits.OrderBy(f=>Path.GetFileNameWithoutExtension(f),Paths).ThenBy(f=>f,Paths).ToList();
        }
    }
    sealed class PluginLibrary : Form {
        readonly TextBox search=new TextBox();
        readonly ListView list=new ListView();
        readonly Label status=new Label();
        readonly Button loadButton=new StudioButton("加载到轨道");
        List<string> files=new List<string>();
        CancellationTokenSource scan;
        readonly string previous;string preferred;
        public string Selection;
        public PluginLibrary(string trackName,string current){
            SuspendLayout();AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
            Text="VST3 乐器库 · "+trackName;previous=current;preferred=current;StartPosition=FormStartPosition.CenterParent;
            Font=new Font("Microsoft YaHei UI",10);ClientSize=new Size(730,450);MinimumSize=new Size(560,355);
            BackColor=Color.FromArgb(24,29,38);ForeColor=Color.WhiteSmoke;AllowDrop=true;
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(18),ColumnCount=1,RowCount=5};Controls.Add(body);
            foreach(int h in new[]{44,43,0,37,42})body.RowStyles.Add(h==0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
            var title=new Label{Text="乐器库    /    "+trackName,Dock=DockStyle.Fill,Font=new Font(Font.FontFamily,16,FontStyle.Bold)};body.Controls.Add(title,0,0);
            var filters=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2};
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,68));filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            filters.Controls.Add(new Label{Text="搜索",AutoSize=true,Margin=new Padding(0,6,0,0)},0,0);search.Dock=DockStyle.Top;filters.Controls.Add(search,1,0);body.Controls.Add(filters,0,1);
            list.View=View.Details;list.FullRowSelect=true;list.MultiSelect=false;list.HideSelection=false;list.Dock=DockStyle.Fill;
            list.BackColor=Color.FromArgb(33,40,51);list.ForeColor=Color.WhiteSmoke;list.BorderStyle=BorderStyle.None;list.HeaderStyle=ColumnHeaderStyle.Nonclickable;
            list.Columns.Add("插件名称",220);list.Columns.Add("所在目录",393);list.Columns.Add("类型",75);body.Controls.Add(list,0,2);
            status.Dock=DockStyle.Fill;status.TextAlign=ContentAlignment.MiddleLeft;status.ForeColor=Color.Silver;body.Controls.Add(status,0,3);
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};body.Controls.Add(buttons,0,4);
            AddButton(buttons,"添加目录",ChooseFolder);AddButton(buttons,"选择文件",ChooseFile);AddButton(buttons,"重新扫描",()=>StartScan());
            loadButton.Text="加载到轨道";loadButton.AutoSize=true;loadButton.Enabled=false;
            loadButton.Click+=(s,e)=>ChooseSelected();buttons.Controls.Add(loadButton);AcceptButton=loadButton;
            list.SelectedIndexChanged+=(s,e)=>loadButton.Enabled=list.SelectedItems.Count==1;list.DoubleClick+=(s,e)=>ChooseSelected();
            search.TextChanged+=(s,e)=>Filter();
            DragEnter+=(s,e)=>{if(e.Data.GetDataPresent(DataFormats.FileDrop))e.Effect=DragDropEffects.Copy;};
            DragDrop+=(s,e)=>AcceptDrop((string[])e.Data.GetData(DataFormats.FileDrop));
            ResumeLayout(true);
            Shown+=(s,e)=>{search.Focus();StartScan();};FormClosed+=(s,e)=>{if(scan!=null)scan.Cancel();};
        }
        static void AddButton(FlowLayoutPanel row,string name,Action click){
            var b=new StudioButton(name);
            b.Click+=(s,e)=>click();row.Controls.Add(b);
        }
        void ChooseSelected(){
            if(list.SelectedItems.Count==0)return;
            Selection=(string)list.SelectedItems[0].Tag;DialogResult=DialogResult.OK;
        }
        void AcceptDrop(string[] paths){
            if(paths==null)return;
            try{
                foreach(var p in paths){
                    if(PluginCatalog.IsPluginPath(p)){Selection=Path.GetFullPath(p);DialogResult=DialogResult.OK;return;}
                    if(Directory.Exists(p))PluginCatalog.RememberFolder(p);
                }
                StartScan();
            }catch(Exception ex){status.Text=ex.Message;}
        }
        void ChooseFolder(){
            using(var f=new FolderBrowserDialog{Description="选择保存 VST3 的目录，之后会自动扫描",ShowNewFolderButton=false})
                if(f.ShowDialog(this)==DialogResult.OK)AcceptDrop(new[]{f.SelectedPath});
        }
        void ChooseFile(){
            using(var d=new OpenFileDialog{Filter="VST3 虚拟乐器|*.vst3"})if(d.ShowDialog(this)==DialogResult.OK)AcceptDrop(new[]{d.FileName});
        }
        async void StartScan(){
            if(scan!=null)scan.Cancel();var active=new CancellationTokenSource();scan=active;status.Text="正在扫描本机插件目录…";
            try{
                var found=await Task.Run(()=>PluginCatalog.Discover(PluginCatalog.Roots(),PluginBank.Known().Concat(new[]{previous}).Where(f=>!string.IsNullOrEmpty(f)),active.Token));
                if(active.IsCancellationRequested||IsDisposed)return;files=found;Filter();
            }catch(OperationCanceledException){}catch(Exception ex){if(!IsDisposed)status.Text=ex.Message;}
            finally{if(scan==active)scan=null;active.Dispose();}
        }
        void Filter(){
            string term=search.Text.Trim();
            if(list.SelectedItems.Count>0)preferred=(string)list.SelectedItems[0].Tag;
            list.BeginUpdate();list.Items.Clear();ListViewItem selected=null;
            foreach(string f in files){
                if(f.IndexOf(term,StringComparison.OrdinalIgnoreCase)<0)continue;
                var item=new ListViewItem(Path.GetFileNameWithoutExtension(f));item.Tag=f;item.SubItems.Add(Path.GetDirectoryName(f));
                item.SubItems.Add(Directory.Exists(f)?"插件包":"VST3");list.Items.Add(item);
                if(string.Equals(f,preferred,StringComparison.OrdinalIgnoreCase))selected=item;
            }
            if(selected==null && list.Items.Count>0)selected=list.Items[0];
            if(selected!=null){selected.Selected=true;selected.Focused=true;}
            list.EndUpdate();loadButton.Enabled=selected!=null;
            status.Text=files.Count==0?"可拖入 .vst3 或添加自己的插件目录。":list.Items.Count==0?"没有匹配项，试试其他名称。":list.Items.Count+" 个候选插件 · 双击加载，支持 64 位 VST3 乐器";
        }
    }
}
