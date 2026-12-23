using Claims.Application;
using Claims.Application.Commands;
using Claims.Application.Security;
using Claims.Application.Settlements;
using Claims.Domain;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using static Claims.UnitTests.TestData;

namespace Claims.UnitTests;

public sealed class UseCaseTests
{
    private static readonly RegisterClaimCommand Registration = new(
        "ldn01", ClaimType.CardDispute, CustomerSegment.Consumer, "CUST-1", "Asha Example", "asha@example.com", "12345678", "txn-9", 100m, new DateOnly(2026, 3, 1), 100m, "GBP", "Test");

    private readonly Mock<IClaimRepository> _repository = new(MockBehavior.Strict);
    private readonly Mock<IPaymentGateway> _gateway = new(MockBehavior.Strict);

    [Fact]
    public async Task Registering_saves_a_draft_for_the_callers_branch()
    {
        Claim? added = null;
        _repository.Setup(r => r.HasOpenClaimForTransactionAsync("TXN-9", It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _repository.Setup(r => r.Add(It.IsAny<Claim>())).Callback<Claim>(c => added = c);
        _repository.Setup(r => r.SaveAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var result = await Register(User(Processor, Roles.Processor)).ExecuteAsync(Registration, CancellationToken.None);

        Assert.NotNull(added);
        Assert.Equal(added.Id.Value, result.Id);
        Assert.Equal("LDN01", added.BranchCode);
        Assert.Equal(Processor, added.CreatedBy);
        _repository.Verify(r => r.SaveAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Registering_for_another_branch_is_refused_unless_the_caller_is_an_administrator()
    {
        var command = Registration with { BranchCode = "NYC01" };
        await Assert.ThrowsAsync<AccessDeniedException>(() => Register(User(Processor, Roles.Processor)).ExecuteAsync(command, CancellationToken.None));

        _repository.Setup(r => r.HasOpenClaimForTransactionAsync("TXN-9", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        await Assert.ThrowsAsync<DuplicateClaimException>(() => Register(User("admin", Roles.Admin)).ExecuteAsync(command, CancellationToken.None));
    }

    [Fact]
    public async Task A_command_loads_through_the_callers_scope_and_saves_once()
    {
        var claim = InStatus(ClaimStatus.Validated);
        var actor = User(Processor, Roles.Processor);
        SetUpLoad(claim, actor);

        var result = await Commands(actor).SubmitAsync(claim.Id.Value, expectedRevision: claim.Revision, CancellationToken.None);

        Assert.Equal(ClaimStatus.Submitted, result.Status);
        _repository.Verify(r => r.GetForActorAsync(claim.Id.Value, actor, It.IsAny<CancellationToken>()), Times.Once);
        _repository.Verify(r => r.SaveAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_stale_revision_is_refused_before_anything_changes()
    {
        var claim = InStatus(ClaimStatus.Validated);
        var actor = User(Processor, Roles.Processor);
        SetUpLoad(claim, actor);

        await Assert.ThrowsAsync<StaleRevisionException>(() => Commands(actor).SubmitAsync(claim.Id.Value, claim.Revision - 1, CancellationToken.None));

        Assert.Equal(ClaimStatus.Validated, claim.Status);
        _repository.Verify(r => r.SaveAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Investigators_assign_themselves_and_only_administrators_assign_others()
    {
        var claim = InStatus(ClaimStatus.Submitted);
        var investigator = User(Investigator, Roles.Investigator);
        var admin = User("admin", Roles.Admin);
        SetUpLoad(claim, investigator);
        SetUpLoad(claim, admin);

        await Assert.ThrowsAsync<AccessDeniedException>(() => Commands(investigator).StartInvestigationAsync(claim.Id.Value, OtherInvestigator, null, CancellationToken.None));
        await Assert.ThrowsAsync<AccessDeniedException>(() => Commands(admin).StartInvestigationAsync(claim.Id.Value, null, null, CancellationToken.None));

        await Commands(admin).StartInvestigationAsync(claim.Id.Value, OtherInvestigator, null, CancellationToken.None);
        Assert.Equal(OtherInvestigator, claim.AssignedInvestigatorId);
    }

    [Fact]
    public async Task The_remaining_commands_reach_the_domain_with_the_callers_identity()
    {
        var claim = Draft(500m);
        var id = claim.Id.Value;
        ClaimCommands As(string user, string role)
        {
            var actor = User(user, role);
            SetUpLoad(claim, actor);
            return Commands(actor);
        }

        await As(Processor, Roles.Processor).AttachEvidenceAsync(id, new AttachEvidenceCommand("a.pdf", "application/pdf", 10, new string('a', 64), "k"), null, CancellationToken.None);
        await As(Processor, Roles.Processor).ValidateAsync(id, null, CancellationToken.None);
        await As(Processor, Roles.Processor).SubmitAsync(id, null, CancellationToken.None);
        await As(Investigator, Roles.Investigator).StartInvestigationAsync(id, null, null, CancellationToken.None);
        await As(Investigator, Roles.Investigator).CompleteInvestigationAsync(id, new CompleteInvestigationCommand("f", InvestigationRecommendation.Reject), null, CancellationToken.None);
        await As(Approver, Roles.Approver).RejectAsync(id, "no", null, CancellationToken.None);
        await As(Processor, Roles.Processor).DisputeAsync(id, "why", null, CancellationToken.None);
        await As(OtherInvestigator, Roles.Investigator).StartInvestigationAsync(id, null, null, CancellationToken.None);
        await As(OtherInvestigator, Roles.Investigator).CompleteInvestigationAsync(id, new CompleteInvestigationCommand("f", InvestigationRecommendation.Approve), null, CancellationToken.None);
        await As(OtherApprover, Roles.Approver).ApproveAsync(id, new ApproveClaimCommand(500, "GBP", "ok"), null, CancellationToken.None);
        await As(Settler, Roles.Processor).RequestSettlementAsync(id, null, CancellationToken.None);
        claim.ConfirmSettlement(claim.Settlements[0].Id, "PAY", Now);
        var result = await As(Settler, Roles.Processor).RecordRecoveryAsync(id, new RecordRecoveryCommand(5, "GBP", RecoverySource.Merchant, "R"), null, CancellationToken.None);

        Assert.Equal(ClaimStatus.Settled, result.Status);
        Assert.Equal(Settler, claim.Recoveries[0].RecordedBy);
    }

    [Fact]
    public async Task An_accepted_payment_settles_the_claim_and_uses_the_settlement_id_as_the_key()
    {
        var claim = InStatus(ClaimStatus.SettlementPending);
        var settlement = claim.Settlements[0];
        SetUpSystemLoad(claim);
        _gateway.Setup(g => g.PayAsync(It.Is<PaymentInstruction>(p => p.SettlementId == settlement.Id && p.Amount == Gbp(250)), It.IsAny<CancellationToken>())).ReturnsAsync(PaymentResult.Paid("PAY-7"));

        await Settlement().ExecuteAsync(claim.Id.Value, settlement.Id, CancellationToken.None);

        Assert.Equal(ClaimStatus.Settled, claim.Status);
        Assert.Equal("PAY-7", settlement.PaymentReference);
    }

    [Fact]
    public async Task A_declined_payment_returns_the_claim_to_approved()
    {
        var claim = InStatus(ClaimStatus.SettlementPending);
        SetUpSystemLoad(claim);
        _gateway.Setup(g => g.PayAsync(It.IsAny<PaymentInstruction>(), It.IsAny<CancellationToken>())).ReturnsAsync(PaymentResult.Declined("Account closed"));

        await Settlement().ExecuteAsync(claim.Id.Value, claim.Settlements[0].Id, CancellationToken.None);

        Assert.Equal(ClaimStatus.Approved, claim.Status);
        Assert.Equal("Account closed", claim.Settlements[0].FailureReason);
    }

    [Fact]
    public async Task A_finished_settlement_is_never_paid_again()
    {
        var claim = InStatus(ClaimStatus.Settled);
        SetUpSystemLoad(claim);

        await Settlement().ExecuteAsync(claim.Id.Value, claim.Settlements[0].Id, CancellationToken.None);

        _gateway.Verify(g => g.PayAsync(It.IsAny<PaymentInstruction>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_technical_payment_failure_leaves_the_claim_unchanged_for_a_retry()
    {
        var claim = InStatus(ClaimStatus.SettlementPending);
        SetUpSystemLoad(claim);
        _gateway.Setup(g => g.PayAsync(It.IsAny<PaymentInstruction>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

        await Assert.ThrowsAsync<TimeoutException>(() => Settlement().ExecuteAsync(claim.Id.Value, claim.Settlements[0].Id, CancellationToken.None));

        Assert.Equal(ClaimStatus.SettlementPending, claim.Status);
        _repository.Verify(r => r.SaveAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_settlement_from_another_claim_is_refused()
    {
        var claim = InStatus(ClaimStatus.SettlementPending);
        SetUpSystemLoad(claim);

        await Assert.ThrowsAsync<BusinessRuleException>(() => Settlement().ExecuteAsync(claim.Id.Value, Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public void A_payment_instruction_never_prints_the_account_number()
    {
        var text = new PaymentInstruction(Guid.Empty, "CLM", Gbp(1), "12345678").ToString();

        Assert.DoesNotContain("12345678", text, StringComparison.Ordinal);
    }

    [Fact]
    public void All_use_cases_can_be_resolved()
    {
        var services = new ServiceCollection();
        services.AddClaimsApplication();
        services.AddSingleton(_repository.Object);
        services.AddSingleton(_gateway.Object);
        services.AddSingleton(Mock.Of<IActorProvider>());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<RegisterClaim>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ProcessSettlement>());
    }

    private static Actor User(string id, string role) => new(id, new HashSet<string> { role }, new HashSet<string> { "LDN01" });

    private static IActorProvider Provide(Actor actor) => Mock.Of<IActorProvider>(p => p.Current == actor);

    private RegisterClaim Register(Actor actor) => new(_repository.Object, Provide(actor), new FixedClock(Now));

    private ClaimCommands Commands(Actor actor) => new(_repository.Object, Provide(actor), new FixedClock(Now));

    private ProcessSettlement Settlement() => new(_repository.Object, _gateway.Object, new FixedClock(Now));

    private void SetUpLoad(Claim claim, Actor actor)
    {
        _repository.Setup(r => r.GetForActorAsync(claim.Id.Value, actor, It.IsAny<CancellationToken>())).ReturnsAsync(claim);
        _repository.Setup(r => r.SaveAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
    }

    private void SetUpSystemLoad(Claim claim)
    {
        _repository.Setup(r => r.GetForSystemAsync(claim.Id.Value, It.IsAny<CancellationToken>())).ReturnsAsync(claim);
        _repository.Setup(r => r.SaveAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
    }
}
