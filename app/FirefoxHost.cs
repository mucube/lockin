using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace LockIn
{
    // Firefox starts this program and talks to it over standard input and output.
    // It passes the extension's messages on to the service.
    static class FirefoxHost
    {
        public const string Name = "lockin_guard";
        public const string ExtensionId = "lock-in-7f3c9e21@study.local";

        public static void Run()
        {
            var json = new JavaScriptSerializer();
            using (var input = Console.OpenStandardInput())
            using (var output = Console.OpenStandardOutput())
            {
                while (ReadExactly(input, 4) is byte[] header)
                {
                    int length = BitConverter.ToInt32(header, 0);
                    if (length <= 0 || length > 4096 || !(ReadExactly(input, length) is byte[] body)) return;
                    var message = json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body));
                    var answer = Link.Send(new Report
                    {
                        Remaining = Convert.ToInt64(message["remaining"]),
                        Confirmed = Convert.ToBoolean(message["confirmed"]),
                    });
                    var reply = Encoding.UTF8.GetBytes(json.Serialize(new
                    {
                        running = answer.HasValue,
                        remaining = answer?.Remaining ?? 0,
                        confirmed = answer?.Confirmed ?? false,
                    }));
                    output.Write(BitConverter.GetBytes(reply.Length), 0, 4);
                    output.Write(reply, 0, reply.Length);
                    output.Flush();
                }
            }
        }

        static byte[] ReadExactly(Stream stream, int size)
        {
            var bytes = new byte[size];
            for (int count = 0; count < size;)
            {
                int read = stream.Read(bytes, count, size - count);
                if (read == 0) return null; // Firefox closed
                count += read;
            }
            return bytes;
        }
    }
}
