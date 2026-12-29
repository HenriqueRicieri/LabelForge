using System.Text.Json.Nodes;

namespace LabelForge.Ai.Bridge;

/// <summary>Bounded replay cache for retried apply_ops calls. Only successful responses
/// are kept, so a failed request can be corrected and tried again.</summary>
public sealed class IdempotencyCache
{
    private readonly int _capacity;
    private readonly object _gate = new();
    private sealed record Entry(JsonObject? Request, AiBridgeResponse Response);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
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

    public AiBridgeResponse Run(string key, Func<AiBridgeResponse> create) => Run(key, null, create);

    public AiBridgeResponse Run(string key, JsonObject? request, Func<AiBridgeResponse> create)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(create);
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out Entry? existing))
            {
                if (!JsonNode.DeepEquals(request, existing.Request))
                {
                    return AiBridgeResponse.Fail(
                        "This idempotency key already identifies a different edit. Read get_open_label and use a new key.",
                        "idempotency_conflict");
                }

                // The operator may since have undone the edit or opened another label.
                // An identical retry acknowledges the original edit only.
                JsonObject receipt = existing.Response.Result?.DeepClone().AsObject() ?? new();
                receipt["replayed"] = true;
                return existing.Response with { Result = receipt };
            }

            AiBridgeResponse response = create();
            if (!response.Ok)
            {
                return response;
            }

            _entries[key] = new Entry(request?.DeepClone().AsObject(), response);
            _order.Enqueue(key);
            while (_order.Count > _capacity)
            {
                _entries.Remove(_order.Dequeue());
            }

            return response;
        }
    }
}
