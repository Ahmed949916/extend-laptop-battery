using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;

namespace PowerDial
{
    /// <summary>
    /// The recent stretches on battery, one row each, grouped by day.
    ///
    /// Each row's centrepiece is the pack itself: a 0-100% track with the part this session
    /// used drawn in amber, from where it started to where it ended. Every row shares that
    /// one scale, so reading down the card shows at a glance which sessions ran the battery
    /// low, which took a big bite, and where in the pack they sat - which a line of
    /// "69% to 55%" text left the reader to picture for themselves, six times over.
    ///
    /// The average draw is the figure people compare, so it has its own right-hand column
    /// in amber; everything else about the session is one quiet line under the track.
    /// One pass, <see cref="Render"/>, both measures and draws, so the height Fit gives
    /// the card can never disagree with what OnPaint puts in it.
    /// </summary>
    internal sealed class SessionSummaryCard : Card
    {
        internal List<SessionSummary> Sessions = new List<SessionSummary>();

        const string Intro = "Each stretch on battery that PowerDial recorded. Sleep and restarts split a " +
            "session, and time it was not running is left out. The busiest app is by processor time, not energy.";

        const int Pad = 20;
        const int TimeW = 150;     // the clock column
        const int NumW = 112;      // the watts column
        const int Gap = 24;
        const int WideFrom = 620;  // below this the row stacks

        internal void Fit()
        {
            using (Bitmap bitmap = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                Theme.Quality(g);
                Height = (int)Math.Ceiling(Render(g, false));
            }
            AccessibleName = Describe();
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Sessions != null) Fit();
        }

        protected override void OnPaint(System.Windows.Forms.PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Theme.Quality(g);
            Render(g, true);
        }

        /// <summary>Lay the card out, drawing it when asked to; returns its height.</summary>
        float Render(Graphics g, bool draw)
        {
            int width = Math.Max(160, Width - 2 * Pad);
            bool wide = Width >= WideFrom;
            int spanX = wide ? Pad + TimeW + Gap : Pad;
            int spanW = wide ? Width - Pad - NumW - Gap - spanX : width;

            if (draw) Theme.Str(g, "Recent battery sessions", Theme.Head, Theme.Text, Pad, 18);
            float y = 52;
            if (draw) Theme.Wrap(g, Intro, Theme.Small, Theme.Dim, Pad, y, width);
            y += Theme.WrapHeight(g, Intro, Theme.Small, width) + 18;

            if (Sessions == null || Sessions.Count == 0)
            {
                const string empty = "Nothing recorded yet. Unplug the charger with PowerDial running, " +
                    "and each stretch on battery appears here.";
                if (draw) Theme.Wrap(g, empty, Theme.Body, Theme.Dim, Pad, y, width);
                return y + Theme.WrapHeight(g, empty, Theme.Body, width) + Pad + 4;
            }

            // The scale every track is drawn against, said once above the first of them.
            if (wide)
            {
                if (draw)
                {
                    Theme.Str(g, "0%", Theme.Small, Theme.Mute, spanX, y);
                    Theme.StrRight(g, "100%", Theme.Small, Theme.Mute, spanX + spanW, y);
                    Theme.StrRight(g, "Average draw", Theme.Small, Theme.Mute, Width - Pad, y);
                }
                y += 22;
            }

            DateTime today = DateTime.Now.Date;
            DateTime? day = null;
            for (int i = 0; i < Sessions.Count; i++)
            {
                SessionSummary s = Sessions[i];
                DateTime start = DateTimeOffset.FromUnixTimeSeconds(s.Start).LocalDateTime;
                DateTime end = DateTimeOffset.FromUnixTimeSeconds(s.End).LocalDateTime;

                if (day != start.Date)
                {
                    day = start.Date;
                    y += i == 0 ? 2 : 12;
                    if (draw)
                    {
                        string label = DayLabel(start.Date, today);
                        Theme.Str(g, label, Theme.Section, Theme.Dim, Pad, y);
                        float lx = Pad + Theme.TextW(g, label, Theme.Section) + 10;
                        using (Pen rule = new Pen(Theme.Edge, 1))
                            g.DrawLine(rule, lx, (int)(y + 11), Width - Pad, (int)(y + 11));
                    }
                    y += 32;
                }
                else if (draw)
                {
                    // a hairline between sessions of the same day
                    using (Pen rule = new Pen(Theme.Edge, 1))
                        g.DrawLine(rule, spanX, (int)(y - 9), Width - Pad, (int)(y - 9));
                }

                string clock = start.ToString("HH:mm", CultureInfo.CurrentCulture) + " – " +
                               end.ToString("HH:mm", CultureInfo.CurrentCulture);
                string watts = s.AverageWatts.HasValue ? s.AverageWatts.Value.ToString("0.0", CultureInfo.CurrentCulture) + " W" : "—";
                Color wattsColor = s.AverageWatts.HasValue ? Theme.Spend : Theme.Mute;
                string energy = s.EnergyWh.HasValue ? s.EnergyWh.Value.ToString("0.0", CultureInfo.CurrentCulture) + " Wh used" : "energy not measured";
                string meta = Meta(s);

                if (wide)
                {
                    if (draw)
                    {
                        Theme.Str(g, clock, Theme.Body, Theme.Text, Pad, y);
                        Theme.Str(g, Duration(s), Theme.Small, Theme.Mute, Pad, y + 24);
                        Track(g, s, spanX, y + 6, spanW);
                        Theme.StrRight(g, watts, Theme.Value, wattsColor, Width - Pad, y - 2);
                        Theme.StrRight(g, energy, Theme.Small, Theme.Mute, Width - Pad, y + 24);
                        Theme.Wrap(g, meta, Theme.Small, Theme.Dim, spanX, y + 44, spanW);
                    }
                    y += Math.Max(44 + Theme.WrapHeight(g, meta, Theme.Small, spanW), 44) + 22;
                }
                else
                {
                    if (draw)
                    {
                        Theme.Str(g, clock, Theme.Body, Theme.Text, Pad, y);
                        Theme.StrRight(g, watts, Theme.Value, wattsColor, Width - Pad, y - 2);
                        Track(g, s, Pad, y + 30, width);
                        Theme.Str(g, Duration(s) + "  ·  " + energy, Theme.Small, Theme.Mute, Pad, y + 66);
                        Theme.Wrap(g, meta, Theme.Small, Theme.Dim, Pad, y + 86, width);
                    }
                    y += 86 + Theme.WrapHeight(g, meta, Theme.Small, width) + 22;
                }
            }
            return y + 4;
        }

        /// <summary>
        /// The pack as a 0-100% track, with this session's share of it in amber - energy
        /// leaving, the one thing amber means in this app. The start and end percentages
        /// sit under the ends of the segment they describe; when the segment is too short
        /// for two labels they merge into one.
        /// </summary>
        static void Track(Graphics g, SessionSummary s, int x, float y, int w)
        {
            const int H = 8;
            int hi = Math.Max(s.StartPercent, s.EndPercent), lo = Math.Min(s.StartPercent, s.EndPercent);
            int At(int pct) { return x + (int)Math.Round(w * Math.Max(0, Math.Min(100, pct)) / 100.0); }

            Theme.FillRound(g, new Rectangle(x, (int)y, w, H), H / 2, Theme.Edge);
            int a = At(lo), b = Math.Max(At(hi), At(lo) + H);
            Theme.FillRound(g, new Rectangle(a, (int)y, b - a, H), H / 2, Theme.Spend);

            float ly = y + H + 4;
            string from = s.StartPercent + "%", to = s.EndPercent + "%";
            float fw = Theme.TextW(g, from, Theme.Small), tw = Theme.TextW(g, to, Theme.Small);
            if (b - a >= fw + tw + 10)
            {
                // ends at the low side, started at the high side
                Theme.Str(g, to, Theme.Small, Theme.Dim, a, ly);
                Theme.StrRight(g, from, Theme.Small, Theme.Dim, b, ly);
            }
            else
            {
                string both = s.StartPercent + " → " + s.EndPercent + "%";
                float bw = Theme.TextW(g, both, Theme.Small);
                float cx = Math.Max(x, Math.Min(x + w - bw, (a + b) / 2f - bw / 2f));
                Theme.Str(g, both, Theme.Small, Theme.Dim, cx, ly);
            }
        }

        static string DayLabel(DateTime day, DateTime today)
        {
            if (day == today) return "Today";
            if (day == today.AddDays(-1)) return "Yesterday";
            return day.ToString(day.Year == today.Year ? "ddd d MMM" : "ddd d MMM yyyy", CultureInfo.CurrentCulture);
        }

        static string Duration(SessionSummary s)
        {
            int minutes = (int)Math.Round((s.End - s.Start) / 60.0);
            if (minutes < 60) return minutes + " min";
            return (minutes / 60) + " h " + (minutes % 60).ToString("00", CultureInfo.InvariantCulture) + " min";
        }

        /// <summary>How the session ended, in words a person would use.</summary>
        static string Ending(string status)
        {
            switch (status)
            {
                case "Plugged in":            return "ended on the charger";
                case "In progress":           return "still running";
                case "Recording interrupted": return "recording stopped (sleep or restart)";
                case "Recording ended":       return "recording ended";
                default:                      return string.IsNullOrEmpty(status) ? "" : status.ToLowerInvariant();
            }
        }

        static string Meta(SessionSummary s)
        {
            StringBuilder b = new StringBuilder();
            b.Append(string.IsNullOrEmpty(s.Modes) ? "Mode not recorded" : s.Modes);
            b.Append("  ·  busiest app: ").Append(s.Busiest ?? "not recorded");
            string ending = Ending(s.Status);
            if (ending.Length > 0) b.Append("  ·  ").Append(ending);
            return b.ToString();
        }

        string Describe()
        {
            StringBuilder b = new StringBuilder("Recent battery sessions. ");
            b.Append(Intro);
            if (Sessions == null || Sessions.Count == 0) return b.Append(" None recorded yet.").ToString();
            foreach (SessionSummary s in Sessions)
            {
                DateTime start = DateTimeOffset.FromUnixTimeSeconds(s.Start).LocalDateTime;
                DateTime end = DateTimeOffset.FromUnixTimeSeconds(s.End).LocalDateTime;
                b.Append(' ').Append(start.ToString("d MMM HH:mm", CultureInfo.CurrentCulture))
                 .Append(" to ").Append(end.ToString("HH:mm", CultureInfo.CurrentCulture))
                 .Append(", ").Append(Duration(s))
                 .Append(", ").Append(s.StartPercent).Append("% to ").Append(s.EndPercent).Append('%');
                if (s.AverageWatts.HasValue)
                    b.Append(", ").Append(s.AverageWatts.Value.ToString("0.0", CultureInfo.CurrentCulture)).Append(" watts average");
                if (s.EnergyWh.HasValue)
                    b.Append(", ").Append(s.EnergyWh.Value.ToString("0.0", CultureInfo.CurrentCulture)).Append(" watt-hours used");
                b.Append(". ").Append(Meta(s)).Append('.');
            }
            return b.ToString();
        }
    }
}
