using FeeLedger.Api.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace FeeLedger.Api.Infrastructure;

/// <summary>
/// Every error leaves the API as RFC 7807 problem+json with a stable <c>code</c>, a human <c>detail</c> and,
/// for validation, per-field <c>errors</c>. Unexpected errors never leak stack traces to the client.
/// </summary>
public sealed class ProblemExceptionHandler(ILogger<ProblemExceptionHandler> log, IHostEnvironment env) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        ProblemDetails problem;
        switch (exception)
        {
            case AppException app:
                problem = Build(app.Status, app.Code, app.Message);
                if (app.Errors is not null) problem.Extensions["errors"] = app.Errors;
                if (app.Extra is not null) foreach (var (k, v) in app.Extra) problem.Extensions[k] = v;
                break;

            case BadHttpRequestException bad:
                problem = Build(StatusCodes.Status400BadRequest, "bad_request", bad.Message);
                break;

            case NpgsqlException or TimeoutException or System.Net.Sockets.SocketException
                when exception is not PostgresException:
                log.LogError(exception, "Database unavailable");
                problem = Build(StatusCodes.Status503ServiceUnavailable, "database_unavailable",
                    "The database is not reachable right now. Nothing was saved. Please try again shortly.");
                http.Response.Headers.RetryAfter = "5";
                break;

            case OperationCanceledException when http.RequestAborted.IsCancellationRequested:
                return true; // client went away; nothing to send

            default:
                log.LogError(exception, "Unhandled error on {Method} {Path}", http.Request.Method, http.Request.Path);
                problem = Build(StatusCodes.Status500InternalServerError, "internal_error",
                    env.IsDevelopment() ? exception.Message : "Something went wrong on the server. Nothing was saved.");
                break;
        }

        problem.Instance = http.Request.Path;
        problem.Extensions["traceId"] = http.TraceIdentifier;
        http.Response.StatusCode = problem.Status!.Value;
        await http.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", ct);
        return true;
    }

    public static ProblemDetails Build(int status, string code, string detail) => new()
    {
        Status = status,
        Title = status switch
        {
            400 => "Bad request",
            404 => "Not found",
            409 => "Conflict",
            422 => "Unprocessable entity",
            503 => "Service unavailable",
            _ => "Server error",
        },
        Detail = detail,
        Type = $"https://httpstatuses.io/{status}",
        Extensions = { ["code"] = code },
    };
}
