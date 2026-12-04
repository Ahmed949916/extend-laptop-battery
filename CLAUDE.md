# control-battery — PowerDial

A WinForms tray app for controlling the power settings that affect battery life, plus live
process telemetry and a persistent record of what the machine has been doing.

It runs on **any Windows 10/11 PC** - gaming laptop, ultrabook or desktop. It began life
tuned to one laptop (HP OMEN 16-c0xxx); everything specific to that machine has been
replaced by detection or by per-machine measurement. Do not put hardware facts back into
the code.

`README.md` has the full narrative. This file is the working brief.

## Build, run, test

    PowerDial.exe                                       run it

    dotnet build -c Release                             from the repo root: both projects

    cd src\PowerDial
    dotnet publish -c Release -o %TEMP%\pd-publish      then copy over the runnable copy
    copy /y %TEMP%\pd-publish\* ..\..

    cd src\PowerDial-selftest && dotnet run -c Release   read-only, checks the live machine

The portable copy - one self-contained .exe that runs on a PC with no .NET installed. This
is what gets sent to someone; it is **not** rebuilt by the commands above and goes stale
silently if you forget it:

    cd src\PowerDial
    dotnet publish -c Release -r win-x64 --self-contained true -o %TEMP%\pd-portable ^
      -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true
    copy /y %TEMP%\pd-portable\PowerDial.exe %USERPROFILE%\Desktop\

Then sign it - the file is signed in place, so sign after the copy, never before:

    .\scripts\sign.ps1 "$env:USERPROFILE\Desktop\PowerDial.exe"

**Releasing, in order.** Skipping a step here is how the runnable copy and the source end
up disagreeing: build → run the selftest → quit the running copy → publish and copy in →
rebuild the portable exe → sign it → launch it and look at the window.

**Signing does not remove the SmartScreen warning while the certificate is self-signed.**
No other machine trusts `CN=PowerDial`, so a recipient sees exactly what they saw unsigned.
What it does buy is tamper-evidence, a stable publisher name, and a pipeline that is one
`-Thumbprint` away from working with a real certificate. `Get-AuthenticodeSignature`
reporting *UnknownError - terminated in a root certificate which is not trusted* is the
expected result here, not a failure: the signature is good, the issuer is not trusted.
`scripts\sign.ps1` has the details and the CA options.

.NET 10 SDK, pinned by `global.json` to 10.0.400 with `rollForward: latestFeature`.
`net10.0-windows`, `UseWindowsForms`. `msbuild` is not on PATH — use `dotnet build`.

**Build settings live at the repo root, not in the .csproj files.**
`Directory.Build.props` holds the target framework, the plain-C# switches, the analyzer
settings and the `NoWarn` list; `Directory.Packages.props` holds package versions.
`PowerDial.slnx` ties both projects together.

**Warnings are errors.** Suppressions go in the root `NoWarn` list with a comment saying
why — never a `#pragma` at the call site. `.editorconfig` turns on a few rules beyond
`latest-recommended` and turns two off, each with its reason.

**Run the full analyzer audit by hand after significant work**, and triage rather than obey:

    dotnet build -c Release --no-incremental -p:AnalysisLevel=latest-all -p:TreatWarningsAsErrors=false

Most of `latest-all` is library-design rules that do not apply to a single-assembly desktop
app, which is why it is not on by default. It has still earned its keep: it found the
disposables `MainForm` was leaking and the unhardened P/Invoke. **CA2213 and CA2000 are not
wired into the build** — on WinForms they fire on every `Control` field and on a timer
disposed inside its own `Tick`, about forty false positives here.

**The selftest references the app project**, so it cannot go stale. It enables
`UseWindowsForms` only because the app it references is a WinExe.

**Run the selftest after any change.** It is read-only and takes about half a minute.

What it actually covers, so you know what is not protected: every knob reads back and is in
range; the lid and sleep settings are not set to something that flattens the pack in a bag;
the advisor scan changes nothing; every suggestion is ranked, has a legal target, has a
button, explains itself in 80+ characters, and quotes no unmeasured saving; every profile
references only knobs that exist; and the live battery window fills and resets. It does
**not** touch the window, the widgets, the tray, persistence or the restore point.

**Quit the running copy first** if anything writes `offenders.json` — two processes each
save their own in-memory tally and the last writer wins.

**Nothing checks that the window builds.** There is no UI test, so open the app after
touching `MainForm` or `Widgets`.

**Never publish into the repo root.** `dotnet publish -o ..\..` fails with `CS5001: Program
does not contain a static 'Main'`: the SDK excludes everything under `$(PublishDir)` from
compilation, so pointing it at the root hides every source file. Publish elsewhere and copy
the payload in.

## Changing things

Where each kind of change goes, and the one thing about each that is easy to get wrong.

**A power setting** — add a `Knob` to the array in `PowerCfg.cs`. It needs `Key` (short id
that presets reference), `SubGroup` + `Guid` (the Windows setting), and either `Min`/`Max`
/`Unit` for a slider or `Choices` for a picker. `Info` is required by convention - nothing
checks it, so it is on you. Set `Basic = true` for timeouts and lid behaviour, which collapse under
*Basic settings*; leave it false for anything that changes draw while you are using the
machine. `PowerCfg.Exists` drops it automatically on a PC where Windows does not define it,
so never guard it by hand.

**A suggestion** — add a check to `Advisor.cs`. It must read the live value and return
nothing when the setting is already sensible; a list that always has twelve items is one
nobody reads. Leave `Gain` null unless you have a figure measured on this PC. Use
`FixKind.Advisory` when there is no setting to write, which opens the relevant Windows page
instead of pretending there is a button. Every check must also record what it read: a setting
check goes through `Check(...)`, anything else calls `Note(...)` on every path, including the
fine and not-on-this-PC ones. That list is the card's *What was checked* grid, and it is what
an empty suggestion list stands on - a check that does not note itself silently vanishes from it.

**A profile** — add a `Preset` to `Presets.cs`: a name, a blurb, and a dictionary of knob
key to battery-side value. Every key must exist in `PowerCfg`; the selftest checks that.
Give it a `Code` that has never been used before, and a `Friendly` name only if it should
appear in Basic - leave `Friendly` null to add a profile Advanced offers but Basic does not.
A button for it appears in both places automatically: both rows are built by
`MainForm.BuildProfileRow` from `Presets.All` / `Presets.Basic`, nothing per-button to wire
up. **Applying one goes through `WriteProfile`** — the single place a profile is written, so
the read-back invariant 3 requires cannot be forgotten in one path and not the other.
`WriteFixes` is the same idea for a list of suggestions.

**A page** — add a row to `Pages` in `MainForm.cs` (key, label, subtitle, group, whether
it needs a battery), add its cards with `_root.Controls.Add(Place("<key>", card))`, and
list them in the `OrderColumn` call if build order is not reading order. The sidebar and
the compact picker are both built from `Pages`; nothing else to wire. Never rename a key.

**A persisted field** — add it to the class in `History.cs`, `Config.cs` or `Baseline.cs`,
then make sure the type is listed in `Json.cs`. Serialisation is source-generated, so a new
*type* needs a `[JsonSerializable]` line; a new field on a type already listed needs
nothing. Keep the JSON short — `HistPoint` writes one line a minute forever, which is why
its property names are `T`, `W`, `Pct`, and why `When` is `[JsonIgnore]`.

**A colour or a font** — `Theme.cs`, and read the note there first. Amber is energy leaving,
green is energy kept; `Raise` and `Hair` are neutral steps for surfaces, not accents. Do not
add a third colour that carries meaning.

**A widget** — `Widgets.cs`. It must refuse the mouse wheel (a focused `TrackBar` silently
rewrites a system setting when someone means to scroll), and any public property on a
`Control` needs `[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]`
or the build fails on WFO1000.

**A build setting** — `Directory.Build.props` at the root, not the .csproj files. A package
version goes in `Directory.Packages.props`; add packages with `dotnet add package`, never by
editing the XML.

## Two modes

`Config.Mode` is `basic` (the default) or `advanced`, remembered across launches.

**Basic** is one card: four named modes (*Max battery* / *Battery saver* / *Balanced* /
*Performance*), a button that applies everything the advisor can write, an Undo, what the
last change was *measured* to be worth, and a table of what each mode has actually cost.
Everything else in the column is hidden, along with the watts strip and the section bar. It
is for someone who wants a laptop that lasts longer, not a registry editor.

The four modes **are** the existing profiles - `Preset.Friendly` names them, and Basic now
offers the same four Advanced does, so there is one definition of what each means and
Advanced shows the same settings underneath. `Preset.Code` is a stable id written into
every history point as `HistPoint.M`; **never renumber those**, old history on disk refers
to them. Renaming `Friendly` is safe any time - nothing on disk stores it, only `Code`.

**One component builds both rows of buttons.** `MainForm.BuildProfileRow` takes a container
and a list of presets and lays out one `PillButton` per preset, evenly sharing the row;
Basic's mode row and Advanced's profile row are both built by calling it, with `Presets.Basic`
and `Presets.All` respectively - today the same four presets, since every preset has a
`Friendly` name, but the two lists are kept separate so an advanced-only profile could exist
again later. Each button's `Tag` holds the `Preset` it represents; `RefreshModeCode` reads
`Presets.Match()` once and sets `Selected` on whichever button's `Tag` is that preset, in
**both** rows, rather than the two rows tracking selection separately. Button text is always
`Friendly ?? Name` - see `Preset.Friendly` in `Presets.cs` for where the display names are
chosen and why `Name` and `Friendly` are two different fields.

**Advanced** is the whole instrument, exactly as before.

Six rules:

1. **The saving is measured, never modelled.** `Config.BeforeWatts` is the recorded average
   at the moment Optimise ran; the "after" is `RuntimeAverage` over the points since
   `Config.OptimisedAtUnix`. Both sides come from this machine. Under ten recorded minutes
   afterwards it says it is still measuring rather than showing a figure.
2. **Pages are hidden, not unbuilt.** Every control goes into `_root` as
   `_root.Controls.Add(Place("<page key>", card))`, which records its page in `_home`;
   `ShowPage` flips `Visible` from that map and constructs nothing, so switching is instant.
   The page key must be one in `MainForm.Pages` or `Place` throws, and `ShowPage` throws
   on any control in the column without a page - it runs at the end of `BuildUi`, so that
   fails on the first launch. A card can no longer fall to Overview by default. Construction order
   decides only where a card sits within its page, not which page it is on.
3. **Basic must degrade.** No battery means no promise about battery life: `RefreshBasic`
   says so and hides the buttons and the table rather than showing blanks.
4. **The mode is read from the machine, never assumed.** `Presets.Match()` compares the live
   battery-side values against each profile, so a setting changed in Windows or by a vendor
   tool is reflected. Knobs this PC does not define are skipped rather than counted as a
   mismatch. It is a registry read per knob per profile, so call it after a write - never on
   the poll. When the match is a profile Basic does not offer, or no profile at all, the
   *Right now* line says which - four unlit buttons would otherwise read as "nothing set".
5. **Per-mode cost is grouped measurement, not a benchmark.** `ModeStats` buckets recorded
   points by `HistPoint.M` and runs the same `RuntimeAverage` over each. A mode with under
   five recorded minutes says *not measured yet*. The bars scale against the thirstiest
   measured mode, so nothing implies a share of a total.
6. **`ApplyMode` runs at the end of `BuildUi`, before the first battery poll and before
   history is read.** Anything the Basic card shows must therefore be refreshed again after
   startup finishes, or it sits on empty values until the first poll fifteen seconds later.

## Hard invariants — do not break these

1. **The DC (on-battery) side is the default, and the only side anything writes by
   itself.** The advisor, the profiles and the restore point are all about battery
   life and call `PowerCfg.WriteDc` exclusively — none of them may ever touch AC. The one
   exception is deliberate and user-driven: the *Plugged in* switch in the settings
   section, which routes that section's edits through `PowerCfg.WriteAc`. It is opt-in,
   resets to battery on every launch, and says on screen which side it is writing.
   Because the app can now change AC, **the restore point captures both sides** — a
   snapshot covering only battery would silently fail to undo half of what the app can do.
   Snapshots taken before that existed have `AcValue = null` and restore battery only,
   saying so rather than guessing.
2. **Read from the registry, write with `powercfg`.** `powercfg /q` refuses to display
   hidden settings — it returns just a scheme header for the lid action — so reads go to
   `HKLM\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\<scheme>\<sub>\<setting>`,
   falling back to `DefaultPowerSchemeValues`. Four of the ten settings are hidden.
3. **Verify every write by reading it back.** If it disagrees, say so in the Activity log.
   Never report success you have not confirmed.
4. **Nothing is written just by launching the app.** The restore point is captured on first
   run and depends on this. Nothing tests it any more - the selftest proves only that
   *scanning* writes nothing. Check by hand if you touch startup.
5. **Elevation is `asInvoker` on purpose.** EPP succeeds unelevated here.
   Anything needing admin reports it and offers *Run as admin*.

## Nothing about the hardware is hardcoded

`Machine.cs` detects it; `Config.cs` stores what has to be measured. The rule: **a value
that varies by hardware is either detected or measured, never assumed.** Where neither has
happened the interface says "not measured on this PC" rather than showing a borrowed number.

| Fact | Where it comes from |
|---|---|
| Battery present, form factor, vendor, model | `Machine.Detect` via WMI + chassis type |
| GPUs, vendor, discrete vs integrated, hybrid | `Win32_VideoController` + PNP vendor id |
| Which power settings exist | `PowerCfg.Exists` — the registry settings store |
| **Original design capacity** | see below |
| Discrete GPU wake cost | `Config` — measured, null until then |

**Design capacity** is the interesting one. Several vendors rewrite the live
design-capacity field to equal the learned capacity, which hides all degradation — on the
original test laptop every live source reported 43,905 mWh for a pack that shipped at
70,562. So the chain is: `Win32_Battery` → `BatteryStaticData` → **the highest capacity
ever recorded in `powercfg /batteryreport /xml`**, which recovers the true figure. If none
of that works, health reports as unknown rather than 100%.

**How draw is measured:** many machines never report an instantaneous rate — the ACPI
`DischargeRate` field returns an invalid sentinel. Draw is therefore timed from
`RemainingCapacity` over a 60-second window. Consequences: the first reading takes 60 s;
readings are meaningless on AC; every setting change must reset the window; and
`nvidia-smi` **wakes the dGPU**, so never call it inside a measurement window (allow
60–90 s afterwards for RTD3).

## The suggestions section

`Advisor.cs` reads how the PC is set up right now and returns what is actually wrong with
it, ranked. `MainForm` renders one card per suggestion with a button that carries it out.

Four rules, and all four exist because breaking them makes the section worthless:

1. **Only report what is wrong.** Every check reads the live value and stays quiet when it
   is already sensible. An empty list has to mean "nothing left to do", not "not
   implemented" - a list that always has twelve items is one nobody reads.
2. **Never invent a saving.** `Suggestion.Gain` is only ever filled from something measured
   on this PC, so it is usually null and no figure is drawn. Rank carries the priority
   instead. A borrowed watt figure is worse than none, because a figure is what people act
   on.
3. **Scanning writes nothing.** The selftest snapshots every battery-side value, scans,
   and compares. The whole section is worthless if reading it changes the machine.
4. **Say so when there is no button.** Background apps and whatever is holding a discrete
   GPU awake cannot be fixed by writing a setting - those are `FixKind.Advisory` and open
   the Windows page rather than pretending. Ending such a process achieves nothing anyway;
   it relaunches via `sihost.exe`.

`Apply` writes with `PowerCfg.WriteDc`, reads straight back and compares before claiming
anything.

The scan runs on startup, once more on the first poll, and after any change - not on the
poll timer. The extra pass exists because CPU is a delta: the startup sample has memory
figures and zero CPU, so anything judging a process by what it burns was reading zeroes.

## Cost, and where it goes

Measured on the test machine, per 15-second poll:

| | ms |
|---|---|
| `ProcessWatch.Sample` | ~21 |
| `BatteryMonitor.Poll` (WMI) | ~6 |
| every UI refresh together | <0.5 |

That is about **0.2% of one core**. The two big items are process enumeration and WMI, and
both are inherent — if the cost has to come down, sample processes less often than the
battery rather than trying to make either call cheaper.

Two rules keep it there, and both were learned by measuring:

- **`History.All()` is cached; do not go back to parsing per call.** Parsing costs ~5.7 us a
  point, so at the three-month retention limit one read is ~0.75 s. The window wanted it
  several times a poll and once per repaint, which worked out at ~15% of a core spent
  re-reading an unchanged file — in an app whose whole purpose is saving power. The cache is
  keyed on the files' length and last-write, so an append invalidates it. **The list it
  returns is shared: treat it as read-only.**
- **A paint handler must not read files or parse anything.** It runs on every expose, resize
  and invalidate. `PaintModeTable` draws from a `List<ModeStat>` that `RefreshBasic`
  prepared; it does not query history itself.
- `RefreshHistory` skips its arithmetic when neither `History.Version` nor the range has
  changed — but **`PushAverage` stays outside that guard**, because it reads what is left in
  the pack right now. Skipping it froze the header time-left figure between minutes.

## Telemetry and persistence

`ProcessWatch` samples every process each poll, grouped by executable name. CPU is a
**delta** — `Process.TotalProcessorTime` is cumulative, so the first sample after start has
memory figures and zero CPU, and everything after is real. `TotalProcessorTime` throws
Access Denied on protected processes; that is expected and swallowed. A process group is
*background* when no instance of it owns a `MainWindowHandle`.

`History` writes one JSON line a minute to `%LOCALAPPDATA%\PowerDial\history\YYYY-MM.jsonl`:

    {"T":1787800337,"W":8.27,"Pct":79,"Ac":false,"Br":42,"Cpu":53,"BgMb":7554,
     "Top":"claude 40.6|nvcontainer 4.4|uihost 2.2"}

Roughly 150 bytes a minute, ~6 MB for a month of continuous use. Files older than
`History.KeepMonths` (3) are deleted at startup. `offenders.json` alongside it is the
cumulative per-process tally — core-seconds burned and peak memory — which is what makes
"what has actually been eating the battery" survive reboots instead of being re-guessed.

Rules that matter here:

- `HistPoint.When` is `[JsonIgnore]`. System.Text.Json serialises get-only properties by
  default, which was writing a redundant ISO timestamp on every line.
- The watts chart is driven by history (one point a minute), **not** by the 15 s poll. The
  header sparkline is the live 15 s trace. Do not mix them.
- Gaps greater than 15 minutes in the charge chart are left unjoined — that means the app
  was not running, not that the battery teleported.
- Process sampling costs about **0.2% of a core**, taking the app from 0.16% to ~0.36%.
  If that grows, sample processes less often than the battery.

**There are no modelled analytics.** Nothing here predicts a figure from workload
constants. Every number shown is measured on this machine or is not shown at all.

**`RuntimeAverage` is not a model either, and the distinction matters.** `Runtime.cs` takes
the recorded points, keeps the ones that were on battery and actually drawing, and divides
the capacity the pack holds *now* by the mean of those measured watts. Every input is a
measurement from this machine; there is no workload constant and nothing is extrapolated.
It exists because the 60-second reading answers "what am I drawing this minute", which
swings by several watts as the CPU breathes, while the question people actually have is
"how long does this thing last". Two rules keep it honest:

- **`Minutes` travels with the figure and is shown.** An average over four recorded minutes
  is not a runtime estimate, and the header says what it is standing on.
- **The spread is the 10th and 90th percentile, not min and max.** One spiky minute should
  not become "your best case". `Low`/`High` are deliberately robust, and when nothing has
  been recorded on battery the band reads *not measured yet* rather than showing zero.

## Portability rules

- **Never reintroduce a hardware constant.** If a number varies by machine it belongs in
  `Config`, measured, or it does not get shown.
- **Guard everything by capability.** No battery means the draw, charge and health panels
  stand down. No discrete GPU means the GPU watch says so instead of inventing work. A
  setting Windows does not define on this PC is dropped, not shown dead.
- **A desktop is a supported target**, not an edge case. It has no battery and its GPU
  cannot be powered down, so most of the battery machinery is inert - but the settings,
  process telemetry, history and GPU listing all still apply.
- Vendor detection in `GpuWatch` covers HP, ASUS, Lenovo, MSI, Acer, Dell/Alienware plus
  Razer, Corsair, Logitech and SteelSeries. Add to the tables; do not special-case.

## The thing that actually matters

On a hybrid laptop, **what wakes the discrete GPU matters far more than what uses the
CPU.** An awake but idle discrete GPU can draw anywhere from about 5 W to over 20 W while
reporting 0% utilisation, which is why it hides so well in Task Manager.

The original test machine is the worked example: three separate things were each holding an
RTX 3050 Ti awake for roughly 17 W — NVIDIA Instant Replay, OMEN Gaming Hub and OMEN Light
Studio — and none looked expensive. Two of them relaunched at every boot as **packaged
background tasks via `sihost.exe`**, so disabling their scheduled tasks achieved nothing;
the only fix that held was the per-app **Background apps permission → Never**, which a
vendor update can silently switch back on. That is what the GPU watch exists to catch.

Two things follow, and both are baked into the code:

- The cost is the GPU wake cost **once**, not the sum over offenders — any single one is
  enough to hold it awake. An earlier version summed them and badly overstated the total.
- Never reason about power from CPU%. A/B a drain measurement instead.

## WinForms rules — do not reintroduce

Each of these is a constraint the code depends on, not a preference.

- **Every control refuses the mouse wheel.** A focused `TrackBar` swallows it and moves its
  own thumb, rewriting a system setting when someone meant to scroll. Use `Slider` /
  `Picker`, never stock `TrackBar` / `ComboBox`. Nothing enforces this — it is on review.
- **Commit 600 ms after any value change**, never on `MouseUp`, or wheel and keyboard edits
  never reach the registry and the UI starts lying about the machine.
- **`SteadyPanel`, not `AutoScroll`.** `AutoScroll` panels call `ScrollToControl` on every
  focus change and scroll the header out of view.
- **Track scroll by position, not by event.** Setting `AutoScrollPosition` in code raises
  nothing, and the stock `Scroll` event does not fire for the wheel. `SteadyPanel.CheckMoved`
  compares the position, which is why calling it from anywhere is free.
- **No `BeginInvoke` in a Form constructor** — there is no handle yet. Window-position work
  goes in `OnShown`.
- **`OnShown` parks the column at the top 60 ms after `Show`.** Anything scrolling the column
  programmatically must wait ~200 ms or it gets yanked back.
- **Give cards explicit heights.** An `AutoSize` Card wrapping a docked `AutoSize` panel
  opens the form full-screen and paints a section twice.
- **A `FlowLayoutPanel` ignores `Anchor` on its own children,** so `Relayout` sets card
  widths explicitly; controls *inside* a card anchor normally. Buttons keep their own width.
- **Lay the chrome out with explicit bounds plus `Anchor`, not `Dock`** — docking a Fill
  panel beside a Top panel depends on z-order and silently paints one over the other. Add
  `_root` to the form first.
- **A child paints over its parent,** so the nav tabs are 2px shorter than the bar that
  draws the baseline rule under them.
- **Build `ManagementObjectSearcher` once and reuse it.** Per-poll construction cost 3.75%
  of a core; it is ~0.16% now. Poll every 15 s against the 60 s window.
- **`"0.1"` is not a one-decimal format string** — only `0` and `#` are digit placeholders,
  and it renders 43.905 as "441". Use `"0.0"`.
- **A second launch must reach the running copy.** Closing hides to the tray, so relaunching
  is what people do next. The second instance sets the named event `MainForm.WakeEvent` and
  exits; the running copy waits on it from a background thread (`WaitOne` blocks) and
  marshals back with `BeginInvoke`, started from `OnShown`.

## The window

A sidebar of pages on the left and one column of cards on the right. Nothing is pinned
above the column; `_readout`, `_spark` and `_wattsStrip` are still built because other cards
read from them, but they are never shown.

The pages are the `Pages` array in `MainForm.cs`, grouped by the question being asked:

| Key | Label | Group | Holds, in order |
|---|---|---|---|
| `overview` | Overview | - | battery status, the one thing to do, a summary line per other page |
| `charge` | Battery use | See | unplugged sessions, charge levels, range buttons, Power draw + Charge over time |
| `health` | Battery health | See | full-charge capacity, capacity trend, care routine |
| `results` | Results | See | similar-sessions filter, vs original settings, cost by mode, before and after |
| `apps` | Apps | See | graphics chip watch, Running now, Since recording began |
| `modes` | Power modes | Change | one card per mode, switch mode at low battery |
| `advanced` | Settings | Change | suggested fixes, charge limit (HP OMEN only), Windows settings, alerts |
| `diagnostics` | Troubleshooting | - | activity log, run as admin, export your data, start over |

- **"See" pages only read; "Change" pages write.** A card that writes to the machine does
  not belong on a See page, and Overview writes nothing except through the advice card's
  one button.
- **The keys are stored, the labels are not.** `Config.SetSection` writes the key, so keys
  keep their old names (`charge` is Battery use, `advanced` is Settings). Rename labels
  freely; never rename a key.
- **One home per card.** Overview summarises another page in one line of
  `OverviewSummaryCard` and links there; it never carries a second copy of a card.
- **A desktop is offered fewer pages.** `NeedsBattery` pages are left out of the sidebar and
  the compact picker, and `ShowPage` sends a request for one to Overview. Within a page,
  battery-only cards (alerts, summary lines) hide themselves.
- **Order within a page is set in one place**: the `OrderColumn` call at the end of
  `BuildUi`. Cards are built across four files in whatever order the code runs, so do not
  reorder with `SetChildIndex` elsewhere.
- **The compact picker lists the same pages as the sidebar** (`_offered`), in the same order.
  It replaces the sidebar below `W + Rail + 34` px of client width.
- **The sidebar foot steps aside on a short window.** "Run in background" and the status
  block hide when they would overlap the last entry (`NavRail.ItemsBottom`).
- **The two charts share one time range**, set by the button row above them on Battery use.
  Changing range reseeds the watts chart rather than pushing to it.
- **The active thing is outlined in green** - the current page, the battery/plugged-in
  switch and the process-list sort toggles share one marker. Hover must not also be green.
- **An `InfoDot` opens on hover and pins on click.** **Never name a method `Hide` on a
  `Control` subclass** - it shadows `Control.Hide()` and hides the widget itself.
- **Work shows on the button that started it.** `RunBusy` / `BeginBusy` / `EndBusy`;
  `EndBusy` must null-check and `IsDisposed`-check the button, because `RefreshFixes`
  rebuilds the suggestion cards under it.
- **No elevation at launch.** An enabled HP OMEN charge limit is not enforced until the user
  presses *Run as administrator* on Settings, and the Overview summary says so in the alert
  colour. `Program.StartElevated` exists only for that button and *Run as admin*.
  **Once agreed to, it is not asked again** while the limit needs holding: the elevated copy
  registers a trigger-less, highest-privilege scheduled task (`ElevatedLaunch`) and an
  unelevated launch hands over to it with no prompt. The task runs a copy in
  `%ProgramFiles%\PowerDial`, never the user's file - a task that ran a user-writable exe
  elevated would be a UAC bypass for anything on the machine. A changed user copy (an
  update) no longer matches and falls back to one UAC prompt, which refreshes it. The task
  is removed once the limit is off and charging released. `--from-task` stops the handed-to
  copy handing over again.
- **`Relayout` stretches the design width to the window** and caps the column at `WMax`.
  Everything is built once at `W`, so the geometry arithmetic stays in one place.

## Editing notes

- **JSON goes through `Json.cs`.** `PrettyJson` and `CompactJson` are source-generated
  contexts — no reflection on the startup or once-a-minute paths, and the on-disk shape is
  identical to what reflection produced. Adding a persisted type means adding a
  `[JsonSerializable]` line, not a `JsonSerializer.Serialize<T>` call.
- **A swallowed write failure goes to `Diag`.** Persistence catches everything on purpose —
  a full or locked disk must not take a tray app down — but silence meant the tally could
  stop saving and nothing said so. `Diag.WriteFailed` records the reason, the poll drains it
  into the Activity log, and each distinct reason is reported once. Reads are deliberately
  not routed there: a missing file on first run is normal, not a fault.
- Plain C#: `ImplicitUsings` and `Nullable` are **disabled**. No file-scoped namespaces, no
  target-typed `new`, no `?.` on the WinForms tree where the old style is used.
- Writing C# via a bash heredoc in this environment mangles apostrophes and backslashes —
  a trailing `\` before a newline gets eaten as a line continuation, and `\\n` collapses to
  a real newline inside string literals. Use the file-writing tool for `.cs` files.
- `Theme.cs` owns the palette and type. Two accents carry meaning: **amber is energy
  leaving, green is energy kept.** Do not add a third decorative colour. `Raise` and `Hair`
  are two more steps up the same neutral ramp as Ink/Panel/Inset, not accents — they exist
  so "this surface is raised" and "this tab is current" can be said without spending amber
  or green on decoration.
- Settings are split by `Knob.Basic`: `false` = changes draw while in use (shown), `true` =
  timeouts and lid behaviour (collapsed under *Basic settings*).
- Every `Knob` needs an `Info` string. Nothing enforces that - the 80-character check in the
  selftest is on `Suggestion.Info`, not on knobs.

## Known open item

The restore point captured `sleepidle = 0` — **sleep after: never** on battery. That
regressed outside this app, and the snapshot at
`%LOCALAPPDATA%\PowerDial\baseline.json` now holds it as the "good" state. Fixing it means
setting it back to 600 s and deleting the snapshot so it re-captures. Not yet approved by
the user.
