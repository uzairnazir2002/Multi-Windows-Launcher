using ChatgptUserAgent.Mapping;
using ChatgptUserAgent.VirtualDesktops;
using System;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace ChatgptUserAgent.Pipes
{
    public class UserAgentPipeServer
    {
        private const string PipeName = "ChatGptPipe";

        public static readonly UserAgentPipeServer Instance = new();

        public void Start()
        {
            Console.WriteLine("Named Pipe Server Started.");

            // one-pipe-at-a-time blocking loop
            System.Threading.Tasks.Task.Run(async () =>
            {
                while (true)
                {
                    using var pipe = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    Console.WriteLine("UserAgent: Waiting for pipe connection...");
                    await pipe.WaitForConnectionAsync();
                    Console.WriteLine("UserAgent: Client connected.");

                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    using var writer = new StreamWriter(pipe, Encoding.UTF8) { AutoFlush = true };

                    string? cmd = await reader.ReadLineAsync();
                    if (cmd == null) continue;

                    string result = HandleCommand(cmd);
                    await writer.WriteLineAsync(result);
                }
            });
        }

        public string Send(string message)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
                pipe.Connect(2000);

                using var writer = new StreamWriter(pipe, Encoding.UTF8) { AutoFlush = true };
                using var reader = new StreamReader(pipe, Encoding.UTF8);

                writer.WriteLine(message);
                return reader.ReadLine() ?? "";
            }
            catch (Exception ex)
            {
                return "pipe-error:" + ex.Message;
            }
        }

        private string HandleCommand(string cmd)
        {
            return cmd switch
            {
                "ping" => "pong",
                "get-desktop-count" => VirtualDesktopHelper.GetDesktopCountSafe().ToString(),
                "get-current-desktop-index" => VirtualDesktopHelper.GetCurrentDesktopIndexSafe().ToString(),
                "chatgpt-count-by-desktop" => ChatGPTDesktopMapper.GetChatGPTWindowsPerDesktopJson(),
                "get-next-free-desktop" => ChatGPTDesktopMapper.GetNextFreeDesktop().ToString(),
                _ => "unknown-command"
            };
        }
    }
}
