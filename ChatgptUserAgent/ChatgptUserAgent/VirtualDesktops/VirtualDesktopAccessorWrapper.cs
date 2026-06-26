using System;
using System.Runtime.InteropServices;

namespace ChatgptUserAgent.VirtualDesktops
{
    public static class VirtualDesktopAccessorWrapper
    {
        private const string Dll = "VirtualDesktopAccessor.dll";

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GetDesktopCount();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GetCurrentDesktopNumber();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern Guid GetDesktopIdByNumber(int number);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GetDesktopNumberByHWND(IntPtr hwnd);
    }
}
