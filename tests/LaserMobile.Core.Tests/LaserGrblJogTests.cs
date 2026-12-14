using LaserMobile.Grbl;
using Xunit;
namespace LaserMobile.Core.Tests;

public sealed class LaserGrblJogTests
{
    [Theory]
    [InlineData(1,0,1,"X1.0")]
    [InlineData(-1,0,.5,"X-0.5")]
    [InlineData(0,1,10,"Y10.0")]
    [InlineData(0,-1,.125,"Y-0.125")]
    public void OnlySelectedAxisIsSent(int x,int y,double step,string axis) =>
        Assert.Equal($"$J=G91G21{axis}F300\n", LaserGrblJog.StepCommand(x,y,step,300));

    [Fact] public void RejectsAmbiguousDirectionAndRounding()
    {
        Assert.Throws<ArgumentException>(() => LaserGrblJog.StepCommand(.5,.5,1,300));
        Assert.False(LaserGrblJog.ValidStep(.1001));
    }
}
