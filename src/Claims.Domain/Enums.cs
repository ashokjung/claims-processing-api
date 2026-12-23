namespace Claims.Domain;

public enum ClaimStatus
{
    Draft,
    Validated,
    Submitted,
    UnderInvestigation,
    PendingDecision,
    Approved,
    Rejected,
    Disputed,
    SettlementPending,
    Settled,
}

public enum ClaimType
{
    CardDispute,
    UnauthorisedTransaction,
    FraudulentTransfer,
    DuplicatePayment,
    FeeDispute,
}

public enum CustomerSegment
{
    Consumer,
    Commercial,
}

public enum InvestigationRecommendation
{
    Approve,
    Reject,
}

public enum DecisionOutcome
{
    Approved,
    Rejected,
}

public enum SettlementStatus
{
    Requested,
    Completed,
    Failed,
}

public enum RecoverySource
{
    Merchant,
    CounterpartyBank,
    Insurer,
    Customer,
}
