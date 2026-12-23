#if GUARDTEST
using System;
using System.Drawing;
using System.IO;
using System.Threading;

namespace LockIn
{
    // Only in the test build (dotnet build -p:GuardTest=true).
    static class SelfTest
    {
        static int failures;

        static void Check(string name, bool ok)
        {
            if (!ok) failures++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
        }

        public static int Run(string[] args)
        {
            switch (args[0])
            {
                case "--test-session": Sessions(); return failures;
                case "--test-match": // which files would count as the real Discord? Closes nothing.
                    for (int i = 1; i < args.Length; i++)
                        Console.WriteLine($"name={Target.Discord.MatchesName(Path.GetFileNameWithoutExtension(args[i]))} file={Target.Discord.MatchesFile(args[i])} {args[i]}");
                    return 0;
                case "--test-guard": // the service's work, aimed at the fake Discord only
                    new Guard(args[1], new Target(new[] { "FakeDiscord" }, "FakeDiscord", "Fake Discord Inc.")).Start();
                    Thread.Sleep(int.Parse(args[2]) * 1000);
                    return 0;
                case "--test-window":
                    Picture(args[1] + "-setup.png", null, false);
                    Picture(args[1] + "-idle.png", new Report(), true);
                    Picture(args[1] + "-locked.png", new Report { Remaining = 5_025_000 }, true);
                    return 0;
            }
            return 1;
        }

        static void Picture(string file, Report? status, bool installed)
        {
            using (var window = new MainWindow { ShowInTaskbar = false, Opacity = 0 })
            {
                window.CreateControl();
                window.Show();
                window.Render(status, installed);
                using (var image = new Bitmap(window.Width, window.Height))
                {
                    window.DrawToBitmap(image, new Rectangle(Point.Empty, window.Size));
                    image.Save(file);
                }
            }
        }

        static void Sessions()
        {
            const long min = Session.Minute, t0 = 1_800_000_000_000;
            var file = Path.GetTempFileName();
            File.Delete(file);
            long tick = 1000;
            Session New(long wall = t0) => new Session(file, () => tick, wall);
            Report Ask(long minutes, bool confirmed = true) => new Report { Remaining = minutes * min, Confirmed = confirmed };

            var s = New();
            Check("idle at first", !s.Tick() && s.Status().Remaining == 0);
            Check("ignores unconfirmed reports", s.Exchange(Ask(30, false)).Remaining == 0);
            Check("ignores more than 12 hours", s.Exchange(Ask(800)).Remaining == 0);
            Check("starts", s.Exchange(Ask(30)).Remaining == 30 * min && s.Tick());
            Check("can't be shortened", s.Exchange(Ask(1)).Remaining == 30 * min);
            Check("can't be cancelled with odd values", s.Exchange(new Report { Remaining = long.MinValue, Confirmed = true }).Remaining == 30 * min
                && s.Exchange(new Report { Remaining = long.MaxValue, Confirmed = true }).Remaining == 30 * min);
            Check("can be extended", s.Exchange(Ask(45)).Remaining == 45 * min);
            s.SetRealTime(t0 + 99 * min);
            Check("first time check keeps the length", s.Status().Remaining == 45 * min && !s.NeedsRealTime);
            tick += 5 * min;
            s.Tick();
            tick = 50; // restart: the counter starts over and the Windows clock is wrong
            s = New(t0 + 5000 * min);
            Check("survives a restart with a changed clock", s.Tick() && s.Status().Remaining == 40 * min && !s.Status().Confirmed);
            s.SetRealTime(t0 + (99 + 5 + 10) * min); // off for 10 minutes
            Check("time while off counts once checked", s.Status().Remaining == 30 * min && s.Status().Confirmed);
            tick += 30 * min;
            Check("ends", !s.Tick() && s.Status().Remaining == 0 && !File.Exists(file));
            File.WriteAllText(file, "garbage");
            Check("copes with a damaged file", !New().Tick());
            File.Delete(file);
        }
    }
}
#endif
