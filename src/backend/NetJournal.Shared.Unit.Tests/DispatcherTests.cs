using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NetJournal.Shared;
using NetJournal.Shared.Exceptions;

namespace NetJournal.Shared.Unit.Tests;

public record GetHelloCommand : ICommand<string>;
public class GetHelloHandler : ICommandHandler<GetHelloCommand, string>
{
    public Task<string> HandleAsync(GetHelloCommand command, CancellationToken ct)
        => Task.FromResult("Hello");
}

public class DispatcherTests
{
    [Fact]
    public async Task SendAsync_ShouldResolveHandler_And_Invoke()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDispatcher, Dispatcher>();
        services.AddSingleton<ICommandHandler<GetHelloCommand, string>, GetHelloHandler>();
        var provider = services.BuildServiceProvider();
        var dispatcher = provider.GetRequiredService<IDispatcher>();

        var result = await dispatcher.SendAsync(new GetHelloCommand());
        result.Should().Be("Hello");
    }
}
