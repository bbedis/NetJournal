namespace NetJournal.Shared
{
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
}
