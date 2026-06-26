//using System.Collections.Concurrent;

//namespace ChatgptUserAgent.WebSocketName
//{
//    public class WebSocketMessageBus
//    {
//        private static readonly Lazy<WebSocketMessageBus> _lazy =
//            new Lazy<WebSocketMessageBus>(() => new WebSocketMessageBus());

//        public static WebSocketMessageBus Instance => _lazy.Value;

//        private readonly ConcurrentQueue<string> _messages = new ConcurrentQueue<string>();

//        private WebSocketMessageBus() { }

//        // Add message from WebSocket → UserAgent
//        public void Add(string message)
//        {
//            _messages.Enqueue(message);
//        }

//        // Try to get message for UserAgent → ChatGPTDesktopMapper
//        public bool TryGet(out string message)
//        {
//            return _messages.TryDequeue(out message);
//        }
//    }
//}
