using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace ChatgptUserAgent.Chrome
{
    public static class ChromeHelper
    {
        // -----------------------------
        // Win32
        // -----------------------------
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        private const int SW_SHOWMINNOACTIVE = 7; // minimized without activating
        private const int SW_MINIMIZE = 6;

        // -----------------------------
        // Existing: Get visible Chrome HWNDs
        // -----------------------------
        public static IEnumerable<int> GetChromeWindowHandles()
        {
            var list = new List<int>();

            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd))
                    return true;

                GetWindowThreadProcessId(hWnd, out int pid);

                try
                {
                    var p = Process.GetProcessById(pid);
                    if (p.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase))
                        list.Add(hWnd.ToInt32());
                }
                catch
                {
                    // process may no longer exist
                }

                return true;
            }, IntPtr.Zero);

            return list;
        }

        // -----------------------------
        // NEW: Create a new Chrome window and return *its* HWND reliably
        // -----------------------------
        public static int CreateMinimizedChromeWindow(string url)
        {
            // Snapshot current Chrome windows
            var before = new HashSet<int>(GetChromeWindowHandles());

            // Launch Chrome new window
            var psi = new ProcessStartInfo
            {
                FileName = "chrome.exe",
                Arguments = $"--new-window \"{url}\"",
                UseShellExecute = true
            };

            Process.Start(psi);

            // Find the new window by set-diff
            int hwnd = WaitForNewChromeWindow(before, timeoutMs: 8000, pollMs: 100);

            if (hwnd != -1)
            {
                // Minimize without stealing focus
                try
                {
                    ShowWindowAsync((IntPtr)hwnd, SW_SHOWMINNOACTIVE);
                }
                catch
                {
                    try { ShowWindowAsync((IntPtr)hwnd, SW_MINIMIZE); } catch { }
                }
            }

            return hwnd;
        }

        private static int WaitForNewChromeWindow(HashSet<int> before, int timeoutMs, int pollMs)
        {
            var sw = Stopwatch.StartNew();

            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                var now = new HashSet<int>(GetChromeWindowHandles());
                now.ExceptWith(before);

                // If any new window appeared, take it
                if (now.Count > 0)
                {
                    // If multiple, just take the first
                    return now.First();
                }

                Thread.Sleep(pollMs);
            }

            return -1;
        }

        // -----------------------------
        // Optional: keep compatibility if your code still calls this
        // (but it's unreliable; better to stop using it)
        // -----------------------------
        public static int GetLatestChromeWindowHandle()
        {
            // Worst-case fallback: just return any handle
            // (kept only so older code compiles)
            return GetChromeWindowHandles().LastOrDefault();
        }
    }
}
