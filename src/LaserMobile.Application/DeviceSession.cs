using System.Text;
using System.Globalization;
using System.Diagnostics;
using LaserMobile.Domain;
using LaserMobile.Grbl;
using LaserMobile.Persistence;
namespace LaserMobile.Application;

/// <summary>One gate owns parser, writer, controller epoch and execution transitions.</summary>
public sealed partial class DeviceSession : IAsyncDisposable
{
    private readonly IByteTransport transport;
    private readonly ExecutionStore store;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource stop = new();
    private readonly ResponseFramer framer = new();
    private readonly Guid id = Guid.NewGuid();
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly Queue<string> management = new();
    private bool resyncAfterReset;
    private DateTimeOffset? querySent;
    private bool autoConfigure;
    private DateTimeOffset lastQueryTimeout;
    private double reportScale = double.NaN;
    private readonly Queue<string> logs = new();
    private Task reader = Task.CompletedTask, ticker = Task.CompletedTask;
    private JobSender? sender;
    private string machine = "Unknown", firmware = "", position = "未知", connection = "Connected";
    private string? error, pending;
    private DateTimeOffset lastStatus = DateTimeOffset.MinValue, commandDeadline, cancelDeadline;
    private double? maxPower;
    private double[]? mpos, wco, wpos;
    private bool laserMode, disposed, running, homing, standardFrame;
    private long epoch, sequence, controlRevision;
    private bool armed, configurationComplete, configurationRequested, needsReset;
    private int? receiveBufferBytes;
    private DateTimeOffset configurationCompletedAt, lastProgressSave;
    private DateTimeOffset lastManagementReply = DateTimeOffset.MinValue;
    private ExecutionState? savedState;
    private string? savedExecution;
    private SessionSnapshot snapshot;
    private DateTimeOffset Now => DateTimeOffset.UnixEpoch + Stopwatch.GetElapsedTime(started);
    public SessionSnapshot Snapshot => Volatile.Read(ref snapshot);
    public string[] Log { get { lock (logs) return logs.ToArray(); } }
    public DeviceSession(IByteTransport transport, ExecutionStore store)
    {
        this.transport = transport; this.store = store;
        framer.LineReceived += line => Trace("RX " + line);
        snapshot = new(id, 0, connection, firmware, machine, position, false, null, null, null, 0);
    }
    public void Run(bool configureOnConnect = false)
    {
        if (running) throw new InvalidOperationException("会话已启动");
        autoConfigure = resyncAfterReset = configureOnConnect;
        Trace($"Session {id} autoConfigure={configureOnConnect}", Category.Session);
        running = true; reader = Task.Run(ReadLoop); ticker = Task.Run(TickLoop);
    }
    private void AddLog(string s) { lock (logs) { logs.Enqueue(s); while (logs.Count > 300) logs.Dequeue(); } }
    private async Task ReadLoop()
    {
        try
        {
            await foreach (var bytes in transport.ReadAsync(stop.Token))
            {
                await gate.WaitAsync(stop.Token);
                try
                {
                    Trace($"RX bytes={bytes.Length} {Convert.ToHexString(bytes.Span)}");
                    foreach (var response in framer.Feed(bytes.Span))
                    {
                        AddLog("< " + response);
                        if (response is Message fragment && fragment.Text.EndsWith('>'))
                        {
                            controlRevision++;
                            Trace("Malformed status tail", Category.Errors);
                            wpos = mpos = null;
                            position = "坐标待同步";
                        }
                        if (response is Welcome welcome)
                        {
                            InvalidateConfiguration(); needsReset = false; machine = "Unknown"; lastStatus = DateTimeOffset.MinValue;
                            if (positioning is null) Volatile.Write(ref positionStatus, "");
                            else UpdatePosition("控制器复位", true);
                            reportScale = double.NaN; querySent = null; autoConfigure = resyncAfterReset;
                            position = "坐标待同步";
                            epoch++; Trace("Controller startup " + welcome.Text, Category.Session);
                            firmware = welcome.Text; pending = null; management.Clear(); maxPower = null; laserMode = false; homing = false; standardFrame = false; mpos = wco = wpos = null;
                            if (sender is { IsTerminal: false }) sender.Receive(response, Now);
                        }
                        if (response is Message message)
                        {
                            if (message.Text.StartsWith("[OPT:", StringComparison.Ordinal))
                            {
                                var parts = message.Text.TrimEnd(']').Split(',');
                                if (parts.Length == 3 && int.TryParse(parts[2], out var capacity) && capacity is >= 80 and <= 4096) receiveBufferBytes = capacity;
                            }
                            if (message.Text.StartsWith("[VER:1.1", StringComparison.Ordinal)) firmware = "Grbl 1.1 " + message.Text;
                            if (message.Text.StartsWith("$13=", StringComparison.Ordinal))
                            {
                                var scale = message.Text switch { "$13=0" => 1.0, "$13=1" => 25.4, _ => double.NaN };
                                if (scale != reportScale)
                                {
                                    reportScale = scale;
                                    mpos = wco = wpos = null;
                                    controlRevision++;
                                }
                            }
                            if (message.Text.StartsWith("$30=", StringComparison.Ordinal) && double.TryParse(message.Text.AsSpan(4), CultureInfo.InvariantCulture, out var p)) maxPower = double.IsFinite(p) && p > 0 ? p : null;
                            if (message.Text.StartsWith("$32=", StringComparison.Ordinal)) laserMode = message.Text[4..] == "1";
                            if (message.Text.StartsWith("$22=", StringComparison.Ordinal)) homing = message.Text[4..] == "1";
                            if (message.Text.StartsWith("[GC:", StringComparison.Ordinal))
                            {
                                var modes = message.Text.Trim('[', ']').Split(' ', StringSplitOptions.RemoveEmptyEntries);
                                standardFrame = modes.Contains("G54") && modes.Contains("G17") && modes.Contains("G94");
                            }
                        }
                        if (response is Status status)
                        {
                            if (Now - lastStatus > TimeSpan.FromSeconds(2)) controlRevision++;
                            querySent = null;
                            if (machine == "Idle" && status.State != "Idle") controlRevision++;
                            machine = status.State; lastStatus = Now;
                            if (machine.StartsWith("Alarm", StringComparison.Ordinal) || machine.StartsWith("Door", StringComparison.Ordinal)) InvalidateConfiguration();
                            double[]? Coordinates(string key)
                            {
                                if (!status.Fields.TryGetValue(key, out var text)) return null;
                                var parts = text.Split(','); if (parts.Length < 2) return null;
                                if (!double.TryParse(parts[0], CultureInfo.InvariantCulture, out var x) || !double.TryParse(parts[1], CultureInfo.InvariantCulture, out var y) || !double.IsFinite(x) || !double.IsFinite(y)) return null;
                                if (!double.IsFinite(reportScale)) return null;
                                return [x * reportScale, y * reportScale];
                            }
                            var previous = wpos;
                            mpos = Coordinates("MPos");
                            if (status.Fields.ContainsKey("WCO"))
                            {
                                var offset = Coordinates("WCO");
                                if (offset is null || wco is null || !offset.SequenceEqual(wco)) controlRevision++;
                                wco = offset;
                            }
                            wpos = Coordinates("WPos");
                            if (wpos is null && mpos is not null && wco is not null)
                                wpos = [mpos[0] - wco[0], mpos[1] - wco[1]];
                            if (previous is not null && (wpos is null || !previous.SequenceEqual(wpos))) controlRevision++;
                            static string Pair(double[]? xy) => xy is null ? "待同步" : FormattableString.Invariant($"X {xy[0]:0.###}  Y {xy[1]:0.###}");
                            position = $"工件 {Pair(wpos)}\n机器 {Pair(mpos)} · mm";
                            ObservePosition();
                            if (autoConfigure && machine == "Idle" && pending is null && !needsReset)
                                await BeginConfiguration();
                        }
                        if (pending is not null && response is Acknowledgement or CommandError)
                        {
                            lastManagementReply = Now;
                            Trace($"Response {pending} {response}", response is CommandError ? Category.Errors : Category.Session);
                            if (response is CommandError) UpdatePosition("设备拒绝指令", true);
                            else if (pending is "origin" or "jog" or "home" or "G54 G17 G94")
                                UpdatePosition("已应答，等待坐标");
                            // A status already in flight can restore the old offset between TX and ACK.
                            // Require a position in the new frame even when the controller rejects the change.
                            if (pending is "origin" or "G54 G17 G94")
                            {
                                mpos = wpos = wco = null;
                                position = "坐标待同步";
                                controlRevision++;
                            }
                            if (response is CommandError ce) { error = $"设备命令错误 {ce.Code}"; management.Clear(); InvalidateConfiguration(); }
                            else if (pending == "$G" && management.Count == 0)
                            {
                                configurationComplete = configurationRequested && firmware.StartsWith("Grbl 1.1", StringComparison.Ordinal) && maxPower is not null && standardFrame;
                                configurationCompletedAt = Now;
                            }
                            pending = null; await SendManagement();
                        }
                        else if (sender is not null) { sender.Receive(response, Now); await FlushSender(); }
                        if (response is Alarm alarm) { Trace($"ALARM:{alarm.Code}", Category.Errors); UpdatePosition("设备报警", true); management.Clear(); pending = null; machine = "Alarm"; error = $"ALARM:{alarm.Code}"; InvalidateConfiguration(); }
                        Publish();
                    }
                }
                finally { gate.Release(); }
            }
            if (!stop.IsCancellationRequested) await Fail("串口读取结束");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception e) { await Fail(e.Message); }
    }
    private async Task TickLoop()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                await gate.WaitAsync(stop.Token);
                try
                {
                    if (pending is not null && Now >= commandDeadline) throw new IOException("设备命令应答超时");
                    if (sender is { IsTerminal: false })
                    {
                        if (sender.State == ExecutionState.Cancelling && Now >= cancelDeadline) sender.TransportLost();
                        sender.Tick(Now); await FlushSender();
                    }
                    else if (querySent is null || Now - querySent.Value >= TimeSpan.FromMilliseconds(600))
                    {
                        if (querySent is not null && Now - lastQueryTimeout > TimeSpan.FromSeconds(5))
                        {
                            Trace("Status query timeout", Category.Errors);
                            lastQueryTimeout = Now;
                        }
                        await Write("?");
                        querySent = Now;
                    }
                    Publish();
                }
                finally { gate.Release(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception e) { await Fail(e.Message); }
    }
    private void RequireIdle(bool allowAlarm = false)
    {
        if (connection != "Connected" || (machine != "Idle" && !(allowAlarm && machine == "Alarm")) || Now - lastStatus > TimeSpan.FromSeconds(2) || lastStatus <= lastManagementReply) throw new InvalidOperationException("需要命令应答之后的最新设备 Idle 状态与坐标");
        if (sender is { IsTerminal: false } || pending is not null || management.Count != 0) throw new InvalidOperationException("设备正在处理任务或命令");
    }
    public Task ReadConfiguration() => UnderGate(async () =>
    {
        RequireIdle(true);
        if (needsReset) throw new InvalidOperationException("请先人工复位控制器，清除故障队列");
        await BeginConfiguration();
    });
    private async Task BeginConfiguration()
    {
        Trace("Configuration started", Category.Session);
        autoConfigure = false;
        reportScale = double.NaN;
        mpos = wpos = wco = null;
        error = null;
        InvalidateConfiguration(); configurationRequested = true; maxPower = null; laserMode = false; standardFrame = false; management.Enqueue("$I"); management.Enqueue("$$"); management.Enqueue("$G"); await SendManagement();
        Publish();
    }
    public Task SelectStandardFrame() => UnderGate(async () =>
    {
        RequireIdle(); armed = false; controlRevision++; standardFrame = false; wpos = wco = null;
        BeginPosition("工作模式"); management.Enqueue("G54 G17 G94"); management.Enqueue("$G"); await SendManagement();
    });
    public Task CancelJog() => UnderGate(async () =>
    {
        if (machine != "Jog" || sender is { IsTerminal: false }) throw new InvalidOperationException("当前没有可取消的点动");
        UpdatePosition("请求取消");
        await WriteBytes(new byte[] { 0x85 }, "[JOG CANCEL]");
    });
    public bool HomingEnabled => homing;
    public Task Home(bool hardwareConfirmed) => UnderGate(async () =>
    {
        RequireIdle(true);
        if (!homing || !hardwareConfirmed) throw new InvalidOperationException("回零需 $22=1 和开关/方向确认");
        InvalidateConfiguration(); wpos = mpos = wco = null; BeginPosition("回零"); pending = "home"; commandDeadline = Now + TimeSpan.FromMinutes(2); await Write("$H\n");
    });
    public Task Unlock(bool confirmed) => UnderGate(async () =>
    {
        RequireIdle(true);
        if (!confirmed || machine != "Alarm") throw new InvalidOperationException("仅在处理报警原因后解锁");
        InvalidateConfiguration(); pending = "unlock"; commandDeadline = Now + TimeSpan.FromSeconds(5); await Write("$X\n");
    });
    private async Task SendManagement()
    {
        if (pending is null && management.TryDequeue(out var next))
        { pending = next; commandDeadline = Now + TimeSpan.FromSeconds(5); await Write(next + "\n"); }
    }
    public Task Jog(double x, double y, double step, double feed) => UnderGate(async () =>
    {
        RequireIdle();
        if (!Snapshot.CanPosition) throw new InvalidOperationException("等待最新位置");
        var command = LaserGrblJog.StepCommand(x, y, step, feed);
        armed = false; controlRevision++; BeginPosition("点动"); pending = "jog"; commandDeadline = Now + TimeSpan.FromSeconds(5);
        await Write(command);
    });
    public Task SetOrigin() => UnderGate(async () =>
    {
        RequireIdle();
        if (!standardFrame || mpos is null && wpos is null) throw new InvalidOperationException("请先同步工作模式和坐标");
        armed = false; controlRevision++; wpos = wco = null; BeginPosition("设零"); pending = "origin"; commandDeadline = Now + TimeSpan.FromSeconds(5);
        await Write("G10 L20 P1 X0 Y0\n");
    });
    private void InvalidateConfiguration()
    {
        armed = false; configurationComplete = false; configurationRequested = false; receiveBufferBytes = null; controlRevision++;
    }
    public Task ResetController(bool confirmed) => UnderGate(async () =>
    {
        if (!confirmed || connection != "Connected" || sender is { IsTerminal: false }) throw new InvalidOperationException("请先结束活动任务并确认复位");
        InvalidateConfiguration(); pending = null; management.Clear(); wpos = mpos = wco = null;
        UpdatePosition("等待复位", true);
        reportScale = double.NaN; autoConfigure = false;
        machine = "Unknown"; lastStatus = DateTimeOffset.MinValue; await Write("\u0018"); Publish();
    });
    public Task Arm(bool confirmed) => UnderGate(() =>
    {
        RequireIdle();
        if (!confirmed || !configurationComplete || !standardFrame || wpos is null || lastStatus < configurationCompletedAt)
            throw new InvalidOperationException("请读取配置，等待最新坐标后确认就绪");
        armed = true; controlRevision++; error = null; Publish(); return Task.CompletedTask;
    });
    public async Task Start(StoredJob job, JobLimits limits, Guid commandId, long expectedEpoch, bool operatorConfirmed, WorkPosition? expectedPosition = null, long? confirmedRevision = null)
    {
        var fingerprint = FormattableString.Invariant($"{job.Id}:{job.Hash}:{limits.Width}:{limits.Height}:{limits.MaxFeed}:{limits.MaxPower}");
        WorkPosition origin = null!; long revision = 0; int? window = null; bool duplicate = false;
        await UnderGate(() =>
        {
            duplicate = store.IsDuplicateStart(commandId, fingerprint);
            if (duplicate) return Task.CompletedTask;
            RequireIdle();
            if (!operatorConfirmed || epoch != expectedEpoch || !Snapshot.CanArm ||
                (confirmedRevision.HasValue ? confirmedRevision != controlRevision || expectedPosition is null : !armed))
                throw new InvalidOperationException("设备或坐标已变化，请重新预览");
            if (!firmware.StartsWith("Grbl 1.1", StringComparison.Ordinal) || maxPower is null || maxPower < limits.MaxPower) throw new InvalidOperationException("请读取 GRBL 1.1 配置并匹配 $30 功率范围");
            if (wpos is null) throw new InvalidOperationException("需要有效的 WPos 工作坐标");
            if (expectedPosition is not null && (Math.Abs(wpos[0] - expectedPosition.X) > .00001 || Math.Abs(wpos[1] - expectedPosition.Y) > .00001))
                throw new InvalidOperationException("确认期间工作坐标已变化，请重新检查范围");
            origin = new(wpos[0], wpos[1]); revision = controlRevision; window = receiveBufferBytes;
            return Task.CompletedTask;
        });
        if (duplicate) return;
        // CPU work and immutable copy happen outside the serial owner gate and Android UI thread.
        var prepared = await Task.Run(() =>
        {
            var analysis = GcodeProgram.Prepare(job.Content, limits, origin);
            if (analysis.Plan.Sha256 != job.Hash) throw new InvalidDataException("任务内容已变化");
            var candidate = new JobSender(analysis, TimeSpan.FromSeconds(Math.Max(30, analysis.EstimatedSeconds + 10)), receiveWindowBytes: window);
            return (analysis, candidate);
        }, stop.Token);
        await UnderGate(async () =>
        {
            if (store.IsDuplicateStart(commandId, fingerprint)) return;
            RequireIdle();
            if (epoch != expectedEpoch || revision != controlRevision || !Snapshot.CanArm || !standardFrame || wpos is null || Math.Abs(wpos[0] - origin.X) > .00001 || Math.Abs(wpos[1] - origin.Y) > .00001)
                throw new InvalidOperationException("准备期间设备位置或配置已变化，请重新确认");
            if (prepared.analysis.EmitsLaser && !laserMode) throw new InvalidOperationException("激光加工需要设备 $32=1");
            prepared.candidate.Start(Now, true);
            store.RecordStart(commandId, fingerprint, prepared.candidate.Snapshot, job with { Parameters = job.Parameters + FormattableString.Invariant($" · WPos {origin.X:0.###},{origin.Y:0.###} · 区域 {limits.Width}×{limits.Height} · {firmware}") });
            armed = false;
            controlRevision++;
            sender = prepared.candidate; error = null;
            Trace($"Start {commandId} {firmware} laser={laserMode} maxS={maxPower} rx={receiveBufferBytes} {PositionDetails()}", Category.Execution);
            await FlushSender(); Publish();
        });
    }
    public Task Pause(Guid executionId) => UnderGate(async () => { RequireExecution(executionId); sender!.Pause(); await FlushSender(); Publish(); });
    public Task Resume(Guid executionId, bool confirmed) => UnderGate(async () =>
    {
        RequireExecution(executionId);
        if (!confirmed || machine != "Hold:0" || Now - lastStatus > TimeSpan.FromSeconds(2)) throw new InvalidOperationException("需要现场确认和最新 Hold:0");
        sender!.Resume(Now); await FlushSender(); Publish();
    });
    public Task Cancel(Guid executionId) => UnderGate(async () =>
    {
        RequireExecution(executionId); InvalidateConfiguration(); sender!.ConfirmedCancel(); cancelDeadline = Now + TimeSpan.FromSeconds(5);
        await FlushSender(); Publish();
    });
    private void RequireExecution(Guid executionId)
    { if (sender is null || sender.ExecutionId != executionId || sender.IsTerminal) throw new InvalidOperationException("执行记录已失效"); }
    private async Task UnderGate(Func<Task> operation)
    {
        await gate.WaitAsync(stop.Token);
        try
        {
            if (connection != "Connected") throw new InvalidOperationException("连接已中断，请重新连接");
            await operation();
            Publish();
        }
        catch (Exception ex)
        {
            Trace("Operation failed: " + ex.Message, Category.Errors);
            throw;
        }
        finally { gate.Release(); }
    }
    private async Task FlushSender()
    {
        if (sender is null) return;
        foreach (var write in sender.DrainWrites()) await Write(write);
        var value = sender.Snapshot;
        var signature = $"{value.ExecutionId}:{value.State}:{value.SentLines}:{value.AcknowledgedLines}:{value.Error}";
        if (value.State != savedState)
        {
            Trace($"Execution {value.ExecutionId} {value.State} ACK={value.AcknowledgedLines}/{value.TotalLines} {value.Error}", Category.Execution);
            if (value.Error is not null) Trace(value.Error, Category.Errors);
        }
        if (value.State != savedState && value.State is ExecutionState.Interrupted or ExecutionState.Cancelled or ExecutionState.Failed)
        {
            InvalidateConfiguration();
            needsReset = value.State == ExecutionState.Interrupted && value.Error != "Controller reset detected.";
        }
        if (signature != savedExecution && (value.State != savedState || Now - lastProgressSave >= TimeSpan.FromSeconds(1)))
        { store.Save(value); savedExecution = signature; lastProgressSave = Now; }
        savedState = value.State;
    }
    private Task Write(string text) => WriteBytes(Encoding.ASCII.GetBytes(text), text.Replace("\u0018", "[RESET]").Trim());

    private async Task WriteBytes(byte[] bytes, string label)
    {
        var start = Now;
        var command = sender is { IsTerminal: false } && bytes.Length > 1 ? "[job line]" : label;
        if (positioning is not null && command != "?") Trace($"{positioning} TX {command}", Category.Actions);
        Trace($"TX {command} bytes={bytes.Length}");
        try
        {
            await transport.WriteAsync(bytes, stop.Token);
            AddLog("> " + label);
            Trace($"TX ok {(Now - start).TotalMilliseconds:0}ms");
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            var reason = $"USB 写入失败 {command} · {(Now - start).TotalMilliseconds:0}ms · {ex.Message}";
            await FailLocked(reason);
            throw new IOException(reason, ex);
        }
    }

    private string Readiness()
    {
        if (connection != "Connected") return "连接中断";
        if (needsReset) return "需要复位";
        if (machine == "Unknown") return "等待设备状态";
        if (Now - lastStatus > TimeSpan.FromSeconds(2)) return "设备状态已过期";
        if (machine != "Idle") return machine == "Jog" ? "正在移动" : machine;
        if (pending is not null) return pending switch
        {
            "$I" => "读取固件", "$$" => "读取参数", "$G" => "读取工作模式", _ => "等待命令应答"
        };
        if (sender is { IsTerminal: false }) return "任务进行中";
        if (lastStatus <= lastManagementReply) return "等待最新坐标";
        if (!configurationRequested) return "等待读取配置";
        if (!double.IsFinite(reportScale)) return "缺少坐标单位 $13";
        if (!standardFrame) return "请核对工作模式";
        if (!configurationComplete) return "固件或功率配置不完整";
        if (wpos is null) return "等待工作坐标或偏移量";
        return "可预检";
    }

    private void Publish()
    {
        var fresh = connection == "Connected" && Now - lastStatus <= TimeSpan.FromSeconds(2);
        bool located = fresh && lastStatus > lastManagementReply && pending is null && management.Count == 0;
        lock (logs)
        {
            Volatile.Write(ref snapshot, new(id, epoch, connection, firmware, fresh ? machine : "Unknown", located ? position : "坐标待同步", laserMode, maxPower, sender?.Snapshot, error, ++sequence)
            { ControlRevision = controlRevision, Readiness = Readiness(),
                CanPosition = located && !needsReset && machine == "Idle" && sender is not { IsTerminal: false } && (mpos is not null || wpos is not null),
                IsArmed = armed && fresh, CanArm = !needsReset && connection == "Connected" && machine == "Idle" && Now - lastStatus <= TimeSpan.FromSeconds(2)
                && lastStatus > lastManagementReply && pending is null && management.Count == 0 && sender is not { IsTerminal: false }
                && configurationComplete && standardFrame && wpos is not null && lastStatus >= configurationCompletedAt,
                WorkX = located ? wpos?[0] : null, WorkY = located ? wpos?[1] : null, ReceiveBufferBytes = receiveBufferBytes });
            if (snapshot.CanArm && initialSync is null)
            {
                initialSync = $"{snapshot} {PositionDetails()}";
                Trace("Initial sync complete " + PositionDetails(), Category.Session);
            }
            if (sender is not null && (sender.State != summarizedState || Now - lastSummary >= TimeSpan.FromSeconds(1)))
            {
                transportSummary = sender.TransportSummary;
                summarizedState = sender.State;
                lastSummary = Now;
            }
        }
    }
    public async Task DeviceDetached()
    {
        try { await Fail("USB 设备已移除"); }
        catch (ObjectDisposedException) when (disposed) { }
    }

    private async Task Fail(string reason)
    {
        await gate.WaitAsync();
        try { await FailLocked(reason); }
        finally { gate.Release(); }
    }

    private async Task FailLocked(string reason)
    {
        if (connection != "Connected" || stop.IsCancellationRequested) return;
        Trace(reason, Category.Errors);
        UpdatePosition("连接中断", true);
        InvalidateConfiguration();
        error = reason;
        connection = "Lost";
        sender?.TransportLost();
        management.Clear();
        pending = null;
        stop.Cancel();
        Publish();
        try
        {
            if (sender is not null)
            {
                foreach (var hold in sender.DrainWrites())
                {
                    try { await transport.WriteAsync(Encoding.ASCII.GetBytes(hold), CancellationToken.None); }
                    catch (Exception ex) { Trace("Hold delivery unknown: " + ex.Message, Category.Errors); }
                }
                store.Save(sender.Snapshot);
            }
        }
        finally { await CloseTransport(); }
    }

    private int transportClosed;
    private ValueTask CloseTransport() => Interlocked.Exchange(ref transportClosed, 1) == 0
        ? transport.DisposeAsync() : ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (disposed) return; disposed = true;
        await gate.WaitAsync();
        try
        {
            if (sender is { IsTerminal: false })
            {
                try { await Write("!"); } catch (Exception) { }
                sender.TransportLost(); store.Save(sender.Snapshot);
            }
            stop.Cancel();
        }
        finally { gate.Release(); }
        await CloseTransport();
        await Task.WhenAll(reader, ticker);
        if (sender is { IsTerminal: false }) { sender.TransportLost(); store.Save(sender.Snapshot); }
        connection = "Disconnected"; Publish(); stop.Dispose(); gate.Dispose();
    }
}
