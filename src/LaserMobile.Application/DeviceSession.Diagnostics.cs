using System.Globalization;
using LaserMobile.Domain;

namespace LaserMobile.Application;

public sealed partial class DeviceSession
{
    private enum Category { Session, Actions, Protocol, Execution, Errors }
    private sealed class Journal(int capacity)
    {
        private readonly Queue<string> entries = new();
        public void Append(string value)
        {
            if (entries.Count == capacity) entries.Dequeue();
            entries.Enqueue(value);
        }
        public override string ToString() => string.Join('\n', entries);
    }
    private readonly Dictionary<Category, Journal> journals = new()
    {
        [Category.Session] = new(200), [Category.Actions] = new(500),
        [Category.Protocol] = new(2000), [Category.Execution] = new(500), [Category.Errors] = new(200)
    };
    private string? initialSync, initialConnection;
    private string transportSummary = "";
    private ExecutionState? summarizedState;
    private DateTimeOffset lastSummary;
    private long recordNumber, jogNumber, positionNumber;
    private string? positioning;
    private string positionStatus = "";
    public string PositionStatus => Volatile.Read(ref positionStatus);

    private void Trace(string message, Category category = Category.Protocol)
    {
        lock (logs)
        {
            journals[category].Append($"+{Now.ToUnixTimeMilliseconds()}ms #{++recordNumber} epoch={epoch} rev={controlRevision} {message}");
        }
    }
    public void LogEvent(string message)
    {
        var category = message.StartsWith("UI ", StringComparison.Ordinal) ? Category.Actions :
            message.StartsWith("Preflight failed", StringComparison.Ordinal) ? Category.Errors :
            message.StartsWith("Preflight", StringComparison.Ordinal) ? Category.Execution : Category.Session;
        lock (logs)
        {
            if (message.StartsWith("USB ", StringComparison.Ordinal)) initialConnection ??= message;
            Trace(message, category);
        }
    }

    public string Diagnostics()
    {
        lock (logs)
            return $"{Snapshot}\n[Startup]\n{initialConnection}\n{initialSync}\n{transportSummary}\n" +
                string.Join('\n', journals.Select(pair => $"[{pair.Key}]\n{pair.Value}"));
    }

    private static string XY(double[]? xy) => xy is null ? "-" :
        FormattableString.Invariant($"{xy[0]:0.#####},{xy[1]:0.#####}");
    private string PositionDetails() =>
        $"MPos={XY(mpos)} WPos={XY(wpos)} WCO={XY(wco)} mm scale={reportScale.ToString(CultureInfo.InvariantCulture)}";

    private void BeginPosition(string name)
    {
        positioning = name == "点动" ? $"点动 #{++jogNumber}" : $"{name} #{++positionNumber}";
        UpdatePosition("等待应答");
    }

    private void UpdatePosition(string phase, bool finished = false)
    {
        if (positioning is null) return;
        string text = $"{positioning} · {phase}";
        if (text != positionStatus)
        {
            Volatile.Write(ref positionStatus, text);
            Trace($"{text} {PositionDetails()}", Category.Actions);
        }
        if (finished) positioning = null;
    }

    private void ObservePosition()
    {
        if (positioning is null) return;
        if (machine.StartsWith("Alarm", StringComparison.Ordinal) || machine.StartsWith("Door", StringComparison.Ordinal))
            UpdatePosition("设备异常", true);
        else if (pending is null && lastStatus > lastManagementReply)
        {
            if (machine != "Idle") UpdatePosition(machine == "Jog" ? "移动中" : "等待空闲");
            else if (wpos is null) UpdatePosition("等待工件坐标");
            else UpdatePosition("坐标已同步", true);
        }
    }
}
