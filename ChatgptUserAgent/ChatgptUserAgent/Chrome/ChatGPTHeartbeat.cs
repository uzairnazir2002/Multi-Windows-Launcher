//using System;

//namespace ChatgptUserAgent.Heartbeat
//{
//    public static class ChatGPTHeartbeat
//    {
//        private static long lastSeen = 0;

//        public static void Update()
//        {
//            lastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
//        }

//        public static bool RecentlyAlive()
//        {
//            return (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - lastSeen) < 10000;
//        }
//    }
//}
