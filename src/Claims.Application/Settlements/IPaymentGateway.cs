using Claims.Domain;

namespace Claims.Application.Settlements;

/// <summary>Everything the bank's payment system needs. The settlement id is the idempotency key.</summary>
public sealed record PaymentInstruction(Guid SettlementId, string ClaimReference, Money Amount, string AccountNumber)
{
    public override string ToString() => $"PaymentInstruction {{ SettlementId = {SettlementId} }}";
}

public sealed record PaymentResult(bool Accepted, string? PaymentReference, string? DeclineReason)
{
    public static PaymentResult Paid(string reference) => new(true, reference, null);

    public static PaymentResult Declined(string reason) => new(false, null, reason);
}

/// <summary>
/// Port to the core banking or payment system. Implementations must be idempotent on the settlement id. They
/// return a decline for a business refusal and throw for a technical fault, which is then retried.
/// </summary>
public interface IPaymentGateway
{
    Task<PaymentResult> PayAsync(PaymentInstruction instruction, CancellationToken cancellationToken);
}
