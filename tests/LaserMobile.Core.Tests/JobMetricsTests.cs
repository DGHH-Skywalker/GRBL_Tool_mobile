using LaserMobile.Domain;
using LaserMobile.Grbl;
using Xunit;

namespace LaserMobile.Core.Tests;

public sealed class JobMetricsTests
{
    private static ProgramAnalysis Sample() => GcodeProgram.Prepare(
        "G21 G90 M5\nG0 X1\nM4 S0\nG1 X1.05 S20 F120\nX2 S100 F500\nM5\n", JobLimits.Analysis);

    [Fact]
    public void SummaryReadsModalValuesWithoutRescalingSavedCommands()
    {
        var job = Sample();
        Assert.Equal(1, job.ShortSegments);
        Assert.Equal(2, job.EnableTransitions);
        Assert.Equal("S 20–100 (2–10%) · F 120–500 mm/min", job.ParameterSummary(1000));
        Assert.DoesNotContain("%", job.ParameterSummary(null));
        Assert.Contains("X2 S100 F500", job.Plan.Lines);
    }

    [Fact]
    public void QueueTimesAndIdleEdgesExcludeRepeatedReports()
    {
        var sender = new JobSender(Sample());
        var now = DateTimeOffset.UnixEpoch;
        sender.Start(now, true);
        sender.DrainWrites();
        sender.Receive(new Acknowledgement(), now.AddMilliseconds(100));
        sender.DrainWrites();
        sender.Receive(new Acknowledgement(), now.AddMilliseconds(300));
        foreach (var state in new[] { "Run", "Idle", "Idle" })
            sender.Receive(new Status(state, new Dictionary<string, string> { ["Bf"] = "15,127" }), now.AddSeconds(1));
        Assert.Equal("queuedLinesPerSec=3 pending=1 meanQueueToAckMs=150 maxQueueToAckMs=200 RunToIdle=1 Bf=15,127", sender.TransportSummary);
    }
}
