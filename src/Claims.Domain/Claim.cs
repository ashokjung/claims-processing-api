namespace Claims.Domain;

/// <summary>
/// Aggregate root for a banking claim. All state changes go through its methods, so every invariant, history
/// line, revision bump and domain event is produced in one place.
/// </summary>
public sealed class Claim
{
    public const string SystemActor = "system";

    private readonly List<EvidenceItem> _evidence = [];
    private readonly List<Investigation> _investigations = [];
    private readonly List<Decision> _decisions = [];
    private readonly List<Settlement> _settlements = [];
    private readonly List<Recovery> _recoveries = [];
    private readonly List<ClaimHistoryEntry> _history = [];
    private readonly List<DomainEvent> _events = [];

    private Claim()
    {
    }

    public ClaimId Id { get; private set; }

    /// <summary>Human readable reference quoted to customers.</summary>
    public string Reference { get; private set; } = null!;

    /// <summary>The organisational unit that owns the claim and the basis of resource-level access control.</summary>
    public string BranchCode { get; private set; } = null!;

    public ClaimType Type { get; private set; }

    public CustomerSegment Segment { get; private set; }

    public ClaimStatus Status { get; private set; }

    public Claimant Claimant { get; private set; } = null!;

    public DisputedTransaction Transaction { get; private set; } = null!;

    public Money ClaimedAmount { get; private set; } = null!;

    public Money? ApprovedAmount { get; private set; }

    public string Description { get; private set; } = null!;

    public string? AssignedInvestigatorId { get; private set; }

    public string CreatedBy { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? SlaDueAt { get; private set; }

    public int EscalationLevel { get; private set; }

    /// <summary>
    /// Incremented by every change, including changes that only touch child rows. It is the optimistic
    /// concurrency token and the source of the API's ETag.
    /// </summary>
    public int Revision { get; private set; }

    public IReadOnlyList<EvidenceItem> Evidence => _evidence;

    public IReadOnlyList<Investigation> Investigations => _investigations;

    public IReadOnlyList<Decision> Decisions => _decisions;

    public IReadOnlyList<Settlement> Settlements => _settlements;

    public IReadOnlyList<Recovery> Recoveries => _recoveries;

    public IReadOnlyList<ClaimHistoryEntry> History => _history;

    public IReadOnlyList<DomainEvent> DomainEvents => _events;

    private int CurrentRound => _investigations.Count;

    public static Claim Register(
        string branchCode,
        ClaimType type,
        CustomerSegment segment,
        Claimant claimant,
        DisputedTransaction transaction,
        Money claimedAmount,
        string description,
        string actor,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(branchCode))
        {
            throw new BusinessRuleException("claim.branch_required", "A claim must belong to a branch.");
        }

        if (claimedAmount.Amount == 0)
        {
            throw new BusinessRuleException("claim.amount_zero", "The claimed amount must be greater than zero.");
        }

        if (claimedAmount.IsGreaterThan(transaction.Amount))
        {
            throw new BusinessRuleException("claim.amount_exceeds_transaction", "The claimed amount cannot be more than the disputed transaction.");
        }

        var id = ClaimId.New();
        var claim = new Claim
        {
            Id = id,
            Reference = CreateReference(id, now),
            BranchCode = branchCode.Trim().ToUpperInvariant(),
            Type = type,
            Segment = segment,
            Status = ClaimStatus.Draft,
            Claimant = claimant,
            Transaction = transaction,
            ClaimedAmount = claimedAmount,
            Description = description,
            CreatedBy = actor,
            CreatedAt = now,
        };

        claim.Record("Registered", null, actor, null, now);
        claim.Raise(new ClaimRegistered(id, claim.Reference, claim.BranchCode, type, segment, claimedAmount, now));
        return claim;
    }

    /// <summary>Evidence can be added at any time before a decision is made.</summary>
    public EvidenceItem AttachEvidence(string fileName, string contentType, long sizeBytes, string sha256, string storageKey, string actor, DateTimeOffset now)
    {
        EnsureStatus("AttachEvidence", ClaimStatus.Draft, ClaimStatus.Validated, ClaimStatus.Submitted, ClaimStatus.UnderInvestigation, ClaimStatus.Disputed);

        if (_evidence.Count >= ClaimPolicy.MaxEvidenceItems)
        {
            throw new BusinessRuleException("evidence.limit", $"A claim can hold at most {ClaimPolicy.MaxEvidenceItems} evidence items.");
        }

        if (_evidence.Any(e => string.Equals(e.Sha256, sha256, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessRuleException("evidence.duplicate", "This file is already attached to the claim.");
        }

        var item = new EvidenceItem(fileName, contentType, sizeBytes, sha256.ToLowerInvariant(), storageKey, actor, now);
        _evidence.Add(item);
        Record("EvidenceAttached", Status, actor, null, now);
        return item;
    }

    /// <summary>Checks every intake rule and reports all failures together, so the caller can fix them in one pass.</summary>
    public void Validate(string actor, DateTimeOffset now)
    {
        EnsureStatus("Validate", ClaimStatus.Draft);

        var violations = new List<RuleViolation>();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var window = ClaimPolicy.FilingWindowDays(Segment);

        if (Transaction.PostedOn > today)
        {
            violations.Add(new RuleViolation("transaction.future_date", "The transaction date is in the future."));
        }
        else if (Transaction.PostedOn.AddDays(window) < today)
        {
            violations.Add(new RuleViolation("claim.outside_filing_window", $"{Segment} claims must be filed within {window} days of the transaction."));
        }

        if (ClaimPolicy.RequiresEvidence(Type) && _evidence.Count == 0)
        {
            violations.Add(new RuleViolation("evidence.required", $"A {Type} claim needs at least one evidence item."));
        }

        if (violations.Count > 0)
        {
            throw new ClaimValidationException(violations);
        }

        MoveTo(ClaimStatus.Validated, "Validated", actor, null, now);
        Raise(new ClaimValidated(Id, now));
    }

    public void Submit(string actor, DateTimeOffset now)
    {
        EnsureStatus("Submit", ClaimStatus.Validated);
        MoveTo(ClaimStatus.Submitted, "Submitted", actor, null, now);
        Raise(new ClaimSubmitted(Id, now));
    }

    /// <summary>Starts an investigation round. A disputed claim must go to someone who has not investigated it before.</summary>
    public void StartInvestigation(string investigatorId, string actor, DateTimeOffset now)
    {
        EnsureStatus("Investigate", ClaimStatus.Submitted, ClaimStatus.Disputed);

        if (investigatorId == CreatedBy)
        {
            throw new BusinessRuleException("claim.segregation_of_duties", "The person who registered a claim cannot investigate it.");
        }

        if (_investigations.Any(i => i.InvestigatorId == investigatorId))
        {
            throw new BusinessRuleException("investigation.independent_review", "A disputed claim must be investigated by someone new.");
        }

        AssignedInvestigatorId = investigatorId;
        _investigations.Add(new Investigation(CurrentRound + 1, investigatorId, now));
        MoveTo(ClaimStatus.UnderInvestigation, "InvestigationStarted", actor, $"Assigned to {investigatorId}", now);
        Raise(new InvestigationStarted(Id, investigatorId, CurrentRound, now));
    }

    public void CompleteInvestigation(string findings, InvestigationRecommendation recommendation, string actor, DateTimeOffset now)
    {
        EnsureStatus("CompleteInvestigation", ClaimStatus.UnderInvestigation);

        if (actor != AssignedInvestigatorId)
        {
            throw new BusinessRuleException("investigation.not_assigned", "Only the assigned investigator can complete the investigation.");
        }

        _investigations.Single(i => i.Round == CurrentRound).Complete(findings, recommendation, now);
        MoveTo(ClaimStatus.PendingDecision, "InvestigationCompleted", actor, $"Recommendation: {recommendation}", now);
        Raise(new InvestigationCompleted(Id, recommendation, CurrentRound, now));
    }

    /// <summary>
    /// Records one approval. Claims above <see cref="ClaimPolicy.DualApprovalThreshold"/> stay in
    /// <see cref="ClaimStatus.PendingDecision"/> until a second approver confirms the same amount.
    /// </summary>
    public void Approve(Money amount, string reason, string actor, DateTimeOffset now)
    {
        EnsureStatus("Approve", ClaimStatus.PendingDecision);
        EnsureCanDecide(actor);

        if (amount.Amount == 0)
        {
            throw new BusinessRuleException("decision.amount_zero", "The approved amount must be greater than zero.");
        }

        if (amount.IsGreaterThan(ClaimedAmount))
        {
            throw new BusinessRuleException("decision.amount_exceeds_claim", "The approved amount cannot be more than the claimed amount.");
        }

        var approvals = ApprovalsThisRound().ToList();
        if (approvals.Any(d => d.DecidedBy == actor))
        {
            throw new BusinessRuleException("decision.same_approver", "The second approval must come from a different approver.");
        }

        if (approvals.Any(d => d.ApprovedAmount != amount))
        {
            throw new BusinessRuleException("decision.amount_mismatch", "The second approval must confirm the amount of the first.");
        }

        _decisions.Add(new Decision(CurrentRound, DecisionOutcome.Approved, amount, reason, actor, now));

        // The threshold is tested against the claimed amount, so approving a lower figure cannot avoid the second approval.
        if (approvals.Count + 1 < ClaimPolicy.RequiredApprovals(ClaimedAmount))
        {
            Record("FirstApprovalRecorded", Status, actor, reason, now);
            return;
        }

        ApprovedAmount = amount;
        MoveTo(ClaimStatus.Approved, "Approved", actor, reason, now);
        Raise(new ClaimApproved(Id, amount, now));
    }

    public void Reject(string reason, string actor, DateTimeOffset now)
    {
        EnsureStatus("Reject", ClaimStatus.PendingDecision);
        EnsureCanDecide(actor);

        _decisions.Add(new Decision(CurrentRound, DecisionOutcome.Rejected, null, reason, actor, now));
        MoveTo(ClaimStatus.Rejected, "Rejected", actor, reason, now);
        Raise(new ClaimRejected(Id, now));
    }

    /// <summary>The customer contests a rejection. One dispute is allowed, and it starts a fresh investigation round.</summary>
    public void Dispute(string reason, string actor, DateTimeOffset now)
    {
        EnsureStatus("Dispute", ClaimStatus.Rejected);

        if (_history.Any(h => h.ToStatus == ClaimStatus.Disputed))
        {
            throw new BusinessRuleException("dispute.already_used", "A claim can be disputed only once.");
        }

        AssignedInvestigatorId = null;
        MoveTo(ClaimStatus.Disputed, "Disputed", actor, reason, now);
        Raise(new ClaimDisputed(Id, now));
    }

    /// <summary>Asks for payment. The payment itself happens asynchronously, so the claim waits in SettlementPending.</summary>
    public Settlement RequestSettlement(string actor, DateTimeOffset now)
    {
        EnsureStatus("Settle", ClaimStatus.Approved);

        if (_decisions.Any(d => d.DecidedBy == actor))
        {
            throw new BusinessRuleException("claim.segregation_of_duties", "Someone who decided the claim cannot also settle it.");
        }

        var settlement = new Settlement(ApprovedAmount!, actor, now);
        _settlements.Add(settlement);
        MoveTo(ClaimStatus.SettlementPending, "SettlementRequested", actor, null, now);
        Raise(new SettlementRequested(Id, settlement.Id, settlement.Amount, now));
        return settlement;
    }

    /// <summary>Returns false when the settlement is already complete, which makes redelivered messages harmless.</summary>
    public bool ConfirmSettlement(Guid settlementId, string paymentReference, DateTimeOffset now)
    {
        var settlement = FindSettlement(settlementId);
        if (settlement.Status == SettlementStatus.Completed)
        {
            return false;
        }

        EnsureSettlementOpen(settlement);
        settlement.Complete(paymentReference, now);
        MoveTo(ClaimStatus.Settled, "Settled", SystemActor, $"Payment {paymentReference}", now);
        Raise(new SettlementCompleted(Id, settlementId, settlement.Amount, now));
        return true;
    }

    /// <summary>The bank declined the payment. The claim returns to Approved so that settlement can be requested again.</summary>
    public bool FailSettlement(Guid settlementId, string reason, DateTimeOffset now)
    {
        var settlement = FindSettlement(settlementId);
        if (settlement.Status == SettlementStatus.Failed)
        {
            return false;
        }

        EnsureSettlementOpen(settlement);
        settlement.Fail(reason, now);
        MoveTo(ClaimStatus.Approved, "SettlementFailed", SystemActor, reason, now);
        Raise(new SettlementFailed(Id, settlementId, reason, now));
        return true;
    }

    /// <summary>Records money recovered from a third party. Total recoveries can never exceed what was paid out.</summary>
    public Recovery RecordRecovery(Money amount, RecoverySource source, string reference, string actor, DateTimeOffset now)
    {
        EnsureStatus("RecordRecovery", ClaimStatus.Settled);

        if (amount.Amount == 0)
        {
            throw new BusinessRuleException("recovery.amount_zero", "The recovered amount must be greater than zero.");
        }

        var paid = _settlements.Single(s => s.Status == SettlementStatus.Completed).Amount;
        var total = _recoveries.Aggregate(amount, (sum, r) => sum.Add(r.Amount));
        if (total.IsGreaterThan(paid))
        {
            throw new BusinessRuleException("recovery.exceeds_settlement", "Total recoveries cannot be more than the amount settled.");
        }

        var recovery = new Recovery(amount, source, reference, actor, now);
        _recoveries.Add(recovery);
        Record("RecoveryRecorded", Status, actor, $"{amount} from {source}", now);
        Raise(new RecoveryRecorded(Id, recovery.Id, amount, now));
        return recovery;
    }

    /// <summary>Raises the escalation level when the current stage is overdue. Returns false when there is nothing to do.</summary>
    public bool EscalateIfOverdue(DateTimeOffset now)
    {
        if (SlaDueAt is null || SlaDueAt > now || EscalationLevel >= SlaPolicy.MaxEscalationLevel)
        {
            return false;
        }

        EscalationLevel++;
        SlaDueAt = now + SlaPolicy.EscalationInterval;
        Record("Escalated", Status, SystemActor, $"Level {EscalationLevel}", now);
        Raise(new ClaimEscalated(Id, Status, EscalationLevel, now));
        return true;
    }

    public IReadOnlyList<DomainEvent> DequeueDomainEvents()
    {
        var events = _events.ToArray();
        _events.Clear();
        return events;
    }

    private IEnumerable<Decision> ApprovalsThisRound() =>
        _decisions.Where(d => d.Round == CurrentRound && d.Outcome == DecisionOutcome.Approved);

    private void EnsureCanDecide(string actor)
    {
        if (actor == CreatedBy || _investigations.Any(i => i.InvestigatorId == actor))
        {
            throw new BusinessRuleException("claim.segregation_of_duties", "Someone who registered or investigated the claim cannot decide it.");
        }

        if (_decisions.Any(d => d.Round < CurrentRound && d.DecidedBy == actor))
        {
            throw new BusinessRuleException("decision.independent_review", "A disputed claim must be decided by someone new.");
        }
    }

    private Settlement FindSettlement(Guid settlementId) =>
        _settlements.SingleOrDefault(s => s.Id == settlementId)
        ?? throw new BusinessRuleException("settlement.unknown", "The settlement does not belong to this claim.");

    private void EnsureSettlementOpen(Settlement settlement)
    {
        if (Status != ClaimStatus.SettlementPending || settlement.Status != SettlementStatus.Requested)
        {
            throw new InvalidClaimTransitionException(Status, "CompleteSettlement");
        }
    }

    private void EnsureStatus(string action, params ReadOnlySpan<ClaimStatus> allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new InvalidClaimTransitionException(Status, action);
        }
    }

    private void MoveTo(ClaimStatus next, string action, string actor, string? note, DateTimeOffset now)
    {
        var from = Status;
        Status = next;
        EscalationLevel = 0;
        SlaDueAt = SlaPolicy.DueAt(next, Segment, now);
        Record(action, from, actor, note, now);
    }

    private void Record(string action, ClaimStatus? from, string actor, string? note, DateTimeOffset now)
    {
        Revision++;
        UpdatedAt = now;
        _history.Add(new ClaimHistoryEntry(Revision, action, from, Status, actor, note, now));
    }

    private void Raise(DomainEvent domainEvent) => _events.Add(domainEvent);

    private static string CreateReference(ClaimId id, DateTimeOffset now)
    {
        // The last 40 bits of a version 7 GUID are random. A unique index backs this up in the database.
        var tail = id.Value.ToString("N")[^10..].ToUpperInvariant();
        return $"CLM-{now.UtcDateTime.Year}-{tail}";
    }
}
