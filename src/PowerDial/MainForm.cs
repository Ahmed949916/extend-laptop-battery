using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PowerDial
{
    public sealed partial class MainForm : Form
    {
        // Everything is laid out once at this width, then stretched to the window by
        // Relayout. Building at a fixed width keeps the arithmetic in one place; the
        // stretching is carried by Anchor on the children that should grow.
        const int W = 648;          // design width of the content column
        const int WMax = 1240;      // past this a chart is wider, not clearer
        const int Chrome = 14;      // gutter either side of the column
        const int Rail = 240;       // the sidebar, which every other measurement sits beside
        const int SideCol = 340;    // x of the plugged-in column in a settings row

        sealed class Row
        {
            public Knob Knob;
            public Card Host;
            public Slider Slider;
            public Picker Combo;
            public Label Value;
            public Label Status;     // the battery side
            public Label Status2;    // the plugged-in side
        }

        readonly BatteryMonitor _bat = new BatteryMonitor();
        readonly List<Row> _rows = new List<Row>();
        readonly Timer _poll = new Timer();
        readonly Timer _commit = new Timer();
        readonly Timer _tick = new Timer();   // 1 s, only to move the measuring countdown

        Row _pendingRow;
        int _pendingValue;

        SteadyPanel _root;
        Panel _chrome;              // header + watts strip + section bar, pinned above the scroll
        Card _wattsStrip;           // "Where your watts go", pinned so it never scrolls away
        SavingCard _cardSaving;     // Insights: what the last change was actually worth
        ModeCostCard _cardModeCost; // Insights: what each mode has cost, measured
        ComparisonFilterCard _comparisonFilter;
        bool _similarSessions;
        Card _cardHealth;           // Battery health, its own page

        Label _healthPct;           // the headline percentage
        StatusCard _cardStatus;     // Overview: the battery, stated once
        AdviceCard _cardAdvice;     // Overview: the one thing worth doing
        OverviewSummaryCard _cardSummary;     // Overview: one line per other page, with the way there
        OverviewSummaryCard.Line _sumMode, _sumLimit, _sumResult, _sumApps;
        string _resultLine = "";              // the summary's result, from all recorded use
        OriginalCompareCard _cardVsOriginal;  // Results: the settings you started with, against now
        Panel _rangeRow;            // Battery use: one range control over both charts
        Panel _exportBox;           // Troubleshooting: the recorded history, as a file
        PageTitle _pageTitle;       // the name of the section on screen
        readonly List<ModeCard> _modeCards = new List<ModeCard>();
        Panel _profileRow;          // the old row of four identical buttons, now retired
        Panel _bottomPad;           // the floor under the last card, on every page
        Suggestion _adviceFix;      // what the Overview primary button acts on, if anything

        NavRail _nav;               // the sidebar - the app's one navigation model
        Picker _compactNav;
        // Grouped by the question being asked. "See" pages only read; "Change" pages are
        // where anything writes to the machine. Overview and Troubleshooting sit outside
        // both: one is the summary of everything, the other is about the app itself.
        // The keys are what Config.SetSection stores, so they keep their old names even
        // where the label has moved on - "charge" is Battery use, "advanced" is Settings.
        static readonly (string Key, string Label, string Subtitle, string Group, bool NeedsBattery)[] Pages = {
            ("overview", "Overview", "", "", false),
            ("charge", "Battery use", "How fast the battery drains, and how charge has moved.", "Measured on this PC", true),
            ("health", "Battery health", "How much capacity is left, and how to keep it.", "Measured on this PC", true),
            ("results", "Results", "What your changes have done to power draw, measured on this PC.", "Measured on this PC", true),
            ("apps", "Apps", "What is keeping the processor or graphics chip busy.", "Measured on this PC", false),
            ("modes", "Power modes", "Pick a mode, or let one switch on at low battery.", "Make changes", true),
            ("advanced", "Settings", "Suggested fixes, charge limit, Windows power settings and alerts.", "Make changes", false),
            ("diagnostics", "Troubleshooting", "What this app changed, admin rights, your data, and starting over.", "", false)
        };

        /// <summary>
        /// Whether this PC has anything to show on a page. Four pages are about the battery
        /// and say nothing on a desktop, so they are left out of the sidebar rather than
        /// offered and then shown empty.
        /// </summary>
        static bool Offered(int index) { return !Pages[index].NeedsBattery || Machine.HasBattery; }

        /// <summary>The pages this PC offers, in sidebar order - what the compact picker lists.</summary>
        readonly List<string> _offered = new List<string>();
        PillButton _background;     // sidebar footer action: put the window away
        StatusBlock _status;        // battery summary pinned to the foot of the sidebar
        string _page = "overview";  // which section is on screen

        /// <summary>Preset.Code of the profile the machine currently matches, 0 for custom.
        /// Read from the machine after any change, and written into every history point.</summary>
        int _modeCode;

        Label _wattsTotal;          // the measured figure the list is describing
        // The page each control in the column lives on - the only thing ShowPage consults.
        // Written by Place as each control is added; a control in the column with no entry
        // makes ShowPage throw rather than land on Overview by default.
        readonly Dictionary<Control, string> _home = new Dictionary<Control, string>();
        const string EveryPage = "*";   // the page title and the floor, shown on all pages
        Readout _readout;
        Sparkline _spark;
        Panel _basicBox;
        SectionToggle _basicToggle;
        Panel _logBox, _logButtons;
        Panel _procControls;        // the sort / filter row above the process table
        int _procDividerX = -1;     // where the rule between the two groups goes
        TextBox _log;
        Panel _watchList, _watchButtons;
        Card _watchCard;
        Label _watchSummary;
        Panel _fixList, _fixButtons;
        Card _fixCard;
        Label _fixSummary, _fixSub, _fixWhen;
        CheckList _fixChecks;
        PillButton _fixApplyAll;
        List<Suggestion> _fixes = new List<Suggestion>();
        List<Finding> _findings;
        bool _fixesSeeded;
        bool _fixRowsBuilt, _busyRootDisabled, _refreshCommitWasEnabled;
        RefreshInputGate _refreshGate;
        LineChart _chartWatts;

        // How far back both charts look. History is one point a minute, so these are
        // minutes; 0 means everything kept on disk.
        int _rangeMin = 1440;
        readonly List<PillButton> _rangeBtns = new List<PillButton>();
        BatteryChart _batChart;
        ProcessTable _procTable, _offTable;
        StackBar _barHealth;
        Label _healthNote, _histLabel, _procLabel, _procTotals, _contribNote;
        PillButton _btnMem, _btnCpu, _btnBg;
        Panel _contribList;
        PillButton _fixRecheck;

        PillButton _busyBtn;            // the button that was clicked, spinning until done
        int _busyTotal, _busyDone;

        // which side the settings section writes. Battery unless explicitly switched.
        bool _acMode;
        PillButton _sideDc, _sideAc;
        Label _sideNote;

        readonly ProcessWatch _procWatch = new ProcessWatch();
        List<ProcInfo> _procs = new List<ProcInfo>();
        RuntimeAverage _avg = new RuntimeAverage();

        /// <summary>
        /// Per-poll CPU, kept only for as long as the draw measurement window, so the
        /// contributors list answers "what was busy while that reading was taken" rather
        /// than "what is busy this instant". Deliberately core-seconds, never watts: a
        /// background app holding the discrete GPU awake costs ~17 W at near-zero CPU, so
        /// splitting the measured total by CPU share would point at the wrong process.
        /// </summary>
        sealed class PollCpu { public DateTime At; public Dictionary<string, double> Core; }
        readonly List<PollCpu> _window = new List<PollCpu>();
        DateTime _lastPoll = DateTime.MinValue;
        DateTime _windowStart = DateTime.MinValue;   // when the current draw window began
        bool _sortCpu;
        bool _bgOnly = true;
        DateTime _lastHistory = DateTime.MinValue;
        PillButton _adminBtn;
        Panel _adminBox;            // the Run as admin button and the line explaining it
        Panel _resetBox;            // start over: restore, wipe, relaunch
        bool _elevated;             // read once: it cannot change without a restart
        readonly List<PillButton> _presetBtns = new List<PillButton>();

        NotifyIcon _tray;
        bool _loading;

        /// <summary>
        /// Named event a second launch sets to ask this copy to show its window. Lives here
        /// rather than on Program because the test projects compile MainForm but not Program.
        /// </summary>
        public const string WakeEvent = "PowerDial.ShowWindow";

        System.Threading.EventWaitHandle _wake;
        // Written on the UI thread by Quit/OnFormClosing, read by the relaunch-wait thread.
        // Without volatile the JIT is free to hoist that read out of the wait loop.
        volatile bool _quitting;
        bool _saidWhereItWent;

        public MainForm() : this(null) { }

        internal MainForm(Action<string, int> startup, bool machineReady = false)
        {
            Text = "PowerDial";
            BackColor = Theme.Ink;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterScreen;

            // The manifest declares this app PerMonitorV2 aware, which tells Windows not to
            // bitmap-scale it because the app scales itself. It did not, so on any display
            // above 100% the whole interface rendered too small. Point-sized fonts in
            // Theme.cs handle the text; this is what scales the control bounds around it.
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(980, 900);
            MinimumSize = new Size(480, 480);
            Icon = MakeIcon();
            DoubleBuffered = true;

            if (!machineReady) Machine.Detect(false);
            if (startup != null) startup("Reading power settings", 1);

            // Before BuildUi, not after. The restore point is what the Default profile is
            // built from, and BuildUi builds the mode cards - so capturing afterwards meant
            // that on a genuine first run there was no Default to offer and the card was
            // missing for that entire session. It captures once and never overwrites, so
            // moving it earlier changes nothing on a machine that already has one. The log
            // does not exist yet, so what it says is kept and written out below.
            string cap = Baseline.CaptureIfMissing();

            // an older snapshot has no plugged-in side; fill it in before the user can
            // reach the switch that would make those values no longer original
            string acCap = Baseline.BackfillAcIfMissing();

            if (startup != null) startup("Preparing your dashboard", 2);
            BuildUi();
            BuildTray();

            _poll.Interval = 15000;
            _poll.Tick += (s, e) => {
                // Hidden in the tray is where this app spends most of its life, and it
                // used to do exactly the same work there as on screen: enumerate every
                // process, sort them, rebuild label text and refresh cards nobody can
                // see. Painting already stopped on its own - Invalidate on an invisible
                // control does nothing - but painting was never the expensive part.
                bool onScreen = Visible && WindowState != FormWindowState.Minimized;

                // The battery read stays on its 15-second cadence either way. It is one
                // kernel call now, and the watts figure is timed over a 60-second window
                // of these samples, so thinning them out would cost the measurement.
                CheckMonitorGap();
                _bat.Poll();
                CheckPowerSource();
                PushSample();

                // The process sample is the expensive one. Hidden, the only thing that
                // needs it is the minute record and its cumulative tally - so it is
                // taken when that is due, and skipped the other three times.
                bool recordDue = DueToRecord();
                if ((onScreen && (_page == "overview" || _page == "apps")) || recordDue)
                {
                    _procs = _procWatch.Sample();
                    TrackWindowCpu();
                }

                if (onScreen)
                {
                    RefreshReadout();
                    RefreshProcesses();

                    // Overview carries the live watts figure, and it used to be refreshed
                    // only from MaybeRecord - which runs once a minute. So three of every
                    // four battery readings were taken, computed and thrown away, and
                    // "Using now" could sit up to a minute behind the machine.
                    RefreshOverview();
                }

                MaybeRecord();
                CheckBatteryTools();

                // CPU is a delta, so the sample taken during startup carried memory
                // figures and no CPU at all - anything judging a process by what it burns
                // was looking at zeroes. Rescan once here, where the first real numbers
                // land, then leave it alone: re-reading every setting on a fifteen-second
                // timer is not free.
                if (onScreen && !_fixesSeeded) { _fixesSeeded = true; RefreshFixes(); }
            };
            _poll.Start();

            // one second, and only while the first reading is still pending - a countdown
            // that moves is the difference between "working" and "hung"
            _tick.Interval = 1000;
            _tick.Tick += (s, e) => {
                // Sixty wakeups a minute to move a countdown on a window that is not
                // there. Hiding stops it; ShowFromTray starts it again.
                if (!Visible || WindowState == FormWindowState.Minimized || _bat.Watts.HasValue)
                { _tick.Stop(); return; }
                if (_readout == null) return;
                if (_windowStart == DateTime.MinValue) return;
                int left = Math.Max(0, _bat.WindowSeconds - (int)(DateTime.UtcNow - _windowStart).TotalSeconds);
                if (left == _readout.MeasuringLeft) return;
                _readout.MeasuringLeft = left;
                _readout.Invalidate();

                // The readout this was written for is retired and never shown. The
                // countdown it drives is on Overview now, and a countdown that only moves
                // when the poll happens to fire is worse than none - it reads as hung.
                if (_cardStatus != null && _page == "overview")
                {
                    _cardStatus.MeasuringLeft = left;
                    _cardStatus.Describe();
                    _cardStatus.Invalidate();
                }
            };
            _tick.Start();

            _commit.Interval = 600;
            _commit.Tick += (s, e) => {
                _commit.Stop();
                if (_pendingRow != null)
                {
                    Row r = _pendingRow; _pendingRow = null;
                    ApplyKnob(r, _pendingValue);
                }
            };

            if (startup != null) startup("Checking battery and app activity", 3);
            int pruned = History.Prune();
            _bat.Poll();
            _procs = _procWatch.Sample();
            LoadValues();
            RefreshReadout();
            RefreshWatch();
            RefreshFixes();
            RefreshProcesses();
            RefreshHistory(true);
            // BuildUi applies the saved mode before any of this has run, so the Basic card
            // is first drawn with no battery reading and no history. Fill it in now rather
            // than leaving it saying "not measured yet" until the first poll fifteen
            // seconds later - the data is already here.
            RefreshBasic();
            RefreshOverview();
            if (startup != null) startup("Ready", 4);
            _drainRecords.AddRange(History.Recent(1500));
            _drainBaseline = BatteryToolsPolicy.Baseline(_drainRecords, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (pruned > 0) Log("Cleared " + pruned + " history file(s) older than " + History.KeepMonths + " months.");

            Log("Watching " + PowerCfg.ActiveSchemeName() +
                (_elevated ? ", running as admin." : ", not running as admin."));
            if (cap != null) Log(cap);
            if (acCap != null) Log(acCap);
            Log(Machine.Summary());
            if (Machine.HasBattery)
            {
                Log("Design capacity " + (Machine.DesignCapacityMwh > 0
                    ? Machine.DesignCapacityMwh + " mWh, " + Machine.DesignCapacitySource
                    : "could not be determined - battery health will read as unknown"));
                Log("Watts appear after " + _bat.WindowSeconds + " seconds. Windows reports no instant " +
                    "figure, so draw is timed from the battery energy counter.");
            }
            else Log("No battery detected, so the draw and charge panels are inactive.");
            int skipped = 0;
            foreach (Knob k in PowerCfg.Knobs) if (!PowerCfg.Exists(k)) skipped++;
            if (skipped > 0) Log(skipped + " setting(s) are not defined on this PC and were left out.");
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            // Open at a size that suits the screen rather than a fixed column. The column
            // itself is still capped by Relayout - a chart three thousand pixels wide is
            // no clearer - but the window no longer opens as a strip on a large display.
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            Rectangle work = Screen.FromControl(this).WorkingArea;
            int maxH = work.Height - 90;
            int wantW = Math.Min(work.Width - 32, Math.Min(WMax + Rail + 34, Math.Max(W + Rail + 34, (int)(work.Width * 0.68))));
            ClientSize = new Size(wantW, Math.Min(940, Math.Max(520, maxH)));
            CenterToScreen();
            Relayout();
            ListenForRelaunch();
            StartChargeLimitChecks();

            // AutoScroll parks itself on whichever control takes focus, which pushed the
            // header card above the fold. Resetting inline is too early - the flow panel
            // is still laying out - so do it on the next idle tick.
            Timer once = new Timer { Interval = 60 };
            once.Tick += (s, ev) => {
                once.Stop(); once.Dispose();
                _root.AutoScrollPosition = new Point(0, 0);
            };
            once.Start();
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            Relayout();
        }

        /// <summary>
        /// Light the focus rings, because the keyboard is being used to move around.
        ///
        /// Control.Focused is just as true after a mouse click, and a ring drawn on every
        /// click is one people learn to ignore - CSS solves this with :focus-visible and
        /// WinForms has no equivalent. Tab and the arrows are handled here rather than in
        /// each widget because they never reach a control's OnKeyDown: the form consumes
        /// them as navigation before the control ever sees them.
        /// </summary>
        protected override bool ProcessDialogKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Tab || k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down)
                Theme.KeyboardNav = true;
            return base.ProcessDialogKey(keyData);
        }

        // ================================================================= layout

        void BuildUi()
        {
            // _root is added first on purpose: the UI test reads Controls[0] as the
            // scrolling column, and checks the spacer is its bottom-most child. Neither
                // panel is docked - explicit bounds plus Anchor means dock ordering, which
            // is z-order dependent and easy to get backwards, never enters into it.
            _root = new SteadyPanel {
                FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoScroll = true, BackColor = Theme.Ink, Padding = new Padding(Chrome, 12, 6, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            Controls.Add(_root);

            _chrome = new Panel {
                Location = new Point(0, 0), BackColor = Theme.Ink,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            Controls.Add(_chrome);

            // ---------------------------------------------------------- header
            // Pinned rather than scrolled. The draw, what is left and the measured
            // average are the reason the app is open; they used to scroll away within
            // one flick of the wheel and you had to come back up to read the effect of
            // whatever you had just changed.
            _readout = new Readout {
                Location = new Point(Chrome, 12), Width = W, Height = 180,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _spark = new Sparkline {
                Location = new Point(16, 72), Size = new Size(W - 32, 28), Ceiling = 16,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _readout.Controls.Add(_spark);
            _readout.Top = 38;                 // under the Basic / Advanced switch
            _chrome.Controls.Add(_readout);

            // ---------------------------------------------------------- suggestions
            // Green on the headings that divide the page, not on the cards under them -
            // a colour every title shares stops marking anything.
            Panel fixHead = Accent(Heading("Make it last longer", "what is worth changing on this PC right now",
                "Everything below is something this app found wrong with how this PC is set up at " +
                "the moment, sorted by what matters most. It is not a checklist of things you " +
                "could do - a setting that is already sensible does not appear here at all, so an " +
                "empty list genuinely means there is nothing left to fix.\n\n" +
                "Each suggestion has a button that does exactly what its title says, writing the " +
                "battery side only and reading the value straight back to confirm it stuck. " +
                "Nothing is applied until you press one.\n\n" +
                "Most of them carry no watt figure, on purpose. What a setting is worth depends on " +
                "hardware that has not been measured here, and a number copied from another machine " +
                "would be wrong by several times. Where a figure has been measured on this PC it is " +
                "shown; where it has not, the order of the list carries the priority instead.\n\n" +
                "A few things cannot be fixed by writing a setting - background apps and whatever is " +
                "holding a discrete GPU awake. Those open the Windows page where you do it yourself " +
                "rather than pretending to be fixed."));
            _root.Controls.Add(Place("advanced", fixHead));

            // One card, read top to bottom: the verdict, what it rests on in a line under
            // it, the suggestions, every check that ran, and the actions closing the card
            // at the right margin once there is something above them to act on.
            _fixCard = new Card { Width = W, Height = 200, Margin = new Padding(0, 0, 0, 12) };

            _fixSummary = new Label {
                Location = new Point(20, 20), Size = new Size(W - 40, 26),
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Panel,
                AutoEllipsis = true
            };
            _fixCard.Controls.Add(_fixSummary);

            _fixSub = new Label {
                Location = new Point(20, 50), Size = new Size(W - 40, 20),
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel,
                AutoEllipsis = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _fixCard.Controls.Add(_fixSub);

            _fixList = new Panel {
                Location = new Point(20, 84), Size = new Size(W - 40, 10), BackColor = Theme.Panel,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _fixCard.Controls.Add(_fixList);

            _fixChecks = new CheckList {
                Location = new Point(20, 84), Width = W - 40,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            // Crossing the two-column width changes the list's height, and the card has to
            // follow it - on resize as well as on a scan.
            _fixChecks.SizeChanged += (s, e) => FitFixCard();
            _fixCard.Controls.Add(_fixChecks);

            // Bottom right, under the check list. Placed in LayOutFixButtons, which
            // also runs on resize - Apply's label counts the findings and the time changes
            // on every scan, so none of these widths is a constant.
            _fixButtons = new Panel { Location = new Point(W - 300, 14), Size = new Size(280, 36), BackColor = Theme.Panel };
            _fixWhen = new Label {
                AutoSize = false, Font = Theme.Small, ForeColor = Theme.Mute, BackColor = Theme.Panel,
                TextAlign = ContentAlignment.MiddleRight
            };
            _fixButtons.Controls.Add(_fixWhen);
            _fixApplyAll = new PillButton {
                Text = "Apply every fix", Glyph = Theme.GlyphCheck,
                Size = new Size(176, 36), Primary = true, BackColor = Theme.Panel
            };
            _fixApplyAll.Click += (s, e) => ApplyAllFixes();
            _fixButtons.Controls.Add(_fixApplyAll);
            _fixRecheck = new PillButton {
                Text = "Check again", Icon = ButtonIcon.Refresh,
                Size = new Size(140, 36), BackColor = Theme.Panel
            };
            _fixRecheck.Click += (s, e) => RunBusy(_fixRecheck, delegate {
                LoadValues(); RefreshWatch(); RefreshFixes(); Log("Re-checked what is worth changing."); }, true);
            _fixButtons.Controls.Add(_fixRecheck);
            _fixCard.Controls.Add(_fixButtons);
            _fixCard.SizeChanged += (s, e) => LayOutFixButtons();
            LayOutFixButtons();

            _root.Controls.Add(Place("advanced", _fixCard));

            // ---------------------------------------------------------- profiles
            _profileRow = new Panel { Width = W, Height = 40, BackColor = Theme.Ink, Margin = new Padding(0, 0, 0, 8) };
            _presetBtns.AddRange(BuildProfileRow(_profileRow, Presets.All, 36, (p, b) => WriteProfile(p, b)));
            _root.Controls.Add(Place("modes", _profileRow));

            // ---------------------------------------------------------- impact knobs
            _root.Controls.Add(Place("advanced", Accent(Heading("What changes your watts", "the settings worth tuning",
                "The settings that change how much power this PC draws while you are using it. " +
                "Everything here is applied to the battery side only, and anything Windows does " +
                "not define on this hardware is left out rather than shown dead.\n\n" +
                "Changes commit about half a second after you stop moving a control, then get read " +
                "back from the registry to confirm they stuck. The Activity section shows what " +
                "actually happened.\n\n" +
                "Timeouts and lid behaviour live under Basic settings instead, because they change " +
                "nothing while you are actually at the keyboard.\n\n" +
                "The switch chooses which side you are editing. Battery is the default and the only " +
                "side the profiles, the suggestions and the restore point ever write."))));

            _root.Controls.Add(Place("advanced", BuildSideSwitch()));

            foreach (Knob k in PowerCfg.Knobs)
                if (!k.Basic && PowerCfg.Exists(k)) _root.Controls.Add(Place("advanced", BuildRow(k)));

            // ---------------------------------------------------------- basic knobs
            _basicToggle = new SectionToggle {
                Width = W, Caption = "Basic settings", CaptionColour = Theme.Save,
                Sub = "timeouts and lid behaviour, none of which change your draw while you work",
                Margin = new Padding(0, 10, 0, 0)
            };
            _basicToggle.Toggled += (s, e) => {
                _basicBox.Visible = _basicToggle.Expanded;
                _root.PerformLayout();
            };
            _root.Controls.Add(Place("advanced", WithInfo(_basicToggle, "Basic settings",
                "Timeouts and lid behaviour. Collapsed because none of them change how much " +
                "power you draw while you are actually using the laptop.\n\n" +
                "They still matter once you walk away: the screen-off timeout saves up to 4 W, " +
                "and sleep and hibernate are what stop a closed laptop draining flat in a bag. " +
                "The lid action was set to Do nothing when this machine was first examined, " +
                "which is exactly that failure.\n\n" +
                "Nothing is hidden from you here. It is sorted by whether it affects runtime " +
                "while you work.")));

            _basicBox = new FlowLayoutPanel {
                Width = W, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown, WrapContents = false,
                BackColor = Theme.Ink, Margin = new Padding(0), Visible = false
            };
            foreach (Knob k in PowerCfg.Knobs)
                if (k.Basic && PowerCfg.Exists(k)) _basicBox.Controls.Add(BuildRow(k));
            _root.Controls.Add(Place("advanced", _basicBox));

            // ---------------------------------------------------------- analytics
            BuildModeComparisons();

            // How far back to look, above the card rather than inside it. Both charts move
            // together - they are stacked and read against each other, so showing six
            // hours of watts beside a day of charge would invite exactly the wrong
            // comparison. Inside the card the buttons sat on the first chart's title row
            // and read as belonging to that chart alone.
            _rangeRow = new Panel { Width = W, Height = 34, BackColor = Theme.Ink, Margin = new Padding(0, 4, 0, 6) };
            _rangeRow.Controls.Add(new Label {
                Text = "Both charts show the last", Location = new Point(2, 7), AutoSize = true,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Ink });
            int[] mins = { 60, 360, 1440, 10080, 0 };
            string[] rlabels = { "1h", "6h", "24h", "7d", "All" };
            int rx = W;
            for (int i = rlabels.Length - 1; i >= 0; i--)
            {
                int localMin = mins[i];
                PillButton rb = new PillButton {
                    Text = rlabels[i], Size = new Size(46, 26), BackColor = Theme.Ink,
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    Selected = mins[i] == _rangeMin,
                    AccessibleName = "Show the last " + rlabels[i]
                };
                rx -= rb.Width + (i == rlabels.Length - 1 ? 0 : 6);
                rb.Location = new Point(rx, 4);
                rb.Click += (s, e) => SetRange(localMin);
                _rangeBtns.Add(rb);
                _rangeRow.Controls.Add(rb);
            }
            _root.Controls.Add(Place("charge", _rangeRow));

            Card ac = new Card { Width = W, Height = 352, Margin = new Padding(0, 0, 0, 10) };
            ac.Controls.Add(new Label {
                Text = "Power draw", Location = new Point(14, 10), AutoSize = true,
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Panel });

            _chartWatts = new LineChart {
                Location = new Point(14, 42), Size = new Size(W - 30, 118), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Empty = "no samples yet - readings begin after 60 seconds on battery" };
            ac.Controls.Add(_chartWatts);
            ac.Controls.Add(new Label {
                Text = "Charge over time", Location = new Point(14, 168), AutoSize = true,
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Panel });
            _batChart = new BatteryChart {
                Location = new Point(14, 190), Size = new Size(W - 30, 104), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            ac.Controls.Add(_batChart);
            _histLabel = new Label {
                Location = new Point(14, 302), Size = new Size(W - 30, 34), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel };
            ac.Controls.Add(_histLabel);
            _root.Controls.Add(Place("charge", ac));

            Card pc = new Card { Width = W, Height = 342, Margin = new Padding(0, 0, 0, 10) };
            _procLabel = new Label {
                Text = "Running now", Location = new Point(14, 10), Size = new Size(300, 20),
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Panel,
                // The controls share this line. When the window is too narrow for both,
                // the heading gives way rather than the buttons wrapping or landing on
                // top of it - LayOutProcControls sets the width it is allowed.
                AutoEllipsis = true };
            pc.Controls.Add(_procLabel);
            // Two groups, not four loose buttons. "By memory" and "By CPU" answer one
            // question and only one of them can be true, so they are joined into a single
            // segmented control; "Background" and "Reset" do unrelated things and sit
            // behind a divider so they cannot be read as more sort options.
            _btnMem = new PillButton { Text = "By memory", Selected = true, Segment = Seg.Left };
            _btnCpu = new PillButton { Text = "By CPU", Segment = Seg.Right };
            _btnBg = new PillButton { Text = "Background", Selected = true };
            PillButton resetLive = new PillButton { Text = "Reset", Icon = ButtonIcon.Refresh };

            _btnMem.Click += (s, e) => { _sortCpu = false; RefreshProcesses(); };
            _btnCpu.Click += (s, e) => { _sortCpu = true; RefreshProcesses(); };
            _btnBg.Click += (s, e) => { _bgOnly = !_bgOnly; RefreshProcesses(); };

            // Back to how this panel starts: the default sort, the default filter, and a
            // cleared measurement baseline. CPU here is a delta against the previous
            // sample, so clearing it means the next poll reads zero and everything after
            // it is fresh - which is the only way to get an honest reading after the
            // machine has been busy.
            resetLive.Click += (s, e) => {
                _sortCpu = false;
                _bgOnly = true;
                _procWatch.ResetBaseline();
                _window.Clear();
                _lastPoll = DateTime.MinValue;
                _procs = _procWatch.Sample();
                RefreshProcesses();
                RefreshContributors();
                Log("Reset the app list: sorted by memory, background only, and counting " +
                    "from zero again.");
            };

            _procControls = new Panel {
                // 30, not 34: the table starts at y=40 and the two were two pixels apart.
                Location = new Point(14, 4), Size = new Size(W - 30, 30), BackColor = Theme.Panel,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _procControls.Paint += (s, e) => PaintProcControlDivider(e.Graphics);
            _procControls.Controls.Add(_btnMem);
            _procControls.Controls.Add(_btnCpu);
            _procControls.Controls.Add(_btnBg);
            _procControls.Controls.Add(resetLive);
            pc.Controls.Add(_procControls);
            _procControls.SizeChanged += (s, e) => LayOutProcControls();
            LayOutProcControls();
            _procTable = new ProcessTable {
                Location = new Point(14, 40), Size = new Size(W - 30, ProcessTable.RowH * 9 + 22), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            pc.Controls.Add(_procTable);
            _procTotals = new Label {
                Location = new Point(14, 262), Size = new Size(W - 30, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel };
            pc.Controls.Add(_procTotals);
            PillButton manageApps = new PillButton { Text = "Manage background apps", Icon = ButtonIcon.List,
                Location = new Point(14, 294), Size = new Size(244, 34), BackColor = Theme.Panel };
            manageApps.Click += (s, e) => ManageBackgroundApps();
            pc.Controls.Add(manageApps);
            _root.Controls.Add(Place("apps", pc));

            Card oc = new Card { Width = W, Height = 216, Margin = new Padding(0, 0, 0, 10) };
            oc.Controls.Add(new Label {
                Text = "Since recording began", Location = new Point(14, 10), AutoSize = true,
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Panel });
            oc.Controls.Add(new Label {
                Text = "cumulative CPU time across every session", Location = new Point(176, 13),
                AutoSize = true, Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel });
            PillButton resetTally = new PillButton {
                Text = "Reset tally", Icon = ButtonIcon.Undo, Location = new Point(W - 132, 6),
                Size = new Size(118, 26), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            // this one destroys data that took weeks to accumulate, so it asks first
            resetTally.Click += (s, e) => {
                if (MessageBox.Show(
                        "Clear the cumulative per-process tally?\n\n" +
                        "This is the record of what has actually burned CPU across every session, " +
                        "and it is what makes \"what has been eating the battery\" survive reboots. " +
                        "Deleting it cannot be undone.\n\n" +
                        "The per-minute history and its charts are not affected.",
                        "Reset tally", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                History.ClearOffenders();
                RefreshOffenders();
                RefreshHistory(false);
                Log("Cleared the cumulative per-process tally. Counting starts again from now.");
            };
            oc.Controls.Add(resetTally);
            _offTable = new ProcessTable {
                Location = new Point(14, 34), Size = new Size(W - 30, ProcessTable.RowH * 7 + 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, SortByCpu = true, CpuHeader = "cpu minutes", CpuSuffix = " min", CpuFormat = "0.0",
                MemHeader = "peak memory", Empty = "nothing recorded yet" };
            oc.Controls.Add(_offTable);
            _root.Controls.Add(Place("apps", oc));

            // Battery health is not an insight about your usage - it is a fact about the
            // hardware, it changes over months rather than minutes, and nothing in this app
            // can act on it. It gets its own page rather than a footnote under the charts.
            Card hc = new Card { Width = W, Height = 210, Margin = new Padding(0, 0, 0, 10) };
            _cardHealth = hc;
            hc.Controls.Add(new Label {
                Text = "Full-charge capacity", Location = new Point(14, 12), AutoSize = true,
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Panel });

            // The figure first, in the size the figure deserves. It was a clause in the
            // middle of a 12px grey sentence, which is not how you state the one number on
            // the page.
            _healthPct = new Label {
                Location = new Point(14, 42), Size = new Size(W - 30, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = Theme.Stat, ForeColor = Theme.Text, BackColor = Theme.Panel };
            hc.Controls.Add(_healthPct);

            _barHealth = new StackBar {
                Location = new Point(14, 88), Size = new Size(W - 30, 44), Unit = "Wh",
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Empty = "Windows does not report this battery's capacity on this PC." };
            hc.Controls.Add(_barHealth);
            // Three lines rather than two: the note gains a sentence about what the
            // missing capacity costs in hours once a draw figure exists, and at the
            // narrowest window that wrapped past a 40px label.
            _healthNote = new Label {
                Location = new Point(14, 136), Size = new Size(W - 30, 62),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel };
            hc.Controls.Add(_healthNote);
            _root.Controls.Add(Place("health", hc));

            // ---------------------------------------------------------- gpu watch
            // First on Apps, and open: what holds the graphics chip awake costs more than
            // anything in the process list under it, and it reads 0% in Task Manager. It
            // was collapsed on Diagnostics, which is the last place anyone looks for "what
            // is using my battery". On a PC with nothing to keep asleep it is one line.
            _watchCard = new Card { Width = W, Height = 304, Margin = new Padding(0, 0, 0, 10) };
            Label watchTitle = new Label {
                Text = "Graphics chip", Location = new Point(14, 10), AutoSize = true,
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Panel };
            _watchCard.Controls.Add(watchTitle);
            _watchCard.Controls.Add(new InfoDot {
                Location = new Point(14 + TextRenderer.MeasureText("Graphics chip", Theme.Section).Width + 6, 12),
                BackColor = Theme.Panel, Heading = "Graphics chip",
                Body = "On a laptop with both integrated and discrete graphics, the discrete GPU is meant to " +
                "power down when nothing needs it. An awake but idle one can draw anywhere from " +
                "about 5 W to over 20 W depending on the part, while reporting 0% utilisation - " +
                "which is why it hides so well in Task Manager.\n\n" +
                "This panel lists the software most likely to be holding it awake: graphics vendor " +
                "overlays and capture tools, and the laptop makers gaming and lighting suites. Any " +
                "single one of them is enough, so the saving from clearing them is the GPU wake " +
                "cost once, not the sum of the entries.\n\n" +
                "Several of these relaunch at every boot as packaged background tasks, so disabling " +
                "their scheduled tasks achieves nothing - the per-app Background apps permission is " +
                "the setting that holds, and a vendor update can quietly switch it back on.\n\n" +
                "On a desktop, or a single-GPU laptop, there is nothing here to keep asleep and the " +
                "panel says so."
            });

            _watchSummary = new Label {
                Location = new Point(14, 38), Size = new Size(W - 30, 22),
                Font = Theme.Title, ForeColor = Theme.Save, BackColor = Theme.Panel, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _watchCard.Controls.Add(_watchSummary);

            _watchList = new Panel {
                Location = new Point(14, 66), Size = new Size(W - 30, 180), BackColor = Theme.Panel, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _watchCard.Controls.Add(_watchList);

            _watchButtons = new Panel {
                Location = new Point(14, 254), Size = new Size(W - 30, 38), BackColor = Theme.Panel, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            // These were hand-placed and wrong: "Check again" ran to x=140 while "Open
            // Windows settings" began at x=134, so they overlapped by six pixels, and the
            // three were 36, 32 and 32 tall on the same top edge. Laid out in a row now,
            // from each label's own measured width, on one baseline.
            PillButton recheck = new PillButton { Text = "Check again", Icon = ButtonIcon.Refresh };
            recheck.Click += (s, e) => RunBusy(recheck, delegate {
                RefreshWatch(); Log("Re-checked what could be waking the GPU."); }, true);

            PillButton opensettings = new PillButton { Text = "Open Windows settings", Icon = ButtonIcon.External };
            opensettings.Click += (s, e) => GpuWatch.OpenBackgroundAppsSettings();

            // "Re-read everything" was a third button here. It re-read the power settings,
            // which is not what this card is about, and Check again on Settings does it.
            LayOutRow(_watchButtons, 3, recheck, opensettings);
            _watchCard.Controls.Add(_watchButtons);
            _root.Controls.Add(Place("apps", _watchCard));

            // ---------------------------------------------------------- log
            // Open, not behind a chevron. It is the first thing on the page you come to when
            // something has gone wrong, and a failure used to open it from wherever you
            // were - which, collapsed on the last page, nobody saw happen.
            _root.Controls.Add(Place("diagnostics", Accent(Heading("Activity", "what this app changed",
                "Everything this app changed, in order, with timestamps. It is kept on disk at " +
                "%LOCALAPPDATA%\\PowerDial\\activity.log, so it survives closing the app and " +
                "spans sessions - the entries above the rule are from previous runs.\n\n" +
                "Each write is read straight back from the registry afterwards. If a value did " +
                "not stick, this is where it says so and shows what it actually reads, rather " +
                "than claiming success.\n\n" +
                "Useful when a setting needs administrator rights: the message will say so, and " +
                "Run as admin restarts the app elevated.\n\n" +
                "The file is trimmed to its most recent entries once it passes half a megabyte, " +
                "which ordinary use never reaches."))));

            _logBox = new Panel { Width = W, Height = 248, BackColor = Theme.Ink, Margin = new Padding(0, 0, 0, 8) };
            _log = new TextBox {
                Location = new Point(0, 0), Size = new Size(W, 198),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.Inset, ForeColor = Theme.Text, Font = Theme.Mono, BorderStyle = BorderStyle.None
            };
            _logBox.Controls.Add(_log);

            // A troubleshooting record you cannot get out of the window is half a feature.
            _logButtons = new Panel {
                Location = new Point(0, 206), Size = new Size(W, 42), BackColor = Theme.Ink,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            PillButton logCopy = new PillButton { Text = "Copy", Icon = ButtonIcon.Copy, BackColor = Theme.Ink };
            logCopy.Click += (s, e) => CopyLog();

            PillButton logSave = new PillButton { Text = "Save to a file", Icon = ButtonIcon.Save, BackColor = Theme.Ink };
            logSave.Click += (s, e) => SaveLog();

            PillButton logOpen = new PillButton { Text = "Show me the file", Icon = ButtonIcon.External, BackColor = Theme.Ink };
            logOpen.Click += (s, e) => RevealLog();

            LayOutRow(_logButtons, 4, logCopy, logSave, logOpen);
            _logBox.Controls.Add(_logButtons);

            LoadLogTail();
            _root.Controls.Add(Place("diagnostics", _logBox));

            // ---------------------------------------------------------- run as admin
            // It used to sit under Restore on Power modes, which is nowhere near anything
            // that mentions it. When a write needs rights the app does not have, PowerCfg
            // returns "needs administrator - use Run as admin", and that sentence is read
            // in the log immediately above this button. The instruction and the thing it
            // instructs you to press are now on the same page.
            //
            // Placed on Troubleshooting, directly under the log that asks for it.
            _elevated = PowerCfg.IsElevated();
            _adminBox = new Panel {
                Width = W, Height = 78, BackColor = Theme.Ink,
                Margin = new Padding(0, 12, 0, 0), Visible = false
            };
            _adminBox.Controls.Add(new Label {
                Text = "A few Windows power settings can only be written by an administrator.",
                Location = new Point(2, 0), Size = new Size(W - 24, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Ink
            });

            // No glyph: the icon font is not on every install, and a button whose label is
            // preceded by an empty square is a button people do not press.
            _adminBtn = new PillButton {
                Text = "Run as admin", Location = new Point(0, 28), Width = 168, Height = 36,
                BackColor = Theme.Ink
            };
            _adminBtn.Click += (s, e) => RelaunchElevated();
            _adminBox.Controls.Add(_adminBtn);

            // Restarting an app is not a small thing to ask, and "admin" is the vaguest
            // word in the interface. The one line above says what it needs; the dot says
            // why, when, and what it costs - the same bargain every other section makes.
            _adminBox.Controls.Add(new InfoDot {
                Location = new Point(176, 36), BackColor = Theme.Ink,
                Heading = "Run as admin",
                Body = "Most of what this app changes is written to your own user settings, which " +
                       "needs no special rights. A few of them belong to the power scheme itself, " +
                       "and Windows refuses those unless the app is running as an administrator.\n\n" +
                       "When that happens the Activity log above says \"needs administrator - use " +
                       "Run as admin\" rather than claiming the change worked. This button is the " +
                       "answer to that message, and if nothing in the log has asked for it, you do " +
                       "not need it.\n\n" +
                       "It starts a second copy of PowerDial with those rights - which is what makes " +
                       "Windows show you the confirmation prompt - and closes this one. Settings, " +
                       "history and the measured record are all on disk, so the restart loses " +
                       "nothing but the current measuring window.\n\n" +
                       "One consequence worth knowing: once it is running elevated, a normal " +
                       "command prompt can no longer close it. Use its own window or the tray icon."
            });
            _root.Controls.Add(Place("diagnostics", _adminBox));

            // ---------------------------------------------------------- export
            // The recorded history, out of the app. It was a button on the care card on
            // Battery health, which is a page about the battery rather than about your data.
            _exportBox = new Panel {
                Width = W, Height = 96, BackColor = Theme.Ink, Margin = new Padding(0, 20, 0, 0)
            };
            _exportBox.Controls.Add(new Label {
                Text = "Export your data",
                Location = new Point(2, 0), Size = new Size(240, 22),
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Ink
            });
            _exportBox.Controls.Add(new Label {
                Text = Machine.HasBattery
                    ? "Every recorded battery reading as a CSV file, for a spreadsheet. Blank capacity fields were not measured."
                    : "This PC has no battery, so there are no battery readings to export.",
                Location = new Point(2, 24), Size = new Size(W - 24, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Ink
            });
            PillButton export = new PillButton {
                Text = "Export CSV", Icon = ButtonIcon.Export, Location = new Point(0, 52), Width = 150, Height = 36,
                BackColor = Theme.Ink, Enabled = Machine.HasBattery
            };
            export.Click += (s, e) => ExportBatteryCare();
            _exportBox.Controls.Add(export);
            _root.Controls.Add(Place("diagnostics", _exportBox));

            // ---------------------------------------------------------- start over
            // Last on the last page, which is where something irreversible belongs. It
            // is not styled as a warning: a red button invites the click it is trying to
            // discourage. The two dialogs do that work, and they name what goes.
            _resetBox = new Panel {
                Width = W, Height = 96, BackColor = Theme.Ink, Margin = new Padding(0, 20, 0, 0)
            };
            _resetBox.Controls.Add(new Label {
                Text = "Start over",
                Location = new Point(2, 0), Size = new Size(240, 22),
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Ink
            });
            _resetBox.Controls.Add(new Label {
                Text = "Puts your settings back as they were, then deletes everything this app " +
                       "has recorded and starts it fresh.",
                Location = new Point(2, 24), Size = new Size(W - 24, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Ink
            });

            PillButton resetAll = new PillButton {
                Text = "Reset everything", Location = new Point(0, 52), Width = 180, Height = 36,
                BackColor = Theme.Ink
            };
            resetAll.Click += (s, e) => FactoryReset();
            _resetBox.Controls.Add(resetAll);

            _resetBox.Controls.Add(new InfoDot {
                Location = new Point(188, 60), BackColor = Theme.Ink,
                Heading = "Reset everything",
                Body = "Returns this app to the state it was in before you first ran it, and " +
                       "returns the machine to the settings it had then.\n\n" +
                       "It happens in that order on purpose. Your settings are restored from the " +
                       "restore point first, and only if every write is verified does anything " +
                       "get deleted - because that restore point is the only record of what your " +
                       "settings were before this app existed, and throwing it away while some of " +
                       "them are still PowerDial's would leave you with no way back.\n\n" +
                       "What goes: every minute of recorded history and both charts, the " +
                       "cumulative per-process tally, everything measured about this PC, the " +
                       "activity log, and the restore point itself. What that costs you is the " +
                       "comparisons - what each mode has cost, what your last change was worth - " +
                       "which take days of ordinary use to earn back.\n\n" +
                       "The app restarts when it is done, captures a fresh restore point from the " +
                       "settings it just put back, and begins recording again from nothing."
            });
            _root.Controls.Add(Place("diagnostics", _resetBox));

            // Breathing room under the last card. It used to be tagged with whichever
            // section happened to be last in the column, so only that one page had a floor
            // and every other ended flush against the window edge.
            _bottomPad = new Panel {
                Width = W, Height = 36, BackColor = Theme.Ink, Margin = new Padding(0)
            };
            _root.Controls.Add(Place(EveryPage, _bottomPad));

            // built last: every section has to exist before the sidebar can show one
            BuildOverview();
            BuildPowerModes();
            BuildBatteryTools();
            BuildBatteryCare();

            // Within each page, summary first and detail after. The column is built in the
            // order the code happens to run, across four files; this is the one place that
            // says what order each page reads in.
            List<Control> order = new List<Control>();
            order.Add(_sessionsCard); order.Add(_levelsCard); order.Add(_rangeRow); order.Add(ac);
            order.Add(_cardHealth); order.Add(_trendCard); order.Add(_routineCard);
            order.Add(_comparisonFilter); order.Add(_cardVsOriginal); order.Add(_cardModeCost); order.Add(_cardSaving);
            order.Add(_watchCard); order.Add(pc); order.Add(oc);
            order.AddRange(_modeCards); order.Add(_automationCard); order.Add(_profileRow);
            order.Add(fixHead); order.Add(_fixCard);
            if (_chargeLimit != null) order.Add(_chargeLimit);
            if (_firmwarePolicy != null) order.Add(_firmwarePolicy);
            OrderColumn(order);

            // Four identical buttons said nothing about what any of them would do. The
            // cards replace them; the buttons stay built because RefreshModeCode lights
            // whichever one the machine matches, and nothing else needs changing for that.
            if (_profileRow != null) { _profileRow.Visible = false; _profileRow.Height = 0; }

            // Each page carries its own title, so the Profiles, Analytics and More headings
            // that used to introduce sections inside the column are gone - they only said
            // the page title again. Advanced keeps its two, because it holds two distinct
            // groups - what is worth changing, and the settings themselves - and without
            // them it was one long stream of cards with nothing separating them.
            BuildWattsStrip();
            BuildRail();

            // Overview every time, not the section you happened to close on. Overview is
            // the page that answers "is anything wrong and what should I do" in one screen;
            // reopening on Diagnostics because that is where you were last Tuesday starts
            // you three clicks from the answer. The section is still recorded as you move,
            // so the setting is there if this is ever worth making a preference.
            ShowPage("overview");
        }

        /// <summary>
        /// Record which page a control in the column lives on, and hand it back so the call
        /// wraps the Controls.Add that puts it there.
        ///
        /// This is the one place a card says where it goes. It replaced a walk over the
        /// column that gave each card the heading above it, plus a switch from heading to
        /// page - so a card's page depended on where it happened to be built, an unknown
        /// heading fell to Overview without a word, and cards moved after the walk needed
        /// their tags patched by hand. A page key that does not exist throws here.
        /// </summary>
        T Place<T>(string page, T control) where T : Control
        {
            if (page != EveryPage && Array.FindIndex(Pages, p => p.Key == page) < 0)
                throw new ArgumentException("There is no page called \"" + page + "\".", nameof(page));

            // A control has one home. Assigning over an existing entry would let a second
            // Place quietly move a card to another page, which is exactly the build-order
            // accident this replaced - so a repeat is a bug, and says so on first launch.
            string already;
            if (_home.TryGetValue(control, out already))
                throw new InvalidOperationException("A " + control.GetType().Name + " was placed twice, on \"" +
                    already + "\" and \"" + page + "\" - a control lives on one page.");
            _home.Add(control, page);
            return control;
        }

        /// <summary>
        /// Show one section of the app.
        ///
        /// This replaced ApplyMode, which chose between a Basic card and the whole
        /// instrument. The mechanism is the same one, and deliberately so: sections are
        /// hidden rather than unbuilt, so switching is instant and nothing is reconstructed.
        /// What changed is what decides - the sidebar, rather than a mode that hid features.
        /// </summary>
        void ShowPage(string key)
        {
            // Switching shows or hides some forty cards one at a time, and the refreshes
            // that follow resize several of them. Each of those reflowed and repainted the
            // column on its own, so for a split second the window showed half of one page
            // over half of another. Freeze drawing and layout for the whole switch, then
            // paint the finished page once.
            FreezeColumn();
            try { ShowPageCore(key); }
            finally
            {
                _root.AutoScrollPosition = Point.Empty;
                ThawColumn();
            }
        }

        /// <summary>
        /// Stop the column laying out and painting until the matching ThawColumn, which
        /// lays it out once and paints the result once. Nested calls count, so ShowPage
        /// can call Relayout inside its own freeze without Relayout thawing it early.
        /// </summary>
        void FreezeColumn()
        {
            if (_frozen++ == 0 && _root.IsHandleCreated)
                SendMessage(_root.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
            _root.SuspendLayout();
        }

        void ThawColumn()
        {
            _root.ResumeLayout(true);
            if (--_frozen > 0 || !_root.IsHandleCreated) return;
            SendMessage(_root.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
            _root.Invalidate(true);
            _root.Update();
        }

        int _frozen;
        const int WmSetRedraw = 0x000B;

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        void ShowPageCore(string key)
        {
            // A page this PC does not offer - a battery page on a desktop, or a section
            // remembered from another machine - opens Overview instead.
            int index = Array.FindIndex(Pages, page => page.Key == key);
            if (index < 0 || !Offered(index)) index = 0;
            key = Pages[index].Key;
            _page = key;
            if (_nav != null) _nav.Select(key);

            _pageTitle.Title = Pages[index].Label;
            _pageTitle.Subtitle = key == "advanced" ? SettingsSubtitle() : Pages[index].Subtitle;
            _pageTitle.AccessibleName = _pageTitle.Title;
            _pageTitle.Fit();
            _pageTitle.Invalidate();

            foreach (Control c in _root.Controls)
            {
                if (c == null) continue;

                // A control with no page is a bug, and it is reported rather than shown on
                // whichever page happens to be the default. BuildUi ends by calling this, so
                // a card added without Place fails on the first launch.
                string home;
                if (!_home.TryGetValue(c, out home))
                    throw new InvalidOperationException("A " + c.GetType().Name +
                        " is in the column without a page - add it through Place.");

                // The title names whichever page is open, and the floor sits under the last
                // card of every page, so neither is ever hidden.
                if (home == EveryPage) { c.Visible = true; continue; }

                bool on = home == key;
                if (c.Height == 0) on = false;

                // Already running as admin? Then the offer is not merely redundant, it is
                // wrong - pressing it would restart the app to grant rights it already has.
                // It was hidden once at build time before, which ShowPage then undid on the
                // next page change by setting Visible from the tag alone.
                if (c == _adminBox) on = on && !_elevated;

                // The one collapsible body left follows its own toggle. Opening the page
                // must not fling it open: doing that left the chevron reading "collapsed"
                // over an expanded section.
                else if (c == _basicBox) on = on && _basicToggle.Expanded;

                // Alerts are about the battery. A desktop has none to watch.
                else if (c == _alertsCard) on = on && Machine.HasBattery;

                c.Visible = on;
            }

            // The header instrument and the watts strip each describe a measurement, and
            // each belongs to the section that is about it - pinned over every page they
            // cost ~300px of permanent chrome on sections with nothing to do with either.
            // The header instrument is gone: StatusCard says all of this on Overview, and
            // the two together stated the charge, the draw and the time left twice on the
            // same screen. It stays built because the measuring countdown and the sparkline
            // still live on it; it is simply never shown.
            // Both are retired rather than removed. The header instrument is said better
            // by StatusCard on Overview; the watts strip ranked processes over the measured
            // window, which the Overview card now summarises and the Insights table states
            // in full - pinned over Insights it was the third telling of one measurement.
            // They stay built because the measuring countdown, the sparkline and the window
            // ranking still feed other cards.
            _readout.Visible = false;
            _wattsStrip.Visible = false;
            _chrome.Height = 0;      // nothing is pinned above the column any more

            _root.Location = new Point(Rail, _chrome.Height);
            _root.Size = new Size(Math.Max(80, ClientSize.Width - Rail),
                                  Math.Max(80, ClientSize.Height - _chrome.Height));

            // Sized first, so the refreshes below measure their text at the width the page
            // will be shown at - Relayout only sizes the page that is open.
            Relayout();

            // RefreshBasic fills the three Results cards and the result line on Overview -
            // one pass over the history serves all four. It is a page switch, not the poll,
            // so the file read is cheap enough to do here.
            if (key == "overview") { RefreshBasic(); RefreshOverview(); }
            else if (key == "results") RefreshBasic();
            else if (key == "modes") { RefreshModes(); RefreshBatteryTools(); }
            else if (key == "apps") { RefreshProcesses(); RefreshOffenders(); }
            else if (key == "charge") { RefreshHistory(true); RefreshSessions(); RefreshBatteryCare(); }
            else if (key == "health") RefreshAnalytics();
            else if (key == "advanced") RefreshBatteryTools();
            _root.AutoScrollPosition = Point.Empty;
        }

        /// <summary>
        /// What Settings holds on this PC. The charge limit exists only on HP OMEN firmware
        /// and alerts only with a battery, so a fixed subtitle promised cards most machines
        /// never show.
        /// </summary>
        string SettingsSubtitle()
        {
            List<string> parts = new List<string>();
            parts.Add("Suggested fixes");
            if (_chargeLimit != null || _firmwarePolicy != null) parts.Add("the charge limit");
            parts.Add("Windows power settings");
            if (Machine.HasBattery) parts.Add("battery alerts");
            string last = parts[parts.Count - 1];
            parts.RemoveAt(parts.Count - 1);
            return string.Join(", ", parts) + " and " + last + ".";
        }

        void SetPage(string key)
        {
            if (key == _page) return;
            Config.SetSection(key);
            ShowPage(key);
        }

        /// <summary>
        /// The bar under the header: one button per section, which scrolls the column to
        /// it. The whole app is one list about three screens long, so finding the charts
        /// or the GPU watch used to mean scrolling past everything else to get there.
        /// Nothing is hidden - this only moves you, so every section stays on one page.
        /// </summary>
        /// <summary>
        /// "Where your watts go", pinned between the header instrument and the section bar.
        ///
        /// It used to sit a screen and a half down the column, which put it out of sight
        /// exactly when it was useful - the whole point is to read it against the draw
        /// figure directly above it, and the two describe the same window. Pinned it costs
        /// ~124px of permanent chrome, so it is deliberately denser than it was as a card:
        /// the measured total moved up onto the title row, the explanation is one line
        /// rather than two, and it lists four processes rather than five.
        /// </summary>
        /// <summary>
        /// Basic mode, entire. One button that does the sensible thing, a plain-language
        /// account of what the machine is doing, and - once it has been measured - what the
        /// last optimise was actually worth.
        ///
        /// Nothing here is a prediction. The saving is the average draw recorded before the
        /// change against the average recorded since, both measured on this PC; until enough
        /// minutes have accumulated afterwards it says so rather than showing a number.
        /// </summary>
        /// <summary>
        /// The sidebar, and the battery summary under it.
        ///
        /// It replaces two strips that looked identical and did different things: a
        /// Basic/Advanced switch that decided what existed, and a section bar three hundred
        /// pixels below it that only scrolled. One list now, and nothing is hidden behind a
        /// mode - every section is one click away from every other.
        /// </summary>
        /// <summary>The sidebar pictogram for a page, by key.</summary>
        static NavGlyph GlyphOf(string key)
        {
            switch (key)
            {
                case "overview":    return NavGlyph.Home;
                case "charge":      return NavGlyph.Drain;
                case "health":      return NavGlyph.Cell;
                case "results":     return NavGlyph.Bars;
                case "apps":        return NavGlyph.Grid;
                case "modes":       return NavGlyph.Dial;
                case "advanced":    return NavGlyph.Sliders;
                case "diagnostics": return NavGlyph.Wrench;
                default:            return NavGlyph.None;
            }
        }

        void BuildRail()
        {
            _nav = new NavRail {
                Location = new Point(0, 0),
                Size = new Size(Rail, Math.Max(240, ClientSize.Height)),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left
            };

            // Group labels go in where the group changes. Overview and Troubleshooting have
            // none, so they read as the top and the foot of the list rather than as a third
            // and fourth group of one.
            string group = "";
            for (int i = 0; i < Pages.Length; i++)
            {
                if (!Offered(i)) continue;
                if (Pages[i].Group.Length > 0 && Pages[i].Group != group) _nav.AddGroup(Pages[i].Group);
                else if (Pages[i].Group.Length == 0 && group.Length > 0) _nav.AddDivider();
                group = Pages[i].Group;
                _nav.Add(Pages[i].Key, Pages[i].Label).Glyph = GlyphOf(Pages[i].Key);
                _offered.Add(Pages[i].Key);
            }
            _nav.SelectionChanged += (s, e) => SetPage(_nav.Selected);

            _status = new StatusBlock {
                Width = Rail,
                Location = new Point(0, Math.Max(240, ClientSize.Height) - 96)
            };
            _nav.Controls.Add(_status);

            // An action, not a page - so it sits at the foot of the rail, directly above the
            // battery summary, in body weight rather than as a nav item, and never takes the
            // current-page marker. Closing the window already does this; saying so where
            // people can see it beats a balloon shown once on the first close.
            _background = new PillButton {
                Text = "Run in background",
                Size = new Size(Rail - 24, 34),
                BackColor = Theme.Sidebar
            };
            _background.Location = new Point(12, _status.Top - _background.Height - 12);
            _background.Click += (s, e) => HideToTray();
            _nav.Controls.Add(_background);

            Controls.Add(_nav);
            _nav.BringToFront();
            _compactNav = new Picker { AccessibleName = "Page", Visible = false };
            // The same pages as the sidebar, in the same order, so a narrow window loses
            // nothing but the group labels.
            foreach (string key in _offered)
                _compactNav.Items.Add(Pages[Array.FindIndex(Pages, page => page.Key == key)].Label);
            _compactNav.SelectedIndex = 0;
            _compactNav.SelectedIndexChanged += (s, e) => {
                if (_compactNav.SelectedIndex >= 0) SetPage(_offered[_compactNav.SelectedIndex]);
            };
            Controls.Add(_compactNav);
        }

        /// <summary>
        /// The two cards that open Insights: what the last change was worth, and what each
        /// mode has cost.
        ///
        /// Both used to live in one 440px card that also held four mode buttons and a
        /// machine summary, with several of its children overlapping each other and three
        /// of them never added to it at all - including the only Undo the interface had.
        /// They are two cards now, each about one question.
        /// </summary>
        void BuildModeComparisons()
        {
            _comparisonFilter = new ComparisonFilterCard { Width = W, Margin = new Padding(0, 0, 0, 10) };
            _comparisonFilter.Toggle.Click += (s, e) => {
                _similarSessions = !_similarSessions;
                _comparisonFilter.Toggle.Selected = _similarSessions;
                RefreshBasic();
            };
            _root.Controls.Add(Place("results", _comparisonFilter));

            // Moved from Overview: the comparison with your original settings is the
            // headline of Results, and Overview now says it in one line.
            _cardVsOriginal = new OriginalCompareCard { Width = W, Margin = new Padding(0, 0, 0, 10) };
            _cardVsOriginal.SeeAll.Click += (s, e) => SetPage("modes");
            _root.Controls.Add(Place("results", _cardVsOriginal));

            _cardModeCost = new ModeCostCard { Width = W, Margin = new Padding(0, 0, 0, 10) };
            _root.Controls.Add(Place("results", _cardModeCost));

            _cardSaving = new SavingCard { Width = W, Margin = new Padding(0, 0, 0, 10) };
            _root.Controls.Add(Place("results", _cardSaving));
            _sessionsCard = new SessionSummaryCard { Width = W, Margin = new Padding(0, 0, 0, 10) };
            _root.Controls.Add(Place("charge", _sessionsCard));
        }

        /// <summary>
        /// Overview, as designed: the battery stated once, the one thing worth doing, the
        /// mode in effect and what is keeping the processor busy.
        ///
        /// These four go in above every heading, at the top of the column. Each is a
        /// painted card that names itself to a screen
        /// reader through its own Describe(), because a painted card is otherwise silent.
        /// </summary>
        void BuildOverview()
        {
            _pageTitle = new PageTitle { Width = W, Margin = new Padding(0, 0, 0, 4) };
            _cardStatus = new StatusCard { Width = W, Margin = new Padding(0, 0, 0, 12) };
            _cardAdvice = new AdviceCard { Width = W, Margin = new Padding(0, 0, 0, 12) };

            // One line for each page that owns something worth knowing at a glance. Each
            // button opens the page that says it in full; none of them changes anything.
            _cardSummary = new OverviewSummaryCard { Width = W, Margin = new Padding(0, 0, 0, 12) };
            _sumMode = _cardSummary.Add("Power mode", "Power modes");
            _sumLimit = _cardSummary.Add("Charge limit", "Settings");
            _sumResult = _cardSummary.Add("Results", "Results");
            _sumApps = _cardSummary.Add("Apps", "Apps");
            _sumMode.Go.Click += (s, e) => SetPage("modes");
            _sumLimit.Go.Click += (s, e) => SetPage("advanced");
            _sumResult.Go.Click += (s, e) => SetPage("results");
            _sumApps.Go.Click += (s, e) => SetPage("apps");

            _cardAdvice.Act.Click += (s, e) => OverviewAct();

            // Advanced opens on "Make it last longer" - the same findings this card
            // counts, one card each, with what is wrong and a button that fixes just
            // that one. No scroll needed: it is the first thing on the page.
            _cardAdvice.Detail.Click += (s, e) => SetPage("advanced");

            _root.Controls.Add(Place(EveryPage, _pageTitle));
            _root.Controls.Add(Place("overview", _cardStatus));
            _root.Controls.Add(Place("overview", _cardAdvice));
            _root.Controls.Add(Place("overview", _cardSummary));
        }

        /// <summary>
        /// Power modes: one card per profile, in place of a row of four identical buttons.
        /// </summary>
        void BuildPowerModes()
        {
            // Offered, not All: the four designed profiles and then Default, which is read
            // from this machine's own restore point rather than written into the source.
            foreach (Preset p in Presets.Offered)
            {
                Preset local = p;
                bool original = p.Code == Presets.OriginalCode;

                ModeCard card = new ModeCard {
                    Width = W,
                    Code = p.Code,
                    ModeName = p.Friendly ?? p.Name,
                    Blurb = p.Blurb,

                    // The only mode that deliberately raises draw. Saying so on the card is
                    // the difference between choosing it and discovering it.
                    WarnText = p.Code == 4 ? "SHORTENS RUNTIME" : "",
                    Margin = new Padding(0, 0, 0, 10)
                };
                card.Chips.AddRange(ChipsFor(p));

                if (original)
                {
                    // A longer label than "Use this mode", so it gets the width for it -
                    // Reflow right-aligns the button, so only the width has to change.
                    card.Use.Text = "Put my settings back";
                    card.Use.Size = new Size(196, 34);
                    card.Info.Heading = "Original settings";
                    card.Info.Body = DefaultProfileHelp();

                    // Not WriteProfile. The snapshot records both sides of every setting,
                    // and whether each one was stored in the scheme or inherited from a
                    // Windows default - Restore puts all of that back, where writing the
                    // battery values would make inherited settings explicit and quietly
                    // leave the plugged-in side as the app had left it.
                    card.Use.Click += (s, e) => RestoreBaseline(card.Use);
                }
                else
                {
                    card.Use.Click += (s, e) => WriteProfile(local, card.Use);
                }

                _modeCards.Add(card);
                _root.Controls.Add(Place("modes", card));
            }
        }

        /// <summary>What Original settings are, where they are kept, and why they matter.</summary>
        static string DefaultProfileHelp()
        {
            string when = Presets.OriginalCapturedUtc;
            return
                "Your own settings, as this laptop had them the first time PowerDial ran - " +
                "before it wrote anything. Not a factory reset and not a Windows default: " +
                "this is your starting point, whatever it happened to be. " +
                (when != null ? "Captured " + when + " UTC.\n\n" : "\n\n") +

                "Nothing here is copied from anywhere: every value on the card below was " +
                "read off this machine. If something had already " +
                "changed these settings before PowerDial's first run - a vendor utility, or " +
                "you - then that is what this restores to, because that is what your " +
                "\"before\" really was.\n\n" +

                "Kept in baseline.json alongside the history, written once and never " +
                "overwritten, so it survives restarts, app updates and reinstalls. Choosing " +
                "it puts every setting back, on battery and plugged in, including the ones " +
                "Windows was supplying by default rather than storing in the scheme.\n\n" +

                "It is also the reference point the rest of the app is measured against. " +
                "Minutes recorded while you are on these settings are grouped under them " +
                "like any other mode, so \"Observed averages by mode\" on Power modes fills in " +
                "its row - and that row is the only honest answer to \"what is this app " +
                "actually saving me\", because it is the same laptop, measured the same way, " +
                "on the settings you started with.";
        }

        /// <summary>
        /// What a profile actually changes, in words rather than registry values.
        ///
        /// The settings themselves are on the Advanced page for anyone who wants them; what
        /// belongs on a mode card is the consequence - whether the processor may boost, how
        /// soon the screen goes dark, which graphics chip it will use.
        /// </summary>
        static List<string> ChipsFor(Preset p)
        {
            List<string> chips = new List<string>();
            int v;

            if (p.Values.TryGetValue("boost", out v))
            {
                if (v == 0) chips.Add("Processor boost off");
                else if (v == 1) chips.Add("Boost limited");
                else if (v == 2) chips.Add("Boost unrestricted");
                else chips.Add("Boost when it is needed");
            }
            if (p.Values.TryGetValue("videoidle", out v)) chips.Add("Screen off after " + ChipTime(v));
            if (p.Values.TryGetValue("sleepidle", out v)) chips.Add("Sleeps after " + ChipTime(v));
            if (p.Values.TryGetValue("switchable", out v))
                chips.Add(v == 0 ? "Always the efficient graphics chip" : "May use the fast graphics chip");
            return chips;
        }

        static string ChipTime(int seconds)
        {
            if (seconds <= 0) return "never";
            if (seconds < 3600) return (seconds / 60) + " min";
            int h = seconds / 3600;
            return h + (h == 1 ? " hour" : " hours");
        }

        /// <summary>
        /// Fill the mode cards: which one the machine matches, and what each has measured.
        ///
        /// Under five recorded minutes is not a measurement, so the card says it has not
        /// been measured rather than printing an average of three readings.
        /// </summary>
        void RefreshModes()
        {
            if (_modeCards.Count == 0) return;

            // Which one is in use, and nothing else: what each has measured is on Results,
            // so this no longer reads the history at all.
            foreach (ModeCard card in _modeCards)
            {
                card.Current = card.Code == _modeCode;
                card.Describe();
                card.Invalidate();
            }
            ReflowModeCards();
        }

        /// <summary>Measured off-screen, because this runs during BuildUi before the form
        /// has a window handle and CreateGraphics needs one.</summary>
        void ReflowModeCards()
        {
            if (_modeCards.Count == 0) return;
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
                foreach (ModeCard card in _modeCards) card.Reflow(g);
        }

        /// <summary>Whichever button started an optimise, so the arc spins where the
        /// person pressed rather than on a control that is no longer on screen.</summary>
        PillButton OptimiseButton()
        {
            return _cardAdvice != null && _cardAdvice.Act.Visible ? _cardAdvice.Act : null;
        }

        /// <summary>What the Overview button acts on: a whole optimise, or the one thing
        /// Windows has to do itself.</summary>
        void OverviewAct()
        {
            if (_adviceFix != null) { ApplyFix(_adviceFix, _cardAdvice.Act); return; }
            OptimiseBasic();
        }

        /// <summary>
        /// Fill the Overview cards from the same measurements everything else uses.
        ///
        /// Nothing here computes a figure of its own: the charge and the draw come from the
        /// battery poll, the time left from the recorded average, the mode from the machine
        /// read-back, and the processes from the same window the contributors list uses. One
        /// set of numbers, so two cards cannot disagree about the time left the way the old
        /// header and Basic card did.
        /// </summary>
        void RefreshOverview()
        {
            if (_cardStatus == null) return;

            _cardStatus.HasBattery = Machine.HasBattery;
            _cardStatus.OnAc = _bat.OnAc;
            _cardStatus.Charging = _bat.Charging;
            _cardStatus.ChargePct = _bat.PercentOfFull;
            _cardStatus.Mwh = _bat.RemainingMwh;
            _cardStatus.FullMwh = _bat.FullChargeMwh;
            _cardStatus.Watts = _bat.Watts;
            _cardStatus.MeasuringLeft = _readout == null ? 0 : _readout.MeasuringLeft;
            _cardStatus.HoursLeft = _bat.OnAc ? null : _avg.Left(_bat.RemainingMwh);
            _cardStatus.Health = _bat.HealthPercent;
            _cardStatus.Describe();
            _cardStatus.Invalidate();

            int fixable = 0;
            Suggestion advisory = null;
            foreach (Suggestion sg in _fixes)
            {
                if (sg.Kind == FixKind.Advisory) { if (advisory == null) advisory = sg; }
                else fixable++;
            }

            _adviceFix = null;
            _cardAdvice.Detail.Text = "Show me the detail";
            _cardAdvice.FooterText = "Battery power settings are already optimised.";

            if (fixable > 0)
            {
                _cardAdvice.Warn = true;
                _cardAdvice.Title = fixable + (fixable == 1
                    ? " setting is costing you battery life" : " settings are costing you battery life");
                _cardAdvice.Body = "One click changes them all, on the battery side only. Your " +
                                   "plugged-in settings are not touched, and Original settings on " +
                                   "Power modes puts everything back.";
                _cardAdvice.Note = "";
                _cardAdvice.AllSet = false;
                _cardAdvice.Act.Text = "Optimise my battery";
                _cardAdvice.Act.Glyph = Theme.GlyphCheck;
                _cardAdvice.Act.Visible = true;
            }
            else if (advisory != null)
            {
                // Nothing left that this app can write, but something is still costing
                // runtime. Say who has to change it rather than offering a button that
                // quietly opens a Windows page and looks like it did the work.
                _adviceFix = advisory;
                _cardAdvice.Warn = true;
                _cardAdvice.Title = advisory.Title;
                _cardAdvice.Body = advisory.Detail;
                _cardAdvice.Note = "Opens Windows settings; no automatic changes.";
                _cardAdvice.AllSet = true;
                _cardAdvice.Act.Text = advisory.ActionLabel;
                _cardAdvice.Act.Glyph = null;
                _cardAdvice.Act.Visible = true;
            }
            else
            {
                _cardAdvice.Warn = false;
                _cardAdvice.Title = "Power settings optimised";
                _cardAdvice.Body = "";
                _cardAdvice.PassedChecks = 0;
                _cardAdvice.UnavailableChecks = 0;
                _cardAdvice.GraphicsResult = "Not checked";
                _cardAdvice.BackgroundResult = "Not sampled";
                foreach (CheckResult check in _fixChecks.Items)
                {
                    if (check.State == CheckState.Fine) _cardAdvice.PassedChecks++;
                    if (check.State == CheckState.NotHere) _cardAdvice.UnavailableChecks++;
                    if (check.Name == "Discrete GPU held awake")
                        _cardAdvice.GraphicsResult = check.State == CheckState.NotHere ? "Not applicable" : "No blockers found";
                    if (check.Name == "Background processes")
                        _cardAdvice.BackgroundResult = check.State == CheckState.NotHere ? "Not sampled" : check.Value;
                }
                _cardAdvice.LastChecked = _fixWhen.Text;
                _cardAdvice.Detail.Text = "View checks";
                _cardAdvice.Note = "";
                _cardAdvice.AllSet = false;
                _cardAdvice.Act.Visible = false;
            }
            _cardAdvice.Describe();

            // Measured off-screen: this runs during BuildUi, before the form has a window
            // handle, and CreateGraphics needs one.
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics mg = Graphics.FromImage(bmp))
                _cardAdvice.Reflow(mg);
            _cardAdvice.Invalidate();

            RefreshSummary();
        }

        /// <summary>
        /// The Overview summary: a sentence for each page that owns something worth knowing
        /// at a glance. Every figure is one another card already worked out - the mode from
        /// the machine read-back, the result from RefreshBasic's pass over the history, the
        /// apps from the same measuring window the Apps page uses - so nothing here reads a
        /// file, and it is cheap enough for the 15-second poll.
        /// </summary>
        void RefreshSummary()
        {
            if (_cardSummary == null) return;

            // ---- the mode. Power modes is a battery page, so a desktop has no line for it.
            Preset pr = Presets.ByCode(_modeCode);
            _sumMode.Shown = Machine.HasBattery;
            _sumMode.Text = pr != null
                ? (pr.Friendly ?? pr.Name) + " is in use."
                : "Custom settings - they match none of the modes, so something changed them in Windows or another app.";

            // ---- the charge limit, only where the firmware has one. Not being held is
            // the thing to say loudest: since the app stopped asking for administrator
            // rights at every launch, an enabled limit is not enforced until someone
            // presses Run as administrator on Settings.
            Config c = Config.Current;
            _sumLimit.Shown = _chargeLimit != null || _firmwarePolicy != null;
            if (_firmwarePolicy != null) _sumLimit.Text = "Open Settings for firmware charging policies and charge reminders.";
            _sumLimit.Warn = false;
            if (_chargeLimit != null)
            {
                if (!_elevated && OmenChargeControl.NeedsControl(c))
                {
                    _sumLimit.Text = c.OmenChargeLimitEnabled
                        ? "On, but not being held: it needs administrator rights. Open Settings and press Run as administrator."
                        : "Charging is still paused from an earlier session. Open Settings and press Run as administrator to release it.";
                    _sumLimit.Warn = true;
                }
                else if (!c.OmenChargeLimitEnabled) _sumLimit.Text = "Off. The battery charges to 100%.";
                else
                {
                    _sumLimit.Text = "Holding " + c.PauseChargePercent + "%." +
                                     (_chargeLimitStatus.Length > 0 ? " " + _chargeLimitStatus : "");
                    _sumLimit.Warn = _chargeLimitIssue;
                }
            }

            // ---- what the changes have been worth, from every recorded minute.
            _sumResult.Shown = Machine.HasBattery;
            _sumResult.Text = _resultLine.Length > 0 ? _resultLine : "Not measured yet.";

            // ---- apps. What holds the graphics chip awake outranks anything on the CPU,
            // so it is said first when there is something. Processor time, never watts per
            // app - the battery counter cannot split a draw between processes.
            int flagged = 0;
            if (_findings != null) foreach (Finding f in _findings) if (!f.Ok) flagged++;
            List<KeyValuePair<string, double>> busiest = WindowTop(1);
            string top = busiest.Count == 0
                ? (_bat.OnAc ? "App timing resumes on battery." : "Collecting a " + _bat.WindowSeconds + " s sample.")
                : "Busiest: " + busiest[0].Key + (IsBackground(busiest[0].Key) ? " (background)" : "") + ", " +
                  busiest[0].Value.ToString("0.0") + " s of processor time in the last " + _bat.WindowSeconds + " s.";
            _sumApps.Warn = flagged > 0;
            _sumApps.Text = flagged > 0
                ? flagged + (flagged == 1 ? " app can" : " apps can") + " hold the graphics chip awake. " + top
                : top;

            _cardSummary.Fit();
        }

        /// <summary>
        /// The result in one sentence, for Overview: the mode in effect against the original
        /// settings, over everything recorded. Deliberately unfiltered - the similar-sessions
        /// filter is a choice made on Results, and a summary that quietly changed with it
        /// would say two different things about the same machine.
        /// </summary>
        string ResultSentence(List<HistPoint> all)
        {
            if (_modeCode == Presets.OriginalCode)
                return "You are on your original settings, so there is nothing to compare yet.";
            string name = NameOfMode(_modeCode);
            if (name == null) return "Your settings match none of the modes, so there is nothing to compare.";

            OriginalCompareCard.Side was = new OriginalCompareCard.Side();
            OriginalCompareCard.Side now = new OriginalCompareCard.Side();
            Fill(was, all, Presets.OriginalCode);
            Fill(now, all, _modeCode);
            if (!was.Known) return "Not measured on your original settings yet, so there is nothing to compare " + name + " with.";
            if (!now.Known) return "Still measuring " + name + ". It needs five minutes on battery.";

            if (was.Hours.HasValue && now.Hours.HasValue)
            {
                double delta = now.Hours.Value - was.Hours.Value;
                if (Math.Abs(delta) < 0.05) return name + " lasts about as long as your original settings.";
                return name + ": " + OriginalCompareCard.Hm(Math.Abs(delta)) + (delta > 0 ? " more" : " less") +
                       " per charge than your original settings, estimated from all recorded use.";
            }
            double dw = was.Watts - now.Watts;
            if (Math.Abs(dw) < 0.15) return name + " draws about the same as your original settings.";
            return name + " draws " + Math.Abs(dw).ToString("0.0") + " W " + (dw > 0 ? "less" : "more") +
                   " than your original settings, across all recorded use.";
        }

        /// <summary>
        /// Put the column in reading order: the page title first, then each page's controls
        /// in sidebar order, then the floor. Within a page, controls keep the order they
        /// were added in, except those named in <paramref name="sequence"/>, which take the
        /// place of the first of them and follow it in the order given.
        /// </summary>
        void OrderColumn(List<Control> sequence)
        {
            List<Control> all = new List<Control>();
            foreach (Control c in _root.Controls) all.Add(c);

            Dictionary<Control, int> rank = new Dictionary<Control, int>();
            for (int i = 0; i < all.Count; i++) rank[all[i]] = i;

            // Each sequence member borrows the rank of the earliest member on its page, plus
            // its place in the sequence - so the run lands where its first card was.
            Dictionary<string, int> runStart = new Dictionary<string, int>();
            foreach (Control c in sequence)
            {
                string page = _home[c];
                int r = rank[c];
                int had;
                if (!runStart.TryGetValue(page, out had) || r < had) runStart[page] = r;
            }
            Dictionary<Control, double> key = new Dictionary<Control, double>();
            foreach (Control c in all) key[c] = rank[c];
            for (int i = 0; i < sequence.Count; i++)
                key[sequence[i]] = runStart[_home[sequence[i]]] + (i + 1) / (double)(sequence.Count + 1);

            all.Sort(delegate (Control a, Control b) {
                int pa = PageRank(a), pb = PageRank(b);
                if (pa != pb) return pa.CompareTo(pb);
                return key[a].CompareTo(key[b]);
            });

            _root.SuspendLayout();
            for (int i = 0; i < all.Count; i++) _root.Controls.SetChildIndex(all[i], i);
            _root.ResumeLayout(true);
        }

        /// <summary>The title before every page, the floor after them all.</summary>
        int PageRank(Control c)
        {
            if (c == _pageTitle) return -1;
            if (c == _bottomPad) return Pages.Length;
            return Array.FindIndex(Pages, page => page.Key == _home[c]);
        }

        /// <summary>
        /// A row of profile buttons, evenly sharing the container's width - one button per
        /// preset, labelled the same way everywhere (`Friendly ?? Name`). Basic and Advanced
        /// both build their profile row through here: one definition of what a profile button
        /// looks like, how wide it is, and what happens when it is clicked. Only the presets
        /// offered and the button height differ between the two callers.
        ///
        /// Selection is never set from the click - <see cref="RefreshModeCode"/> sets it
        /// afterwards from what the machine actually reads back, the same way for every row
        /// this builds, so a row this method built is never the thing deciding it is "on".
        /// </summary>
        static List<PillButton> BuildProfileRow(Panel container, List<Preset> presets, int buttonHeight, Action<Preset, PillButton> onPick)
        {
            List<PillButton> outp = new List<PillButton>();
            int count = Math.Max(1, presets.Count);
            int bw = (container.Width - (count - 1) * 8) / count;
            int px = 0;
            foreach (Preset p in presets)
            {
                Preset local = p;
                PillButton b = new PillButton {
                    Text = p.Friendly ?? p.Name, Location = new Point(px, 0), Size = new Size(bw, buttonHeight),
                    BackColor = container.BackColor, Tag = local
                };
                b.Click += (s, e) => onPick(local, b);
                container.Controls.Add(b);
                outp.Add(b);
                px += bw + 8;
            }
            return outp;
        }

        /// <summary>
        /// Lay the process-list controls out from the right edge inwards: the sorting
        /// segment, a gap and a rule, then the filter and the reset.
        ///
        /// Right to left, and measured, so the row cannot collide with the heading it
        /// shares a line with as the window narrows - which is exactly what the previous
        /// hard-coded offsets from W did. When there is genuinely not enough room the
        /// group slides left until it reaches the heading and stops, rather than wrapping.
        /// </summary>
        void LayOutProcControls()
        {
            if (_procControls == null || _btnMem == null) return;

            const int H = 28;
            const int Pad = 26;          // either side of a label
            const int Join = 0;          // the segmented pair touch
            const int Gap = 8;
            const int GroupGap = 20;     // the rule lives in the middle of this

            int top = (_procControls.Height - H) / 2;

            PillButton reset = null;
            foreach (Control c in _procControls.Controls)
            {
                PillButton b = c as PillButton;
                if (b != null && b != _btnMem && b != _btnCpu && b != _btnBg) reset = b;
            }
            if (reset == null) return;

            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Theme.Quality(g);
                int wMem = (int)Math.Ceiling(Theme.TextW(g, _btnMem.Text, Theme.Title)) + Pad;
                int wCpu = (int)Math.Ceiling(Theme.TextW(g, _btnCpu.Text, Theme.Title)) + Pad;
                int wBg = (int)Math.Ceiling(Theme.TextW(g, _btnBg.Text, Theme.Title)) + Pad;
                int wRst = (int)Math.Ceiling(Theme.TextW(g, reset.Text, Theme.Title)) + Pad + reset.IconSpace();

                int x = _procControls.Width;

                reset.SetBounds(x - wRst, top, wRst, H);
                x -= wRst + Gap;

                _btnBg.SetBounds(x - wBg, top, wBg, H);
                x -= wBg + GroupGap;

                _procDividerX = x + GroupGap / 2;

                _btnCpu.SetBounds(x - wCpu, top, wCpu, H);
                x -= wCpu + Join;

                _btnMem.SetBounds(x - wMem, top, wMem, H);

                // Whatever is left over is the heading's, never less than a stub. This is
                // what keeps the two off each other at the window's minimum width.
                if (_procLabel != null)
                    _procLabel.Width = Math.Max(60, (14 + (x - wMem)) - 14 - 12);
            }
            _procControls.Invalidate();
        }

        /// <summary>The rule between the sorting group and the filter group.</summary>
        void PaintProcControlDivider(Graphics g)
        {
            if (_procDividerX < 4) return;
            Theme.Quality(g);
            using (Pen p = new Pen(Theme.Edge, 1f))
                g.DrawLine(p, _procDividerX, 6, _procDividerX, _procControls.Height - 6);
        }

        /// <summary>
        /// Place buttons left to right on one baseline, each as wide as its own label needs
        /// plus padding, with a consistent gap between them.
        ///
        /// Hand-placed Location/Size pairs are how two of these ended up overlapping: the
        /// numbers were measured once against one set of labels and one font size, and
        /// nothing re-checked them when either changed.
        /// </summary>
        static void LayOutRow(Panel host, int top, params PillButton[] buttons)
        {
            const int Gap = 10;
            const int Pad = 34;          // breathing room either side of the label
            const int H = 34;

            // Measured off a bitmap, not host.CreateGraphics(): the panel has no parent
            // and no window handle when this runs, and asking a handleless control for a
            // Graphics forces one into existence. Same trick RefreshOverview uses to
            // reflow the advice card before it is in the tree.
            int x = 0;
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Theme.Quality(g);
                foreach (PillButton b in buttons)
                {
                    int w = (int)Math.Ceiling(Theme.TextW(g, b.Text, Theme.Title)) + Pad;
                    w += b.IconSpace();
                    b.Location = new Point(x, top);
                    b.Size = new Size(w, H);
                    host.Controls.Add(b);
                    x += w + Gap;
                }
            }
        }

        /// <summary>
        /// Re-space a row BuildProfileRow already built, to share a new width - called from
        /// Relayout, on window resize. Anchoring would overlap the buttons instead of
        /// resizing each one, so this is run by hand.
        /// </summary>
        static void RespaceRow(List<PillButton> row, int width)
        {
            if (row.Count == 0) return;
            int bw = (width - (row.Count - 1) * 8) / row.Count;
            int px = 0;
            foreach (PillButton b in row)
            {
                b.Location = new Point(px, 0);
                b.Width = bw;
                px += bw + 8;
            }
        }

        /// <summary>
        /// Read back which profile the machine now matches, and mark it selected everywhere
        /// a profile can be picked - the Basic mode row and the Advanced profile row are two
        /// separate rows of buttons (one WinForms control can only live in one place), but
        /// both were built by <see cref="BuildProfileRow"/> and both get their "you are here"
        /// from this one read, matched by which preset a button's Tag actually is rather than
        /// by comparing text. Called after anything that writes a setting, never on the poll
        /// - it is a registry read per knob per profile.
        /// </summary>
        void RefreshModeCode()
        {
            Preset m = Presets.Match();
            _modeCode = m == null ? 0 : m.Code;
            foreach (PillButton b in _presetBtns)
            {
                bool on = m != null && (Preset)b.Tag == m;
                if (b.Selected != on) { b.Selected = on; b.Invalidate(); }
            }

        }

        /// <summary>One mode's measured record: how long it ran, and what it drew.</summary>
        sealed class ModeStat
        {
            public string Name;
            public int Minutes;
            public double Watts;
            public double? Hours;
        }

        /// <summary>
        /// What each mode actually cost, measured. Points are grouped by the profile that
        /// was in effect when they were recorded, and only points taken on battery while
        /// actually drawing count - the same filter the header average uses.
        ///
        /// This is the honest version of "which mode is better": it compares what this
        /// laptop really drew in each, over stated amounts of time, rather than predicting
        /// anything. A mode with too little recorded says so.
        /// </summary>
        List<ModeStat> ModeStats(List<HistPoint> all)
        {
            List<ModeStat> outp = new List<ModeStat>();

            foreach (Preset p in Presets.Offered)
            {
                List<HistPoint> mine = new List<HistPoint>();
                foreach (HistPoint h in all) if (h.M == p.Code) mine.Add(h);

                RuntimeAverage r = RuntimeAverage.From(mine);
                ModeStat st = new ModeStat();
                st.Name = p.Friendly ?? p.Name;
                st.Minutes = r.Minutes;
                st.Watts = r.Watts;
                st.Hours = r.Known ? r.FromFull(_bat.FullChargeMwh) : null;
                outp.Add(st);
            }
            return outp;
        }

        /// <summary>
        /// Feed the two Insights headline cards.
        ///
        /// One pass over the history serves both: what each mode cost, and what the last
        /// change was worth. Neither card reads a file or parses anything in its paint
        /// handler - a paint runs on every expose, resize and invalidate.
        /// </summary>
        void RefreshBasic()
        {
            if (_cardSaving == null || _cardModeCost == null) return;

            // A desktop is a supported target. It still has power settings worth changing,
            // but "what your last change was worth" is measured from the battery counter,
            // and without a battery there is nothing to measure it with.
            if (!Machine.HasBattery)
            {
                _cardSaving.Idle = true;
                _cardSaving.Waiting = false;
                _cardSaving.Message = "This PC has no battery, so there is nothing here to measure. " +
                                      "The power settings and the process list still work.";
                _cardSaving.Fit();
                _cardSaving.Invalidate();

                _cardModeCost.Rows.Clear();
                _cardModeCost.Empty = Machine.Summary();
                _cardModeCost.Fit();
                _cardModeCost.Invalidate();
                _root.PerformLayout();
                return;
            }

            List<HistPoint> hist = History.All();
            _resultLine = ResultSentence(hist);
            Comparison.Result comparison = Comparison.Select(hist, _similarSessions, _modeCode,
                                                               Config.Current.OptimisedAtUnix);
            hist = comparison.Points;
            _comparisonFilter.Note = comparison.Note;
            _comparisonFilter.Fit();

            // ------------------------------------------------ what each mode has cost
            _cardModeCost.Rows.Clear();
            foreach (ModeStat st in ModeStats(hist))
            {
                ModeCostCard.Row r = new ModeCostCard.Row();
                r.Name = st.Name;
                r.Minutes = st.Minutes;
                r.Watts = st.Watts;
                r.Hours = st.Hours;
                r.Current = NameOfMode(_modeCode) == st.Name;
                _cardModeCost.Rows.Add(r);
            }
            _cardModeCost.Empty = "Nothing measured yet. Pick a mode and use the laptop on battery " +
                                  "for a few minutes - this fills in as it goes.";
            if (_similarSessions)
                _cardModeCost.Empty = "No matching sessions yet. Use the current mode on battery for at least " +
                                      "five consecutive minutes, or turn off the filter to see all usage.";
            _cardModeCost.Recorded = RecordedSpan(hist);
            _cardModeCost.Fit();
            _cardModeCost.Invalidate();

            FillCompare(hist);

            // ------------------------------------------------ what the last change was worth
            FillSaving(hist);
            _cardSaving.Fit();
            _cardSaving.Invalidate();

            _root.PerformLayout();
        }

        /// <summary>
        /// Over what stretch of time the history was gathered, in words.
        ///
        /// Minutes recorded and days covered are different claims, and the second is what
        /// says whether the first is worth trusting.
        /// </summary>
        static string RecordedSpan(List<HistPoint> hist)
        {
            if (hist == null || hist.Count == 0) return "";

            long lo = hist[0].T, hi = hist[0].T;
            foreach (HistPoint h in hist) { if (h.T < lo) lo = h.T; if (h.T > hi) hi = h.T; }

            DateTime from = DateTimeOffset.FromUnixTimeSeconds(lo).LocalDateTime;
            double days = (hi - lo) / 86400.0;

            if (days < 1) return "Recorded today.";
            int d = (int)Math.Round(days);
            return "Recorded over " + d + (d == 1 ? " day" : " days") + ", since " +
                   from.ToString("d MMM") + ".";
        }

        /// <summary>
        /// The Overview comparison: this machine on its own original settings against
        /// whatever mode it is in now.
        ///
        /// Both sides come from the same recorded history as every other figure, grouped
        /// by the profile in effect when each minute was measured. Five minutes is the
        /// floor for either side to count - below that a single busy minute decides the
        /// answer, and the card would be reporting noise as a saving.
        /// </summary>
        void FillCompare(List<HistPoint> hist)
        {
            if (_cardVsOriginal == null) return;

            OriginalCompareCard.Side baseSide = _cardVsOriginal.Base;
            OriginalCompareCard.Side nowSide = _cardVsOriginal.Now;

            baseSide.Name = "Original settings";
            Fill(baseSide, hist, Presets.OriginalCode);

            string nowName = NameOfMode(_modeCode);
            nowSide.Name = nowName ?? "Your settings now";
            Fill(nowSide, hist, _modeCode);


            _cardVsOriginal.Verdict = "";
            _cardVsOriginal.VerdictColor = Theme.Text;
            _cardVsOriginal.Note = RecordedSpan(hist);

            if (_modeCode == Presets.OriginalCode)
            {
                // One row, not the same row twice. There is nothing to compare these
                // against yet, and printing them a second time under a different label
                // said that badly - a side with no name is not drawn, and Fit takes the
                // space back with it.
                nowSide.Name = "";

                _cardVsOriginal.Verdict = "You are on your original settings";
                _cardVsOriginal.VerdictColor = Theme.Dim;
                _cardVsOriginal.Note = "Pick a mode on Power modes, use it on battery, and this compares the two.";
            }
            else if (!baseSide.Known)
            {
                _cardVsOriginal.Note = _similarSessions
                    ? "Not enough matching sessions under your original settings. Turn off the filter above to see all usage."
                    : Presets.Original == null
                    ? "No restore point was captured on this PC, so there is nothing to compare with."
                    : "Nothing recorded on your original settings yet. Power modes has an Original " +
                      "settings card - put them back, use the laptop on battery for a few minutes, " +
                      "then switch back, and this fills in.";
            }
            else if (!nowSide.Known)
            {
                _cardVsOriginal.Note = _similarSessions
                    ? "Not enough matching sessions in this mode. Record a consistent workload on battery, or turn off the filter above."
                    : "Measuring this mode. It needs a few minutes on battery.";
            }
            else if (baseSide.Hours.HasValue && nowSide.Hours.HasValue)
            {
                double delta = nowSide.Hours.Value - baseSide.Hours.Value;
                if (Math.Abs(delta) < 0.05)
                {
                    _cardVsOriginal.Verdict = "About the same";
                    _cardVsOriginal.VerdictColor = Theme.Dim;
                }
                else
                {
                    _cardVsOriginal.Verdict = OriginalCompareCard.Hm(Math.Abs(delta)) +
                                              (delta > 0 ? " more" : " less") + " estimated per charge";
                    _cardVsOriginal.VerdictColor = delta > 0 ? Theme.Save : Theme.Spend;
                }
            }
            else
            {
                double delta = baseSide.Watts - nowSide.Watts;
                if (Math.Abs(delta) < 0.15)
                {
                    _cardVsOriginal.Verdict = "About the same";
                    _cardVsOriginal.VerdictColor = Theme.Dim;
                }
                else
                {
                    _cardVsOriginal.Verdict = Math.Abs(delta).ToString("0.0") + " W " +
                                              (delta > 0 ? "less" : "more");
                    _cardVsOriginal.VerdictColor = delta > 0 ? Theme.Save : Theme.Spend;
                }
            }

            _cardVsOriginal.Note += _similarSessions
                ? " Similar CPU sessions only; GPU and display use may differ."
                : " All usage; workloads may differ. The filter above narrows it to similar sessions.";
            _cardVsOriginal.Fit();
            _cardVsOriginal.Invalidate();
        }

        /// <summary>One side of the comparison, from the minutes recorded under a code.</summary>
        void Fill(OriginalCompareCard.Side d, List<HistPoint> hist, int code)
        {
            List<HistPoint> mine = new List<HistPoint>();
            if (code != 0)
                foreach (HistPoint h in hist) if (h.M == code) mine.Add(h);

            RuntimeAverage r = RuntimeAverage.From(mine);
            d.Minutes = r.Minutes;
            d.Watts = r.Watts;
            d.Known = r.Known && r.Minutes >= 5;
            d.Hours = d.Known ? r.FromFull(_bat.FullChargeMwh) : null;
        }

        /// <summary>The friendly name of a profile code, or null for a custom mix.</summary>
        static string NameOfMode(int code)
        {
            foreach (Preset p in Presets.Offered) if (p.Code == code) return p.Friendly ?? p.Name;
            return null;
        }

        /// <summary>
        /// The before/after comparison, as figures rather than a sentence.
        ///
        /// Same arithmetic as before - an average measured before the change against an
        /// average measured since - but the card wants the numbers, not prose, so the three
        /// outcomes (nothing to compare, not enough measured yet, a result) are states on
        /// the card rather than three different paragraphs.
        /// </summary>
        void FillSaving(List<HistPoint> hist)
        {
            Config c = Config.Current;
            _cardSaving.Detail = "";

            if (c.OptimisedAtUnix <= 0)
            {
                _cardSaving.Idle = true;
                _cardSaving.Waiting = false;
                _cardSaving.Message = "Nothing to compare yet. Once you optimise from Overview, or pick " +
                                      "a mode, this compares observed averages. Workload changes can " +
                                      "also change power draw.";
                return;
            }

            List<HistPoint> since = new List<HistPoint>();
            List<HistPoint> before = new List<HistPoint>();
            foreach (HistPoint p in hist)
                if (p.T >= c.OptimisedAtUnix) since.Add(p);
                else before.Add(p);

            // Recompute BOTH sides from the selected records. The saved scalar average
            // cannot be filtered, and must never be mixed with matched after-sessions.
            RuntimeAverage was = RuntimeAverage.From(before);
            RuntimeAverage after = RuntimeAverage.From(since);
            if (!was.Known || was.Minutes < 5 || !after.Known || after.Minutes < 10)
            {
                _cardSaving.Idle = false;
                _cardSaving.Waiting = true;
                _cardSaving.Message = "Not enough selected records to compare: " + was.Minutes +
                                      " minutes before, " + after.Minutes + " since. Needs at least 5 before " +
                                      "and 10 since. " + (_similarSessions
                                      ? "Turn off the filter to include all recorded usage."
                                      : "If older records are gone, record a new before period before changing mode.");
                return;
            }

            _cardSaving.Idle = false;
            _cardSaving.Waiting = false;
            _cardSaving.Before = was.Watts;
            _cardSaving.After = after.Watts;
            _cardSaving.Minutes = after.Minutes;
            _cardSaving.BeforeMinutes = was.Minutes;

            double delta = _cardSaving.Before - _cardSaving.After;
            if (Math.Abs(delta) < 0.15) { _cardSaving.Detail = "Similar observed averages; not proof of savings."; return; }

            double? fullBefore = was.FromFull(_bat.FullChargeMwh);
            double? fullAfter = after.FromFull(_bat.FullChargeMwh);

            if (fullBefore.HasValue && fullAfter.HasValue)
                _cardSaving.Detail = "Estimated runtime difference: " +
                    FmtHours(Math.Abs(fullAfter.Value - fullBefore.Value)) + (delta > 0 ? " more" : " less") +
                    " per full charge at these averages; not proven savings.";
            else
                _cardSaving.Detail = "Observed draw is " + (delta > 0 ? "lower" : "higher") +
                                     "; workload differences may explain the change.";
        }

        /// <summary>
        /// The one button. Applies everything the advisor can write, after noting what the
        /// machine was drawing so the result can be compared against it.
        /// </summary>
        void OptimiseBasic()
        {
            List<Suggestion> doable = new List<Suggestion>();
            foreach (Suggestion g in _fixes) if (g.Kind != FixKind.Advisory) doable.Add(g);

            if (doable.Count == 0)
            {
                RunBusy(OptimiseButton(), delegate { LoadValues(); RefreshWatch(); RefreshFixes(); });
                Log("Re-checked: nothing left that this app can set.");
                RefreshBasic();
                return;
            }

            if (MessageBox.Show(
                    "Change " + doable.Count + " setting(s) so this laptop lasts longer on battery?\n\n" +
                    "Your plugged-in settings are not touched, and Original settings on Power " +
                    "modes puts everything back.",
                    "Optimise my battery", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;

            WriteFixes(doable, OptimiseButton());
        }

        void BuildWattsStrip()
        {
            _wattsStrip = new Card {
                Location = new Point(Chrome, _readout.Bottom + 10), Width = W, Height = 164,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            _wattsStrip.Controls.Add(new Label {
                Text = "Most CPU-active apps", Location = new Point(14, 9), AutoSize = true,
                Font = Theme.Section, ForeColor = Theme.Save, BackColor = Theme.Panel });

            // The figure the list is describing. Measured, never derived - see the info text.
            _wattsTotal = new Label {
                Location = new Point(W - 250, 11), Size = new Size(212, 18),
                Anchor = AnchorStyles.Top | AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel };
            _wattsStrip.Controls.Add(_wattsTotal);

            _contribNote = new Label {
                Location = new Point(14, 30), Size = new Size(W - 60, 16),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel };
            _wattsStrip.Controls.Add(_contribNote);

            // Four rows at 22px need 88px. It was 68, so the fourth row was sliced in
            // half by the panel edge - the card underneath had room to spare, which is
            // why it read as a rendering glitch rather than as an overflow.
            _contribList = new Panel {
                Location = new Point(14, 50), Size = new Size(W - 30, 100), BackColor = Theme.Panel,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            _contribList.Paint += (s, e) => PaintContributors(e.Graphics);
            _wattsStrip.Controls.Add(_contribList);

            InfoDot cdot = new InfoDot {
                Location = new Point(W - 32, 11), Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Heading = "Most CPU-active apps",
                Body = "The processes that burned the most CPU during the same window the watts figure " +
                       "was timed over, so the two describe the same slice of time rather than the draw " +
                       "from a minute ago and whatever happens to be busy this instant.\n\n" +
                       "These are core-seconds, not watts, and that is deliberate. Splitting the measured " +
                       "total across processes by CPU share would be a fabricated number, and it would " +
                       "point at the wrong culprit: anything holding a discrete GPU awake can cost more than " +
                       "everything on this list put together while reporting almost no CPU at all. Use this " +
                       "to see what was working, then " +
                       "A/B the draw itself to find out what a change is really worth.\n\n" +
                       "bg marks a process with no window of its own - the ones that are easy to miss.\n\n" +
                       "The list empties when a setting changes, because the measurement window restarts."
            };
            _wattsStrip.Controls.Add(cdot);
            _chrome.Controls.Add(_wattsStrip);
        }


        /// <summary>
        /// Show the work on the button that was clicked. It used to be a progress bar that
        /// covered the section strip, which put the feedback nowhere near the thing you had
        /// just pressed. The arc spins on the button itself; where the work is a countable
        /// list of writes the count rides beside it, so a profile still says how far along
        /// it is rather than becoming an indefinite spinner.
        ///
        /// Writes disable the column. Read-only refreshes retain the controls' appearance
        /// and briefly gate input, so a scan never flashes every button into a disabled state.
        /// </summary>
        void BeginBusy(PillButton on, int steps, bool readOnly = false)
        {
            _powerBusy = true;
            _poll.Stop();
            _busyTotal = steps; _busyDone = 0;
            _busyBtn = on;
            if (_busyBtn != null)
            {
                _busyBtn.Busy = true;
                _busyBtn.BusyText = steps > 0 ? "0/" + steps : null;
            }
            _busyRootDisabled = !readOnly;
            if (_busyRootDisabled) _root.Enabled = false;
            else
            {
                _refreshGate = new RefreshInputGate(this);
                _refreshCommitWasEnabled = _commit.Enabled;
                _commit.Stop();
            }
            Application.DoEvents();
        }

        void BusyStep()
        {
            _busyDone++;
            if (_busyBtn != null && !_busyBtn.IsDisposed && _busyTotal > 0)
                _busyBtn.BusyText = Math.Min(_busyDone, _busyTotal) + "/" + _busyTotal;
            Application.DoEvents();
        }

        /// <summary>Spin <paramref name="b"/> for the length of one blocking call. Every
        /// button that shells out to powercfg or re-probes the GPU goes through here, so
        /// none of them can look ignored while the window is frozen.</summary>
        void RunBusy(PillButton b, MethodInvoker work, bool readOnly = false)
        {
            if (_powerBusy) return;
            BeginBusy(b, 0, readOnly);
            if (readOnly) _root.SuspendLayout();
            try
            {
                work();
                if (readOnly && _page == "overview") RefreshOverview();
            }
            finally
            {
                try { if (readOnly) _root.ResumeLayout(true); }
                finally { EndBusy(); }
            }
        }

        void EndBusy()
        {
            // Flush queued clicks while the refresh input guard is still installed.
            if (_refreshGate != null) Application.DoEvents();
            // RefreshFixes rebuilds the suggestion cards, so the button that started this
            // may already have been disposed by the time the work finishes.
            if (_busyBtn != null && !_busyBtn.IsDisposed) { _busyBtn.Busy = false; _busyBtn.Invalidate(); }
            _busyBtn = null;
            if (_busyRootDisabled) { _root.Enabled = true; _busyRootDisabled = false; }
            if (_refreshGate != null)
            {
                _refreshGate.Dispose(); _refreshGate = null;
                if (_refreshCommitWasEnabled && _pendingRow != null) _commit.Start();
                _refreshCommitWasEnabled = false;
            }
            _busyTotal = 0; _busyDone = 0;
            _powerBusy = false;
            if (!_quitting) _poll.Start();
        }

        /// <summary>
        /// Release what the form owns that the form does not already own.
        ///
        /// WinForms disposes child <see cref="Control"/>s through the Controls collection,
        /// so every card, label and button is already handled. These are not controls -
        /// they are components and kernel objects that nothing else releases: the WMI
        /// searchers inside <see cref="BatteryMonitor"/>, the tray icon, the named event the
        /// relaunch thread waits on, and the timers.
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeChargeLimitChecks();
                if (_poll != null) { _poll.Stop(); _poll.Dispose(); }
                if (_commit != null) { _commit.Stop(); _commit.Dispose(); }
                if (_tick != null) { _tick.Stop(); _tick.Dispose(); }
                if (_refreshGate != null) { _refreshGate.Dispose(); _refreshGate = null; }

                // Hide before disposing or the icon can outlive the process in the tray
                // until something makes the shell re-enumerate it.
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }

                if (_bat != null) _bat.Dispose();

                // The relaunch thread is a background thread waiting on this. Quit() has
                // already set it and set _quitting, so it has been released; it swallows
                // the exception if it has not yet noticed.
                if (_wake != null) _wake.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// Stretch what was built at the design width out to the window. Cards get set
        /// explicitly because a FlowLayoutPanel ignores Anchor on its own children; the
        /// controls inside each card are anchored and follow on their own.
        /// </summary>
        void Relayout()
        {
            if (_root == null) return;
            FreezeColumn();
            try { RelayoutCore(); }
            finally { ThawColumn(); }
        }

        /// <summary>
        /// Size the column to the window. Runs on every step of a resize drag, so it sizes
        /// only the page that is open: every card refits its text when its width changes,
        /// and doing that for all forty - most of them on hidden pages - on every step is
        /// what made resizing stutter. A hidden page is sized when ShowPage opens it.
        /// </summary>
        void RelayoutCore()
        {
            // Everything to the right of the sidebar is the page, so the column measures
            // against what is left of the window rather than the whole of it.
            bool compact = ClientSize.Width < W + Rail + 34;
            int rail = compact ? 0 : Rail;
            int top = compact ? 52 : 0;
            int avail = ClientSize.Width - rail - Chrome - 6 - SystemInformation.VerticalScrollBarWidth;
            int w = Math.Max(W, Math.Min(WMax, avail));

            if (_nav != null)
            {
                _nav.Visible = !compact;
                _nav.Height = ClientSize.Height;
                if (_status != null)
                    _status.Location = new Point(0, Math.Max(200, _nav.Height - _status.Height));
                if (_background != null && _status != null)
                    _background.Location = new Point(12, _status.Top - _background.Height - 12);

                // Eight pages and two group labels fill the rail on a short window. The
                // foot steps aside rather than painting over the last entries: closing the
                // window does what the button does, and Overview says what the block says.
                if (_background != null) _background.Visible = _background.Top >= _nav.ItemsBottom + 8;
                if (_status != null) _status.Visible = _status.Top >= _nav.ItemsBottom + 8;
            }

            if (_compactNav != null)
            {
                _compactNav.Visible = compact;
                _compactNav.SetBounds(14, 10, Math.Max(100, ClientSize.Width - 28), 34);
                int selected = _offered.IndexOf(_page);
                if (selected >= 0 && _compactNav.SelectedIndex != selected) _compactNav.SelectedIndex = selected;
                _compactNav.BringToFront();
            }
            _chrome.Location = new Point(rail, top);
            _chrome.Width = Math.Max(80, ClientSize.Width - rail);
            _root.Location = new Point(rail, _chrome.Height + top);
            _root.Size = new Size(Math.Max(80, ClientSize.Width - rail),
                                  Math.Max(80, ClientSize.Height - _chrome.Height - top));

            // centre the column when the window is wider than the column is allowed to be
            int extra = Math.Max(0, avail - w);
            _root.Padding = new Padding(Chrome + extra / 2, 12, 6, 28);
            _readout.Width = w;
            _wattsStrip.Width = w;
            _readout.Left = Chrome + extra / 2;
            if (_pageTitle != null) { _pageTitle.Width = w; _pageTitle.Fit(); }
            if (_page == "modes")
            {
                foreach (ModeCard mc in _modeCards) mc.Width = w;
                ReflowModeCards();
            }
            _wattsStrip.Left = _readout.Left;

            foreach (Control c in _root.Controls)
            {
                if (c == null) continue;
                string home;
                if (_home.TryGetValue(c, out home) && home != EveryPage && home != _page) continue;
                // a button keeps the width its label needs - stretching Run as admin
                // across the whole column made it look like the primary action
                if (c is PillButton) continue;
                // the AutoSize collapsible boxes size themselves from their children
                if (c == _basicBox)
                { foreach (Control k in c.Controls) k.Width = w; continue; }
                c.Width = w;
            }

            // The profile buttons share their row, so they have to be re-spaced rather
            // than anchored - anchoring all of them would overlap them. Only the Advanced
            // row is left; Power modes uses cards now, and the Basic row it mirrored is
            // gone with the card that held it.
            RespaceRow(_presetBtns, w);

            if (_fixList != null)
                foreach (Control card in _fixList.Controls) card.Width = _fixList.Width;

            if (_watchList != null)
                foreach (Control line in _watchList.Controls) line.Width = _watchList.Width;
        }

        /// <summary>
        /// Section heading, with an info icon explaining the section itself.
        ///
        /// A rule across the column, then a generous gap, then the title - so a heading
        /// reads as the start of something rather than as one more line of text. The gap
        /// above is deliberately much larger than the gap below: that is what attaches a
        /// heading to the cards under it instead of leaving it floating between two
        /// sections, which is how the old 13px inline label read.
        /// </summary>
        Panel Heading(string text, string sub, string info)
        {
            Panel host = new Panel {
                Width = W, Height = 46, BackColor = Theme.Ink, Margin = new Padding(2, 20, 0, 4)
            };

            float tw;
            using (Graphics g = CreateGraphics()) tw = Theme.TextW(g, text, Theme.Head);

            Label l = new Label {
                Text = text, AutoSize = true, Location = new Point(0, 18),
                Font = Theme.Head, ForeColor = Theme.Text, BackColor = Theme.Ink
            };
            host.Controls.Add(l);

            float subX = tw + 10;
            if (!string.IsNullOrEmpty(info))
            {
                InfoDot d = new InfoDot {
                    Location = new Point((int)(tw + 10), 22), Heading = text, Body = info, BackColor = Theme.Ink
                };
                host.Controls.Add(d);
                subX = tw + 34;
            }

            float sx = subX;
            host.Paint += (s, e) => {
                Graphics g = e.Graphics;
                Theme.Quality(g);
                using (Pen p = new Pen(Theme.Edge, 1f))
                    g.DrawLine(p, 0, 0, host.Width - 4, 0);
                if (!string.IsNullOrEmpty(sub))
                    Theme.Str(g, sub, Theme.Small, Theme.Dim, sx, 24);
            };
            return host;
        }

        /// <summary>
        /// Recolour a heading's title. Insights is the one page that is entirely measured
        /// rather than set - nothing on it writes anything - and the green that means
        /// "this is what you saved" everywhere else marks it as read-only throughout.
        /// </summary>
        static Panel Accent(Panel head)
        {
            foreach (Control c in head.Controls)
            {
                Label l = c as Label;
                if (l != null) l.ForeColor = Theme.Save;
            }
            return head;
        }

        /// <summary>Wraps a collapsible header so it can carry an info icon too.</summary>
        static Panel WithInfo(SectionToggle t, string heading, string info)
        {
            Panel host = new Panel {
                Width = W, Height = t.Height, BackColor = Theme.Ink, Margin = t.Margin
            };
            t.Location = new Point(0, 0);
            t.Width = W - 28;
            t.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            host.Controls.Add(t);
            InfoDot d = new InfoDot {
                Location = new Point(W - 24, (t.Height - 18) / 2),
                Heading = heading, Body = info, BackColor = Theme.Ink,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            host.Controls.Add(d);
            d.BringToFront();
            return host;
        }

        /// <summary>
        /// Which side the settings below write to. Battery is the default; plugged in is
        /// opt-in and says so plainly while it is on, because on that side a change costs
        /// you nothing in runtime and there is no measurement to check it against.
        /// </summary>
        Panel BuildSideSwitch()
        {
            Panel host = new Panel {
                Width = W, Height = 62, BackColor = Theme.Ink, Margin = new Padding(0, 0, 0, 10)
            };

            _sideDc = new PillButton {
                Text = "On battery", Tab = true, Location = new Point(0, 0),
                Size = new Size(128, 30), Selected = true, BackColor = Theme.Ink
            };
            _sideAc = new PillButton {
                Text = "Plugged in", Tab = true, Location = new Point(130, 0),
                Size = new Size(128, 30), BackColor = Theme.Ink
            };
            _sideDc.Click += (s, e) => SetSide(false);
            _sideAc.Click += (s, e) => SetSide(true);
            host.Controls.Add(_sideDc);
            host.Controls.Add(_sideAc);

            _sideNote = new Label {
                Location = new Point(2, 36), Size = new Size(W - 4, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Ink,
                Text = "Editing the battery side. This is what the profiles, the suggestions and the "
                     + "restore point write."
            };
            host.Controls.Add(_sideNote);
            return host;
        }

        void SetSide(bool ac)
        {
            _acMode = ac;
            _sideDc.Selected = !ac; _sideDc.Invalidate();
            _sideAc.Selected = ac;  _sideAc.Invalidate();
            _sideNote.Text = ac
                ? "Changes apply while plugged in."
                : "Changes apply on battery.";
            _sideNote.ForeColor = ac ? Theme.Spend : Theme.Dim;
            LoadValues();
            Log(ac ? "Switched to editing the plugged-in side."
                   : "Switched back to editing the battery side.");
        }

        Card BuildRow(Knob k)
        {
            // 110 was measured against 11.5px labels and 28px controls. Body type is 14px
            // now and the pickers and sliders are 32, so the control sat 4px from the floor
            // of the card with the value label clipped against it.
            // Title, note, the control, then what it currently reads on each side. The
            // last of those used to start at y=84, ten pixels inside a control that now
            // stands 32px tall - so the slider was drawn straight over the top half of it
            // and the values looked sliced in two.
            Card c = new Card { Width = W, Height = 142, Margin = new Padding(0, 0, 0, 10) };
            Row row = new Row { Knob = k, Host = c };

            Label title = new Label {
                Text = k.Label, Location = new Point(18, 14), Size = new Size(W - 200, 22),
                Font = Theme.Section, ForeColor = Theme.Text, BackColor = Theme.Panel,
                AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            c.Controls.Add(title);

            if (k.Hidden)
            {
                Label badge = new Label {
                    Text = "hidden by Windows", AutoSize = true, Font = Theme.Small, ForeColor = Theme.Dim,
                    BackColor = Theme.Panel, Location = new Point(W - 176, 13), Anchor = AnchorStyles.Top | AnchorStyles.Right
                };
                c.Controls.Add(badge);
            }

            InfoDot dot = new InfoDot {
                Location = new Point(W - 34, 12), Heading = k.Label, Body = k.Info, Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            c.Controls.Add(dot);

            Label note = new Label {
                Text = k.Note, Location = new Point(18, 38), Size = new Size(W - 48, 20),
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel,
                AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            c.Controls.Add(note);

            if (k.Choices != null)
            {
                Picker d = new Picker { Location = new Point(18, 62), Size = new Size(320, 32) };
                List<int> keys = new List<int>(k.Choices.Keys);
                keys.Sort();
                foreach (int kv in keys) d.Items.Add(k.Choices[kv]);
                d.Tag2 = keys;
                d.SelectedIndexChanged += (s, e) => {
                    if (_loading) return;
                    List<int> ks = (List<int>)d.Tag2;
                    if (d.SelectedIndex >= 0 && d.SelectedIndex < ks.Count)
                    {
                        _pendingRow = row; _pendingValue = ks[d.SelectedIndex];
                        _commit.Stop(); _commit.Start();
                    }
                };
                c.Controls.Add(d);
                row.Combo = d;
            }
            else
            {
                Slider sl = new Slider {
                    Location = new Point(18, 62), Size = new Size(W - 258, 32),
                    Minimum = k.Min, Maximum = k.Max, Step = (k.Unit == "s" ? 60 : 1),
                    Accent = Theme.Save, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                };
                sl.ValueChanged += (s, e) => {
                    if (row.Value != null) row.Value.Text = PowerCfg.Describe(k, sl.Value);
                    if (_loading) return;
                    _pendingRow = row; _pendingValue = sl.Value;
                    _commit.Stop(); _commit.Start();
                };
                c.Controls.Add(sl);
                row.Slider = sl;

                row.Value = new Label {
                    Text = "--", Location = new Point(W - 226, 64), Size = new Size(70, 26),
                    Font = Theme.Value, ForeColor = Theme.Text, BackColor = Theme.Panel,
                    TextAlign = ContentAlignment.MiddleRight, Anchor = AnchorStyles.Top | AnchorStyles.Right
                };
                c.Controls.Add(row.Value);
            }

            // Two fixed columns rather than one run-on line, so the battery and plugged-in
            // values line up down the whole page and can be compared by eye. Inline they
            // started at a different x on every card, which made them unscannable.
            row.Status = new Label {
                Text = "", Location = new Point(18, 102), Size = new Size(SideCol - 24, 20),
                Font = Theme.Small, ForeColor = Theme.Text, BackColor = Theme.Panel,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            c.Controls.Add(row.Status);

            row.Status2 = new Label {
                Text = "", Location = new Point(SideCol, 102), Size = new Size(W - SideCol - 20, 20),
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            c.Controls.Add(row.Status2);

            _rows.Add(row);
            return c;
        }

        /// <summary>
        /// Bring the window back, from the tray or from a second launch of the shortcut.
        /// Restore before Activate: activating a minimised window leaves it minimised.
        /// </summary>
        /// <summary>
        /// Back from the tray. Everything the poll skipped while hidden is stale by up
        /// to a minute, so it is all brought up to date in one pass here rather than
        /// leaving the window showing last-seen figures until the next tick.
        /// </summary>
        void WakeUi()
        {
            RefreshHistory(true);
            _procs = _procWatch.Sample();
            TrackWindowCpu();
            RefreshReadout();
            RefreshProcesses();
            RefreshOverview();
            RefreshBasic();
            if (_page == "modes") RefreshModes();
            if (_page == "charge") RefreshSessions();
            RefreshBatteryTools();
            UpdateCountdownTimer();
            if (!_fixesSeeded) { _fixesSeeded = true; RefreshFixes(); }
        }

        void ShowFromTray()
        {
            Show();
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            BringToFront();
            Activate();
            WakeUi();
        }

        /// <summary>
        /// Put the window away without quitting - the same thing closing it does, but
        /// said out loud. Everything goes on recording; it simply stops drawing, and
        /// stops the work it was only doing in order to draw.
        /// </summary>
        void HideToTray()
        {
            Hide();
            if (!_saidWhereItWent && _tray != null)
            {
                _saidWhereItWent = true;
                try
                {
                    _tray.ShowBalloonTip(4000, "PowerDial is still running",
                        "It keeps recording here in the notification area. Open it again from the " +
                        "shortcut or this icon, and use Quit PowerDial to close it for good.",
                        ToolTipIcon.Info);
                }
                catch (Exception) { }
            }
        }

        /// <summary>
        /// Wait for a second launch to signal us. On its own thread because WaitOne blocks,
        /// and marshalled back with BeginInvoke because touching the window from a worker
        /// thread is not allowed. Started from OnShown - in the constructor the handle does
        /// not exist yet and BeginInvoke throws.
        /// </summary>
        void ListenForRelaunch()
        {
            bool mine;
            try
            {
                _wake = new System.Threading.EventWaitHandle(
                    false, System.Threading.EventResetMode.AutoReset, WakeEvent, out mine);
            }
            catch (Exception) { return; }

            System.Threading.Thread t = new System.Threading.Thread(delegate ()
            {
                while (true)
                {
                    try { _wake.WaitOne(); } catch (Exception) { return; }
                    if (_quitting) return;
                    try { BeginInvoke(new Action(ShowFromTray)); }
                    catch (Exception) { return; }
                }
            });
            t.IsBackground = true;      // must never hold the process open
            t.Start();
        }

        void BuildTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip { BackColor = Theme.Inset, ForeColor = Theme.Text, ShowImageMargin = false };
            foreach (Preset p in Presets.All)
            {
                Preset local = p;
                menu.Items.Add(p.Friendly ?? p.Name, null, (s, e) => ApplyPreset(local));
            }
            menu.Items.Add("Original settings", null, (s, e) => RestoreBaseline());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open PowerDial", null, (s, e) => ShowFromTray());
            menu.Items.Add("Quit PowerDial", null, (s, e) => Quit());

            // The tray wants the small image from the icon file, not the window's large one
            // scaled down - a 32 px battery squeezed to 16 is a smudge.
            _tray = new NotifyIcon {
                Icon = new Icon(Icon, SystemInformation.SmallIconSize),
                Visible = true, Text = "PowerDial", ContextMenuStrip = menu
            };
            _tray.DoubleClick += (s, e) => ShowFromTray();
            _tray.BalloonTipClicked += (s, e) => { ShowFromTray(); SetPage("advanced"); _root.ScrollControlIntoView(_alertsCard); };
        }

        /// <summary>Actually exit, rather than hide. The tray menu and nothing else.</summary>
        void Quit()
        {
            _quitting = true;
            if (_wake != null) { try { _wake.Set(); } catch (Exception) { } }
            if (_tray != null) _tray.Visible = false;
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !_quitting)
            {
                // Closing and the sidebar's Run in background do the same thing, through
                // the same method, so the balloon and the bookkeeping cannot drift apart.
                e.Cancel = true;
                HideToTray();
                return;
            }
            _quitting = true;
            if (_wake != null) { try { _wake.Set(); } catch (Exception) { } }
            History.SaveOffenders();
            DisposeChargeLimitChecks();
            ReleaseChargeLimit();
            if (_tray != null) _tray.Visible = false;

            // ours to release: three timers, the WMI searchers and the named event
            _poll.Dispose(); _commit.Dispose(); _tick.Dispose();
            _bat.Dispose();
            if (_wake != null) { _wake.Dispose(); _wake = null; }
            if (_tray != null) { _tray.Dispose(); _tray = null; }

            base.OnFormClosing(e);
        }

        // ================================================================= state

        void LoadValues()
        {
            _loading = true;
            try
            {
                foreach (Row r in _rows)
                {
                    // the controls always show the side being edited; the footer shows both
                    int? dc = PowerCfg.Read(r.Knob, true);
                    int? ac = PowerCfg.Read(r.Knob, false);
                    int? v = _acMode ? ac : dc;
                    bool expl = PowerCfg.IsExplicit(r.Knob, !_acMode);

                    // the side being edited is the readable one; the other stays quiet
                    r.Status.Text = "on battery   " + PowerCfg.Describe(r.Knob, dc) +
                                    (!_acMode && !expl ? "   (inherited)" : "");
                    r.Status2.Text = "plugged in   " + PowerCfg.Describe(r.Knob, ac) +
                                     (_acMode && !expl ? "   (inherited)" : "");
                    r.Status.ForeColor = _acMode ? Theme.Dim : Theme.Text;
                    r.Status2.ForeColor = _acMode ? Theme.Text : Theme.Dim;

                    if (!v.HasValue) continue;
                    if (r.Combo != null)
                    {
                        List<int> keys = (List<int>)r.Combo.Tag2;
                        int idx = keys.IndexOf(v.Value);
                        if (idx < 0)
                        {
                            r.Combo.Items.Add(PowerCfg.Describe(r.Knob, v));
                            keys.Add(v.Value);
                            idx = keys.Count - 1;
                        }
                        r.Combo.SelectedIndex = idx;
                    }
                    else if (r.Slider != null)
                    {
                        r.Slider.Value = v.Value;
                        r.Value.Text = PowerCfg.Describe(r.Knob, v);
                    }
                }

            }
            finally { _loading = false; }

            // Which profile the machine now matches, read back from the machine itself.
            // Every history point written from here on carries it.
            RefreshModeCode();

            // The sidebar and the mode cards name that profile too, so they follow the same
            // read rather than waiting for the next poll to catch up.
            RefreshStatus();
            RefreshModes();
        }


        void RefreshProcesses()
        {
            // The sort is the segmented control beside it; the title says what the list is.
            _procLabel.Text = "Running now";
            _btnMem.Selected = !_sortCpu; _btnMem.Invalidate();
            _btnCpu.Selected = _sortCpu; _btnCpu.Invalidate();
            _btnBg.Selected = _bgOnly; _btnBg.Invalidate();

            _procTable.SortByCpu = _sortCpu;
            _procTable.Rows = ProcessWatch.TopBy(_procs, _sortCpu, _bgOnly, 9);
            _procTable.Invalidate();

            int n = 0;
            foreach (ProcInfo p in _procs) if (!_bgOnly || p.Background) n++;
            _procTotals.Text = n + (_bgOnly ? " background" : " total") + " processes  ·  " +
                               (ProcessWatch.TotalMb(_procs, _bgOnly) / 1024.0).ToString("0.00") + " GB  ·  " +
                               ProcessWatch.TotalCpu(_procs, _bgOnly).ToString("0.0") + "% of one core";

            // the cumulative table follows the same background filter
            RefreshOffenders();
        }

        void RefreshOffenders()
        {
            List<ProcInfo> rows = new List<ProcInfo>();
            foreach (Offender o in History.TopOffenders(7, _bgOnly))
                rows.Add(new ProcInfo {
                    Name = o.Name, Instances = 1, Background = o.Background,
                    WorkingSetMb = o.PeakMb, CpuPercent = o.CpuSeconds / 60.0
                });
            _offTable.Rows = rows;
            _offTable.Invalidate();
        }

        /// <summary>Reload the saved history and redraw everything that comes from it.</summary>
        /// <summary>
        /// Change how far back the charts look. Reseeds rather than pushing, because the
        /// watts chart is a rolling buffer - it has to be refilled from history, not nudged.
        /// </summary>
        void SetRange(int minutes)
        {
            _rangeMin = minutes;
            foreach (PillButton b in _rangeBtns) b.Selected = RangeOf(b.Text) == minutes;
            foreach (PillButton b in _rangeBtns) b.Invalidate();
            RefreshHistory(true);
        }

        static int RangeOf(string label)
        {
            if (label == "1h") return 60;
            if (label == "6h") return 360;
            if (label == "24h") return 1440;
            if (label == "7d") return 10080;
            return 0;
        }

        string RangeWord()
        {
            if (_rangeMin == 60) return "the last hour";
            if (_rangeMin == 360) return "the last 6 hours";
            if (_rangeMin == 1440) return "the last 24 hours";
            if (_rangeMin == 10080) return "the last 7 days";
            return "everything recorded";
        }

        // What RefreshHistory last did its arithmetic over. The averages and the summary
        // line only change when a point is appended or the range button moves, but the poll
        // runs four times a minute - and over the All range that arithmetic sorts every
        // recorded point to find its percentiles.
        int _histVersion = -1, _histRange = -1;

        void RefreshHistory(bool seedChart)
        {
            // 0 means everything kept on disk - three months at one point a minute.
            List<HistPoint> pts = History.Recent(_rangeMin > 0 ? _rangeMin : 200000);
            _batChart.SetData(pts);

            // The arithmetic below only changes when a point is appended or the range moves,
            // but the poll runs four times a minute - and over the All range RuntimeAverage
            // sorts every recorded point to find its percentiles. Skip it when the inputs
            // are the same as last time.
            bool changed = seedChart || History.Version != _histVersion || _rangeMin != _histRange;
            _histVersion = History.Version;
            _histRange = _rangeMin;

            if (changed)
            {
                if (seedChart)
                {
                    List<double> w = new List<double>();
                    foreach (HistPoint p in pts) if (!p.Ac && p.W > 0.05) w.Add(p.W);
                    _chartWatts.Seed(w);
                }

                // the average runtime in the header comes from these same recorded points, so
                // it is recomputed here rather than anywhere it could drift out of step
                _avg = RuntimeAverage.From(pts);
                RefreshHistoryLabel(pts);
            }

            // Not inside the guard: this reads what is left in the pack right now, which
            // moves on every poll even when no new point has been recorded. Skipping it
            // froze the header time-left figure between minutes.
            PushAverage();

            RefreshOffenders();
        }

        /// <summary>The one-line summary under the charts.</summary>
        void RefreshHistoryLabel(List<HistPoint> pts)
        {
            History.Stats st = History.Summarise(pts);
            string line = "Showing " + RangeWord() + "   ·   " + st.Points + " minutes recorded";
            if (st.BatteryPoints > 0)
                line += "   ·   " + FmtHours(st.BatteryMinutes / 60.0) + " of it on battery, averaging " +
                        st.AvgWatts.ToString("0.00") + " W (" + st.MinWatts.ToString("0.00") + " to " +
                        st.MaxWatts.ToString("0.00") + ")";
            double? full = _avg.FromFull(_bat.FullChargeMwh);
            if (full.HasValue)
                line += "   ·   " + FmtHours(full.Value) + " from a full charge at that average";
            long bytes = History.DiskBytes();
            line += "   ·   " + (bytes / 1024.0).ToString("0") + " KB on disk";
            _histLabel.Text = line;
        }

        /// <summary>
        /// Turn the measured average draw into the figures the header shows. Kept apart
        /// from RefreshHistory because the capacity it divides into comes from the battery
        /// poll, which runs four times a minute against history's once.
        /// </summary>
        void PushAverage()
        {
            if (_readout == null) return;
            _readout.Avg = _avg;
            _readout.AvgFromFull = _avg.FromFull(_bat.FullChargeMwh);
            _readout.AvgLeft = _avg.Left(_bat.RemainingMwh);
            _readout.AvgBest = _avg.Best(_bat.FullChargeMwh);
            _readout.AvgWorst = _avg.Worst(_bat.FullChargeMwh);
            _readout.Invalidate();
        }

        /// <summary>Write one history point a minute. Anything faster is noise and disk churn.</summary>
        /// <summary>
        /// Is the minute record due on this tick?
        ///
        /// Asked before the process sample so that, while hidden, the sample is taken
        /// only on the tick that is about to need it. MaybeRecord applies the same test
        /// again - it is a comparison against a timestamp, not work worth caching, and
        /// having one definition of "a minute has passed" is worth more than saving it.
        /// </summary>
        bool DueToRecord()
        {
            return _lastHistory == DateTime.MinValue ||
                   (DateTime.UtcNow - _lastHistory).TotalSeconds >= 60;
        }

        void MaybeRecord()
        {
            if (Machine.HasBattery && !_bat.StatusValid) return;
            DateTime now = DateTime.UtcNow;
            if (_lastHistory != DateTime.MinValue && (now - _lastHistory).TotalSeconds < 60) return;
            double interval = _lastHistory == DateTime.MinValue ? 60 : (now - _lastHistory).TotalSeconds;
            _lastHistory = now;

            bool draining = !_bat.OnAc && _bat.Watts.HasValue && _bat.Watts.Value > 0.05;
            HistPoint p = new HistPoint {
                T = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                W = draining ? Math.Round(_bat.Watts.Value, 3) : 0,
                Pct = _bat.PercentOfFull,
                Ac = _bat.OnAc,
                Cpu = Math.Round(ProcessWatch.TotalCpu(_procs, false), 1),
                BgMb = Math.Round(ProcessWatch.TotalMb(_procs, true), 0),
                M = _modeCode,
                Top = TopSummary(),
                E = _bat.RemainingMwh,
                S = _segment,
                F = Machine.HasBattery && _bat.CapacityReadAt.HasValue &&
                    (now - _bat.CapacityReadAt.Value).TotalHours <= 6 ? _bat.FullChargeMwh : null,
                D = Machine.HasBattery && BatteryMonitor.OriginalDesignMwh > 0 ? BatteryMonitor.OriginalDesignMwh : null
            };
            History.Append(p, _procs, interval > 90 ? 0 : interval);
            RecordForAlerts(p);

            // Saving is best-effort by design, but a failure used to be invisible. Anything
            // that could not be written says so here, once per distinct reason.
            List<string> problems = Diag.Drain();
            if (problems != null)
            {
                foreach (string line in problems) Log(line);
            }

            // Recording and alert baselines continue in the tray. Expensive history
            // parsing, comparison sorting and card layouts wait until someone can see them.
            if (Visible && WindowState != FormWindowState.Minimized)
            {
                if (draining) _chartWatts.Push(p.W);
                RefreshHistory(false);
                if (_page == "overview" || _page == "results") RefreshBasic();
                if (_page == "overview") RefreshOverview();
                if (_page == "charge") { RefreshSessions(); RefreshBatteryCare(); }
                if (_page == "health") RefreshBatteryCare();
            }
        }

        string TopSummary()
        {
            List<ProcInfo> top = ProcessWatch.TopBy(_procs, true, false, 3);
            string s = "";
            foreach (ProcInfo p in top)
            {
                if (s.Length > 0) s += "|";
                s += p.Name + " " + p.CpuPercent.ToString("0.0", CultureInfo.InvariantCulture);
            }
            return s;
        }

        /// <summary>Record this poll's CPU and drop anything older than the draw window.</summary>
        void TrackWindowCpu()
        {
            DateTime now = DateTime.UtcNow;
            double secs = _lastPoll == DateTime.MinValue ? 0 : (now - _lastPoll).TotalSeconds;
            _lastPoll = now;
            if (secs <= 0.5 || secs > 300) return;      // first poll, or we were asleep

            Dictionary<string, double> core = new Dictionary<string, double>();
            foreach (ProcInfo p in _procs)
            {
                if (p.CpuPercent <= 0.05) continue;
                core[p.Name] = p.CpuPercent / 100.0 * secs;
            }
            _window.Add(new PollCpu { At = now, Core = core });

            while (_window.Count > 0 &&
                   (now - _window[0].At).TotalSeconds > _bat.WindowSeconds + 5)
                _window.RemoveAt(0);
        }

        /// <summary>What burned the most CPU across the retained window, core-seconds.</summary>
        List<KeyValuePair<string, double>> WindowTop(int take)
        {
            Dictionary<string, double> sum = new Dictionary<string, double>();
            foreach (PollCpu s in _window)
                foreach (KeyValuePair<string, double> kv in s.Core)
                {
                    double had;
                    sum.TryGetValue(kv.Key, out had);
                    sum[kv.Key] = had + kv.Value;
                }

            List<KeyValuePair<string, double>> list = new List<KeyValuePair<string, double>>(sum);
            list.Sort(delegate (KeyValuePair<string, double> a, KeyValuePair<string, double> b)
            { return b.Value.CompareTo(a.Value); });
            if (list.Count > take) list.RemoveRange(take, list.Count - take);
            return list;
        }

        /// <summary>
        /// Start the draw measurement over. Every setting change has to do this or the next
        /// reading averages across the change, and the countdown in the header has to
        /// restart with it or it counts down to a reading that is not coming.
        /// </summary>
        void ResetDrawWindow()
        {
            _batteryPolicy.ResetWindow();
            _bat.ResetWindow();
            _spark.Clear();
            _window.Clear();
            _windowStart = DateTime.UtcNow;
            if (_readout != null) _readout.MeasuringLeft = _bat.WindowSeconds;
            UpdateCountdownTimer();
        }

        void PushSample()
        {
            if (!_bat.OnAc && _bat.Watts.HasValue && _bat.Watts.Value > 0)
            {
                _spark.Push(_bat.Watts.Value);
            }
        }

        static string FmtHours(double h)
        {
            int t = (int)Math.Round(Math.Max(0, h) * 60);
            return (t / 60) + "h " + (t % 60).ToString("00") + "m";
        }

        void RefreshAnalytics()
        {
            RefreshBatteryCare();
            _barHealth.Segments.Clear();

            if (!_bat.FullChargeMwh.HasValue)
            {
                // Plenty of machines simply do not report this. Saying so is better than a
                // blank card, and much better than a made-up percentage.
                _healthPct.Text = "Capacity unavailable";
                _healthNote.Text = "A full-charge reading from Windows is needed to estimate wear.";
                _barHealth.Invalidate();
                return;
            }

            double usable = _bat.FullChargeMwh.Value / 1000.0;
            double design = BatteryMonitor.OriginalDesignMwh / 1000.0;
            double lost = Math.Max(0, design - usable);
            _barHealth.Segments.Add(new Segment { Name = "Available", Value = usable, Color = Theme.Save });
            _barHealth.Segments.Add(new Segment { Name = "Lost", Value = lost, Color = Theme.Spend });

            if (design > 0.01)
            {
                double pct = 100.0 * usable / design;
                _healthPct.Text = pct.ToString("0") + "% of its original capacity";
                _healthPct.ForeColor = pct >= 80 ? Theme.Text : (pct >= 60 ? Theme.Spend : Theme.Alert);
            }
            else
            {
                _healthPct.Text = usable.ToString("0.0") + " Wh";
                _healthPct.ForeColor = Theme.Text;
            }

            string note = design > 0 ? $"Full charge {usable:0.0} Wh   ·   Original {design:0.0} Wh"
                                     : "Original capacity unavailable. Windows reports the current full-charge estimate.";
            if (lost > 0 && _bat.Watts.HasValue && _bat.Watts.Value > 0.1)
                note += $"\nEstimated runtime lost at {_bat.Watts.Value:0.0} W: {FmtHours(lost / _bat.Watts.Value)}.";
            _healthNote.Text = note;

            _barHealth.Invalidate();
        }

        void RefreshReadout()
        {
            _readout.HasBattery = Machine.HasBattery;
            _readout.OnAc = _bat.OnAc;
            _readout.Charging = _bat.Charging;
            _readout.Watts = _bat.Watts;
            _readout.WindowSeconds = _bat.WindowSeconds;
            // the window restarts on every setting change, so count from that moment
            if (_bat.Watts.HasValue) { _windowStart = DateTime.MinValue; _readout.MeasuringLeft = 0; }
            else
            {
                if (_windowStart == DateTime.MinValue) _windowStart = DateTime.UtcNow;
                int left = _bat.WindowSeconds - (int)(DateTime.UtcNow - _windowStart).TotalSeconds;
                _readout.MeasuringLeft = Math.Max(0, left);
            }
            _readout.Remaining = _bat.HoursRemaining;
            _readout.ChargePct = _bat.PercentOfFull;
            _readout.Health = _bat.HealthPercent;
            _readout.Mwh = _bat.RemainingMwh;
            _readout.FullMwh = _bat.FullChargeMwh;
            PushAverage();
            _readout.Invalidate();
            RefreshStatus();
            RefreshAnalytics();
            RefreshContributors();

            string tip = "PowerDial  " + (_bat.OnAc ? "on AC" :
                (_bat.Watts.HasValue ? _bat.Watts.Value.ToString("0.0") + " W" : "measuring")) +
                "  " + _bat.PercentOfFull + "%";
            if (_tray != null) _tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        /// <summary>
        /// The battery summary in the sidebar, which is on screen whichever section is.
        ///
        /// Charge, what is left and the mode in effect used to be spread across a pinned
        /// header, a card and a status line, and the header and the card could state the
        /// time left a minute apart. One block, one statement, visible everywhere.
        /// </summary>
        void RefreshStatus()
        {
            if (_status == null) return;
            _status.HasBattery = Machine.HasBattery;
            _status.OnAc = _bat.OnAc;
            _status.ChargePct = _bat.PercentOfFull;

            // Only the measured average earns a figure here. The live 60-second reading
            // answers "what am I drawing this minute", which swings by several watts.
            _status.HoursLeft = _bat.OnAc ? null : _avg.Left(_bat.RemainingMwh);

            Preset p = Presets.ByCode(_modeCode);
            _status.Mode = p == null ? "Custom settings" : (p.Friendly ?? p.Name);

            _status.Describe();
            _status.Invalidate();
        }

        /// <summary>
        /// The contributors list: core-seconds per process across the measurement window,
        /// drawn as a share bar. No watt figures, on purpose - see the info text.
        /// </summary>
        void PaintContributors(Graphics g)
        {
            Theme.Quality(g);
            g.Clear(Theme.Panel);

            List<KeyValuePair<string, double>> top = WindowTop(4);
            if (top.Count == 0)
            {
                Theme.Str(g, _bat.OnAc
                    ? "nothing timed yet - readings only happen on battery"
                    : "collecting - the first window takes " + _bat.WindowSeconds + " seconds",
                    Theme.Small, Theme.Dim, 0, 2);
                return;
            }

            // Bars are scaled against the busiest process, not against the total: this ranks
            // what was working, and a share-of-total bar would read as a share of the watts.
            double max = top[0].Value;
            if (max <= 0) max = 1;

            const int NameW = 150;                 // name column, then the bar, then the figure
            const int FigW = 58;
            int barMax = Math.Max(20, _contribList.Width - NameW - FigW - 12);

            int y = 0;
            int rank = 0;
            foreach (KeyValuePair<string, double> kv in top)
            {
                Theme.Str(g, kv.Key, Theme.Body, Theme.Text, 0, y);

                // A process with no window of its own is the easy one to miss, so it is
                // marked - quietly, because it is a label and not a verdict.
                if (IsBackground(kv.Key))
                {
                    float nx = g.MeasureString(kv.Key, Theme.Body).Width;
                    if (nx < NameW - 26)
                        Theme.Str(g, "bg", Theme.Small, Theme.Mute, nx + 4, y + 3);
                }

                // An empty track behind the bar, so a short bar still reads as a short bar
                // rather than as a rendering that has not finished.
                Theme.FillRound(g, new Rectangle(NameW, y + 6, barMax, 10), 3, Theme.Inset);
                int barW = (int)Math.Round(kv.Value / max * barMax);
                if (barW < 2) barW = 2;

                // Amber is energy leaving, and it only means that if it is spent on the one
                // actually spending it. Every row in this list used to be amber, which made
                // four ordinary processes look like four problems and drained the accent of
                // the meaning it exists to carry. The busiest gets it; the rest are neutral.
                Theme.FillRound(g, new Rectangle(NameW, y + 6, barW, 10), 3,
                                rank == 0 ? Theme.Spend : Theme.Data);

                Theme.StrRight(g, kv.Value.ToString("0.0") + "s", Theme.Small, Theme.Dim,
                               _contribList.Width, y + 2);
                y += 22;
                rank++;
            }
        }

        /// <summary>Did any instance of this executable own a window at the last sample?</summary>
        bool IsBackground(string name)
        {
            if (_procs == null) return false;
            foreach (ProcInfo pi in _procs)
                if (pi != null && pi.Name == name) return pi.Background;
            return false;
        }

        void RefreshContributors()
        {
            if (_contribList == null) return;
            int secs = 0;
            if (_window.Count > 0)
                secs = (int)Math.Round((DateTime.UtcNow - _window[0].At).TotalSeconds);
            // Plain language, and the same sentence the Overview card uses: this measures
            // processor time, and the app refuses to split measured watts across processes.
            _contribNote.Text = secs > 0
                ? "Processor time used over the last " + secs + " seconds. CPU time is not app energy."
                : "Processor time used over the measured window. CPU time is not app energy.";

            // The measured figure the list is describing. Only ever the reading itself: the
            // section refuses to split it across processes, so it must not look split.
            if (_wattsTotal != null)
            {
                if (_bat.OnAc) _wattsTotal.Text = "on power - nothing to measure";
                else if (!_bat.Watts.HasValue) _wattsTotal.Text = "measuring the first window";
                else _wattsTotal.Text = _bat.Watts.Value.ToString("0.0") + " W measured over " + secs + "s";
            }
            _contribList.Invalidate();
        }

        void RefreshWatch()
        {
            List<Finding> f = GpuWatch.Check();
            bool changed = !RefreshState.SameFindings(_findings, f);
            _findings = f;          // the advisor reuses these rather than re-enumerating
            if (changed)
            {
                List<Control> old = new List<Control>();
                foreach (Control control in _watchList.Controls) old.Add(control);
                _watchList.Controls.Clear();
                foreach (Control control in old) control.Dispose();
                int y = 0;
                foreach (Finding item in f)
                {
                    Finding local = item;
                    Panel line = new Panel {
                        Location = new Point(0, y), Size = new Size(_watchList.Width, 22),
                        BackColor = Theme.Panel, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                    };
                    line.Paint += (s, e) => {
                        Graphics g = e.Graphics;
                        Theme.Quality(g);
                        g.Clear(Theme.Panel);
                        Color c = local.Informational ? Theme.Dim : (local.Ok ? Theme.Save : Theme.Alert);
                        string glyph = local.Informational ? "-" : (local.Ok ? Theme.GlyphCheck : Theme.GlyphWarn);
                        Theme.Str(g, glyph, local.Informational ? Theme.Small : Theme.IconSmall, c, 0, 3);
                        Theme.Str(g, local.Name, Theme.Body, local.Ok ? Theme.Text : Theme.Alert, 22, 2);
                        Color dc = local.Ok ? Theme.Dim : Theme.Alert;
                        if (local.Informational) dc = Theme.Dim;
                        Theme.StrRight(g, local.Detail, Theme.Small, dc, line.Width, 3);
                    };
                    _watchList.Controls.Add(line);
                    y += 22;
                }

                _watchList.Height = Math.Max(22, y);
                _watchButtons.Top = _watchList.Bottom + 8;
            }

            int flagged = 0;
            foreach (Finding fi in f) if (!fi.Ok) flagged++;
            double? total = GpuWatch.TotalCost(f);

            // On a desktop or a single-GPU laptop there is no graphics chip to put to
            // sleep, so the card is its title and that one sentence - not a list of
            // informational lines and two buttons about a problem this PC cannot have.
            bool nothingToWatch = flagged == 0 &&
                (Machine.Discrete == null || !Machine.Hybrid || !Machine.IsPortable);
            _watchList.Visible = !nothingToWatch;
            _watchButtons.Visible = !nothingToWatch;
            _watchCard.Height = nothingToWatch ? _watchSummary.Bottom + 14 : _watchButtons.Bottom + 12;

            if (flagged == 0)
            {
                GpuInfo d = Machine.Discrete;
                _watchSummary.Text = nothingToWatch
                    ? "No switchable graphics chip on this PC - nothing to keep asleep"
                    : "Nothing is holding the discrete graphics chip awake";
                _watchSummary.ForeColor = d == null ? Theme.Dim : Theme.Save;
            }
            else if (total.HasValue && total.Value > 0)
            {
                _watchSummary.Text = flagged + " item(s) can hold the GPU awake, costing about " +
                                     total.Value.ToString("0.0") + " W";
                _watchSummary.ForeColor = Theme.Alert;
            }
            else
            {
                _watchSummary.Text = flagged + " item(s) can hold the discrete GPU awake " +
                                     "(cost not yet measured on this PC)";
                _watchSummary.ForeColor = Theme.Alert;
            }
            _root.PerformLayout();
        }

        /// <summary>
        /// Rebuild the suggestion list from what the machine currently looks like. Called
        /// on startup and after anything changes, not on the poll timer: it re-reads every
        /// setting and would otherwise rebuild a dozen controls every fifteen seconds.
        /// </summary>
        void RefreshFixes()
        {
            List<Suggestion> scanned = Advisor.Scan(_bat, _procs, _findings, _fixChecks.Items);
            bool changed = !_fixRowsBuilt || !RefreshState.SameSuggestions(_fixes, scanned);
            _fixes = scanned;
            if (changed)
            {
                _fixRowsBuilt = true;
                // Rows are disposed, not just dropped: Controls.Clear leaves every old row and
                // its button, label and info dot alive with their handles, once per scan. Later
                // rather than now, because the scan is often running inside the Click of a
                // button on one of those rows, which still has its own mouse-up to finish.
                List<Control> old = new List<Control>();
                foreach (Control c in _fixList.Controls) old.Add(c);
                _fixList.Controls.Clear();
                if (old.Count > 0)
                {
                    if (IsHandleCreated)
                        BeginInvoke((Action)delegate { foreach (Control c in old) c.Dispose(); });
                    else
                        foreach (Control c in old) c.Dispose();
                }

                int y = 0;
                foreach (Suggestion s in _fixes)
                {
                    // Height comes back from the row rather than being assumed: the detail
                    // sentence wraps to two lines on most of these and three on a few.
                    Panel built = BuildFix(s, y);
                    _fixList.Controls.Add(built);
                    y += built.Height;
                }

                _fixList.Height = Math.Max(1, y);
                _fixList.Visible = _fixes.Count > 0;
            }

            int applicable = 0;
            foreach (Suggestion s in _fixes) if (s.CanApply) applicable++;
            _fixApplyAll.Visible = applicable > 1;
            _fixApplyAll.Text = applicable == 2 ? "Apply both" : "Apply all " + applicable;

            // The time of the scan, beside the button that runs one - otherwise pressing
            // Check again on a clean PC changed nothing on screen and read as broken.
            _fixWhen.Text = "Checked " + DateTime.Now.ToShortTimeString();

            int advisory = _fixes.Count - applicable;
            if (_fixes.Count == 0)
            {
                _fixSummary.ForeColor = Theme.Save;
                if (Machine.HasBattery)
                {
                    _fixSummary.Text = "Nothing left to change";
                    _fixSub.Text = "All available checks passed.";
                }
                else
                {
                    _fixSummary.Text = "No battery, so there is no runtime to extend";
                    _fixSub.Text = "Showing checks available on this PC.";
                }
            }
            else
            {
                _fixSummary.ForeColor = Theme.Spend;
                _fixSummary.Text = _fixes.Count + " thing" + (_fixes.Count == 1 ? "" : "s") + " worth changing";
                string sub = "Most important first. Changes apply on battery.";
                if (applicable == 0)
                    sub = "Review these apps in Windows settings.";
                else if (advisory > 0)
                    sub = applicable + " can be applied from here; " + advisory +
                          (advisory == 1 ? " needs" : " need") + " changing in Windows. Most important first.";
                _fixSub.Text = sub;
            }

            // Apply's label just changed and it may have just appeared or gone, so the
            // row is measured and placed again rather than nudged.
            LayOutFixButtons();
            _fixChecks.Fit();
            FitFixCard();
        }

        /// <summary>Stack the check list under whatever is above it, and size the card to end
        /// just after it.</summary>
        void FitFixCard()
        {
            if (_fixCard == null || _fixChecks == null) return;
            int top = _fixes.Count > 0 ? _fixList.Bottom + 12 : _fixSub.Bottom + 18;
            if (_fixChecks.Top != top) _fixChecks.Top = top;
            if (_fixButtons != null) _fixButtons.Top = _fixChecks.Bottom + 16;
            int h = (_fixButtons != null ? _fixButtons.Bottom : _fixChecks.Bottom) + 18;
            if (_fixCard.Height != h)
            {
                _fixCard.Height = h;
                _root.PerformLayout();
            }
        }

        /// <summary>
        /// Apply and Check again, sized to their labels and placed at the right margin.
        ///
        /// Apply's label counts the findings ("Apply both", "Apply every fix"), so it is
        /// not a fixed width; and this runs on resize as well as on build, because the
        /// card grows with the window and anchors alone would not re-measure the text.
        /// </summary>
        void LayOutFixButtons()
        {
            if (_fixButtons == null || _fixApplyAll == null || _fixRecheck == null || _fixWhen == null) return;

            const int Pad = 34;
            const int Gap = 10;
            const int H = 36;

            int wR, wA, wW;
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Theme.Quality(g);
                wR = (int)Math.Ceiling(Theme.TextW(g, _fixRecheck.Text, Theme.Title)) + Pad + 18;
                wA = (int)Math.Ceiling(Theme.TextW(g, _fixApplyAll.Text, Theme.Title)) + Pad + 18;
                wW = (int)Math.Ceiling(Theme.TextW(g, _fixWhen.Text ?? "", Theme.Small)) + 4;
            }

            // Laid out right to left. When there is nothing to apply, Check again takes the
            // margin on its own rather than leaving the hole where Apply used to be.
            int total = wR + (_fixApplyAll.Visible ? Gap + wA : 0) + (wW > 4 ? 14 + wW : 0);
            int x = total;
            _fixRecheck.SetBounds(x - wR, 0, wR, H);
            x -= wR + Gap;
            if (_fixApplyAll.Visible)
            {
                _fixApplyAll.SetBounds(x - wA, 0, wA, H);
                x -= wA + Gap;
            }
            _fixWhen.SetBounds(0, 0, Math.Max(0, wW), H);

            // The row closes the card, under the check list - its top is FitFixCard's to
            // set, because it follows whatever the list above it grew to.
            _fixButtons.SetBounds(_fixCard.Width - 20 - total, _fixButtons.Top, total, H);

            // The verdict has the top row to itself.
            _fixSummary.Width = Math.Max(80, _fixCard.Width - 20 - _fixSummary.Left);
        }

        /// <summary>
        /// One suggestion, as a row of the suggestions card.
        ///
        /// A row divided by a rule, not a card inside the card: a box in a box said
        /// "separate thing" twice over and spent a border, a fill and a radius on saying it.
        /// </summary>
        Panel BuildFix(Suggestion s, int y)
        {
            Suggestion local = s;
            int w = _fixList.Width;
            Panel c = new Panel {
                Location = new Point(0, y), Size = new Size(w, 100), BackColor = Theme.Panel,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            // left 22px clear for the mark painted below
            Label title = new Label {
                Text = s.Title, Location = new Point(22, 14), Size = new Size(w - 60, 22),
                Font = Theme.Title, ForeColor = Theme.Text, BackColor = Theme.Panel,
                AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            c.Controls.Add(title);

            InfoDot dot = new InfoDot {
                Location = new Point(w - 24, 15), Heading = s.Title, Body = s.Info,
                BackColor = Theme.Panel, Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            c.Controls.Add(dot);

            // Measured, not boxed at 32px. The detail is a full sentence explaining what
            // is wrong and what the change costs, and the longer ones ran past it.
            int detailW = w - 22 - 40;
            int detailH;
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics mg = Graphics.FromImage(bmp))
            {
                Theme.Quality(mg);
                detailH = (int)Math.Ceiling(Theme.WrapHeight(mg, s.Detail, Theme.Small, detailW));
            }

            Label detail = new Label {
                Text = s.Detail, Location = new Point(22, 40), Size = new Size(detailW, Math.Max(18, detailH + 2)),
                Font = Theme.Small, ForeColor = Theme.Dim, BackColor = Theme.Panel, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            c.Controls.Add(detail);

            // The button on the right, against the margin, and the before/after it will
            // produce on the left of it. Reading order runs statement, consequence, then
            // the control that causes it.
            int rowY = detail.Bottom + 10;
            c.Height = rowY + 32 + 16;

            int actW = ButtonWidth(s.ActionLabel);
            PillButton act = new PillButton {
                Text = s.ActionLabel, Location = new Point(w - actW, rowY), Size = new Size(actW, 32),
                Primary = s.CanApply, BackColor = Theme.Panel,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            PillButton actLocal = act;
            act.Click += (o, e) => ApplyFix(local, actLocal);
            c.Controls.Add(act);

            // The anchored button moves on resize, and what is painted beside it has to
            // follow; a Panel does not repaint itself on resize unless asked.
            c.Resize += (o, e) => c.Invalidate();

            // the rule, the mark, the saving and the before/after, painted rather than laid
            // out so they sit hard against whatever is beside them whatever length they are
            c.Paint += (o, e) => {
                Graphics g = e.Graphics;
                Theme.Quality(g);

                using (Pen rule = new Pen(Theme.Edge, 1f))
                    g.DrawLine(rule, 0, 0, c.Width, 0);

                // Amber dot: PowerDial can write this. Hollow ring: Windows has to.
                if (local.CanApply)
                    using (SolidBrush b = new SolidBrush(Theme.Spend))
                        g.FillEllipse(b, 3, 21, 8, 8);
                else
                    using (Pen ring = new Pen(Theme.Spend, 1.6f))
                        g.DrawEllipse(ring, 3, 21, 8, 8);

                if (local.Gain.HasValue && local.Gain.Value > 0.05)
                    Theme.StrRight(g, "~" + local.Gain.Value.ToString("0.0") + " W", Theme.Value, Theme.Save, c.Width - 32, 12);

                // Now in amber, then in green: the app's two accents already mean energy
                // leaving and energy kept, which is exactly what the two values are.
                if (local.Kind != FixKind.Advisory)
                {
                    const string Arrow = "   →   ";
                    float right = actLocal.Left - 16;
                    float ty = actLocal.Top + 8;
                    float wThen = Theme.TextW(g, local.ThenText, Theme.Small);
                    float wArrow = Theme.TextW(g, Arrow, Theme.Small);
                    float wNow = Theme.TextW(g, local.NowText, Theme.Small);
                    float x0 = right - wThen - wArrow - wNow;
                    if (x0 > 64)
                    {
                        Theme.Str(g, "Now", Theme.Small, Theme.Mute, x0 - Theme.TextW(g, "Now ", Theme.Small), ty);
                        Theme.Str(g, local.NowText, Theme.Small, Theme.Spend, x0, ty);
                        Theme.Str(g, Arrow, Theme.Small, Theme.Mute, x0 + wNow, ty);
                        Theme.Str(g, local.ThenText, Theme.Small, Theme.Save, x0 + wNow + wArrow, ty);
                    }
                }
            };

            return c;
        }

        static int ButtonWidth(string text)
        {
            // PillButton centres its own text, so it only needs to be wide enough not to clip
            return Math.Max(120, Math.Min(240, 22 + text.Length * 8));
        }

        // ================================================================= actions

        /// <summary>
        /// Carry out one suggestion. Advisory ones open a Windows page instead of writing
        /// anything, and say so in the log rather than claiming a fix.
        /// </summary>
        void ApplyFix(Suggestion s, PillButton btn)
        {
            // Advisory just opens a Windows page - that returns at once, and a spinner on
            // something instantaneous reads as a glitch rather than as progress.
            if (s.Kind == FixKind.Advisory)
            {
                string aerr = Advisor.Apply(s);
                if (aerr != null) { Log("Could not open Windows settings: " + aerr); }
                else Log("Opened Windows settings for: " + s.Title);
                return;     // nothing changed here, so nothing to re-read
            }

            RunBusy(btn, delegate
            {
                PauseAutomation("Manual setting change");
                string err = Advisor.Apply(s);
                if (err != null) { Log(s.Title + " - failed: " + err); }
                else Log(s.Title + " - done (" + s.NowText + " to " + s.ThenText + ")");

                ResetDrawWindow();
                LoadValues(); RefreshWatch(); RefreshFixes();
            });
        }

        /// <summary>
        /// Everything on the list that this app can actually write, in one go. Confirmed
        /// first, because several settings at once is a bigger step than nudging a slider
        /// and the whole point of the restore point is that surprises are recoverable.
        /// </summary>
        void ApplyAllFixes()
        {
            List<Suggestion> doable = new List<Suggestion>();
            foreach (Suggestion s in _fixes) if (s.CanApply) doable.Add(s);
            if (doable.Count == 0) return;

            string what = "";
            foreach (Suggestion s in doable) what += "   ·  " + s.Title + "\n";

            int advisory = _fixes.Count - doable.Count;
            string tail = advisory > 0
                ? "\n" + advisory + " other suggestion(s) need doing in Windows and are not included.\n"
                : "";

            DialogResult r = MessageBox.Show(
                "Apply " + doable.Count + " change(s)?\n\n" + what + tail +
                "\nThe battery side only. Your plugged-in settings are not touched, and " +
                "Restore original settings puts all of this back.",
                "Make it last longer", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (r != DialogResult.OK) return;

            WriteFixes(doable, _fixApplyAll);
        }

        /// <summary>
        /// Carry out a list of suggestions. The single place that happens for more than one
        /// at a time: the one button in Basic and Apply-every-fix in Advanced are the same
        /// work, and were the same twenty lines written twice.
        /// </summary>
        void WriteFixes(List<Suggestion> doable, PillButton on)
        {
            PauseAutomation("Manual setting changes");
            // The only "before" a saving can ever be measured against, taken before anything
            // changes.
            if (_avg.Known)
                Config.MarkOptimised(_avg.Watts, _avg.Minutes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            BeginBusy(on, doable.Count + 1);
            int ok = 0, fail = 0;
            foreach (Suggestion s in doable)
            {
                BusyStep();
                string err = Advisor.Apply(s);
                if (err != null) { Log("   " + s.Title + ": " + err); fail++; }
                else { Log("   " + s.Title + " -> " + s.ThenText); ok++; }
            }
            Log("Applied " + ok + " suggestion(s)" + (fail > 0 ? ", " + fail + " failed" : "") + ".");

            // Whether this still matches a whole profile is for RefreshModeCode to say, once
            // LoadValues below has it read the machine back - not for this method to assume.
            ResetDrawWindow();
            BusyStep();
            LoadValues(); RefreshWatch(); RefreshFixes();
            EndBusy();
            RefreshBasic();
        }

        void ApplyKnob(Row row, int value)
        {
            PauseAutomation("Manual setting change");
            bool dc = !_acMode;
            string side = dc ? "on battery" : "plugged in";
            string err = PowerCfg.Write(row.Knob, value, dc);
            if (err != null)
            {
                Log("Could not change " + row.Knob.Label + " " + side + ": " + err);
            }
            else
            {
                // read the same side straight back - never claim a write we have not confirmed
                int? back = PowerCfg.Read(row.Knob, dc);
                if (back.HasValue && back.Value == value)
                    Log(row.Knob.Label + " " + side + " set to " + PowerCfg.Describe(row.Knob, value));
                else
                    Log(row.Knob.Label + " " + side + " did not stick - it reads back as " +
                        PowerCfg.Describe(row.Knob, back));

                // only a battery-side change invalidates the draw measurement
                if (dc) ResetDrawWindow();
            }
            LoadValues();
            RefreshFixes();
        }


        /// <summary>
        /// Write one profile to the battery side, verifying every value as it goes.
        ///
        /// The single place a profile is applied. Basic mode and Advanced both come through
        /// here - the same click handler BuildProfileRow wires up for both rows, plus the
        /// tray menu via ApplyPreset - so the read-back that invariant 3 requires cannot be
        /// forgotten in one of them, and "how a profile is applied" has one definition.
        /// </summary>
        /// <param name="p">the profile</param>
        /// <param name="on">the button to spin while it runs, or null from the tray menu</param>
        bool WriteProfile(Preset p, PillButton on, bool automated = false)
        {
            if (_powerBusy) return false;
            if (!automated) PauseAutomation("Manual mode selection");
            string label = p.Friendly ?? p.Name;
            Log("Applying " + label + "...");

            // Note what it was drawing first: the only "before" a saving can be measured
            // against, and it has to be taken before anything changes.
            if (_avg.Known)
                Config.MarkOptimised(_avg.Watts, _avg.Minutes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            BeginBusy(on, p.Values.Count + 1);
            int ok = 0, fail = 0;
            foreach (KeyValuePair<string, int> kv in p.Values)
            {
                Knob k = PowerCfg.Find(kv.Key);
                if (k == null || !PowerCfg.Exists(k)) continue;
                AutomaticChange automatic = automated ? Config.Current.BatteryState.Undo : null;
                if (automated && (automatic == null || !automatic.Before.ContainsKey(kv.Key))) continue;
                BusyStep();
                string err = automated
                    ? PowerCfg.WriteAutomaticDc(k, automatic.Before[kv.Key], kv.Value, automatic.Scheme)
                    : PowerCfg.WriteDc(k, kv.Value);
                if (err != null) { Log("   could not set " + k.Label + ": " + err); fail++; continue; }
                int? back = automated ? PowerCfg.ReadInScheme(k, true, automatic.Scheme) : PowerCfg.Read(k, true);
                if (back.HasValue && back.Value == kv.Value) { Log("   " + k.Label + " -> " + PowerCfg.Describe(k, kv.Value)); ok++; }
                else { Log("   " + k.Label + " did not stick"); fail++; }
            }
            Log(label + ": " + ok + " changed" + (fail > 0 ? ", " + fail + " failed" : "") + ".");

            // Selected is set by RefreshModeCode below (via LoadValues), from what the
            // machine reads back - not assumed here just because this is the profile that
            // was requested. A partly-failed write should not show as if it fully landed.
            ResetDrawWindow();
            BusyStep();
            LoadValues(); RefreshWatch(); RefreshFixes();
            EndBusy();
            RefreshBasic();
            return fail == 0;
        }

        /// <summary>Applied from the tray menu, which has no button of its own to spin.</summary>
        void ApplyPreset(Preset p)
        {
            WriteProfile(p, null);
        }

        void RestoreBaseline()
        {
            // No button to spin: this is the tray menu's route, and the menu is gone by
            // the time the work starts. BeginBusy takes null.
            RestoreBaseline(null);
        }

        /// <summary>
        /// Put every setting back as it was before the app ran.
        ///
        /// Takes the button that asked, because there are three of them now - Advanced,
        /// the tray menu and the Default card on Power modes - and the progress arc has to
        /// spin on the one that was actually pressed rather than on a button two pages away.
        /// </summary>
        void RestoreBaseline(PillButton on)
        {
            BaselineFile bf = Baseline.Load();
            string when = bf.CapturedUtc == "(none)" ? "the tuning session" : bf.CapturedUtc + " UTC";
            int withAc = 0;
            foreach (BaselineEntry e in bf.Entries) if (e.AcValue.HasValue) withAc++;
            string acLine = withAc > 0
                ? "Both sides are restored: " + bf.Entries.Count + " on battery, " + withAc + " plugged in.\n"
                : bf.Entries.Count + " battery settings will be rewritten. Plugged-in values are left\n" +
                  "alone - this restore point predates the app recording them.\n";
            DialogResult r = MessageBox.Show(
                "Put the settings back as they were before PowerDial?\n\n" +
                "Restore point: " + when + "\n" +
                acLine,
                "Original settings", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (r != DialogResult.OK) return;
            PauseAutomation("Restoring original settings");

            // Restore writes both sides of every setting in one call, so there is no
            // per-step hook to hang progress on - the arc spins with no count.
            BeginBusy(on, 0);
            List<string> lines = Baseline.Restore();
            foreach (string line in lines) Log(line);
            // Selection follows from LoadValues -> RefreshModeCode below, the same honest
            // machine read every other write goes through.
            ResetDrawWindow();
            LoadValues(); RefreshWatch(); RefreshFixes();
            EndBusy();
        }

        void RelaunchElevated()
        {
            try
            {
                Program.StartElevated();
                if (_tray != null) _tray.Visible = false;
                Application.Exit();
            }
            catch (Exception ex) { Log("Did not restart as admin: " + ex.Message); }
        }

        /// <summary>The whole log onto the clipboard, ready to paste into a message.</summary>
        void CopyLog()
        {
            if (_log == null || _log.TextLength == 0) return;
            try
            {
                Clipboard.SetText(_log.Text);
                Log("Copied the activity log to the clipboard.");
            }
            catch (Exception ex) { Log("Could not copy the log: " + ex.Message); }
        }

        /// <summary>
        /// Write it somewhere the person chooses. A copy rather than a move: the log on
        /// disk goes on being the log, and this is the thing you attach to an email.
        /// </summary>
        void SaveLog()
        {
            if (_log == null) return;
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "Save the activity log";
                dlg.Filter = "Log file (*.log)|*.log|Text file (*.txt)|*.txt|All files (*.*)|*.*";
                dlg.FileName = "PowerDial-activity-" +
                               DateTime.Now.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture) + ".log";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(dlg.FileName, _log.Text);
                    Log("Saved the activity log to " + dlg.FileName);
                }
                catch (Exception ex) { Log("Could not save the log: " + ex.Message); }
            }
        }

        /// <summary>
        /// Open the folder with the log picked out. Useful precisely when the app is the
        /// thing misbehaving and you would rather read the file than trust the window.
        /// </summary>
        void RevealLog()
        {
            try
            {
                string path = Activity.FilePath;
                if (File.Exists(path))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
                        { UseShellExecute = true });
                }
                else
                {
                    Directory.CreateDirectory(Activity.Folder);
                    Process.Start(new ProcessStartInfo(Activity.Folder) { UseShellExecute = true });
                }
            }
            catch (Exception ex) { Log("Could not open the log folder: " + ex.Message); }
        }

        /// <summary>
        /// Put the machine and the app back to how they were before any of this.
        ///
        /// The order matters more than anything else here. baseline.json is the only
        /// record of what the settings were before PowerDial existed, so it is used
        /// first and deleted last - and not deleted at all if a single write could not
        /// be verified, because at that point the machine is still partly on this app's
        /// values and the file is the only way back off them.
        /// </summary>
        void FactoryReset()
        {
            if (MessageBox.Show(
                    "Reset PowerDial completely?\n\n" +
                    "Your power settings go back to how they were before this app ran, and " +
                    "everything it has recorded is deleted:\n\n" +
                    "  - every minute of history, and both charts\n" +
                    "  - what each mode has cost, and what your changes were worth\n" +
                    "  - the cumulative per-process tally\n" +
                    "  - everything measured about this PC\n" +
                    "  - the activity log and the restore point\n\n" +
                    "The measurements take days of ordinary use to earn back. This cannot " +
                    "be undone.",
                    "Reset everything", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.OK)
                return;

            if (MessageBox.Show(
                    "Last check - this deletes " + Fmt(History.DiskBytes()) + " of recorded " +
                    "measurements and cannot be undone.\n\nGo ahead?",
                    "Reset everything", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            // Nothing may write to disk between the delete and the exit, or the app
            // recreates the files it has just removed.
            _poll.Stop();
            _tick.Stop();
            _commit.Stop();
            _chargeLimitPoll?.Stop();

            // ---- settings first, and verified ----
            int failed;
            List<string> lines = Baseline.Restore(out failed);
            foreach (string line in lines) Log(line);

            if (failed > 0)
            {
                _poll.Start();
                _tick.Start();
                StartChargeLimitChecks();
                MessageBox.Show(
                    failed + " setting(s) could not be written back, so nothing has been " +
                    "deleted.\n\nThe restore point is still here, which means you can still " +
                    "get back to your original settings - that is exactly why it is not " +
                    "removed until every one of them has been. The activity log says which " +
                    "ones failed; some need administrator rights.",
                    "Reset stopped", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // ---- then everything this app knows ----
            if (!ReleaseChargeLimit())
            {
                _poll.Start();
                _tick.Start();
                StartChargeLimitChecks();
                return;
            }
            History.DeleteAll();
            Config.Reset();
            Baseline.Delete();
            Activity.Clear();

            // ---- then start again as if new ----
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath);
                psi.Arguments = "--wait";
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Everything was reset, but the app could not restart itself: " + ex.Message +
                    "\n\nStart it again yourself and it will come up fresh.",
                    "Reset everything", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            _quitting = true;
            if (_tray != null) _tray.Visible = false;
            Application.Exit();
        }

        /// <summary>Bytes as something a person reads.</summary>
        static string Fmt(long bytes)
        {
            if (bytes >= 1048576) return (bytes / 1048576.0).ToString("0.0") + " MB";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("0") + " KB";
            return bytes + " bytes";
        }

        /// <summary>
        /// One line into the activity log - on screen and on disk, in that order.
        ///
        /// The file is what makes this a record rather than a running commentary: it
        /// survives the window closing, which is when you generally find out you needed
        /// it. Appending is best-effort and never throws, so logging a failure cannot
        /// itself become one.
        /// </summary>
        void Log(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            string line = Activity.Stamp(DateTime.Now) + "  " + msg;
            if (_log != null) _log.AppendText(line + Environment.NewLine);
            Activity.Append(line);
        }

        /// <summary>
        /// Put the tail of previous sessions above this one's lines, with a rule between
        /// them - a log that silently mixes last week's writes into today's is worse than
        /// one that starts empty.
        /// </summary>
        void LoadLogTail()
        {
            if (_log == null) return;

            List<string> earlier = Activity.Tail(200);
            if (earlier.Count == 0) return;

            foreach (string line in earlier) _log.AppendText(line + Environment.NewLine);
            _log.AppendText(new string('-', 68) + Environment.NewLine);
            _log.AppendText("  this session" + Environment.NewLine);
            _log.AppendText(new string('-', 68) + Environment.NewLine);
        }

        /// <summary>
        /// The app's icon: the same multi-size file that is embedded in the exe, so the
        /// window, the taskbar and the tray match what Explorer shows for the file. The
        /// drawn 16 px fallback only runs if the resource is somehow missing.
        /// </summary>
        static Icon MakeIcon()
        {
            using (Stream s = typeof(MainForm).Assembly.GetManifestResourceStream("PowerDial.ico"))
                if (s != null) return new Icon(s);

            using (Bitmap bmp = new Bitmap(16, 16))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (Pen pen = new Pen(Theme.Save, 1.4f)) g.DrawRectangle(pen, 2, 4, 10, 8);
                    using (SolidBrush br = new SolidBrush(Theme.Save))
                    {
                        g.FillRectangle(br, 4, 6, 5, 5);
                        g.FillRectangle(br, 12, 6, 2, 4);
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    /// <summary>The header instrument: watts, what is left, charge, health, and the trace.</summary>
    public sealed class Readout : Card
    {
        public bool OnAc, Charging;
        public bool HasBattery = true;
        public double? Watts, Remaining, Health;
        public int ChargePct;
        public int? Mwh, FullMwh;
        public int WindowSeconds = 60;

        /// <summary>Seconds until the first draw reading lands. 0 once it has.</summary>
        public int MeasuringLeft;

        /// <summary>The measured average, and what it implies. Null figures print as
        /// "not measured yet" - never as a borrowed number.</summary>
        public RuntimeAverage Avg = new RuntimeAverage();
        public double? AvgFromFull, AvgLeft, AvgBest, AvgWorst;

        /// <summary>Y of the hairline under the live row - the sparkline sits above it.</summary>
        public const int AvgBandTop = 106;

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Theme.Quality(g);

            // A desktop has no battery, so there is no draw to time and no charge to
            // report. Say what the machine is instead of showing a row of dashes.
            if (!HasBattery)
            {
                Theme.Str(g, "Mains power", Theme.Stat, Theme.Text, 14, 14);
                Theme.Str(g, "no battery, so there is nothing to measure a draw against",
                          Theme.Small, Theme.Dim, 16, 44);
                Theme.Str(g, Machine.Summary(), Theme.Small, Theme.Dim, 16, 62);
                Theme.Str(g, "The settings, process telemetry and GPU watch below still apply.",
                          Theme.Small, Theme.Dim, 16, 96);
                return;
            }

            string big, unit;
            Color c;
            if (OnAc)
            {
                if (Watts.HasValue && Watts.Value < -0.1) { big = (-Watts.Value).ToString("0.0"); unit = "W charging"; c = Theme.Save; }
                else { big = "--"; unit = "on AC, unplug to measure"; c = Theme.Dim; }
            }
            else if (Watts.HasValue)
            {
                big = Watts.Value.ToString("0.00");
                unit = "watts";
                c = Watts.Value > 12 ? Theme.Spend : Theme.Save;
            }
            else
            {
                // a live countdown rather than a fixed "60s": the first reading genuinely
                // takes a minute, and a number that never moves reads as broken
                big = "--";
                unit = MeasuringLeft > 0
                    ? "measuring, " + MeasuringLeft + "s left"
                    : "measuring";
                c = Theme.Dim;
            }

            Theme.Str(g, big, Theme.Readout, c, 14, 8);
            float bw = Theme.TextW(g, big, Theme.Readout);
            Theme.Str(g, unit, Theme.Small, Theme.Dim, 18, 56);

            // Four readings on an even grid across the header, the way an instrument
            // cluster is laid out. Clustered left they left a dead gap across the middle
            // once the window could be resized; clustered right they left it on the left
            // and crowded the state line. A grid fills the row at any width.
            string[] vals = {
                Remaining.HasValue ? Fmt(Remaining.Value) : "--",
                ChargePct + "%",
                Health.HasValue ? Health.Value.ToString("0") + "%" : "--"
            };
            string[] labs = { "left", "charge", "health" };
            Color[] cols = {
                Theme.Text, Theme.Text,
                Health.HasValue && Health.Value < 70 ? Theme.Spend : Theme.Text
            };

            float col = (Width - 28) / 4f;
            for (int i = 0; i < 3; i++)
            {
                // never let a long watts figure run into the first column
                float sx = Math.Max(14 + bw + 30, 14 + col * (i + 1));
                Stat(g, sx, vals[i], labs[i], cols[i]);
            }

            string state = OnAc ? (Charging ? "on AC, charging" : "on AC") : "on battery";
            if (Mwh.HasValue && FullMwh.HasValue) state += "   ·   " + Mwh.Value.ToString("N0") + " of " + FullMwh.Value.ToString("N0") + " mWh";
            Theme.StrRight(g, state, Theme.Small, Theme.Dim, Width - 16, 56);

            PaintAverage(g);
        }

        /// <summary>
        /// The band under the trace: how long the battery lasts on the draw this PC has
        /// actually recorded, rather than on whatever this one minute happens to be doing.
        /// The live figure above swings by several watts as the CPU breathes; this is the
        /// one that answers "how long does it last".
        /// </summary>
        void PaintAverage(Graphics g)
        {
            int top = AvgBandTop;
            using (Pen p = new Pen(Theme.Edge, 1f))
                g.DrawLine(p, 14, top, Width - 14, top);

            Theme.Str(g, "TYPICAL, MEASURED HERE", Theme.Small, Theme.Dim, 14, top + 7);

            if (!Avg.Known)
            {
                Theme.Str(g, "not measured yet", Theme.Value, Theme.Dim, 14, top + 26);
                Theme.StrRight(g,
                    "time on battery is recorded a minute at a time - this fills in as you use it",
                    Theme.Small, Theme.Dim, Width - 14, top + 31);
                return;
            }

            // three figures, all of them measured arithmetic: mean draw, and what that
            // draw does to a full pack and to what is left in it right now
            float x = 14;
            x += Band(g, x, top, Avg.Watts.ToString("0.00") + " W", "average draw",
                      Avg.Watts > 12 ? Theme.Spend : Theme.Save);
            x += Band(g, x, top, HM(AvgFromFull), "from a full charge", Theme.Text);
            x += Band(g, x, top, HM(AvgLeft), "left at that rate", Theme.Text);

            string prov = "over " + HM(Avg.Minutes / 60.0) + " on battery";
            if (Avg.High > Avg.Low + 0.05)
                prov += "  ·  " + Avg.Low.ToString("0.0") + " to " + Avg.High.ToString("0.0") + " W";
            if (AvgBest.HasValue && AvgWorst.HasValue)
                prov += "  ·  " + HM(AvgWorst) + " to " + HM(AvgBest) + " from full";
            // Mute, not Dim: this is where the figures above came from, which is worth
            // being able to read and is never the thing to read first.
            Theme.StrRight(g, prov, Theme.Small, Theme.Mute, Width - 14, top + 47);
        }

        /// <summary>One figure in the average band. Returns how far to step right.</summary>
        static float Band(Graphics g, float x, int top, string v, string label, Color c)
        {
            Theme.Str(g, v, Theme.Stat, c, x, top + 22);
            Theme.Str(g, label, Theme.Small, Theme.Dim, x + 2, top + 47);
            float w = Math.Max(Theme.TextW(g, v, Theme.Stat), Theme.TextW(g, label, Theme.Small));
            return w + 28;
        }

        static void Stat(Graphics g, float x, string v, string label, Color c)
        {
            // 11/37 rather than 14/40: it lifts the caption clear of the state line, which
            // shares its row with the unit at the far left
            Theme.Str(g, v, Theme.Stat, c, x, 11);
            Theme.Str(g, label, Theme.Small, Theme.Dim, x + 2, 37);
        }

        static string Fmt(double h)
        {
            if (h < 0 || h > 99) return "--";
            int t = (int)Math.Round(h * 60);
            return (t / 60) + ":" + (t % 60).ToString("00");
        }

        /// <summary>"4h 55m" - the form people read a runtime in.</summary>
        static string HM(double? h)
        {
            if (!h.HasValue || h.Value < 0 || h.Value > 99) return "--";
            int t = (int)Math.Round(h.Value * 60);
            return (t / 60) + "h " + (t % 60).ToString("00") + "m";
        }
    }
}
