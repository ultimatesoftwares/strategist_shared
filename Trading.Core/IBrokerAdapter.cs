namespace Trading.Core;

/// <summary>
/// The seam where real broker SDKs plug in (MetaTrader,
/// cTrader, Binance, etc.). One adapter per broker; the host wires adapter
/// events into the engine and routes engine commands back out.
///
/// Implementations raise <see cref="MarketData"/> and <see cref="Execution"/>
/// on whatever thread the SDK uses — the host is responsible for marshalling
/// onto the engine thread.
/// </summary>
public interface IBrokerAdapter : IDisposable
{
    string Name { get; }

    event Action<BookUpdate>? MarketData;
    event Action<ExecutionReport>? Execution;

    Task ConnectAsync(CancellationToken ct = default);

    /// <summary>Subscribe the broker's feed for a symbol, mapping it to the engine's id.</summary>
    Task SubscribeAsync(string brokerSymbol, uint engineSymbolId, CancellationToken ct = default);

    void PlaceOrder(OrderCommand.Place order);
    void CancelOrder(OrderCommand.Cancel cancel);
}

/// <summary>Atomic bid/ask snapshots for tick-driven strategies.</summary>
public interface IQuoteTickSource
{
    bool SupportsQuoteTicks { get; }
    event Action<QuoteTick>? QuoteTick;
}

/// <summary>Marks an adapter whose execution reports are synthetic, not broker responses.</summary>
public interface ISyntheticExecutionSource { }

/// <summary>Broker routing that verifies the engine's position against broker truth.</summary>
public interface IPositionAwareBroker
{
    void PlaceOrder(OrderCommand.Place order, long expectedPosition);
}

/// <summary>Notifies an adapter after an execution has been applied to the engine.</summary>
public interface IExecutionAppliedObserver
{
    void OnExecutionApplied(in ExecutionReport report);
}

/// <summary>
/// Optional broker capability: closed OHLC bars for subscribed symbols
/// (feeding bar-driven strategies, e.g. <see cref="StrategyKind.Ml"/>).
/// Adapters without a native bar feed can aggregate bars from their tick
/// stream. Raised on whatever thread the SDK uses — the host marshals onto
/// the engine thread.
/// </summary>
public interface IBarSource
{
    event Action<Bar>? Bars;
}

/// <summary>
/// Optional broker capability: recent closed bars from the venue's own
/// history, used to warm bar-driven strategies at startup instead of
/// waiting for live bars to accumulate.
/// </summary>
public interface IBarHistorySource
{
    /// <summary>Interval (in ms) of the bars <see cref="RecentBarsAsync"/>
    /// serves — the adapter's live bar interval.</summary>
    long BarIntervalMs { get; }

    /// <summary>Up to <paramref name="count"/> most recent closed bars at the
    /// adapter's live bar interval, oldest first, in engine fixed point.</summary>
    Task<IReadOnlyList<Bar>> RecentBarsAsync(
        string brokerSymbol, uint engineSymbolId, int count, CancellationToken ct = default);
}

/// <summary>
/// Optional broker capability: the human-readable refusal behind a rejected
/// order. The FFI-blittable <see cref="ExecutionReport"/> cannot carry a
/// string, so adapters stash the reason here immediately before raising the
/// Rejected report; because <see cref="IBrokerAdapter.Execution"/> handlers
/// run inline on the raising thread, a consumer reading the reason from
/// inside its handler always observes it.
/// </summary>
public interface IRejectReasonSource
{
    /// <summary>The stashed reason for an order's rejection; null when the
    /// broker gave none. Non-consuming: the OMS (status plane) and the
    /// durable order log both read it off the same Rejected report.</summary>
    string? RejectReasonFor(ulong orderId);
}

/// <summary>
/// Backing store for <see cref="IRejectReasonSource"/>. Bounded: rejects are
/// rare, and reads do not consume (several consumers observe the same
/// reason), so the buffer resets rather than grow for the life of the
/// session.
/// </summary>
public sealed class RejectReasonBuffer : IRejectReasonSource
{
    private const int MaxEntries = 1024;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, string> _reasons = new();

    public void Put(ulong orderId, string reason)
    {
        if (_reasons.Count >= MaxEntries)
            _reasons.Clear();
        _reasons[orderId] = reason;
    }

    public string? RejectReasonFor(ulong orderId) =>
        _reasons.TryGetValue(orderId, out var reason) ? reason : null;
}
