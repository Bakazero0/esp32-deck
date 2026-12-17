using EspDeck.Core.Platform;
using Xunit.Abstractions;

namespace EspDeck.Core.Tests;

public class UsbDevicesTests(ITestOutputHelper output)
{
    [Fact]
    public void UsbProblem_ReadsThisComputer_WithoutThrowing()
    {
        var problem = PlatformServices.UsbProblem();
        output.WriteLine($"Ce PC : {problem}");
        Assert.True(Enum.IsDefined(problem));
    }
}
