using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace QuantumUpdater.Services;

/// <summary>Extended PC hardware details displayed on Settings &amp; About.</summary>
public sealed record ExtendedHardwareSummary(
    MachineSummary Base,
    string Architecture,
    string CpuThreads,
    string Gpu,
    string Power,
    string Uptime);

/// <summary>Headline PC facts. No passwords, recovery keys, or file contents.</summary>
public sealed record MachineSummary(string Name, string Windows, string Cpu, string Memory, string Disk)
{
    public static MachineSummary Read()
    {
        return new MachineSummary(
            Environment.MachineName,
            RuntimeInformation.OSDescription,
            ReadCpu(),
            ReadMemory(),
            ReadDisk());
    }

    public static ExtendedHardwareSummary ReadExtended()
    {
        var core = Read();
        return new ExtendedHardwareSummary(
            Base: core,
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            CpuThreads: $"{Environment.ProcessorCount} logical processors",
            Gpu: ReadGpus(),
            Power: ReadPowerStatus(),
            Uptime: ReadUptime());
    }

    /// <summary>Fields the account service is allowed to store.</summary>
    public object Telemetry() => new
    {
        windows = Windows,
        cpu = Cpu,
        memory = Memory,
        disk = Disk,
    };

    private static string ReadCpu()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = key?.GetValue("ProcessorNameString") as string;
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name.Trim();
            }
        }
        catch
        {
            // Registry can be unreadable. Fall through to a count.
        }

        return $"{Environment.ProcessorCount} processors";
    }

    private static string ReadMemory()
    {
        var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
        {
            return "Unavailable";
        }

        var totalGb = status.ullTotalPhys / 1024d / 1024d / 1024d;
        return $"{totalGb:0.#} GB";
    }

    private static string ReadDisk()
    {
        long total = 0;
        long free = 0;
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                {
                    continue;
                }

                total += drive.TotalSize;
                free += drive.AvailableFreeSpace;
            }
            catch
            {
                // One volume can fail. Keep the others.
            }
        }

        if (total == 0)
        {
            return "Unavailable";
        }

        return $"{free / 1024d / 1024d / 1024d:0.#} GB free of {total / 1024d / 1024d / 1024d:0.#} GB";
    }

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

    private static string ReadGpus()
    {
        try
        {
            using var displayClass = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (displayClass is null) return "Standard Display Adapter";

            var adapters = new List<string>();
            foreach (var subName in displayClass.GetSubKeyNames())
            {
                if (subName.Length != 4 || !char.IsDigit(subName[0])) continue;
                using var sub = displayClass.OpenSubKey(subName);
                var desc = sub?.GetValue("DriverDesc") as string;
                if (!string.IsNullOrWhiteSpace(desc) && !adapters.Contains(desc.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    adapters.Add(desc.Trim());
                }
            }

            if (adapters.Count > 1)
            {
                adapters.RemoveAll(a => a.Contains("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase));
            }

            return adapters.Count > 0 ? string.Join(" · ", adapters) : "Standard Display Adapter";
        }
        catch
        {
            return "Unavailable";
        }
    }

    private static string ReadPowerStatus()
    {
        try
        {
            if (!GetSystemPowerStatus(out var ps)) return "Unavailable";
            if ((ps.BatteryFlag & 128) != 0)
            {
                return "Desktop (AC power)";
            }

            string charge = ps.BatteryLifePercent <= 100 ? $"{ps.BatteryLifePercent}%" : "Unknown";
            string ac = ps.ACLineStatus == 1 ? "Plugged in" : "On battery";
            return $"{charge} ({ac})";
        }
        catch
        {
            return "Unavailable";
        }
    }

    private static string ReadUptime()
    {
        var span = TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h {span.Minutes}m";
        }
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}h {span.Minutes}m"
            : $"{span.Minutes}m";
    }
}
