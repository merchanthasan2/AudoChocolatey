using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace QuantumUpdater.Services;

public sealed record HardwareFact(string Label, string Value);

public sealed record SmbiosMemoryModule(
    string Locator,
    long CapacityBytes,
    string MemoryType,
    int SpeedMtPerSec,
    string? Manufacturer,
    string? PartNumber);

public sealed record SmbiosSnapshot(
    string? BiosVendor,
    string? BiosVersion,
    string? BiosDate,
    string? SystemManufacturer,
    string? SystemModel,
    string? BoardManufacturer,
    string? BoardProduct,
    string? CpuSocket,
    int? CpuMaxClockMhz,
    int? CpuCurrentClockMhz,
    int? CpuPhysicalCores,
    int? CpuLogicalThreads,
    int TotalMemorySlots,
    int PopulatedMemorySlots,
    IReadOnlyList<SmbiosMemoryModule> MemoryModules,
    IReadOnlyList<string> CacheDescriptions);

public sealed record HardwareSection(
    string Title,
    string Summary,
    IReadOnlyList<HardwareFact> Facts);

public sealed record HardwareReport(
    DateTimeOffset CapturedAt,
    string ComputerName,
    HardwareSection Processor,
    HardwareSection MotherboardAndBios,
    HardwareSection Memory,
    HardwareSection Graphics,
    HardwareSection CoolingAndSensors,
    HardwareSection Storage,
    HardwareSection NetworkAndPower,
    HardwareSection OperatingSystem);

/// <summary>
/// Reads detailed CPU-Z / GPU-Z / HWiNFO-style hardware telemetry using Win32 SMBIOS tables
/// (GetSystemFirmwareTable 'RSMB'), Registry hardware keys, P/Invoke memory/power APIs,
/// NetworkInterface, and optional COM WMI cooling/thermal probes. Pure C#, no WinUI or external NuGet deps.
/// </summary>
[SupportedOSPlatform("windows")]
public static class HardwareInfoService
{
    private const uint RsmbSignature = 0x52534D42; // 'RSMB'

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static HardwareReport Collect()
    {
        var smbios = TryReadSmbios();
        var now = DateTimeOffset.Now;

        return new HardwareReport(
            CapturedAt: now,
            ComputerName: Environment.MachineName,
            Processor: ReadProcessorSection(smbios),
            MotherboardAndBios: ReadMotherboardSection(smbios),
            Memory: ReadMemorySection(smbios),
            Graphics: ReadGraphicsSection(),
            CoolingAndSensors: ReadCoolingAndThermalSection(),
            Storage: ReadStorageSection(),
            NetworkAndPower: ReadNetworkAndPowerSection(),
            OperatingSystem: ReadOsSection());
    }

    public static string FormatSectionText(HardwareSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var sb = new StringBuilder();
        sb.AppendLine($"=== {section.Title} ===");
        if (!string.IsNullOrWhiteSpace(section.Summary))
        {
            sb.AppendLine($"Summary: {section.Summary}");
        }
        foreach (var fact in section.Facts)
        {
            sb.AppendLine($"{fact.Label,-26}: {fact.Value}");
        }
        return sb.ToString().TrimEnd();
    }

    public static string FormatFullTextReport(HardwareReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sb = new StringBuilder();
        sb.AppendLine($"DeskVerve System Information Report");
        sb.AppendLine($"PC Name   : {report.ComputerName}");
        sb.AppendLine($"Captured  : {report.CapturedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine(new string('=', 64));
        sb.AppendLine();

        foreach (var section in new[]
        {
            report.Processor,
            report.MotherboardAndBios,
            report.Memory,
            report.Graphics,
            report.CoolingAndSensors,
            report.Storage,
            report.NetworkAndPower,
            report.OperatingSystem,
        })
        {
            sb.AppendLine(FormatSectionText(section));
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatJsonReport(HardwareReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, JsonOptions);
    }

    /// <summary>Parses a raw Windows GetSystemFirmwareTable('RSMB') buffer cleanly for tests and runtime.</summary>
    public static SmbiosSnapshot ParseSmbios(byte[] rawTable)
    {
        ArgumentNullException.ThrowIfNull(rawTable);

        string? biosVendor = null;
        string? biosVersion = null;
        string? biosDate = null;
        string? sysMfg = null;
        string? sysModel = null;
        string? boardMfg = null;
        string? boardProduct = null;
        string? cpuSocket = null;
        int? cpuMaxClock = null;
        int? cpuCurrClock = null;
        int? cpuCores = null;
        int? cpuThreads = null;
        var modules = new List<SmbiosMemoryModule>();
        var caches = new List<string>();
        int totalSlots = 0;

        // RawSMBIOSData header: 8 bytes (Used20, Major, Minor, DmiRev, DWORD Length)
        if (rawTable.Length <= 8)
        {
            return new SmbiosSnapshot(null, null, null, null, null, null, null, null, null, null, null, null, 0, 0, modules, caches);
        }

        int pos = 8;
        while (pos + 4 <= rawTable.Length)
        {
            byte type = rawTable[pos];
            byte length = rawTable[pos + 1];
            if (length < 4 || pos + length > rawTable.Length)
            {
                break;
            }

            var strings = ReadSmbiosStrings(rawTable, pos + length, out int nextPos);

            switch (type)
            {
                case 0: // BIOS Information
                    biosVendor ??= GetSmbiosString(rawTable, pos, length, 0x04, strings);
                    biosVersion ??= GetSmbiosString(rawTable, pos, length, 0x05, strings);
                    biosDate ??= GetSmbiosString(rawTable, pos, length, 0x08, strings);
                    break;

                case 1: // System Information
                    sysMfg ??= GetSmbiosString(rawTable, pos, length, 0x04, strings);
                    sysModel ??= GetSmbiosString(rawTable, pos, length, 0x05, strings);
                    break;

                case 2: // Baseboard
                    boardMfg ??= GetSmbiosString(rawTable, pos, length, 0x04, strings);
                    boardProduct ??= GetSmbiosString(rawTable, pos, length, 0x05, strings);
                    break;

                case 4: // Processor
                    cpuSocket ??= GetSmbiosString(rawTable, pos, length, 0x04, strings);
                    if (length >= 0x18)
                    {
                        ushort maxSpd = BitConverter.ToUInt16(rawTable, pos + 0x14);
                        ushort curSpd = BitConverter.ToUInt16(rawTable, pos + 0x16);
                        if (maxSpd > 0) cpuMaxClock ??= maxSpd;
                        if (curSpd > 0) cpuCurrClock ??= curSpd;
                    }
                    if (length >= 0x26)
                    {
                        int c = rawTable[pos + 0x23];
                        int t = rawTable[pos + 0x25];
                        if (c == 0xFF && length >= 0x2C) c = BitConverter.ToUInt16(rawTable, pos + 0x2A);
                        if (t == 0xFF && length >= 0x30) t = BitConverter.ToUInt16(rawTable, pos + 0x2E);
                        if (c > 0) cpuCores ??= c;
                        if (t > 0) cpuThreads ??= t;
                    }
                    break;

                case 7: // Cache Information
                    if (length >= 0x0B)
                    {
                        string? sock = GetSmbiosString(rawTable, pos, length, 0x04, strings);
                        ushort cfg = BitConverter.ToUInt16(rawTable, pos + 0x05);
                        int level = (cfg & 0x07) + 1;
                        ushort rawSize = BitConverter.ToUInt16(rawTable, pos + 0x09);
                        uint sizeKb = (rawSize & 0x8000) != 0 ? (uint)(rawSize & 0x7FFF) * 64u : (uint)rawSize;
                        if (length >= 0x1B && rawSize == 0xFFFF)
                        {
                            uint ext = BitConverter.ToUInt32(rawTable, pos + 0x17);
                            sizeKb = (ext & 0x80000000u) != 0 ? (ext & 0x7FFFFFFFu) * 64u : ext;
                        }
                        if (sizeKb > 0)
                        {
                            string formatted = sizeKb >= 1024 ? $"{sizeKb / 1024.0:0.#} MB" : $"{sizeKb} KB";
                            caches.Add($"L{level}{(string.IsNullOrWhiteSpace(sock) ? "" : $" ({sock})")}: {formatted}");
                        }
                    }
                    break;

                case 17: // Memory Device
                    totalSlots++;
                    if (length >= 0x13)
                    {
                        ushort rawSize = BitConverter.ToUInt16(rawTable, pos + 0x0C);
                        long bytes = 0;
                        if (rawSize == 0x7FFF && length >= 0x20)
                        {
                            uint extMb = BitConverter.ToUInt32(rawTable, pos + 0x1C);
                            bytes = (long)extMb * 1024L * 1024L;
                        }
                        else if (rawSize > 0 && rawSize != 0xFFFF)
                        {
                            bool inKb = (rawSize & 0x8000) != 0;
                            long qty = rawSize & 0x7FFF;
                            bytes = inKb ? qty * 1024L : qty * 1024L * 1024L;
                        }

                        if (bytes > 0)
                        {
                            string locator = GetSmbiosString(rawTable, pos, length, 0x10, strings) ?? $"Slot {totalSlots}";
                            string? bank = GetSmbiosString(rawTable, pos, length, 0x11, strings);
                            string fullLoc = !string.IsNullOrWhiteSpace(bank) && !locator.Contains(bank, StringComparison.OrdinalIgnoreCase)
                                ? $"{bank} · {locator}"
                                : locator;
                            string memType = DecodeMemoryType(rawTable[pos + 0x12]);
                            int spd = length >= 0x17 ? BitConverter.ToUInt16(rawTable, pos + 0x15) : 0;
                            if (length >= 0x22)
                            {
                                ushort cfgSpd = BitConverter.ToUInt16(rawTable, pos + 0x20);
                                if (cfgSpd > 0) spd = cfgSpd;
                            }
                            string? mfg = length >= 0x18 ? GetSmbiosString(rawTable, pos, length, 0x17, strings) : null;
                            string? part = length >= 0x1B ? GetSmbiosString(rawTable, pos, length, 0x1A, strings) : null;
                            modules.Add(new SmbiosMemoryModule(fullLoc, bytes, memType, spd, mfg, part));
                        }
                    }
                    break;

                case 127: // End-of-table
                    pos = rawTable.Length;
                    continue;
            }

            if (nextPos <= pos) break;
            pos = nextPos;
        }

        return new SmbiosSnapshot(
            BiosVendor: biosVendor,
            BiosVersion: biosVersion,
            BiosDate: biosDate,
            SystemManufacturer: sysMfg,
            SystemModel: sysModel,
            BoardManufacturer: boardMfg,
            BoardProduct: boardProduct,
            CpuSocket: cpuSocket,
            CpuMaxClockMhz: cpuMaxClock,
            CpuCurrentClockMhz: cpuCurrClock,
            CpuPhysicalCores: cpuCores,
            CpuLogicalThreads: cpuThreads,
            TotalMemorySlots: totalSlots,
            PopulatedMemorySlots: modules.Count,
            MemoryModules: modules,
            CacheDescriptions: caches);
    }

    private static HardwareSection ReadProcessorSection(SmbiosSnapshot? smbios)
    {
        string cpuName = ReadRegString(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")
            ?? $"{Environment.ProcessorCount} logical CPUs";
        string identifier = ReadRegString(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "Identifier") ?? "Unknown";
        string vendor = ReadRegString(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "VendorIdentifier") ?? "Unknown";
        int? regMhz = ReadRegInt(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz");

        var facts = new List<HardwareFact>
        {
            new("Processor Name", cpuName),
            new("Vendor / ID", $"{vendor} · {identifier}"),
            new("Architecture", $"{RuntimeInformation.ProcessArchitecture} on {RuntimeInformation.OSArchitecture}"),
        };

        if (!string.IsNullOrWhiteSpace(smbios?.CpuSocket))
        {
            facts.Add(new("Socket", smbios.CpuSocket));
        }

        string coreSummary = smbios?.CpuPhysicalCores is int c && c > 0
            ? $"{c} Cores / {smbios.CpuLogicalThreads ?? Environment.ProcessorCount} Threads"
            : $"{Environment.ProcessorCount} Logical Processors";
        facts.Add(new("Cores / Threads", coreSummary));

        int baseMhz = smbios?.CpuCurrentClockMhz ?? regMhz ?? 0;
        if (baseMhz > 0 || (smbios?.CpuMaxClockMhz ?? 0) > 0)
        {
            string clk = smbios?.CpuMaxClockMhz is int max && max > 0
                ? $"Base ~{baseMhz} MHz (Max boost {max} MHz)"
                : $"~{baseMhz} MHz";
            facts.Add(new("Clock Speed", clk));
        }

        if (smbios is not null && smbios.CacheDescriptions.Count > 0)
        {
            facts.Add(new("Cache Hierarchy", string.Join(" · ", smbios.CacheDescriptions.Distinct())));
        }

        return new HardwareSection("Processor (CPU)", $"{cpuName} · {coreSummary}", facts);
    }

    private static HardwareSection ReadMotherboardSection(SmbiosSnapshot? smbios)
    {
        const string biosKey = @"HARDWARE\DESCRIPTION\System\BIOS";
        string sysMfg = smbios?.SystemManufacturer ?? ReadRegString(Registry.LocalMachine, biosKey, "SystemManufacturer") ?? "Unknown";
        string sysProd = smbios?.SystemModel ?? ReadRegString(Registry.LocalMachine, biosKey, "SystemProductName") ?? "Unknown";
        string boardMfg = smbios?.BoardManufacturer ?? ReadRegString(Registry.LocalMachine, biosKey, "BaseBoardManufacturer") ?? sysMfg;
        string boardProd = smbios?.BoardProduct ?? ReadRegString(Registry.LocalMachine, biosKey, "BaseBoardProduct") ?? "Unknown";
        string biosVendor = smbios?.BiosVendor ?? ReadRegString(Registry.LocalMachine, biosKey, "BIOSVendor") ?? "Unknown";
        string biosVer = smbios?.BiosVersion ?? ReadRegString(Registry.LocalMachine, biosKey, "BIOSVersion") ?? "Unknown";
        string biosDate = smbios?.BiosDate ?? ReadRegString(Registry.LocalMachine, biosKey, "BIOSReleaseDate") ?? "Unknown";

        var facts = new List<HardwareFact>
        {
            new("System Model", $"{sysMfg} {sysProd}".Trim()),
            new("Motherboard", $"{boardMfg} {boardProd}".Trim()),
            new("BIOS Vendor", biosVendor),
            new("BIOS Version / Date", $"{biosVer} ({biosDate})"),
        };

        return new HardwareSection("Motherboard & BIOS", $"{boardMfg} {boardProd}".Trim(), facts);
    }

    private static HardwareSection ReadMemorySection(SmbiosSnapshot? smbios)
    {
        var facts = new List<HardwareFact>();
        string totalLabel = "Unavailable";

        var ms = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
        {
            double totalGb = ms.ullTotalPhys / 1024d / 1024d / 1024d;
            double availGb = ms.ullAvailPhys / 1024d / 1024d / 1024d;
            double usedGb = Math.Max(0, totalGb - availGb);
            totalLabel = $"{totalGb:0.#} GB RAM ({ms.dwMemoryLoad}% in use)";
            facts.Add(new("Installed Physical RAM", $"{totalGb:0.##} GB"));
            facts.Add(new("In Use / Available", $"{usedGb:0.##} GB used · {availGb:0.##} GB available ({ms.dwMemoryLoad}% load)"));
        }

        if (smbios is not null && smbios.TotalMemorySlots > 0)
        {
            facts.Add(new("Memory Slots Used", $"{smbios.PopulatedMemorySlots} of {smbios.TotalMemorySlots} DIMM slots populated"));
            foreach (var mod in smbios.MemoryModules)
            {
                double gb = mod.CapacityBytes / 1024d / 1024d / 1024d;
                var speed = mod.SpeedMtPerSec > 0 ? $" @ {mod.SpeedMtPerSec} MT/s" : "";
                var maker = string.IsNullOrWhiteSpace(mod.Manufacturer) ? "" : $" · {mod.Manufacturer}";
                var part = string.IsNullOrWhiteSpace(mod.PartNumber) ? "" : $" ({mod.PartNumber})";
                facts.Add(new(mod.Locator, $"{gb:0.#} GB {mod.MemoryType}{speed}{maker}{part}"));
            }
        }

        return new HardwareSection("Memory (RAM)", totalLabel, facts);
    }

    private static HardwareSection ReadGraphicsSection()
    {
        var facts = new List<HardwareFact>();
        var adapterNames = new List<string>();
        try
        {
            using var displayClass = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (displayClass is not null)
            {
                int idx = 1;
                foreach (var subName in displayClass.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !char.IsDigit(subName[0])) continue;
                    using var sub = displayClass.OpenSubKey(subName);
                    var desc = sub?.GetValue("DriverDesc") as string;
                    if (string.IsNullOrWhiteSpace(desc)) continue;

                    desc = desc.Trim();
                    adapterNames.Add(desc);

                    var driverVer = sub?.GetValue("DriverVersion") as string ?? "Unknown";
                    var driverDate = sub?.GetValue("DriverDate") as string ?? "";
                    var vramText = ReadVramText(sub);
                    var chipType = sub?.GetValue("HardwareInformation.ChipType") as string;

                    var details = new List<string> { vramText, $"Driver {driverVer}" };
                    if (!string.IsNullOrWhiteSpace(driverDate)) details.Add(driverDate);
                    if (!string.IsNullOrWhiteSpace(chipType)) details.Add(chipType.Trim());

                    facts.Add(new($"GPU #{idx++} ({desc})", string.Join(" · ", details)));
                }
            }
        }
        catch
        {
            // Ignore restricted adapter key.
        }

        if (facts.Count == 0)
        {
            facts.Add(new("Display Adapter", "Standard Display Adapter"));
        }

        string summary = adapterNames.Count > 0 ? string.Join(" · ", adapterNames.Distinct(StringComparer.OrdinalIgnoreCase)) : "Display Adapter";
        return new HardwareSection("Graphics (GPU)", summary, facts);
    }

    private static HardwareSection ReadCoolingAndThermalSection()
    {
        var facts = new List<HardwareFact>();
        int thermalCount = 0;
        int fanCount = 0;

        TryQueryWmi("root\\WMI", "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature", props =>
        {
            if (props.TryGetValue("CurrentTemperature", out var raw) && raw is not null)
            {
                double tenthsK = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                double celsius = Math.Round((tenthsK - 2732.0) / 10.0, 1);
                if (celsius is > -30 and < 150)
                {
                    thermalCount++;
                    string zone = props.TryGetValue("InstanceName", out var inst) && inst is string s && !string.IsNullOrWhiteSpace(s)
                        ? s.Split('\\').LastOrDefault() ?? $"Thermal Zone {thermalCount}"
                        : $"Thermal Zone {thermalCount}";
                    facts.Add(new($"Temp ({zone})", $"{celsius:0.0} °C ({celsius * 9 / 5 + 32:0.0} °F)"));
                }
            }
        });

        TryQueryWmi("root\\CIMV2", "SELECT Name, DesiredSpeed, Status FROM Win32_Fan", props =>
        {
            fanCount++;
            string name = props.TryGetValue("Name", out var n) ? n?.ToString() ?? $"Fan {fanCount}" : $"Fan {fanCount}";
            string speed = props.TryGetValue("DesiredSpeed", out var d) && d is not null && Convert.ToInt64(d, CultureInfo.InvariantCulture) > 0
                ? $"{d} RPM"
                : "Speed controlled by EC / BIOS";
            string status = props.TryGetValue("Status", out var st) ? st?.ToString() ?? "OK" : "OK";
            facts.Add(new($"Fan ({name})", $"{speed} · Status: {status}"));
        });

        TryQueryWmi("root\\CIMV2", "SELECT Name, CurrentReading FROM Win32_TemperatureProbe", props =>
        {
            if (props.TryGetValue("CurrentReading", out var raw) && raw is not null)
            {
                double tenthsC = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                double c = tenthsC > 200 ? tenthsC / 10.0 : tenthsC;
                if (c is > 0 and < 140)
                {
                    thermalCount++;
                    string name = props.TryGetValue("Name", out var n) ? n?.ToString() ?? "Probe" : "Probe";
                    facts.Add(new($"Probe ({name})", $"{c:0.0} °C"));
                }
            }
        });

        if (facts.Count == 0)
        {
            facts.Add(new("Firmware Thermal / Fan Sensors", "No ACPI/WMI fan RPM or thermal zone sensors exposed directly by Windows on this board."));
            facts.Add(new("Recommended Sensor App", "Install HWiNFO or FanControl below to read motherboard EC, pump, and GPU fan RPM curves."));
        }

        string summary = thermalCount > 0 || fanCount > 0
            ? $"{thermalCount} thermal sensor(s), {fanCount} fan object(s)"
            : "ACPI/EC sensors managed by OEM firmware (use HWiNFO / FanControl for full EC RPM)";
        return new HardwareSection("Cooling, Fans & Thermals", summary, facts);
    }

    private static HardwareSection ReadStorageSection()
    {
        var facts = new List<HardwareFact>();
        try
        {
            using var diskEnum = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\disk\Enum");
            if (diskEnum is not null)
            {
                int count = ReadRegInt(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\disk\Enum", "Count") ?? 0;
                for (int i = 0; i < count; i++)
                {
                    if (diskEnum.GetValue(i.ToString(CultureInfo.InvariantCulture)) is string pnp && !string.IsNullOrWhiteSpace(pnp))
                    {
                        var friendly = ParseDiskFriendlyName(pnp);
                        facts.Add(new($"Physical Drive {i}", friendly));
                    }
                }
            }
        }
        catch
        {
            // Ignore Enum restriction.
        }

        long totalAll = 0;
        long freeAll = 0;
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                double totalGb = drive.TotalSize / 1024d / 1024d / 1024d;
                double freeGb = drive.AvailableFreeSpace / 1024d / 1024d / 1024d;
                if (drive.DriveType == DriveType.Fixed)
                {
                    totalAll += drive.TotalSize;
                    freeAll += drive.AvailableFreeSpace;
                }
                string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.DriveType.ToString() : drive.VolumeLabel;
                facts.Add(new($"Volume {drive.Name.TrimEnd('\\')} ({label})", $"{freeGb:0.#} GB free of {totalGb:0.#} GB · {drive.DriveFormat}"));
            }
            catch
            {
                // Ignore unready drive.
            }
        }

        string summary = totalAll > 0
            ? $"{freeAll / 1024d / 1024d / 1024d:0.#} GB free of {totalAll / 1024d / 1024d / 1024d:0.#} GB fixed storage"
            : "Drives detected";
        return new HardwareSection("Storage & Physical Drives", summary, facts);
    }

    private static HardwareSection ReadNetworkAndPowerSection()
    {
        var facts = new List<HardwareFact>();
        string powerSummary = "Desktop (AC)";

        if (GetSystemPowerStatus(out var ps))
        {
            if ((ps.BatteryFlag & 128) != 0)
            {
                powerSummary = "Desktop / AC Power";
            }
            else
            {
                string pct = ps.BatteryLifePercent <= 100 ? $"{ps.BatteryLifePercent}%" : "Unknown";
                string ac = ps.ACLineStatus == 1 ? "Plugged in" : "On battery";
                powerSummary = $"Battery {pct} ({ac})";
            }
            facts.Add(new("Power Source", powerSummary));
        }

        int activeCount = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (nic.OperationalStatus != OperationalStatus.Up) continue;

            activeCount++;
            var props = nic.GetIPProperties();
            var ipv4 = props.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString())
                .FirstOrDefault() ?? "No IPv4";
            string speed = nic.Speed > 0
                ? (nic.Speed >= 1_000_000_000 ? $"{nic.Speed / 1_000_000_000.0:0.#} Gbps" : $"{nic.Speed / 1_000_000.0:0.#} Mbps")
                : "Connected";
            facts.Add(new(nic.Name, $"{nic.Description} · {speed} · IP {ipv4}"));
        }

        if (activeCount == 0)
        {
            facts.Add(new("Network", "No active adapters"));
        }

        return new HardwareSection("Network & Power", $"{powerSummary} · {activeCount} active adapter(s)", facts);
    }

    private static HardwareSection ReadOsSection()
    {
        const string cvKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        string product = ReadRegString(Registry.LocalMachine, cvKey, "ProductName") ?? "Windows";
        string dispVer = ReadRegString(Registry.LocalMachine, cvKey, "DisplayVersion") ?? "";
        string build = ReadRegString(Registry.LocalMachine, cvKey, "CurrentBuildNumber") ?? "";
        int? ubr = ReadRegInt(Registry.LocalMachine, cvKey, "UBR");
        string fullBuild = ubr.HasValue ? $"{build}.{ubr}" : build;

        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string uptimeStr = uptime.TotalDays >= 1
            ? $"{(int)uptime.TotalDays}d {uptime.Hours}h {uptime.Minutes}m"
            : $"{(int)uptime.TotalHours}h {uptime.Minutes}m";

        var facts = new List<HardwareFact>
        {
            new("Operating System", RuntimeInformation.OSDescription),
            new("Edition / Version", $"{product} {dispVer}".Trim()),
            new("Build Number", fullBuild),
            new("Computer Name", Environment.MachineName),
            new("System Uptime", uptimeStr),
            new(".NET Runtime", RuntimeInformation.FrameworkDescription),
        };

        return new HardwareSection("Operating System & Uptime", $"{RuntimeInformation.OSDescription} (Build {fullBuild})", facts);
    }

    private static string ParseDiskFriendlyName(string pnpInstance)
    {
        // Format: SCSI\Disk&Ven_Samsung&Prod_SSD_980_PRO\...
        int idx = pnpInstance.IndexOf("Disk&", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return pnpInstance;
        var rest = pnpInstance[(idx + 5)..].Split('\\')[0];
        return rest.Replace("Ven_", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Prod_", "", StringComparison.OrdinalIgnoreCase)
            .Replace('&', ' ')
            .Replace('_', ' ')
            .Trim();
    }

    private static string ReadVramText(RegistryKey? sub)
    {
        if (sub is null) return "VRAM unknown";
        object? qw = sub.GetValue("HardwareInformation.qwMemorySize");
        if (qw is long l && l > 0)
        {
            return l >= 1024L * 1024 * 1024 ? $"{l / 1024d / 1024d / 1024d:0.#} GB VRAM" : $"{l / (1024 * 1024)} MB VRAM";
        }
        object? dw = sub.GetValue("HardwareInformation.MemorySize");
        if (dw is int i && i > 0)
        {
            long bytes = unchecked((uint)i);
            return bytes >= 1024L * 1024 * 1024 ? $"{bytes / 1024d / 1024d / 1024d:0.#} GB VRAM" : $"{bytes / (1024 * 1024)} MB VRAM";
        }
        return "Shared system memory";
    }

    private static void TryQueryWmi(string ns, string wql, Action<Dictionary<string, object?>> onRow)
    {
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null) return;
            object? locator = Activator.CreateInstance(locatorType);
            if (locator is null) return;

            object? services = locatorType.InvokeMember(
                "ConnectServer",
                BindingFlags.InvokeMethod,
                null,
                locator,
                [".", ns]);
            if (services is null) return;

            object? items = services.GetType().InvokeMember(
                "ExecQuery",
                BindingFlags.InvokeMethod,
                null,
                services,
                [wql]);
            if (items is not System.Collections.IEnumerable enumerable) return;

            foreach (var obj in enumerable)
            {
                if (obj is null) continue;
                var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                object? propsObj = obj.GetType().InvokeMember("Properties_", BindingFlags.GetProperty, null, obj, null);
                if (propsObj is System.Collections.IEnumerable propEnum)
                {
                    foreach (var p in propEnum)
                    {
                        if (p is null) continue;
                        string? name = p.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, p, null) as string;
                        object? val = p.GetType().InvokeMember("Value", BindingFlags.GetProperty, null, p, null);
                        if (!string.IsNullOrEmpty(name))
                        {
                            map[name] = val;
                        }
                    }
                }
                onRow(map);
            }
        }
        catch
        {
            // WMI namespaces or thermal probes may be unavailable or denied; return gracefully.
        }
    }

    private static SmbiosSnapshot? TryReadSmbios()
    {
        try
        {
            uint needed = GetSystemFirmwareTable(RsmbSignature, 0, IntPtr.Zero, 0);
            if (needed == 0 || needed > 1024 * 1024) return null;

            byte[] buf = new byte[needed];
            GCHandle handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try
            {
                uint read = GetSystemFirmwareTable(RsmbSignature, 0, handle.AddrOfPinnedObject(), needed);
                if (read == 0) return null;
                return ParseSmbios(buf);
            }
            finally
            {
                handle.Free();
            }
        }
        catch
        {
            return null;
        }
    }

    private static List<string> ReadSmbiosStrings(byte[] raw, int strStart, out int nextStructOffset)
    {
        var list = new List<string>();
        int p = strStart;
        if (p + 1 < raw.Length && raw[p] == 0 && raw[p + 1] == 0)
        {
            nextStructOffset = p + 2;
            return list;
        }

        while (p < raw.Length)
        {
            int end = p;
            while (end < raw.Length && raw[end] != 0) end++;
            if (end == p)
            {
                nextStructOffset = Math.Min(raw.Length, end + 1);
                return list;
            }
            list.Add(Encoding.ASCII.GetString(raw, p, end - p).Trim());
            p = end + 1;
            if (p < raw.Length && raw[p] == 0)
            {
                nextStructOffset = p + 1;
                return list;
            }
        }

        nextStructOffset = raw.Length;
        return list;
    }

    private static string? GetSmbiosString(byte[] raw, int structStart, byte structLen, int fieldOffset, List<string> strings)
    {
        if (fieldOffset >= structLen) return null;
        byte idx = raw[structStart + fieldOffset];
        if (idx == 0 || idx > strings.Count) return null;
        var val = strings[idx - 1];
        return string.IsNullOrWhiteSpace(val) || val.Equals("To Be Filled By O.E.M.", StringComparison.OrdinalIgnoreCase)
            ? null
            : val;
    }

    private static string DecodeMemoryType(byte code) => code switch
    {
        0x18 => "DDR3",
        0x1A => "DDR4",
        0x1B => "LPDDR",
        0x1C => "LPDDR2",
        0x1D => "LPDDR3",
        0x1E => "LPDDR4",
        0x22 => "DDR5",
        0x23 => "LPDDR5",
        _ => "RAM",
    };

    private static string? ReadRegString(RegistryKey hive, string subKey, string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey);
            return (key?.GetValue(valueName) as string)?.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static int? ReadRegInt(RegistryKey hive, string subKey, string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey);
            return key?.GetValue(valueName) is int i ? i : null;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(
        uint firmwareTableProviderSignature,
        uint firmwareTableID,
        IntPtr pFirmwareTableBuffer,
        uint bufferSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);
}
