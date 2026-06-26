// =====================================================
// Program.cs - Console Application Version (.NET 8)
// =====================================================

using ChatgptUserAgent.Pipes;
using ChatgptUserAgent.VirtualDesktops;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;

namespace ChatgptUserAgent
{
    internal class Program
    {
        // ----------------------------
        // CONFIG
        // ----------------------------
        private const string HttpPrefix = "http://127.0.0.1:5000/";
        private const string WsPrefix = "http://127.0.0.1:9001/ws/";
        private const int DELAY_BETWEEN_OPENS_MS = 10000;  // 10 seconds delay between each open

        private static readonly string MappingsFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ChatgptUserAgent",
            "email_chat_mappings.json"
        );

        private static readonly WsHub _wsHub = new WsHub();

        // Cache: Chrome extension windowId -> Win32 hwnd
        private static readonly ConcurrentDictionary<int, int> _winIdToHwnd = new();
        private static readonly SemaphoreSlim _openLock = new(1, 1);

        // Email to ChatId mapping (persistent)
        private static readonly ConcurrentDictionary<string, string> _emailToChatId = new(StringComparer.OrdinalIgnoreCase);

        // ----------------------------
        // QUEUE SYSTEM
        // ----------------------------
        private static readonly ConcurrentQueue<QueuedEmailRequest> _emailQueue = new();
        private static int _queuePosition = 0;
        private static readonly object _queueLock = new();

        private class QueuedEmailRequest
        {
            public string RequestId { get; set; } = "";
            public string EmailId { get; set; } = "";
            public DateTime QueuedAt { get; set; }
            public int QueuePosition { get; set; }
        }

        static void Main(string[] args)
        {
            Console.WriteLine("ChatGPT User Agent Started.");
            Console.WriteLine($"Queue delay between opens: {DELAY_BETWEEN_OPENS_MS}ms");

            // Load saved mappings from disk
            LoadMappingsFromDisk();

            // Start Named Pipes (optional / legacy)
            try
            {
                var pipeServer = new UserAgentPipeServer();
                pipeServer.Start();
                Console.WriteLine("Named Pipe Server Started.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Named Pipe Server failed to start: {ex.Message}");
            }

            // Start WebSocket server
            _wsHub.OnEmailChatMappingReceived += HandleEmailChatMapping;
            _wsHub.OnEmailChatMappingRemoved += HandleEmailChatMappingRemoved;
            _wsHub.Start(WsPrefix);
            Console.WriteLine("WebSocket server running: ws://127.0.0.1:9001/ws/");

            // Start Queue Processor
            StartQueueProcessor();
            Console.WriteLine("Queue processor started.");

            // Start HTTP API server
            StartHttpServer();
            Console.WriteLine("HTTP API server running on http://127.0.0.1:5000/");

            // Keep running
            Thread.Sleep(Timeout.Infinite);
        }

        // ----------------------------
        // QUEUE PROCESSOR
        // ----------------------------
        private static void StartQueueProcessor()
        {
            Task.Run(async () =>
            {
                Console.WriteLine("[Queue] Processor started, waiting for requests...");
                bool isFirstItem = true;

                while (true)
                {
                    if (_emailQueue.TryDequeue(out var request))
                    {
                        // Add delay BEFORE processing (except first item)
                        if (!isFirstItem)
                        {
                            Console.WriteLine($"[Queue] Waiting {DELAY_BETWEEN_OPENS_MS}ms before opening next tab...");
                            await Task.Delay(DELAY_BETWEEN_OPENS_MS);
                        }
                        isFirstItem = false;

                        Console.WriteLine($"[Queue] Processing: {request.EmailId} (position {request.QueuePosition})");

                        try
                        {
                            var result = await OpenChatGptForEmail(request.EmailId);
                            Console.WriteLine($"[Queue] Completed: {request.EmailId} - Result: {JsonConvert.SerializeObject(result)}");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[Queue] Error processing {request.EmailId}: {ex.Message}");
                        }
                    }
                    else
                    {
                        // No items in queue, reset first item flag and wait
                        isFirstItem = true;
                        await Task.Delay(100);
                    }
                }
            });
        }

        private static QueuedEmailRequest EnqueueEmail(string emailId)
        {
            int position;

            lock (_queueLock)
            {
                position = ++_queuePosition;
            }

            var request = new QueuedEmailRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                EmailId = emailId,
                QueuedAt = DateTime.Now,
                QueuePosition = position
            };

            _emailQueue.Enqueue(request);

            Console.WriteLine($"[Queue] Added: {emailId} at position {position} (queue size: {_emailQueue.Count})");

            return request;
        }

        // ----------------------------
        // MAPPING HANDLERS
        // ----------------------------
        private static void HandleEmailChatMapping(string emailId, string chatId)
        {
            if (string.IsNullOrWhiteSpace(emailId) || string.IsNullOrWhiteSpace(chatId))
                return;

            var normalizedEmail = emailId.Trim().ToLowerInvariant();

            Console.WriteLine($"[Mapping] Registering: {normalizedEmail} → {chatId}");

            _emailToChatId[normalizedEmail] = chatId;

            // Save to disk (async, fire and forget)
            Task.Run(() => SaveMappingsToDisk());
        }

        // Handle mapping removal when tab is closed
        private static void HandleEmailChatMappingRemoved(string emailId, string? chatId)
        {
            if (string.IsNullOrWhiteSpace(emailId))
                return;

            var normalizedEmail = emailId.Trim().ToLowerInvariant();

            if (_emailToChatId.TryRemove(normalizedEmail, out var removedChatId))
            {
                Console.WriteLine($"[Mapping] Removed: {normalizedEmail} (was → {removedChatId})");

                // Save to disk (async, fire and forget)
                Task.Run(() => SaveMappingsToDisk());
            }
            else
            {
                Console.WriteLine($"[Mapping] Remove requested but not found: {normalizedEmail}");
            }
        }

        private static async Task<(bool exists, int windowId, int tabId, string? chatId, string? reason)> CheckForExistingChatTab(string emailId)
        {
            if (string.IsNullOrWhiteSpace(emailId))
                return (false, 0, 0, null, null);

            var normalizedEmail = emailId.Trim().ToLowerInvariant();

            // Get all open ChatGPT tabs from extension
            var openTabs = await GetOpenChatGptTabs();

            Console.WriteLine($"[DuplicateCheck] Checking for: {normalizedEmail}");
            Console.WriteLine($"[DuplicateCheck] Open tabs count: {openTabs.Count}");

            // Check 1: Check if any open tab has matching emailId in URL
            foreach (var tab in openTabs)
            {
                if (!string.IsNullOrEmpty(tab.EmailId) &&
                    tab.EmailId.Equals(normalizedEmail, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[DuplicateCheck] ✓ Found open tab with emailId {tab.EmailId} in window {tab.WindowId}");
                    return (true, tab.WindowId, tab.TabId, tab.ChatId, "emailId-match");
                }
            }

            // Check 2: Check if we have a chatId mapping for this email
            if (_emailToChatId.TryGetValue(normalizedEmail, out var mappedChatId))
            {
                Console.WriteLine($"[DuplicateCheck] Found mapping: {normalizedEmail} → {mappedChatId}");

                // Check if any open tab has this chatId
                foreach (var tab in openTabs)
                {
                    if (tab.ChatId == mappedChatId)
                    {
                        Console.WriteLine($"[DuplicateCheck] ✓ Found open tab with chatId {mappedChatId} in window {tab.WindowId}");
                        return (true, tab.WindowId, tab.TabId, mappedChatId, "chatId-match");
                    }
                }

                Console.WriteLine($"[DuplicateCheck] Mapping exists but tab with chatId is not open");
            }
            else
            {
                Console.WriteLine($"[DuplicateCheck] No mapping found for: {normalizedEmail}");
            }

            return (false, 0, 0, null, null);
        }

        private static async Task<List<OpenChatTab>> GetOpenChatGptTabs()
        {
            var result = new List<OpenChatTab>();

            var response = await _wsHub.SendRequestAsync("listOpenChatTabs", null, timeoutMs: 2500);
            if (response == null) return result;

            var data = response["data"];
            if (data == null || data.Type != JTokenType.Array) return result;

            foreach (var item in data)
            {
                try
                {
                    var tab = new OpenChatTab
                    {
                        TabId = item["tabId"]?.Value<int>() ?? 0,
                        WindowId = item["windowId"]?.Value<int>() ?? 0,
                        ChatId = item["chatId"]?.Value<string>(),
                        EmailId = item["emailId"]?.Value<string>()
                    };
                    if (tab.TabId > 0) result.Add(tab);
                }
                catch { }
            }

            return result;
        }

        private static void LoadMappingsFromDisk()
        {
            try
            {
                if (!File.Exists(MappingsFilePath))
                {
                    Console.WriteLine("[Mappings] No saved mappings file found");
                    return;
                }

                var json = File.ReadAllText(MappingsFilePath);
                var mappings = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);

                if (mappings != null)
                {
                    foreach (var kv in mappings)
                    {
                        _emailToChatId[kv.Key] = kv.Value;
                    }
                    Console.WriteLine($"[Mappings] Loaded {mappings.Count} mappings from disk");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mappings] Error loading mappings: {ex.Message}");
            }
        }

        private static void SaveMappingsToDisk()
        {
            try
            {
                var directory = Path.GetDirectoryName(MappingsFilePath);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonConvert.SerializeObject(_emailToChatId.ToDictionary(k => k.Key, v => v.Value), Formatting.Indented);
                File.WriteAllText(MappingsFilePath, json);

                Console.WriteLine($"[Mappings] Saved {_emailToChatId.Count} mappings to disk");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mappings] Error saving mappings: {ex.Message}");
            }
        }

        // ----------------------------
        // HTTP SERVER
        // ----------------------------
        private static void StartHttpServer()
        {
            var listener = new HttpListener();
            listener.Prefixes.Add(HttpPrefix);

            try
            {
                listener.Start();
                Console.WriteLine($"HTTP Server started on {HttpPrefix}");

                Task.Run(async () =>
                {
                    while (true)
                    {
                        HttpListenerContext? context = null;
                        try
                        {
                            context = await listener.GetContextAsync();
                            _ = Task.Run(() => ProcessHttpContext(context));
                        }
                        catch (HttpListenerException ex)
                        {
                            Console.WriteLine($"HttpListenerException: {ex.Message}");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"HTTP loop exception: {ex.Message}");
                            try { context?.Response?.Close(); } catch { }
                        }
                    }
                });
            }
            catch (HttpListenerException ex)
            {
                Console.WriteLine($"Error starting HttpListener: {ex.Message}");
            }
        }

        private static void ProcessHttpContext(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;

            try
            {
                if (request.HttpMethod == "GET" &&
                    request.Url?.AbsolutePath.StartsWith("/api/ChatGPT/health", StringComparison.OrdinalIgnoreCase) == true)
                {
                    WriteJsonAndClose(response, 200, new { status = "healthy" });
                    return;
                }

                if (request.HttpMethod == "POST" &&
                    request.Url?.AbsolutePath.StartsWith("/api/ChatGPT/open", StringComparison.OrdinalIgnoreCase) == true)
                {
                    HandleOpenChatGptRequest(request, response);
                    return;
                }

                WriteJsonAndClose(response, 404, new { status = "not-found", path = request.Url?.AbsolutePath });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"ProcessHttpContext error: {ex.Message}");
                WriteJsonAndClose(response, 500, new { status = "error", message = ex.Message });
            }
        }

        private static void HandleOpenChatGptRequest(HttpListenerRequest request, HttpListenerResponse response)
        {
            Console.WriteLine($"Received request: {request.HttpMethod} {request.Url?.AbsolutePath}");

            try
            {
                using var reader = new StreamReader(request.InputStream);
                var body = reader.ReadToEnd();
                var payload = JsonConvert.DeserializeObject<LaunchPayload>(body);

                if (payload == null || string.IsNullOrWhiteSpace(payload.EmailId))
                {
                    WriteJsonAndClose(response, 400, new { status = "invalid-payload" });
                    return;
                }

                Console.WriteLine($"Queuing EmailId: {payload.EmailId}");

                // Add to queue instead of processing immediately
                var queuedRequest = EnqueueEmail(payload.EmailId);

                // Return immediately with queued status
                WriteJsonAndClose(response, 202, new
                {
                    status = "queued",
                    requestId = queuedRequest.RequestId,
                    position = queuedRequest.QueuePosition,
                    queueSize = _emailQueue.Count,
                    message = $"Request queued at position {queuedRequest.QueuePosition}"
                });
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
        // CORE LOGIC
        // ----------------------------
        private static async Task<object> OpenChatGptForEmail(string emailId)
        {
            await _openLock.WaitAsync();
            try
            {
                // Check for existing open tab first (by emailId OR chatId)
                var (exists, existingWindowId, existingTabId, existingChatId, reason) = await CheckForExistingChatTab(emailId);
                if (exists)
                {
                    Console.WriteLine($"[OpenChatGpt] DUPLICATE ({reason}) - Tab already open for {emailId}");
                    return new
                    {
                        status = "already-open",
                        windowId = existingWindowId,
                        tabId = existingTabId,
                        chatId = existingChatId,
                        reason = reason
                    };
                }

                var inventory = await TryGetInventoryWithRetries(3, 800);
                if (inventory == null)
                    return new { status = "ws-timeout", message = "No reply from Chrome extension (listChatGptWindows)." };

                int desktopCount = VirtualDesktopHelper.GetDesktopCountSafe();
                if (desktopCount < 1) desktopCount = 1;

                var hwndInfos = ChromeHwndEnumerator.GetChromeTopLevelWindows();
                RefreshCacheFromInventory(inventory, hwndInfos);

                var occupiedDesktops = new HashSet<int>();
                foreach (var w in inventory.Where(x => x.HasChatGptTab))
                {
                    var hwnd = ResolveHwndForWindowId(inventory, hwndInfos, w.WindowId);
                    if (hwnd <= 0) continue;

                    int d = VirtualDesktopHelper.GetWindowDesktopIndex(hwnd);
                    if (d >= 0) occupiedDesktops.Add(d);
                }

                int targetDesktop = -1;
                for (int i = 0; i < desktopCount; i++)
                {
                    if (occupiedDesktops.Contains(i)) continue;
                    targetDesktop = i;
                    break;
                }

                if (targetDesktop == -1)
                    return new { status = "no-free-desktop" };

                foreach (var w in inventory.Where(x => !x.HasChatGptTab))
                {
                    var hwnd = ResolveHwndForWindowId(inventory, hwndInfos, w.WindowId);
                    if (hwnd <= 0) continue;

                    int d = VirtualDesktopHelper.GetWindowDesktopIndex(hwnd);
                    if (d != targetDesktop) continue;

                    var ok = await SendOpenTabInWindow(w.WindowId, "https://chatgpt.com", emailId);
                    if (ok)
                        return new { status = "reused-window", desktop = targetDesktop, windowId = w.WindowId };
                }

                var before = new HashSet<int>(ChromeHwndEnumerator.GetChromeTopLevelWindows().Select(h => h.Hwnd));

                var created = await SendCreateWindow("https://chatgpt.com", emailId);
                if (created == null || !created.Ok)
                    return new { status = "create-failed" };

                var newHwndInfo = await WaitForNewChromeHwnd(before, created.Rect, timeoutMs: 7000, pollMs: 120);
                if (newHwndInfo == null || newHwndInfo.Hwnd <= 0)
                {
                    var inv2 = await TryGetInventoryWithRetries(2, 500);
                    if (inv2 != null)
                    {
                        var hwndInfos2 = ChromeHwndEnumerator.GetChromeTopLevelWindows();
                        var hwndFallback = ResolveHwndForWindowId(inv2, hwndInfos2, created.WindowId);
                        if (hwndFallback > 0)
                        {
                            VirtualDesktopHelper.MoveWindowToDesktop(hwndFallback, targetDesktop);
                            _winIdToHwnd[created.WindowId] = hwndFallback;
                            return new { status = "opened", desktop = targetDesktop, windowId = created.WindowId, note = "moved-via-fallback-rect" };
                        }
                    }

                    return new { status = "created-no-hwnd", desktop = targetDesktop, windowId = created.WindowId };
                }

                VirtualDesktopHelper.MoveWindowToDesktop(newHwndInfo.Hwnd, targetDesktop);
                _winIdToHwnd[created.WindowId] = newHwndInfo.Hwnd;

                return new { status = "opened", desktop = targetDesktop, windowId = created.WindowId };
            }
            finally
            {
                _openLock.Release();
            }
        }

        // ----------------------------
        // INVENTORY + CACHE / MAPPING
        // ----------------------------
        private static async Task<List<ExtWindow>?> TryGetInventoryWithRetries(int attempts, int delayMs)
        {
            for (int i = 1; i <= attempts; i++)
            {
                var inv = await TryGetInventory();
                if (inv != null) return inv;

                await Task.Delay(delayMs);
            }
            return null;
        }

        private static async Task<List<ExtWindow>?> TryGetInventory()
        {
            var res = await _wsHub.SendRequestAsync("listChatGptWindows", null, timeoutMs: 2500);
            if (res == null) return null;

            var data = res["data"];
            if (data == null || data.Type != JTokenType.Array) return null;

            var list = new List<ExtWindow>();
            foreach (var item in data)
            {
                try
                {
                    var w = item.ToObject<ExtWindow>();
                    if (w != null) list.Add(w);
                }
                catch { }
            }
            return list;
        }

        private static void RefreshCacheFromInventory(List<ExtWindow> inventory, List<ChromeHwndEnumerator.HwndInfo> hwndInfos)
        {
            var hwndSet = new HashSet<int>(hwndInfos.Select(h => h.Hwnd));

            foreach (var kv in _winIdToHwnd.ToArray())
            {
                if (!hwndSet.Contains(kv.Value))
                    _winIdToHwnd.TryRemove(kv.Key, out _);
            }

            var missing = inventory.Where(w => !_winIdToHwnd.ContainsKey(w.WindowId)).ToList();
            if (missing.Count == 0) return;

            var map = ChromeRectMapper.Assign(inventory, hwndInfos);
            foreach (var w in missing)
            {
                if (map.TryGetValue(w.WindowId, out var hwnd) && hwnd > 0)
                {
                    _winIdToHwnd[w.WindowId] = hwnd;
                }
            }
        }

        private static int ResolveHwndForWindowId(List<ExtWindow> inventory, List<ChromeHwndEnumerator.HwndInfo> hwndInfos, int windowId)
        {
            if (_winIdToHwnd.TryGetValue(windowId, out var cached) && cached > 0)
            {
                if (hwndInfos.Any(h => h.Hwnd == cached))
                    return cached;

                _winIdToHwnd.TryRemove(windowId, out _);
            }

            var ext = inventory.FirstOrDefault(w => w.WindowId == windowId);
            if (ext == null) return -1;

            var best = ChromeRectMapper.BestMatch(ext, hwndInfos);
            if (best > 0)
            {
                _winIdToHwnd[windowId] = best;
                return best;
            }

            return -1;
        }

        private static async Task<ChromeHwndEnumerator.HwndInfo?> WaitForNewChromeHwnd(
            HashSet<int> beforeHwnds,
            ExtRect? createdRect,
            int timeoutMs,
            int pollMs)
        {
            var sw = Stopwatch.StartNew();

            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                var now = ChromeHwndEnumerator.GetChromeTopLevelWindows();
                var diff = now.Where(h => !beforeHwnds.Contains(h.Hwnd)).ToList();

                if (diff.Count == 1)
                    return diff[0];

                if (diff.Count > 1)
                {
                    if (createdRect != null)
                    {
                        long Score(ChromeHwndEnumerator.HwndInfo h) =>
                            Math.Abs(h.Left - createdRect.Left) +
                            Math.Abs(h.Top - createdRect.Top) +
                            Math.Abs(h.Width - createdRect.Width) +
                            Math.Abs(h.Height - createdRect.Height);

                        return diff.OrderBy(Score).First();
                    }

                    return diff[0];
                }

                await Task.Delay(pollMs);
            }

            return null;
        }

        // ----------------------------
        // EXTENSION WS CALLS
        // ----------------------------
        private static async Task<bool> SendOpenTabInWindow(int windowId, string url, string emailId)
        {
            var payload = new JObject
            {
                ["windowId"] = windowId,
                ["url"] = url,
                ["emailId"] = emailId
            };

            var res = await _wsHub.SendRequestAsync("openChatGptTabInWindow", payload, timeoutMs: 2500);
            if (res == null) return false;

            var data = res["data"];
            return data?["ok"]?.Value<bool>() == true;
        }

        private static async Task<CreateWindowResult?> SendCreateWindow(string url, string emailId)
        {
            var payload = new JObject
            {
                ["url"] = url,
                ["emailId"] = emailId
            };

            var res = await _wsHub.SendRequestAsync("createChatGptWindow", payload, timeoutMs: 3000);
            if (res == null) return null;

            try
            {
                var data = res["data"];
                if (data == null) return null;
                return data.ToObject<CreateWindowResult>();
            }
            catch
            {
                return null;
            }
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
            catch
            {
                // Ignore write errors
            }
            finally
            {
                try { response.Close(); } catch { }
            }
        }
    }

    // ----------------------------
    // REQUEST MODELS
    // ----------------------------
    internal class LaunchPayload
    {
        public string? EmailId { get; set; }
        public DebugMessageModel? DebugMessage { get; set; }
    }

    internal class DebugMessageModel
    {
        public int Id { get; set; }
        public string? Author { get; set; }
        public string? Subject { get; set; }
        public DateTime? Date { get; set; }
    }

    // ----------------------------
    // EXTENSION MODELS
    // ----------------------------
    internal class ExtWindow
    {
        [JsonProperty("windowId")]
        public int WindowId { get; set; }

        [JsonProperty("hasChatGptTab")]
        public bool HasChatGptTab { get; set; }

        [JsonProperty("rect")]
        public ExtRect? Rect { get; set; }

        [JsonProperty("state")]
        public string? State { get; set; }

        [JsonProperty("focused")]
        public bool Focused { get; set; }
    }

    internal class ExtRect
    {
        [JsonProperty("left")]
        public int Left { get; set; }

        [JsonProperty("top")]
        public int Top { get; set; }

        [JsonProperty("width")]
        public int Width { get; set; }

        [JsonProperty("height")]
        public int Height { get; set; }
    }

    internal class CreateWindowResult
    {
        [JsonProperty("ok")]
        public bool Ok { get; set; }

        [JsonProperty("windowId")]
        public int WindowId { get; set; }

        [JsonProperty("rect")]
        public ExtRect? Rect { get; set; }

        [JsonProperty("state")]
        public string? State { get; set; }
    }

    internal class OpenChatTab
    {
        public int TabId { get; set; }
        public int WindowId { get; set; }
        public string? ChatId { get; set; }
        public string? EmailId { get; set; }
    }

    // ----------------------------
    // WS HUB (WebSocket Server)
    // ----------------------------
    internal sealed class WsHub
    {
        private HttpListener? _listener;
        private readonly List<WebSocket> _clients = new();
        private readonly object _lock = new();

        private readonly ConcurrentDictionary<string, TaskCompletionSource<JObject>> _pending = new();

        public event Action<string, string>? OnEmailChatMappingReceived;
        public event Action<string, string?>? OnEmailChatMappingRemoved;

        public void Start(string prefix)
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add(prefix);
            _listener.Start();

            Task.Run(async () =>
            {
                Console.WriteLine("WS Server: Listening on ws://127.0.0.1:9001/ws/");
                while (_listener.IsListening)
                {
                    try
                    {
                        var ctx = await _listener.GetContextAsync();

                        if (!ctx.Request.IsWebSocketRequest)
                        {
                            ctx.Response.StatusCode = 400;
                            ctx.Response.Close();
                            continue;
                        }

                        WebSocketContext? wsCtx = null;
                        try
                        {
                            wsCtx = await ctx.AcceptWebSocketAsync(subProtocol: null);
                        }
                        catch
                        {
                            ctx.Response.StatusCode = 500;
                            ctx.Response.Close();
                            continue;
                        }

                        var ws = wsCtx.WebSocket;
                        lock (_lock) _clients.Add(ws);

                        _ = Task.Run(() => ReceiveLoop(ws));
                    }
                    catch (HttpListenerException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"WS accept error: {ex.Message}");
                    }
                }
            });
        }

        public async Task<JObject?> SendRequestAsync(string cmd, JObject? data, int timeoutMs)
        {
            var ws = GetAnyOpenClient();
            if (ws == null) return null;

            var requestId = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[requestId] = tcs;

            var payload = new JObject
            {
                ["from"] = "useragent",
                ["cmd"] = cmd,
                ["requestId"] = requestId,
                ["data"] = data
            };

            var raw = payload.ToString(Formatting.None);
            Console.WriteLine($"WS SENT: {raw}");

            try
            {
                var bytes = Encoding.UTF8.GetBytes(raw);
                await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch
            {
                _pending.TryRemove(requestId, out _);
                lock (_lock) _clients.Remove(ws);
                return null;
            }

            var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
            _pending.TryRemove(requestId, out _);

            if (completed != tcs.Task) return null;
            return await tcs.Task;
        }

        private WebSocket? GetAnyOpenClient()
        {
            lock (_lock)
            {
                _clients.RemoveAll(c => c.State != WebSocketState.Open);
                return _clients.FirstOrDefault(c => c.State == WebSocketState.Open);
            }
        }

        private async Task ReceiveLoop(WebSocket ws)
        {
            var buffer = new byte[64 * 1024];

            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    var sb = new StringBuilder();
                    WebSocketReceiveResult result;

                    do
                    {
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                        if (result.MessageType == WebSocketMessageType.Close)
                            break;

                        sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    }
                    while (!result.EndOfMessage);

                    if (result.MessageType == WebSocketMessageType.Close)
                        break;

                    var raw = sb.ToString();
                    Console.WriteLine($"WS RECEIVED: {raw}");

                    JObject? msg = null;
                    try { msg = JObject.Parse(raw); } catch { }

                    if (msg == null) continue;

                    var cmd = msg["cmd"]?.Value<string>();
                    var requestId = msg["requestId"]?.Value<string>();

                    // Handle responses to our requests
                    if (!string.IsNullOrWhiteSpace(requestId) && _pending.TryGetValue(requestId, out var tcs))
                    {
                        tcs.TrySetResult(msg);
                    }
                    // Handle hello command
                    else if (cmd == "hello")
                    {
                        Console.WriteLine("WS: Chrome extension connected");
                    }
                    // Handle email-chat mapping from extension
                    else if (cmd == "registerEmailChatMapping")
                    {
                        var msgData = msg["data"];
                        var emailId = msgData?["emailId"]?.Value<string>();
                        var chatId = msgData?["chatId"]?.Value<string>();

                        if (!string.IsNullOrEmpty(emailId) && !string.IsNullOrEmpty(chatId))
                        {
                            Console.WriteLine($"WS CMD: registerEmailChatMapping - {emailId} → {chatId}");
                            OnEmailChatMappingReceived?.Invoke(emailId, chatId);
                        }
                    }
                    // Handle email-chat mapping removal from extension
                    else if (cmd == "removeEmailChatMapping")
                    {
                        var msgData = msg["data"];
                        var emailId = msgData?["emailId"]?.Value<string>();
                        var chatId = msgData?["chatId"]?.Value<string>();

                        if (!string.IsNullOrEmpty(emailId))
                        {
                            Console.WriteLine($"WS CMD: removeEmailChatMapping - {emailId}");
                            OnEmailChatMappingRemoved?.Invoke(emailId, chatId);
                        }
                    }
                }
            }
            catch
            {
                // Connection closed
            }
            finally
            {
                try { ws.Abort(); } catch { }
                lock (_lock) _clients.Remove(ws);
            }
        }
    }

    // ----------------------------
    // HWND ENUMERATION
    // ----------------------------
    internal static class ChromeHwndEnumerator
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT { public int Left, Top, Right, Bottom; }

        internal sealed class HwndInfo
        {
            public int Hwnd;
            public int Left;
            public int Top;
            public int Width;
            public int Height;
        }

        public static List<HwndInfo> GetChromeTopLevelWindows()
        {
            var list = new List<HwndInfo>();

            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd))
                    return true;

                GetWindowThreadProcessId(hWnd, out int pid);
                if (pid <= 0) return true;

                try
                {
                    var p = Process.GetProcessById(pid);
                    if (!p.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { return true; }

                if (!GetWindowRect(hWnd, out var r)) return true;

                int w = Math.Max(0, r.Right - r.Left);
                int h = Math.Max(0, r.Bottom - r.Top);

                if (w < 200 || h < 200) return true;

                list.Add(new HwndInfo
                {
                    Hwnd = hWnd.ToInt32(),
                    Left = r.Left,
                    Top = r.Top,
                    Width = w,
                    Height = h
                });

                return true;
            }, IntPtr.Zero);

            return list;
        }
    }

    // ----------------------------
    // RECT MAPPER
    // ----------------------------
    internal static class ChromeRectMapper
    {
        public static Dictionary<int, int> Assign(List<ExtWindow> extWindows, List<ChromeHwndEnumerator.HwndInfo> hwnds)
        {
            var candidates = new List<(long score, int windowId, int hwnd)>();

            foreach (var w in extWindows)
            {
                var r = w.Rect;
                if (r == null) continue;

                foreach (var h in hwnds)
                {
                    long score =
                        Math.Abs(h.Left - r.Left) +
                        Math.Abs(h.Top - r.Top) +
                        Math.Abs(h.Width - r.Width) +
                        Math.Abs(h.Height - r.Height);

                    candidates.Add((score, w.WindowId, h.Hwnd));
                }
            }

            candidates.Sort((a, b) => a.score.CompareTo(b.score));

            var usedWindowIds = new HashSet<int>();
            var usedHwnds = new HashSet<int>();
            var map = new Dictionary<int, int>();

            foreach (var c in candidates)
            {
                if (usedWindowIds.Contains(c.windowId)) continue;
                if (usedHwnds.Contains(c.hwnd)) continue;

                if (c.score > 3000) continue;

                map[c.windowId] = c.hwnd;
                usedWindowIds.Add(c.windowId);
                usedHwnds.Add(c.hwnd);
            }

            return map;
        }

        public static int BestMatch(ExtWindow ext, List<ChromeHwndEnumerator.HwndInfo> hwnds)
        {
            if (ext?.Rect == null) return -1;
            var r = ext.Rect;

            long bestScore = long.MaxValue;
            int bestHwnd = -1;

            foreach (var h in hwnds)
            {
                long score =
                    Math.Abs(h.Left - r.Left) +
                    Math.Abs(h.Top - r.Top) +
                    Math.Abs(h.Width - r.Width) +
                    Math.Abs(h.Height - r.Height);

                if (score < bestScore)
                {
                    bestScore = score;
                    bestHwnd = h.Hwnd;
                }
            }

            if (bestScore > 3000) return -1;
            return bestHwnd;
        }
    }
}