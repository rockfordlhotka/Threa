using System.Reactive.Linq;
using Microsoft.Extensions.Logging;

namespace GameMechanics.Messaging.InMemory;

/// <summary>
/// In-memory implementation of <see cref="IMapUpdateService"/>: the map updates go through the
/// shared <see cref="InMemoryMessageBus"/>, filtered per table.
/// </summary>
public class InMemoryMapUpdateService : IMapUpdateService
{
    private readonly InMemoryMessageBus _bus;
    private readonly ILogger<InMemoryMapUpdateService> _logger;

    public InMemoryMapUpdateService(InMemoryMessageBus bus, ILogger<InMemoryMapUpdateService> logger)
    {
        _bus = bus;
        _logger = logger;
    }

    public void Publish(MapUpdateMessage message) => _bus.PublishMapUpdate(message);

    public IDisposable Subscribe(Guid tableId, Action<MapUpdateMessage> onMessage) =>
        _bus.MapUpdates.Where(m => m.TableId == tableId).Subscribe(m =>
        {
            // A subscriber's failure would reach the publisher (a command whose change is already
            // stored) and keep the update from the subscribers after it
            try
            {
                onMessage(m);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A map update subscriber failed for table {TableId}", tableId);
            }
        });
}
