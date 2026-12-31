using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.ComponentModel;
using CuiGuang.Rendering;

sealed class GameHost : HwndHost
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode, SetLastError=true)]
    static extern nint CreateWindowEx(int exStyle,string cls,string title,int style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll")]static extern bool DestroyWindow(nint hwnd);
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        // WS_CHILD | WS_VISIBLE | WS_DISABLED: pointer input belongs to the surrounding window.
        var handle=CreateWindowEx(0,"STATIC","",0x58000000,0,0,16,9,parent.Handle,0,0,0);
        if(handle==0)throw new Win32Exception();
        return new HandleRef(this,handle);
    }
    protected override void DestroyWindowCore(HandleRef handle)=>DestroyWindow(handle.Handle);
}
