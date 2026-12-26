using System;
using System.Reflection;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetJournal.Shared.Application;
using NetJournal.Shared.Application.Behaviors;
using NetJournal.Shared.Infrastructure.OpenSearch;
using NetJournal.Shared.Infrastructure.Telemetry;

namespace NetJournal.Shared;

public static class DependencyInjection
{
    public static IServiceCollection AddCQRS(this IServiceCollection services, Assembly assembly)
    {
        services.AddSingleton<IDispatcher, Dispatcher>();

        // Register generic behaviors in order of execution
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));

        // Scan assembly for command and query handlers
        var types = assembly.GetTypes()
            .Where(t => !t.IsAbstract && !t.IsInterface);

        foreach (var type in types)
            {
                var interfaces = type.GetInterfaces()
                    .Where(i => i.IsGenericType && 
                               (i.GetGenericTypeDefinition() == typeof(ICommandHandler<,>) || 
                                i.GetGenericTypeDefinition() == typeof(IQueryHandler<,>)));

                foreach (var @interface in interfaces)
                {
                    services.AddScoped(@interface, type);
                }
            }

        return services;
    }

    /// <summary>
    /// Turns on pipeline timing for a service. Called SEPARATELY from <see cref="AddCQRS"/> because
    /// timing needs an OpenSearch endpoint and CQRS does not — several services (Collector,
    /// Annotator) never touched OpenSearch before.
    ///
    /// With no endpoint the feature is OFF and the TimingBehavior is not registered, but
    /// <see cref="ITelemetryRepository"/> STILL is — as a dropping stub. That is not belt-and-braces:
    /// the Collector's SourceReaderFactory takes it as a constructor argument, so registering
    /// nothing would make the whole collector unresolvable at startup and take the service down over
    /// a missing observability endpoint.
    ///
    /// Registering after AddCQRS puts TimingBehavior innermost, so the duration it records is the
    /// handler's own — not the logging and validation work wrapped around it.
    /// </summary>
    public static IServiceCollection AddTelemetry(
        this IServiceCollection services, string? openSearchUrl, string? telemetryIndexName = null)
    {
        if (string.IsNullOrWhiteSpace(openSearchUrl))
        {
            services.AddSingleton<ITelemetryRepository, DroppingTelemetryRepository>();
            return services;
        }

        services.AddSingleton<ITelemetryRepository>(sp => new OpenSearchTelemetryRepository(
            Options.Create(new SearchOptions { TelemetryIndexName = telemetryIndexName }),
            openSearchUrl,
            sp.GetRequiredService<ILogger<OpenSearchTelemetryRepository>>()));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(TimingBehavior<,>));

        return services;
    }
}
