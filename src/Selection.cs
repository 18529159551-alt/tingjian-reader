using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

internal static class Selection {
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr window,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr window,int id);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out uint pid);
    static uint Pid(IntPtr h){uint pid; GetWindowThreadProcessId(h,out pid);return pid;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,System.Text.StringBuilder s,int max);
    private delegate bool EnumChild(IntPtr hwnd,IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h,EnumChild cb,IntPtr l);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder s,int max);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr hwnd,uint id,ref Guid iid,[MarshalAs(UnmanagedType.IDispatch)] out object obj);
    static string ExcelText(IntPtr target){
        IntPtr sheet=IntPtr.Zero;
        EnumChildWindows(target,delegate(IntPtr h,IntPtr l){var name=new System.Text.StringBuilder(128);GetClassName(h,name,128);if(name.ToString()=="EXCEL7"){sheet=h;return false;}return true;},IntPtr.Zero);
        if(sheet==IntPtr.Zero)return "";
        Guid dispatch=new Guid("00020400-0000-0000-C000-000000000046");object native;
        if(AccessibleObjectFromWindow(sheet,0xfffffff0,ref dispatch,out native)!=0)return "";
        try{
            dynamic window=native;dynamic selected=window.Selection;
            dynamic region=window.Application.Intersect(selected,selected.Worksheet.UsedRange);
            if(region==null)return "";
            var lines=new System.Collections.Generic.List<string>();
            foreach(dynamic area in region.Areas){
                if(Convert.ToDouble(area.CountLarge)>20000)throw new InvalidOperationException("选区超过两万个单元格，请选择较小区域。");
                if(Convert.ToDouble(area.CountLarge)==1){lines.Add(Convert.ToString(area.Text));continue;}
                object[,] values=(object[,])area.Value2;
                for(int i=1;i<=values.GetLength(0);i++){
                    var row=new string[values.GetLength(1)];
                    for(int j=1;j<=row.Length;j++)row[j-1]=Convert.ToString(values[i,j]);
                    lines.Add(String.Join(" ",row));
                }
            }
            return String.Join("\n",lines).Trim();
        }catch(Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){return "";}
    }
    static bool IsChromium(IntPtr window){
        var name=new System.Text.StringBuilder(128);
        GetClassName(window,name,name.Capacity);
        return name.ToString().StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal);
    }
    static readonly PropertyCondition documents=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumChild callback,IntPtr arg);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    static int warming;

    // Asking for the document provider activates Chromium's on-demand accessibility tree.
    // This background operation does not read text, activate a window, or touch the clipboard.
    public static void WarmUp(){
        if(System.Threading.Interlocked.Exchange(ref warming,1)!=0)return;
        Task.Run(delegate {
            try{
                EnumWindows(delegate(IntPtr h,IntPtr arg){
                    if(IsWindowVisible(h) && IsChromium(h)){
                        try{AutomationElement.FromHandle(h).FindFirst(TreeScope.Descendants,documents);}
                        catch(ElementNotAvailableException){}catch(COMException){}catch(InvalidOperationException){}
                    }
                    return true;
                },IntPtr.Zero);
            }finally{System.Threading.Interlocked.Exchange(ref warming,0);}
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GuiThreadInfo{
        public int size,flags;
        public IntPtr active,focus,capture,menuOwner,moveSize,caret;
        public System.Drawing.Rectangle caretRect;
    }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint threadId,ref GuiThreadInfo info);
    static IntPtr KeyboardFocus(IntPtr target){
        uint pid;
        uint thread=GetWindowThreadProcessId(target,out pid);
        var info=new GuiThreadInfo{size=Marshal.SizeOf(typeof(GuiThreadInfo))};
        if(thread==0 || !GetGUIThreadInfo(thread,ref info) || info.focus==IntPtr.Zero)
            throw new InvalidOperationException("无法确认当前输入区域，请重试。");
        return info.focus;
    }
    static void CheckWindow(IntPtr target){
        if(GetForegroundWindow()!=target)throw new InvalidOperationException("焦点已变动，请重试。");
    }
    static System.Collections.Generic.List<AutomationElement> FocusPath(IntPtr target){
        CheckWindow(target);
        var path=new System.Collections.Generic.List<AutomationElement>();
        var walker=TreeWalker.RawViewWalker;
        var el=AutomationElement.FocusedElement;
        for(int depth=0;el!=null && depth<128;depth++,el=walker.GetParent(el)){
            if(el.Current.IsPassword)throw new InvalidOperationException("此处是密码输入区域。");
            path.Add(el);
            if(new IntPtr(el.Current.NativeWindowHandle)==target)return path;
        }
        throw new ElementNotAvailableException("无法确认选区的焦点，请重新选中文字。");
    }
    static string SelectedText(AutomationElement el){
        object pattern;
        if(!el.TryGetCurrentPattern(TextPattern.Pattern,out pattern))return "";
        var ranges=((TextPattern)pattern).GetSelection();
        if(ranges==null)return "";
        return String.Join("\n",ranges.Select(r=>r.GetText(-1))).Trim();
    }
    static string Query(IntPtr target,uint pid,bool chromium){
        var path=FocusPath(target);
        foreach(var el in path){
            string value=SelectedText(el);
            if(value.Length>0)return value;
        }
        string app;
        using(var process=Process.GetProcessById((int)pid))app=process.ProcessName;
        if(app.Equals("EXCEL",StringComparison.OrdinalIgnoreCase))return ExcelText(target);
        if(app.Equals("POWERPNT",StringComparison.OrdinalIgnoreCase)){
            try{
                dynamic ppt=Marshal.GetActiveObject("PowerPoint.Application");
                dynamic window=ppt.ActiveWindow;
                var title=new System.Text.StringBuilder(512);GetWindowText(target,title,title.Capacity);
                string doc=System.IO.Path.GetFileNameWithoutExtension((string)ppt.ActivePresentation.Name);
                if(!String.IsNullOrEmpty(doc) && title.ToString().StartsWith(doc,StringComparison.CurrentCultureIgnoreCase) && (int)window.Selection.Type==3)return ((string)window.Selection.TextRange.Text).Trim();
            }catch(Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}catch(COMException){}
        }
        if(chromium || app.Equals("notepad",StringComparison.OrdinalIgnoreCase)){
            // Chromium can report focus on the browser frame when the user marks page text.
            string found="";
            foreach(AutomationElement doc in AutomationElement.FromHandle(target).FindAll(TreeScope.Descendants,documents)){
                if(doc.Current.IsOffscreen || doc.Current.IsPassword)continue;
                string value=SelectedText(doc);
                if(value.Length==0)continue;
                if(found.Length>0 && found!=value)return "";
                found=value;
            }
            return found;
        }
        return "";
    }
    static bool ModifiersDown(){return new[]{0x11,0x12,0x10,0x5b,0x5c}.Any(k=>(GetAsyncKeyState(k)&0x8000)!=0);}
    public static async Task<string> Read(IntPtr target,bool copy){
        uint pid=Pid(target);
        if(target==IntPtr.Zero || pid==(uint)Process.GetCurrentProcess().Id)throw new Exception("请在其他窗口选中文字，再按朗读快捷键。");
        bool chromium=IsChromium(target);
        var query=Task.Run(delegate{
            int attempts=chromium?3:1;
            for(int i=0;i<attempts;i++){
                try{
                    string value=Query(target,pid,chromium);
                    if(!String.IsNullOrWhiteSpace(value))return value;
                }catch(ElementNotAvailableException){}catch(COMException){}
                if(i+1<attempts)System.Threading.Thread.Sleep(120*(i+1));
            }
            return "";
        });
        if(await Task.WhenAny(query,Task.Delay(3500))!=query)throw new Exception("应用的无障碍接口响应超时。可手动复制后从托盘朗读剪贴板。");
        string text=await query;
        CheckWindow(target);
        if(text.Length>0)return text;
        if(!copy)throw new Exception("应用未提供选区。可启用兼容复制，或手动复制后从托盘朗读剪贴板。");
        for(int i=0;i<80 && ModifiersDown();i++)await Task.Delay(15);
        if(ModifiersDown())throw new Exception("组合键未松开，请重试。");
        IntPtr focus=KeyboardFocus(target);
        var check=Task.Run(()=>FocusPath(target));
        if(await Task.WhenAny(check,Task.Delay(2000))!=check)throw new Exception("无法确认输入区域，请重试。");
        await check;
        CheckWindow(target);
        IntPtr ownerWindow=Application.OpenForms[0].Handle;
        using(var snapshot=ClipboardSnapshot.Capture(ownerWindow,GetClipboardSequenceNumber())){
            uint before=snapshot.Sequence;
            CheckWindow(target);
            if(KeyboardFocus(target)!=focus)throw new InvalidOperationException("输入区域已变化，请重试。");
            if(GetClipboardSequenceNumber()!=before || ModifiersDown())throw new Exception("组合键或剪贴板已变化，请重试。");
            SendKeys.SendWait("^c");
            for(int i=0;i<75 && before==GetClipboardSequenceNumber();i++)await Task.Delay(20);
            uint copied=GetClipboardSequenceNumber();
            if(before==copied)throw new Exception("没有复制到选中文字。");
            if(Pid(GetClipboardOwner())!=pid)throw new Exception("复制来源发生变化，已保留当前剪贴板。可手动复制后从托盘朗读。");
            try{
                CheckWindow(target);
                text=ClipboardSnapshot.ReadCopiedText(ownerWindow,ref copied);
                CheckWindow(target);
            }finally{
                if(Pid(GetClipboardOwner())==pid)snapshot.Restore(ownerWindow,copied);
            }
            if(String.IsNullOrWhiteSpace(text))throw new Exception("选区内没有可朗读文字。");
            return text;
        }
    }
}