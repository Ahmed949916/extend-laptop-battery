using System;
using System.Drawing;
using System.Windows.Forms;

namespace PowerDial
{
    /// <summary>
    /// A card that is a column of wrapping lines, each as tall as its text at the width the
    /// card got. The three battery-care cards are built on it: they were one card holding
    /// three unrelated sections, and two of those sections answer questions on different
    /// pages - how charge has moved belongs with the rest of battery use, and the capacity
    /// trend and the care routine belong with battery health.
    /// </summary>
    internal abstract class StackedCard : Card
    {
        int _y, _width, _pad;

        protected StackedCard(string name)
        {
            Width = 648;
            AccessibleName = name;
            SizeChanged += (s, e) => Arrange();
        }

        protected Label TextLine(string text, Font font, Color color)
        {
            Label label = new Label { Text = text, Font = font, ForeColor = color, BackColor = Theme.Panel,
                UseMnemonic = false };
            Controls.Add(label);
            return label;
        }

        /// <summary>Lay the card out from the top. Subclasses call Start, then Line and
        /// Skip for each piece in order, then Finish.</summary>
        protected abstract void Arrange();

        protected int Start()
        {
            _pad = LogicalToDeviceUnits(18);
            _width = Math.Max(1, Width - 2 * _pad);
            _y = _pad;
            return _width;
        }

        protected int PadX { get { return _pad; } }
        protected int At { get { return _y; } }

        protected void Line(Label label, int gap)
        {
            int h = label.GetPreferredSize(new Size(_width, 0)).Height;
            label.SetBounds(_pad, _y, _width, h);
            _y += h + LogicalToDeviceUnits(gap);
        }

        protected void Skip(int height) { _y += height; }

        protected void Finish() { Height = _y - LogicalToDeviceUnits(4) + _pad; }

        protected static string Hours(double seconds) { return (seconds / 3600).ToString("0.0") + " h"; }
    }

    /// <summary>
    /// How much of the last week the battery spent low, high and in between. It sits on
    /// Battery use beside the charge chart, because it is the same recorded charge read a
    /// different way - a share of time rather than a line over it.
    /// </summary>
    internal sealed class ChargeLevelsCard : StackedCard
    {
        readonly Label _title, _coverage, _legend, _acNote;
        readonly Panel _band = new Panel();
        ChargeExposure _history = new ChargeExposure();

        internal ChargeLevelsCard() : base("Charge levels over the last 7 days")
        {
            _title = TextLine("Charge levels · last 7 days", Theme.Section, Theme.Save);
            _coverage = TextLine("Waiting for recorded readings", Theme.Body, Theme.Dim);
            _band.BackColor = Theme.Inset;
            _band.Paint += DrawBand;
            Controls.Add(_band);
            _legend = TextLine("", Theme.Mono, Theme.Text);
            _acNote = TextLine("", Theme.Small, Theme.Dim);
            Arrange();
        }

        protected override void Arrange()
        {
            int width = Start();
            Line(_title, 2);
            Line(_coverage, 10);
            bool hasHistory = _history.ObservedSeconds > 0;
            _band.Visible = hasHistory;
            _legend.Visible = hasHistory;
            if (hasHistory)
            {
                _band.SetBounds(PadX, At, width, LogicalToDeviceUnits(12));
                Skip(LogicalToDeviceUnits(22));
                Line(_legend, 4);
            }
            Line(_acNote, 4);
            Finish();
        }

        void DrawBand(object sender, PaintEventArgs e)
        {
            double total = _history.ObservedSeconds;
            if (total <= 0) return;
            int low = (int)Math.Round(_band.Width * _history.LowSeconds / total);
            int high = (int)Math.Round(_band.Width * _history.HighSeconds / total);
            using (SolidBrush lowBrush = new SolidBrush(Theme.Dim))
            using (SolidBrush otherBrush = new SolidBrush(Theme.Data))
            using (SolidBrush highBrush = new SolidBrush(Theme.Spend))
            {
                e.Graphics.FillRectangle(otherBrush, _band.ClientRectangle);
                e.Graphics.FillRectangle(lowBrush, 0, 0, low, _band.Height);
                e.Graphics.FillRectangle(highBrush, _band.Width - high, 0, high, _band.Height);
            }
        }

        internal void UpdateData(bool present, bool valid, ChargeExposure exposure)
        {
            _history = present ? exposure : new ChargeExposure();
            bool recorded = _history.ObservedSeconds > 0;
            _coverage.Text = recorded ? Hours(exposure.ObservedSeconds) + " recorded in the last 7 days" :
                present ? "No recorded intervals in the last 7 days" : "No battery detected";
            double other = exposure.ObservedSeconds - exposure.LowSeconds - exposure.HighSeconds;
            _legend.Text = "Below 20%  " + Hours(exposure.LowSeconds) + "    Other  " + Hours(other) +
                           "    Above 80%  " + Hours(exposure.HighSeconds);
            _acNote.Text = recorded ? Hours(exposure.PluggedHighSeconds) + " above 80% while plugged in. Sleep and recording gaps are excluded." :
                present ? "Keep PowerDial running to record time at different charge levels." : "Charge history requires a battery.";
            if (present && !valid && recorded) _acNote.Text += " Showing saved readings.";
            Arrange();
            _band.Invalidate();
        }
    }

    /// <summary>How the full-charge capacity has moved over the last ninety days.</summary>
    internal sealed class CapacityTrendCard : StackedCard
    {
        readonly Label _title, _trend, _note;

        internal CapacityTrendCard() : base("Capacity trend over 90 days")
        {
            _title = TextLine("Capacity trend · 90 days", Theme.Section, Theme.Save);
            _trend = TextLine("", Theme.Stat, Theme.Text);
            _note = TextLine("", Theme.Small, Theme.Dim);
            Arrange();
        }

        protected override void Arrange()
        {
            Start();
            Line(_title, 4);
            Line(_trend, 4);
            Line(_note, 4);
            Finish();
        }

        internal void UpdateData(bool present, CapacityTrend trend)
        {
            if (present && trend.FirstMwh.HasValue && trend.LastMwh.HasValue)
            {
                double first = trend.FirstMwh.Value, last = trend.LastMwh.Value;
                _trend.Text = (first / 1000).ToString("0.0") + " → " + (last / 1000).ToString("0.0") + " Wh  (" +
                              ((last / first - 1) * 100).ToString("+0.0;-0.0;0.0") + "%)";
            }
            else _trend.Text = present ? trend.Days + " recorded " + (trend.Days == 1 ? "day" : "days") : "Unavailable";
            _note.Text = present ? trend.Note : "Windows needs a battery capacity reading to track this trend.";
            Arrange();
        }
    }

    /// <summary>
    /// What to do about the battery's long-term health for the way it is used. Advice and
    /// two links out - nothing here writes to the machine.
    /// </summary>
    internal sealed class CareRoutineCard : StackedCard
    {
        static readonly string[] Purposes = { "Mostly at a desk", "Travel / full runtime", "Long-term storage" };
        readonly Label _title, _plan;
        readonly Picker _purpose = new Picker();
        readonly FlowLayoutPanel _actions = new FlowLayoutPanel();
        internal readonly PillButton ChargingHelp = new PillButton(), Evidence = new PillButton();

        internal CareRoutineCard() : base("Care routine")
        {
            _title = TextLine("Care routine", Theme.Section, Theme.Save);
            _purpose.Items.AddRange(Purposes);
            _purpose.AccessibleName = "Choose a care routine";
            Controls.Add(_purpose);
            _plan = TextLine("", Theme.Body, Theme.Dim);
            _purpose.SelectedIndexChanged += (s, e) => {
                _plan.Text = BatteryCare.Plan(_purpose.SelectedIndex);
                Arrange();
            };
            _actions.BackColor = Theme.Panel;
            Controls.Add(_actions);
            AddAction(ChargingHelp, "Charging support", 160);
            AddAction(Evidence, "Care guidance", 148);
            _purpose.SelectedIndex = 0;
        }

        void AddAction(PillButton button, string text, int width)
        {
            button.Text = text;
            button.Icon = ButtonIcon.External;
            button.Size = new Size(width, 34);
            button.Margin = new Padding(0, 0, 8, 6);
            _actions.Controls.Add(button);
        }

        protected override void Arrange()
        {
            int width = Start();
            Line(_title, 6);
            _purpose.SetBounds(PadX, At, Math.Min(width, LogicalToDeviceUnits(260)), LogicalToDeviceUnits(32));
            Skip(_purpose.Height + LogicalToDeviceUnits(8));
            Line(_plan, 14);
            _actions.SetBounds(PadX, At, width, _actions.GetPreferredSize(new Size(width, 0)).Height);
            Skip(_actions.Height + LogicalToDeviceUnits(4));
            Finish();
        }
    }
}
