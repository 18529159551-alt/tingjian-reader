using System;
using System.IO;
using System.Drawing;
using System.Text;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows.Forms;

class Profile {
    [ScriptIgnore] public string ConfigPath{get;set;}
    public string modelSize{get;set;}
    public double pitchSemitones{get;set;}
    public int listPriority{get;set;}
    public string name{get;set;} public string audio{get;set;} public string transcript{get;set;} public string origin{get;set;} public string adapter{get;set;}
    public override string ToString(){return name;}
}
class Settings {
    public string voice{get;set;} public string key{get;set;} public decimal speed{get;set;}
    public bool copy{get;set;} public bool autoStart{get;set;}
    public Settings(){voice="清和";key="Ctrl + Alt + J";speed=1;copy=true;}
}
partial class ReaderForm:Form {
    static readonly string root=AppDomain.CurrentDomain.BaseDirectory;
    static readonly JavaScriptSerializer json=new JavaScriptSerializer();
    static readonly string state=Path.Combine(root,"state");
    static readonly string cfg=Path.Combine(state,"settings.json");
    Settings prefs; Dictionary<string,string> runtime;
    Label modelLabel=new Label();
    string runningModel;
    string SelectedModel(){var p=voices.SelectedItem as Profile;return p==null || String.IsNullOrEmpty(p.modelSize)?"0.6B":p.modelSize;}
    void VoiceChanged(){
        if(refreshingProfiles || voices.SelectedItem==null)return;
        var size=SelectedModel();modelLabel.Text="Qwen3-TTS  "+size+" Base     /     本地 GPU";
        Save();
        UpdateReaderControls();
        if(worker!=null && runningModel!=size){StopWorker();Start();}
    }
    ComboBox voices=new ComboBox(),keys=new ComboBox(); NumericUpDown speed=new NumericUpDown();
    CheckBox copy=new CheckBox(),auto=new CheckBox();
    Label status=new Label(), detail=new Label();
    NotifyIcon tray=new NotifyIcon(); Process worker; bool speaking,paused,ready,refreshingProfiles,initial=true,getting,closing,registered;
    int job, capture;
    readonly System.Windows.Forms.Timer startupTimer=new System.Windows.Forms.Timer{Interval=150000}; Stopwatch trigger=new Stopwatch();
    static void Atomic(string path,string content){
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(tmp,content,new UTF8Encoding(false));
        if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
    }
    static T LoadJson<T>(string p){return json.Deserialize<T>(File.ReadAllText(p,Encoding.UTF8));}
    public ReaderForm():this(true){}
    internal ReaderForm(bool showTray){
        Directory.CreateDirectory(state);Directory.CreateDirectory(Path.Combine(state,"voices"));
        runtime=LoadJson<Dictionary<string,string>>(Path.Combine(root,"runtime.json"));
        try{prefs=LoadJson<Settings>(cfg);}catch{prefs=new Settings();}
        startupTimer.Tick+=(s,e)=>{startupTimer.Stop();if(!ready && worker!=null){StopWorker();Notify("启动超过 150 秒。可查看 state 中的启动诊断，关闭占用显存的任务后重试。");}};
        Text="听笺 · 本地朗读";
        Font=new Font("Microsoft YaHei UI",10);
        StartPosition=FormStartPosition.CenterScreen;
        Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        status.Text="服务已停止";
        detail.Text="启动服务后，在其他窗口选中文字，按快捷键朗读。";
        BuildReaderLayout();
        voices.DropDownStyle=ComboBoxStyle.DropDownList;
        RefreshProfiles(prefs.voice);
        speed.DecimalPlaces=2;speed.Minimum=.75M;speed.Maximum=1.4M;speed.Increment=.05M;speed.Value=Math.Max(speed.Minimum,Math.Min(speed.Maximum,prefs.speed));
        keys.DropDownStyle=ComboBoxStyle.DropDownList;
        foreach(string mod in new[]{"Ctrl + Alt + ","Ctrl + Shift + ","Alt + Shift + "})foreach(char letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZ")keys.Items.Add(mod+letter);
        keys.SelectedItem=keys.Items.Contains(prefs.key)?prefs.key:"Ctrl + Alt + J";
        copy.Checked=prefs.copy;auto.Checked=prefs.autoStart;
        var menu=new ContextMenuStrip();menu.Items.Add("打开听笺",null,(s,e)=>ShowApp());menu.Items.Add("朗读剪贴板",null,(s,e)=>ReadClipboard());
        menu.Items.Add("暂停",null,(s,e)=>ControlPlay("pause"));menu.Items.Add("继续",null,(s,e)=>ControlPlay("resume"));menu.Items.Add("停止朗读",null,(s,e)=>StopAudio());
        menu.Items.Add("退出",null,(s,e)=>Close());tray.Icon=Icon;tray.Text="听笺 · 本地朗读";tray.ContextMenuStrip=menu;tray.Visible=showTray;tray.DoubleClick+=(s,e)=>ShowApp();
        Resize+=(s,e)=>{if(WindowState==FormWindowState.Minimized)Hide();};
        status.TextChanged+=(s,e)=>UpdateReaderControls();
        VoiceChanged();voices.SelectedIndexChanged+=(s,e)=>VoiceChanged();speed.ValueChanged+=(s,e)=>Save();copy.CheckedChanged+=(s,e)=>Save();auto.CheckedChanged+=(s,e)=>Save();
        keys.SelectedIndexChanged+=(s,e)=>{ChangeKey();UpdateReaderControls();};initial=false;UpdateReaderControls();
        Shown+=(s,e)=>{if(prefs.autoStart)Start();};
        FormClosed+=(s,e)=>{closing=true;CancelTraining();StopWorker();tray.Dispose();};
    }
    void ShowApp(){Show();WindowState=FormWindowState.Normal;Activate();}
    void Save(){if(initial)return;prefs.voice=voices.Text;prefs.key=keys.Text;prefs.speed=speed.Value;prefs.copy=copy.Checked;prefs.autoStart=auto.Checked;Atomic(cfg,json.Serialize(prefs));}
    void Notify(string msg){detail.Text=msg;if(!Visible && tray.Visible){tray.BalloonTipTitle="听笺";tray.BalloonTipText=msg;tray.ShowBalloonTip(3200);}}
    IEnumerable<Profile> Profiles(){
        foreach(string dir in new[]{Path.Combine(root,"voices"),Path.Combine(state,"voices")})
            foreach(string path in Directory.GetFiles(dir,"*.json")){
                if(path.EndsWith(".metrics.json",StringComparison.OrdinalIgnoreCase))continue;
                var p=LoadJson<Profile>(path);
                if(p!=null && !String.IsNullOrWhiteSpace(p.name) && !String.IsNullOrWhiteSpace(p.audio)){p.ConfigPath=Path.GetFullPath(path);yield return p;}
            }
    }
    void RefreshProfiles(string name){
        refreshingProfiles=true;
        voices.BeginUpdate();
        try{
            voices.Items.Clear();
            foreach(var p in Profiles().OrderByDescending(p=>p.listPriority))
                if(File.Exists(Path.Combine(root,p.audio)))voices.Items.Add(p);
            voices.SelectedItem=voices.Items.Cast<Profile>().FirstOrDefault(p=>p.name==name);
            if(voices.SelectedIndex<0 && voices.Items.Count>0)voices.SelectedIndex=0;
        }finally{voices.EndUpdate();refreshingProfiles=false;}
        if(!initial)VoiceChanged();
    }
    void Log(string tag){File.AppendAllText(Path.Combine(state,"events.log"),DateTime.Now.ToString("O")+" "+tag+Environment.NewLine);}
    bool Register(string key){var parts=key.Split('+').Select(x=>x.Trim()).ToArray();uint mod=0x4000;
        foreach(string part in parts){if(part=="Ctrl")mod|=2;if(part=="Alt")mod|=1;if(part=="Shift")mod|=4;}
        return Selection.RegisterHotKey(Handle,25,mod,(uint)parts.Last()[0]);}
    void ChangeKey(){if(initial)return;string last=prefs.key;
        if(registered){Selection.UnregisterHotKey(Handle,25);registered=Register(keys.Text);
            if(!registered){initial=true;keys.SelectedItem=last;initial=false;registered=Register(last);Notify("快捷键已被占用，请选择其他组合。");return;}}
        Save();
    }
    ProcessStartInfo Python(string args){return new ProcessStartInfo(Path.Combine(root,runtime["python"]),"-u "+args){
        WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
        StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};}
    void Start(){
        if(training!=null){Notify("请等待训练完成或取消训练。");return;}if(worker!=null)return;
        Selection.WarmUp();
        if(!Register(keys.Text)){Notify("快捷键已被占用，请更换后启动。");return;}registered=true;
        try{
            var si=Python("src/service.py");si.RedirectStandardInput=true;si.EnvironmentVariables["PYTHONUTF8"]="1";si.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
            runningModel=SelectedModel();si.EnvironmentVariables["TINGJIAN_MODEL_SIZE"]=runningModel;
            if(voices.SelectedItem is Profile)si.EnvironmentVariables["TINGJIAN_START_VOICE"]=json.Serialize(voices.SelectedItem);
            var p=new Process{StartInfo=si,EnableRaisingEvents=true};worker=p;
            p.OutputDataReceived+=(s,e)=>{if(e.Data!=null)Ui(()=>{if(worker==p)OnEvent(e.Data);});};
            // Third-party packages print diagnostics. Only protocol events are persisted.
            p.ErrorDataReceived+=(s,e)=>{};
            p.Exited+=(s,e)=>Ui(()=>{if(worker==p){StopWorker();Notify("服务进程已退出，请重新启动。");}});
            p.Start();p.BeginOutputReadLine();p.BeginErrorReadLine();status.Text="正在加载和预热";detail.Text="就绪后可直接使用全局快捷键。";Log("start");startupTimer.Start();
        }catch{StopWorker();throw;}
    }
    void Ui(Action a){if(!closing && IsHandleCreated && !IsDisposed){try{BeginInvoke(a);}catch(InvalidOperationException){}}}
    void OnEvent(string raw){
        Dictionary<string,object> d;try{d=json.Deserialize<Dictionary<string,object>>(raw);}catch{return;}
        if(d==null || !d.ContainsKey("kind"))return;
        string kind=(string)d["kind"];int id=Convert.ToInt32(d["job"]);if(id!=0 && id!=job)return;
        if(kind=="stage"){detail.Text=(string)d["message"];Log("stage "+detail.Text);return;}
        if(kind=="ready"){startupTimer.Stop();ready=true;status.Text="就绪";detail.Text="选中文字，按 "+keys.Text+" 朗读。";Log("ready "+runningModel+" hidden="+Convert.ToString(d["hidden_size"]));}
        else if(kind=="playing"){if(!paused)status.Text="正在朗读";Log("audio "+id+" "+trigger.ElapsedMilliseconds+"ms");}
        else if(kind=="done"){speaking=false;paused=false;status.Text="就绪";Log("done "+id);}
        else if(kind=="archived"){detail.Text="试听已保存 · "+Convert.ToString(d["sample"]);Log("archived "+Convert.ToString(d["sample"]));}
        else if(kind=="error" || kind=="fatal"){string error=Convert.ToString(d["message"]);speaking=false;paused=false;if(kind=="fatal")StopWorker();else status.Text="就绪";Notify(error);Log(kind);}
        UpdateReaderControls();
    }
    void StopWorker(){
        startupTimer.Stop();speaking=false;paused=false;var p=worker;worker=null;ready=false;job++;capture++;
        if(registered){Selection.UnregisterHotKey(Handle,25);registered=false;}
        if(p!=null){try{p.StandardInput.Close();if(!p.HasExited && !p.WaitForExit(1500)){try{p.Kill();}catch(System.ComponentModel.Win32Exception){if(!p.WaitForExit(1000))throw;}}p.WaitForExit(3000);}catch(InvalidOperationException){}finally{p.Dispose();}}
        if(!closing){status.Text="服务已停止";detail.Text="启动服务后可用快捷键朗读。";}
    }
    void Send(object data){if(worker!=null){string line=json.Serialize(data);var ascii=new StringBuilder();foreach(char c in line){if(c>127)ascii.Append("\\u"+((int)c).ToString("x4"));else ascii.Append(c);}worker.StandardInput.WriteLine(ascii.ToString());worker.StandardInput.Flush();}}
    void ControlPlay(string action){if(!ready || !speaking)return;paused=action=="pause";Send(new{action=action});status.Text=paused?"已暂停":"正在朗读";UpdateReaderControls();}
    void StopAudio(){speaking=false;paused=false;capture++;if(!ready)return;Send(new{action="stop",job=++job});status.Text="就绪";Log("stop audio");}
    void Speak(string text,bool fromHotkey=false,bool archivePreview=false){if(!ready){Notify("请先启动服务并等待就绪。");return;}
        if(String.IsNullOrWhiteSpace(text)){Notify("没有可朗读的文字。");return;}
        if(!fromHotkey)trigger.Restart();var profile=voices.SelectedItem as Profile;if(profile==null){Notify("请选择音色。");return;}
        speaking=true;paused=false;status.Text="正在合成";UpdateReaderControls();detail.Text=profile.name+"  ·  "+text.Length+" 字";Send(new{action="read",job=++job,text=text,profile=profile,speed=speed.Value,archivePreview=archivePreview});Log("read "+job+" length="+text.Length);}
    void Preview(){Speak("你好，今天想读些什么？让我们从这段文字开始。",archivePreview:true);}
    void ReadClipboard(){try{Speak(Clipboard.GetText());}catch(Exception ex){Notify(ex.Message);}}
    protected override void WndProc(ref Message m){
        if(m.Msg==0x8031){ShowApp();return;}
        if(m.Msg!=0x312){base.WndProc(ref m);return;}
        Hotkey();
    }
    async void Hotkey(){
        if(getting || !ready)return;getting=true;trigger.Restart();int id=++capture;
        try{string s=await Selection.Read(Selection.GetForegroundWindow(),copy.Checked);if(id==capture)Speak(s,true);}
        catch(Exception ex){Notify(ex.Message);}finally{getting=false;}
    }
    string Ask(string title,string label,string value){
        using(var f=new Form{Text=title,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(468,145),Font=Font,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false}){
            var l=new Label{Text=label,Left=18,Top=14,Width=432,Height=30};
            var t=new TextBox{Text=value,Left=18,Top=48,Width=432};
            var ok=new Button{Text="确定",Left=366,Top=95,Width=84,Height=32,DialogResult=DialogResult.OK};
            var cancel=new Button{Text="取消",Left=272,Top=95,Width=84,Height=32,DialogResult=DialogResult.Cancel};
            f.Controls.AddRange(new Control[]{l,t,ok,cancel});f.AcceptButton=ok;f.CancelButton=cancel;
            f.Shown+=(s,e)=>{t.Focus();t.SelectAll();};
            return f.ShowDialog(this)==DialogResult.OK?t.Text.Trim():null;
        }
    }
    bool Used(string n){return voices.Items.Cast<Profile>().Any(p=>p.name==n);}
    static string Quoted(string s){return "\""+s+"\"";}
    async Task Import(){
        try{using(var f=new OpenFileDialog{Title="选择有权用于语音复刻的单人录音（2 至 30 秒）",Filter="音频|*.wav;*.mp3;*.flac;*.m4a;*.ogg"}){
            if(f.ShowDialog(this)!=DialogResult.OK)return;
            if(MessageBox.Show(this,"请确认你拥有这段录音及其说话人声音用于本地零样本语音复刻的许可。","参考音频授权",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
            string name=Ask("新增音色","音色名称",Path.GetFileNameWithoutExtension(f.FileName));if(String.IsNullOrWhiteSpace(name))return;if(Used(name)){Notify("音色名称已存在。");return;}
            string line=Ask("参考台词","输入这段录音的准确台词。留空可仅使用音色特征。","");if(line==null)return;
            string rel="state/voices/"+Guid.NewGuid().ToString("N")+".wav";string dest=Path.Combine(root,rel);
            var si=Python("src/import_voice.py "+Quoted(f.FileName)+" "+Quoted(dest));si.EnvironmentVariables["PYTHONUTF8"]="1";
            using(var p=Process.Start(si)){var err=p.StandardError.ReadToEndAsync();await Task.Run(()=>p.WaitForExit());if(p.ExitCode!=0)throw new Exception(await err);}
            var profile=new Profile{name=name,audio=rel,transcript=line,origin="用户确认授权"};Atomic(Path.ChangeExtension(dest,"json"),json.Serialize(profile));RefreshProfiles(name);Save();Notify("音色已保存，可点击试听。");
        }}catch(Exception ex){Notify(ex.Message);}
    }
    Process training;
    void CancelTraining(){var p=training;if(p!=null && !p.HasExited){try{p.Kill();}catch(InvalidOperationException){}}}
    async Task TrainVoice(){
        if(training!=null){Notify("正在训练。");return;}
        var source=voices.SelectedItem as Profile;if(source==null)return;
        using(var f=new TrainingFiles(source.transcript){Font=Font}){
            if(f.ShowDialog(this)!=DialogResult.OK)return;
            if(MessageBox.Show(this,"确认清单中的录音和声音可用于本地模型训练？将停止朗读服务以释放显存。","本地微调",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            string name=Ask("训练音色","训练完成后的音色名称",source.name+" · 微调");if(String.IsNullOrWhiteSpace(name))return;if(Used(name)){Notify("音色名称已存在。");return;}
            string manifest=f.ExistingManifest;
            if(manifest==null){
                string dir=Path.Combine(state,"训练清单");Directory.CreateDirectory(dir);
                manifest=Path.Combine(dir,Guid.NewGuid().ToString("N")+".json");Atomic(manifest,json.Serialize(f.Items));
            }
            StopWorker();
            string rel="state/voices/"+Guid.NewGuid().ToString("N");string path=Path.Combine(root,rel);
            var si=Python("src/train_voice.py "+Quoted(manifest)+" "+Quoted(path+".safetensors")+(String.IsNullOrWhiteSpace(source.transcript)?"":" --reference "+Quoted(path+".wav")+" --transcript "+Quoted(source.transcript.Replace("\"",""))));si.EnvironmentVariables["PYTHONUTF8"]="1";
            si.EnvironmentVariables["TINGJIAN_MODEL_SIZE"]=SelectedModel();
            try{
                File.Copy(Path.Combine(root,source.audio),path+".wav");
                using(var proc=new Process{StartInfo=si}){
                    training=proc;status.Text="正在训练";string last="";
                    proc.OutputDataReceived+=(o,e)=>{if(e.Data!=null)Ui(()=>detail.Text=e.Data);};
                    proc.ErrorDataReceived+=(o,e)=>{if(!String.IsNullOrWhiteSpace(e.Data))last=e.Data;};
                    proc.Start();proc.BeginOutputReadLine();proc.BeginErrorReadLine();await Task.Run(()=>proc.WaitForExit());
                    if(closing)return;
                    if(proc.ExitCode!=0)throw new Exception("训练未完成。"+last);
                    var v=new Profile{name=name,audio=rel+".wav",adapter=rel+".safetensors",transcript=source.transcript,origin="本机监督微调",modelSize=source.modelSize,pitchSemitones=source.pitchSemitones};
                    Atomic(path+".json",json.Serialize(v));RefreshProfiles(name);Save();Notify("训练完成。启动服务后可试听。");
                }
            }catch(Exception ex){Notify(ex.Message);}finally{
                training=null;
                if(!closing)UpdateReaderControls();
                if(!File.Exists(path+".json")){
                    foreach(string extension in new[]{".wav",".tmp",".metrics.json",".safetensors"})
                        File.Delete(path+extension);
                }
                if(!closing)status.Text="服务已停止";
            }
        }
    }
    void BrowseSamples(){
        using(var library=new SampleLibrary(Path.Combine(root,"试听留档"),StopAudio)){
            library.Font=Font;
            library.ShowDialog(this);
        }
    }
    void Inspect(){
        var p=voices.SelectedItem as Profile;if(p==null)return;
        using(var f=new Form{Text="参考素材 · "+p.name,Font=Font,ClientSize=new Size(500,240),StartPosition=FormStartPosition.CenterParent}){
            string path=Path.Combine(root,p.audio);
            var t=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,
                Text=p.name+"\r\n"+p.origin+"\r\n\r\n"+(String.IsNullOrWhiteSpace(p.transcript)?"仅用音色特征":p.transcript)+"\r\n\r\n"+p.audio+"   "+(new FileInfo(path).Length/1024)+" KB"};
            var b=new Button{Text="播放参考录音",Dock=DockStyle.Bottom,Height=38};
            using(var player=new System.Media.SoundPlayer(path)){b.Click+=(s,e)=>{StopAudio();player.Play();};f.Controls.Add(t);f.Controls.Add(b);f.ShowDialog(this);player.Stop();}
        }
    }
    // Ids (file stems under state/voices) of personal voices that must not be deleted from the UI.
    static readonly HashSet<string> defaultVoiceIds=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
    };
    static bool InVoiceDirectory(string path){
        return !String.IsNullOrEmpty(path) && String.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),Path.GetFullPath(Path.Combine(state,"voices")),StringComparison.OrdinalIgnoreCase);
    }
    static bool IsUserVoice(Profile p){return p!=null && InVoiceDirectory(p.ConfigPath);}
    static bool IsProtectedVoice(Profile p){
        if(p==null)return false;
        return defaultVoiceIds.Contains(Path.GetFileNameWithoutExtension(p.ConfigPath))
            || defaultVoiceIds.Contains(Path.GetFileNameWithoutExtension(p.audio));
    }
    Profile Editable(){
        var p=voices.SelectedItem as Profile;
        if(!IsUserVoice(p)){Notify("请选择保存在本机音色库中的音色。");return null;}
        return p;
    }
    void Rename(){
        var p=Editable();if(p==null)return;
        string n=Ask("重命名当前音色","为「"+p.name+"」输入新的显示名称",p.name);
        if(String.IsNullOrWhiteSpace(n)||n==p.name)return;
        if(Used(n)){Notify("音色名称已存在。");return;}
        var config=LoadJson<Dictionary<string,object>>(p.ConfigPath);
        config["name"]=n;Atomic(p.ConfigPath,json.Serialize(config));
        RefreshProfiles(n);
        Notify("已将当前音色重命名为「"+n+"」。");
    }
    void Delete(){
        var p=Editable();if(p==null)return;
        if(IsProtectedVoice(p)){Notify("这是受保护的默认音色。");return;}
        string message="确定删除「"+p.name+"」？其专用的本地参考副本和训练权重也会移除。原始导入录音和已编号的试听会保留。";
        if(MessageBox.Show(this,message,"删除当前音色",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        var other=Profiles().Where(x=>!String.Equals(x.ConfigPath,p.ConfigPath,StringComparison.OrdinalIgnoreCase)).ToList();
        var shared=new HashSet<string>(other.SelectMany(x=>new[]{x.audio,x.adapter}).Where(x=>!String.IsNullOrEmpty(x)).Select(x=>Path.GetFullPath(Path.Combine(root,x))),StringComparer.OrdinalIgnoreCase);
        StopAudio();
        File.Delete(p.ConfigPath);
        try{
            foreach(string rel in new[]{p.audio,p.adapter}){
                if(String.IsNullOrEmpty(rel))continue;
                string file=Path.GetFullPath(Path.Combine(root,rel));
                if(!InVoiceDirectory(file) || shared.Contains(file))continue;
                File.Delete(file);
                if(file.EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase))File.Delete(Path.ChangeExtension(file,"metrics.json"));
            }
        }finally{
            var next=other.OrderByDescending(x=>x.listPriority).FirstOrDefault(x=>File.Exists(Path.Combine(root,x.audio)) && (String.IsNullOrEmpty(x.modelSize)?"0.6B":x.modelSize)==SelectedModel());
            RefreshProfiles(next==null?null:next.name);
        }
        Notify("已删除「"+p.name+"」。");
    }
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr FindWindow(string cls,string title);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr w,int m,IntPtr a,IntPtr b);
    [STAThread] static void Main(){bool first;using(var mutex=new Mutex(true,"Local\\TingJianReader",out first)){
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        if(!first){var existing=FindWindow(null,"听笺 · 本地朗读");if(existing!=IntPtr.Zero)PostMessage(existing,0x8031,IntPtr.Zero,IntPtr.Zero);return;}
        try{Application.Run(new ReaderForm());}catch(Exception e){MessageBox.Show(e.Message,"听笺");}}}
}










