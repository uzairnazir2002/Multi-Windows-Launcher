using ChatgptUserAgent.Pipes;
using ChatgptUserAgent.WebSocketName;
using ChatgptUserAgent.VirtualDesktops;
using ChatgptUserAgent.Chrome;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using System.Threading.Tasks;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace ChatgptUserAgent
{
    internal class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("ChatGPT User Agent Started.");

            // Start Named Pipe Server
            var pipeServer = new UserAgentPipeServer();
            pipeServer.Start();
            Console.WriteLine("Named Pipe Server Started.");

            // Start WebSocket server
            AgentWebSocketServer.Start();
            Console.WriteLine("WebSocket server running: ws://127.0.0.1:9001/ws/");

            // Start HTTP API server (port 5000)
            StartHttpServer();
            Console.WriteLine("HTTP API server running on http://127.0.0.1:5000/");

            System.Threading.Thread.Sleep(Timeout.Infinite);
        }

        // ----------------------------
        // HTTP SERVER
        // ----------------------------
        public static void StartHttpServer()
        {
            HttpListener listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:5000/");

            try
            {
                listener.Start();
                Console.WriteLine("HTTP Server started on http://127.0.0.1:5000");

                Task.Run(() =>
                {
                    while (true)
                    {
                        try
                        {
                            var context = listener.GetContext();
                            var request = context.Request;
                            var response = context.Response;

                            if (request.HttpMethod == "GET" &&
                                request.Url.AbsolutePath.StartsWith("/api/ChatGPT/health", StringComparison.OrdinalIgnoreCase))
                            {
                                try
                                {
                                    response.StatusCode = 200;
                                    response.ContentType = "application/json";
                                    byte[] buffer = Encoding.UTF8.GetBytes("{\"status\":\"healthy\"}");
                                    response.OutputStream.Write(buffer, 0, buffer.Length);
                                    response.OutputStream.Flush();
                                }
                                catch (Exception ex)
                                {
                                    Console.WriteLine($"Error processing health check: {ex.Message}");
                                    try { response.StatusCode = 500; } catch { }
                                }
                                finally
                                {
                                    try { response.Close(); } catch { }
                                    Console.WriteLine("Health check response sent and closed.");
                                }
                                continue;
                            }

                            if (request.HttpMethod == "POST" &&
                                request.Url.AbsolutePath.StartsWith("/api/ChatGPT/open", StringComparison.OrdinalIgnoreCase))
                            {
                                HandleOpenChatGptRequest(request, response);
                                continue;
                            }

                            WriteJsonAndClose(response, 404, new { status = "not-found", path = request.Url.AbsolutePath });
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"HTTP loop error: {ex.Message}");
                            Console.WriteLine(ex.StackTrace);
                        }
                    }
                });
            }
            catch (HttpListenerException ex)
            {
                Console.WriteLine($"Error starting HttpListener: {ex.Message}");
            }
        }

        // ----------------------------
        // POST /api/ChatGPT/open
        // ----------------------------
        private static void HandleOpenChatGptRequest(HttpListenerRequest request, HttpListenerResponse response)
        {
            Console.WriteLine($"Received request: {request.HttpMethod} {request.Url.AbsolutePath}");

            try
            {
                using var reader = new StreamReader(request.InputStream);
                string body = reader.ReadToEnd();

                var payload = JsonConvert.DeserializeObject<LaunchPayload>(body);

                if (payload == null || string.IsNullOrWhiteSpace(payload.EmailId))
                {
                    WriteJsonAndClose(response, 400, new { status = "invalid-payload" });
                    return;
                }

                Console.WriteLine($"Processing EmailId: {payload.EmailId}");

                // Run the “pick desktop + open tab/window” flow
                var result = OpenChatGptForEmail(payload.EmailId);
                WriteJsonAndClose(response, 200, result);
            }
            catch (JsonException jex)
            {
                Console.WriteLine($"JSON parse error: {jex.Message}");
                WriteJsonAndClose(response, 400, new { status = "invalid-json", message = jex.Message });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error processing request: {ex.Message}");
                WriteJsonAndClose(response, 500, new { status = "error", message = ex.Message });
            }
        }

        // ----------------------------
        // CORE FLOW (Option A)
        // ----------------------------
        public static object OpenChatGptForEmail(string emailId)
        {
            // 1) Ask Chrome extension for tab inventory (windowId + hasChatGptTab + rect)
            var invRaw = AgentWebSocketServer.RequestAsync("listChatGptWindows", null, timeoutMs: 5000)
                                             .GetAwaiter().GetResult();

            if (string.IsNullOrWhiteSpace(invRaw))
                return new { status = "ws-timeout", message = "No response from Chrome extension over WS." };

            List<InvWindow> inv;
            try
            {
                var envelope = JsonConvert.DeserializeObject<WsEnvelope>(invRaw);
                if (envelope?.cmd != "listChatGptWindows:result" || envelope.data == null)
                    return new { status = "ws-invalid", message = "Unexpected WS response.", raw = invRaw };

                inv = envelope.data;
            }
            catch (Exception ex)
            {
                return new { status = "ws-parse-failed", message = ex.Message, raw = invRaw };
            }

            // 2) Build HWND list + rects
            var hwnds = ChromeHelper.GetChromeWindowHandles().ToList();
            var hwndRects = hwnds.Select(h => new HwndRect { Hwnd = h, Rect = GetRectSafe(h) })
                                 .Where(x => x.Rect.HasValue)
                                 .ToList();

            // 3) Map inventory windowId -> desktopIndex using rect matching
            var windowDesktop = new Dictionary<int, int>(); // windowId -> desktopIndex
            var usedHwnd = new HashSet<int>();

            foreach (var w in inv)
            {
                var best = FindBestHwndMatch(w.rect, hwndRects, usedHwnd);
                if (best == null) continue;

                usedHwnd.Add(best.Hwnd);
                int desk = VirtualDesktopHelper.GetWindowDesktopIndex(best.Hwnd);
                if (desk >= 0) windowDesktop[w.windowId] = desk;
            }

            // 4) Mark desktops that already have ChatGPT tabs
            var usedDesktops = new HashSet<int>();
            foreach (var w in inv.Where(x => x.hasChatGptTab))
            {
                if (windowDesktop.TryGetValue(w.windowId, out int d) && d >= 0)
                    usedDesktops.Add(d);
            }

            int count = VirtualDesktopHelper.GetDesktopCountSafe();
            int current = VirtualDesktopHelper.GetCurrentDesktopIndexSafe();

            var freeCandidates = Enumerable.Range(0, count)
                                           .Where(d => !usedDesktops.Contains(d))
                                           .ToList();

            if (freeCandidates.Count == 0)
                return new { status = "no-free-desktop" };

            // Prefer a free desktop that is NOT current (less user disruption)
            int targetDesktop = freeCandidates.FirstOrDefault(d => d != current);
            if (targetDesktop == 0 && current == 0 && !freeCandidates.Contains(0))
                targetDesktop = freeCandidates[0];
            if (!freeCandidates.Contains(targetDesktop))
                targetDesktop = freeCandidates[0];

            // 5) If there is an existing Chrome window on that desktop (and it has no ChatGPT tab),
            // reuse it: ask extension to open a background tab in that window.
            var anyWindowOnTargetDesktop =
                inv.FirstOrDefault(w => windowDesktop.TryGetValue(w.windowId, out int d) && d == targetDesktop);

            if (anyWindowOnTargetDesktop != null)
            {
                // Confirm that window doesn't already have chatgpt tab (should be true because desktop is "free",
                // but safe anyway)
                if (!anyWindowOnTargetDesktop.hasChatGptTab)
                {
                    var openRaw = AgentWebSocketServer.RequestAsync(
                        "openChatGptTabInWindow",
                        new { windowId = anyWindowOnTargetDesktop.windowId, url = "https://chatgpt.com" },
                        timeoutMs: 5000
                    ).GetAwaiter().GetResult();

                    return new
                    {
                        status = "opened",
                        mode = "reuse-window",
                        desktop = targetDesktop,
                        chromeWindowId = anyWindowOnTargetDesktop.windowId,
                        ws = openRaw
                    };
                }
            }

            // 6) Otherwise open a new minimized Chrome window and move it to the target desktop
            int newHwnd = ChromeHelper.CreateMinimizedChromeWindow("https://chatgpt.com");

            if (newHwnd <= 0)
                return new { status = "failed", reason = "new-chrome-hwnd-not-found", desktop = targetDesktop };

            VirtualDesktopHelper.MoveWindowToDesktop(newHwnd, targetDesktop);

            return new
            {
                status = "opened",
                mode = "new-window",
                desktop = targetDesktop,
                hwnd = newHwnd
            };
        }

        // ----------------------------
        // Window rect + matching
        // ----------------------------
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        private struct RECT { public int Left, Top, Right, Bottom; }

        private struct Rect4 { public int left, top, width, height; }

        private class HwndRect
        {
            public int Hwnd { get; set; }
            public RECT? Rect { get; set; }
        }

        private static RECT? GetRectSafe(int hwnd)
        {
            try
            {
                if (GetWindowRect((IntPtr)hwnd, out RECT r))
                    return r;
            }
            catch { }
            return null;
        }

        private static HwndRect? FindBestHwndMatch(Rect4 inv, List<HwndRect> hwndRects, HashSet<int> used)
        {
            // Allow for DPI scaling / minor mismatches by trying a few scale factors
            double[] scales = new[] { 1.0, 1.25, 1.5, 2.0 };

            HwndRect? best = null;
            double bestScore = double.MaxValue;

            foreach (var hr in hwndRects)
            {
                if (used.Contains(hr.Hwnd)) continue;
                if (!hr.Rect.HasValue) continue;

                var r = hr.Rect.Value;
                int hwLeft = r.Left;
                int hwTop = r.Top;
                int hwW = r.Right - r.Left;
                int hwH = r.Bottom - r.Top;

                foreach (var s in scales)
                {
                    double left = inv.left * s;
                    double top = inv.top * s;
                    double w = inv.width * s;
                    double h = inv.height * s;

                    // Weighted score: position matters more than size
                    double score =
                        Math.Abs(hwLeft - left) * 2.0 +
                        Math.Abs(hwTop - top) * 2.0 +
                        Math.Abs(hwW - w) * 1.0 +
                        Math.Abs(hwH - h) * 1.0;

                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = hr;
                    }
                }
            }

            // If score is gigantic, treat as no match
            if (best == null) return null;
            if (bestScore > 2000) return null;

            return best;
        }

        // ----------------------------
        // RESPONSE HELPER
        // ----------------------------
        private static void WriteJsonAndClose(HttpListenerResponse response, int statusCode, object obj)
        {
            try
            {
                string json = JsonConvert.SerializeObject(obj);
                byte[] buffer = Encoding.UTF8.GetBytes(json);

                response.StatusCode = statusCode;
                response.ContentType = "application/json";

                response.OutputStream.Write(buffer, 0, buffer.Length);
                response.OutputStream.Flush();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"WriteJsonAndClose error: {ex.Message}");
            }
            finally
            {
                try { response.Close(); } catch { }
            }
        }

        // ----------------------------
        // WS response models (for parsing extension reply)
        // ----------------------------
        private class WsEnvelope
        {
            public string from { get; set; }
            public string cmd { get; set; }
            public string requestId { get; set; }
            public List<InvWindow> data { get; set; }
        }

        private class InvWindow
        {
            public int windowId { get; set; }
            public bool hasChatGptTab { get; set; }
            public Rect4 rect { get; set; }
        }

        // ----------------------------
        // Request models
        // ----------------------------
        private class LaunchPayload
        {
            public string EmailId { get; set; }
            public DebugMessageModel DebugMessage { get; set; }
        }

        private class DebugMessageModel
        {
            public int id { get; set; }
            public string author { get; set; }
            public string subject { get; set; }
            public DateTime? date { get; set; }
        }
    }
}
