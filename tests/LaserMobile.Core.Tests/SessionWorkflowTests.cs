using System.Text;
using System.Threading.Channels;
using LaserMobile.Application;
using LaserMobile.Domain;
using LaserMobile.Grbl;
using LaserMobile.Persistence;
using Xunit;
namespace LaserMobile.Core.Tests;

public sealed class SessionWorkflowTests
{
    [Fact] public async Task EndToEndStartIsIdempotentAndRestartRemainsManual()
    {
        string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());Directory.CreateDirectory(root);
        try
        {
            var transport=new Controller();var store=new ExecutionStore(Path.Combine(root,"runs.sqlite"));
            await using(var session=new DeviceSession(transport,store))
            {
                session.Run();await Wait(()=>session.Snapshot.Machine=="Idle");await session.ReadConfiguration();
                await Wait(()=>transport.Writes.Contains("$G\n"));await SessionTestReadiness.ConfiguredIdle(session); Assert.True(session.Snapshot.CanArm); await session.Arm(true);
                var job=new JobLibrary(Path.Combine(root,"jobs")).Commit("job",GcodeProgram.Prepare(SimulationSession.Sample,new(40,40,1200,1000)).Plan);
                var command=Guid.NewGuid();var epoch=session.Snapshot.ControllerEpoch;
                await Assert.ThrowsAsync<InvalidOperationException>(()=>session.Start(job,new(40,40,1200,1000),command,epoch,false));
                await Assert.ThrowsAsync<InvalidOperationException>(()=>session.Start(job,new(40,40,1200,1000),command,epoch-1,true));
                await session.Start(job,new(40,40,1200,1000),command,epoch,true);
                await Wait(()=>session.Snapshot.Execution?.State==ExecutionState.Completed);
                await session.Start(job,new(40,40,1200,1000),command,epoch,true);
                Assert.Equal(1,transport.Writes.Count(x=>x=="G21\n"));
                Assert.Equal(ExecutionState.Completed,store.History()[0].State);
            }
            Assert.Equal(0,new ExecutionStore(Path.Combine(root,"runs.sqlite")).RecoverInterrupted());
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(root,true); }
    }
    [Fact] public async Task ManagementAckRequiresNewIdleBeforeArming()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()); Directory.CreateDirectory(dir);
        try
        {
            var transport = new Controller(); var store = new ExecutionStore(Path.Combine(dir, "runs.sqlite"));
            await using var session = new DeviceSession(transport, store); session.Run();
            await Wait(() => session.Snapshot.Machine == "Idle"); await session.ReadConfiguration(); await SessionTestReadiness.ConfiguredIdle(session); Assert.True(session.Snapshot.CanArm); await session.Arm(true);
            transport.SuppressStatus = true; await Task.Delay(100);
            await session.Jog(1, 0, 1, 300);
            await Wait(() =>
            {
                var log = session.Log; int command = Array.FindLastIndex(log, x => x.StartsWith("> $J=", StringComparison.Ordinal));
                return command >= 0 && log.Skip(command + 1).Any(x => x.StartsWith("< Acknowledgement", StringComparison.Ordinal));
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.Arm(true));
            Assert.False(session.Snapshot.CanArm);
            transport.EmitIdle(); await SessionTestReadiness.ConfiguredIdle(session); Assert.True(session.Snapshot.CanArm); await session.Arm(true); Assert.True(session.Snapshot.IsArmed);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }
    [Fact]
    public async Task AutoSyncRejectsOldConfirmationAndClearsPositionOnWriteFailure()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var controller = new Controller();
            var store = new ExecutionStore(Path.Combine(root.FullName, "runs.sqlite"));
            await using var session = new DeviceSession(controller, store);
            session.Run(configureOnConnect: true);
            await SessionTestReadiness.ConfiguredIdle(session);
            var ready = session.Snapshot;
            Assert.False(ready.IsArmed);
            var job = new JobLibrary(Path.Combine(root.FullName, "jobs")).Commit("demo", DryRunJob.Parse(SimulationSession.Sample));
            var limits = new JobLimits(40, 40, 1200, 1000);
            await session.Jog(1, 0, 1, 300);
            await SessionTestReadiness.ConfiguredIdle(session);
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.Start(job, limits,
                Guid.NewGuid(), ready.ControllerEpoch, true, new(0, 0), ready.ControlRevision));
            Assert.Empty(store.History());
            controller.FailQuery = true;
            await Wait(() => session.Snapshot.Connection == "Lost");
            Assert.Null(session.Snapshot.WorkX);
            Assert.False(session.Snapshot.CanArm);
            Assert.Contains("USB 写入失败 ?", session.Diagnostics());
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); root.Delete(true); }
    }

    [Fact]
    public async Task ResetResynchronizesReadOnlyWithoutReplayingJog()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var controller = new Controller();
            var store = new ExecutionStore(Path.Combine(root.FullName, "runs.sqlite"));
            await using var session = new DeviceSession(controller, store);
            session.LogEvent("USB initial connection");
            session.Run(configureOnConnect: true);
            await SessionTestReadiness.ConfiguredIdle(session);
            await session.Jog(1, 0, 1, 300);
            await Wait(() => session.PositionStatus.Contains("坐标已同步", StringComparison.Ordinal));
            Assert.Contains("点动 #1", session.PositionStatus);
            var first = session.Snapshot;
            controller.EmitStatus("Grbl 1.1h ['$' for help]");
            await Wait(() => session.Snapshot.ControllerEpoch > first.ControllerEpoch && session.Snapshot.CanArm);
            Assert.Equal(2, controller.Writes.Count(line => line == "$I\n"));
            Assert.Single(controller.Writes, line => line.StartsWith("$J=", StringComparison.Ordinal));
            Assert.False(session.Snapshot.IsArmed);
            Assert.Empty(store.History());

            for (var i = 0; i <= 500; i++) session.LogEvent($"UI action-{i:D3}");
            var log = session.Diagnostics();
            Assert.DoesNotContain("UI action-000", log);
            Assert.Contains("UI action-001", log);
            Assert.Contains("UI action-500", log);
            Assert.Contains("USB initial connection", log);
            Assert.Contains("WPos=0,0", log);
            foreach (var section in new[] { "Startup", "Session", "Actions", "Protocol", "Execution", "Errors" })
                Assert.Contains($"[{section}]", log);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); root.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CoordinateChangeDiscardsOffsetReceivedBeforeAcknowledgement(bool setOrigin)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var controller = new Controller();
            var store = new ExecutionStore(Path.Combine(root.FullName, "runs.sqlite"));
            await using var session = new DeviceSession(controller, store);
            session.Run(configureOnConnect: true);
            await SessionTestReadiness.ConfiguredIdle(session);
            controller.SuppressStatus = true;

            // An earlier poll returns the old WCO just before the coordinate change is acknowledged.
            if (setOrigin) await session.SetOrigin();
            else await session.SelectStandardFrame();
            await Wait(() => session.Snapshot.Readiness == "等待最新坐标");

            controller.EmitStatus("<Idle|MPos:-9,16,0>");
            await Wait(() => session.Snapshot.Position.Contains("X -9", StringComparison.Ordinal));
            Assert.Null(session.Snapshot.WorkX);
            Assert.Null(session.Snapshot.WorkY);
            Assert.False(session.Snapshot.CanArm);

            controller.EmitStatus("<Idle|MPos:-9,16,0|WCO:-9,16,0>");
            await Wait(() => session.Snapshot.CanArm);
            Assert.Equal(0d, session.Snapshot.WorkX);
            Assert.Equal(0d, session.Snapshot.WorkY);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); root.Delete(true); }
    }

    [Theory]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    public void SplitPositionAndOffsetFrames(int split)
    {
        var bytes = "<Idle|MPos:-9.441,16.153,0.000|FS:0,0|WCO:-18.438,3.156,0.000>\r\nok\r\n"u8.ToArray();
        var framer = new ResponseFramer();
        var messages = framer.Feed(bytes.AsSpan(0, split)).Concat(framer.Feed(bytes.AsSpan(split))).ToArray();
        Assert.Equal("-18.438,3.156,0.000", Assert.IsType<Status>(messages[0]).Fields["WCO"]);
        Assert.IsType<Acknowledgement>(messages[1]);
    }

    [Fact] public void PresetParsingIsVersionedAndBounded()
    {
        var p=LaserMobile.Extensions.Abstractions.DevicePreset.Parse("""{"schemaVersion":1,"id":"custom","displayName":"Manual","firmwareFamily":"grbl1.1","width":40,"height":40,"maxFeed":1200,"maxPower":1000}""");
        Assert.Equal(40,p.Limits.Width);
        Assert.Throws<FormatException>(()=>LaserMobile.Extensions.Abstractions.DevicePreset.Parse("""{"schemaVersion":2}"""));
    }
    private static async Task Wait(Func<bool> condition)
    {for(int i=0;i<150;i++){if(condition())return;await Task.Delay(20);}Assert.True(condition());}
    private sealed class Controller:IByteTransport
    {
        private readonly Channel<byte[]> channel=Channel.CreateUnbounded<byte[]>();
        public System.Collections.Concurrent.ConcurrentBag<string> Writes {get;}=[];
        public volatile bool FailQuery;
        public bool SuppressStatus { get; set; }
        public void EmitStatus(string status) => channel.Writer.TryWrite(Encoding.ASCII.GetBytes(status + "\n"));
        public void EmitIdle() => channel.Writer.TryWrite("<Idle|WPos:0,0,0>\n"u8.ToArray());
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes,CancellationToken token)
        {
            var line=Encoding.ASCII.GetString(bytes.Span);Writes.Add(line);
            if (line == "?" && FailQuery) throw new IOException("USB write failed");
            if (line == "?" && SuppressStatus) return ValueTask.CompletedTask;
            string response=line switch
            {
                "?"=>"<Idle|WPos:0,0,0>\n",
                "$I\n"=>"[VER:1.1h]\nok\n",
                "$$\n"=>"$13=0\n$30=1000\n$32=1\nok\n",
                "$G\n"=>"[GC: G0 G54 G17 G21 G90 G94 M5]\nok\n",
                "G10 L20 P1 X0 Y0\n" or "G54 G17 G94\n" => "<Idle|MPos:-9,16,0|WCO:-18,3,0>\nok\n",
                "!"=>"<Hold:0|WPos:0,0,0>\n",
                _=>"ok\n"
            };
            channel.Writer.TryWrite(Encoding.ASCII.GetBytes(response));return ValueTask.CompletedTask;
        }
        public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        { await foreach(var data in channel.Reader.ReadAllAsync(token))yield return data; }
        public ValueTask DisposeAsync(){channel.Writer.TryComplete();return ValueTask.CompletedTask;}
    }
}
