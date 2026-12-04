using System.Threading.Channels;
using Serilog;

namespace Beacon.Core.Services;

public sealed class WebhookDeliveryQueue {
    private readonly Channel<WebhookDeliveryMessage> _channel =
        Channel.CreateBounded<WebhookDeliveryMessage>(new BoundedChannelOptions(1000)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        }, dropped => Log.Warning("Webhook delivery queue full; bucket {Bucket} delivery deferred to next startup", dropped.Bucket));

    /// <summary>Process-local cutoff: pending rows created earlier belong to a previous run.</summary>
    public DateTime CreatedAt { get; } = DateTime.UtcNow;

    public ValueTask EnqueueAsync(WebhookDeliveryMessage message, CancellationToken cancellationToken = default)
    {
        return _channel.Writer.WriteAsync(message, cancellationToken);
    }

    public IAsyncEnumerable<WebhookDeliveryMessage> DequeueAllAsync(CancellationToken cancellationToken)
    {
        return _channel.Reader.ReadAllAsync(cancellationToken);
    }
}
