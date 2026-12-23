using Claims.Application;
using Claims.Domain;

namespace Claims.UnitTests;

/// <summary>Keeps the dependency direction honest without an extra library.</summary>
public sealed class ArchitectureTests
{
    [Fact]
    public void The_domain_depends_on_the_base_class_library_only()
    {
        // Coverage instrumentation adds a reference to netstandard, which is a facade over the base class library.
        var references = ReferencesOf(typeof(Claim)).Where(name => name != "netstandard");

        Assert.All(references, name => Assert.StartsWith("System.", name, StringComparison.Ordinal));
    }

    [Fact]
    public void The_application_layer_does_not_know_about_frameworks()
    {
        string[] forbidden = ["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Npgsql", "RabbitMQ", "Claims.Infrastructure", "Claims.API"];

        Assert.DoesNotContain(ReferencesOf(typeof(IClaimRepository)), name => forbidden.Any(f => name.StartsWith(f, StringComparison.Ordinal)));
    }

    [Fact]
    public void Aggregate_state_can_only_change_through_methods()
    {
        var publicSetters = typeof(Claim).GetProperties().Where(p => p.SetMethod is { IsPublic: true }).Select(p => p.Name);

        Assert.Empty(publicSetters);
    }

    private static IEnumerable<string> ReferencesOf(Type type) => type.Assembly.GetReferencedAssemblies().Select(a => a.Name!);
}
