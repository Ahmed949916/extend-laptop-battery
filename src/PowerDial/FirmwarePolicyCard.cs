using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PowerDial
{
    internal sealed class FirmwarePolicyCard : Card
    {
        readonly Label status;
        readonly Picker policies = new Picker();
        readonly NumericUpDown start = new NumericUpDown { Minimum = 50, Maximum = 95, Value = 50 };
        readonly NumericUpDown stop = new NumericUpDown { Minimum = 55, Maximum = 100, Value = 70 };
        readonly Label range;
        readonly PillButton apply = new PillButton(), refresh = new PillButton();
        readonly bool elevated;
        FirmwareChargePolicy provider;
        string current;
        bool busy, probed;

        internal FirmwarePolicyCard(bool elevated, Action elevate, Action reminders)
        {
            this.elevated = elevated;
            Width = 648; Height = 270;
            AccessibleName = "Battery charging capabilities";
            AddLabel("Battery charge limit", 16, 20, Theme.Head);
            status = AddLabel("Checking firmware support…", 53, 73, Theme.Body);
            policies.SetBounds(16, 132, 315, 30);
            policies.AccessibleName = "Firmware charging policy";
            policies.SelectedIndexChanged += (s, e) => UpdateActions();
            Controls.Add(policies);
            range = AddLabel("Start %                 Stop %", 170, 22, Theme.Small);
            start.SetBounds(16, 193, 82, 24); stop.SetBounds(126, 193, 82, 24);
            start.AccessibleName = "Resume charging at percentage"; stop.AccessibleName = "Stop charging at percentage";
            start.ValueChanged += (s, e) => UpdateActions(); stop.ValueChanged += (s, e) => UpdateActions();
            Controls.Add(start); Controls.Add(stop);
            Button(apply, elevated ? "Apply policy" : "Run as administrator", 16, 180);
            apply.Primary = true;
            apply.Click += async (s, e) => { if (NeedsAdmin) elevate(); else await LoadPolicy(true); };
            Button(refresh, "Check again", 206, 132);
            refresh.Click += async (s, e) => await LoadPolicy(false);
            var alerts = new PillButton();
            Button(alerts, "Charge reminders", 348, 168);
            alerts.Click += (s, e) => reminders();
            UpdateActions();
            VisibleChanged += async (s, e) => {
                if (Visible && !probed && IsHandleCreated) await LoadPolicy(false);
            };
            HandleCreated += async (s, e) => { if (!probed && Visible) await LoadPolicy(false); };
        }

        Label AddLabel(string text, int top, int height, Font font)
        {
            var label = new Label { Text = text, Font = font, ForeColor = Theme.Text, BackColor = Theme.Panel,
                Location = new Point(16, top), Size = new Size(Width - 32, height), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            Controls.Add(label);
            return label;
        }

        void Button(PillButton button, string text, int x, int width)
        {
            button.Text = text; button.SetBounds(x, 226, width, 32); Controls.Add(button);
        }

        string Selected => provider?.HasCustomRange == true && policies.SelectedText == "Custom"
            ? FormattableString.Invariant($"Custom:{start.Value}-{stop.Value}") : policies.SelectedText;

        bool NeedsAdmin => !elevated && (provider?.RequiresAdmin ?? probeFailed);

        void UpdateActions()
        {
            bool custom = provider?.HasCustomRange == true && policies.SelectedText == "Custom";
            range.Visible = start.Visible = stop.Visible = custom;
            policies.Visible = provider != null;
            start.Enabled = stop.Enabled = policies.Enabled = refresh.Enabled = !busy;
            apply.Visible = provider != null || !elevated && probeFailed;
            apply.Text = NeedsAdmin ? "Run as administrator" : "Apply policy";
            apply.Enabled = !busy && (NeedsAdmin || (Selected != null && (!custom || stop.Value - start.Value >= provider.MinimumGap)
                && !string.Equals(Selected, current, StringComparison.OrdinalIgnoreCase)));
        }

        bool probeFailed;

        async Task LoadPolicy(bool write)
        {
            if (busy) return;
            probed = busy = true;
            string requested = Selected, expected = current;
            var detected = provider;
            bool attempted = false;
            string manufacturer = Machine.Manufacturer ?? "";
            status.Text = write ? "Applying firmware policy…" : "Reading charging capabilities…";
            UpdateActions();
            try
            {
                string value = await Task.Run(() => {
                    if (!write) detected = FirmwareChargePolicy.Detect(manufacturer);
                    if (detected == null) return null;
                    string read = detected.Read();
                    if (!write) return read;
                    if (!string.Equals(read, expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Another app changed the policy. Check again before applying.");
                    attempted = true;
                    detected.Write(requested);
                    return detected.Read();
                });
                if (IsDisposed) return;
                provider = detected; current = value; probeFailed = false;
                policies.SelectedIndex = -1;
                policies.Items.Clear();
                if (provider == null)
                    status.Text = "PowerDial found no supported charge-limit or plugged-in discharge control. Use charge reminders to get notified when to unplug.";
                else
                {
                    foreach (string choice in provider.Choices) policies.Items.Add(choice);
                    start.Minimum = provider.MinimumStart;
                    start.Maximum = 100 - provider.MinimumGap;
                    stop.Minimum = provider.MinimumStart + provider.MinimumGap;
                    var limits = FirmwareChargePolicy.ParseRange(current, provider.MinimumStart, provider.MinimumGap);
                    if (limits.HasValue) { start.Value = limits.Value.Start; stop.Value = limits.Value.Stop; }
                    string selection = limits.HasValue ? "Custom" : current;
                    policies.SelectedIndex = Array.FindIndex(provider.Choices, c => c.Equals(selection, StringComparison.OrdinalIgnoreCase));
                    string detail = provider.HasCustomRange ? $"Resume and stop thresholds must differ by at least {provider.MinimumGap}%." :
                        "The Maximize health preset limits capacity to 80%. A restart may be required.";
                    status.Text = (write && !current.Equals(requested, StringComparison.OrdinalIgnoreCase) ? "Change unconfirmed. " : "")
                        + "Firmware policy: " + current + ". " + detail + "\nPlugged-in discharge is unavailable in PowerDial on this device.";
                }
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                provider = null; current = null;
                probeFailed = detected?.RequiresAdmin == true || ex is UnauthorizedAccessException ||
                    ex is System.Management.ManagementException { ErrorCode: System.Management.ManagementStatus.AccessDenied };
                status.Text = (attempted ? "Change unconfirmed. " : "Charge policy unavailable. ") + ex.Message +
                    " Check again or use charge reminders. Plugged-in discharge is unavailable.";
                status.AccessibleDescription = status.Text;
            }
            finally { busy = false; if (!IsDisposed) UpdateActions(); }
        }
    }
}
