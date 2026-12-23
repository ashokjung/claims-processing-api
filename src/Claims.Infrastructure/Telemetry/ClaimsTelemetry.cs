using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Claims.Infrastructure.Telemetry;

/// <summary>Custom spans and metrics. Labels are low cardinality and never contain ids or personal data.</summary>
public sealed class ClaimsTelemetry : IDisposable
{
    public const string Name = "Claims.Processing";

    private readonly Meter _meter;
    private readonly Counter<long> _events;
    private readonly Counter<long> _published;
    private readonly Counter<long> _consumed;
    private readonly Counter<long> _throttled;
    private Backlog? _backlog;

    public ClaimsTelemetry(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(Name);
        _events = _meter.CreateCounter<long>("claims.domain_events", description: "Domain events saved to the outbox.");
        _published = _meter.CreateCounter<long>("claims.outbox.published", description: "Outbox publish attempts by result.");
        _consumed = _meter.CreateCounter<long>("claims.messages.consumed", description: "Consumed messages by result.");
        _throttled = _meter.CreateCounter<long>("claims.requests.throttled", description: "Requests refused by the rate limiter.");

        // Reported only by processes that publish the outbox. API-only pods stay silent, so an alert on a missing
        // series really means that no worker is running.
        _meter.CreateObservableGauge("claims.outbox.pending", () => Measure(b => b.Pending), description: "Messages waiting in the outbox.");
        _meter.CreateObservableGauge("claims.outbox.oldest_age", () => Measure(b => b.Oldest.TotalSeconds), unit: "s", description: "Age of the oldest waiting message.");
    }

    public static ActivitySource ActivitySource { get; } = new(Name);

    public void EventSaved(string type) => _events.Add(1, new KeyValuePair<string, object?>("event", type));

    public void Published(bool succeeded) => _published.Add(1, new KeyValuePair<string, object?>("result", succeeded ? "ok" : "failed"));

    public void Consumed(string result) => _consumed.Add(1, new KeyValuePair<string, object?>("result", result));

    public void Throttled() => _throttled.Add(1);

    public void OutboxBacklog(long pending, TimeSpan oldest) => Volatile.Write(ref _backlog, new Backlog(pending, oldest));

    public void Dispose() => _meter.Dispose();

    private Measurement<T>[] Measure<T>(Func<Backlog, T> read)
        where T : struct => Volatile.Read(ref _backlog) is { } backlog ? [new Measurement<T>(read(backlog))] : [];

    private sealed record Backlog(long Pending, TimeSpan Oldest);
}
