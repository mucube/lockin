using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;

namespace LockIn
{
    // Decides which programs count as Discord.
    class Target
    {
        public static readonly Target Discord = new Target(
            // The last few are unofficial Discord clients.
            new[] { "Discord", "DiscordPTB", "DiscordCanary", "DiscordDevelopment", "Vesktop", "Equibop", "Legcord", "ArmCord", "WebCord" },
            "Discord", "Discord Inc.");

        readonly HashSet<string> names;
        readonly string originalName, company;

        public Target(string[] names, string originalName, string company)
        {
            this.names = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            this.originalName = originalName;
            this.company = company;
        }

        public bool MatchesName(string processName) => names.Contains(processName);

        // Catches a renamed copy. Discord's Update.exe doesn't match, so an update
        // is never cut off halfway.
        public bool MatchesFile(string file)
        {
            var info = FileVersionInfo.GetVersionInfo(file);
            return info.CompanyName == company
                && (info.OriginalFilename ?? "").StartsWith(originalName, StringComparison.OrdinalIgnoreCase);
        }
    }

    // The background service: owns the session and closes Discord while it runs.
    class Guard
    {
        readonly Session session;
        readonly Target target;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        HashSet<int> cleared = new HashSet<int>(); // process ids already checked and allowed

        public Guard(string stateFile, Target target)
        {
            this.target = target;
            session = new Session(stateFile, () => (long)GetTickCount64(),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        public void Start()
        {
            for (int i = 0; i < 4; i++) Run(ServePipe);
            Run(Watch);
            Run(CheckTime);
        }

        public void Stop() => stop.Set();

        static void Run(ThreadStart work) => new Thread(work) { IsBackground = true }.Start();

        void Watch()
        {
            while (!stop.WaitOne(1000))
            {
                if (session.Tick()) CloseTargets();
            }
        }

        void CloseTargets()
        {
            var stillCleared = new HashSet<int>();
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        bool match = target.MatchesName(process.ProcessName);
                        if (!match && !cleared.Contains(process.Id))
                        {
                            match = process.Id > 4 && process.SessionId != 0 && target.MatchesFile(process.MainModule.FileName);
                        }
                        if (match) process.Kill();
                        else stillCleared.Add(process.Id);
                    }
                    catch (Win32Exception) { stillCleared.Add(process.Id); } // protected process
                    catch (InvalidOperationException) { }                    // already closed
                    catch (FileNotFoundException) { }
                }
            }
            cleared = stillCleared;
        }

        void CheckTime()
        {
            while (!stop.WaitOne(2000))
            {
                if (!session.NeedsRealTime) continue;
                long? time = RealTime.Fetch();
                if (time.HasValue) session.SetRealTime(time.Value);
                else if (stop.WaitOne(15_000)) return;
            }
        }

        void ServePipe()
        {
            while (!stop.WaitOne(0))
            {
                try
                {
                    using (var pipe = Link.CreateServer())
                    {
                        pipe.WaitForConnection();
                        if (Link.TryRead(pipe, out var report)) Link.Write(pipe, session.Exchange(report));
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is AggregateException)
                {
                    stop.WaitOne(200);
                }
            }
        }

        // Milliseconds since Windows started, including sleep.
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
    }

    static class RealTime
    {
        public static long? Fetch()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            return Try("https://www.cloudflare.com/cdn-cgi/trace", response =>
            {
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    var match = Regex.Match(reader.ReadToEnd(), @"^ts=(\d+)", RegexOptions.Multiline);
                    return match.Success ? long.Parse(match.Groups[1].Value) * 1000 : (long?)null;
                }
            }) ?? Try("https://www.google.com/generate_204", response =>
                DateTimeOffset.TryParse(response.Headers["Date"], out var date) ? date.ToUnixTimeMilliseconds() : (long?)null);
        }

        static long? Try(string url, Func<WebResponse, long?> read)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Timeout = request.ReadWriteTimeout = 5000;
                using (var response = request.GetResponse()) return read(response);
            }
            catch (Exception e) when (e is WebException || e is IOException) { return null; }
        }
    }

    // A local named pipe between the service and everything else. Each message is
    // 9 bytes: the remaining milliseconds, then whether that number is confirmed.
    static class Link
    {
#if GUARDTEST
        const string Name = "LockInGuardTest";
#else
        const string Name = "LockInGuard";
#endif
        const int Size = 9;

        public static NamedPipeServerStream CreateServer()
        {
            var security = new PipeSecurity();
            void Rule(IdentityReference who, PipeAccessRights rights, AccessControlType type) =>
                security.AddAccessRule(new PipeAccessRule(who, rights, type));
            Rule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny);
            Rule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow);
            Rule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow);
            return new NamedPipeServerStream(Name, PipeDirection.InOut, 8, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 64, 64, security);
        }

        // Sends a report to the service and returns its answer, or null if it isn't running.
        public static Report? Send(Report report)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    pipe.Connect(1000);
                    Write(pipe, report);
                    return TryRead(pipe, out var answer) ? answer : (Report?)null;
                }
            }
            catch (Exception e) when (e is IOException || e is System.TimeoutException || e is UnauthorizedAccessException || e is AggregateException)
            {
                return null;
            }
        }

        public static Report? Status() => Send(new Report { Remaining = 0, Confirmed = false });

        public static void Write(Stream stream, Report report)
        {
            var bytes = BitConverter.GetBytes(report.Remaining).Concat(new[] { (byte)(report.Confirmed ? 1 : 0) }).ToArray();
            stream.Write(bytes, 0, Size);
            stream.Flush();
        }

        public static bool TryRead(Stream stream, out Report report)
        {
            report = default;
            var bytes = new byte[Size];
            for (int count = 0; count < Size;)
            {
                var read = stream.ReadAsync(bytes, count, Size - count);
                if (!read.Wait(2000) || read.Result == 0) return false;
                count += read.Result;
            }
            report = new Report { Remaining = BitConverter.ToInt64(bytes, 0), Confirmed = bytes[8] == 1 };
            return true;
        }
    }

    class GuardService : ServiceBase
    {
        Guard guard;

        public GuardService() { ServiceName = Installer.ServiceName; }

        protected override void OnStart(string[] args)
        {
            guard = new Guard(Path.Combine(Installer.Folder, "session.txt"), Target.Discord);
            guard.Start();
        }

        protected override void OnStop() => guard?.Stop();
    }
}
