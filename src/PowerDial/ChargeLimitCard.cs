using System;
using System.Drawing;
using System.Windows.Forms;

namespace PowerDial
{
    internal sealed class ChargeLimitCard : Card
    {
        internal readonly PillButton Toggle = new(), Discharge = new(), Apply;

        /// <summary>
        /// The one way forward while PowerDial runs without administrator rights. HP's
        /// charge control refuses an unelevated caller, so until then nothing on this card
        /// can take effect - the controls are locked and this is the only button.
        /// </summary>
        internal readonly PillButton Admin = new PillButton();
        internal readonly Label Status;
        internal readonly Slider Resume, Pause;
        internal readonly ThemedCheckBox Cycling;
        readonly InfoDot _info;
        readonly Config _config;
        bool _showStop;
        readonly Panel _range = new Panel { BackColor = Theme.Panel };
        readonly Label _title, _charge, _resumeLabel, _pauseLabel;
        readonly Panel _adminNotice = new Panel { BackColor = Theme.Inset, Visible = false };
        readonly Label _adminText;
        bool _locked;
        int? _percent;

        internal ChargeLimitCard(Config config)
        {
            _config = config;
            Width = 648;
            AccessibleName = "Battery charge limit";
            _title = AddText("Battery charge limit", Theme.Head, Theme.Text);
            Status = AddText("", Theme.Body, Theme.Dim);
            _charge = AddText("—", Theme.Value, Theme.Save);

            _adminText = new Label { Font = Theme.Body, ForeColor = Theme.Text, BackColor = Theme.Inset, UseMnemonic = false };
            Admin.Text = "Run as administrator";
            Admin.Primary = true;
            Admin.AccessibleName = "Run PowerDial as administrator to use the charge limit";
            _adminNotice.Controls.Add(_adminText);
            _adminNotice.Controls.Add(Admin);
            Controls.Add(_adminNotice);

            _range.Paint += DrawChargeRange;
            _range.SizeChanged += (s, e) => _range.Invalidate();
            Controls.Add(_range);
            Toggle.Primary = true;
            Toggle.Text = "Enable charge limit";
            Controls.Add(Toggle);
            Discharge.Text = "Stop discharging";
            Discharge.Visible = false;
            Controls.Add(Discharge);
            // Overview used to carry a compact second copy of this card, with its own
            // toggle. It is one line in the Overview summary now, so there is one card.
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
            Status.TextChanged += (s, e) => Arrange();
            SizeChanged += (s, e) => Arrange();
            Arrange();
        }

        /// <summary>
        /// Lock the card while PowerDial cannot reach the charge control, and say why.
        ///
        /// Before this, only the toggle's label changed: the checkbox, both sliders and
        /// Apply stayed live and saved a choice that nothing was enforcing, which read as
        /// a limit being held. Locked, the notice names the one thing that will help and
        /// carries the only button that does it.
        /// </summary>
        internal void ShowNeedsAdmin(bool needed, bool limitOn)
        {
            string text = limitOn
                ? $"Your {(Cycling.Checked ? Resume.Value + "%–" : "")}{Pause.Value}% limit is saved but not being held. " +
                  "HP's charge control only answers an app running as administrator."
                : "Changing the charge limit needs administrator access. PowerDial restarts " +
                  "as administrator and keeps your settings.";
            if (needed == _locked && text == _adminText.Text) return;
            _locked = needed;
            _adminText.Text = text;
            _adminNotice.Visible = needed;
            Toggle.Visible = !needed;
            Cycling.Enabled = !needed;
            Pause.Enabled = !needed;
            UpdatePending();
            Arrange();
        }

        internal void UpdatePending()
        {
            bool resumeOn = Cycling.Checked && !_locked;
            Resume.Enabled = resumeOn;
            Resume.Accent = resumeOn ? Theme.Save : Theme.Mute;
            Resume.Invalidate();
            _resumeLabel.ForeColor = resumeOn ? Theme.Text : Theme.Mute;
            Pause.Accent = _locked ? Theme.Mute : Theme.Save;
            Pause.Invalidate();
            _pauseLabel.ForeColor = _locked ? Theme.Mute : Theme.Text;
            Cycling.Text = $"Enable continuous charge cycling ({Resume.Value}% – {Pause.Value}%)";
            _info.Body = $"When checked, your laptop will automatically discharge down to your minimum threshold (e.g., {Resume.Value}%) and recharge back to your maximum limit (e.g., {Pause.Value}%) on a continuous loop while plugged in. When unchecked, the battery will discharge once to your maximum limit ({Pause.Value}%) and hold steady at that single percentage.";
            Apply.Enabled = !_locked && (Resume.Value != _config.ResumeChargePercent ||
                Pause.Value != _config.PauseChargePercent || Cycling.Checked != _config.ContinuousChargeCycling);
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
            if (_locked)
            {
                // Text on the left, the button on the right; the text wraps rather than
                // pushing the button off a narrow card, and drops below it when too narrow.
                int inner = Scale(12), buttonW = Scale(196), buttonH = Scale(36);
                bool side = width >= Scale(460);
                int textW = side ? width - 2 * inner - buttonW - inner : width - 2 * inner;
                int textH = Math.Max(_adminText.Font.Height, _adminText.GetPreferredSize(new Size(textW, 0)).Height);
                int boxH;
                if (side)
                {
                    boxH = Math.Max(textH, buttonH) + 2 * inner;
                    _adminText.SetBounds(inner, (boxH - textH) / 2, textW, textH);
                    Admin.SetBounds(width - inner - buttonW, (boxH - buttonH) / 2, buttonW, buttonH);
                }
                else
                {
                    _adminText.SetBounds(inner, inner, textW, textH);
                    Admin.SetBounds(inner, _adminText.Bottom + Scale(8), Math.Min(buttonW, textW), buttonH);
                    boxH = Admin.Bottom + inner;
                }
                _adminNotice.SetBounds(pad, y, width, boxH);
                y = _adminNotice.Bottom + Scale(14);
            }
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
            // The actions sit on the right edge, in reading order, as they do on the other
            // cards; a row that will not fit wraps, and each row is right-aligned on its own.
            var buttons = new System.Collections.Generic.List<(PillButton Button, int Width)>();
            buttons.Add((Apply, Math.Min(width, Scale(130))));
            if (!_locked) buttons.Add((Toggle, Math.Min(width, Scale(184))));
            if (_showStop) buttons.Add((Discharge, Math.Min(width, Scale(155))));
            int spacing = Scale(8), first = 0;
            while (first < buttons.Count)
            {
                int last = first, rowW = buttons[first].Width;
                while (last + 1 < buttons.Count && rowW + spacing + buttons[last + 1].Width <= width)
                    rowW += spacing + buttons[++last].Width;
                int x = pad + width - rowW;
                for (int i = first; i <= last; i++)
                {
                    buttons[i].Button.SetBounds(x, y, buttons[i].Width, Scale(36));
                    x += buttons[i].Width + spacing;
                }
                first = last + 1;
                if (first < buttons.Count) y += Scale(44);
            }
            Height = y + Scale(36) + pad;
        }

        internal void ShowStop(bool active)
        {
            if (_showStop == active) return;
            _showStop = active;
            Discharge.Visible = active;
            Arrange();
        }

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
