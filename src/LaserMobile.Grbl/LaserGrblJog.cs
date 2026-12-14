// Copyright (c) 2016-2021 Diego Settimi - https://github.com/arkypita/
// SPDX-License-Identifier: GPL-3.0-or-later
// LaserGRBL 1f9337b3, Core/GrblCore.cs EnqueueJogV11, adapted for XY step buttons.
// See third-party/notices/LaserGRBL-LICENSE.md. Keep G21 explicit even after inch jobs.
using System.Globalization;
namespace LaserMobile.Grbl;

public static class LaserGrblJog
{
    public static bool ValidStep(double step) => step is >= .1 and <= 10 && Math.Round(step, 3) == step;

    public static string StepCommand(double x, double y, double step, double speed)
    {
        if (!ValidStep(step) || speed is not (>= .001 and <= 1200))
            throw new ArgumentException("点动参数超限");
        string cmd = "$J=G91G21";
        string distance = step.ToString("0.0##", NumberFormatInfo.InvariantInfo);
        cmd += (x, y) switch
        {
            (1, 0) => $"X{distance}",
            (-1, 0) => $"X-{distance}",
            (0, 1) => $"Y{distance}",
            (0, -1) => $"Y-{distance}",
            _ => throw new ArgumentException("请选择单轴方向")
        };
        return cmd + "F" + speed.ToString("0.###", NumberFormatInfo.InvariantInfo) + "\n";
    }
}
