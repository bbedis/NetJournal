using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace NetJournal.Shared;

public interface ICommand<TResult> { }
public interface IQuery<TResult> { }

public interface ICommandHandler<TCommand, TResult> where TCommand : ICommand<TResult>
{
    Task<TResult> HandleAsync(TCommand command, CancellationToken ct);
}

public interface IQueryHandler<TQuery, TResult> where TQuery : IQuery<TResult>
{
    Task<TResult> HandleAsync(TQuery query, CancellationToken ct);
}

public interface IDispatcher
{
    Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default);
    Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default);
}

public class Dispatcher(IServiceScopeFactory scopeFactory) : IDispatcher
{
    private delegate Task<TResult> HandlerExecutor<TResult>(
        object request, 
        IServiceProvider sp, 
        CancellationToken ct);

    private static readonly ConcurrentDictionary<Type, object> _commandExecutors = new();
    private static readonly ConcurrentDictionary<Type, object> _queryExecutors = new();

    public async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
    {
        var commandType = command.GetType();
        var executor = (HandlerExecutor<TResult>)_commandExecutors.GetOrAdd(
            commandType,
            t => CreateCommandExecutor<TResult>(t));

        using var scope = scopeFactory.CreateScope();
        return await executor(command, scope.ServiceProvider, ct);
    }

    public async Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default)
    {
        var queryType = query.GetType();
        var executor = (HandlerExecutor<TResult>)_queryExecutors.GetOrAdd(
            queryType,
            t => CreateQueryExecutor<TResult>(t));

        using var scope = scopeFactory.CreateScope();
        return await executor(query, scope.ServiceProvider, ct);
    }

    private static object CreateCommandExecutor<TResult>(Type commandType)
    {
        var method = typeof(Dispatcher)
            .GetMethod(nameof(BuildCommandExecutor), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(commandType, typeof(TResult));

        return method.Invoke(null, null)!;
    }

    private static object CreateQueryExecutor<TResult>(Type queryType)
    {
        var method = typeof(Dispatcher)
            .GetMethod(nameof(BuildQueryExecutor), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(queryType, typeof(TResult));

        return method.Invoke(null, null)!;
    }

    private static HandlerExecutor<TResult> BuildCommandExecutor<TCommand, TResult>() 
        where TCommand : class, ICommand<TResult>
    {
        return async (cmd, sp, ct) =>
        {
            var command = (TCommand)cmd;
            var handler = sp.GetRequiredService<ICommandHandler<TCommand, TResult>>();
            var behaviors = sp.GetServices<IPipelineBehavior<TCommand, TResult>>();

            Func<Task<TResult>> pipeline = () => handler.HandleAsync(command, ct);

            foreach (var behavior in behaviors.Reverse())
            {
                var localBehavior = behavior;
                var currentPipeline = pipeline;
                pipeline = () => localBehavior.HandleAsync(command, currentPipeline, ct);
            }

            return await pipeline();
        };
    }

    private static HandlerExecutor<TResult> BuildQueryExecutor<TQuery, TResult>() 
        where TQuery : class, IQuery<TResult>
    {
        return async (q, sp, ct) =>
        {
            var query = (TQuery)q;
            var handler = sp.GetRequiredService<IQueryHandler<TQuery, TResult>>();
            var behaviors = sp.GetServices<IPipelineBehavior<TQuery, TResult>>();

            Func<Task<TResult>> pipeline = () => handler.HandleAsync(query, ct);

            foreach (var behavior in behaviors.Reverse())
            {
                var localBehavior = behavior;
                var currentPipeline = pipeline;
                pipeline = () => localBehavior.HandleAsync(query, currentPipeline, ct);
            }

            return await pipeline();
        };
    }
}
