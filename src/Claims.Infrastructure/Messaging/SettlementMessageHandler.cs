using System.Text.Json;
using Claims.Application;
using Claims.Application.Messaging;
using Claims.Application.Settlements;
using Claims.Domain;
using Claims.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Claims.Infrastructure.Messaging;

public enum HandlingResult
{
    Processed,
    Duplicate,

    /// <summary>The message can never succeed, so it goes straight to the dead-letter queue.</summary>
    Poison,
}

/// <summary>
/// Handles one settlement-requested message. The inbox row commits in the same transaction as the claim, so a
/// message is either fully handled or not handled at all. Any other exception means "try again later".
/// </summary>
public sealed class SettlementMessageHandler(ClaimsDbContext db, ProcessSettlement processSettlement, TimeProvider clock)
{
    public const string Consumer = "settlement";

    public async Task<HandlingResult> HandleAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        MessageEnvelope<SettlementRequestedV1> message;
        try
        {
            message = MessageSerializer.Read<SettlementRequestedV1>(body.Span);
        }
        catch (JsonException)
        {
            return HandlingResult.Poison;
        }

        AsyncLocalCorrelationContext.Set(message.CorrelationId);
        if (await db.Inbox.AnyAsync(m => m.MessageId == message.Id && m.Consumer == Consumer, cancellationToken))
        {
            return HandlingResult.Duplicate;
        }

        db.Inbox.Add(new InboxMessage { MessageId = message.Id, Consumer = Consumer, ProcessedAt = clock.GetUtcNow() });
        try
        {
            await processSettlement.ExecuteAsync(message.Data.ClaimId, message.Data.SettlementId, cancellationToken);
        }
        catch (Exception exception) when (exception is DomainException or ClaimNotFoundException)
        {
            return HandlingResult.Poison;
        }

        // Saves the inbox row when the use case had nothing left to do. Otherwise this is a no-op.
        await db.SaveChangesAsync(cancellationToken);
        return HandlingResult.Processed;
    }
}
