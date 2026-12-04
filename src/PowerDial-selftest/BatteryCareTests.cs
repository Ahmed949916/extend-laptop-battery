using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using PowerDial;

sealed partial class SelfTest
{
    static HistPoint CarePoint(long time, int pct = 90, bool ac = true, string segment = "a", int full = 50000)
    {
        return new HistPoint { T = time, Pct = pct, Ac = ac, S = segment, E = 40000, F = full, D = 60000 };
    }

    static void BatteryCareChecks()
    {
        Check("Dell accepts documented boundary ranges", FirmwareChargePolicy.DellPolicy.Range("Custom:50-55") == (50, 55)
            && FirmwareChargePolicy.DellPolicy.Range("custom:95-100") == (95, 100));
        Check("Dell rejects invalid or ambiguous thresholds", FirmwareChargePolicy.DellPolicy.Range("Custom:40-70") == null
            && FirmwareChargePolicy.DellPolicy.Range("Custom:65-69") == null
            && FirmwareChargePolicy.DellPolicy.Range("Custom:50-101") == null
            && FirmwareChargePolicy.DellPolicy.Range("Custom") == null);
        Check("Lenovo decodes hardware status", FirmwareChargePolicy.LenovoPolicy.ParseStatus(
            "Charge threshold for Battery #1: Start at 40%, Stop at 70%.") == "Custom:40-70");
        Check("Lenovo recognizes disabled limits", FirmwareChargePolicy.LenovoPolicy.ParseStatus(
            "Charge threshold for Battery #1: OFF.") == "Off");
        bool refusedMixed = false;
        try { FirmwareChargePolicy.LenovoPolicy.ParseStatus("Charge threshold for Battery #1: OFF.\nCharge threshold for Battery #2: Start at 40%, Stop at 70%."); }
        catch (InvalidOperationException) { refusedMixed = true; }
        Check("Lenovo protects different per-battery policies", refusedMixed);
        Check("unrecognized vendor gets reminders without firmware writes", FirmwareChargePolicy.Detect("Example") == null);
        bool hold = false;
        foreach (var sample in new[] { (50, false), (69, false), (70, true), (85, true),
            (69, true), (41, true), (40, false), (39, false), (41, false) })
        {
            hold = OmenChargeControl.ShouldHold(hold, sample.Item1, 40, 70);
            Check("OMEN charge hold at " + sample.Item1, hold == sample.Item2);
        }
        Check("custom charge limits use both selected thresholds",
            !OmenChargeControl.ShouldHold(false, 70, 55, 85) && OmenChargeControl.ShouldHold(false, 85, 55, 85)
            && OmenChargeControl.ShouldHold(true, 56, 55, 85) && !OmenChargeControl.ShouldHold(true, 55, 55, 85));
        ChargeControlChecks();
        ChargeDischargeChecks();
        using (var card = new ChargeLimitCard(new Config { ResumeChargePercent = 55, PauseChargePercent = 85 }))
        {
            Check("charge sliders load saved values", card.Resume.Value == 55 && card.Pause.Value == 85);
            Check("single-limit settings disable the minimum and start clean", !card.Resume.Enabled && !card.Apply.Enabled);
            card.Cycling.Checked = true;
            Check("cycling enables the minimum and requires Apply", card.Resume.Enabled && card.Apply.Enabled);
            card.Resume.Value = 100;
            Check("resume slider stays below pause", card.Resume.Value == 84 && card.Pause.Value == 85);
            card.Resume.Value = 10;
            card.Pause.Value = 1;
            Check("pause slider stays above resume", card.Resume.Value == 10 && card.Pause.Value == 11);
        }
        List<HistPoint> points = new List<HistPoint> { CarePoint(1000), CarePoint(1060), CarePoint(1120) };
        ChargeExposure e = BatteryCare.Exposure(points, 1120);
        Check("charge exposure uses observed intervals, not sample count", e.ObservedSeconds == 120 && e.HighSeconds == 120 && e.PluggedHighSeconds == 120);
        points.Add(CarePoint(1180, ac: false, segment: "b"));
        points.Add(CarePoint(1240, 10, false, "b"));
        points.Add(CarePoint(1300, 10, false, "b"));
        points.Add(CarePoint(5000, 10, false, "b"));
        e = BatteryCare.Exposure(points, 5000);
        Check("source changes, threshold crossings and sleep are not charged as exposure", e.ObservedSeconds == 240 && e.LowSeconds == 60 && e.HighSeconds == 120);
        points.Add(CarePoint(5060, 10, false, "restart"));
        Check("restart boundaries do not add exposure", BatteryCare.Exposure(points, 5060).ObservedSeconds == 240);
        Check("future records are excluded", BatteryCare.Exposure(points, 1059).ObservedSeconds == 0);
        Check("seven-day boundary clips a partial interval", BatteryCare.Exposure(points, 1030 + 7 * 86400).HighSeconds == 90);
        points[1].E = null;
        Check("unknown battery telemetry breaks the interval", BatteryCare.Exposure(points, 1120).ObservedSeconds == 0);
        points = new List<HistPoint> { new HistPoint { T = 1000 }, new HistPoint { T = 1060 } };
        Check("legacy desktop records cannot appear as low-charge exposure", BatteryCare.Exposure(points, 1060).ObservedSeconds == 0);
        points = new List<HistPoint> { CarePoint(1000), CarePoint(1000), CarePoint(900) };
        Check("duplicate and reversed timestamps add no observation time", BatteryCare.Exposure(points, 1120).ObservedSeconds == 0);

        points = new List<HistPoint>();
        const long day = 86400;
        for (int i = 0; i < 14; i++) points.Add(CarePoint((100 + i) * day, full: i < 7 ? 50000 : 48000));
        // Many readings on one noisy day must not dominate the weekly comparison.
        for (int i = 1; i < 100; i++) points.Add(CarePoint(113 * day + i, full: 70000));
        points.Sort((a, b) => a.T.CompareTo(b.T));
        CapacityTrend trend = BatteryCare.Trend(points, 114 * day);
        Check("capacity trend uses equally weighted daily medians", trend.Days == 14 && trend.FirstMwh == 50000 && trend.LastMwh == 48000);
        Check("short history cannot become a wear trend", BatteryCare.Trend(points, 105 * day).FirstMwh == null);
        Check("stale capacity does not appear current", BatteryCare.Trend(points, 122 * day).FirstMwh == null);
        points.Add(CarePoint(114 * day)); points[points.Count - 1].D = 70000;
        Check("design-reference changes restart capacity comparison", BatteryCare.Trend(points, 114 * day).Days == 1);
        points = new List<HistPoint> { CarePoint(100 * day), CarePoint(113 * day) };
        Check("two isolated days cannot imply a capacity trend", BatteryCare.Trend(points, 114 * day).FirstMwh == null);

        HistPoint old = JsonSerializer.Deserialize("{\"T\":1000,\"Pct\":80}", CompactJson.Default.HistPoint);
        Check("legacy history leaves health fields unknown", old.F == null && old.D == null);
        points = new List<HistPoint> { CarePoint(1000) };
        points[0].F = null;
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            string csv = BatteryCare.Csv(points);
            Check("CSV is locale independent and preserves missing capacity", csv.Contains(",90,true,40000,,60000\r\n", StringComparison.Ordinal));
            Check("CSV has no process names or segment identifiers", !csv.Contains("segment", StringComparison.Ordinal) && !csv.Contains("Top", StringComparison.Ordinal));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    static void ChargeControlChecks()
    {
        Config config = new Config { ResumeChargePercent = 55, PauseChargePercent = 75, ContinuousChargeCycling = true };
        byte firmwareMode = 1;
        bool delayResume = false, savedOwnership = false;
        int pauseRequests = 0, releaseRequests = 0;
        byte ReadMode() => firmwareMode;
        bool Save()
        {
            savedOwnership = config.OmenPauseOwned;
            return true;
        }
        void SetPaused(bool paused)
        {
            Check("charge write has persisted recovery ownership", savedOwnership);
            if (paused)
            {
                pauseRequests++;
                firmwareMode = 4;
            }
            else
            {
                releaseRequests++;
                if (!delayResume) firmwareMode = 1;
            }
        }
        string Enforce(int percent, bool? charging)
        {
            return OmenChargeControl.Enforce(config, percent, charging, ReadMode, SetPaused, Save, out _);
        }

        Enforce(74, true);
        Check("charge limit allows charging below the upper threshold", pauseRequests == 0);
        string status = Enforce(75, true);
        Check("charge limit pauses at the upper threshold and waits for Windows confirmation",
            pauseRequests == 1 && firmwareMode == 4 && status.Contains("Waiting for Windows", StringComparison.Ordinal));
        Check("charge limit holds within the band once Windows confirms the pause",
            Enforce(65, false).StartsWith("Holding at", StringComparison.Ordinal) && pauseRequests == 1);
        firmwareMode = 1;
        Enforce(65, true);
        Check("charge limit reapplies a lost pause within the band", firmwareMode == 4 && pauseRequests == 2);

        delayResume = true;
        try { Enforce(55, false); }
        catch (InvalidOperationException) { }
        Check("charge limit remembers a delayed resume at the lower threshold",
            releaseRequests == 1 && config.OmenPauseOwned && config.OmenReleasePending);
        string persisted = JsonSerializer.Serialize(config, PrettyJson.Default.Config);
        config = JsonSerializer.Deserialize(persisted, PrettyJson.Default.Config);
        firmwareMode = 1;
        Enforce(56, true);
        Check("charge limit completes the saved resume without pausing again in the band",
            !config.OmenPauseOwned && !config.OmenReleasePending && pauseRequests == 2);

        firmwareMode = 4;
        Enforce(75, false);
        OmenChargeControl.Release(config, ReadMode, SetPaused, Save);
        Check("charge limit leaves an externally paused battery alone",
            !config.OmenPauseOwned && pauseRequests == 2 && releaseRequests == 1);

        firmwareMode = 1;
        try { OmenChargeControl.Enforce(config, 75, true, ReadMode, SetPaused, () => false, out _); }
        catch (IOException) { }
        Check("charge limit skips a new firmware pause when ownership cannot be saved",
            !config.OmenPauseOwned && firmwareMode == 1 && pauseRequests == 2);
    }

    static void ChargeDischargeChecks()
    {
        Config config = new Config { OmenChargeLimitEnabled = true, OmenPauseOwned = true };
        byte firmwareMode = 4;
        bool savedDischarge = false, delayStop = false;
        int writes = 0;
        byte ReadMode() => firmwareMode;
        bool Save()
        {
            savedDischarge = config.OmenDischargeOwned;
            return true;
        }
        void SetMode(OmenChargeMode mode)
        {
            writes++;
            Check("the discharge operation persists recovery before writing", savedDischarge);
            firmwareMode = mode switch
            {
                OmenChargeMode.Discharge => 2,
                OmenChargeMode.Pause when !delayStop => 4,
                OmenChargeMode.Automatic when !delayStop => 1,
                _ => firmwareMode
            };
        }

        Check("discharge can start only above the upper limit on AC with an owned pause",
            OmenChargeControl.CanStartDischarge(config, true, 90) &&
            !OmenChargeControl.CanStartDischarge(config, false, 90) &&
            !OmenChargeControl.CanStartDischarge(config, true, 70) &&
            !OmenChargeControl.CanStartDischarge(new Config { OmenChargeLimitEnabled = true }, true, 90));
        try { OmenChargeControl.StartDischarge(config, ReadMode, SetMode, () => false); }
        catch (IOException) { }
        Check("discharge never writes when recovery could not be saved", writes == 0 && !config.OmenDischargeOwned);

        OmenChargeControl.StartDischarge(config, ReadMode, SetMode, Save);
        config.ContinuousChargeCycling = true;
        Check("cycling discharges through the upper threshold and stops at the minimum",
            OmenChargeControl.ShouldContinueDischarge(config, true, 70) &&
            OmenChargeControl.ShouldContinueDischarge(config, true, 41) &&
            !OmenChargeControl.ShouldContinueDischarge(config, true, 40));
        config.ContinuousChargeCycling = false;
        Check("an owned discharge continues only above the upper limit with valid telemetry and an active request",
            firmwareMode == 2 && OmenChargeControl.ShouldContinueDischarge(config, true, 71) &&
            !OmenChargeControl.ShouldContinueDischarge(config, true, 70) &&
            !OmenChargeControl.ShouldContinueDischarge(config, true, null) &&
            !OmenChargeControl.ShouldContinueDischarge(config, false, 90));

        delayStop = true;
        try { OmenChargeControl.StopDischarge(config, true, ReadMode, SetMode, Save); }
        catch (InvalidOperationException) { }
        string persisted = JsonSerializer.Serialize(config, PrettyJson.Default.Config);
        config = JsonSerializer.Deserialize(persisted, PrettyJson.Default.Config);
        Check("an unconfirmed stop leaves recovery armed across restart", config.OmenDischargeOwned && firmwareMode == 2);
        delayStop = false;
        OmenChargeControl.StopDischarge(config, true, ReadMode, SetMode, Save);
        Check("reaching the upper limit leaves the battery paused for normal hysteresis",
            firmwareMode == 4 && config.OmenPauseOwned && !config.OmenDischargeOwned &&
            OmenChargeControl.ShouldHold(config.OmenPauseOwned, 65, 40, 70));

        OmenChargeControl.StartDischarge(config, ReadMode, SetMode, Save);
        config.OmenChargeLimitEnabled = false;
        Check("disabling the limit ends the discharge request", !OmenChargeControl.ShouldContinueDischarge(config, true, 90));
        OmenChargeControl.StopDischarge(config, false, ReadMode, SetMode, Save);
        Check("stopping with the limit disabled restores automatic charging",
            firmwareMode == 1 && !config.OmenPauseOwned && !config.OmenDischargeOwned);

        config.OmenChargeLimitEnabled = true;
        config.ContinuousChargeCycling = true;
        void SetPause(bool paused) => firmwareMode = paused ? (byte)4 : (byte)1;
        for (int cycle = 0; cycle < 2; cycle++)
        {
            OmenChargeControl.Enforce(config, 70, false, ReadMode, SetPause, Save, out bool paused);
            Check("cycling starts a discharge at the maximum", paused && OmenChargeControl.CanStartDischarge(config, true, 70));
            OmenChargeControl.StartDischarge(config, ReadMode, SetMode, Save);
            Check("cycling ends discharge at the minimum", !OmenChargeControl.ShouldContinueDischarge(config, true, 40));
            OmenChargeControl.StopDischarge(config, false, ReadMode, SetMode, Save);
            OmenChargeControl.Enforce(config, 55, true, ReadMode, SetPause, Save, out paused);
            Check("cycling recharges through the band", !paused && firmwareMode == 1);
        }
        config.ContinuousChargeCycling = false;
        OmenChargeControl.Enforce(config, 70, false, ReadMode, SetPause, Save, out _);
        OmenChargeControl.Enforce(config, 69, false, ReadMode, SetPause, Save, out _);
        Check("single-limit mode tops up below the cap regardless of the minimum", firmwareMode == 1);
        config.OmenPauseOwned = true;
        config.ChargeDischargeStopped = true;
        Check("a manual stop survives subsequent polls above the cap", !OmenChargeControl.CanStartDischarge(config, true, 85));
    }
}
