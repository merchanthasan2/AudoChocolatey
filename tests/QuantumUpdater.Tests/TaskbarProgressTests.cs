using QuantumUpdater.Services;
using QuantumUpdater.Tray;
using Xunit;

namespace QuantumUpdater.Tests;

public sealed class TaskbarProgressTests
{
    [Fact]
    public async Task TaskbarProgressRules_ReturnsNoProgressWhenBatchIdle()
    {
        var queue = new ActionQueue(a => a());
        Assert.Equal(
            new TaskbarProgressState(TaskbarProgressMode.NoProgress, 0, 100),
            TaskbarProgressRules.Compute(queue.CurrentBatch, queue.IsHeld));

        await Task.CompletedTask;
    }

    [Fact]
    public void TaskbarProgressRules_TracksWorkingPercentageAndHoldState()
    {
        var action = new QueuedAction("Git.Git", ActionKind.Update, "Git");
        action.State = ActionState.Working;
        action.Percent = 42;

        var working = TaskbarProgressRules.Compute(new[] { action }, isHeld: false);
        Assert.Equal(TaskbarProgressMode.Normal, working.Mode);
        Assert.Equal(42UL, working.Completed);
        Assert.Equal(100UL, working.Total);

        var held = TaskbarProgressRules.Compute(new[] { action }, isHeld: true);
        Assert.Equal(TaskbarProgressMode.Paused, held.Mode);
        Assert.Equal(42UL, held.Completed);
    }

    [Fact]
    public void TaskbarProgressRules_UsesIndeterminateWithoutPercent_AndErrorOnFailure()
    {
        var noPct = new QueuedAction("Mozilla.Firefox", ActionKind.Update, "Firefox");
        noPct.State = ActionState.Working;
        noPct.Percent = null;

        var indet = TaskbarProgressRules.Compute(new[] { noPct }, isHeld: false);
        Assert.Equal(TaskbarProgressMode.Indeterminate, indet.Mode);

        var failed = new QueuedAction("Mozilla.Firefox", ActionKind.Update, "Firefox");
        failed.State = ActionState.Failed;
        var err = TaskbarProgressRules.Compute(new[] { failed }, isHeld: false);
        Assert.Equal(TaskbarProgressMode.Error, err.Mode);
    }
}
