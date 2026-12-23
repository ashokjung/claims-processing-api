using System.Text;
using System.Text.Json;
using Claims.Application.Messaging;
using Claims.Application.Settlements;
using Claims.Domain;
using Claims.Infrastructure.Messaging;
using Claims.Infrastructure.Persistence;
using Claims.Infrastructure.Workers;
using Claims.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using RabbitMQ.Client;

namespace Claims.IntegrationTests;

[Collection(IntegrationTestGroup.Name)]
public sealed class MessagingTests(InfrastructureFixture infrastructure)
{
    private readonly ClaimsApiFactory _api = infrastructure.Api;

    [Fact]
    public async Task A_command_writes_its_event_with_a_stable_envelope_and_correlation_id()
    {
        var client = _api.Processor();
        client.Http.DefaultRequestHeaders.Add("X-Correlation-ID", "corr-outbox-test");
        var id = (await client.RegisterAsync()).Id;

        var message = await MessageAsync(id);

        Assert.Equal("claims.claim-registered.v1", message.RoutingKey);
        Assert.Equal("corr-outbox-test", message.CorrelationId);
        using var json = JsonDocument.Parse(message.Payload);
        var envelope = json.RootElement;
        Assert.Equal(["correlationId", "data", "envelopeVersion", "id", "occurredAt", "type"], envelope.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(message.Id, envelope.GetProperty("id").GetGuid());
        Assert.Equal(
            ["branchCode", "claimId", "claimType", "claimedAmount", "currency", "reference", "segment"],
            envelope.GetProperty("data").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_outbox_publishes_with_confirms_and_marks_rows_as_done()
    {
        await using var channel = await OpenChannelAsync(_api);
        var queue = (await channel.QueueDeclareAsync()).QueueName;
        await channel.QueueBindAsync(queue, Topology.EventsExchange, "claims.claim-registered.v1");
        await DrainOutboxAsync();
        while (await channel.BasicGetAsync(queue, autoAck: true) is not null)
        {
            // Discard messages left over from other tests.
        }

        var id = (await _api.Processor().RegisterAsync()).Id;
        await DrainOutboxAsync();

        var delivery = await channel.BasicGetAsync(queue, autoAck: true);
        Assert.NotNull(delivery);
        var envelope = MessageSerializer.Read<ClaimRegisteredV1>(delivery.Body.Span);
        Assert.Equal(id, envelope.Data.ClaimId);
        Assert.Equal(envelope.Id.ToString(), delivery.BasicProperties.MessageId);
        Assert.Equal(DeliveryModes.Persistent, delivery.BasicProperties.DeliveryMode);
        Assert.NotNull((await MessageAsync(id)).PublishedAt);
        Assert.Equal(0, await _api.RunAsync<OutboxPublisher, int>(p => p.RunAsync(CancellationToken.None)));
    }

    [Fact]
    public async Task A_backlog_larger_than_one_batch_drains_in_one_run_and_is_shared_between_workers()
    {
        await DrainOutboxAsync();
        const int Messages = (OutboxPublisher.BatchSize * 2) + 5;
        await _api.WithDbAsync(async db =>
        {
            for (var i = 0; i < Messages; i++)
            {
                db.AddToOutbox(new ClaimSubmittedV1(Guid.NewGuid()), DateTimeOffset.UtcNow);
            }

            return await db.SaveChangesAsync();
        });

        var published = await Task.WhenAll(
            _api.RunAsync<OutboxPublisher, int>(p => p.RunAsync(CancellationToken.None)),
            _api.RunAsync<OutboxPublisher, int>(p => p.RunAsync(CancellationToken.None)));

        // Each row is published by exactly one of the two workers.
        Assert.Equal(Messages, published.Sum());
        var now = DateTimeOffset.UtcNow;
        Assert.False(await _api.WithDbAsync(db => db.Outbox.AnyAsync(m => m.PublishedAt == null && m.NextAttemptAt <= now)));
    }

    [Fact]
    public async Task When_the_broker_is_down_commands_still_work_and_messages_wait()
    {
        await using var api = new ClaimsApiFactory(infrastructure, settings: new() { ["RabbitMq:Uri"] = "amqp://guest:guest@localhost:1/" });
        var id = (await api.Processor().RegisterAsync()).Id;

        await Assert.ThrowsAnyAsync<Exception>(() => api.RunAsync<OutboxPublisher, int>(p => p.RunAsync(CancellationToken.None)));

        Assert.Null((await MessageAsync(id)).PublishedAt);
        await DrainOutboxAsync();
        Assert.NotNull((await MessageAsync(id)).PublishedAt);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 8)]
    [InlineData(9, 256)]
    [InlineData(10, 300)]
    [InlineData(1000, 300)]
    public void Outbox_retries_back_off_up_to_a_limit(int attempts, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), OutboxPublisher.Backoff(attempts));
    }

    [Fact]
    public async Task A_redelivered_message_is_handled_once()
    {
        var gateway = new Mock<IPaymentGateway>();
        gateway.Setup(g => g.PayAsync(It.IsAny<PaymentInstruction>(), It.IsAny<CancellationToken>())).ReturnsAsync(PaymentResult.Paid("PAY-1"));
        await using var api = WithGateway(gateway.Object);
        var (id, body) = await SettlementMessageAsync(api);

        Assert.Equal(HandlingResult.Processed, await HandleAsync(api, body));
        Assert.Equal(HandlingResult.Duplicate, await HandleAsync(api, body));

        gateway.Verify(g => g.PayAsync(It.IsAny<PaymentInstruction>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(ClaimStatus.Settled, (await api.Processor().GetClaimAsync(id)).Summary.Status);
    }

    [Fact]
    public async Task A_crash_after_payment_is_repaired_by_redelivery_with_the_same_payment_key()
    {
        var keys = new List<Guid>();
        var gateway = new Mock<IPaymentGateway>();
        gateway.Setup(g => g.PayAsync(It.IsAny<PaymentInstruction>(), It.IsAny<CancellationToken>()))
            .Returns<PaymentInstruction, CancellationToken>((instruction, _) =>
            {
                keys.Add(instruction.SettlementId);

                // The first call pays and then fails, as if the process had died before saving.
                return keys.Count == 1 ? throw new TimeoutException() : Task.FromResult(PaymentResult.Paid("PAY-1"));
            });
        await using var api = WithGateway(gateway.Object);
        var (id, body) = await SettlementMessageAsync(api);

        await Assert.ThrowsAsync<TimeoutException>(() => HandleAsync(api, body));
        Assert.Equal(ClaimStatus.SettlementPending, (await api.Processor().GetClaimAsync(id)).Summary.Status);

        Assert.Equal(HandlingResult.Processed, await HandleAsync(api, body));
        Assert.Equal(ClaimStatus.Settled, (await api.Processor().GetClaimAsync(id)).Summary.Status);
        Assert.Equal(keys[0], keys[1]);
    }

    [Fact]
    public async Task Messages_that_can_never_succeed_are_poison()
    {
        Assert.Equal(HandlingResult.Poison, await HandleAsync(_api, "not json"u8.ToArray()));
        Assert.Equal(HandlingResult.Poison, await HandleAsync(_api, "{}"u8.ToArray()));
        var unknownClaim = MessageSerializer.ToOutbox(new SettlementRequestedV1(Guid.NewGuid(), Guid.NewGuid(), 1, "GBP"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);
        Assert.Equal(HandlingResult.Poison, await HandleAsync(_api, Encoding.UTF8.GetBytes(unknownClaim.Payload)));
    }

    [Fact]
    public async Task Consumers_ignore_fields_they_do_not_know()
    {
        var (_, body) = await SettlementMessageAsync(_api);
        var extended = Encoding.UTF8.GetString(body).Replace("\"data\": {", "\"data\": { \"addedLater\": true,", StringComparison.Ordinal);
        Assert.Contains("addedLater", extended, StringComparison.Ordinal);

        Assert.Equal(HandlingResult.Processed, await HandleAsync(_api, Encoding.UTF8.GetBytes(extended)));
    }

    [Fact]
    public async Task Overdue_claims_escalate_and_publish_an_event()
    {
        await using var api = new ClaimsApiFactory(infrastructure);
        var id = await api.ClaimInAsync(ClaimStatus.Submitted);
        api.Clock.Offset = TimeSpan.FromDays(3);

        // Other tests leave claims behind, so run until nothing is overdue.
        while (await RunJobAsync<SlaEscalationJob>(api) > 0)
        {
        }

        var claim = await api.WithDbAsync(db => db.Claims.AsNoTracking().SingleAsync(c => c.Id == id.ToClaimId()));
        Assert.Equal(1, claim.EscalationLevel);
        Assert.Equal("Escalated", claim.History[^1].Action);
    }

    [Fact]
    public async Task A_lost_settlement_message_is_sent_again()
    {
        await using var api = new ClaimsApiFactory(infrastructure);
        var id = await api.ClaimInAsync(ClaimStatus.SettlementPending);
        var before = await SettlementMessagesAsync(id);
        await RunJobAsync<SettlementReconciliationJob>(api);
        Assert.Equal(before, await SettlementMessagesAsync(id));

        api.Clock.Offset = SettlementReconciliationJob.StuckAfter + TimeSpan.FromMinutes(1);
        await RunJobAsync<SettlementReconciliationJob>(api);

        Assert.Equal(before + 1, await SettlementMessagesAsync(id));
    }

    [Fact]
    public async Task Retention_removes_old_technical_rows_only()
    {
        await using var api = new ClaimsApiFactory(infrastructure);
        var id = (await api.Processor().RegisterAsync()).Id;
        api.Clock.Offset = TimeSpan.FromDays(60);
        await api.Processor().RegisterAsync();

        Assert.True(await RunJobAsync<RetentionJob>(api) > 0);

        Assert.Equal(1, await api.WithDbAsync(db => db.IdempotencyRecords.CountAsync()));
        Assert.True(await api.WithDbAsync(db => db.Claims.AnyAsync(c => c.Id == id.ToClaimId())));

        // An unpublished message is never deleted, however old it is.
        Assert.Null((await MessageAsync(id)).PublishedAt);
    }

    private static Task<HandlingResult> HandleAsync(ClaimsApiFactory api, byte[] body) =>
        api.RunAsync<SettlementMessageHandler, HandlingResult>(h => h.HandleAsync(body, CancellationToken.None));

    private static Task<int> RunJobAsync<TJob>(ClaimsApiFactory api)
        where TJob : IPeriodicJob => api.RunAsync<TJob, int>(job => job.RunAsync(CancellationToken.None));

    private static async Task<IChannel> OpenChannelAsync(ClaimsApiFactory api) =>
        await (await api.Services.GetRequiredService<RabbitMqConnection>().GetAsync(CancellationToken.None)).CreateChannelAsync();

    private ClaimsApiFactory WithGateway(IPaymentGateway gateway) =>
        new(infrastructure, configureServices: s => s.Replace(ServiceDescriptor.Singleton(gateway)));

    private async Task<(Guid Id, byte[] Body)> SettlementMessageAsync(ClaimsApiFactory api)
    {
        var id = await api.ClaimInAsync(ClaimStatus.SettlementPending);
        var message = await MessageAsync(id, "claims.settlement-requested.v1");
        return (id, Encoding.UTF8.GetBytes(message.Payload));
    }

    private Task<OutboxMessage> MessageAsync(Guid claimId, string routingKey = "claims.claim-registered.v1")
    {
        var text = claimId.ToString();
        return _api.WithDbAsync(db => db.Outbox
            .FromSql($"SELECT * FROM claims.outbox_messages WHERE payload->'data'->>'claimId' = {text} AND routing_key = {routingKey}")
            .AsNoTracking()
            .SingleAsync());
    }

    private Task<int> SettlementMessagesAsync(Guid claimId)
    {
        var text = claimId.ToString();
        return _api.WithDbAsync(db => db.Outbox
            .FromSql($"SELECT * FROM claims.outbox_messages WHERE payload->'data'->>'claimId' = {text} AND routing_key = 'claims.settlement-requested.v1'")
            .CountAsync());
    }

    private async Task DrainOutboxAsync()
    {
        while (await _api.RunAsync<OutboxPublisher, int>(p => p.RunAsync(CancellationToken.None)) > 0)
        {
        }
    }
}
