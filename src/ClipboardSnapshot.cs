using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

internal sealed class ClipboardSnapshot : IDisposable {
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll",SetLastError=true)] static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClipboardFormatName(uint format,StringBuilder name,int capacity);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format,IntPtr handle);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr handle);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr handle);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("ole32.dll")] static extern IntPtr OleDuplicateData(IntPtr handle,ushort format,uint flags);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);

    const uint Bitmap=2, Dib=8, Palette=9, UnicodeText=13, DibV5=17;
    const ulong MaxBytes=256UL*1024*1024;
    readonly List<KeyValuePair<uint,IntPtr>> blocks=new List<KeyValuePair<uint,IntPtr>>();
    public uint Sequence {get;private set;}

    // Only accept registered formats whose bytes represent the data itself.
    // OLE links, process-owned handles and virtual files need their original owner.
    static readonly HashSet<string> names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
        "HTML Format","Rich Text Format","Rich Text Format Without Objects","CSV",
        "PNG","image/png","JFIF","image/jpeg","GIF","image/gif","image/bmp",
        "UniformResourceLocator","UniformResourceLocatorW","Preferred DropEffect",
        "ExcludeClipboardContentFromMonitorProcessing","CanIncludeInClipboardHistory","CanUploadToCloudClipboard",
        "Chromium internal source RFH token","Chromium Web Custom MIME Data Format","Chromium internal source URL"
    };
    static bool Supported(uint format){
        if(format==1 || format==Bitmap || format==6 || format==7 || format==Dib || format==Palette ||
           format==11 || format==12 || format==UnicodeText || format==15 || format==16 || format==DibV5)return true;
        var name=new StringBuilder(256);
        return format>=49152 && GetClipboardFormatName(format,name,name.Capacity)>0 && names.Contains(name.ToString());
    }
    static void Open(IntPtr window){
        for(int i=0;i<12;i++){
            if(OpenClipboard(window))return;
            Thread.Sleep(12);
        }
        throw new InvalidOperationException("剪贴板正被占用，请重试。");
    }
    public static ClipboardSnapshot Capture(IntPtr window,uint expected){
        Open(window);
        var snapshot=new ClipboardSnapshot();
        try{
            if(GetClipboardSequenceNumber()!=expected)throw new InvalidOperationException("剪贴板已经变化，请重试。");
            var formats=new List<uint>();
            uint format=0;
            while((format=EnumClipboardFormats(format))!=0){
                if(!Supported(format))throw new InvalidOperationException("原剪贴板含应用专用数据，已为你保留。请手动复制选区，再从托盘朗读。");
                formats.Add(format);
            }
            if(Marshal.GetLastWin32Error()!=0)throw new InvalidOperationException("无法列出剪贴板格式，请重试。");
            ulong total=0;
            foreach(uint f in formats){
                IntPtr source=GetClipboardData(f);
                if(source==IntPtr.Zero)throw new InvalidOperationException("无法暂存剪贴板，请手动复制。");
                if(f!=Bitmap && f!=Palette){
                    ulong length=GlobalSize(source).ToUInt64();
                    if(length==0 || length>MaxBytes-total)throw new InvalidOperationException("剪贴板内容过大或无法完整保存，请手动复制。");
                    total+=length;
                }
                IntPtr duplicate=OleDuplicateData(source,(ushort)f,2);
                if(duplicate==IntPtr.Zero)throw new InvalidOperationException("无法暂存剪贴板，请手动复制。");
                snapshot.blocks.Add(new KeyValuePair<uint,IntPtr>(f,duplicate));
            }
            // Delayed rendering may increment the sequence inside our clipboard lock.
            snapshot.Sequence=GetClipboardSequenceNumber();
            return snapshot;
        }catch{snapshot.Dispose();throw;}finally{CloseClipboard();}
    }

    public static string ReadCopiedText(IntPtr window,ref uint copied){
        Open(window);
        try{
            if(GetClipboardSequenceNumber()!=copied)throw new InvalidOperationException("剪贴板已变化，请重试。");
            if(!IsClipboardFormatAvailable(UnicodeText))return "";
            IntPtr handle=GetClipboardData(UnicodeText);
            copied=GetClipboardSequenceNumber();
            if(handle==IntPtr.Zero)return "";
            ulong length=GlobalSize(handle).ToUInt64();
            if(length>MaxBytes)throw new InvalidOperationException("选区过大，请选择较短的文字。");
            IntPtr ptr=GlobalLock(handle);
            if(ptr==IntPtr.Zero)return "";
            try{
                string value=Marshal.PtrToStringUni(ptr,(int)(length/2));
                int end=value.IndexOf('\0');
                return end<0?value:value.Substring(0,end);
            }finally{GlobalUnlock(handle);}
        }finally{CloseClipboard();}
    }
    public void Restore(IntPtr window,uint copied){
        Open(window);
        try{
            if(GetClipboardSequenceNumber()!=copied)return;
            if(!EmptyClipboard())throw new InvalidOperationException("系统未能恢复剪贴板。");
            bool complete=true;
            for(int i=0;i<blocks.Count;i++){
                var item=blocks[i];
                if(SetClipboardData(item.Key,item.Value)==IntPtr.Zero){complete=false;continue;}
                blocks[i]=new KeyValuePair<uint,IntPtr>(item.Key,IntPtr.Zero);
            }
            if(!complete)throw new InvalidOperationException("系统未能完整恢复剪贴板。");
        }finally{CloseClipboard();}
    }
    public void Dispose(){
        foreach(var item in blocks){
            if(item.Value==IntPtr.Zero)continue;
            if(item.Key==Bitmap || item.Key==Palette)DeleteObject(item.Value);
            else GlobalFree(item.Value);
        }
        blocks.Clear();
    }
}