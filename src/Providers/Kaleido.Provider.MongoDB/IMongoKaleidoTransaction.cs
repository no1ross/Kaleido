using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

/// <summary>The MongoDB session of the current Process transition, available to a consumer-owned outbox on the same database.</summary>
/// <remarks>State and event writes are atomic only when they join this session on the same replica-set database.</remarks>
public interface IMongoKaleidoTransaction
{
    /// <summary>The session of the active transition in this scope, or null outside one.</summary>
    IClientSessionHandle? Current { get; }
}
