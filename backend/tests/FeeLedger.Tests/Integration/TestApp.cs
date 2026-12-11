using System.Net.Http.Json;
using System.Text.Json;
using FeeLedger.Api.Contracts;
using FeeLedger.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace FeeLedger.Tests.Integration;

/// <summary>
/// Spins up the real API (in memory) against a real, throw-away PostgreSQL database.
/// Set TEST_POSTGRES to point at a server; a fresh database is created per test class and dropped afterwards.
/// Two <see cref="ApiInstance"/>s can share one database to simulate several production instances.
/// </summary>
public sealed class Db : IAsyncLifetime
{
    public static string ServerConnection =>
        Environment.GetEnvironmentVariable("TEST_POSTGRES")
        ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    public string Name { get; } = "fee_ledger_test_" + Guid.NewGuid().ToString("N")[..12];
    public string ConnectionString => new NpgsqlConnectionStringBuilder(ServerConnection) { Database = Name, MaxPoolSize = 30 }.ToString();

    public async Task InitializeAsync()
    {
        await using var conn = new NpgsqlConnection(ServerConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{Name}\"", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(ServerConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }
}

public sealed class ApiInstance : WebApplicationFactory<Program>
{
    private readonly string _cs;
    private readonly string? _redis;
    public FakeTimeProvider? Clock { get; }

    /// <param name="redis">Override the Redis connection (default: TEST_REDIS, or no cache).</param>
    public ApiInstance(string connectionString, FakeTimeProvider? clock = null, string? redis = null)
    {
        _cs = connectionString;
        Clock = clock;
        _redis = redis;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Postgres", _cs);
        builder.UseSetting("ConnectionStrings:Redis", _redis ?? Environment.GetEnvironmentVariable("TEST_REDIS") ?? "");
        // One Redis namespace per test database, so parallel test classes never share cached data.
        builder.UseSetting("Redis:KeyPrefix", $"test:{new Npgsql.NpgsqlConnectionStringBuilder(_cs).Database}:");
        builder.UseEnvironment("Testing");
        if (Clock is not null)
            builder.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock)));
    }
}

public static class Api
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<T> Read<T>(this HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<T>(Json))!;

    public static async Task<JsonElement> Problem(this HttpResponseMessage res) =>
        await res.Content.ReadFromJsonAsync<JsonElement>(Json);

    public static async Task<BranchDto> CreateBranch(this HttpClient c, string name, int? code = null)
    {
        var res = await c.PostAsJsonAsync("/branches", new { name, code });
        res.EnsureSuccessStatusCode();
        return await res.Read<BranchDto>();
    }

    public static async Task<ProgramDto> CreateProgram(this HttpClient c, string name, params (string Name, long Fee)[] courses)
    {
        var res = await c.PostAsJsonAsync("/programs", new { name, courses = courses.Select(x => new { name = x.Name, fee = x.Fee }) });
        res.EnsureSuccessStatusCode();
        return await res.Read<ProgramDto>();
    }

    public static async Task<StudentDetailDto> Admit(this HttpClient c, int branchId, ProgramDto program, decimal discount = 0, string? mobile = null, string? name = null)
    {
        var res = await c.PostAsJsonAsync("/students", new
        {
            name = name ?? "Student " + Guid.NewGuid().ToString("N")[..6],
            mobile = mobile ?? "017" + Random.Shared.Next(10_000_000, 99_999_999),
            branchId,
            programId = program.Id,
            courseIds = program.Courses.Select(x => x.Id),
            discountPercent = discount,
        });
        res.EnsureSuccessStatusCode();
        return await res.Read<StudentDetailDto>();
    }

    public static Task<HttpResponseMessage> Pay(this HttpClient c, int studentId, int branchId, decimal amount, string? receivedAt = null, Guid? key = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"/students/{studentId}/payments")
        {
            Content = JsonContent.Create(new { branchId, amount, receivedAt }),
        };
        if (key is not null) req.Headers.Add("Idempotency-Key", key.ToString());
        return c.SendAsync(req);
    }

    public static Task<HttpResponseMessage> Reverse(this HttpClient c, long paymentId, string reason = "Wrong amount", int? branchId = null, Guid? key = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"/payments/{paymentId}/reversal")
        {
            Content = JsonContent.Create(new { reason, branchId }),
        };
        if (key is not null) req.Headers.Add("Idempotency-Key", key.ToString());
        return c.SendAsync(req);
    }

    public static async Task<StudentDetailDto> Student(this HttpClient c, int id) =>
        await (await c.GetAsync($"/students/{id}")).Read<StudentDetailDto>();

    public static async Task<CollectionReportDto> Collections(this HttpClient c, int branchId, string date) =>
        await (await c.GetAsync($"/branches/{branchId}/collections?date={date}")).Read<CollectionReportDto>();

    /// <summary>Reads every receipt sequence of a branch straight from the database.</summary>
    public static async Task<List<long>> ReceiptSeqs(string cs, int branchId)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT receipt_seq FROM payments WHERE branch_id = @b ORDER BY receipt_seq", conn);
        cmd.Parameters.AddWithValue("b", branchId);
        var list = new List<long>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(r.GetInt64(0));
        return list;
    }
}
