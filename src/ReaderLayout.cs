using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

partial class ReaderForm {
    static readonly Color paper = Color.FromArgb(245, 242, 235);
    static readonly Color cardPaper = Color.FromArgb(255, 253, 248);
    static readonly Color night = Color.FromArgb(40, 49, 78);
    static readonly Color secondaryInk = Color.FromArgb(89, 88, 100);
    static readonly Color rule = Color.FromArgb(213, 200, 176);
    readonly ToolTip readerTips = new ToolTip { AutoPopDelay = 14000, InitialDelay = 350 };
    readonly Panel[] readerPages = new Panel[3];
    readonly Button[] readerTabs = new Button[3];
    Button serviceAction, previewAction, clipAction, pauseAction, haltAction;
    Button renameAction, deleteAction, trainAction, cancelTrainAction, inspectAction;
    Label voiceSummary, voiceKind, selectionHint;
    Panel readerDeck;

    // Panoramic vector artwork is drawn at device resolution and crops at the left on narrow windows.
    sealed class NightLandscape : Panel {
        internal NightLandscape() { DoubleBuffered = true; ResizeRedraw = true; }
        static PointF[] Ridge(params int[] pairs) {
            var points = new PointF[pairs.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = new PointF(pairs[2*i], pairs[2*i+1]);
            return points;
        }
        static void Star(Graphics g, Brush brush, float x, float y, float r) {
            g.FillPolygon(brush,new[]{new PointF(x,y-r),new PointF(x+r*.24f,y-r*.25f),new PointF(x+r*.76f,y),
                new PointF(x+r*.24f,y+r*.25f),new PointF(x,y+r),new PointF(x-r*.24f,y+r*.25f),
                new PointF(x-r*.76f,y),new PointF(x-r*.24f,y-r*.25f)});
        }
        protected override void OnPaintBackground(PaintEventArgs e) {
            if (Width < 2 || Height < 2) return;
            var g=e.Graphics;var gs=g.Save();
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var sky=new LinearGradientBrush(ClientRectangle,Color.FromArgb(31,41,65),Color.FromArgb(83,78,114),6f)) g.FillRectangle(sky,ClientRectangle);
            float unit=Height/124f, w=Width/unit;
            g.ScaleTransform(unit,unit);
            g.TranslateTransform(w-490,0);
            using(var glow=new SolidBrush(Color.FromArgb(18,245,218,159)))
            using(var moon=new SolidBrush(Color.FromArgb(245,224,178)))
            using(var gold=new Pen(Color.FromArgb(168,211,184,132),.8f))
            using(var pale=new SolidBrush(Color.FromArgb(201,189,170)))
            using(var far=new SolidBrush(Color.FromArgb(118,114,145)))
            using(var near=new SolidBrush(Color.FromArgb(76,80,112)))
            using(var front=new SolidBrush(Color.FromArgb(51,62,88))) {
                g.FillEllipse(glow,306,6,81,81);g.FillEllipse(moon,316,16,61,61);
                g.DrawArc(gold,308,8,77,77,202,171);g.DrawArc(gold,302,2,89,89,278,102);
                g.FillPolygon(far,Ridge(74,128,142,107,165,107,203,84,219,89,242,76,253,78,279,58,289,59,305,47,327,66,340,74,353,71,381,86,409,73,436,50,451,57,490,42,490,128));
                g.DrawLines(gold,Ridge(255,78,279,58,289,59,305,47,303,54,310,56,310,60,324,68));
                g.FillPolygon(near,Ridge(28,126,115,118,159,101,186,105,213,94,238,100,269,82,286,87,309,79,346,94,365,88,392,82,416,91,449,72,468,75,490,63,490,126));
                g.FillPolygon(front,Ridge(70,126,140,122,196,113,234,115,273,109,304,113,348,102,377,98,406,89,432,90,451,85,474,91,490,88,490,126));
                // A small open pavilion on the ridge, with upturned eaves.
                g.FillPolygon(front,Ridge(393,74,400,74,407,70,414,63,421,69,429,74,436,73,431,78,398,78));
                g.FillRectangle(front,401,76,2,17);g.FillRectangle(front,426,76,2,16);
                g.FillRectangle(front,414,75,2,17);g.FillRectangle(front,398,88,34,3);
                g.DrawLines(gold,Ridge(392,73,399,74,407,70,414,63,422,70,430,74,436,73));
                g.DrawBezier(gold,153,119,213,115,220,123,282,113);
                g.DrawBezier(gold,294,118,335,105,366,114,397,102);
                var random=new Random(93);
                for(int i=0;i<32;i++){int x=random.Next(74,484),y=random.Next(8,65); if(x<304||x>383)g.FillEllipse(pale,x,y,1.4f,1.4f);}
                Star(g,moon,178,29,4);Star(g,moon,241,15,2.8f);Star(g,moon,461,25,3.5f);
            }
            g.Restore(gs);
        }
    }

    Label ReaderLabel(string text,float size,bool bold=false) {
        return new Label { Text=text,Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular),
            ForeColor=bold?night:secondaryInk, TextAlign=ContentAlignment.MiddleLeft, Dock=DockStyle.Fill,
            AutoEllipsis=true,Margin=Padding.Empty, BackColor=Color.Transparent };
    }
    Button ReaderButton(string text,Action action,string tip,bool primary=false) {
        var b=new Button { Text=text, AutoSize=true,MinimumSize=new Size(94,34),AutoSizeMode=AutoSizeMode.GrowAndShrink,
            Padding=new Padding(11,3,11,3), Margin=new Padding(0,4,9,0),FlatStyle=FlatStyle.Flat,
            BackColor=primary?night:cardPaper, ForeColor=primary?Color.White:night,UseVisualStyleBackColor=false, Cursor=Cursors.Hand };
        b.FlatAppearance.BorderColor=primary?night:rule;
        b.EnabledChanged+=(s,e)=>{
            b.BackColor=b.Enabled?(primary?night:cardPaper):Color.FromArgb(238,235,230);
            b.FlatAppearance.BorderColor=b.Enabled&&primary?night:rule;
        };
        b.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(69,76,102):Color.FromArgb(244,238,226);
        b.Click+=(s,e)=>{ try{action();}catch(Exception ex){Notify(ex.Message);} };
        readerTips.SetToolTip(b,tip);return b;
    }
    TableLayoutPanel ReaderStack(int[] heights){
        var box=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,Padding=Padding.Empty,ColumnCount=1,RowCount=heights.Length};
        box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(int h in heights)box.RowStyles.Add(h<0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
        return box;
    }
    FlowLayoutPanel ReaderActions(params Control[] buttons) {
        var row=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty,Padding=Padding.Empty};
        row.Controls.AddRange(buttons);return row;
    }
    TableLayoutPanel ReaderCard(TableLayoutPanel sheet,int row,string title,params int[] heights){
        var card=ReaderStack(heights);card.BackColor=cardPaper;card.Padding=new Padding(20,8,20,8);
        card.Margin=new Padding(0,0,0,10);
        card.Paint+=(s,e)=>{using(var pen=new Pen(rule)){var r=card.ClientRectangle;r.Width--;r.Height--;e.Graphics.DrawRectangle(pen,r);e.Graphics.DrawLine(pen,0,0,25,0);}};
        var heading=ReaderLabel(title,12,true);card.Controls.Add(heading,0,0);sheet.Controls.Add(card,0,row);return card;
    }
    TableLayoutPanel ReaderSheet(int index,params int[] heights){
        var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty,BackColor=paper};
        var sheet=ReaderStack(heights);int h=0;foreach(var n in heights)h+=n;
        sheet.Dock=DockStyle.Top;sheet.Height=h+18;sheet.Padding=new Padding(22,14,22,4);
        scroll.Controls.Add(sheet);readerDeck.Controls.Add(scroll);readerPages[index]=scroll;return sheet;
    }
    void ReaderPage(int index){
        for(int i=0;i<readerPages.Length;i++){
            readerPages[i].Visible=i==index;
            readerTabs[i].BackColor=i==index?night:paper;
            readerTabs[i].ForeColor=i==index?Color.White:secondaryInk;
            readerTabs[i].FlatAppearance.MouseOverBackColor=i==index?Color.FromArgb(69,76,102):Color.FromArgb(235,228,217);
            readerTabs[i].AccessibleDescription=i==index?"当前页面":"打开页面";
        }
        readerPages[index].BringToFront();
    }
    void BuildReaderLayout(){
        SuspendLayout();
        AutoScaleDimensions=new SizeF(96f,96f);AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(810,635);MinimumSize=new Size(665,492);
        BackColor=paper;ForeColor=night;Font=new Font("Microsoft YaHei UI",10);
        var outer=ReaderStack(new[]{124,53,-1,70});Controls.Add(outer);
        var banner=new NightLandscape{Dock=DockStyle.Fill,Margin=Padding.Empty};
        var brand=ReaderLabel("听 笺",27,true);
        brand.Font=new Font("SimSun",29,FontStyle.Bold);
        brand.ForeColor=Color.FromArgb(255,242,210);brand.Dock=DockStyle.None;
        brand.SetBounds(26,16,160,57);banner.Controls.Add(brand);
        if(String.IsNullOrEmpty(modelLabel.Text))modelLabel.Text="本地语音朗读";
        modelLabel.Dock=DockStyle.None;modelLabel.SetBounds(30,78,308,24);
        modelLabel.Font=new Font("Microsoft YaHei UI",9);modelLabel.BackColor=Color.Transparent;modelLabel.ForeColor=Color.FromArgb(228,222,218);
        banner.Controls.Add(modelLabel);outer.Controls.Add(banner,0,0);
        var nav=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,Padding=new Padding(22,9,22,4),ColumnCount=4,RowCount=1,BackColor=paper};
        foreach(int n in new[]{98,116,146})nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,n));
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        string[] captions={"朗读","音色管理","设置与训练"};
        for(int i=0;i<captions.Length;i++){
            int id=i;var b=ReaderButton(captions[i],()=>ReaderPage(id),"打开"+captions[i]+"页面");
            b.Dock=DockStyle.Fill;b.MinimumSize=Size.Empty;b.AutoSize=false;b.Margin=new Padding(0,0,6,0);
            b.FlatAppearance.BorderSize=0;readerTabs[i]=b;nav.Controls.Add(b,i,0);
        }
        var hide=ReaderButton("收至托盘",()=>Hide(),"隐藏主窗体，在通知区域双击听笺可恢复。");
        hide.Anchor=AnchorStyles.Right|AnchorStyles.Top;hide.Margin=Padding.Empty;nav.Controls.Add(hide,3,0);
        outer.Controls.Add(nav,0,1); readerDeck=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
        outer.Controls.Add(readerDeck,0,2);
        var home=ReaderSheet(0,127,201);
        var service=ReaderCard(home,0,"朗读服务",28,26,44);
        selectionHint=ReaderLabel("",9.5f);service.Controls.Add(selectionHint,0,1);
        serviceAction=ReaderButton("启动服务",()=>{if(worker==null)Start();else StopWorker();},"加载或停止本地语音模型。",true);
        clipAction=ReaderButton("朗读剪贴板",ReadClipboard,"朗读当前剪贴板内的文字。");
        service.Controls.Add(ReaderActions(serviceAction,clipAction),0,2);
        var audio=ReaderCard(home,1,"音色与播放",32,64,47,27);
        var fields=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,ColumnCount=2,RowCount=2};
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,70));fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,30));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute,29));fields.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        fields.Controls.Add(ReaderLabel("当前音色",9),0,0);fields.Controls.Add(ReaderLabel("播放倍率",9),1,0);
        voices.DropDownStyle=ComboBoxStyle.DropDownList;voices.Dock=DockStyle.Top;voices.Margin=new Padding(0,0,18,0);
        voices.AccessibleName="当前音色";fields.Controls.Add(voices,0,1);
        speed.DecimalPlaces=2;speed.Minimum=.75M;speed.Maximum=1.4M;speed.Increment=.05M;speed.Width=101;
        speed.Margin=Padding.Empty;speed.AccessibleName="播放倍率";fields.Controls.Add(speed,1,1);audio.Controls.Add(fields,0,1);
        previewAction=ReaderButton("试听音色",Preview,"朗读示例台词，并将音频保存至试听留档。");
        pauseAction=ReaderButton("暂停朗读",()=>ControlPlay(paused?"resume":"pause"),"暂停或继续本次朗读。");
        haltAction=ReaderButton("停止本次",StopAudio,"结束本次朗读，服务继续待命。");
        audio.Controls.Add(ReaderActions(previewAction,pauseAction,haltAction),0,2);
        audio.Controls.Add(ReaderLabel("暂停后可从当前位置继续。停止本次会结束这段朗读，服务仍可接收新选区。",9),0,3);
        var library=ReaderSheet(1,159,147);
        var profile=ReaderCard(library,0,"当前音色",26,28,25,44);
        voiceSummary=ReaderLabel("",11,true);profile.Controls.Add(voiceSummary,0,1);
        voiceKind=ReaderLabel("",9);profile.Controls.Add(voiceKind,0,2);
        var change=ReaderButton("切换音色",()=>{ReaderPage(0);voices.Focus();voices.DroppedDown=true;},"前往朗读页选择当前音色。");
        renameAction=ReaderButton("重命名当前音色",Rename,"修改当前音色的显示名称。");
        deleteAction=ReaderButton("删除音色",Delete,"删除自己添加的音色及其本地参考副本。");
        profile.Controls.Add(ReaderActions(change,renameAction,deleteAction),0,3);
        var archive=ReaderCard(library,1,"音色素材",28,34,47);
        archive.Controls.Add(ReaderLabel("导入单人录音可新增音色。参考素材保存原声与台词，试听留档保存生成结果。",9),0,1);
        inspectAction=ReaderButton("参考素材",Inspect,"查看当前音色的录音、台词和来源。");
        archive.Controls.Add(ReaderActions(ReaderButton("新增音色",async ()=>await Import(),"选择有权使用的单人录音。",true),
            inspectAction,ReaderButton("试听留档",BrowseSamples,"打开历史试听音频。")),0,2);
        var settings=ReaderSheet(2,176,140);
        var config=ReaderCard(settings,0,"快捷键与启动",29,42,32,32);
        keys.DropDownStyle=ComboBoxStyle.DropDownList;keys.Width=189;keys.AccessibleName="选区朗读快捷键";
        var keyCaption=ReaderLabel("选区朗读",9);keyCaption.Dock=DockStyle.None;keyCaption.Size=new Size(82,31);
        config.Controls.Add(ReaderActions(keyCaption,keys),0,1);
        copy.AutoSize=true;copy.Text="无法取得选区时，尝试兼容复制";auto.AutoSize=true;auto.Text="下次打开听笺时自动启动服务";
        config.Controls.Add(copy,0,2);config.Controls.Add(auto,0,3);
        var train=ReaderCard(settings,1,"本地音色微调",29,34,46);
        train.Controls.Add(ReaderLabel("选择录音和台词并划分训练及验证集。训练期间会停止朗读服务，微调完成后另存新音色。",9),0,1);
        trainAction=ReaderButton("微调当前音色",async ()=>await TrainVoice(),"选择训练资料，生成新的微调音色。",true);
        cancelTrainAction=ReaderButton("取消训练",CancelTraining,"停止当前训练。");
        train.Controls.Add(ReaderActions(trainAction,cancelTrainAction),0,2);
        var foot=ReaderStack(new[]{27,-1});foot.BackColor=Color.FromArgb(231,226,216);foot.Padding=new Padding(24,3,24,4);
        status.Dock=detail.Dock=DockStyle.Fill;status.Margin=detail.Margin=Padding.Empty;
        status.Font=new Font(Font.FontFamily,10,FontStyle.Bold);status.ForeColor=night;status.TextAlign=ContentAlignment.MiddleLeft;
        detail.Font=new Font(Font.FontFamily,9);detail.ForeColor=secondaryInk;detail.AutoEllipsis=true;
        detail.TextChanged+=(s,e)=>readerTips.SetToolTip(detail,detail.Text);
        foot.Controls.Add(status,0,0);foot.Controls.Add(detail,0,1);outer.Controls.Add(foot,0,3);
        readerTips.SetToolTip(voices,"更换音色会同时切换所需模型。");readerTips.SetToolTip(speed,"可从 0.75 倍调整到 1.40 倍。");

        Disposed+=(s,e)=>readerTips.Dispose();ReaderPage(0);UpdateReaderControls();ResumeLayout(true);
    }
    void UpdateReaderControls(){
        if(serviceAction==null||voiceSummary==null||IsDisposed)return;
        var p=voices.SelectedItem as Profile;bool busy=training!=null;
        serviceAction.Text=worker==null?"启动服务":"停止服务";serviceAction.Enabled=!busy;
        selectionHint.Text="在其他软件选中文字，按 "+(keys.SelectedIndex<0?"已设置的快捷键":keys.Text)+" 朗读。";
        previewAction.Enabled=clipAction.Enabled=ready&&p!=null&&!busy;
        pauseAction.Text=paused?"继续朗读":"暂停朗读";pauseAction.Enabled=haltAction.Enabled=ready&&speaking;
        voiceSummary.Text=p==null?"尚未选择音色":p.name;
        readerTips.SetToolTip(voiceSummary,voiceSummary.Text);
        voiceKind.Text=p==null?"请先新增或选择一个音色。":IsProtectedVoice(p)?"受保护的预设音色，可更改显示名称。":IsUserVoice(p)?"个人音色，可重命名或删除。":"内置音色";
        renameAction.Enabled=p!=null&&IsUserVoice(p)&&!busy;
        deleteAction.Enabled=renameAction.Enabled&&!IsProtectedVoice(p);
        inspectAction.Enabled=p!=null;trainAction.Enabled=p!=null&&!busy;cancelTrainAction.Visible=busy;
        voices.Enabled=!busy;
    }
}
