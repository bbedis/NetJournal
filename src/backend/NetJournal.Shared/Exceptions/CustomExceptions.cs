using FluentValidation.Results;

namespace NetJournal.Shared.Exceptions;

public class BadRequestException(string message) : Exception(message);
public class NotFoundException(string message) : Exception(message);
public class InternalServerException(string message) : Exception(message);

public class ValidationException(IEnumerable<ValidationFailure> errors)
    : Exception("Validation failed")
{
    public IEnumerable<ValidationFailure> Errors => errors;
}
