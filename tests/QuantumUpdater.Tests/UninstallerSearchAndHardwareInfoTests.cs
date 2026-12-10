using System.Text;
using Microsoft.Win32;
using QuantumUpdater.Models;
using QuantumUpdater.Services;
using QuantumUpdater.Services.Inventory;
using QuantumUpdater.Services.Updates;
using Xunit;

namespace QuantumUpdater.Tests;

public class UninstallerSearchAndHardwareInfoTests
{
    private static UninstallEnvironment TestEnv => new(
        @"C:\Program Files",
        @"C:\Program Files (x86)",
        @"C:\Windows",
        @"C:\ProgramData",
        @"C:\Users\demo\AppData\Local",
        @"C:\Users\demo\AppData\Roaming",
        _ => true)
    {
        UserProfile = @"C:\Users\demo",
        Temp = @"C:\Users\demo\AppData\Local\Temp",
    };

    private static AppEntry BaseApp(
        string name = "Example App",
        string? uninstallString = null,
        string? quietUninstallString = null,
        string? installLocation = null,
        string? catalogId = null,
        MatchKind match = MatchKind.None,
        AppSource source = AppSource.InstalledDirectly,
        string? storeFullName = null,
        string? productCode = null)
    {
        return new AppEntry(
            Key: "reg:" + name,
            Name: name,
            Publisher: "Contoso",
            Version: "1.0.0",
            Source: source,
            CatalogId: catalogId,
            RegistryRef: new RegistryRef(RegistryHive.LocalMachine, RegistryView.Registry64, name),
            StoreFullName: storeFullName,
            Match: match,
            Route: UninstallRoute.OwnUninstaller,
            IsProtected: false,
            SizeBytes: 50_000_000,
            InstallDate: null,
            UpdateVersion: null,
            DisplayIcon: null,
            InstallLocation: installLocation,
            ProductCode: productCode,
            UninstallString: uninstallString,
            QuietUninstallString: quietUninstallString);
    }

    // ---- UninstallPlanner fixes ----

    [Fact]
    public void UninstallPlanner_ExpandsSafeEnvVarsInArguments()
    {
        var app = BaseApp(
            quietUninstallString: "\"C:\\Program Files\\Vendor\\unins000.exe\" /VERYSILENT /LOG=\"%TEMP%\\uninst.log\"");

        var plan = UninstallPlanner.Plan(app, TestEnv);

        Assert.True(plan.CanRun);
        Assert.Equal(UninstallRoute.OwnUninstaller, plan.Route);
        Assert.Equal(@"C:\Program Files\Vendor\unins000.exe", plan.Program);
        Assert.Contains(@"/LOG=""C:\Users\demo\AppData\Local\Temp\uninst.log""", plan.Arguments);
    }

    [Fact]
    public void UninstallPlanner_AllowsCustomDriveInstallLocation_AndRejectsDownloadsOrUnc()
    {
        var customDrive = BaseApp(
            installLocation: @"D:\Games\CoolGame",
            uninstallString: "\"D:\\Games\\CoolGame\\uninst.exe\" /S");
        Assert.True(UninstallPlanner.Plan(customDrive, TestEnv).CanRun);

        var downloadsApp = BaseApp(
            installLocation: @"C:\Users\demo\Downloads\Setup",
            uninstallString: "\"C:\\Users\\demo\\Downloads\\Setup\\uninst.exe\"");
        Assert.False(UninstallPlanner.Plan(downloadsApp, TestEnv).CanRun);

        var uncApp = BaseApp(
            installLocation: @"\\fileserver\share\App",
            uninstallString: "\"\\\\fileserver\\share\\App\\uninst.exe\"");
        Assert.False(UninstallPlanner.Plan(uncApp, TestEnv).CanRun);
    }

    [Fact]
    public void UninstallPlanner_PlanNativeFallback_BypassesWingetAndUsesNativeOrMsiOrStore()
    {
        var wingetWithMsi = BaseApp(
            catalogId: "Vendor.App",
            match: MatchKind.Exact,
            source: AppSource.MicrosoftCatalog,
            productCode: "{11111111-2222-3333-4444-555555555555}");

        var primary = UninstallPlanner.Plan(wingetWithMsi, TestEnv);
        Assert.Equal(UninstallRoute.Winget, primary.Route);

        var fallback = UninstallPlanner.PlanNativeFallback(wingetWithMsi, TestEnv);
        Assert.True(fallback.CanRun);
        Assert.Equal(UninstallRoute.Msi, fallback.Route);
        Assert.Contains("/x{11111111-2222-3333-4444-555555555555}", fallback.Arguments);
    }

    [Fact]
    public void UninstallPlanner_PlanAlternativeCommand_ReturnsInteractiveWhenQuietDiffers()
    {
        var app = BaseApp(
            quietUninstallString: "\"C:\\Program Files\\Vendor\\unins000.exe\" /VERYSILENT",
            uninstallString: "\"C:\\Program Files\\Vendor\\unins000.exe\"");

        var primary = UninstallPlanner.Plan(app, TestEnv);
        Assert.Contains("/VERYSILENT", primary.Arguments);

        var alt = UninstallPlanner.PlanAlternativeCommand(app, TestEnv);
        Assert.NotNull(alt);
        Assert.Empty(alt!.Arguments);
    }

    // ---- InstalledSearch multi-token & compact matching ----

    [Fact]
    public void InstalledSearch_MatchesMultiWordReversedAndCompactQueries()
    {
        var chrome = BaseApp(name: "Google Chrome", catalogId: "Google.Chrome", installLocation: @"C:\Program Files\Google\Chrome");
        var nsb = BaseApp(name: "NetSpeed Boss", catalogId: "Net.NetSpeedBoss");

        Assert.True(InstalledSearch.Matches(chrome, "chrome google"));
        Assert.True(InstalledSearch.Matches(nsb, "netspeedboss"));
        Assert.True(InstalledSearch.Matches(nsb, "net speed"));
        Assert.True(InstalledSearch.Matches(chrome, "Google.Chrome"));
        Assert.False(InstalledSearch.Matches(chrome, "google edge"));
    }

    // ---- HardwareInfoService SMBIOS & report formatting ----

    [Fact]
    public void HardwareInfoService_ParseSmbios_DecodesBiosBoardCpuAndDimmSlots()
    {
        byte[] raw = BuildSyntheticSmbiosBuffer();
        var parsed = HardwareInfoService.ParseSmbios(raw);

        Assert.Equal("American Megatrends", parsed.BiosVendor);
        Assert.Equal("F22", parsed.BiosVersion);
        Assert.Equal("ASUSTeK", parsed.BoardManufacturer);
        Assert.Equal("ROG STRIX B650", parsed.BoardProduct);
        Assert.Equal("AM5", parsed.CpuSocket);
        Assert.Equal(5200, parsed.CpuMaxClockMhz);
        Assert.Equal(4700, parsed.CpuCurrentClockMhz);
        Assert.Equal(8, parsed.CpuPhysicalCores);
        Assert.Equal(16, parsed.CpuLogicalThreads);
        Assert.Equal(2, parsed.TotalMemorySlots);
        Assert.Equal(1, parsed.PopulatedMemorySlots);
        Assert.Single(parsed.MemoryModules);

        var dimm = parsed.MemoryModules[0];
        Assert.Contains("DIMM_A1", dimm.Locator);
        Assert.Equal(16L * 1024 * 1024 * 1024, dimm.CapacityBytes);
        Assert.Equal("DDR5", dimm.MemoryType);
        Assert.Equal(6000, dimm.SpeedMtPerSec);
        Assert.Equal("Corsair", dimm.Manufacturer);
        Assert.Contains("L3", string.Join(" ", parsed.CacheDescriptions));
    }

    [Fact]
    public void HardwareInfoService_FormatReports_ProduceNonEmptyCopyableTextAndJson()
    {
        var report = HardwareInfoService.Collect();
        var text = HardwareInfoService.FormatFullTextReport(report);
        var json = HardwareInfoService.FormatJsonReport(report);

        Assert.Contains("PatchMate System Information Report", text);
        Assert.Contains("Processor (CPU)", text);
        Assert.Contains("Memory (RAM)", text);
        Assert.Contains("Graphics (GPU)", text);
        Assert.Contains("Cooling, Fans & Thermals", text);
        Assert.Contains("\"processor\"", json);
    }

    private sealed class StubUpdatesSource(params UpdateCandidate[] items) : IUpdatesSource
    {
        public Task<IReadOnlyList<UpdateCandidate>> ReadAsync(IProgress<int> step, CancellationToken token)
            => Task.FromResult<IReadOnlyList<UpdateCandidate>>(items);
    }

    [Fact]
    public async Task UpdatesCatalog_RemoveCandidate_RemovesUninstalledAppImmediately()
    {
        var tempCache = Path.Combine(Path.GetTempPath(), "dv-uc-" + Guid.NewGuid().ToString("N"));
        try
        {
            var primary = new StubUpdatesSource(
                new UpdateCandidate("Contoso.App", "Contoso App", "Contoso", "1.0", "2.0", "Microsoft catalog"),
                new UpdateCandidate("Mozilla.Firefox", "Mozilla Firefox", "Mozilla", "128.0", "130.0", "Microsoft catalog"));
            var catalog = new UpdatesCatalog(primary, primary, new SnapshotCache(tempCache), a => a());

            await catalog.RefreshAsync();
            Assert.Equal(2, catalog.PendingCount);

            catalog.RemoveCandidate("Contoso.App", "Contoso App");
            Assert.Equal(1, catalog.PendingCount);
            Assert.DoesNotContain(catalog.Entries, e => e.CatalogId == "Contoso.App");
        }
        finally
        {
            try { if (Directory.Exists(tempCache)) Directory.Delete(tempCache, recursive: true); } catch { }
        }
    }

    private static byte[] BuildSyntheticSmbiosBuffer()
    {
        using var ms = new MemoryStream();
        // 8-byte RawSMBIOSData header
        ms.Write(new byte[] { 0, 3, 5, 0, 0, 0, 0, 0 });

        void WriteStruct(byte type, byte[] body, params string[] strings)
        {
            ms.WriteByte(type);
            ms.WriteByte((byte)(body.Length + 2));
            ms.Write(body, 0, body.Length);
            if (strings.Length == 0)
            {
                ms.WriteByte(0);
                ms.WriteByte(0);
            }
            else
            {
                foreach (var s in strings)
                {
                    var bytes = Encoding.ASCII.GetBytes(s);
                    ms.Write(bytes, 0, bytes.Length);
                    ms.WriteByte(0);
                }
                ms.WriteByte(0);
            }
        }

        // Type 0: BIOS (len 0x14 => body 18 bytes)
        var t0 = new byte[18];
        t0[0] = 0; t0[1] = 0; // Handle
        t0[2] = 1; // Vendor str 1
        t0[3] = 2; // Version str 2
        t0[6] = 3; // Date str 3
        WriteStruct(0, t0, "American Megatrends", "F22", "05/01/2026");

        // Type 2: Baseboard
        var t2 = new byte[14];
        t2[2] = 1; // Mfg
        t2[3] = 2; // Product
        WriteStruct(2, t2, "ASUSTeK", "ROG STRIX B650");

        // Type 4: CPU (len 0x2A => body 40 bytes)
        var t4 = new byte[40];
        t4[2] = 1; // Socket str 1
        BitConverter.GetBytes((ushort)5200).CopyTo(t4, 0x14 - 2);
        BitConverter.GetBytes((ushort)4700).CopyTo(t4, 0x16 - 2);
        t4[0x23 - 2] = 8;  // Cores
        t4[0x25 - 2] = 16; // Threads
        WriteStruct(4, t4, "AM5");

        // Type 7: L3 Cache (len 0x13 => body 17 bytes)
        var t7 = new byte[17];
        t7[2] = 1; // Socket Designation
        BitConverter.GetBytes((ushort)0x02).CopyTo(t7, 0x05 - 2); // Level 3 (bits 0..2 = 2 => L3)
        BitConverter.GetBytes((ushort)(0x8000 | 512)).CopyTo(t7, 0x09 - 2); // 512 * 64 KB = 32 MB
        WriteStruct(7, t7, "L3 Cache");

        // Type 17: Populated 16GB DDR5 @ 6000 MT/s (len 0x28 => body 38 bytes)
        var t17A = new byte[38];
        BitConverter.GetBytes((ushort)16384).CopyTo(t17A, 0x0C - 2);
        t17A[0x10 - 2] = 1; // Locator
        t17A[0x11 - 2] = 2; // Bank
        t17A[0x12 - 2] = 0x22; // DDR5
        BitConverter.GetBytes((ushort)4800).CopyTo(t17A, 0x15 - 2);
        t17A[0x17 - 2] = 3; // Manufacturer
        BitConverter.GetBytes((ushort)6000).CopyTo(t17A, 0x20 - 2); // Configured speed
        WriteStruct(17, t17A, "DIMM_A1", "BANK 0", "Corsair");

        // Type 17: Empty second slot
        var t17B = new byte[38];
        WriteStruct(17, t17B);

        // Type 127: End of table
        WriteStruct(127, new byte[2]);

        return ms.ToArray();
    }
}
