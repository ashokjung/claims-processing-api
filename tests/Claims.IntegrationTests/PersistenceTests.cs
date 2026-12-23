using System.Security.Cryptography;
using Claims.Application;
using Claims.Domain;
using Claims.Infrastructure.Persistence;
using Claims.Infrastructure.Security;
using Claims.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Claims.IntegrationTests;

[Collection(IntegrationTestGroup.Name)]
public sealed class PersistenceTests(InfrastructureFixture infrastructure)
{
    private readonly ClaimsApiFactory _api = infrastructure.Api;

    [Fact]
    public async Task The_migrations_match_the_model()
    {
        Assert.False(await _api.WithDbAsync(db => Task.FromResult(db.Database.HasPendingModelChanges())));
        Assert.Empty(await _api.WithDbAsync(db => db.Database.GetPendingMigrationsAsync()));
    }

    [Fact]
    public async Task Migrations_can_be_rolled_back_and_applied_again()
    {
        var other = new NpgsqlConnectionStringBuilder(infrastructure.Postgres) { Database = $"claims_down_{Guid.NewGuid():N}" }.ConnectionString;
        await using var db = ClaimsDbContextFactory.CreateForMigrations(other);
        await db.Database.MigrateAsync();

        await db.Database.MigrateAsync("0");
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync());

        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Two_writers_with_the_same_starting_point_cannot_both_win()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.PendingDecision);
        await using var first = _api.Services.CreateAsyncScope();
        await using var second = _api.Services.CreateAsyncScope();
        var firstRepository = first.ServiceProvider.GetRequiredService<IClaimRepository>();
        var secondRepository = second.ServiceProvider.GetRequiredService<IClaimRepository>();
        var firstCopy = await firstRepository.GetForSystemAsync(id, CancellationToken.None);
        var secondCopy = await secondRepository.GetForSystemAsync(id, CancellationToken.None);

        firstCopy.Approve(Money.Of(250, "GBP"), "ok", "approver-1", DateTimeOffset.UtcNow);
        secondCopy.Reject("no", "approver-2", DateTimeOffset.UtcNow);
        await firstRepository.SaveAsync(CancellationToken.None);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => secondRepository.SaveAsync(CancellationToken.None));

        // The loser leaves nothing behind: no decision, no history line and no message.
        var saved = await _api.WithDbAsync(db => db.Claims.AsNoTracking().SingleAsync(c => c.Id == id.ToClaimId()));
        Assert.Equal(ClaimStatus.Approved, saved.Status);
        Assert.Single(saved.Decisions);
        Assert.DoesNotContain(await OutboxAsync(id), key => key.Contains("rejected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Simultaneous_first_and_second_approvals_are_serialised()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.PendingDecision, amount: 20_000m);

        var responses = await Task.WhenAll(
            _api.As("approver-1", "APPROVER").PostAsync($"/api/v1/claims/{id}/approve", Journey.Approval(20_000m)),
            _api.As("approver-2", "APPROVER").PostAsync($"/api/v1/claims/{id}/approve", Journey.Approval(20_000m)));

        // Either one conflicts, or they happened to run one after the other. The approvals must always match the status.
        var claim = await _api.WithDbAsync(db => db.Claims.AsNoTracking().SingleAsync(c => c.Id == id.ToClaimId()));
        Assert.Equal(responses.Count(r => r.IsSuccessStatusCode), claim.Decisions.Count);
        Assert.Equal(claim.Decisions.Count == 2 ? ClaimStatus.Approved : ClaimStatus.PendingDecision, claim.Status);
    }

    [Fact]
    public async Task The_whole_aggregate_survives_a_round_trip()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.SettlementPending);

        var claim = await _api.RunAsync<IClaimRepository, Claim>(r => r.GetForSystemAsync(id, CancellationToken.None));

        Assert.Equal("GB00EXMP00000012345678", claim.Claimant.AccountNumber);
        Assert.Equal(Money.Of(250, "GBP"), claim.ApprovedAmount);
        Assert.Equal(Money.Of(250, "GBP"), claim.Transaction.Amount);
        Assert.Equal(Money.Of(250, "GBP"), Assert.Single(claim.Settlements).Amount);
        Assert.Equal(Money.Of(250, "GBP"), Assert.Single(claim.Decisions).ApprovedAmount);
        Assert.Equal(InvestigationRecommendation.Approve, Assert.Single(claim.Investigations).Recommendation);
        Assert.Single(claim.Evidence);
        Assert.Equal(claim.Revision, claim.History.Count);
    }

    [Fact]
    public async Task Personal_data_is_encrypted_in_the_database()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.Draft);

        var row = await _api.WithDbAsync(db => db.Database
            .SqlQuery<string>($"SELECT full_name_encrypted || '|' || email_encrypted || '|' || account_number_encrypted AS \"Value\" FROM claims.claimants WHERE claim_id = {id}")
            .SingleAsync());

        Assert.All(row.Split('|'), value => Assert.StartsWith("v1.test.", value, StringComparison.Ordinal));
        Assert.DoesNotContain("Asha", row, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UPDATE claims.claim_history SET actor = 'someone-else'")]
    [InlineData("DELETE FROM claims.claim_history")]
    [InlineData("TRUNCATE claims.claim_history")]
    [InlineData("DELETE FROM claims.access_audit")]
    [InlineData("DELETE FROM claims.claims")]
    public async Task Audit_tables_refuse_changes_even_from_raw_sql(string sql)
    {
        await _api.ClaimInAsync(ClaimStatus.Draft);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => _api.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(sql)));

        Assert.Contains("append-only", exception.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_constraints_back_up_the_domain_rules()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.Draft);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => _api.WithDbAsync(db =>
            db.Database.ExecuteSqlAsync($"UPDATE claims.claims SET claimed_amount = 9999999 WHERE id = {id}")));

        Assert.Equal("ck_claims_claimed_amount", exception.ConstraintName);
    }

    [Fact]
    public void Encryption_supports_key_rotation_and_detects_tampering()
    {
        var oldKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var newKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var before = Protector("k1", new() { ["k1"] = oldKey });
        var after = Protector("k2", new() { ["k1"] = oldKey, ["k2"] = newKey });
        var stored = before.Protect("secret");

        Assert.Equal("secret", after.Unprotect(stored));
        Assert.StartsWith("v1.k2.", after.Protect("secret"), StringComparison.Ordinal);
        Assert.NotEqual(before.Protect("secret"), stored);

        var bytes = Convert.FromBase64String(stored.Split('.')[2]);
        bytes[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => before.Unprotect($"v1.k1.{Convert.ToBase64String(bytes)}"));
        Assert.Throws<CryptographicException>(() => before.Unprotect("v1.unknown.AAAA"));
        Assert.Throws<CryptographicException>(() => before.Unprotect("plain text"));
    }

    [Fact]
    public void Encryption_refuses_bad_configuration()
    {
        Assert.Throws<InvalidOperationException>(() => Protector("missing", new() { ["k1"] = Convert.ToBase64String(new byte[32]) }));
        Assert.Throws<InvalidOperationException>(() => Protector("k1", new() { ["k1"] = Convert.ToBase64String(new byte[16]) }));
    }

    private static AesGcmPiiProtector Protector(string active, Dictionary<string, string> keys) =>
        new(Options.Create(new PiiEncryptionOptions { ActiveKeyId = active, Keys = keys }));

    private Task<List<string>> OutboxAsync(Guid claimId)
    {
        var text = claimId.ToString();
        return _api.WithDbAsync(db => db.Outbox
            .FromSql($"SELECT * FROM claims.outbox_messages WHERE payload->'data'->>'claimId' = {text}")
            .OrderBy(m => m.Id)
            .Select(m => m.RoutingKey)
            .ToListAsync());
    }
}
