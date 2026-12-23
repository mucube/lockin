using System;
using System.Globalization;
using System.IO;

namespace LockIn
{
    // What the app, the service and the Firefox extension tell each other.
    // Confirmed is false when the sender has restarted and hasn't checked the real
    // time yet, so its remaining time may be too long.
    struct Report
    {
        public long Remaining;
        public bool Confirmed;
    }

    // The countdown. It can be made longer but never shorter.
    // It runs on a tick counter that ignores changes to the Windows clock. After a
    // restart it resumes from the last saved moment until the real time is known.
    class Session
    {
        public const long Minute = 60_000;
        public const long Max = 12 * 60 * Minute;
        const long Slack = 5_000; // ignore small differences between the two timers
        const long SaveEvery = 15_000;

        readonly object gate = new object();
        readonly string path;
        readonly Func<long> ticks;
        long anchorTime, anchorTick, endsAt, savedAt;
        bool active, verified, confirmed = true;

        public Session(string path, Func<long> ticks, long wallClock)
        {
            this.path = path;
            this.ticks = ticks;
            SetClock(wallClock);
            Load();
        }

        long Now => anchorTime + (ticks() - anchorTick);
        long Remaining => active ? Math.Max(0, endsAt - Now) : 0;

        void SetClock(long time)
        {
            anchorTime = time;
            anchorTick = ticks();
        }

        public Report Status()
        {
            lock (gate) return new Report { Remaining = Remaining, Confirmed = confirmed };
        }

        // Takes on a longer session from someone else, then answers with the result.
        public Report Exchange(Report other)
        {
            lock (gate)
            {
                if (other.Confirmed && other.Remaining > Remaining + Slack && other.Remaining <= Max + Slack)
                {
                    endsAt = Now + Math.Min(other.Remaining, Max);
                    active = true;
                    confirmed = true;
                    verified = false;
                    Save();
                }
                return Status();
            }
        }

        public bool NeedsRealTime
        {
            get { lock (gate) return active && !(verified && confirmed); }
        }

        public void SetRealTime(long time)
        {
            lock (gate)
            {
                if (!active) return;
                if (!verified) endsAt += time - Now; // keep the time remaining
                SetClock(time);
                verified = confirmed = true;
                Save();
            }
        }

        // Returns whether a session is running.
        public bool Tick()
        {
            lock (gate)
            {
                if (!active) return false;
                if (Remaining == 0)
                {
                    active = false;
                    confirmed = true;
                    Save();
                }
                else if (ticks() - savedAt >= SaveEvery) Save();
                return active;
            }
        }

        void Save()
        {
            savedAt = ticks();
            try
            {
                if (!active) { File.Delete(path); return; }
                var text = string.Format(CultureInfo.InvariantCulture, "{0} {1} {2}", endsAt, Now, verified ? 1 : 0);
                var temp = path + ".tmp";
                File.WriteAllText(temp, text);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (IOException) { }               // try again at the next save
            catch (UnauthorizedAccessException) { }
        }

        void Load()
        {
            try
            {
                if (!File.Exists(path)) return;
                var parts = File.ReadAllText(path).Split(' ');
                long end = long.Parse(parts[0], CultureInfo.InvariantCulture);
                long lastSeen = long.Parse(parts[1], CultureInfo.InvariantCulture);
                if (end <= lastSeen || end - lastSeen > Max + Slack) return;
                SetClock(lastSeen);
                endsAt = end;
                verified = parts[2] == "1";
                active = true;
                confirmed = false;
            }
            catch (Exception e) when (e is IOException || e is FormatException || e is IndexOutOfRangeException || e is OverflowException) { }
        }
    }
}
