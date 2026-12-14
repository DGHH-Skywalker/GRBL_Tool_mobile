using LaserMobile.Cam;
using Xunit;

namespace LaserMobile.Core.Tests;

public sealed class DesktopSegmentTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DesktopRunsRetainSignedLengthsAndFinalPixel(bool bidirectional)
    {
        byte[] row = [255, 0, 0, 127, 255, 0];
        var analysis = RasterCam.Generate([.. row, .. row], 6, 2,
            new(6, .1, 300, 100, Bidirectional: bidirectional), new(40, 40, 1200, 1000));
        var moves = analysis.Segments.Where(s => s.Power > 0).ToArray();
        Assert.Equal(6, moves.Length);
        var forward = new[] { (1d, 3d, 100d), (3d, 4d, 50d), (5d, 6d, 100d) };
        var backward = new[] { (6d, 5d, 100d), (4d, 3d, 50d), (3d, 1d, 100d) };
        Assert.Equal(forward, moves.Take(3).Select(s => (s.X1, s.X2, s.Power)).ToArray());
        Assert.Equal(bidirectional ? backward : forward, moves.Skip(3).Select(s => (s.X1, s.X2, s.Power)).ToArray());
        Assert.All(moves.Skip(3), s => Assert.Equal(.1, s.Y2, 4));
    }

    [Fact]
    public void AdjacentSamplesAreGroupedByIntegerPower()
    {
        var analysis = RasterCam.Generate([1, 2, 255, 1], 4, 1,
            new(4, .1, 300, 100), new(40, 40, 1200, 1000));
        var moves = analysis.Segments.Where(s => s.Power > 0).ToArray();
        Assert.Equal(new[] { (0d, 2d, 99d), (3d, 4d, 99d) },
            moves.Select(s => (s.X1, s.X2, s.Power)).ToArray());
    }
}
