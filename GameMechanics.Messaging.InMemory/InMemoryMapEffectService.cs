using System.Reactive.Linq;
using Microsoft.Extensions.Logging;

namespace GameMechanics.Messaging.InMemory;

/// <summary>
/// In-memory implementation of <see cref="IMapEffectService"/>: one stream of map effects, filtered
/// per table (as <see cref="InMemoryMapUpdateService"/> does with map updates).
/// </summary>
public sealed class InMemoryMapEffectService : IMapEffectService, IDisposable
{
    private readonly SerialSubject<MapEffectMessage> _effects;
    private readonly ILogger<InMemoryMapEffectService> _logger;

    public InMemoryMapEffectService(ILogger<InMemoryMapEffectService> logger)
    {
        _logger = logger;
        // Its own queue: map effects are their own stream, apart from the bus
        _effects = new(new DeliveryQueue(logger));
    }

    public void Publish(MapEffectMessage message) => _effects.OnNext(message);

    public IDisposable Subscribe(Guid tableId, Action<MapEffectMessage> onMessage) =>
        _effects.AsObservable().Where(m => m.TableId == tableId).Subscribe(m =>
        {
            // A subscriber's failure would reach the publisher (an exchange already resolved) and
            // keep the effect from the subscribers after it
            try
            {
                onMessage(m);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A map effect subscriber failed for table {TableId}", tableId);
            }
        });

    public void Dispose() => _effects.Dispose();
}
