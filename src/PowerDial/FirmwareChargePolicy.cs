using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace PowerDial
{
    // These providers edit a persistent firmware policy. None advertises forced
    // discharge. That separate operation is implemented by the OMEN controller.
    internal abstract class FirmwareChargePolicy
    {
        internal abstract string[] Choices { get; }
        internal abstract string Read();
        internal abstract void Write(string value);
        internal virtual bool HasCustomRange => false;

        internal virtual bool RequiresAdmin => true;
        internal virtual int MinimumStart => 50;
        internal virtual int MinimumGap => 5;

        internal static (int Start, int Stop)? ParseRange(string value, int minimumStart, int minimumGap)
        {
            var m = Regex.Match(value, @"^Custom:([0-9]{1,2})-([0-9]{1,3})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!m.Success) return null;
            int first = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int last = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            return first >= minimumStart && last <= 100 && last - first >= minimumGap ? (first, last) : null;
        }

        internal static FirmwareChargePolicy Detect(string manufacturer)
        {
            if (manufacturer.Contains("Lenovo", StringComparison.OrdinalIgnoreCase)) return LenovoPolicy.Find();
            if (manufacturer.Contains("Dell", StringComparison.OrdinalIgnoreCase))
                return DellPolicy.Find();
            if (manufacturer.Equals("HP", StringComparison.OrdinalIgnoreCase) ||
                manufacturer.Contains("Hewlett-Packard", StringComparison.OrdinalIgnoreCase))
                return HpPolicy.Find();
            return null;
        }

        protected static string Run(string path, params string[] options)
        {
            var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(path), RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string option in options) info.ArgumentList.Add(option);
            using var p = Process.Start(info);
            var output = p.StandardOutput.ReadToEndAsync();
            var errors = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(12000))
            {
                p.Kill();
                throw new TimeoutException("Firmware request timed out. Check the current policy before retrying.");
            }
            if (p.ExitCode != 0)
                throw new InvalidOperationException("Firmware utility returned code " + p.ExitCode + ". " +
                    (errors.Result + " " + output.Result).Trim());
            return output.Result;
        }

        internal sealed class LenovoPolicy : FirmwareChargePolicy
        {
            readonly string path;
            LenovoPolicy(string path) { this.path = path; }
            internal override string[] Choices => ["Custom", "Off"];
            internal override bool HasCustomRange => true;
            internal override bool RequiresAdmin => false;
            internal override int MinimumStart => 1;
            internal override int MinimumGap => 1;

            internal static LenovoPolicy Find()
            {
                foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                {
                    string root = Environment.GetFolderPath(folder);
                    if (root.Length == 0) continue;
                    string exe = Path.Combine(root, "Lenovo", "ChargeThreshold", "ChargeThreshold.exe");
                    if (File.Exists(exe)) return new LenovoPolicy(exe);
                }
                throw new InvalidOperationException(@"Install Lenovo's ChargeThreshold.exe in Program Files\Lenovo\ChargeThreshold with the Lenovo Power Manager driver.");
            }

            internal static string ParseStatus(string output)
            {
                string policy = null;
                foreach (string line in output.Split('\n').Select(l => l.Trim()))
                {
                    if (!line.StartsWith("Charge threshold for Battery #", StringComparison.OrdinalIgnoreCase)) continue;
                    var m = Regex.Match(line, @"^Charge threshold for Battery #[0-9]+: (OFF|Start at ([0-9]+)%, Stop at ([0-9]+)%)\.$",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (!m.Success) throw new InvalidOperationException("Unrecognized Lenovo battery status.");
                    string value = m.Groups[2].Success ? $"Custom:{m.Groups[2].Value}-{m.Groups[3].Value}" : "Off";
                    if (value != "Off" && ParseRange(value, 1, 1) == null)
                        throw new InvalidOperationException("Lenovo reported an unsupported threshold range.");
                    if (policy != null && policy != value)
                        throw new InvalidOperationException("The batteries have different policies. Manage them individually in Lenovo Vantage.");
                    policy = value;
                }
                return policy ?? throw new InvalidOperationException("Lenovo reported no battery policy. Check the Lenovo Power Manager driver and service.");
            }
            internal override string Read() => ParseStatus(Run(path, "status"));
            internal override void Write(string value)
            {
                if (value == "Off") { Run(path, "off"); return; }
                var limits = ParseRange(value, MinimumStart, MinimumGap) ?? throw new ArgumentException("Invalid Lenovo thresholds.");
                Run(path, "on", limits.Stop.ToString(CultureInfo.InvariantCulture), limits.Start.ToString(CultureInfo.InvariantCulture));
            }
        }
        internal sealed class DellPolicy : FirmwareChargePolicy
        {
            readonly string path;
            DellPolicy(string path) { this.path = path; }
            internal override bool HasCustomRange => true;
            internal override string[] Choices => ["Custom", "Standard", "Adaptive", "PrimAcUse", "Express"];

            internal static DellPolicy Find()
            {
                foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
                {
                    string root = Environment.GetFolderPath(folder);
                    if (root.Length == 0) continue;
                    string exe = Path.Combine(root, "Dell", "Command Configure",
                        Environment.Is64BitOperatingSystem ? "X86_64" : "X86", "cctk.exe");
                    if (File.Exists(exe)) return new DellPolicy(exe);
                }
                throw new InvalidOperationException("Dell Command | Configure was not found in its standard installation folders.");
            }

            internal static (int Start, int Stop)? Range(string value) => ParseRange(value, 50, 5);
            internal override string Read()
            {
                foreach (string line in Run(path, "--PrimaryBattChargeCfg").Split('\n'))
                {
                    string[] fields = line.Trim().Split('=', 2);
                    if (fields.Length != 2 || !fields[0].Trim().Equals("PrimaryBattChargeCfg", StringComparison.OrdinalIgnoreCase)) continue;
                    string value = fields[1].Trim();
                    if (Range(value).HasValue || Choices.Skip(1).Contains(value, StringComparer.OrdinalIgnoreCase)) return value;
                }
                throw new InvalidOperationException("Dell did not report a recognized primary battery policy.");
            }
            internal override void Write(string value)
            {
                if (!Range(value).HasValue && !Choices.Skip(1).Contains(value, StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("Dell requires at least five percentage points between start and stop.");
                Run(path, "--PrimaryBattChargeCfg=" + value);
            }
        }

        sealed class HpPolicy : FirmwareChargePolicy
        {
            const string Bios = @"\\.\root\HP\InstrumentedBIOS";
            const string Name = "Battery Health Manager";
            readonly string[] choices;
            HpPolicy(string[] choices) { this.choices = choices; }
            internal override string[] Choices => choices;
            static (string Current, string[] Values) Query()
            {
                using var query = new ManagementObjectSearcher(Bios,
                    "SELECT * FROM HP_BIOSEnumeration WHERE Name='Battery Health Manager'");
                using var results = query.Get();
                foreach (ManagementObject setting in results)
                using (setting)
                {
                    var values = setting["PossibleValues"] as string[] ?? [];
                    if (Convert.ToBoolean(setting["IsReadOnly"], CultureInfo.InvariantCulture) ||
                        !values.Any(v => v.Equals("Maximize My Battery Health", StringComparison.OrdinalIgnoreCase) ||
                                         v.Equals("Maximize Battery Health Management", StringComparison.OrdinalIgnoreCase))) break;
                    string current = setting["CurrentValue"] as string;
                    if (values.Contains(current, StringComparer.OrdinalIgnoreCase)) return (current, values);
                }
                throw new InvalidOperationException("HP firmware did not expose a writable Battery Health Manager preset.");
            }
            internal static HpPolicy Find() => new HpPolicy(Query().Values);
            internal override string Read() => Query().Current;
            internal override void Write(string value)
            {
                if (!choices.Contains(value, StringComparer.Ordinal)) throw new ArgumentException("Unknown HP battery preset.");
                using var query = new ManagementObjectSearcher(Bios, "SELECT * FROM HP_BIOSSettingInterface");
                using var results = query.Get();
                foreach (ManagementObject bios in results)
                using (bios)
                {
                    using var input = bios.GetMethodParameters("SetBIOSSetting");
                    input["Name"] = Name;
                    input["Value"] = value;
                    input["Password"] = "";
                    using var reply = bios.InvokeMethod("SetBIOSSetting", input, null);
                    if (reply?["Return"] is uint code && code == 0) return;
                    throw new InvalidOperationException("HP firmware declined the change. Check BIOS permissions or use BIOS setup.");
                }
                throw new InvalidOperationException("HP BIOS settings interface is unavailable.");
            }
        }
    }
}
