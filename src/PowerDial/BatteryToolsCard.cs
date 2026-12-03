using System;
using System.Drawing;
using System.Windows.Forms;

namespace PowerDial
{
    /// <summary>
    /// The shared shape of the alerts card and the automation card: rows of a checkbox and
    /// a percentage picker, a note, buttons and a status line, all on one panel colour.
    ///
    /// They were one card. They are two now because they answer different questions on
    /// different pages - alerts tell you something and change nothing, so they sit with
    /// the other settings; automation switches the power mode, so it sits with the modes.
    /// </summary>
    internal abstract class BatteryOptionsCard : Card
    {
        internal readonly Label Status = new Label();
        internal event EventHandler OptionsChanged;

        protected BatteryOptionsCard() { Width = 648; }

        /// <summary>Copy this card's controls into the options. Each card writes only the
        /// fields it owns, so the two cannot overwrite each other.</summary>
        internal abstract void ReadInto(BatteryToolsOptions options);

        protected void Changed(object sender, EventArgs e) { if (OptionsChanged != null) OptionsChanged(this, EventArgs.Empty); }

        protected void AddText(string text, int x, int y, Font font, int height, int width = 608)
        {
            Label label = new Label { Text = text, Location = new Point(x, y), Size = new Size(width, height),
                Font = font, ForeColor = Theme.Text, BackColor = Theme.Panel,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | (width == 608 ? AnchorStyles.Right : AnchorStyles.None) };
            Controls.Add(label);
        }

        protected void Check(CheckBox box, string text, int y, bool value)
        {
            box.SetBounds(20, y, 305, 30); box.Text = text; box.Checked = value;
            box.Font = Theme.Body; box.ForeColor = Theme.Text; box.BackColor = Theme.Panel;
            box.CheckedChanged += Changed;
            Controls.Add(box);
        }

        protected void Percent(Picker picker, int min, int max, int value, int y, string name)
        {
            for (int p = min; p <= max; p++) picker.Items.Add(p + "%");
            picker.SetBounds(335, y, 150, 32); picker.SelectedIndex = value - min;
            picker.AccessibleName = name;
            picker.SelectedIndexChanged += Changed;
            Controls.Add(picker);
        }

        protected void Button(PillButton button, string text, int x, int y, int width)
        {
            button.Text = text; button.SetBounds(x, y, width, 34);
            button.BackColor = Theme.Panel; Controls.Add(button);
        }

        protected void AddStatus(int y)
        {
            Status.SetBounds(20, y, 600, 60);
            Status.Font = Theme.Small; Status.ForeColor = Theme.Dim;
            Status.BackColor = Theme.Panel;
            Status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(Status);
            Height = y + 76;
        }
    }

    /// <summary>Reminders about the battery. Nothing here writes to the machine.</summary>
    internal sealed class AlertsCard : BatteryOptionsCard
    {
        internal readonly CheckBox Low = new ThemedCheckBox(), Charge = new ThemedCheckBox(), Drain = new ThemedCheckBox();
        internal readonly Picker LowAt = new Picker(), ChargeAt = new Picker();
        internal readonly PillButton Snooze = new PillButton();

        internal AlertsCard(BatteryToolsOptions options)
        {
            AccessibleName = "Battery alerts";
            AddText("Battery alerts", 20, 16, Theme.Section, 32);
            Check(Low, "Low-battery reminder", 62, options.LowAlert);
            Percent(LowAt, 5, 50, options.LowPercent, 60, "Low-battery percentage");
            Check(Charge, "Charge-target reminder", 106, options.ChargeAlert);
            Percent(ChargeAt, 50, 100, options.ChargePercent, 104, "Charge target percentage");
            Check(Drain, "Warn about sustained high drain", 150, options.DrainAlert);
            AddText("High drain: five minutes above your prior measured usage, with a 30-minute cooldown. " +
                    "Needs 20 battery records. Charge reminders do not stop charging.", 20, 191, Theme.Small, 48);
            Button(Snooze, "Snooze alerts 1h", 20, 245, 170);
            Snooze.Icon = ButtonIcon.Clock;
            AddStatus(293);
        }

        internal override void ReadInto(BatteryToolsOptions options)
        {
            options.LowAlert = Low.Checked; options.ChargeAlert = Charge.Checked; options.DrainAlert = Drain.Checked;
            options.LowPercent = 5 + LowAt.SelectedIndex; options.ChargePercent = 50 + ChargeAt.SelectedIndex;
            options.Normalise();
        }
    }

    /// <summary>Switch to a power mode on its own when the battery runs low.</summary>
    internal sealed class AutomationCard : BatteryOptionsCard
    {
        internal readonly CheckBox Auto = new ThemedCheckBox();
        internal readonly Picker AutoAt = new Picker(), Mode = new Picker();
        internal readonly PillButton Pause = new PillButton(), Resume = new PillButton(), Undo = new PillButton();

        internal AutomationCard(BatteryToolsOptions options)
        {
            AccessibleName = "Switch mode at low battery";
            AddText("Switch mode at low battery", 20, 16, Theme.Section, 30);
            Check(Auto, "Automatically switch on battery", 59, options.AutoEnabled);
            Percent(AutoAt, 5, 50, options.AutoPercent, 57, "Automation battery percentage");
            AddText("Apply this mode", 20, 109, Theme.Body, 30, 290);
            Mode.SetBounds(335, 101, 270, 32);
            Mode.Items.Add("Max battery"); Mode.Items.Add("Battery saver"); Mode.Items.Add("Balanced");
            Mode.SelectedIndex = options.AutoMode - 1;
            Mode.AccessibleName = "Automatic power mode";
            Mode.SelectedIndexChanged += Changed;
            Controls.Add(Mode);
            AddText("Runs once at or below the threshold. Manual changes pause it for one hour. " +
                    "Only battery settings change; the chosen mode stays until you change or undo it.", 20, 147, Theme.Small, 48);
            Button(Pause, "Pause 1h", 20, 209, 116);
            Button(Resume, "Resume / retry", 146, 209, 150);
            Button(Undo, "Undo automatic change", 306, 209, 230);
            Pause.Icon = ButtonIcon.Pause;
            Resume.Icon = ButtonIcon.Play;
            Undo.Icon = ButtonIcon.Undo;
            AddStatus(257);
        }

        internal override void ReadInto(BatteryToolsOptions options)
        {
            options.AutoEnabled = Auto.Checked;
            options.AutoPercent = 5 + AutoAt.SelectedIndex; options.AutoMode = Mode.SelectedIndex + 1;
            options.Normalise();
        }
    }
}
