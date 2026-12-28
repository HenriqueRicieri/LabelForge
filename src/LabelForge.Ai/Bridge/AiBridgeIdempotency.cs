using System.Text.Json.Nodes;

namespace LabelForge.Ai.Bridge;

/// <summary>Bounded replay cache for retried apply_ops calls. Only successful responses
/// are kept, so a failed request can be corrected and tried again.</summary>
public sealed class IdempotencyCache
{
    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly Dictionary<string, AiBridgeResponse> _entries = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public IdempotencyCache(int capacity = 128) => _capacity = Math.Max(1, capacity);

    public static string? KeyFor(string method, JsonObject? parameters)
    {
        if (!string.Equals(method, "apply_ops", StringComparison.Ordinal)) return null;
        if (parameters?["idempotency_key"] is not JsonValue value ||
            !value.TryGetValue(out string? key) ||
            string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        return method + ":" + key.Trim();
    }

    public AiBridgeResponse Run(string key, Func<AiBridgeResponse> create)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(create);
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out AiBridgeResponse? existing))
            {
                return existing;
            }

            AiBridgeResponse response = create();
            if (!response.Ok)
            {
                return response;
            }

            _entries[key] = response;
            _order.Enqueue(key);
            while (_order.Count > _capacity)
            {
                _entries.Remove(_order.Dequeue());
            }

            return response;
        }
    }
}
