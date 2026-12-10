using System.IO;
using QuantumUpdater.Services;
using Xunit;

namespace QuantumUpdater.Tests;

public class AgreementStartupAndSelfUpdateTests : IDisposable
{
    private readonly string _tempDir;

    public AgreementStartupAndSelfUpdateTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "dv-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort test cleanup.
        }
    }

    // ---- UserAgreementStore tests ----

    [Fact]
    public void UserAgreementStore_FreshFolder_IsNotAccepted()
    {
        var store = new UserAgreementStore(Path.Combine(_tempDir, "fresh-ua"));
        Assert.False(store.IsAccepted());
        Assert.False(store.Load().Accepted);
    }

    [Fact]
    public void UserAgreementStore_Accept_PersistsVersionAcrossInstances()
    {
        var folder = Path.Combine(_tempDir, "persisted-ua");
        var first = new UserAgreementStore(folder);
        var accepted = first.Accept();

        Assert.True(accepted.Accepted);
        Assert.Equal(UserAgreementStore.CurrentVersion, accepted.Version);
        Assert.NotNull(accepted.AcceptedAtUtc);

        var reloaded = new UserAgreementStore(folder);
        Assert.True(reloaded.IsAccepted());
        Assert.Equal(UserAgreementStore.CurrentVersion, reloaded.Load().Version);
    }

    [Fact]
    public void UserAgreementStore_OldSchemaVersion_RequiresReacceptance()
    {
        var folder = Path.Combine(_tempDir, "stale-ua");
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, UserAgreementStore.FileName),
            """{"accepted":true,"version":"0.9"}""");

        var store = new UserAgreementStore(folder);
        Assert.False(store.IsAccepted());
    }

    // ---- StartupDefaults tests ----

    private sealed class StubTaskScheduler : ITaskSchedulerClient
    {
        public bool Enabled { get; set; }
        public int RegisterCount { get; private set; }
        public bool IsTaskEnabled(string taskName) => Enabled;
        public void RegisterTask(string taskName, string xmlDefinition)
        {
            RegisterCount++;
            Enabled = true;
        }
        public void DeleteTask(string taskName) => Enabled = false;
    }

    private sealed class StubPathChecker : IPathSecurityChecker
    {
        public bool UnderProgramFiles { get; set; } = true;
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool FileExists(string path) => Files.Contains(path);
        public bool HasReparsePoint(string path) => false;
        public string GetFinalPath(string path) => Path.GetFullPath(path);
        public bool IsUnderProgramFiles(string path) => UnderProgramFiles;
    }

    [Fact]
    public void StartupDefaults_FirstRunUnderProgramFiles_EnablesOnceByDefault()
    {
        var scheduler = new StubTaskScheduler { Enabled = false };
        var paths = new StubPathChecker { UnderProgramFiles = true };
        var exe = @"C:\Program Files\Quantum Step\PatchMate\PatchMate.exe";
        paths.Files.Add(exe);

        var service = new StartWithWindowsService(scheduler, paths);
        var store = new BackgroundMonitorSettingsStore(Path.Combine(_tempDir, "bg-first"));

        var res = StartupDefaults.EnsureDefaultStartWithWindows(service, store, exe);

        Assert.True(res.IsEnabled);
        Assert.True(res.AppliedNow);
        Assert.False(res.RequiresProgramFilesInstall);
        Assert.Equal(1, scheduler.RegisterCount);
        Assert.True(store.Load().StartWithWindowsDefaultApplied);
        Assert.True(store.Load().StartWithWindowsEnabled);
    }

    [Fact]
    public void StartupDefaults_UserDisabledLater_NeverReEnables()
    {
        var scheduler = new StubTaskScheduler { Enabled = false };
        var paths = new StubPathChecker { UnderProgramFiles = true };
        var exe = @"C:\Program Files\Quantum Step\PatchMate\PatchMate.exe";
        paths.Files.Add(exe);

        var service = new StartWithWindowsService(scheduler, paths);
        var store = new BackgroundMonitorSettingsStore(Path.Combine(_tempDir, "bg-optout"));

        store.Update(s => s with
        {
            StartWithWindowsEnabled = false,
            StartWithWindowsDefaultApplied = true,
        });

        var res = StartupDefaults.EnsureDefaultStartWithWindows(service, store, exe);

        Assert.False(res.IsEnabled);
        Assert.False(res.AppliedNow);
        Assert.Equal(0, scheduler.RegisterCount);
    }

    [Fact]
    public void StartupDefaults_OutsideProgramFiles_DoesNotLockDefaultFlag()
    {
        var scheduler = new StubTaskScheduler { Enabled = false };
        var paths = new StubPathChecker { UnderProgramFiles = false };
        var exe = @"D:\Portable\PatchMate.exe";
        paths.Files.Add(exe);

        var service = new StartWithWindowsService(scheduler, paths);
        var store = new BackgroundMonitorSettingsStore(Path.Combine(_tempDir, "bg-portable"));

        var res = StartupDefaults.EnsureDefaultStartWithWindows(service, store, exe);

        Assert.False(res.IsEnabled);
        Assert.True(res.RequiresProgramFilesInstall);
        Assert.False(store.Load().StartWithWindowsDefaultApplied);
    }

    // ---- UpdateService security & payload validation tests ----

    [Theory]
    [InlineData("https://github.com/merchanthasan2/AudoChocolatey/releases/download/v3.2.0/PatchMate-Windows.zip", true)]
    [InlineData("https://github.com/merchanthasan2/PatchMate/releases/download/v3.2.0/PatchMate-Windows.zip", true)]
    [InlineData("https://github.com/merchanthasan2/DeskVerve/releases/download/v3.1.0/DeskVerve-Windows.zip", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-2e65be/123/PatchMate-Windows.zip", true)]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/456/PatchMate-Windows.zip", true)]
    [InlineData("http://github.com/merchanthasan2/AudoChocolatey/releases/download/v3.2.0/PatchMate-Windows.zip", false)]
    [InlineData("https://evil.example.com/PatchMate-Windows.zip", false)]
    [InlineData("https://github.com/otheruser/otherrepo/releases/download/v1.0/PatchMate-Windows.zip", false)]
    [InlineData("https://user@github.com/merchanthasan2/AudoChocolatey/releases/download/v3.2/x.zip", false)]
    [InlineData("https://127.0.0.1/PatchMate-Windows.zip", false)]
    [InlineData("https://github.com/merchanthasan2/AudoChocolatey/releases/download/../../evil.zip", false)]
    public void UpdateService_IsOfficialReleaseAssetUrl_EnforcesAllowlist(string url, bool expected)
    {
        Assert.Equal(expected, UpdateService.IsOfficialReleaseAssetUrl(url));
    }

    [Fact]
    public void UpdateService_TryResolveSafeExtractPath_BlocksZipSlipTraversal()
    {
        var dest = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(dest);

        Assert.True(UpdateService.TryResolveSafeExtractPath(dest, "PatchMate/PatchMate.exe", out var safe));
        Assert.StartsWith(Path.GetFullPath(dest), safe, StringComparison.OrdinalIgnoreCase);

        Assert.False(UpdateService.TryResolveSafeExtractPath(dest, "../outside.dll", out _));
        Assert.False(UpdateService.TryResolveSafeExtractPath(dest, "sub/../../outside.dll", out _));
        Assert.False(UpdateService.TryResolveSafeExtractPath(dest, @"C:\Windows\evil.exe", out _));
    }

    [Fact]
    public void UpdateService_FindUpdatePayloadDirectory_FindsRootOrSingleNestedFolderWithValidPeHeader()
    {
        var root = Path.Combine(_tempDir, "payload-nested");
        var nested = Path.Combine(root, "PatchMate-Windows");
        Directory.CreateDirectory(nested);
        var exePath = Path.Combine(nested, "PatchMate.exe");

        var peBytes = new byte[2048];
        peBytes[0] = 0x4D;
        peBytes[1] = 0x5A;
        File.WriteAllBytes(exePath, peBytes);

        var found = UpdateService.FindUpdatePayloadDirectory(root);
        Assert.Equal(nested, found);
    }

    [Fact]
    public void UpdateService_FindUpdatePayloadDirectory_RejectsInvalidPeFile()
    {
        var root = Path.Combine(_tempDir, "payload-bad");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "PatchMate.exe"), new byte[100]);

        Assert.Null(UpdateService.FindUpdatePayloadDirectory(root));
    }

    [Fact]
    public void UpdateService_ContainsShellMetacharacters_RejectsUnsafeStrings()
    {
        Assert.False(UpdateService.ContainsShellMetacharacters(@"C:\Program Files\Quantum Step\PatchMate"));
        Assert.True(UpdateService.ContainsShellMetacharacters(@"C:\Temp\bad&calc"));
        Assert.True(UpdateService.ContainsShellMetacharacters(@"C:\Temp\bad""quote"));
        Assert.True(UpdateService.ContainsShellMetacharacters(@"C:\Temp\bad%VAR%"));
    }

    [Fact]
    public void UpdateService_BuildSwapBatchScript_ContainsRobocopyAndRelaunch()
    {
        var cmd = UpdateService.BuildSwapBatchScript(
            4242,
            @"C:\Staging\payload",
            @"C:\Program Files\PatchMate",
            "PatchMate.exe",
            @"C:\Staging");

        Assert.Contains("PID eq 4242", cmd);
        Assert.Contains("robocopy \"C:\\Staging\\payload\" \"C:\\Program Files\\PatchMate\"", cmd);
        Assert.Contains("start \"\" \"C:\\Program Files\\PatchMate\\PatchMate.exe\"", cmd);
    }
}
