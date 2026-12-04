using Microsoft.Win32;
using System;
using System.IO;
using System.Management;

namespace PowerDial
{
    internal enum OmenChargeMode : byte { Automatic = 0, Discharge = 2, Pause = 5 }

    // Board 8901 / F.24. Forced discharge takes the adapter offline in Windows.
    internal static class OmenChargeControl
    {
        internal const byte Discharging = 2;
        const byte Paused = 4;

        // Forced discharge reads back as 2 or 3 depending on the moment. If no PowerDial
        // run owns it (a crash, or a non-admin copy took over), it keeps draining the pack
        // on AC indefinitely, so the hold and release paths reclaim it instead of failing.
        internal static bool IsDischarge(byte mode) => mode == 2 || mode == 3;

        internal static bool IsSupported()
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return Equals(bios?.GetValue("SystemManufacturer"), "HP")
                && Equals(bios.GetValue("BaseBoardProduct"), "8901")
                && Equals(bios.GetValue("BIOSVersion"), "F.24");
        }

        // A charge cap alone is insufficient evidence for forcing the adapter offline.
        // This command is verified only on this board/BIOS and needs a responding
        // mode channel. Detection only reads it. Actual transitions have separate
        // firmware and Windows power-source confirmation in UpdateDischarge.
        internal static bool DetectPluggedInDischarge()
        {
            if (!IsSupported()) return false;
            byte mode = ReadMode();
            return mode <= 1 || IsDischarge(mode) || mode == Paused;
        }

        internal static bool ShouldHold(bool held, int percent, int resume, int pause)
        {
            return percent >= pause || (held && percent > resume);
        }

        internal static bool NeedsControl(Config config) =>
            config.OmenChargeLimitEnabled || config.OmenPauseOwned || config.OmenDischargeOwned;

        internal static bool CanStartDischarge(Config config, bool onAc, int? percent) =>
            config.OmenChargeLimitEnabled && config.OmenPauseOwned && !config.OmenReleasePending &&
            !config.OmenDischargeOwned && !config.ChargeDischargeStopped && onAc &&
            percent > DischargeTarget(config);

        internal static int DischargeTarget(Config config) =>
            config.ContinuousChargeCycling ? config.ResumeChargePercent : config.PauseChargePercent;

        internal static bool ShouldContinueDischarge(Config config, bool requested, int? percent) =>
            requested && !config.ChargeDischargeStopped && config.OmenChargeLimitEnabled && config.OmenDischargeOwned &&
            percent > DischargeTarget(config);

        internal static void StartDischarge(Config config, Func<byte> readMode, Action<OmenChargeMode> setMode, Func<bool> save)
        {
            if (readMode() != Paused)
                throw new InvalidOperationException("Wait for HP firmware to confirm that charging is paused.");
            SaveState(config, true, false, true, save);
            setMode(OmenChargeMode.Discharge);
        }

        internal static void StopDischarge(Config config, bool hold, Func<byte> readMode,
            Action<OmenChargeMode> setMode, Func<bool> save)
        {
            if (!config.OmenDischargeOwned) return;

            setMode(hold ? OmenChargeMode.Pause : OmenChargeMode.Automatic);
            byte mode = readMode();
            if (hold ? mode != Paused : mode > 1)
                throw new InvalidOperationException("Waiting for HP firmware to confirm discharge has stopped.");
            SaveState(config, hold, false, false, save);
        }

        internal static string Enforce(Config config, int percent, bool? charging,
            Func<byte> readMode, Action<bool> setPaused, Func<bool> save, out bool confirmedPause)
        {
            confirmedPause = false;
            bool held = config.ContinuousChargeCycling && !config.ChargeDischargeStopped &&
                config.OmenPauseOwned && !config.OmenReleasePending;
            if (!ShouldHold(held, percent, config.ResumeChargePercent, config.PauseChargePercent))
            {
                Release(config, readMode, setPaused, save);
                return config.ContinuousChargeCycling && !config.ChargeDischargeStopped
                    ? $"Cycling {config.ResumeChargePercent}%–{config.PauseChargePercent}% · Charging allowed"
                    : $"Charging allowed up to {config.PauseChargePercent}%";
            }

            byte mode = readMode();
            if (mode <= 1 || IsDischarge(mode) || (mode == Paused && config.OmenPauseOwned && charging == true))
            {
                // Persist the recovery obligation before the firmware write.
                SaveState(config, true, false, false, save);
                setPaused(true);
                mode = readMode();
            }

            if (mode == Paused)
            {
                if (config.OmenPauseOwned) SaveState(config, true, false, false, save);
                if (charging != false) return "Waiting for Windows to confirm charging has stopped.";
                confirmedPause = config.OmenPauseOwned;
                return config.OmenPauseOwned
                    ? $"Holding at {percent}%"
                    : "HP firmware has paused charging.";
            }
            if (mode <= 1) return "Waiting for HP firmware to confirm the charging pause.";
            throw new InvalidOperationException($"HP firmware reported an unexpected charging mode ({mode}).");
        }

        internal static void Release(Config config, Func<byte> readMode, Action<bool> setPaused, Func<bool> save)
        {
            if (!config.OmenPauseOwned && !IsDischarge(readMode())) return;
            if (!config.OmenReleasePending)
            {
                // Remember the request across delayed read-back and a restart. A
                // config write failure should still allow automatic charging to resume.
                config.OmenReleasePending = true;
                save();
            }
            byte mode = readMode();
            if (mode == Paused || IsDischarge(mode))
            {
                setPaused(false);
                mode = readMode();
            }
            if (mode > 1)
                throw new InvalidOperationException($"Automatic charging is awaiting HP firmware confirmation (mode {mode}).");
            SaveState(config, false, false, false, save);
        }

        static void SaveState(Config config, bool owned, bool releasing, bool discharging, Func<bool> save)
        {
            bool wasOwned = config.OmenPauseOwned, wasReleasing = config.OmenReleasePending;
            bool wasDischarging = config.OmenDischargeOwned;
            if (wasOwned == owned && wasReleasing == releasing && wasDischarging == discharging) return;
            config.OmenPauseOwned = owned;
            config.OmenReleasePending = releasing;
            config.OmenDischargeOwned = discharging;
            if (save()) return;
            config.OmenPauseOwned = wasOwned;
            config.OmenReleasePending = wasReleasing;
            config.OmenDischargeOwned = wasDischarging;
            throw new IOException("Could not save charging recovery information.");
        }

        internal static byte ReadMode() => Exchange(false, OmenChargeMode.Automatic);

        internal static void SetPaused(bool pause) => SetMode(pause ? OmenChargeMode.Pause : OmenChargeMode.Automatic);

        internal static void SetMode(OmenChargeMode mode)
        {
            byte result = Exchange(true, mode);
            if (result != 0)
                throw new InvalidOperationException($"HP firmware declined the charging request (result {result}).");
        }

        static byte Exchange(bool write, OmenChargeMode mode)
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            using var deviceClass = new ManagementClass(scope, new ManagementPath("hpqBIntM"), null);
            using var devices = deviceClass.GetInstances(new System.Management.EnumerationOptions
            {
                Rewindable = false,
                Timeout = TimeSpan.FromSeconds(5)
            });
            ManagementObject active = null;
            try
            {
                // Enumerate the device class and check Active locally, as the HP diagnostic does.
                foreach (ManagementObject device in devices)
                {
                    if (device["Active"] is not true) { device.Dispose(); continue; }
                    if (active != null)
                    {
                        device.Dispose();
                        throw new InvalidOperationException("Multiple active HP firmware interfaces were found.");
                    }
                    active = device;
                }
                if (active == null) throw new InvalidOperationException("No active HP firmware interface was found.");

                using var dataClass = new ManagementClass(scope, new ManagementPath("hpqBDataIn"), null);
                using var data = dataClass.CreateInstance();
                using var input = active.GetMethodParameters("hpqBIOSInt4");
                data["Sign"] = new byte[] { 83, 69, 67, 85 }; // SECU
                data["Command"] = write ? 2u : 1u;
                data["CommandType"] = 0x2Bu;
                data["Size"] = 4u;
                data["hpqBData"] = new byte[] { 0, (byte)mode, 0, 0 };
                input["InData"] = data;
                using var output = active.InvokeMethod("hpqBIOSInt4", input, null);
                using var reply = output?["OutData"] as ManagementBaseObject;
                if (reply?["rwReturnCode"] is not uint code)
                    throw new InvalidOperationException("HP battery control returned no firmware status code.");
                if (code != 0) throw new InvalidOperationException($"HP battery-control firmware error {code}.");
                if (reply["Data"] is byte[] bytes && bytes.Length == 4) return bytes[0];
                throw new InvalidOperationException("HP battery control returned an invalid four-byte payload.");
            }
            finally { active?.Dispose(); }
        }
    }
}
