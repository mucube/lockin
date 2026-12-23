using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LockIn
{
    class MainWindow : Form
    {
        static readonly Color Back = Color.FromArgb(0x17, 0x1b, 0x1a), Card = Color.FromArgb(0x20, 0x26, 0x24),
            Line = Color.FromArgb(0x34, 0x40, 0x3c), Ink = Color.FromArgb(0xe8, 0xed, 0xea),
            Muted = Color.FromArgb(0x9a, 0xa7, 0xa2), Accent = Color.FromArgb(0x56, 0xb8, 0x9f);

        readonly Panel setup, timer, locked;
        readonly TextBox hours, minutes;
        readonly Button start;
        readonly Label remaining, message;
        readonly Timer poll = new Timer { Interval = 1000 };
        long left;
        bool confirming, polling;

        public MainWindow()
        {
            Text = "Lock In";
            Font = new Font("Segoe UI", 10f);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(360, 260);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Back;
            ForeColor = Ink;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            setup = Section();
            setup.Controls.Add(Text_("Lock In needs a background service to keep Discord closed. Setting it up takes one administrator prompt.", 20, 24, 320, 80, Ink));
            setup.Controls.Add(Button_("Set up", 20, 120, 320, 44, Install, true));

            timer = Section();
            timer.Controls.Add(hours = Number("1", 72, "Hours"));
            timer.Controls.Add(Text_("h", 142, 38, 24, 24, Muted));
            timer.Controls.Add(minutes = Number("0", 180, "Minutes"));
            timer.Controls.Add(Text_("min", 250, 38, 40, 24, Muted));
            var presets = new[] { (25, "25m"), (50, "50m"), (90, "1h 30m"), (180, "3h") };
            for (int i = 0; i < presets.Length; i++)
            {
                int length = presets[i].Item1;
                timer.Controls.Add(Button_(presets[i].Item2, 20 + i * 82, 92, 74, 34, () =>
                {
                    hours.Text = (length / 60).ToString();
                    minutes.Text = (length % 60).ToString();
                }));
            }
            timer.Controls.Add(start = Button_("Lock in", 20, 142, 320, 44, StartSession, true));

            locked = Section();
            remaining = Text_("", 20, 16, 320, 70, Ink);
            remaining.Font = new Font("Segoe UI Semibold", 38f);
            locked.Controls.Add(remaining);
            locked.Controls.Add(Text_("left. Discord stays closed until then.", 20, 90, 320, 24, Muted));
            var extras = new[] { (15, "+15 min"), (30, "+30 min"), (60, "+1 hour") };
            for (int i = 0; i < extras.Length; i++)
            {
                long extra = extras[i].Item1 * Session.Minute;
                locked.Controls.Add(Button_(extras[i].Item2, 20 + i * 110, 136, 100, 36, () => Extend(extra)));
            }

            Controls.Add(message = Text_("", 20, 200, 320, 48, Muted));
            foreach (Label label in new[] { remaining, message }.Concat(locked.Controls.OfType<Label>())) label.TextAlign = ContentAlignment.TopCenter;

            hours.TextChanged += (s, e) => ResetConfirm();
            minutes.TextChanged += (s, e) => ResetConfirm();
            poll.Tick += (s, e) => Poll();
            Shown += (s, e) => { Poll(); poll.Start(); };
        }

        // ---------- building blocks ----------
        Panel Section()
        {
            var panel = new Panel { Bounds = new Rectangle(0, 0, 360, 196), Visible = false };
            Controls.Add(panel);
            return panel;
        }

        static Label Text_(string text, int x, int y, int width, int height, Color color) =>
            new Label { Text = text, Bounds = new Rectangle(x, y, width, height), ForeColor = color };

        static TextBox Number(string text, int x, string name) => new TextBox
        {
            Text = text, Bounds = new Rectangle(x, 24, 64, 50), MaxLength = 2, TextAlign = HorizontalAlignment.Center,
            Font = new Font("Segoe UI", 24f), BackColor = Card, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle, AccessibleName = name,
        };

        static Button Button_(string text, int x, int y, int width, int height, Action click, bool primary = false)
        {
            var button = new Button
            {
                Text = text, Bounds = new Rectangle(x, y, width, height), FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Card, ForeColor = primary ? Back : Ink,
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Line;
            button.Click += (s, e) => click();
            return button;
        }

        // ---------- behaviour ----------
        async void Poll()
        {
            if (polling) return;
            polling = true;
            try { Render(await Task.Run(() => Link.Status()), await Task.Run(() => Installer.IsInstalled)); }
            finally { polling = false; }
        }

        internal void Render(Report? status, bool installed)
        {
            bool wasLocked = locked.Visible;
            left = status?.Remaining ?? 0;
            setup.Visible = status == null && !installed;
            locked.Visible = left > 0;
            timer.Visible = status != null && left == 0;
            var time = TimeSpan.FromSeconds(Math.Ceiling(left / 1000.0));
            remaining.Text = time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : $"{(int)time.TotalMinutes}:{time:ss}";
            if (status == null && installed) message.Text = "The Lock In service isn't answering. Restarting Windows should fix it.";
            else if (wasLocked && !locked.Visible) message.Text = "Session complete. Discord is unblocked.";
            else if (locked.Visible && !wasLocked) message.Text = "";
        }

        async void Send(long duration)
        {
            var answer = await Task.Run(() => Link.Send(new Report { Remaining = duration, Confirmed = true }));
            Render(answer, true);
        }

        void StartSession()
        {
            int.TryParse(hours.Text, out int h);
            int.TryParse(minutes.Text, out int m);
            long duration = (h * 60 + m) * Session.Minute;
            if (h < 0 || m < 0 || duration < Session.Minute || duration > Session.Max)
            {
                message.Text = "Pick between 1 minute and 12 hours.";
                return;
            }
            if (!confirming)
            {
                confirming = true;
                start.Text = "No undo. Click to confirm";
                message.Text = "Discord will close right away, even during a call.";
                return;
            }
            ResetConfirm();
            Send(duration);
        }

        void Extend(long extra)
        {
            if (left + extra > Session.Max) message.Text = "Sessions can't be longer than 12 hours.";
            else Send(left + extra);
        }

        void ResetConfirm()
        {
            confirming = false;
            start.Text = "Lock in";
            message.Text = "";
        }

        async void Install()
        {
            setup.Enabled = false;
            try { message.Text = await Task.Run(() => Installer.RunElevated("--install")) ? "" : "Setup didn't finish."; }
            catch (Win32Exception) { message.Text = "Setup was cancelled."; }
            setup.Enabled = true;
            Poll();
        }
    }
}
