using System.Collections.Generic;
using System.Text.Json;
using ChatgptUserAgent.Chrome;
using ChatgptUserAgent.VirtualDesktops;

namespace ChatgptUserAgent.Mapping
{
    public static class ChatGPTDesktopMapper
    {
        // Legacy: this maps CHROME WINDOWS -> DESKTOP (NOT chatgpt tabs)
        // Still useful for debugging / pipe commands.
        public static string GetChatGPTWindowsPerDesktopJson()
        {
            var results = new List<object>();

            var chromeWindows = ChromeHelper.GetChromeWindowHandles();

            foreach (int hWnd in chromeWindows)
            {
                int desk = VirtualDesktopHelper.GetWindowDesktopIndex(hWnd);
                if (desk < 0) continue;

                results.Add(new { windowId = hWnd, desktop = desk });
            }

            return JsonSerializer.Serialize(results);
        }

        // Legacy: "free desktop" means "no chrome window"
        // NOTE: your new Option-A Program.cs should NOT use this for real logic.
        public static int GetNextFreeDesktop()
        {
            int count = VirtualDesktopHelper.GetDesktopCountSafe();
            var chromeWindows = ChromeHelper.GetChromeWindowHandles();

            var used = new HashSet<int>();

            foreach (int hWnd in chromeWindows)
            {
                int d = VirtualDesktopHelper.GetWindowDesktopIndex(hWnd);
                if (d >= 0) used.Add(d);
            }

            for (int i = 0; i < count; i++)
            {
                if (!used.Contains(i)) return i;
            }

            return -1;
        }
    }
}
