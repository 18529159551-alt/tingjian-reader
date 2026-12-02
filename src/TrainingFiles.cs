using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed class TrainingFiles : Form {
    internal sealed class Item {
        public string audio {get;set;}
        public string text {get;set;}
        public string split {get;set;}
    }
    internal string ExistingManifest {get;private set;}
    internal List<Item> Items {get;private set;}
    readonly DataGridView grid=new DataGridView{Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false};
    readonly Label status=new Label{Dock=DockStyle.Fill,AutoEllipsis=true,Text="选择录音文件夹后，逐条核对台词。至少留一条训练录音和一条验证录音。"};
    readonly string reference;
    internal TrainingFiles(string transcript){
        reference=transcript??"";
        Text="选择训练资料";ClientSize=new Size(755,460);MinimumSize=new Size(540,350);StartPosition=FormStartPosition.CenterParent;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=4};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(int h in new[]{45,-1,46,43})layout.RowStyles.Add(h<0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
        var top=new FlowLayoutPanel{Dock=DockStyle.Fill};
        var folder=new Button{Text="选择录音文件夹",AutoSize=true};
        var manifest=new Button{Text="打开已有清单",AutoSize=true};
        folder.Click+=(s,e)=>ChooseFolder();manifest.Click+=(s,e)=>ChooseManifest();top.Controls.AddRange(new Control[]{folder,manifest});
        grid.Columns.Add(new DataGridViewCheckBoxColumn{Name="include",HeaderText="选用",Width=50});
        grid.Columns.Add(new DataGridViewTextBoxColumn{Name="file",HeaderText="文件名",ReadOnly=true,Width=140});
        grid.Columns.Add(new DataGridViewTextBoxColumn{Name="line",HeaderText="录音里的台词",AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill});
        var usage=new DataGridViewComboBoxColumn{Name="usage",HeaderText="用途",Width=85};usage.Items.AddRange("训练","验证","留作试听");grid.Columns.Add(usage);
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
        var next=new Button{Text="使用所选录音",AutoSize=true};next.Click+=(s,e)=>Collect();
        var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel,AutoSize=true};CancelButton=cancel;
        bottom.Controls.AddRange(new Control[]{next,cancel});
        layout.Controls.Add(top,0,0);layout.Controls.Add(grid,0,1);layout.Controls.Add(status,0,2);layout.Controls.Add(bottom,0,3);Controls.Add(layout);
    }
    void ChooseManifest(){
        using(var f=new OpenFileDialog{Title="打开已有训练清单",Filter="JSON 清单|*.json"}){
            if(f.ShowDialog(this)==DialogResult.OK){ExistingManifest=f.FileName;DialogResult=DialogResult.OK;}
        }
    }
    void ChooseFolder(){
        using(var f=new FolderBrowserDialog{Description="选择含单人录音的文件夹",ShowNewFolderButton=false}){
            if(f.ShowDialog(this)!=DialogResult.OK)return;
            try{LoadFolder(f.SelectedPath);}catch(IOException ex){status.Text=ex.Message;}catch(UnauthorizedAccessException ex){status.Text=ex.Message;}
        }
    }
    internal void LoadFolder(string folder){
        var formats=new[]{".wav",".mp3",".flac",".ogg"};
        var files=Directory.GetFiles(folder).Where(f=>formats.Contains(Path.GetExtension(f),StringComparer.OrdinalIgnoreCase)).OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToList();
        grid.Rows.Clear();
        foreach(string f in files){
            string line=Path.GetFileNameWithoutExtension(f);
            int i=grid.Rows.Add(true,Path.GetFileName(f),line,"训练");grid.Rows[i].Tag=f;
        }
        int target=files.Count<2?0:Math.Max(1,files.Count/10);
        var eligible=grid.Rows.Cast<DataGridViewRow>().Where(r=>!reference.Contains((string)r.Cells["line"].Value)).ToList();
        int count=Math.Min(target,eligible.Count);
        for(int i=1;i<=count;i++)eligible[i*eligible.Count/count-1].Cells["usage"].Value="验证";
        status.Text=files.Count==0?"这个文件夹里没有 WAV、MP3、FLAC 或 OGG 录音。":"共 "+files.Count+" 条。台词初值来自文件名，可直接修改。固定参考录音请设为“训练”。";
    }
    void Collect(){
        grid.EndEdit();
        var rows=new List<Item>();
        foreach(DataGridViewRow row in grid.Rows){
            if(!Convert.ToBoolean(row.Cells["include"].Value))continue;
            var line=Convert.ToString(row.Cells["line"].Value).Trim();
            if(line.Length==0){status.Text="请补全所选录音的台词。";grid.CurrentCell=row.Cells["line"];return;}
            var use=Convert.ToString(row.Cells["usage"].Value);
            rows.Add(new Item{audio=(string)row.Tag,text=line,split=use=="训练"?"train":use=="验证"?"validation":"test"});
        }
        if(!rows.Any(r=>r.split=="train")||!rows.Any(r=>r.split=="validation")){status.Text="请至少选择一条训练录音和另一条验证录音。";return;}
        Items=rows;DialogResult=DialogResult.OK;
    }
}
