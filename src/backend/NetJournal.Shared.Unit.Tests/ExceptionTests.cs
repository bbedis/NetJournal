using FluentAssertions;
using NetJournal.Shared.Exceptions;

namespace NetJournal.Shared.Unit.Tests;

public class ExceptionTests
{
    [Fact]
    public void BadRequestException_ShouldHaveMessage()
    {
        var ex = new BadRequestException("bad request");
        ex.Message.Should().Be("bad request");
    }

    [Fact]
    public void NotFoundException_ShouldHaveMessage()
    {
        var ex = new NotFoundException("not found");
        ex.Message.Should().Be("not found");
    }

    [Fact]
    public void ValidationException_ShouldExposeErrors()
    {
        var errors = new[] { new global::FluentValidation.Results.ValidationFailure("field", "required") };
        var ex = new ValidationException(errors);
        ex.Errors.Should().ContainSingle();
    }
}
