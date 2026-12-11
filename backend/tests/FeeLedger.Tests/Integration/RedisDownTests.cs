using System.Net;
using FeeLedger.Api.Contracts;

namespace FeeLedger.Tests.Integration;

/// <summary>Redis is only a cache: with Redis unreachable every feature must still work (fail-open).</summary>
[Collection("db")]
public class RedisDownTests : IAsyncLifetime
{
    private readonly Db _db = new();
    private ApiInstance _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        // Nothing listens on port 1: every Redis call fails immediately.
        _app = new ApiInstance(_db.ConnectionString, redis: "localhost:1,connectTimeout=200");
        _http = _app.CreateClient();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Everything_works_when_Redis_is_down()
    {
        var branch = await _http.CreateBranch("No Cache Branch");
        var program = await _http.CreateProgram("No Cache Program", ("X", 5000));
        Assert.Single(await (await _http.GetAsync("/branches")).Read<List<BranchDto>>());
        Assert.Single(await (await _http.GetAsync("/programs")).Read<List<ProgramDto>>());

        var s = await _http.Admit(branch.Id, program);
        var pay = await _http.Pay(s.Id, branch.Id, 2000);
        Assert.Equal(HttpStatusCode.Created, pay.StatusCode);
        var report = await (await _http.GetAsync($"/branches/{branch.Id}/collections")).Read<CollectionReportDto>();
        Assert.Equal(2000, report.Totals.NetCollection);
        var dues = await (await _http.GetAsync($"/branches/{branch.Id}/dues")).Read<DueReportDto>();
        Assert.Equal(3000, dues.TotalDue);
    }
}
