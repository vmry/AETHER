using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using System.Runtime.InteropServices;
using Windows.System;
using WinRT.Interop;

namespace AETHER;

public sealed partial class MainWindow
{
    // When the restored page has no focusable element yet, Windows can send
    // WM_KEYDOWN to the top-level HWND rather than the XAML content island.
    // Subclass only our own HWND. Picker dialogs have their own HWND.
    static class OpenWindow
    {
        internal delegate nint Proc(nint window,uint msg,nuint key,nint flags,nuint id,nuint state);
        [DllImport("comctl32.dll",ExactSpelling=true)]
        internal static extern bool SetWindowSubclass(nint h,Proc proc,nuint id,nuint state);
        [DllImport("comctl32.dll",ExactSpelling=true)]
        internal static extern bool RemoveWindowSubclass(nint h,Proc proc,nuint id);
        [DllImport("comctl32.dll",ExactSpelling=true)]
        internal static extern nint DefSubclassProc(nint h,uint msg,nuint key,nint flags);
        [DllImport("user32.dll")]internal static extern short GetKeyState(int key);
    }
    OpenWindow.Proc? localShortcut;
    void InstallOpenShortcut()
    {
        var handle=WindowNative.GetWindowHandle(this);
        localShortcut=OpenMessage;
        if(OpenWindow.SetWindowSubclass(handle,localShortcut,23,0))
            Closed+=(_,_)=>OpenWindow.RemoveWindowSubclass(handle,localShortcut,23);
        var accelerator=new KeyboardAccelerator{Key=VirtualKey.O,Modifiers=VirtualKeyModifiers.Control};
        accelerator.Invoked+=(_,e)=>{e.Handled=true;DispatchOpen();};
        Root.KeyboardAccelerators.Add(accelerator);
    }
    nint OpenMessage(nint h,uint msg,nuint key,nint flags,nuint id,nuint state)
    {
        if(msg==0x100&&key==0x4F&&OpenWindow.GetKeyState(17)<0&&
            OpenWindow.GetKeyState(18)>=0&&OpenWindow.GetKeyState(16)>=0)
        {
            if((flags&0x40000000)==0)DispatcherQueue.TryEnqueue(DispatchOpen);
            return 0;
        }
        return OpenWindow.DefSubclassProc(h,msg,key,flags);
    }
    void DispatchOpen()
    {
        if(closing||dialogActive||applyingUpdate||pickingVideo||Choosing)return;
        OpenVideo();
    }
}
