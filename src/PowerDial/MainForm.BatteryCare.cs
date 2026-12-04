using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PowerDial
{
    public sealed partial class MainForm
    {
        ChargeLevelsCard _levelsCard;      // Battery use: time spent low, high and between
        CapacityTrendCard _trendCard;      // Battery health: capacity over 90 days
        CareRoutineCard _routineCard;      // Battery health: what to do about it
        ChargeLimitCard _chargeLimit;      // Settings, and only on HP OMEN firmware that has one
        FirmwarePolicyCard _firmwarePolicy;
        Timer _chargeLimitPoll;
        string _lastChargeLimitIssue;
        string _chargeLimitStatus = "";    // the last status line, for the Overview summary
        bool _chargeLimitIssue;
        bool _dischargingToLimit, _supportsPluggedDischarge;
        long _nextDischargeProbe;
        bool? _elevatedLaunchWanted;       // last state SyncElevatedLaunch acted on
        long _dischargeAcDeadline;
        const int ChargeLimitPollMs = 5000;
        const int PowerBroadcast = 0x0218, PowerSuspend = 0x0004, PowerStatusChanged = 0x000A, ResumeAutomatic = 0x0012;
        const uint Continuous = 0x80000000, SystemRequired = 0x00000001;
        int _careVersion = -1;
        long _careMinute = -1;
        ChargeExposure _careExposure = new ChargeExposure();
        CapacityTrend _careTrend = new CapacityTrend();

        void BuildBatteryCare()
        {
            _levelsCard = new ChargeLevelsCard { Width = W, Margin = new Padding(0, 0, 0, 10) };
            _trendCard = new CapacityTrendCard { Width = W, Margin = new Padding(0, 0, 0, 10) };
            _routineCard = new CareRoutineCard { Width = W, Margin = new Padding(0, 0, 0, 10) };
            _routineCard.ChargingHelp.Click += (s, e) => OpenCareSource(BatteryCare.ChargingUrl);
            _routineCard.Evidence.Click += (s, e) => OpenCareSource(BatteryCare.CareUrl);
            _root.Controls.Add(Place("charge", _levelsCard));
            _root.Controls.Add(Place("health", _trendCard));
            _root.Controls.Add(Place("health", _routineCard));

            if (OmenChargeControl.IsSupported())
            {
                // A setting that writes to the machine, so it lives with the other settings.
                // Overview says in one line whether it is being held, and links here.
                _chargeLimit = new ChargeLimitCard(Config.Current) { Width = W, Margin = new Padding(0, 0, 0, 12) };
                _root.Controls.Add(Place("advanced", _chargeLimit));
                _chargeLimit.Apply.Click += (s, e) => { if (SaveChargeRange()) UpdateChargeLimit(); };
                _chargeLimit.Toggle.Click += (s, e) => ToggleChargeLimit();
                _chargeLimit.Admin.Click += (s, e) => RelaunchElevated();
                _chargeLimit.Discharge.Click += (s, e) => RequestDischargeStop();
                _chargeLimitPoll = new Timer { Interval = ChargeLimitPollMs };
                _chargeLimitPoll.Tick += (s, e) =>
                {
                    _chargeLimitPoll.Interval = ChargeLimitPollMs;
                    UpdateChargeLimit();
                };
            }
            else if (Machine.HasBattery)
            {
                _firmwarePolicy = new FirmwarePolicyCard(_elevated, RelaunchElevated, () => {
                    _root.ScrollControlIntoView(_alertsCard);
                    _alertsCard.Charge.Focus();
                }) { Width = W, Margin = new Padding(0, 0, 0, 12) };
                _root.Controls.Add(Place("advanced", _firmwarePolicy));
            }
        }

        bool SaveChargeRange()
        {
            var config = Config.Current;
            int resume = config.ResumeChargePercent, pause = config.PauseChargePercent;
            bool cycling = config.ContinuousChargeCycling, stopped = config.ChargeDischargeStopped;
            if (resume == _chargeLimit.Resume.Value && pause == _chargeLimit.Pause.Value && cycling == _chargeLimit.Cycling.Checked) return true;
            config.ResumeChargePercent = _chargeLimit.Resume.Value;
            config.PauseChargePercent = _chargeLimit.Pause.Value;
            config.ContinuousChargeCycling = _chargeLimit.Cycling.Checked;
            config.ChargeDischargeStopped = false;
            if (!Config.TrySave())
            {
                config.ResumeChargePercent = resume;
                config.PauseChargePercent = pause;
                config.ContinuousChargeCycling = cycling;
                config.ChargeDischargeStopped = stopped;
                SetChargeLimitStatus("Could not save the selected limits.", issue: true);
                return false;
            }
            _chargeLimit.UpdatePending();
            return true;
        }

        void ToggleChargeLimit()
        {
            var config = Config.Current;
            if (!_elevated && OmenChargeControl.NeedsControl(config))
            {
                RelaunchElevated();
                return;
            }
            bool stopped = config.ChargeDischargeStopped;
            config.ChargeDischargeStopped = false;
            config.OmenChargeLimitEnabled = !config.OmenChargeLimitEnabled;
            if (!Config.TrySave())
            {
                config.OmenChargeLimitEnabled = !config.OmenChargeLimitEnabled;
                config.ChargeDischargeStopped = stopped;
                SetChargeLimitStatus("Could not save the charge limit setting.", issue: true);
                return;
            }
            UpdateChargeLimit();
            if (!_elevated) RelaunchElevated();
        }

        bool ReleaseChargeLimit() => ReleaseChargeLimit(BatteryMonitor.ReadChargeStatus().OnAc);

        bool ReleaseChargeLimit(bool onAc)
        {
            var config = Config.Current;
            if (!config.OmenPauseOwned && !config.OmenDischargeOwned) return true;
            try
            {
                if (_chargeLimit == null || !_elevated)
                    throw new InvalidOperationException("Run PowerDial as administrator to restore charging.");
                if (config.OmenDischargeOwned)
                {
                    StopDischarge(config, hold: false);
                    return true;
                }
                if (!onAc) throw new InvalidOperationException("Reconnect AC to restore charging.");
                OmenChargeControl.Release(config, OmenChargeControl.ReadMode, OmenChargeControl.SetPaused, Config.TrySave);
                return true;
            }
            catch (Exception ex)
            {
                SetChargeLimitStatus("Charging recovery pending. " + ex.Message, issue: true);
                return false;
            }
        }

        void UpdateChargeLimit()
        {
            if (_chargeLimit == null || _quitting) return;
            var power = BatteryMonitor.ReadChargeStatus();
            _chargeLimit.ShowCharge(power.Percent);
            var config = Config.Current;
            if (_elevated && Environment.TickCount64 >= _nextDischargeProbe && !config.OmenDischargeOwned)
            {
                bool firstProbe = _nextDischargeProbe == 0;
                _nextDischargeProbe = Environment.TickCount64 + 60000;
                try { _supportsPluggedDischarge = OmenChargeControl.DetectPluggedInDischarge(); }
                catch (Exception ex)
                {
                    if (_supportsPluggedDischarge || firstProbe) Log("Plugged-in discharge probe: " + ex.Message);
                    _supportsPluggedDischarge = false;
                }
            }
            SyncElevatedLaunch(config);
            _chargeLimit.ShowNeedsAdmin(!_elevated, config.OmenChargeLimitEnabled);
            _chargeLimit.Cycling.Enabled = _elevated && _supportsPluggedDischarge;
            _chargeLimit.Toggle.Text = !_elevated && OmenChargeControl.NeedsControl(config) ? "Run as administrator" :
                config.OmenChargeLimitEnabled ? "Disable charge limit" : "Enable charge limit";
            if (_tray != null)
                _tray.Text = !_elevated && OmenChargeControl.NeedsControl(config)
                    ? "PowerDial - charge control needs administrator access" : "PowerDial";
            ShowDischargeStop(_dischargingToLimit);
            if (config.OmenDischargeOwned && _elevated)
            {
                UpdateDischarge(config, power.OnAc, power.Percent);
                return;
            }
            if (!config.OmenChargeLimitEnabled)
            {
                if (ReleaseChargeLimit(power.OnAc))
                    SetChargeLimitStatus(!_elevated ? "Charge limit off. Run as administrator to check plugged-in discharge." :
                        _supportsPluggedDischarge ? "Charge limit off. Plugged-in discharge is available." :
                        "Charge limit off. Plugged-in discharge could not be confirmed.");
                return;
            }
            if (!_elevated)
            {
                SetChargeLimitStatus("Charge limit needs administrator access.", issue: true);
                return;
            }
            if (!power.OnAc || !power.Percent.HasValue)
            {
                SetChargeLimitStatus("Charge limit waiting for AC power and a valid battery percentage.");
                return;
            }
            try
            {
                string status = OmenChargeControl.Enforce(config, power.Percent.Value, power.Charging,
                    OmenChargeControl.ReadMode, OmenChargeControl.SetPaused, Config.TrySave, out bool confirmedPause);
                if (!_supportsPluggedDischarge) status += " · Plugged-in discharge unavailable.";
                if (config.ChargeDischargeStopped) status += " · Discharge stopped. Re-enable the limit to restart.";
                SetChargeLimitStatus(status, issue: status.StartsWith("Waiting", StringComparison.Ordinal));
                if (_supportsPluggedDischarge && confirmedPause && OmenChargeControl.CanStartDischarge(config, power.OnAc, power.Percent))
                    StartDischarge(config);
            }
            catch (Exception ex) { SetChargeLimitStatus("Charge limit pending. " + ex.Message + " Charge reminders are available in Settings.", issue: true); }
        }

        /// <summary>
        /// While elevated, keep the no-prompt start (see <see cref="ElevatedLaunch"/>) in
        /// step with whether the charge limit needs holding: registered while it does, gone
        /// once it does not. Off the UI thread - it copies files and runs schtasks - and
        /// only when the wanted state changes, not on every poll.
        /// </summary>
        void SyncElevatedLaunch(Config config)
        {
            if (!_elevated) return;
            bool want = OmenChargeControl.NeedsControl(config);
            if (_elevatedLaunchWanted == want) return;
            _elevatedLaunchWanted = want;
            System.Threading.Tasks.Task.Run(() =>
            {
                string failure = null;
                if (want) failure = ElevatedLaunch.IsCurrent() ? null : ElevatedLaunch.Register();
                else if (ElevatedLaunch.Exists()) failure = ElevatedLaunch.Remove();
                else return;
                string line = failure == null
                    ? (want ? "PowerDial will start as administrator without asking again while the charge limit is on."
                            : "Charge limit off: PowerDial no longer starts as administrator by itself.")
                    : (want ? "Could not set up starting as administrator without asking: " + failure
                            : "Could not remove the start-as-administrator task: " + failure);
                try { BeginInvoke(new Action(() => { if (!_quitting) Log(line); })); } catch { }
            });
        }

        void ShowDischargeStop(bool active)
        {
            _chargeLimit.ShowStop(active);
        }

        void RequestDischargeStop()
        {
            var config = Config.Current;
            if (!_dischargingToLimit) return;
            config.ChargeDischargeStopped = true;
            if (!Config.TrySave())
            {
                Log("Could not persist the discharge stop for the next launch.");
            }
            _dischargingToLimit = false;
            UpdateChargeLimit();
        }

        void StartDischarge(Config config)
        {
            int target = OmenChargeControl.DischargeTarget(config);
            try
            {
                // This OMEN reports battery power during discharge. Keep the system
                // awake through the drawdown while allowing the display to turn off.
                if (SetThreadExecutionState(Continuous | SystemRequired) == 0)
                    throw new InvalidOperationException("Windows could not keep the laptop awake for the discharge.");
                _dischargeAcDeadline = Environment.TickCount64 + 60000;
                OmenChargeControl.StartDischarge(config, OmenChargeControl.ReadMode, OmenChargeControl.SetMode, Config.TrySave);
                _dischargingToLimit = true;
                Log($"Battery discharge to {target}% requested.");
                SetChargeLimitStatus($"Starting discharge to {target}%.");
                ShowDischargeStop(true);
            }
            catch (Exception ex)
            {
                AllowIdleSleep();
                config.ChargeDischargeStopped = true;
                Config.TrySave();
                SetChargeLimitStatus("Could not start battery discharge. " + ex.Message, issue: true);
            }
        }

        void UpdateDischarge(Config config, bool onAc, int? percent)
        {
            string issue = null;
            if (OmenChargeControl.ShouldContinueDischarge(config, _dischargingToLimit, percent))
            {
                try
                {
                    byte mode = OmenChargeControl.ReadMode();
                    if ((OmenChargeControl.IsDischarge(mode) && !onAc) ||
                        (onAc && Environment.TickCount64 < _dischargeAcDeadline))
                    {
                        int target = OmenChargeControl.DischargeTarget(config);
                        SetChargeLimitStatus(config.ContinuousChargeCycling
                            ? $"Cycling {target}%–{config.PauseChargePercent}% · Discharging to {target}%"
                            : $"Discharging to {target}%");
                        return;
                    }
                    issue = "HP firmware did not maintain battery discharge.";
                }
                catch (Exception ex) { issue = "Battery discharge interrupted. " + ex.Message; }
            }

            if (issue != null) { config.ChargeDischargeStopped = true; Config.TrySave(); }
            bool hold = config.OmenChargeLimitEnabled && (!percent.HasValue || percent >= config.PauseChargePercent);
            try
            {
                StopDischarge(config, hold);
                if (issue != null) Log(issue);
                string status = hold ? $"Charging paused at {percent}%." :
                    "Automatic charging restored.";
                Log("Battery discharge stopped. " + status);
                SetChargeLimitStatus(status);
            }
            catch (Exception ex)
            {
                SetChargeLimitStatus("Discharge recovery pending. " + ex.Message, issue: true);
            }
            ShowDischargeStop(false);
        }

        void StopDischarge(Config config, bool hold)
        {
            _dischargingToLimit = false;
            try { OmenChargeControl.StopDischarge(config, hold, OmenChargeControl.ReadMode, OmenChargeControl.SetMode, Config.TrySave); }
            finally { AllowIdleSleep(); }
        }

        void AllowIdleSleep()
        {
            if (SetThreadExecutionState(Continuous) == 0)
                Log("Windows could not clear the battery discharge wake request.");
        }

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint SetThreadExecutionState(uint flags);

        void SetChargeLimitStatus(string status, bool issue = false)
        {
            if (_chargeLimit != null) _chargeLimit.Status.Text = status;
            if (issue && _lastChargeLimitIssue != status) Log(status);
            _lastChargeLimitIssue = issue ? status : null;
            _chargeLimitStatus = status;
            _chargeLimitIssue = issue;
        }

        void StartChargeLimitChecks()
        {
            if (_chargeLimitPoll == null) return;
            _chargeLimitPoll.Interval = 200;
            _chargeLimitPoll.Start();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != PowerBroadcast || _chargeLimitPoll?.Enabled != true || _quitting) return;
            if (m.WParam == PowerSuspend && _elevated && Config.Current.OmenDischargeOwned)
            {
                _dischargingToLimit = false;
                var power = BatteryMonitor.ReadChargeStatus();
                UpdateDischarge(Config.Current, power.OnAc, power.Percent);
                return;
            }
            if (m.WParam == ResumeAutomatic) _dischargingToLimit = false;
            if (m.WParam == PowerStatusChanged || m.WParam == ResumeAutomatic) _chargeLimitPoll.Interval = 200;
        }

        void DisposeChargeLimitChecks()
        {
            _chargeLimitPoll?.Dispose();
            _chargeLimitPoll = null;
        }

        /// <summary>
        /// Fill the charge-levels card on Battery use and the two care cards on Battery
        /// health. One pass over the history serves all three, and only for the page that
        /// is showing - it is a full read of the recorded points.
        /// </summary>
        void RefreshBatteryCare()
        {
            if (_levelsCard == null || (_page != "charge" && _page != "health")) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (Machine.HasBattery)
            {
                var points = History.All();
                if (_careVersion != History.Version || _careMinute != now / 60)
                {
                    _careExposure = BatteryCare.Exposure(points, now);
                    _careTrend = BatteryCare.Trend(points, now);
                    _careVersion = History.Version;
                    _careMinute = now / 60;
                }
            }
            _levelsCard.UpdateData(Machine.HasBattery, _bat.StatusValid, _careExposure);
            _trendCard.UpdateData(Machine.HasBattery, _careTrend);
        }

        void OpenCareSource(string url)
        {
            try { using (Process process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { } }
            catch (Exception ex) { Log("Could not open battery-care source: " + ex.Message); }
        }

        void ExportBatteryCare()
        {
            using (SaveFileDialog dialog = new SaveFileDialog { Filter = "CSV files (*.csv)|*.csv", DefaultExt = "csv",
                FileName = "PowerDial-battery-health.csv", Title = "Export recorded battery health" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(dialog.FileName, BatteryCare.Csv(History.All()));
                    Log("Battery health CSV saved to " + dialog.FileName + ". Includes retained readings; blank capacity fields were not measured.");
                }
                catch (Exception ex) { Log("Battery health export failed: " + ex.Message); }
            }
        }
    }
}
