using QuantumUpdater.Services;

namespace QuantumUpdater.Tray;

/// <summary>Matches Win32 TBPFLAG values for ITaskbarList3.SetProgressState.</summary>
public enum TaskbarProgressMode
{
    NoProgress = 0x0,
    Indeterminate = 0x1,
    Normal = 0x2,
    Error = 0x4,
    Paused = 0x8,
}

/// <summary>Pure taskbar progress snapshot computed from the active batch.</summary>
public readonly record struct TaskbarProgressState(
    TaskbarProgressMode Mode,
    ulong Completed,
    ulong Total);

/// <summary>Maps ActionQueue batch and hold state into a taskbar overlay state (Task 49.3).</summary>
public static class TaskbarProgressRules
{
    public static TaskbarProgressState Compute(IReadOnlyList<QueuedAction> batch, bool isHeld)
    {
        ArgumentNullException.ThrowIfNull(batch);

        var summary = ActivitySummary.From(batch);
        bool hasWorking = batch.Any(i => i.State == ActionState.Working);
        bool hasWaiting = batch.Any(i => i.State == ActionState.Waiting);
        bool hasFailed = batch.Any(i => i.State == ActionState.Failed);

        if (isHeld)
        {
            ulong heldPct = (ulong)Math.Clamp(summary.Percent ?? 100, 1, 100);
            return new TaskbarProgressState(TaskbarProgressMode.Paused, heldPct, 100);
        }

        if (hasWorking)
        {
            if (summary.Percent is int pct)
            {
                return new TaskbarProgressState(TaskbarProgressMode.Normal, (ulong)Math.Clamp(pct, 0, 100), 100);
            }

            return new TaskbarProgressState(TaskbarProgressMode.Indeterminate, 0, 100);
        }

        if (hasWaiting)
        {
            return new TaskbarProgressState(TaskbarProgressMode.Indeterminate, 0, 100);
        }

        if (hasFailed)
        {
            return new TaskbarProgressState(TaskbarProgressMode.Error, 100, 100);
        }

        return new TaskbarProgressState(TaskbarProgressMode.NoProgress, 0, 100);
    }
}
