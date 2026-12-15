using Android.Views;
using Android.Widget;
using LaserMobile.AndroidApp.Services;
using LaserMobile.Domain;
using LaserMobile.Grbl;
using System.Globalization;

namespace LaserMobile.AndroidApp;

public sealed partial class MainActivity
{
    private LinearLayout usbActions = null!, hardwareGroup = null!, simulationGroup = null!;
    private Button scanUsb = null!, diagnoseUsb = null!, connectUsb = null!, disconnectUsb = null!, demoAction = null!, sessionLog = null!;
    private TextView deviceHeading = null!, positionPhase = null!, stepHint = null!, maintenanceState = null!;
    private bool changingDevice;

    private LinearLayout DeviceCard(LinearLayout parent, string? title = null)
    {
        var card = Column();
        card.Background = Card(20);
        card.Elevation = Dp(2);
        card.SetPadding(Dp(8), Dp(4), Dp(8), Dp(4));
        parent.AddView(card, new LinearLayout.LayoutParams(-1, -2)
            { TopMargin = Dp(5), BottomMargin = Dp(3), LeftMargin = Dp(4), RightMargin = Dp(4) });
        if (title is not null)
        {
            var heading = Label(card, title, 12, 1);
            heading.Typeface = MediumFont;
            heading.SetPadding(Dp(6), Dp(1), 0, Dp(1));
        }
        return card;
    }

    private async Task ChangeDevice(Func<Task> action)
    {
        if (changingDevice) return;
        changingDevice = true;
        RefreshDeviceUi(CurrentSession()?.Snapshot);
        try { await action(); }
        finally
        {
            changingDevice = false;
            if (!IsDestroyed) RefreshDeviceUi(CurrentSession()?.Snapshot);
        }
    }

    private void BuildConnectionCard(LinearLayout page)
    {
        var card = DeviceCard(page);
        deviceHeading = Label(card, "USB OTG", 17, 1);
        deviceHeading.Typeface = BoldFont;
        details = Label(card, "", 12, 2);
        details.SetTextColor(SecondaryText);
        usbActions = Column();
        card.AddView(usbActions);
        ports = Button(usbActions, "选择 USB 串口", () =>
        {
            var candidates = devices.ToArray();
            Choices("选择串口", candidates.Select(d => d.Label).ToArray(), index =>
            {
                if (!devices.SequenceEqual(candidates)) throw new InvalidOperationException("串口列表已变化，请重新选择");
                selectedPort = index;
                ports.Text = candidates[index].Label;
                return Task.CompletedTask;
            }, selectedPort);
            return Task.CompletedTask;
        });
        var row = Row(usbActions);
        scanUsb = Button(row, "扫描 USB", () => ChangeDevice(Scan), primary: true);
        connectUsb = Button(row, "授权并连接", () => ChangeDevice(Connect));
        row = Row(card);
        readConfig = Button(row, "重新读取配置", () => Session().ReadConfiguration());
        disconnectUsb = Button(row, "断开连接", () => ChangeDevice(DisconnectDevice));
        var tools = DeviceCard(page);
        diagnoseUsb = Button(tools, "USB 设备诊断", () => ChangeDevice(ShowUsbInventory));
        demoAction = Button(tools, "体验完整演示", () => ChangeDevice(StartDemo));
    }

    private void BuildPositionCard(LinearLayout page)
    {
        var state = DeviceCard(page);
        positionText = Label(state, "", 13, 2);
        positionText.Typeface = MediumFont;
        positionPhase = Label(state, "", 11, 1);
        positionPhase.SetTextColor(SecondaryText);
        var pad = DeviceCard(page);
        var steps = Row(pad);
        var buttons = new Dictionary<double, Button>();
        var controls = Row(pad);
        var cross = Column();
        controls.AddView(cross, new LinearLayout.LayoutParams(0, -2, 2));
        var options = Column();
        controls.AddView(options, new LinearLayout.LayoutParams(0, -2, 1));
        jogStep = Number(options, "点动步长 mm（0.1–10）", "1", "jogStep");
        stepHint = (TextView)options.GetChildAt(0)!;
        stepHint.TextSize = 11;
        stepHint.SetMaxLines(2);
        stepHint.Gravity = GravityFlags.Center;
        jogStep.Gravity = GravityFlags.Center;
        bool ValidStep(out double step) => double.TryParse(jogStep.Text, NumberStyles.Float,
            CultureInfo.InvariantCulture, out step) && LaserGrblJog.ValidStep(step);
        if (!ValidStep(out _)) jogStep.Text = "1";
        foreach (var value in new[] { "0.1", "0.5", "1", "5", "10" })
        {
            var chip = Button(steps, value, () => { jogStep.Text = value; HideKeyboard(); return Task.CompletedTask; });
            buttons.Add(double.Parse(value, CultureInfo.InvariantCulture), chip);
        }
        void SelectStep()
        {
            bool valid = ValidStep(out var step);
            stepHint.Text = valid ? "步长 mm" : "0.1–10 mm\n最多三位小数";
            foreach (var (value, chip) in buttons)
            {
                chip.Selected = valid && value == step;
                StyleButton(chip, chip.Selected);
                chip.SetPadding(0, 0, 0, 0);
            }
        }
        SelectStep();
        jogStep.TextChanged += (_, _) => { SelectStep(); UpdateActionAvailability(); };
        void Cell(Button key)
        {
            key.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(64), 1);
            key.SetPadding(0, 0, 0, 0);
        }
        void Empty(LinearLayout band) => band.AddView(new Space(this), new LinearLayout.LayoutParams(0, 1, 1));
        void Arrow(LinearLayout band, string axis, int x, int y)
        {
            var key = Button(band, axis, () => Session().Jog(x, y, Value(jogStep), 300));
            positioning.Add(key);
            key.Text = axis switch { "X−" => "← X−", "X+" => "X+ →", "Y+" => "↑ Y+", _ => "↓ Y−" };
            key.TextSize = 14;
            Cell(key);
        }
        var row = Row(cross);
        Empty(row); Arrow(row, "Y+", 0, 1); Empty(row);
        row = Row(cross);
        Arrow(row, "X−", -1, 0);
        cancelJog = Button(row, "取消点动", () => Session().CancelJog());
        Cell(cancelJog);
        cancelJog.Text = "取消";
        Arrow(row, "X+", 1, 0);
        row = Row(cross);
        Empty(row); Arrow(row, "Y−", 0, -1); Empty(row);
        var origin = Button(options, "设为工作零点", async () =>
        {
            var session = Session();
            if (await Ask("工作零点", "将当前位置作为工件 X/Y 零点？") && session == CurrentSession()) await session.SetOrigin();
        });
        origin.Text = "设零点";
        positioning.Add(origin);
    }

    private void RefreshDeviceUi(SessionSnapshot? snapshot)
    {
        bool connected = snapshot?.Connection == "Connected";
        bool demo = snapshot is not null && SimulationService.Current?.Session?.Snapshot.SessionId == snapshot.SessionId;
        bool available = snapshot is null;
        var mode = demo ? "演示设备" : "USB OTG";
        var state = snapshot?.Readiness ?? "未连接";
        var title = $"{mode} · {state}";
        SetLabel(deviceHeading, title);
        SetLabel(maintenanceState, title);
        SetLabel(details, connected
            ? $"{snapshot!.Firmware}\n功率上限 {snapshot.MaxPower?.ToString() ?? "待同步"} · {(snapshot.LaserMode ? "激光模式" : "激光模式未启用")}"
            : available ? devices.Count > 0 ? $"发现 {devices.Count} 个串口，请核对端口" : "通过 OTG 连接控制板后扫描串口"
            : "请断开当前会话后重新连接");
        usbActions.Visibility = available ? ViewStates.Visible : ViewStates.Gone;
        ports.Visibility = connectUsb.Visibility = devices.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
        disconnectUsb.Visibility = available ? ViewStates.Gone : ViewStates.Visible;
        readConfig.Visibility = connected ? ViewStates.Visible : ViewStates.Gone;
        demoAction.Visibility = available ? ViewStates.Visible : ViewStates.Gone;
        SetActionEnabled(scanUsb, !changingDevice);
        SetActionEnabled(diagnoseUsb, !changingDevice);
        SetActionEnabled(connectUsb, !changingDevice);
        SetActionEnabled(ports, !changingDevice);
        SetActionEnabled(demoAction, !changingDevice);
        SetActionEnabled(disconnectUsb, !changingDevice);
        hardwareGroup.Visibility = connected && !demo ? ViewStates.Visible : ViewStates.Gone;
        simulationGroup.Visibility = connected && demo ? ViewStates.Visible : ViewStates.Gone;
        SetActionEnabled(sessionLog, !available);
        SetLabel(positionText, connected ? snapshot!.Position : "工件  —\n机器  —");
        var phase = CurrentSession()?.PositionStatus;
        string location = snapshot?.CanPosition == true && !string.IsNullOrEmpty(phase) ? phase : state;
        if (connected && snapshot!.Machine == "Jog") location = "控制器报告移动中";
        SetLabel(positionPhase, $"{mode} · {location}");
    }
}
