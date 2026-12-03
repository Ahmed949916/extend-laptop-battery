using System;
using System.Drawing;
using System.Windows.Forms;

namespace PowerDial
{
    internal sealed class ChargeLimitCard : Card
    {
        internal readonly PillButton Toggle = new(), Discharge = new(), Apply;
        internal readonly Label Status;
        internal readonly Slider Resume, Pause;
        internal readonly ThemedCheckBox Cycling;
        internal readonly PillButton Configure;
        readonly InfoDot _info;
        readonly Config _config;
        bool _showStop;
        readonly Panel _range = new Panel { BackColor = Theme.Panel };
        readonly Label _title, _charge, _resumeLabel, _pauseLabel;
        int? _percent;

        internal ChargeLimitCard(Config config, bool compact = false)
        {
            _config = config;
            Width = 648;
            AccessibleName = "Battery charge limit";
            _title = AddText("Battery charge limit", Theme.Head, Theme.Text);
            Status = AddText("", Theme.Body, Theme.Dim);
            _charge = AddText("—", Theme.Value, Theme.Save);
            _range.Paint += DrawChargeRange;
            _range.SizeChanged += (s, e) => _range.Invalidate();
            Controls.Add(_range);
            Toggle.Primary = true;
            Toggle.Text = "Enable charge limit";
            Controls.Add(Toggle);
            Discharge.Text = "Stop discharging";
            Discharge.Visible = false;
            Controls.Add(Discharge);
            if (compact)
            {
                Configure = new PillButton { Text = "Configure", AccessibleName = "Configure battery settings" };
                Controls.Add(Configure);
            }
            else
            {
                Cycling = new ThemedCheckBox { Checked = config.ContinuousChargeCycling, Font = Theme.Body, ForeColor = Theme.Text, BackColor = Theme.Panel };
                _info = new InfoDot { Heading = "Continuous charge cycling", AccessibleName = "About continuous charge cycling" };
                Controls.Add(Cycling);
                Controls.Add(_info);
                _resumeLabel = AddText("", Theme.Body, Theme.Text);
                Resume = AddSlider("Resume charging at (Min)", config.ResumeChargePercent, _resumeLabel);
                _pauseLabel = AddText("", Theme.Body, Theme.Text);
                Pause = AddSlider("Pause charging at (Max)", config.PauseChargePercent, _pauseLabel);
                Apply = new PillButton { Text = "Apply limits" };
                Controls.Add(Apply);
                Apply.Enabled = false;
                Resume.ValueChanged += (s, e) =>
                {
                    Resume.Value = Math.Min(Resume.Value, Pause.Value - 1);
                    UpdatePending();
                };
                Pause.ValueChanged += (s, e) =>
                {
                    if (Cycling.Checked) Pause.Value = Math.Max(Pause.Value, Resume.Value + 1);
                    else if (Pause.Value <= Resume.Value)
                    {
                        Pause.Value = Math.Max(2, Pause.Value);
                        Resume.Value = Pause.Value - 1;
                    }
                    UpdatePending();
                };
                Cycling.CheckedChanged += (s, e) => UpdatePending();
                UpdatePending();
            }
            Status.TextChanged += (s, e) => Arrange();
            SizeChanged += (s, e) => Arrange();
            Arrange();
        }

        internal void UpdatePending()
        {
            Resume.Enabled = Cycling.Checked;
            Resume.Accent = Cycling.Checked ? Theme.Save : Theme.Mute;
            Resume.Invalidate();
            _resumeLabel.ForeColor = Cycling.Checked ? Theme.Text : Theme.Mute;
            Cycling.Text = $"Enable continuous charge cycling ({Resume.Value}% – {Pause.Value}%)";
            _info.Body = $"When checked, your laptop will automatically discharge down to your minimum threshold (e.g., {Resume.Value}%) and recharge back to your maximum limit (e.g., {Pause.Value}%) on a continuous loop while plugged in. When unchecked, the battery will discharge once to your maximum limit ({Pause.Value}%) and hold steady at that single percentage.";
            Apply.Enabled = Resume.Value != _config.ResumeChargePercent || Pause.Value != _config.PauseChargePercent ||
                Cycling.Checked != _config.ContinuousChargeCycling;
            Apply.Primary = Apply.Enabled;
            Apply.Invalidate();
            _range.Invalidate();
        }

        internal void ShowCharge(int? percent)
        {
            if (percent == _percent) return;
            _percent = percent;
            _charge.Text = percent.HasValue ? $"{percent}%" : "—";
            _range.Invalidate();
        }

        void DrawChargeRange(object sender, PaintEventArgs e)
        {
            int max = Pause?.Value ?? _config.PauseChargePercent;
            bool cycling = Cycling?.Checked ?? _config.ContinuousChargeCycling;
            int min = cycling ? Resume?.Value ?? _config.ResumeChargePercent : 0;
            int inset = Math.Max(3, _range.Height / 3);
            int span = Math.Max(0, _range.Width - 2 * inset);
            int At(int pct) => inset + (int)Math.Round(span * pct / 100.0);
            using var marker = new SolidBrush(Theme.Text);
            int y = _range.Height / 3;
            Theme.Quality(e.Graphics);
            Theme.FillRound(e.Graphics, new Rectangle(inset, y, span, y), y / 2, Theme.Data);
            int bandWidth = Math.Max(3, At(max) - At(min));
            Theme.FillRound(e.Graphics, new Rectangle(At(min), y, bandWidth, y), Math.Min(y, bandWidth) / 2, Theme.Save);
            if (_percent.HasValue)
                e.Graphics.FillEllipse(marker, At(_percent.Value) - inset, (_range.Height - 2 * inset) / 2, 2 * inset, 2 * inset);
        }

        void Arrange()
        {
            int Scale(int value) => LogicalToDeviceUnits(value);
            int pad = Scale(18), gap = Scale(20);
            int width = Math.Max(1, Width - 2 * pad);
            int y = pad;
            int PlaceLabel(Label label, int left, int top, int available)
            {
                int height = Math.Max(label.Font.Height, label.GetPreferredSize(new Size(available, 0)).Height);
                label.SetBounds(left, top, available, height);
                return label.Bottom;
            }
            int PlaceSlider(Label label, Slider slider, int left, int top, int available)
            {
                int bottom = PlaceLabel(label, left, top, available);
                slider.SetBounds(left, bottom, available, Scale(32));
                return slider.Bottom;
            }

            int chargeWidth = Math.Min(width / 3, Scale(78));
            _charge.TextAlign = ContentAlignment.MiddleRight;
            y = Math.Max(PlaceLabel(_title, pad, y, width-chargeWidth), PlaceLabel(_charge, pad+width-chargeWidth, y, chargeWidth)) + Scale(4);
            y = PlaceLabel(Status, pad, y, width) + Scale(12);
            _range.SetBounds(pad, y, width, Scale(14));
            y = _range.Bottom + Scale(14);
            if (Cycling != null)
            {
                int infoSize = Scale(24);
                Cycling.SetBounds(pad, y, Math.Min(width-infoSize, Scale(355)), Scale(40));
                _info.SetBounds(Cycling.Right, y + Scale(8), infoSize, infoSize);
                y = Cycling.Bottom + Scale(10);
                if (width >= Scale(500))
                {
                    int half = (width - gap) / 2;
                    y = Math.Max(PlaceSlider(_resumeLabel, Resume, pad, y, half),
                        PlaceSlider(_pauseLabel, Pause, pad + half + gap, y, width - half - gap));
                }
                else
                {
                    y = PlaceSlider(_resumeLabel, Resume, pad, y, width) + Scale(4);
                    y = PlaceSlider(_pauseLabel, Pause, pad, y, width);
                }
                y += Scale(10);
            }
            int left = pad;
            void Button(PillButton button, int preferredWidth)
            {
                int w = Math.Min(width, Scale(preferredWidth));
                if (left > pad && left + w > pad + width) { left = pad; y += Scale(44); }
                button.SetBounds(left, y, w, Scale(36));
                left = button.Right + Scale(8);
            }
            if (Configure == null) Button(Apply, 130);
            Button(Toggle, 184);
            if (_showStop) Button(Discharge, 155);
            if (Configure != null) Button(Configure, 110);
            Height = y + Scale(36) + pad;
        }

        internal void ShowStop(bool active)
        {
            if (_showStop == active) return;
            _showStop = active;
            Discharge.Visible = active;
            Arrange();
        }

        internal void RefreshRange() => _range.Invalidate();

        Label AddText(string text, Font font, Color color)
        {
            var label = new Label { Text = text, Font = font, ForeColor = color, BackColor = Theme.Panel, UseMnemonic = false };
            Controls.Add(label);
            return label;
        }

        Slider AddSlider(string name, int value, Label label)
        {
            var slider = new Slider { AccessibleName = name + " percentage", Minimum = 1, Maximum = 100, Value = value };
            Controls.Add(slider);
            label.Text = $"{name} {value}%";
            slider.ValueChanged += (s, e) => label.Text = $"{name} {slider.Value}%";
            return slider;
        }

    }
}
