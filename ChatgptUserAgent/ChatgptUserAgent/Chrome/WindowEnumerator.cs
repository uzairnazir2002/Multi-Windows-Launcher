//using System;
//using System.Collections.Generic;
//using System.Runtime.InteropServices;

//namespace ChatgptUserAgent.Chrome
//{
//    public static class WindowEnumerator
//    {
//        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

//        [DllImport("user32.dll")]
//        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

//        public static List<IntPtr> GetAllWindows()
//        {
//            var list = new List<IntPtr>();

//            EnumWindows((hWnd, l) =>
//            {
//                list.Add(hWnd);
//                return true;
//            }, IntPtr.Zero);

//            return list;
//        }
//    }
//}
