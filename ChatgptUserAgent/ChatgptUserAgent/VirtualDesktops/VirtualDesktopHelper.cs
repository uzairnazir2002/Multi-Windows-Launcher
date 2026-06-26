using System;
using System.Runtime.InteropServices;

namespace ChatgptUserAgent.VirtualDesktops
{
    public static class VirtualDesktopHelper
    {
        [DllImport("VirtualDesktopAccessor.dll", EntryPoint = "GetDesktopCount")]
        private static extern int GetDesktopCount();

        [DllImport("VirtualDesktopAccessor.dll", EntryPoint = "GetCurrentDesktopNumber")]
        private static extern int GetCurrentDesktopNumber();

        [DllImport("VirtualDesktopAccessor.dll", EntryPoint = "GetWindowDesktopNumber")]
        private static extern int GetWindowDesktopNumber(IntPtr hWnd);

        [DllImport("VirtualDesktopAccessor.dll", EntryPoint = "MoveWindowToDesktopNumber")]
        private static extern int MoveWindowToDesktopNumber(IntPtr hWnd, int desktopNumber);

        // OPTIONAL (exists in many VDA builds). Safe-wrapped.
        [DllImport("VirtualDesktopAccessor.dll", EntryPoint = "GoToDesktopNumber")]
        private static extern int GoToDesktopNumber(int desktopNumber);

        public static int GetDesktopCountSafe()
        {
            try
            {
                int c = GetDesktopCount();
                return c < 1 ? 1 : c;
            }
            catch { return 1; }
        }

        public static int GetWindowDesktopIndex(int hWnd)
        {
            try { return GetWindowDesktopNumber((IntPtr)hWnd); }
            catch { return -1; }
        }

        public static int GetCurrentDesktopIndexSafe()
        {
            try { return GetCurrentDesktopNumber(); }
            catch { return -1; }
        }

        public static void MoveWindowToDesktop(int hWnd, int desktopIndex)
        {
            try { MoveWindowToDesktopNumber((IntPtr)hWnd, desktopIndex); }
            catch { }
        }

        public static bool TryGoToDesktop(int desktopIndex)
        {
            try
            {
                GoToDesktopNumber(desktopIndex);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
