using LaserMobile.Application;
using LaserMobile.Domain;
using Xunit;
namespace LaserMobile.Core.Tests;

public sealed class HomeUiTests
{
    private static SessionSnapshot Snapshot(ExecutionState state) =>
        new(Guid.NewGuid(), 0, "Connected", "1.1", "Idle", "", true, 1000,
            new(Guid.NewGuid(), state, 50, 50, 50, "Idle", null), null, 1) { CanArm = true };

    [Theory]
    [InlineData(ExecutionState.Draining, HomeAction.Pause, true)]
    [InlineData(ExecutionState.Running, HomeAction.Pause, true)]
    [InlineData(ExecutionState.Paused, HomeAction.Resume, false)]
    [InlineData(ExecutionState.Cancelling, HomeAction.Wait, false)]
    public void FullAckDoesNotCompleteTaskOrHideControls(ExecutionState state, HomeAction action, bool waiting)
    {
        var ui = HomeUiState.Resolve(Snapshot(state), false, false, false);
        Assert.Equal(action, ui.Action);
        Assert.True(ui.Active);
        Assert.False(ui.ShowResult);
        Assert.Equal(waiting, ui.AwaitingMotion);
    }

    [Fact]
    public void StaleTerminalResultsDisappear()
    {
        var session = Snapshot(ExecutionState.Completed);
        var job = new StoredJob(Guid.NewGuid(), "example", "abc", "", DateTimeOffset.UtcNow);
        var binding = new ExecutionBinding(session.SessionId, session.Execution!.ExecutionId, job.Id, job.Hash, 4);
        Assert.True(binding.Matches(session,job,4));
        Assert.False(binding.Matches(session,job,5));
        Assert.False(binding.Matches(session,job with { Hash = "new" },4));
        Assert.False(binding.Matches(session,job with { Id = Guid.NewGuid() },4));
        Assert.False(binding.Matches(session with { SessionId=Guid.NewGuid() },job,4));
        Assert.False(binding.Matches(session with { Execution=session.Execution with { ExecutionId=Guid.NewGuid() } },job,4));
        Assert.False(HomeUiState.Resolve(session,true,true,false).ShowResult);
        Assert.False(HomeUiState.Resolve(session,true,false,true).ShowResult);
        Assert.True(HomeUiState.Resolve(session,true,true,true).ShowResult);
        Assert.Equal(HomeAction.Empty, HomeUiState.Resolve(session,false,false,false).Action);
        Assert.Equal(HomeAction.Generate, HomeUiState.Resolve(session,true,false,false).Action);
        Assert.Equal(HomeAction.Connect, HomeUiState.Resolve(null,true,true,false).Action);
        Assert.Equal(HomeAction.Synchronize, HomeUiState.Resolve(session with { CanArm=false },true,true,false).Action);
    }
}
