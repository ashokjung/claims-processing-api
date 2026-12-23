namespace Claims.Application;

/// <summary>Thrown for claims that do not exist and for claims outside the caller's scope, so the two look the same.</summary>
public sealed class ClaimNotFoundException(Guid claimId) : Exception($"Claim '{claimId}' was not found.");

/// <summary>Someone else changed the claim between the read and the write.</summary>
public sealed class ConcurrencyConflictException(string message) : Exception(message);

/// <summary>The caller sent an If-Match value that is no longer current.</summary>
public sealed class StaleRevisionException(int expected, int actual)
    : Exception($"The claim is at revision {actual}, but the request expected revision {expected}.");

/// <summary>Another open claim already covers the same transaction.</summary>
public sealed class DuplicateClaimException(string transactionReference)
    : Exception($"An open claim already exists for transaction '{transactionReference}'.");

public sealed class AccessDeniedException(string message) : Exception(message);
