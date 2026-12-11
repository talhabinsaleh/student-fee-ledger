using System.Net;
using FeeLedger.Api.Contracts;

namespace FeeLedger.Tests.Integration;

/// <summary>
/// The hard requirements: many cashiers, several app instances, the same student hit at the same moment.
/// Two API instances share one database here, exactly like two production pods behind a load balancer.
/// </summary>
[Collection("db")]
public class ConcurrencyTests : IAsyncLifetime
{
    private readonly Db _db = new();
    private ApiInstance _a = null!, _b = null!;
    private HttpClient _http1 = null!, _http2 = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _a = new ApiInstance(_db.ConnectionString);
        _http1 = _a.CreateClient();
        await _http1.GetAsync("/branches"); // first instance runs migrations
        _b = new ApiInstance(_db.ConnectionString);
        _http2 = _b.CreateClient();
    }

    public async Task DisposeAsync()
    {
        await _a.DisposeAsync();
        await _b.DisposeAsync();
        await _db.DisposeAsync();
    }

    private HttpClient Any(int i) => i % 2 == 0 ? _http1 : _http2;

    [Fact]
    public async Task Many_cashiers_paying_the_same_student_never_exceed_the_due()
    {
        var branch = await _http1.CreateBranch("Dhanmondi");
        var program = await _http1.CreateProgram("Concurrency", ("X", 10_000));
        var s = await _http1.Admit(branch.Id, program); // due 10,000

        // 60 cashiers press "take 1,000" at the same instant, spread over two instances. Only 10 can succeed.
        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Any(i).Pay(s.Id, branch.Id, 1000)));

        Assert.Equal(10, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(50, results.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
        var detail = await _http1.Student(s.Id);
        Assert.Equal(10_000, detail.TotalPaid);
        Assert.Equal(0, detail.Due);

        // Failed attempts did not burn receipt numbers: exactly 1..10.
        Assert.Equal(Enumerable.Range(1, 10).Select(i => (long)i), await Api.ReceiptSeqs(_db.ConnectionString, branch.Id));
    }

    [Fact]
    public async Task Receipts_stay_gapless_and_unique_under_mixed_success_and_failure()
    {
        var branch = await _http1.CreateBranch("Gulshan");
        var program = await _http1.CreateProgram("Gapless", ("X", 3000));
        var students = new List<StudentDetailDto>();
        for (var i = 0; i < 20; i++) students.Add(await _http1.Admit(branch.Id, program));

        // 20 students × 5 payments of 1,000 against a due of 3,000 → 60 succeed, 40 fail (422), all concurrently.
        var jobs = students.SelectMany(s => Enumerable.Range(0, 5).Select(i => (s.Id, i))).ToList();
        var results = await Task.WhenAll(jobs.Select((j, n) => Any(n).Pay(j.Id, branch.Id, 1000)));

        Assert.Equal(60, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(40, results.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));

        var seqs = await Api.ReceiptSeqs(_db.ConnectionString, branch.Id);
        Assert.Equal(Enumerable.Range(1, 60).Select(i => (long)i), seqs); // no gap, no duplicate
    }

    [Fact]
    public async Task Double_click_with_the_same_idempotency_key_creates_one_payment()
    {
        var branch = await _http1.CreateBranch("Banani");
        var program = await _http1.CreateProgram("Idempotent", ("X", 5000));
        var s = await _http1.Admit(branch.Id, program);
        var key = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Any(i).Pay(s.Id, branch.Id, 700, key: key)));
        Assert.All(results, r => Assert.True(r.IsSuccessStatusCode));
        var receipts = await Task.WhenAll(results.Select(r => r.Read<PaymentReceiptDto>()));
        Assert.Single(receipts.Select(r => r.Payment.ReceiptNo).Distinct());
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));

        var detail = await _http1.Student(s.Id);
        Assert.Single(detail.Payments);
        Assert.Equal(700, detail.TotalPaid);
    }

    [Fact]
    public async Task Concurrent_reversals_of_one_payment_reverse_it_once()
    {
        var branch = await _http1.CreateBranch("Motijheel");
        var program = await _http1.CreateProgram("Reverse once", ("X", 5000));
        var s = await _http1.Admit(branch.Id, program);
        var p = await (await _http1.Pay(s.Id, branch.Id, 2000)).Read<PaymentReceiptDto>();

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Any(i).Reverse(p.Payment.Id, $"Mistake {i}")));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(9, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(5000, (await _http1.Student(s.Id)).Due);
    }

    [Fact]
    public async Task Payments_and_reversals_racing_on_one_student_keep_the_balance_consistent()
    {
        var branch = await _http1.CreateBranch("Mohakhali");
        var program = await _http1.CreateProgram("Race", ("X", 20_000));
        var s = await _http1.Admit(branch.Id, program);
        var initial = new List<PaymentReceiptDto>();
        for (var i = 0; i < 5; i++) initial.Add(await (await _http1.Pay(s.Id, branch.Id, 1000)).Read<PaymentReceiptDto>());

        var tasks = new List<Task<HttpResponseMessage>>();
        tasks.AddRange(initial.Select((p, i) => Any(i).Reverse(p.Payment.Id)));
        tasks.AddRange(Enumerable.Range(0, 20).Select(i => Any(i + 1).Pay(s.Id, branch.Id, 1000)));
        await Task.WhenAll(tasks);

        var detail = await _http1.Student(s.Id);
        var live = detail.Payments.Where(p => !p.IsReversed).Sum(p => p.Amount);
        Assert.Equal(live, detail.TotalPaid);
        Assert.Equal(detail.TotalPayable - live, detail.Due);
        Assert.True(detail.Due >= 0);
        Assert.Equal(Enumerable.Range(1, detail.Payments.Count).Select(i => (long)i), await Api.ReceiptSeqs(_db.ConnectionString, branch.Id));
    }
}

[CollectionDefinition("db", DisableParallelization = false)]
public class DbCollection;
