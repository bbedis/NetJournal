using System;
using System.Reflection;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using NetJournal.Shared.Application.Behaviors;

namespace NetJournal.Shared;

public static class DependencyInjection
{
    public static IServiceCollection AddCQRS(this IServiceCollection services, Assembly assembly)
    {
        services.AddSingleton<IDispatcher, Dispatcher>();

        // Register generic behaviors in order of execution
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));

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
                    services.AddSingleton(@interface, type);
                }
            }

        return services;
    }
}
