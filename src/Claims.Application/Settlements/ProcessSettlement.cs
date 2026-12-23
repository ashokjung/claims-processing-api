using Claims.Domain;

namespace Claims.Application.Settlements;

/// <summary>
/// Use case behind the settlement-requested message. The payment call happens outside any database
/// transaction. A crash after payment is safe because redelivery repeats the call with the same settlement id.
/// </summary>
public sealed class ProcessSettlement(IClaimRepository repository, IPaymentGateway gateway, TimeProvider clock)
{
    public async Task ExecuteAsync(Guid claimId, Guid settlementId, CancellationToken cancellationToken)
    {
        var claim = await repository.GetForSystemAsync(claimId, cancellationToken);
        var settlement = claim.Settlements.SingleOrDefault(s => s.Id == settlementId)
            ?? throw new BusinessRuleException("settlement.unknown", "The settlement does not belong to this claim.");

        if (settlement.Status != SettlementStatus.Requested)
        {
            return;
        }

        var result = await gateway.PayAsync(
            new PaymentInstruction(settlement.Id, claim.Reference, settlement.Amount, claim.Claimant.AccountNumber),
            cancellationToken);

        if (result.Accepted)
        {
            claim.ConfirmSettlement(settlementId, result.PaymentReference!, clock.GetUtcNow());
        }
        else
        {
            claim.FailSettlement(settlementId, result.DeclineReason ?? "Declined", clock.GetUtcNow());
        }

        await repository.SaveAsync(cancellationToken);
    }
}
