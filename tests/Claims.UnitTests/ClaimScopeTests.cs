using Claims.Application.Security;
using Claims.Domain;
using static Claims.UnitTests.TestData;

namespace Claims.UnitTests;

public sealed class ClaimScopeTests
{
    [Theory]
    [InlineData(Roles.Admin, "NYC01", true)]
    [InlineData(Roles.Auditor, "NYC01", true)]
    [InlineData(Roles.Processor, "LDN01", true)]
    [InlineData(Roles.Processor, "NYC01", false)]
    [InlineData(Roles.Approver, "LDN01", true)]
    [InlineData(Roles.Approver, "NYC01", false)]
    [InlineData("SOMETHING_ELSE", "LDN01", false)]
    public void Branch_and_role_decide_who_sees_a_draft(string role, string branch, bool visible)
    {
        Assert.Equal(visible, CanSee(InStatus(ClaimStatus.Draft), "user", role, branch));
    }

    [Theory]
    [InlineData(ClaimStatus.Draft, false)]
    [InlineData(ClaimStatus.Submitted, true)]
    [InlineData(ClaimStatus.PendingDecision, false)]
    [InlineData(ClaimStatus.Disputed, true)]
    public void Investigators_see_their_branchs_claims_only_while_they_wait_for_an_investigator(ClaimStatus status, bool visible)
    {
        Assert.Equal(visible, CanSee(InStatus(status), "someone-else", Roles.Investigator, "LDN01"));
        Assert.False(CanSee(InStatus(status), "someone-else", Roles.Investigator, "NYC01"));
    }

    [Fact]
    public void Investigators_keep_seeing_claims_assigned_to_them()
    {
        Assert.True(CanSee(InStatus(ClaimStatus.PendingDecision), Investigator, Roles.Investigator, "NYC01"));
    }

    [Fact]
    public void A_user_without_roles_sees_nothing()
    {
        var actor = new Actor("user", new HashSet<string>(), new HashSet<string> { "LDN01" });

        Assert.False(ClaimScope.For(actor).Compile()(InStatus(ClaimStatus.Submitted)));
    }

    private static bool CanSee(Claim claim, string user, string role, string branch) =>
        ClaimScope.For(new Actor(user, new HashSet<string> { role }, new HashSet<string> { branch })).Compile()(claim);
}
