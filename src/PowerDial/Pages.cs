using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PowerDial
{
    /// <summary>
    /// The name of the section you are in, and one line saying what it is for.
    ///
    /// The old window had no page titles because it had no pages - it was one column with
    /// headings scattered down it. Now that the sidebar opens one section at a time, the
    /// heading that used to sit inside the column belongs at the top of the page instead.
    /// </summary>
    public sealed class PageTitle : Control
    {
        public string Title = "";
        public string Subtitle = "";

        public PageTitle()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Ink;
            Height = 76;
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        /// <summary>
        /// Tall enough for the subtitle at this width.
        ///
        /// The callers set 82 or 58 by hand, which is one line of subtitle - and at the
        /// narrowest window every one of these subtitles wraps to two.
        /// </summary>
        public void Fit()
        {
            if (Subtitle.Length == 0) { Height = 58; return; }
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Theme.Quality(g);
                float h = Theme.WrapHeight(g, Subtitle, Theme.Body, Math.Max(80, Width - 20));
                Height = (int)Math.Ceiling(58 + h + 12);
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Quality(g);
            g.Clear(BackColor);
            Theme.Str(g, Title, Theme.Page, Theme.Lead, 2, 10);
            // A short inset rule ties the heading to its content without spanning the page.
            float ruleWidth = Math.Max(24, Math.Min(120, Theme.TextW(g, Title, Theme.Page) - 18));
            using (Pen rule = new Pen(Theme.Lead, 3f))
            {
                rule.StartCap = LineCap.Round; rule.EndCap = LineCap.Round;
                g.DrawLine(rule, 20, 46, 20 + ruleWidth, 46);
            }
            Theme.Wrap(g, Subtitle, Theme.Body, Theme.Dim, 2, 58, Math.Max(80, Width - 20));
        }
    }

    /// <summary>
    /// One power mode, as a card rather than a button in a row of four.
    ///
    /// A row of identical buttons said nothing about what any of them would do: you pressed
    /// one and found out. Each card now states the trade in a sentence, lists what it
    /// actually changes, and shows what this laptop measured while it was in use - so the
    /// choice is made before the click rather than after it.
    /// </summary>
    /// <summary>
    /// Every check the last scan ran, and what each one read.
    ///
    /// This is what an empty suggestion list stands on. "Nothing left to suggest" on its
    /// own was a sentence anyone could print; the same sentence above nine ticks, each
    /// beside the value actually read off this PC, is a result. It also explains the list
    /// moving: background load is a live figure, so a suggestion that was there a minute
    /// ago and is gone now shows its current reading here rather than vanishing without
    /// a word.
    ///
    /// Painted, not built from labels: it is read-only, and nine rows of three controls
    /// each would be twenty-seven children rebuilt on every scan.
    /// </summary>
    public sealed class CheckList : Control
    {
        public readonly List<CheckResult> Items = new List<CheckResult>();

        const int HeadH = 34;
        const int Pitch = 30;
        const int ColGap = 40;
        const int TwoColumnsFrom = 640;

        public CheckList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
            TabStop = false;
            AccessibleRole = AccessibleRole.List;
        }

        int Columns { get { return Width >= TwoColumnsFrom ? 2 : 1; } }

        /// <summary>Take the height the rows need at the current width.</summary>
        public void Fit()
        {
            int cols = Columns;
            int rows = (Items.Count + cols - 1) / cols;
            Height = HeadH + Math.Max(1, rows) * Pitch;
            Describe();
            Invalidate();
        }

        void Describe()
        {
            string s = "What was checked. ";
            foreach (CheckResult c in Items)
                s += c.Name + ": " + c.Value +
                     (c.State == CheckState.Flagged ? ", worth changing. " : c.State == CheckState.Fine ? ", fine. " : ". ");
            AccessibleName = s;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            // crossing the two-column width changes how many rows there are
            int cols = Columns;
            int want = HeadH + Math.Max(1, (Items.Count + cols - 1) / cols) * Pitch;
            if (Height != want) Height = want;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Quality(g);
            g.Clear(BackColor);

            int fine = 0, flagged = 0, absent = 0;
            foreach (CheckResult c in Items)
            {
                if (c.State == CheckState.Fine) fine++;
                else if (c.State == CheckState.Flagged) flagged++;
                else absent++;
            }

            Theme.Str(g, "What was checked", Theme.Title, Theme.Text, 0, 4);
            string tally = Items.Count + " checks   ·   " + fine + " fine";
            if (flagged > 0) tally += "   ·   " + flagged + " to change";
            if (absent > 0) tally += "   ·   " + absent + " not on this PC";
            Theme.StrRight(g, tally, Theme.Small, Theme.Mute, Width, 7);

            int cols = Columns;
            int colW = (Width - ColGap * (cols - 1)) / cols;
            int rows = (Items.Count + cols - 1) / cols;

            using (Pen rule = new Pen(Theme.Edge, 1f))
            {
                // read down the first column, then the second - the order the scan ran in
                for (int i = 0; i < Items.Count; i++)
                {
                    CheckResult c = Items[i];
                    int col = i / Math.Max(1, rows), row = i % Math.Max(1, rows);
                    int x = col * (colW + ColGap);
                    int y = HeadH + row * Pitch;

                    g.DrawLine(rule, x, y, x + colW, y);
                    Mark(g, c.State, x, y + Pitch / 2);

                    Color vc = c.State == CheckState.Flagged ? Theme.Spend
                             : c.State == CheckState.Fine ? Theme.Dim : Theme.Mute;
                    float vw = Math.Min(colW * 0.5f, Theme.TextW(g, c.Value, Theme.Small));
                    string value = Theme.Fit(g, c.Value, Theme.Small, vw + 1);
                    Theme.StrRight(g, value, Theme.Small, vc, x + colW, y + 8);

                    float nameW = colW - 24 - vw - 12;
                    Theme.Str(g, Theme.Fit(g, c.Name, Theme.Body, nameW), Theme.Body,
                              c.State == CheckState.NotHere ? Theme.Mute : Theme.Text, x + 24, y + 6);
                }
            }
        }

        /// <summary>
        /// Drawn rather than set in Segoe Fluent Icons, for the reason Theme.Chevron gives:
        /// that font renders nothing on some installs, and a column of blanks would say the
        /// opposite of what these marks mean.
        /// </summary>
        static void Mark(Graphics g, CheckState state, int x, int cy)
        {
            if (state == CheckState.Fine)
            {
                using (Pen p = new Pen(Theme.Save, 2f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                    g.DrawLines(p, new PointF[] {
                        new PointF(x + 2, cy), new PointF(x + 6, cy + 4), new PointF(x + 13, cy - 4) });
                }
            }
            else if (state == CheckState.Flagged)
            {
                using (SolidBrush b = new SolidBrush(Theme.Spend))
                    g.FillEllipse(b, x + 3, cy - 4, 8, 8);
            }
            else
            {
                using (Pen p = new Pen(Theme.Mute, 2f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawLine(p, x + 3, cy, x + 11, cy);
                }
            }
        }
    }

    public sealed class ModeCard : Card
    {
        /// <summary>Preset.Code, so the card can be matched to the machine read-back.</summary>
        public int Code;

        public string ModeName = "";
        public string Blurb = "";

        /// <summary>What this mode changes, in user-facing words.</summary>
        public readonly List<string> Chips = new List<string>();

        /// <summary>The mode the machine currently matches.</summary>
        public bool Current;

        /// <summary>Shown on a mode that costs runtime, so the trade is visible before
        /// it is chosen and not only afterwards.</summary>
        public string WarnText = "";

        // What a mode has measured here is not on this card: it is one row of "Observed
        // averages by mode" on Results, which is the one place that figure lives.

        public readonly PillButton Use = new PillButton();

        /// <summary>
        /// Optional explanation, beside the name. Most modes do not need one - the blurb
        /// and the chips under it say what they do. Default does: what it is, where it is
        /// kept and why it is worth returning to are all things you cannot read off a list
        /// of settings.
        /// </summary>
        public readonly InfoDot Info = new InfoDot();

        const int TextX = 62;

        public ModeCard()
        {
            Height = 150;
            Lift = false;
            AccessibleRole = AccessibleRole.Grouping;

            Use.Text = "Use this mode";
            Use.BackColor = Theme.Panel;
            Use.Size = new Size(150, 34);
            Controls.Add(Use);

            Info.BackColor = Theme.Panel;
            Info.Visible = false;          // shown only once a Body has been given
            Controls.Add(Info);
        }

        public void Describe()
        {
            string s = ModeName + ". " + Blurb;
            if (Current) s = ModeName + ", in use now. " + Blurb;
            if (WarnText.Length > 0) s += " " + WarnText + ".";
            AccessibleName = s;
            Use.AccessibleName = "Use " + ModeName;
        }

        /// <summary>The blurb wraps, so the chips and the height below it can only be
        /// placed once it has been measured against the width the card actually got.</summary>
        public void Reflow(Graphics g)
        {
            Border = Current ? Theme.Save : Theme.Edge;
            EdgeWidth = Current ? Theme.ActiveEdge : 1f;
            Use.Visible = !Current;

            // Beside the name, measured rather than guessed - the names are different
            // lengths and the dot has to sit against whichever one this card carries.
            Info.Visible = Info.Body.Length > 0;
            if (Info.Visible)
                Info.Location = new Point(
                    (int)(TextX + g.MeasureString(ModeName, Theme.Section).Width + 8), 21);

            float blurbH = g.MeasureString(Blurb, Theme.Body, BlurbWidth()).Height;
            int chipsY = (int)(48 + blurbH) + 14;
            Height = Math.Max(118, chipsY + 26 + 20);

            Use.Location = new Point(Width - Use.Width - 24, Height - Use.Height - 20);
        }

        /// <summary>The blurb runs the width of the card; nothing sits beside it.</summary>
        int BlurbWidth() { return Math.Max(120, Width - TextX - 24); }

        /// <summary>The chips share the bottom row with the button, so they stop short of it.</summary>
        int ChipsWidth() { return Math.Max(120, Width - TextX - Use.Width - 48); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Theme.Quality(g);

            // The indicator carries the state as a shape as well as a colour: filled with a
            // tick when it is the one in use, an empty ring when it is not.
            Rectangle dot = new Rectangle(24, 22, 22, 22);
            if (Current)
            {
                using (SolidBrush b = new SolidBrush(Theme.Save)) g.FillEllipse(b, dot);
                StatusCard.Tick(g, dot.X + 5, dot.Y + 6, 12, Theme.Ink);
            }
            else
            {
                using (Pen pn = new Pen(Theme.Line, 1.6f)) g.DrawEllipse(pn, dot);
            }

            float x = TextX;
            SizeF ns = g.MeasureString(ModeName, Theme.Section);
            Theme.Str(g, ModeName, Theme.Section, Theme.Text, x, 20);
            x += ns.Width + 10;

            // the badge starts after the dot, not under it
            if (Info.Visible) x += 26;

            if (Current) StatusCard.Pill(g, x, 24, "IN USE NOW", Theme.Save);
            else if (WarnText.Length > 0) StatusCard.Pill(g, x, 24, WarnText, Theme.Spend);

            float blurbH = Theme.Wrap(g, Blurb, Theme.Body, Theme.Dim, TextX, 48, BlurbWidth());
            float cx = TextX;
            float cy = 48 + blurbH + 14;
            int chipsW = ChipsWidth();
            foreach (string chip in Chips)
            {
                SizeF cs = g.MeasureString(chip, Theme.Small);
                int cw = (int)cs.Width + 18;
                if (cx + cw > TextX + chipsW) break;          // never run under the button
                Rectangle r = new Rectangle((int)cx, (int)cy, cw, 24);
                Theme.FillRound(g, r, 4, Theme.Inset);
                Theme.Str(g, chip, Theme.Small, Theme.Dim, cx + 9, cy + 4);
                cx += cw + 8;
            }
        }
    }

    /// <summary>
    /// The battery, stated once, at the top of Overview.
    ///
    /// Charge, what is left, what is being drawn and how healthy the pack is were four
    /// figures in three places, and two of them disagreed about the time left by a minute.
    /// They describe one thing, so they are one card: the charge on the left, and the three
    /// measurements that follow from it in a row beside it, each with the sentence that
    /// says where it came from.
    /// </summary>
    public sealed class StatusCard : Card
    {
        public bool HasBattery = true;
        public bool OnAc, Charging;
        public int ChargePct;
        public int? Mwh, FullMwh;

        /// <summary>Measured, from the recorded average - null until it has been earned.</summary>
        public double? HoursLeft;

        /// <summary>The live 60-second reading, null while the window fills.</summary>
        public double? Watts;
        public int MeasuringLeft;

        public double? Health;

        public StatusCard()
        {
            // 150 fitted three lines of note. The longest of them - "Windows does not
            // report a reliable original capacity for this pack" - wraps to four in the
            // narrowest column the card ever gets, and a fourth line was being sliced
            // through the middle. Sized for the worst case rather than measured, because
            // this card is the one thing on Overview whose height should not twitch as
            // the figures change under it.
            Height = 178;
            AccessibleRole = AccessibleRole.Grouping;
        }

        /// <summary>One sentence carrying everything the card draws, because a painted card
        /// is silent to a screen reader however clear it looks.</summary>
        public void Describe()
        {
            if (!HasBattery) { AccessibleName = "This PC has no battery"; return; }
            string s = ChargePct + "% charge, " + (OnAc ? "plugged in" : "on battery");
            if (HoursLeft.HasValue) s += ". About " + Hm(HoursLeft.Value) + " left";
            if (OnAc) s += ". Draw is not measured on mains";
            else if (Watts.HasValue) s += ". Using " + Watts.Value.ToString("0.0") + " watts";
            if (Health.HasValue) s += ". Battery health " + Health.Value.ToString("0") + "%";
            AccessibleName = s;
        }

        internal static string Hm(double hours)
        {
            if (hours < 0) hours = 0;
            int m = (int)Math.Round(hours * 60);
            return (m / 60) + " h " + (m % 60) + " m";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Theme.Quality(g);

            if (!HasBattery)
            {
                Theme.Str(g, "Mains power", Theme.Head, Theme.Save, 24, 22);
                Theme.Wrap(g, "This PC has no battery, so there is no runtime to extend. " +
                              "The power settings and the process list still apply.",
                           Theme.Body, Theme.Dim, 24, 52, Math.Max(120, Width - 48));
                return;
            }

            // ---- the charge itself, left block ----------------------------------------
            string pct = ChargePct.ToString();
            SizeF ps = g.MeasureString(pct, Theme.Readout);
            SizeF sgn = g.MeasureString("%", Theme.Stat);
            Theme.Str(g, pct, Theme.Readout, Theme.Text, 24, 16);

            // Sat on the number's baseline rather than a fixed offset from its top, which
            // drifts the moment the display scaling or the digit count changes.
            Theme.Str(g, "%", Theme.Stat, Theme.Dim, 24 + ps.Width - 6, 16 + ps.Height - sgn.Height - 6);

            string state = OnAc ? (Charging ? "Charging" : "Plugged in") : "On battery";
            Theme.Str(g, state, Theme.Body, Theme.Text, 24, 74);

            Rectangle track = new Rectangle(24, 100, 186, 8);
            Theme.FillRound(g, track, 4, Theme.Inset);
            int w = (int)Math.Round(track.Width * Math.Max(0, Math.Min(100, ChargePct)) / 100.0);
            if (w > 0)
                Theme.FillRound(g, new Rectangle(track.X, track.Y, w, 8), 4,
                                ChargePct <= 20 ? Theme.Spend : Theme.Save);

            if (Mwh.HasValue && FullMwh.HasValue)
                Theme.Str(g, Mwh.Value.ToString("n0") + " of " + FullMwh.Value.ToString("n0") + " mWh",
                          Theme.Small, Theme.Mute, 24, 116);

            using (Pen p = new Pen(Theme.Edge, 1f))
                g.DrawLine(p, 244, 22, 244, Math.Max(40, Height - 22));

            // ---- the three measurements that follow from it ---------------------------
            int x = 272;
            int col = Math.Max(100, (Width - 272 - 24) / 3);

            float noteH = 0;

            string left = OnAc ? "Paused" : (HoursLeft.HasValue ? Hm(HoursLeft.Value) : "Measuring");
            noteH = Math.Max(noteH, Figure(g, x, "Time left", left, OnAc
                ? ""
                : (HoursLeft.HasValue
                    ? "Estimate from recorded use."
                    : "Needs a battery-use sample."), Theme.Text, col));

            // "16 s" in the place a wattage goes reads as the answer to "how much am I
            // using" - so the figure stays a dash until there is one, and the countdown
            // goes in the sentence underneath where it belongs.
            //
            // Draw is timed from the battery's own energy counter, so on mains there is
            // nothing to time. It used to say "Measuring how much power this laptop
            // draws" the whole time you were plugged in, which is a claim about work that
            // is not happening - the same mistake "Time left" already avoids by saying
            // Paused.
            string draw = OnAc ? "--" : (Watts.HasValue ? Watts.Value.ToString("0.0") + " W" : "--");
            string drawNote = OnAc
                ? "Measured on battery."
                : (Watts.HasValue
                    ? "Last-minute average."
                    : (MeasuringLeft > 0
                        ? "First reading in " + MeasuringLeft + " s."
                        : "Measuring power draw…"));
            noteH = Math.Max(noteH, Figure(g, x + col, "Using now", draw, drawNote,
                   (!OnAc && Watts.HasValue) ? Theme.Text : Theme.Dim, col));

            if (Health.HasValue)
            {
                bool ageing = Health.Value < 80;
                string hv = Health.Value.ToString("0") + "%";
                float fx = x + col * 2;
                noteH = Math.Max(noteH, Figure(g, fx, "Battery health", hv,
                       "Of original capacity.",
                       ageing ? Theme.Spend : Theme.Save, col));

                // A word as well as the colour: "amber" is not a status anyone can hear.
                if (ageing)
                {
                    // Centred on the figure it qualifies, not hung at a fixed y: the pill
                    // is set in 12px text and the figure in 21px, so a shared top edge put
                    // the badge a third of a line below the number it belongs to - which
                    // is what made it look like it had come loose.
                    SizeF hs = g.MeasureString(hv, Theme.Stat);
                    SizeF ts = g.MeasureString("Ageing", Theme.Small);
                    float pw = ts.Width + 14, ph = ts.Height + 4;
                    float py = 44 + (hs.Height - ph) / 2f;
                    float px = fx + hs.Width + 2;

                    // and never past the end of its own column
                    float limit = fx + col - 18 - pw;
                    if (px > limit) px = Math.Max(fx, limit);

                    Pill(g, px, py, "Ageing", Theme.Spend);
                }
            }
            else
            {
                noteH = Math.Max(noteH, Figure(g, x + col * 2, "Battery health", "Unknown",
                       "Original capacity unavailable.",
                       Theme.Dim, col));
            }

            // noteH is what the tallest of the three actually took. Nothing is resized
            // from it - a control cannot resize itself inside its own paint without
            // risking a loop - so the card is simply tall enough for the worst case and
            // this stays as the check that it still is.
            System.Diagnostics.Debug.Assert(82 + noteH + 12 <= Height,
                "StatusCard is too short for its notes at this width");
        }

        /// <summary>One labelled measurement: what it is, the figure, and where it came
        /// from. The provenance line is not decoration - it is what stops a measured
        /// number being read as a promise.</summary>
        static float Figure(Graphics g, float x, string label, string value, string note, Color c, int col)
        {
            Theme.Str(g, label, Theme.Small, Theme.Dim, x, 24);
            Theme.Str(g, value, Theme.Stat, c, x, 44);

            // 46px was three lines, and two of these notes need four at the narrowest
            // column - "Windows does not report a reliable original capacity for this
            // pack" among them. Returns what it used so the card can size itself.
            return Theme.Wrap(g, note, Theme.Small, Theme.Mute, x, 82, col - 18);
        }

        /// <summary>
        /// A tick, drawn rather than set in Segoe Fluent Icons.
        ///
        /// The icon font renders nothing at all for some code points on some installs -
        /// the advice card shipped with an empty square where its glyph should have been -
        /// and three straight lines cannot fail to draw.
        /// </summary>
        internal static void Tick(Graphics g, float x, float y, float size, Color c)
        {
            using (Pen p = new Pen(c, Math.Max(1.6f, size / 7f)))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new PointF[] {
                    new PointF(x, y + size * 0.55f),
                    new PointF(x + size * 0.38f, y + size * 0.92f),
                    new PointF(x + size, y + size * 0.12f)
                });
            }
        }

        /// <summary>An exclamation, for the same reason.</summary>
        internal static void Bang(Graphics g, float x, float y, float size, Color c)
        {
            float w = Math.Max(2f, size / 8f);
            using (SolidBrush b = new SolidBrush(c))
            {
                g.FillRectangle(b, x + size / 2f - w / 2f, y, w, size * 0.62f);
                g.FillRectangle(b, x + size / 2f - w / 2f, y + size * 0.80f, w, w);
            }
        }

        internal static void Pill(Graphics g, float x, float y, string text, Color c)
        {
            SizeF ts = g.MeasureString(text, Theme.Small);
            Rectangle r = new Rectangle((int)x, (int)y, (int)ts.Width + 14, (int)ts.Height + 4);
            Theme.FillRound(g, r, 4, Color.FromArgb(38, c));
            Theme.Str(g, text, Theme.Small, c, r.X + 7, r.Y + 2);
        }
    }

    /// <summary>
    /// The one thing worth doing, and what it will change.
    ///
    /// The old window opened on a button called "Optimise my battery" with no statement of
    /// what it would do, beside an Undo of equal weight. This says what is wrong, what
    /// pressing the button changes, and - when the app cannot make the change itself - says
    /// so plainly instead of offering a button that quietly opens a Windows page.
    /// </summary>
    public sealed class AdviceCard : Card
    {
        public string Title = "";
        public string Body = "";

        /// <summary>The honest caveat: shown when this is something Windows has to do.</summary>
        public string Note = "";

        /// <summary>Everything this app can set is already set - drawn under the rule.</summary>
        public bool AllSet;
        public string FooterText = "";

        /// <summary>Amber for something worth changing, green when there is nothing left.</summary>
        public bool Warn = true;

        public readonly PillButton Act = new PillButton();

        /// <summary>
        /// Through to the full list on Advanced.
        ///
        /// The card names a count and offers to fix it in one press, which is the right
        /// default and the wrong amount of information for anyone who wants to know what
        /// is actually about to change. Advanced lists each one with what it costs and a
        /// button of its own, so this is the way to look before leaping.
        /// </summary>
        public readonly PillButton Detail = new PillButton();

        // There was a Check again here as well. The scan already runs on its own after
        // every change, and Settings keeps the one Check again beside the full list, so
        // this card offers only the thing to do and the way to look first.
        bool _reflowing;
        int _successResultsY, _successActionsY;
        public int PassedChecks, UnavailableChecks;
        public string GraphicsResult = "Not checked", BackgroundResult = "Not sampled", LastChecked = "";

        public AdviceCard()
        {
            Height = 190;
            AccessibleRole = AccessibleRole.Grouping;

            // Anchored right, not merely placed there. Reflow runs when the content
            // changes, which is not when the window is resized - so without this the pair
            // kept whatever x it was last given and drifted away from the edge as the
            // card grew, which looked like the buttons wandering.
            Act.Primary = true;
            Act.BackColor = Theme.Panel;
            Act.Size = new Size(250, 38);
            Act.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            Controls.Add(Act);

            Detail.Text = "Show me the detail";
            Detail.Icon = ButtonIcon.List;
            Detail.BackColor = Theme.Panel;
            Detail.Size = new Size(176, 38);
            Detail.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            Controls.Add(Detail);
        }

        public void Describe()
        {
            AccessibleName = Title;
            AccessibleDescription = Body + (Note.Length > 0 ? " " + Note : "") +
                (!Warn ? " " + PassedChecks + " checks passed. Graphics chip: " + GraphicsResult +
                    ". Background apps: " + BackgroundResult + ". " + LastChecked : "");
        }

        /// <summary>Buttons sit under the copy, and the copy reflows with the card, so the
        /// row has to be placed after the text has been measured rather than at a fixed y.</summary>
        public void Reflow(Graphics g)
        {
            if (_reflowing) return;
            _reflowing = true;
            try
            {
                if (!Warn)
                {
                    float titleH = TextHeight(g, Title, Theme.Head, Width - 280);
                    float bodyH = TextHeight(g, Body, Theme.Body, Width - 112);
                    _successResultsY = (int)Math.Ceiling(Math.Max(72, 24 + titleH + 8 + bodyH)) + 16;
                    _successActionsY = _successResultsY + (UnavailableChecks > 0 ? 80 : 64) + 24;
                    PlaceButtons(_successActionsY);
                    Height = _successActionsY + Detail.Height + 20;
                    return;
                }
                float warningBodyH = TextHeight(g, Body, Theme.Body, Width - 92);
                float noteH = Note.Length > 0 ? TextHeight(g, Note, Theme.Small, Width - 92) + 6 : 0;
                int y = (int)(58 + warningBodyH + noteH) + 10;
                PlaceButtons(y);
                Height = y + Act.Height + (AllSet ? 52 : 22);
            }
            finally { _reflowing = false; }
        }

        /// <summary>
        /// The button pair, from the right edge inwards: the detail at the margin, the
        /// primary action to its left, and when there is nothing to apply and Act is
        /// hidden, the detail takes the margin on its own. Placing from the left instead
        /// left a hole where the missing button used to be.
        ///
        /// Called from Reflow, which runs when the content changes, and again on every
        /// resize - the anchors alone kept the gap but nothing recomputed it when Act
        /// appeared or disappeared at a different width.
        /// </summary>
        void PlaceButtons(int y)
        {
            const int Margin = 24;
            const int Gap = 10;
            const int Pad = 34;          // breathing room either side of a label
            const int H = 38;

            // Sized from their own labels, not from constants. Act's text is whatever the
            // suggestion calls itself, so a fixed 250 was either too wide for "Optimise
            // my battery" or too narrow for something longer.
            int x = Math.Max(160, Width - Margin);
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Theme.Quality(g);
                x = Place(g, Detail, x, y, Pad, H);
                if (Act.Visible) { x -= Gap; Place(g, Act, x, y, Pad, H); }
            }
        }

        /// <summary>Size a button to its label and set its right edge at x. Returns the
        /// new right edge, so the next one along can be placed against it.</summary>
        static int Place(Graphics g, PillButton b, int x, int y, int pad, int h)
        {
            int w = (int)Math.Ceiling(Theme.TextW(g, b.Text, Theme.Title)) + pad;
            w += b.IconSpace();
            b.SetBounds(x - w, y, w, h);
            return x - w;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (_reflowing) return;
            if (!Warn)
            {
                using (Bitmap bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp)) Reflow(g);
            }
            else if (Act.Top > 0) PlaceButtons(Act.Top);
        }

        static float TextHeight(Graphics g, string s, Font f, int width)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return g.MeasureString(s, f, Math.Max(80, width)).Height;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Theme.Quality(g);

            if (!Warn)
            {
                PaintSuccess(g);
                return;
            }

            Color accent = Warn ? Theme.Spend : Theme.Save;

            // the glyph tile, so the state is not carried by the colour of a word alone
            Rectangle tile = new Rectangle(24, 24, 32, 32);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(38, accent)))
                g.FillRectangle(b, tile);
            if (Warn) StatusCard.Bang(g, tile.X + 10, tile.Y + 8, 16, accent);
            else StatusCard.Tick(g, tile.X + 8, tile.Y + 9, 16, accent);

            Theme.Str(g, Title, Theme.Head, Theme.Text, 68, 22);

            // 80 and 44 were guesses at how tall a body and a caveat get. Reflow already
            // measured them to place the buttons; the paint was boxing them at a
            // different number, so a long suggestion title clipped here while the layout
            // below it was correctly spaced for text that had been cut off.
            float y = 58;
            int textW = Math.Max(80, Width - 92);
            y += Theme.Wrap(g, Body, Theme.Body, Theme.Dim, 68, y, textW);
            Theme.Wrap(g, Note, Theme.Small, Theme.Mute, 68, y + 4, textW);

            if (AllSet && FooterText.Length > 0)
            {
                int ry = Height - 36;
                using (Pen p = new Pen(Theme.Edge, 1f))
                    g.DrawLine(p, 24, ry, Width - 24, ry);
                StatusCard.Tick(g, 24, ry + 14, 12, Theme.Save);
                Theme.Str(g, FooterText, Theme.Small, Theme.Dim, 46, ry + 12);
            }
        }

        void PaintSuccess(Graphics g)
        {
            // A familiar battery silhouette identifies the subject; the text badge carries status.
            Theme.FillRound(g, new Rectangle(24, 24, 48, 48), 12, Theme.Inset);
            Theme.FillRound(g, new Rectangle(33, 39, 28, 18), 4, Theme.Inset, Theme.Save, 2f);
            using (SolidBrush accent = new SolidBrush(Theme.Save))
            {
                g.FillRectangle(accent, 62, 44, 3, 8);
                for (int i = 0; i < 3; i++) g.FillRectangle(accent, 38 + i * 7, 44, 4, 8);
            }

            Rectangle badge = new Rectangle(Width - 166, 24, 142, 28);
            Theme.FillRound(g, badge, 14, Color.FromArgb(26, 54, 47));
            Theme.Str(g, "No action needed", Theme.Small, Theme.Save, badge.X + 17, badge.Y + 6);
            float titleH = Theme.Wrap(g, Title, Theme.Head, Theme.Text, 88, 24, Math.Max(80, Width - 280));
            Theme.Wrap(g, Body, Theme.Body, Theme.Dim, 88, 24 + titleH + 8, Math.Max(80, Width - 112));

            int gap = 12, w = Math.Max(1, (Width - 48 - gap * 2) / 3), h = UnavailableChecks > 0 ? 80 : 64;
            PaintResult(g, new Rectangle(24, _successResultsY, w, h), "Checks passed", PassedChecks.ToString(),
                UnavailableChecks > 0 ? UnavailableChecks + " not available on this PC" : "");
            PaintResult(g, new Rectangle(24 + w + gap, _successResultsY, w, h), "Graphics chip", GraphicsResult, "");
            PaintResult(g, new Rectangle(24 + (w + gap) * 2, _successResultsY, w, h), "Background CPU", BackgroundResult, "");

            int dividerY = _successActionsY - 14;
            using (Pen rule = new Pen(Theme.Edge, 1f))
                g.DrawLine(rule, 24, dividerY, Width - 24, dividerY);
            if (Detail.Left > 260)
                Theme.Str(g, LastChecked, Theme.Small, Theme.Mute, 24, _successActionsY + 11);
        }

        static void PaintResult(Graphics g, Rectangle bounds, string label, string value, string note)
        {
            Theme.FillRound(g, bounds, 8, Theme.Inset);
            Theme.Str(g, label, Theme.Small, Theme.Dim, bounds.X + 14, bounds.Y + 10);
            Theme.Str(g, Theme.Fit(g, value, Theme.Head, bounds.Width - 28), Theme.Head, Theme.Text,
                bounds.X + 14, bounds.Y + 29);
            if (note.Length > 0)
                Theme.Str(g, Theme.Fit(g, note, Theme.Small, bounds.Width - 28), Theme.Small, Theme.Mute,
                    bounds.X + 14, bounds.Y + 58);
        }
    }

    /// <summary>
    /// One line for each thing another page owns, with the way there.
    ///
    /// Overview used to carry the mode card, the busiest apps, the comparison with your
    /// original settings and a second copy of the charge limit - four cards, each a smaller
    /// telling of one that lives on another page, two of them with buttons that changed the
    /// machine. Each is a sentence here now, and the button beside it opens the page that
    /// says it in full. Nothing on this card writes anything.
    /// </summary>
    public sealed class OverviewSummaryCard : Card
    {
        /// <summary>One row: what it is about, what it says now, and the page it opens.</summary>
        public sealed class Line
        {
            public string Caption = "";
            public string Text = "";

            /// <summary>Something needs attention - drawn in the alert colour, and said
            /// in words too, so colour is not carrying it alone.</summary>
            public bool Warn;

            /// <summary>False when this PC has nothing to say here - no battery, no charge
            /// control - so the row is left out rather than shown blank.</summary>
            public bool Shown = true;

            public PillButton Go;

            /// <summary>The width the label alone needs. Kept apart from Go.Width, which
            /// Fit sets to the widest shown row so the buttons line up as one column.</summary>
            public int Natural;
        }

        public readonly List<Line> Lines = new List<Line>();

        const int Pad = 20;
        const int CaptionW = 168;
        const int ButtonH = 30;
        const int RowGap = 12;

        int _fittedWidth = -1;

        public OverviewSummaryCard()
        {
            Height = 120;
            AccessibleRole = AccessibleRole.Grouping;
        }

        /// <summary>Add a row. The button is labelled with the page it opens, so it says
        /// where it goes rather than "See all" or "Change".</summary>
        public Line Add(string caption, string page)
        {
            Line line = new Line();
            line.Caption = caption;
            line.Natural = TextRenderer.MeasureText(page, Theme.Title).Width + 40;
            line.Go = new PillButton {
                Text = page, BackColor = Theme.Panel,
                Size = new Size(line.Natural, ButtonH),
                AccessibleName = "Open " + page
            };
            Lines.Add(line);
            Controls.Add(line.Go);
            return line;
        }

        int ButtonsW()
        {
            int w = 0;
            foreach (Line l in Lines) if (l.Shown) w = Math.Max(w, l.Natural);
            return w;
        }

        int TextW()
        {
            return Math.Max(120, Width - Pad * 2 - CaptionW - ButtonsW() - 16);
        }

        /// <summary>
        /// How tall the card needs to be for its rows at the current width. Measures only:
        /// a measurement that also resized the card would move everything under it before
        /// the caller had decided anything, which is what the selftest guards against.
        /// </summary>
        public int MeasureHeight(Graphics g)
        {
            int y = Pad;
            int shown = 0;
            foreach (Line l in Lines)
            {
                if (!l.Shown) continue;
                if (shown > 0) y += RowGap * 2 + 1;
                y += RowHeight(g, l);
                shown++;
            }
            return shown == 0 ? 0 : y + Pad;
        }

        int RowHeight(Graphics g, Line l)
        {
            float h = Theme.WrapHeight(g, l.Text, Theme.Body, TextW());
            return Math.Max(ButtonH, (int)Math.Ceiling(h));
        }

        /// <summary>Size the card to its rows and put each button beside its row.</summary>
        public void Fit()
        {
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Theme.Quality(g);
                int y = Pad;
                int shown = 0;

                // One width for every button: sized to their own labels they made a ragged
                // edge down the card, which read as four unrelated controls rather than one
                // column of ways into the other pages.
                int bw = ButtonsW();
                foreach (Line l in Lines)
                {
                    l.Go.Visible = l.Shown;
                    if (!l.Shown) continue;
                    if (shown > 0) y += RowGap * 2 + 1;
                    int rh = RowHeight(g, l);
                    l.Go.Width = bw;
                    l.Go.Location = new Point(Width - Pad - l.Go.Width, y + (rh - ButtonH) / 2);
                    y += rh;
                    shown++;
                }
                _fittedWidth = Width;
                Height = shown == 0 ? 0 : y + Pad;
            }
            Describe();
            Invalidate();
        }

        public void Describe()
        {
            string s = "Summary. ";
            foreach (Line l in Lines) if (l.Shown) s += l.Caption + ": " + l.Text + ". ";
            AccessibleName = s;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            // Fit sets the height, which lands back here; only a new width needs a refit.
            if (Width != _fittedWidth && Lines.Count > 0) Fit();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Theme.Quality(g);

            int y = Pad;
            int shown = 0;
            int textX = Pad + CaptionW;
            int textW = TextW();
            foreach (Line l in Lines)
            {
                if (!l.Shown) continue;
                if (shown > 0)
                {
                    y += RowGap;
                    using (Pen p = new Pen(Theme.Edge, 1f)) g.DrawLine(p, Pad, y, Width - Pad, y);
                    y += RowGap + 1;
                }
                int rh = RowHeight(g, l);
                float th = Theme.WrapHeight(g, l.Text, Theme.Body, textW);
                float ty = y + (rh - th) / 2f;
                Theme.Str(g, l.Caption, Theme.Small, Theme.Mute, Pad, ty + 2);
                Theme.Wrap(g, l.Text, Theme.Body, l.Warn ? Theme.Alert : Theme.Text, textX, ty, textW);
                y += rh;
                shown++;
            }
        }
    }

    /// <summary>
    /// What the last change was actually worth, as three measured figures rather than a
    /// paragraph.
    ///
    /// This used to be two wrapped sentences at the bottom of a card that also held four
    /// mode buttons, a comparison table and a machine summary - the one number anybody
    /// came to this app for, set in 12px grey under everything else. It is the headline of
    /// Insights now, and the arithmetic is unchanged: an average measured before the
    /// change against an average measured since, both on this PC.
    ///
    /// Nothing here is predicted. Until enough minutes have accumulated after a change it
    /// says how many more it needs, rather than showing a figure it has not earned.
    /// </summary>
    public sealed class SavingCard : Card
    {
        /// <summary>No change recorded yet, so there is nothing to compare against.</summary>
        public bool Idle = true;

        /// <summary>A change is recorded but not enough has been measured since.</summary>
        public bool Waiting;

        public double Before, After;
        public int Minutes, BeforeMinutes;

        /// <summary>The observed difference, with estimated runtime explicitly labelled.</summary>
        public string Detail = "";

        /// <summary>Shown in place of the figures while Idle or Waiting.</summary>
        public string Message = "";

        /// <summary>
        /// Read-only. It used to carry a "Back to original settings" button, which did
        /// exactly what the Original settings card on Power modes does - and this card
        /// lives on Results, a page that only reports what was measured.
        /// </summary>
        public SavingCard()
        {
            Height = 178;
            AccessibleRole = AccessibleRole.Grouping;
        }

        /// <summary>
        /// Watts saved - positive is less draw than before. A method rather than a public
        /// property: a public property on a Control is something the designer will try to
        /// serialise, and everything else on these cards is a plain field for the same
        /// reason.
        /// </summary>
        double Delta() { return Before - After; }

        /// <summary>
        /// Amber for more draw than before, green for less, neutral for no measurable
        /// difference. A green figure here is the only place in the app that means
        /// "this worked", so it is not spent on a change that did nothing.
        /// </summary>
        Color DeltaColor()
        {
            if (Math.Abs(Delta()) < 0.15) return Theme.Dim;
            return Delta() > 0 ? Theme.Save : Theme.Spend;
        }

        public void Fit()
        {
            if (Idle || Waiting)
            {
                // The message is the card in this state, so the card is however tall the
                // message is. It was a flat 132 - two lines' worth - for text that runs
                // to three or four at the widths this card actually gets.
                using (Bitmap bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    Theme.Quality(g);
                    float h = Theme.WrapHeight(g, Message, Theme.Body, Math.Max(120, Width - 40));
                    Height = (int)Math.Ceiling(Math.Max(132, 76 + h + 18));
                }
            }
            else
            {
                using (Bitmap bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp))
                    Height = 174 + (int)Math.Ceiling(Theme.WrapHeight(g, Detail, Theme.Small, Math.Max(120, Width - 40))) + 18;
            }

            Describe();
        }

        public void Describe()
        {
            if (Idle || Waiting) { AccessibleName = "Observed before and after. " + Message; return; }
            AccessibleName = "Observed before and after. Before " +
                             Before.ToString("0.0") + " watts, now " + After.ToString("0.0") +
                             " watts, " + BeforeMinutes + " minutes before and " + Minutes + " since. " + Detail;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Theme.Quality(g);

            Theme.Str(g, "Observed before and after", Theme.Section, Theme.Save, 20, 20);
            Theme.Str(g, "Observed averages; workload differences can explain changes in draw.",
                      Theme.Small, Theme.Mute, 20, 44);

            if (Idle || Waiting)
            {
                // 44px was two lines and every one of these messages is three or more.
                Theme.Wrap(g, Message, Theme.Body, Theme.Dim, 20, 76, Math.Max(120, Width - 40));
                return;
            }

            // Three columns, not a sentence: before, after, and the difference between
            // them, each under a label saying which it is.
            int[] x = { 20, 190, 360 };
            Stat(g, x[0], "Before", Before.ToString("0.0") + " W", Theme.Text);
            Stat(g, x[1], "Now", After.ToString("0.0") + " W", Theme.Text);

            string d = Math.Abs(Delta()) < 0.15
                ? "no change"
                : (Delta() > 0 ? "-" : "+") + Math.Abs(Delta()).ToString("0.0") + " W";
            Stat(g, x[2], "Difference", d, DeltaColor());

            Theme.Str(g, BeforeMinutes + " minutes before / " + Minutes + " minutes since", Theme.Small, Theme.Mute, 20, 146);

            if (Detail.Length > 0)
            {
                Theme.Wrap(g, Detail, Theme.Small, Theme.Dim, 20, 174, Math.Max(120, Width - 40));
            }
        }

        static void Stat(Graphics g, int x, string label, string value, Color c)
        {
            Theme.Str(g, label, Theme.Small, Theme.Mute, x, 82);
            Theme.Str(g, value, Theme.Stat, c, x, 102);
        }
    }

    /// <summary>
    /// What each mode has actually cost, one row per mode.
    ///
    /// The honest version of "which mode is better": what this laptop really drew in each
    /// one, over a stated number of recorded minutes, rather than a prediction from the
    /// settings. A mode with too little recorded says so instead of drawing a bar.
    ///
    /// Bars are scaled against the thirstiest measured mode, so a longer bar reads as
    /// "costs more" and not as a share of anything. Only two rows are ever coloured - the
    /// cheapest measured mode and the dearest - because colouring all four made a normal
    /// spread of results look like four verdicts.
    /// </summary>
    public sealed class ModeCostCard : Card
    {
        public sealed class Row
        {
            public string Name = "";
            public int Minutes;
            public double Watts;
            public double? Hours;
            public bool Current;
        }

        public readonly List<Row> Rows = new List<Row>();
        public string Empty = "";

        /// <summary>
        /// Over what stretch of time all of this was recorded.
        ///
        /// The per-row minutes say how much measurement is behind each figure, which is
        /// not the same question: 16 minutes of Balanced gathered this afternoon and 16
        /// gathered across three weeks are worth different amounts of trust, and only the
        /// span tells them apart.
        /// </summary>
        public string Recorded = "";

        const int Pitch = 34;
        const int FirstRowY = 84;      // not "Top": Control has one of those

        public ModeCostCard()
        {
            Height = 240;
            AccessibleRole = AccessibleRole.Grouping;
        }

        public void Fit()
        {
            bool measured = false;
            foreach (Row r in Rows) if (r.Minutes >= 5) { measured = true; break; }

            if (measured) Height = FirstRowY + Rows.Count * Pitch + 22;
            else
            {
                // Nothing measured yet means the empty sentence is the whole card, so it
                // decides the height. 148 was a guess that held only while that sentence
                // stayed short.
                using (Bitmap bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    Theme.Quality(g);
                    float h = Theme.WrapHeight(g, Empty, Theme.Body, Math.Max(120, Width - 40));
                    Height = (int)Math.Ceiling(Math.Max(148, 78 + h + 18));
                }
            }
            Describe();
        }

        public void Describe()
        {
            string s = "Observed averages by mode. ";
            if (Rows.Count == 0) s += Empty;
            foreach (Row r in Rows)
                s += r.Minutes < 5
                    ? r.Name + ", not measured yet. "
                    : r.Name + ", " + r.Watts.ToString("0.0") + " watts over " + r.Minutes + " minutes. ";
            AccessibleName = s;
        }

        int Best()
        {
            int at = -1;
            for (int i = 0; i < Rows.Count; i++)
                if (Rows[i].Minutes >= 5 && (at < 0 || Rows[i].Watts < Rows[at].Watts)) at = i;
            return at;
        }

        int Worst()
        {
            int at = -1;
            for (int i = 0; i < Rows.Count; i++)
                if (Rows[i].Minutes >= 5 && (at < 0 || Rows[i].Watts > Rows[at].Watts)) at = i;
            return at;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Theme.Quality(g);

            Theme.Str(g, "Observed averages by mode", Theme.Section, Theme.Save, 20, 20);
            Theme.Str(g, "Battery usage averages, not proof that a mode saves energy.",
                      Theme.Small, Theme.Mute, 20, 44);

            int best = Best(), worst = Worst();
            if (best < 0)
            {
                Theme.Wrap(g, Empty, Theme.Body, Theme.Dim, 20, 78, Math.Max(120, Width - 40));
                return;
            }

            double max = 0;
            foreach (Row r in Rows) if (r.Minutes >= 5 && r.Watts > max) max = r.Watts;
            if (max <= 0) max = 1;

            const int NameW = 150;
            const int FigW = 250;
            int barMax = Math.Max(30, Width - 40 - NameW - FigW - 16);

            int y = FirstRowY;
            for (int i = 0; i < Rows.Count; i++)
            {
                Row r = Rows[i];
                Theme.Str(g, r.Name, Theme.Body, Theme.Text, 20, y);

                if (r.Current)
                {
                    float nx = 20 + Theme.TextW(g, r.Name, Theme.Body) + 8;
                    if (nx < 20 + NameW - 34)
                        Theme.Str(g, "in use", Theme.Small, Theme.Mute, nx, y + 2);
                }

                if (r.Minutes < 5)
                {
                    Theme.Str(g, "not measured yet", Theme.Small, Theme.Mute, 20 + NameW, y + 2);
                    y += Pitch;
                    continue;
                }

                Rectangle track = new Rectangle(20 + NameW, y + 5, barMax, 9);
                Theme.FillRound(g, track, 4, Theme.Inset);
                int bw = (int)Math.Round(r.Watts / max * barMax);
                if (bw < 2) bw = 2;
                Color c = i == best ? Theme.Save : (i == worst ? Theme.Spend : Theme.Data);
                Theme.FillRound(g, new Rectangle(track.X, track.Y, bw, 9), 4, c);

                string fig = r.Watts.ToString("0.0") + " W";
                if (r.Hours.HasValue) fig += "   ·   " + Hrs(r.Hours.Value) + " a charge";
                fig += "   ·   " + r.Minutes + " min";
                Theme.StrRight(g, fig, Theme.Small, i == best ? Theme.Save : Theme.Dim, Width - 20, y + 2);

                y += Pitch;
            }

            string foot = "Lowest observed draw: " + Rows[best].Name + ".";
            if (Recorded.Length > 0) foot += "   ·   " + Recorded;
            Theme.Str(g, foot, Theme.Small, Theme.Mute, 20, Height - 26);
        }

        static string Hrs(double h)
        {
            int t = (int)Math.Round(Math.Max(0, h) * 60);
            return (t / 60) + "h " + (t % 60).ToString("00") + "m";
        }
    }

    /// <summary>
    /// Two bars: what this laptop drew on the settings it arrived with, against what it
    /// draws on the mode in use now.
    ///
    /// Deliberately not the Insights ranking in miniature. That card lists every mode to
    /// answer "which one should I pick"; this one shows exactly two to answer the only
    /// question Overview is for - "is any of this worth it". So it carries a verdict in
    /// hours-a-charge, which the ranking does not, and it refuses to list the modes you
    /// are not in, which the ranking exists to do.
    ///
    /// Both sides are measured on this machine. Until each has enough recorded minutes it
    /// says what is missing and how to get it, rather than showing a difference between a
    /// number and a guess.
    /// </summary>
    public sealed class OriginalCompareCard : Card
    {
        public sealed class Side
        {
            public string Name = "";
            public bool Known;
            public double Watts;
            public int Minutes;
            public double? Hours;
        }

        public readonly Side Base = new Side();
        public readonly Side Now = new Side();

        /// <summary>The headline. Empty means there is nothing measurable to say yet.</summary>
        public string Verdict = "";
        public Color VerdictColor = Theme.Text;

        /// <summary>What to do about it when there is no verdict, or the recorded span
        /// when there is.</summary>
        public string Note = "";

        public readonly PillButton SeeAll = new PillButton();

        const int Pitch = 34;
        const int FirstRowY = 104;

        public OriginalCompareCard()
        {
            Height = 232;
            AccessibleRole = AccessibleRole.Grouping;

            SeeAll.Text = "See all modes";
            SeeAll.BackColor = Theme.Panel;
            SeeAll.Size = new Size(142, 34);
            Controls.Add(SeeAll);
        }

        /// <summary>
        /// Height follows how many rows there are to draw.
        ///
        /// A side with no name is not drawn - which is how the card collapses to one row
        /// when you are already on your original settings and there is nothing to compare
        /// them against. Without this it kept the space for the row it was not drawing.
        /// </summary>
        /// <summary>Where the note starts: under whichever rows were drawn.</summary>
        int NoteY()
        {
            int rows = 0;
            if (Base.Name.Length > 0) rows++;
            if (Now.Name.Length > 0) rows++;
            return FirstRowY + Math.Max(1, rows) * Pitch + 6;
        }

        public void Fit()
        {
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Theme.Quality(g);
                float h = Theme.WrapHeight(g, Note, Theme.Small, Math.Max(120, Width - 40));
                Height = (int)Math.Ceiling(NoteY() + h + 18);
            }
            Describe();
        }

        public void Describe()
        {
            string s = "Compared with your original settings. ";
            s += Verdict.Length > 0 ? Verdict + ". " : "";
            s += Say(Base) + Say(Now) + Note;
            AccessibleName = s;
        }

        static string Say(Side d)
        {
            if (d.Name.Length == 0) return "";
            if (!d.Known) return d.Name + ", not measured yet. ";
            return d.Name + ", " + d.Watts.ToString("0.0") + " watts over " + d.Minutes + " minutes. ";
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            SeeAll.Location = new Point(Math.Max(24, Width - SeeAll.Width - 20), 18);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Theme.Quality(g);

            Theme.Str(g, "Compared with your original settings", Theme.Section, Theme.Save, 20, 20);
            Theme.Str(g, Verdict.Length > 0 ? Verdict : "Not enough recorded yet",
                      Theme.Stat, Verdict.Length > 0 ? VerdictColor : Theme.Dim, 20, 60);

            // Scaled against the thirstier of the two, so the longer bar is the one
            // costing more - the same reading as every other bar in the app.
            double max = 0;
            if (Base.Known && Base.Watts > max) max = Base.Watts;
            if (Now.Known && Now.Watts > max) max = Now.Watts;
            if (max <= 0) max = 1;

            // One track width for both rows, measured against the wider of the two figures
            // rather than assumed from a constant. A fixed column was too narrow for
            // "15.6 W · 2h 48m a charge · 109 min", so the bar ran underneath it - and
            // sizing each row to its own figure would have been worse, because two bars of
            // different lengths are only comparable on the same track.
            string figA = Figure(Base), figB = Figure(Now);
            float figW = Math.Max(Theme.TextW(g, figA, Theme.Small), Theme.TextW(g, figB, Theme.Small));
            int barMax = Math.Max(30, (int)(Width - 20 - figW - 20 - (20 + NameW)));

            bool better = Base.Known && Now.Known && Now.Watts < Base.Watts - 0.15;
            bool worse = Base.Known && Now.Known && Now.Watts > Base.Watts + 0.15;

            Bar(g, FirstRowY, Base, figA, max, barMax, Theme.Data);
            Bar(g, FirstRowY + Pitch, Now, figB, max, barMax,
                better ? Theme.Save : (worse ? Theme.Spend : Theme.Data));

            // Drawn as one line, it simply ran off the right edge of the card - the
            // longest of these notes is a full sentence of instructions.
            Theme.Wrap(g, Note, Theme.Small, Theme.Mute, 20, NoteY(), Math.Max(120, Width - 40));
        }

        const int NameW = 158;

        static string Figure(Side d)
        {
            if (!d.Known) return "";
            string fig = d.Watts.ToString("0.0") + " W";
            if (d.Hours.HasValue) fig += "   ·   " + Hm(d.Hours.Value) + " a charge";
            return fig + "   ·   " + d.Minutes + " min";
        }

        void Bar(Graphics g, int y, Side d, string fig, double max, int barMax, Color c)
        {
            if (d.Name.Length == 0) return;

            Theme.Str(g, d.Name, Theme.Body, Theme.Text, 20, y);

            if (!d.Known)
            {
                Theme.Str(g, "not measured yet", Theme.Small, Theme.Mute, 20 + NameW, y + 3);
                return;
            }

            Rectangle track = new Rectangle(20 + NameW, y + 5, barMax, 9);
            Theme.FillRound(g, track, 4, Theme.Inset);
            int bw = (int)Math.Round(d.Watts / max * barMax);
            if (bw < 2) bw = 2;
            Theme.FillRound(g, new Rectangle(track.X, track.Y, bw, 9), 4, c);

            Theme.StrRight(g, fig, Theme.Small, Theme.Dim, Width - 20, y + 3);
        }

        internal static string Hm(double h)
        {
            int t = (int)Math.Round(Math.Max(0, h) * 60);
            return (t / 60) + "h " + (t % 60).ToString("00") + "m";
        }
    }
}
