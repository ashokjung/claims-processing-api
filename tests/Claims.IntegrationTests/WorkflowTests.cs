using System.Net;
using Claims.Application.Settlements;
using Claims.Domain;
using Claims.Infrastructure.Messaging;
using Claims.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using RabbitMQ.Client;

namespace Claims.IntegrationTests;

/// <summary>End to end with the real background workers: HTTP, database, outbox, RabbitMQ, consumer and back.</summary>
[Collection(IntegrationTestGroup.Name)]
public sealed class WorkflowTests(InfrastructureFixture infrastructure)
{
    [Fact]
    public async Task A_claim_travels_from_registration_to_recovery()
    {
        await using var api = new ClaimsApiFactory(infrastructure, workers: true);
        var id = await api.ClaimInAsync(ClaimStatus.SettlementPending);
        var processor = api.Processor();

        var settled = await WaitForStatusAsync(processor, id, ClaimStatus.Settled);
        await processor.CommandAsync($"/api/v1/claims/{id}/recoveries", new { amount = new { amount = 100, currency = "GBP" }, source = "Merchant", reference = "CHB-1" });

        var settlement = Assert.Single(settled.Settlements);
        Assert.Equal($"SIM-{settlement.Id:N}", settlement.PaymentReference);
        Assert.Equal(100m, (await processor.GetClaimAsync(id)).RecoveredAmount.Amount);
    }

    [Fact]
    public async Task A_declined_payment_returns_to_approved_with_the_reason()
    {
        await using var api = new ClaimsApiFactory(infrastructure, workers: true);
        var id = await api.ClaimInAsync(ClaimStatus.SettlementPending, ApiClient.NewClaim(account: "GB00EXMP00000000009999"));

        var claim = await WaitForStatusAsync(api.Processor(), id, ClaimStatus.Approved);

        Assert.Equal(SettlementStatus.Failed, Assert.Single(claim.Settlements).Status);
        Assert.Equal("The simulated bank declined the account.", claim.Settlements[0].FailureReason);
    }

    [Fact]
    public async Task A_payment_system_that_recovers_is_retried_until_it_works()
    {
        var calls = 0;
        var gateway = new Mock<IPaymentGateway>();
        gateway.Setup(g => g.PayAsync(It.IsAny<PaymentInstruction>(), It.IsAny<CancellationToken>()))
            .Returns(() => Interlocked.Increment(ref calls) < 3 ? throw new HttpRequestException("Payment system is down") : Task.FromResult(PaymentResult.Paid("PAY-3")));
        await using var api = WithGateway(gateway.Object);
        var id = await api.ClaimInAsync(ClaimStatus.SettlementPending);

        var claim = await WaitForStatusAsync(api.Processor(), id, ClaimStatus.Settled);

        Assert.Equal(3, calls);
        Assert.Equal("PAY-3", claim.Settlements[0].PaymentReference);
    }

    [Fact]
    public async Task A_payment_system_that_stays_down_ends_in_the_dead_letter_queue()
    {
        var gateway = new Mock<IPaymentGateway>();
        gateway.Setup(g => g.PayAsync(It.IsAny<PaymentInstruction>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("Payment system is down"));
        await using var api = WithGateway(gateway.Object);
        _ = api.Services;
        var broker = await api.Services.GetRequiredService<RabbitMqConnection>().GetAsync(CancellationToken.None);
        await using var channel = await broker.CreateChannelAsync();
        await channel.QueuePurgeAsync(Topology.SettlementDeadLetterQueue);

        var id = await api.ClaimInAsync(ClaimStatus.SettlementPending);

        BasicGetResult? dead = null;
        await WaitAsync(async () => (dead = await channel.BasicGetAsync(Topology.SettlementDeadLetterQueue, autoAck: true)) is not null);
        Assert.Contains(id.ToString(), System.Text.Encoding.UTF8.GetString(dead!.Body.Span), StringComparison.Ordinal);
        Assert.Equal(ClaimStatus.SettlementPending, (await api.Processor().GetClaimAsync(id)).Summary.Status);

        // One first try plus one for each of the two configured delays.
        gateway.Verify(g => g.PayAsync(It.IsAny<PaymentInstruction>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task A_disputed_rejection_can_be_overturned_through_the_api()
    {
        var api = infrastructure.Api;
        var id = await api.ClaimInAsync(ClaimStatus.Rejected);

        await api.Processor().CommandAsync($"/api/v1/claims/{id}/dispute", new { reason = "The signature is not mine." });
        using var sameInvestigator = await api.As("investigator-1", "INVESTIGATOR").PostAsync($"/api/v1/claims/{id}/investigate", new { });
        await sameInvestigator.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "investigation.independent_review");

        await api.As("admin-1", "CLAIMS_ADMIN").CommandAsync($"/api/v1/claims/{id}/investigate", new { investigatorId = "investigator-2" });
        await api.As("investigator-2", "INVESTIGATOR").CommandAsync($"/api/v1/claims/{id}/investigation/complete", new { findings = "Forged.", recommendation = "Approve" });
        var result = await api.As("approver-2", "APPROVER").CommandAsync($"/api/v1/claims/{id}/approve", Journey.Approval(250));

        Assert.Equal(ClaimStatus.Approved, result.Status);
    }

    private static async Task<Claims.API.Contracts.V1.ClaimResponse> WaitForStatusAsync(ApiClient client, Guid id, ClaimStatus status)
    {
        Claims.API.Contracts.V1.ClaimResponse? claim = null;
        await WaitAsync(async () => (claim = await client.GetClaimAsync(id)).Summary.Status == status);
        return claim!;
    }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The expected state was not reached within 30 seconds.");
            await Task.Delay(100);
        }
    }

    private ClaimsApiFactory WithGateway(IPaymentGateway gateway) =>
        new(infrastructure, workers: true, configureServices: s => s.Replace(ServiceDescriptor.Singleton(gateway)));
}
