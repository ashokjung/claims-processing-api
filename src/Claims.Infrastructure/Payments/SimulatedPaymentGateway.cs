using Claims.Application.Settlements;

namespace Claims.Infrastructure.Payments;

/// <summary>
/// Stand-in for the bank's payment system. It moves no money. It declines accounts ending in 9999 so that the
/// failure path can be demonstrated. Startup refuses to use it in the Production environment unless
/// Payments:AllowSimulated is set, and it must be replaced with a real adapter before any real use.
/// </summary>
public sealed class SimulatedPaymentGateway : IPaymentGateway
{
    public Task<PaymentResult> PayAsync(PaymentInstruction instruction, CancellationToken cancellationToken) =>
        Task.FromResult(instruction.AccountNumber.EndsWith("9999", StringComparison.Ordinal)
            ? PaymentResult.Declined("The simulated bank declined the account.")
            : PaymentResult.Paid($"SIM-{instruction.SettlementId:N}"));
}
