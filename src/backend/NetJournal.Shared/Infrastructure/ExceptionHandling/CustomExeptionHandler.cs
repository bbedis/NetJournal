using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using NetJournal.Shared.Exceptions;

namespace NetJournal.Shared.Infrastructure.ExceptionHandling;

public class CustomExeptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<CustomExeptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        logger.LogError(
            "Error Message: {exceptionMessage}, Time of occurence {time}",
            exception.Message, DateTime.UtcNow);

        var statusCode = exception switch
        {
            ValidationException => StatusCodes.Status400BadRequest,
            BadRequestException => StatusCodes.Status400BadRequest,
            NotFoundException => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status500InternalServerError
        };

        httpContext.Response.StatusCode = statusCode;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Title = statusCode == StatusCodes.Status500InternalServerError
                    ? "Internal Server Error"
                    : exception.GetType().Name,
                Detail = statusCode == StatusCodes.Status500InternalServerError
                    ? "An unexpected error occurred. Please contact support."
                    : exception.Message,
                Type = statusCode == StatusCodes.Status500InternalServerError
                    ? "about:blank"
                    : exception.GetType().Name,
                Status = statusCode,
                Instance = httpContext.Request.Path
            },
            Exception = exception
        });
    }
}
