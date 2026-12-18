using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Str.Application.Abstractions;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Monitoring;
using Str.Infrastructure.Persistence;
using Str.Infrastructure.Queries;

namespace Str.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<StrDbContext>(o => o.UseNpgsql(connectionString));
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<StrDbContext>());
        services.AddScoped<IStrDbContext>(sp => sp.GetRequiredService<StrDbContext>());
        services.AddScoped<IInbox, EfInbox>();
        services.AddSingleton<InboxSignal>();
        services.AddSingleton<IInboxSignal>(sp => sp.GetRequiredService<InboxSignal>());
        services.AddScoped<IOutbox, EfOutbox>();
        services.AddScoped<TraceabilityQueries>();
        services.AddScoped<StatusQueries>();
        services.AddScoped<Str.Infrastructure.Audit.AuditLog>();
        services.AddSingleton<IRejectedRequestLog>(sp => new EfRejectedRequestLog(sp.GetRequiredService<IServiceScopeFactory>()));
        services.TryAddSingleton(TimeProvider.System);
        // Primero, para que se detenga al último y su hora de parada quede después de la de los demás servicios.
        services.AddSingleton<ServiceRunRecorder>();
        services.AddHostedService(sp => sp.GetRequiredService<ServiceRunRecorder>());
        services.AddHostedService<InboxProcessor>();
        services.AddHostedService<OutboxDispatcher>();
        return services;
    }
}
