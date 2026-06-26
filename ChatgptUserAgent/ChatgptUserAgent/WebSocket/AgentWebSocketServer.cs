//using System;
//using System.Net;
//using System.Net.WebSockets;
//using System.Text;
//using System.Text.Json;
//using System.Threading;
//using System.Threading.Tasks;
//using System.Collections.Generic;
//using System.Collections.Concurrent;
//using ChatgptUserAgent.Pipes;

//namespace ChatgptUserAgent.WebSocketName
//{
//    public static class AgentWebSocketServer
//    {
//        private static HttpListener _listener;

//        private class ClientState
//        {
//            public WebSocket Socket { get; init; }
//            public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
//        }

//        private static readonly ConcurrentDictionary<WebSocket, ClientState> _clients = new();
//        private static readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pending =
//            new ConcurrentDictionary<string, TaskCompletionSource<string>>();

//        private static int _started = 0;

//        public static void Start()
//        {
//            if (Interlocked.Exchange(ref _started, 1) == 1)
//                return;

//            Task.Run(AcceptLoop);
//            Task.Run(KeepAliveLoop);
//        }

//        private static async Task AcceptLoop()
//        {
//            while (true)
//            {
//                try
//                {
//                    _listener = new HttpListener();
//                    _listener.Prefixes.Add("http://127.0.0.1:9001/ws/");
//                    _listener.Start();

//                    Console.WriteLine("WS Server: Listening on ws://127.0.0.1:9001/ws/");

//                    while (true)
//                    {
//                        var ctx = await _listener.GetContextAsync();

//                        if (!ctx.Request.IsWebSocketRequest)
//                        {
//                            ctx.Response.StatusCode = 400;
//                            ctx.Response.Close();
//                            continue;
//                        }

//                        var wsCtx = await ctx.AcceptWebSocketAsync(null);
//                        var socket = wsCtx.WebSocket;

//                        var state = new ClientState { Socket = socket };
//                        _clients[socket] = state;

//                        Console.WriteLine("WS connected.");
//                        _ = HandleClient(state);
//                    }
//                }
//                catch (Exception ex)
//                {
//                    Console.WriteLine("WS AcceptLoop crashed: " + ex.Message);
//                    try { _listener?.Stop(); } catch { }
//                    try { _listener?.Close(); } catch { }
//                    await Task.Delay(1000);
//                }
//            }
//        }

//        private static async Task KeepAliveLoop()
//        {
//            while (true)
//            {
//                await Task.Delay(5000);

//                var now = DateTime.UtcNow;
//                foreach (var kv in _clients)
//                {
//                    var socket = kv.Key;
//                    var state = kv.Value;

//                    // If no messages for 20s, ping
//                    if ((now - state.LastSeenUtc).TotalSeconds > 20)
//                    {
//                        try
//                        {
//                            if (socket.State == WebSocketState.Open)
//                            {
//                                var ping = JsonSerializer.Serialize(new { from = "useragent", cmd = "ua-ping", ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
//                                await SendRawAsync(socket, ping);
//                            }
//                        }
//                        catch
//                        {
//                            RemoveClient(socket);
//                        }
//                    }

//                    // If no messages for 45s, assume dead
//                    if ((now - state.LastSeenUtc).TotalSeconds > 45)
//                    {
//                        RemoveClient(socket);
//                    }
//                }
//            }
//        }

//        private static void RemoveClient(WebSocket socket)
//        {
//            if (_clients.TryRemove(socket, out _))
//            {
//                try { socket.Abort(); } catch { }
//                try { socket.Dispose(); } catch { }
//                Console.WriteLine("WS client removed (stale/dead).");
//            }
//        }

//        // -------------------------
//        // UserAgent -> Extension request (Option A)
//        // -------------------------
//        public static async Task<string?> RequestAsync(string cmd, object? data = null, int timeoutMs = 4000)
//        {
//            // If no clients, fail fast
//            if (_clients.IsEmpty)
//                return null;

//            var requestId = Guid.NewGuid().ToString("N");
//            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
//            _pending[requestId] = tcs;

//            var payload = JsonSerializer.Serialize(new
//            {
//                from = "useragent",
//                cmd,
//                requestId,
//                data
//            });

//            // broadcast
//            await BroadcastRawAsync(payload);

//            using var cts = new CancellationTokenSource(timeoutMs);
//            using (cts.Token.Register(() => tcs.TrySetCanceled()))
//            {
//                try
//                {
//                    var result = await tcs.Task;
//                    return result;
//                }
//                catch
//                {
//                    _pending.TryRemove(requestId, out _);
//                    return null;
//                }
//            }
//        }

//        private static async Task HandleClient(ClientState client)
//        {
//            var socket = client.Socket;

//            try
//            {
//                while (socket.State == WebSocketState.Open)
//                {
//                    // Read full message (handles fragmentation)
//                    var raw = await ReceiveFullMessageAsync(socket);
//                    if (raw == null) break;

//                    client.LastSeenUtc = DateTime.UtcNow;

//                    Console.WriteLine("WS RECEIVED RAW: " + raw);

//                    if (!TryParse(raw, out var doc))
//                        continue;

//                    var root = doc.RootElement;
//                    string? cmd = root.TryGetProperty("cmd", out var c) ? c.GetString() : null;
//                    string? requestId = root.TryGetProperty("requestId", out var rid) ? rid.GetString() : null;

//                    // pong updates lastSeen; ignore
//                    if (cmd == "ua-pong")
//                        continue;

//                    // 1) Response to pending request
//                    if (!string.IsNullOrWhiteSpace(requestId) && _pending.TryRemove(requestId, out var waiter))
//                    {
//                        waiter.TrySetResult(raw);
//                        continue;
//                    }

//                    // 2) Legacy pipe support (TM / other)
//                    if (string.IsNullOrWhiteSpace(cmd))
//                        continue;

//                    Console.WriteLine("WS CMD detected: " + cmd);

//                    string pipeResult = UserAgentPipeServer.Instance.Send(cmd);

//                    string jsonReply = JsonSerializer.Serialize(new
//                    {
//                        from = "useragent",
//                        cmd = cmd,
//                        result = pipeResult
//                    });

//                    Console.WriteLine("WS CMD RESULT: " + jsonReply);
//                    await BroadcastRawAsync(jsonReply);
//                }
//            }
//            catch (Exception ex)
//            {
//                Console.WriteLine("WS client loop error: " + ex.Message);
//            }
//            finally
//            {
//                RemoveClient(socket);
//            }
//        }

//        private static async Task<string?> ReceiveFullMessageAsync(WebSocket socket)
//        {
//            var buffer = new byte[16 * 1024];
//            using var ms = new System.IO.MemoryStream();

//            while (true)
//            {
//                WebSocketReceiveResult result;
//                try
//                {
//                    result = await socket.ReceiveAsync(buffer, CancellationToken.None);
//                }
//                catch
//                {
//                    return null;
//                }

//                if (result.MessageType == WebSocketMessageType.Close)
//                    return null;

//                ms.Write(buffer, 0, result.Count);

//                if (result.EndOfMessage)
//                    break;
//            }

//            return Encoding.UTF8.GetString(ms.ToArray());
//        }

//        private static bool TryParse(string json, out JsonDocument doc)
//        {
//            try
//            {
//                doc = JsonDocument.Parse(json);
//                return true;
//            }
//            catch
//            {
//                doc = null!;
//                return false;
//            }
//        }

//        private static async Task SendRawAsync(WebSocket ws, string text)
//        {
//            var bytes = Encoding.UTF8.GetBytes(text);
//            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
//        }

//        public static async Task BroadcastRawAsync(string text)
//        {
//            var bytes = Encoding.UTF8.GetBytes(text);

//            foreach (var kv in _clients)
//            {
//                var ws = kv.Key;
//                if (ws.State != WebSocketState.Open)
//                {
//                    RemoveClient(ws);
//                    continue;
//                }

//                try
//                {
//                    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
//                    Console.WriteLine("WS SENT RAW: " + text);
//                }
//                catch
//                {
//                    RemoveClient(ws);
//                }
//            }
//        }
//    }
//}
