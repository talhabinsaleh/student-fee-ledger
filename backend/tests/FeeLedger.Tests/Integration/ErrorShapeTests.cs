using System.Net;
using System.Text;
using System.Text.Json;

namespace FeeLedger.Tests.Integration;

/// <summary>Every failure, including ones the framework produces itself, is problem+json with a stable code. No 500s on odd input.</summary>
[Collection("db")]
public class ErrorShapeTests : IAsyncLifetime
{
    private readonly Db _db = new();
    private ApiInstance _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _app = new ApiInstance(_db.ConnectionString);
        _http = _app.CreateClient();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static async Task<string> CodeOf(HttpResponseMessage r)
    {
        Assert.Equal("application/problem+json", r.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("detail").GetString()));
        return doc.RootElement.GetProperty("code").GetString()!;
    }

    [Theory]
    [InlineData("GET", "/no-such-route", null, null, HttpStatusCode.NotFound, "not_found")]
    [InlineData("GET", "/students/abc", null, null, HttpStatusCode.NotFound, "not_found")]
    [InlineData("DELETE", "/branches", null, null, HttpStatusCode.MethodNotAllowed, "method_not_allowed")]
    [InlineData("POST", "/branches", "name=x", "text/plain", HttpStatusCode.UnsupportedMediaType, "unsupported_media_type")]
    [InlineData("POST", "/branches", "{\"name\": ", "application/json", HttpStatusCode.BadRequest, "bad_request")]
    public async Task Framework_errors_use_the_same_problem_shape(string method, string path, string? body, string? type, HttpStatusCode status, string code)
    {
        var req = new HttpRequestMessage(new HttpMethod(method), path);
        if (body != null) req.Content = new StringContent(body, Encoding.UTF8, type!);
        var r = await _http.SendAsync(req);
        Assert.Equal(status, r.StatusCode);
        Assert.Equal(code, await CodeOf(r));
    }

    [Theory]
    [InlineData("0001-01-01")]
    [InlineData("9999-12-31")]
    [InlineData("2026-02-30")]
    public async Task Out_of_range_report_dates_are_422_not_500(string date)
    {
        var b = await _http.CreateBranch("Range Branch");
        var r = await _http.GetAsync($"/branches/{b.Id}/collections?date={date}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        Assert.Equal("validation_failed", await CodeOf(r));
    }

    [Fact]
    public async Task Control_characters_in_names_are_cleaned()
    {
        var b = await _http.CreateBranch("Bad\u0007\tName\n");
        Assert.Equal("Bad Name", b.Name);
    }
}
