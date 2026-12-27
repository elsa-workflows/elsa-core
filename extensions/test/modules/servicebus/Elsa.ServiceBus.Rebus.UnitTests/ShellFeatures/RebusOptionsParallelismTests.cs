using Elsa.ServiceBus.Rebus.Options;

namespace Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;

public class RebusOptionsParallelismTests
{
    [Theory]
    [InlineData(1, 5)]
    [InlineData(5, 5)]
    [InlineData(8, 8)]
    public void MaxParallelism_IsTheWorkerCount_ButAtLeastTheRebusDefault(int numberOfWorkers, int expected)
    {
        var options = new RebusOptions { NumberOfWorkers = numberOfWorkers };

        Assert.Equal(expected, options.MaxParallelism);
    }
}
