namespace Claims.Infrastructure.Persistence;

/// <summary>The id that ties a request, its database rows and its messages together.</summary>
public interface ICorrelationContext
{
    string? CorrelationId { get; }
}

/// <summary>Holds the correlation id for the current asynchronous flow.</summary>
public sealed class AsyncLocalCorrelationContext : ICorrelationContext
{
    private static readonly AsyncLocal<string?> Current = new();

    public string? CorrelationId => Current.Value;

    public static void Set(string? correlationId) => Current.Value = correlationId;
}
