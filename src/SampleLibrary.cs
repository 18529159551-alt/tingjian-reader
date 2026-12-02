using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class SampleLibrary : Form {
    private sealed class Record {
        public string id {get;set;}
        public string title {get;set;}
        public string feedback {get;set;}
        public double seconds {get;set;}
        public string AudioPath;
        public override string ToString(){return id+"   "+title;}
    }
    private readonly List<Record> records=new List<Record>();
    private readonly ListBox results=new ListBox{Dock=DockStyle.Fill,IntegralHeight=false,AccessibleName="编号试听"};
    private readonly TextBox search=new TextBox{Dock=DockStyle.Fill,AccessibleName="搜索试听"};
    private readonly Label notes=new Label{Dock=DockStyle.Fill,AutoEllipsis=true};
    private readonly Button play=new Button{Text="播放录音",AutoSize=true};
    private readonly SoundPlayer player=new SoundPlayer();
    private readonly Action stopReader;

    internal SampleLibrary(string folder,Action stopReader){
        this.stopReader=stopReader;
        Text="编号试听";ClientSize=new Size(640,440);MinimumSize=new Size(450,350);
        StartPosition=FormStartPosition.CenterParent;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(14)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(var height in new[]{24,34,-1,60,44})
            layout.RowStyles.Add(height<0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,height));
        layout.Controls.Add(new Label{Text="搜索编号或名称",AutoSize=true},0,0);
        layout.Controls.Add(search,0,1);layout.Controls.Add(results,0,2);layout.Controls.Add(notes,0,3);
        var controls=new FlowLayoutPanel{Dock=DockStyle.Fill};
        var stop=new Button{Text="停止播放",AutoSize=true};controls.Controls.AddRange(new Control[]{play,stop});
        layout.Controls.Add(controls,0,4);Controls.Add(layout);
        var json=new JavaScriptSerializer();
        if(Directory.Exists(folder)){
            foreach(var dir in Directory.GetDirectories(folder,"S*").OrderByDescending(d=>d,StringComparer.Ordinal)){
                string path=Path.Combine(dir,"记录.json");
                if(!File.Exists(path))continue;
                var record=json.Deserialize<Record>(File.ReadAllText(path));
                record.AudioPath=Path.Combine(dir,"试听.wav");
                var review=Directory.GetFiles(dir,"评价-*.json").OrderBy(p=>p,StringComparer.Ordinal).LastOrDefault();
                if(review!=null)record.feedback=json.Deserialize<Record>(File.ReadAllText(review)).feedback;
                records.Add(record);
            }
        }
        results.SelectedIndexChanged+=(s,e)=>ShowReview();
        search.TextChanged+=(s,e)=>Filter();
        play.Click+=(s,e)=>PlaySelected();results.DoubleClick+=(s,e)=>PlaySelected();
        stop.Click+=(s,e)=>player.Stop();
        FormClosed+=(s,e)=>{player.Stop();player.Dispose();};
        Filter();
    }
    private void Filter(){
        player.Stop();
        results.BeginUpdate();
        try{
            results.Items.Clear();
            foreach(var r in records)
                if(r.ToString().IndexOf(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0)results.Items.Add(r);
            if(results.Items.Count>0)results.SelectedIndex=0;
        }finally{results.EndUpdate();}
        ShowReview();
    }
    private void ShowReview(){
        var r=results.SelectedItem as Record;
        play.Enabled=r!=null && File.Exists(r.AudioPath);
        notes.Text=r==null?"没有匹配的录音。":r.seconds.ToString("0.0")+" 秒   "+r.feedback;
    }
    private void PlaySelected(){
        var r=results.SelectedItem as Record;
        if(r==null)return;
        try{stopReader();player.Stop();player.SoundLocation=r.AudioPath;player.Load();player.Play();}
        catch(Exception ex){notes.Text="播放失败："+ex.Message;}
    }
}
