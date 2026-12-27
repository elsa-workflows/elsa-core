using Elsa.Common.Multitenancy;
using Elsa.Workflows.Runtime.Distributed;
using Elsa.Workflows.Runtime.Options;
using Medallion.Threading;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Elsa.Workflows.Runtime.UnitTests.Services;

public class BookmarkQueueWorkerOptionsTests
{
    [Fact]
    public void ProcessThrottle_DefaultsTo500Milliseconds()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(500), new BookmarkQueueWorkerOptions().ProcessThrottle);
    }

    [Fact]
    public async Task ZeroThrottle_ProcessesEverySignalWithoutWaiting()
    {
        var (services, signaler, processor) = CreateServices(TimeSpan.Zero);
        var worker = services.GetRequiredService<BookmarkQueueWorker>();

        try
        {
            worker.Start();

            await signaler.TriggerAsync();
            await WaitUntilAsync(() => processor.Calls == 1);
            await signaler.TriggerAsync();
            await WaitUntilAsync(() => processor.Calls == 2);
        }
        finally
        {
            worker.Stop();
        }
    }

    [Fact]
    public async Task ConfiguredThrottle_DefersASecondSignalUntilTheThrottleElapses()
    {
        var (services, signaler, processor) = CreateServices(TimeSpan.FromSeconds(30));
        var worker = services.GetRequiredService<BookmarkQueueWorker>();

        try
        {
            worker.Start();

            await signaler.TriggerAsync();
            await WaitUntilAsync(() => processor.Calls == 1);
            await signaler.TriggerAsync();
            await Task.Delay(TimeSpan.FromSeconds(1));

            Assert.Equal(1, processor.Calls);
        }
        finally
        {
            worker.Stop();
        }
    }

    [Fact]
    public async Task DistributedWorker_UsesConfiguredThrottle()
    {
        var (services, signaler, processor) = CreateServices(TimeSpan.FromSeconds(30), collection => collection
            .AddSingleton(CreateLockProvider())
            .AddScoped<DistributedBookmarkQueueWorker>());
        var worker = services.GetRequiredService<DistributedBookmarkQueueWorker>();

        try
        {
            worker.Start();

            await signaler.TriggerAsync();
            await WaitUntilAsync(() => processor.Calls == 1);
            await signaler.TriggerAsync();
            await Task.Delay(TimeSpan.FromSeconds(1));

            Assert.Equal(1, processor.Calls);
        }
        finally
        {
            worker.Stop();
        }
    }

    private static (IServiceProvider Services, BookmarkQueueSignaler Signaler, CountingProcessor Processor) CreateServices(
        TimeSpan processThrottle,
        Action<IServiceCollection>? configure = null)
    {
        var accessor = new DefaultTenantAccessor();
        var signaler = new BookmarkQueueSignaler(accessor);
        var processor = new CountingProcessor();
        var collection = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ITenantAccessor>(accessor)
            .AddSingleton<ITenantScopeFactory>(sp => new DefaultTenantScopeFactory(accessor, sp.GetRequiredService<IServiceScopeFactory>()))
            .AddSingleton<IBookmarkQueueSignaler>(signaler)
            .AddSingleton<IBookmarkQueueProcessor>(processor)
            .AddScoped<BookmarkQueueWorker>()
            .Configure<BookmarkQueueWorkerOptions>(options => options.ProcessThrottle = processThrottle);
        configure?.Invoke(collection);
        return (collection.BuildServiceProvider(), signaler, processor);
    }

    private static IDistributedLockProvider CreateLockProvider()
    {
        var handle = Substitute.For<IDistributedSynchronizationHandle>();
        var distributedLock = Substitute.For<IDistributedLock>();
        distributedLock.TryAcquireAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(_ => ValueTask.FromResult<IDistributedSynchronizationHandle?>(handle));
        var lockProvider = Substitute.For<IDistributedLockProvider>();
        lockProvider.CreateLock(Arg.Any<string>()).Returns(distributedLock);
        return lockProvider;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(10);
        }
    }

    private sealed class CountingProcessor : IBookmarkQueueProcessor
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task ProcessAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.CompletedTask;
        }
    }
}
