using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using GameMechanics.Map;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// Battle map stage 23's background download queue (review of #328): an ask the full queue drops isn't
/// blocked for the quiet time, and the worker doesn't run in its first caller's execution context.
/// </summary>
[TestClass]
public class PortraitDownloadQueueTests : TestBase
{
    private static readonly AsyncLocal<string?> Caller = new();

    private readonly ManualResetEventSlim _gate = new(false);
    private readonly SemaphoreSlim _entered = new(0);
    private readonly ConcurrentQueue<string?> _contexts = new();
    private int _stores;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        // Each download's store: counted, with the execution context it runs in, held at the gate
        services.AddScoped(sp =>
        {
            _contexts.Enqueue(Caller.Value);
            Interlocked.Increment(ref _stores);
            _entered.Release();
            _gate.Wait(TimeSpan.FromSeconds(30));
            return ActivatorUtilities.CreateInstance<PortraitStore>(sp);
        });
    }

    private static string Url(int i) => $"https://img.example/{i}.png";

    private async Task WaitForStoresAsync(int count)
    {
        var clock = Stopwatch.StartNew();
        while (Volatile.Read(ref _stores) < count && clock.Elapsed < TimeSpan.FromSeconds(20))
            await Task.Delay(20);
        Assert.AreEqual(count, Volatile.Read(ref _stores));
    }

    [TestMethod]
    public async Task Request_FullQueueDropsAnAsk_AskedAgainLater()
    {
        InitServices(seedData: false);
        using var queue = new PortraitDownloadQueue(Services!.GetRequiredService<IServiceScopeFactory>());
        queue.Request(1, Url(1));
        Assert.IsTrue(await _entered.WaitAsync(TimeSpan.FromSeconds(10)), "the worker took the first");
        // The worker is held: 256 fill the queue, the next is dropped
        for (var i = 2; i <= 257; i++)
            queue.Request(i, Url(i));
        queue.Request(258, Url(258));

        _gate.Set();
        await WaitForStoresAsync(257);
        queue.Request(258, Url(258));

        await WaitForStoresAsync(258);
    }

    [TestMethod]
    public async Task Request_SaveSetsThePortraitBackWithinTheQuietTime_AskedAgain()
    {
        // Review of #328: a portrait set back to a URL asked for a moment ago is asked for again (its row
        // and copy follow it); a view's repeated ask is still held back
        InitServices(seedData: false);
        _gate.Set();
        using var queue = new PortraitDownloadQueue(Services!.GetRequiredService<IServiceScopeFactory>());
        queue.Request(1, Url(1));
        await WaitForStoresAsync(1);
        queue.Request(1, Url(2), portraitChanged: true);
        await WaitForStoresAsync(2);

        queue.Request(1, Url(1));
        await Task.Delay(200);
        Assert.AreEqual(2, Volatile.Read(ref _stores), "a view's ask within the quiet time: held back");
        queue.Request(1, Url(1), portraitChanged: true);

        await WaitForStoresAsync(3);
    }

    [TestMethod]
    public async Task Request_WorkerStarted_NotInTheCallersExecutionContext()
    {
        InitServices(seedData: false);
        _gate.Set();
        using var queue = new PortraitDownloadQueue(Services!.GetRequiredService<IServiceScopeFactory>());
        Caller.Value = "a circuit's user";

        queue.Request(1, Url(1));

        await WaitForStoresAsync(1);
        Assert.IsTrue(_contexts.TryDequeue(out var seen));
        Assert.IsNull(seen, "the worker didn't capture the first caller's context");
        Caller.Value = null;
    }
}
