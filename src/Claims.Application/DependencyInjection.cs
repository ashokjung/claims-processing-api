using Claims.Application.Commands;
using Claims.Application.Settlements;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Claims.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddClaimsApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<RegisterClaim>();
        services.AddScoped<ClaimCommands>();
        services.AddScoped<ProcessSettlement>();
        return services;
    }
}
