using FeeLedger.Api.Data;
using FeeLedger.Api.Infrastructure;
using FeeLedger.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// The brief requires http://localhost:8080. ASPNETCORE_URLS / --urls still override it (e.g. 0.0.0.0 in Docker).
if (string.IsNullOrWhiteSpace(config["urls"])) builder.WebHost.UseUrls("http://localhost:8080");

// ---------- PostgreSQL ----------
var pg = config.GetConnectionString("Postgres");
if (string.IsNullOrWhiteSpace(pg))
    throw new InvalidOperationException("Set the PostgreSQL connection string: env ConnectionStrings__Postgres (see README).");

builder.Services.AddDbContext<LedgerDbContext>(o => o
    .UseNpgsql(pg, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history"))
    .UseSnakeCaseNamingConvention());

// ---------- Redis (cache only; the app keeps working without it) ----------
var redisCs = config.GetConnectionString("Redis");
if (!string.IsNullOrWhiteSpace(redisCs))
{
    var options = ConfigurationOptions.Parse(redisCs);
    options.AbortOnConnectFail = false; // start even if Redis is down; reconnect in the background
    options.ConnectTimeout = 2000;
    options.SyncTimeout = 1000;
    options.AsyncTimeout = 1000;
    builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(options));
    builder.Services.AddSingleton<ICache>(sp => new RedisCache(
        sp.GetRequiredService<IConnectionMultiplexer>(), sp.GetRequiredService<ILogger<RedisCache>>(),
        config["Redis:KeyPrefix"] ?? "feeledger:"));
}
else
{
    builder.Services.AddSingleton<ICache, NoCache>();
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<StudentService>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<ReportService>();

builder.Services.AddExceptionHandler<ProblemExceptionHandler>();
// Errors the framework produces itself (unknown route, wrong method, wrong content type) get the same
// problem+json shape and stable `code` as our own errors, instead of an empty body.
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    var pd = ctx.ProblemDetails;
    pd.Instance ??= ctx.HttpContext.Request.Path;
    if (pd.Extensions.ContainsKey("code")) return;
    (string code, string detail) = pd.Status switch
    {
        404 => ("not_found", "There is nothing at this address. See /swagger for the API."),
        405 => ("method_not_allowed", "This address does not support that method. Payments can never be edited or deleted."),
        415 => ("unsupported_media_type", "Send the body as JSON (Content-Type: application/json)."),
        400 => ("bad_request", "The request could not be read."),
        _ => ($"http_{pd.Status}", pd.Title ?? "Request failed."),
    };
    pd.Extensions["code"] = code;
    pd.Detail ??= detail;
});
builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(o =>
    {
        // Body that cannot be read at all (broken JSON, text where a number is expected) → 400 in the same problem format.
        o.InvalidModelStateResponseFactory = ctx =>
        {
            var problem = ProblemExceptionHandler.Build(StatusCodes.Status400BadRequest, "bad_request",
                "The request could not be read. Check that every field has the right type.");
            problem.Extensions["errors"] = ctx.ModelState.Where(kv => kv.Value!.Errors.Count > 0)
                .ToDictionary(kv => kv.Key.TrimStart('$', '.'), kv => kv.Value!.Errors.Select(e => e.ErrorMessage).ToArray());
            problem.Instance = ctx.HttpContext.Request.Path;
            return new ObjectResult(problem) { StatusCode = 400, ContentTypes = { "application/problem+json" } };
        };
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "Student Fee & Due Ledger API", Version = "v1" });
    var xml = Path.Combine(AppContext.BaseDirectory, "FeeLedger.Api.xml");
    if (File.Exists(xml)) c.IncludeXmlComments(xml);
});

var origins = (config["Cors:AllowedOrigins"] ?? "http://localhost:5173,http://127.0.0.1:5173,http://localhost:4173")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
// Any localhost port is allowed by default: Vite silently moves to 5174, 5175… when 5173 is busy, and the UI must
// not break because of that. Set Cors:AllowAnyLocalhost=false in production and list the real origin instead.
var allowLocalhost = config.GetValue("Cors:AllowAnyLocalhost", true);
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (origins.Contains("*")) p.AllowAnyOrigin();
    else p.SetIsOriginAllowed(origin =>
        origins.Contains(origin, StringComparer.OrdinalIgnoreCase) ||
        (allowLocalhost && Uri.TryCreate(origin, UriKind.Absolute, out var u) && (u.IsLoopback || u.Host == "localhost")));
    p.AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("Idempotent-Replayed", "Location");
}));

builder.Services.AddHealthChecks().AddNpgSql(pg, name: "postgres");

var app = builder.Build();

// MVC content negotiation labels some error bodies plain application/json; every error body is a problem document.
app.Use(async (ctx, next) =>
{
    ctx.Response.OnStarting(() =>
    {
        if (ctx.Response.StatusCode >= 400 && ctx.Response.ContentType?.StartsWith("application/json") == true)
            ctx.Response.ContentType = "application/problem+json; charset=utf-8";
        return Task.CompletedTask;
    });
    await next();
});
app.UseExceptionHandler();
app.UseStatusCodePages(); // body-less 404/405 → problem+json (via the ProblemDetails customisation above)
app.UseCors();
app.UseSwagger();
app.UseSwaggerUI(c => c.DocumentTitle = "Fee Ledger API");

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapHealthChecks("/health");
app.MapControllers();

if (config.GetValue("Database:MigrateOnStartup", true))
    await Migrator.MigrateAsync(app.Services, app.Logger);

app.Run();

public partial class Program; // for WebApplicationFactory in tests
