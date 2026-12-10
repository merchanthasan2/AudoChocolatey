using System.Diagnostics;
using System.Runtime.InteropServices;
using QuantumUpdater.Services.Scan;
using QuantumUpdater.Services.Winget;
using Xunit;
using Xunit.Abstractions;

namespace QuantumUpdater.Tests;

/// <summary>Unit tests for security audit follow-ups W19, W25, W26, and W27.</summary>
public sealed class SecurityHardeningFollowupTests : IDisposable
{
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(10);

    private readonly ITestOutputHelper _output;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "qu-sec-followup-" + Guid.NewGuid().ToString("N"));

    public SecurityHardeningFollowupTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temp folder cleanup is best effort.
        }
    }

    // ---- W19: CrashLog hard-link refusal and final-path verification ----

    [Fact]
    public void W19_crashlog_refuses_to_overwrite_or_append_hardlinked_log_file()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = Path.Combine(_root, "hl-write");
        Directory.CreateDirectory(folder);
        string outside = Path.Combine(_root, "outside-target.txt");
        File.WriteAllText(outside, "do-not-touch");

        string logPath = Path.Combine(folder, "winui-crash.log");
        if (!TryCreateHardLink(logPath, outside))
        {
            _output.WriteLine("Skipped: could not create a hard link in the temp folder.");
            return;
        }

        CrashLog.Write(folder, "W19-HardLink", new InvalidOperationException("secret-data"));

        Assert.Equal("do-not-touch", File.ReadAllText(outside));
        Assert.Equal("do-not-touch", File.ReadAllText(logPath));
    }

    [Fact]
    public void W19_crashlog_refuses_to_rotate_hardlinked_log_file()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = Path.Combine(_root, "hl-rotate-log");
        Directory.CreateDirectory(folder);
        string outside = Path.Combine(_root, "outside-big.txt");
        long bigSize = 1024L * 1024 + 128;
        using (var stream = new FileStream(outside, FileMode.Create))
        {
            stream.SetLength(bigSize);
        }

        string logPath = Path.Combine(folder, "winui-crash.log");
        if (!TryCreateHardLink(logPath, outside))
        {
            _output.WriteLine("Skipped: could not create a hard link in the temp folder.");
            return;
        }

        CrashLog.Write(folder, "W19-RotateLog", new InvalidOperationException("x"));

        Assert.False(File.Exists(Path.Combine(folder, "winui-crash.old.log")));
        Assert.Equal(bigSize, new FileInfo(outside).Length);
        Assert.Equal(bigSize, new FileInfo(logPath).Length);
    }

    [Fact]
    public void W19_crashlog_refuses_to_rotate_when_old_log_is_hardlinked()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = Path.Combine(_root, "hl-rotate-old");
        Directory.CreateDirectory(folder);
        string logPath = Path.Combine(folder, "winui-crash.log");
        long bigSize = 1024L * 1024 + 64;
        using (var stream = new FileStream(logPath, FileMode.Create))
        {
            stream.SetLength(bigSize);
        }

        string outsideOld = Path.Combine(_root, "outside-old.txt");
        File.WriteAllText(outsideOld, "keep-old");
        string oldLogPath = Path.Combine(folder, "winui-crash.old.log");
        if (!TryCreateHardLink(oldLogPath, outsideOld))
        {
            _output.WriteLine("Skipped: could not create a hard link in the temp folder.");
            return;
        }

        CrashLog.Write(folder, "W19-RotateOld", new InvalidOperationException("x"));

        Assert.Equal("keep-old", File.ReadAllText(outsideOld));
        Assert.Equal("keep-old", File.ReadAllText(oldLogPath));
        Assert.Equal(bigSize, new FileInfo(logPath).Length);
    }

    [Fact]
    public void W19_crashlog_refuses_nested_folder_under_a_junction()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string target = Path.Combine(_root, "junction-target");
        Directory.CreateDirectory(target);
        string junction = Path.Combine(_root, "junction-link");
        if (!TryCreateJunction(junction, target))
        {
            _output.WriteLine("Skipped: could not create a junction in the temp folder.");
            return;
        }

        try
        {
            string nestedUnderJunction = Path.Combine(junction, "nested");
            CrashLog.Write(nestedUnderJunction, "W19-JunctionNested", new InvalidOperationException("x"));

            Assert.False(Directory.Exists(Path.Combine(target, "nested")));
            Assert.Empty(Directory.GetFiles(target));
        }
        finally
        {
            Directory.Delete(junction);
        }
    }

    [Fact]
    public void W19_crashlog_refuses_file_symlink_at_log_path()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = Path.Combine(_root, "sym-log");
        Directory.CreateDirectory(folder);
        string outside = Path.Combine(_root, "outside-sym.txt");
        File.WriteAllText(outside, "keep-sym");
        string logPath = Path.Combine(folder, "winui-crash.log");

        try
        {
            File.CreateSymbolicLink(logPath, outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _output.WriteLine("Skipped: symbolic links need Developer Mode or admin here.");
            return;
        }

        CrashLog.Write(folder, "W19-Symlink", new InvalidOperationException("x"));

        Assert.Equal("keep-sym", File.ReadAllText(outside));
    }

    // ---- W25 & W26: ScanOrchestrator timeout disposal, fault observation, retry guard ----

    private sealed class FakeJob : IScanJob
    {
        private readonly Func<IProgress<ScanProgress>, CancellationToken, Task<ScanResult>> _body;

        public FakeJob(string id, Func<IProgress<ScanProgress>, CancellationToken, Task<ScanResult>> body)
        {
            Id = id;
            Title = id;
            _body = body;
        }

        public string Id { get; }

        public string Title { get; }

        public IReadOnlyList<string> DependsOn => Array.Empty<string>();

        public Task<ScanResult> RunAsync(IProgress<ScanProgress> progress, CancellationToken token)
            => _body(progress, token);
    }

    [Fact]
    public async Task W25_early_completion_does_not_wait_for_job_timeout()
    {
        var jobs = new[]
        {
            new FakeJob("fast", async (_, t) =>
            {
                await Task.Delay(20, t);
                return ScanResult.Done("ok");
            }),
        };
        var orchestrator = new ScanOrchestrator(jobs, a => a(), TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TestLimit);

        var clock = Stopwatch.StartNew();
        await orchestrator.RunAsync(cts.Token).WaitAsync(TestLimit);
        clock.Stop();

        Assert.True(clock.ElapsedMilliseconds < 2000, $"Early finish took {clock.ElapsedMilliseconds} ms.");
        Assert.Equal(ScanJobState.Done, Assert.Single(orchestrator.Jobs).State);
    }

    [Fact]
    public async Task W26_abandoned_job_fault_is_observed_without_unobserved_task_exception()
    {
        var abandonedGate = new TaskCompletionSource<ScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs = new[]
        {
            new FakeJob("hangs", (_, _) => abandonedGate.Task),
        };
        var orchestrator = new ScanOrchestrator(jobs, a => a(), TimeSpan.FromMilliseconds(100));
        using var cts = new CancellationTokenSource(TestLimit);

        var unobserved = new List<Exception>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            lock (unobserved)
            {
                unobserved.Add(e.Exception);
            }
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            await orchestrator.RunAsync(cts.Token).WaitAsync(TestLimit);
            var status = Assert.Single(orchestrator.Jobs);
            Assert.Equal(ScanJobState.Failed, status.State);
            Assert.Equal("Took too long", status.Reason);

            // Fault the abandoned task after the orchestrator timed out and moved on.
            abandonedGate.SetException(new InvalidOperationException("sensitive-user-path C:\\Users\\Alice\\secret.txt"));
            await Task.Delay(100);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            lock (unobserved)
            {
                Assert.Empty(unobserved);
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [Fact]
    public async Task W26_retry_is_blocked_while_abandoned_or_active_run_is_executing()
    {
        int calls = 0;
        TaskCompletionSource<ScanResult>? firstGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ScanResult>? retryGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var retryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var jobs = new[]
        {
            new FakeJob("slow", (_, _) =>
            {
                int n = Interlocked.Increment(ref calls);
                if (n == 1)
                {
                    return firstGate.Task;
                }

                retryStarted.TrySetResult();
                return retryGate.Task;
            }),
        };

        var orchestrator = new ScanOrchestrator(jobs, a => a(), TimeSpan.FromMilliseconds(120));
        using var cts = new CancellationTokenSource(TestLimit);

        await orchestrator.RunAsync(cts.Token).WaitAsync(TestLimit);
        Assert.Equal("Took too long", Assert.Single(orchestrator.Jobs).Reason);
        Assert.Equal(1, calls);

        // Retry while first run is still executing must be refused.
        await orchestrator.RetryAsync("slow", cts.Token).WaitAsync(TestLimit);
        Assert.Equal(1, calls);
        Assert.Equal("Still stopping. Try again in a moment.", Assert.Single(orchestrator.Jobs).Reason);

        // Let the abandoned first run finish, then retry.
        firstGate.SetResult(ScanResult.Done("late"));
        await Task.Delay(50);

        Task activeRetry = orchestrator.RetryAsync("slow", cts.Token);
        await retryStarted.Task.WaitAsync(TestLimit);

        // A second concurrent Retry while the first retry is still Working must also not start another copy.
        await orchestrator.RetryAsync("slow", cts.Token).WaitAsync(TestLimit);
        Assert.Equal(2, calls);

        retryGate.SetResult(ScanResult.Done("recovered"));
        await activeRetry.WaitAsync(TestLimit);

        var finalStatus = Assert.Single(orchestrator.Jobs);
        Assert.Equal(ScanJobState.Done, finalStatus.State);
        Assert.Equal("recovered", finalStatus.Summary);
        Assert.Equal(2, calls);
    }

    // ---- W27: Shared search query validation in PackageId ----

    [Theory]
    [InlineData("a")]
    [InlineData("7zip")]
    [InlineData("Mozilla.Firefox")]
    [InlineData("Visual Studio Code")]
    [InlineData("Notepad++")]
    [InlineData("7-Zip")]
    [InlineData("foo_bar+1.2-rc")]
    public void W27_IsValidSearchQuery_accepts_valid_queries(string query)
    {
        Assert.True(PackageId.IsValidSearchQuery(query));
    }

    [Fact]
    public void W27_IsValidSearchQuery_accepts_exactly_80_chars_and_rejects_81()
    {
        Assert.True(PackageId.IsValidSearchQuery(new string('a', 80)));
        Assert.False(PackageId.IsValidSearchQuery(new string('a', 81)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-e")]
    [InlineData("--all")]
    [InlineData("--exact")]
    [InlineData(".dot")]
    [InlineData("_under")]
    [InlineData("+plus")]
    [InlineData(" leading")]
    [InlineData("foo;calc")]
    [InlineData("foo|bar")]
    [InlineData("foo&bar")]
    [InlineData("foo\"bar")]
    [InlineData("foo'bar")]
    [InlineData("foo/bar")]
    [InlineData("foo\\bar")]
    [InlineData("foo\n")]
    [InlineData("foo\r")]
    [InlineData("café")]
    public void W27_IsValidSearchQuery_rejects_flag_prefixed_oversized_and_bad_char_queries(string? query)
    {
        Assert.False(PackageId.IsValidSearchQuery(query));
    }

    // ---- Helpers ----

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateHardLinkW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

    private static bool TryCreateHardLink(string linkPath, string existingFilePath)
    {
        try
        {
            return CreateHardLink(linkPath, existingFilePath, IntPtr.Zero) && File.Exists(linkPath);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryCreateJunction(string link, string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe")
            {
                Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null)
            {
                return false;
            }

            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit(10_000);
            return process.HasExited && process.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
