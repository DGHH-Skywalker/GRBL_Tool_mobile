using LaserMobile.Domain;

namespace LaserMobile.Application;

/// <summary>Only an execution matching this exact draft may leave a result on the home screen.</summary>
public sealed record ExecutionBinding(Guid SessionId, Guid ExecutionId, Guid JobId, string Hash, long Revision)
{
    public bool Matches(SessionSnapshot? session, StoredJob? selected, long revision) =>
        session?.SessionId == SessionId && session.Execution?.ExecutionId == ExecutionId &&
        selected?.Id == JobId && selected.Hash == Hash && revision == Revision;
}

public enum HomeAction { Empty, Generate, Connect, Synchronize, Start, Pause, Resume, Wait }
public sealed record HomeUiState(HomeAction Action, bool Active, bool ShowResult, bool AwaitingMotion)
{
    public static HomeUiState Resolve(SessionSnapshot? snapshot, bool hasSource, bool current, bool matches)
    {
        var execution = snapshot?.Execution;
        var action = execution?.State switch
        {
            ExecutionState.Running or ExecutionState.Draining => HomeAction.Pause,
            ExecutionState.Paused => HomeAction.Resume,
            ExecutionState.Pausing or ExecutionState.Cancelling => HomeAction.Wait,
            _ when !hasSource => HomeAction.Empty,
            _ when !current => HomeAction.Generate,
            _ when snapshot?.Connection != "Connected" => HomeAction.Connect,
            _ when !snapshot.CanArm => HomeAction.Synchronize,
            _ => HomeAction.Start
        };
        var active = action is HomeAction.Pause or HomeAction.Resume or HomeAction.Wait;
        return new(action, active, !active && execution != null && current && hasSource && matches,
            active && execution is { TotalLines: > 0, State: ExecutionState.Running or ExecutionState.Draining }
                && execution.AcknowledgedLines >= execution.TotalLines);
    }
}
