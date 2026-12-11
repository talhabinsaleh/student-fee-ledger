using System.Net;
using System.Net.Http.Json;
using FeeLedger.Api.Contracts;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace FeeLedger.Tests.Integration;

[Collection("db")]
public class LedgerFlowTests : IAsyncLifetime
{
    private readonly Db _db = new();
    private FakeTimeProvider _clock = null!;
    private ApiInstance _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        // 2026-12-12 10:00 in Dhaka
        _clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 4, 0, 0, TimeSpan.Zero));
        _app = new ApiInstance(_db.ConnectionString, _clock);
        _http = _app.CreateClient();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Admission_freezes_fees_and_applies_half_up_discount()
    {
        var branch = await _http.CreateBranch("Dhanmondi");
        var program = await _http.CreateProgram("Web Development - Spring 2027 Batch", ("Frontend", 300), ("Backend", 200));

        var s = await _http.Admit(branch.Id, program, discount: 17.5m); // 500 × 17.5% = 87.5 → 88
        Assert.Equal(500, s.TotalFee);
        Assert.Equal(88, s.DiscountAmount);
        Assert.Equal(412, s.TotalPayable);
        Assert.Equal(412, s.Due);
        Assert.Equal(2, s.Courses.Count);

        // Fee change after admission must not touch the admitted student.
        var patch = await _http.PatchAsJsonAsync($"/courses/{program.Courses[0].Id}", new { fee = 1000 });
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        var after = await _http.Student(s.Id);
        Assert.Equal(300, after.Courses.Single(c => c.CourseId == program.Courses[0].Id).Fee);
        Assert.Equal(412, after.TotalPayable);
        Assert.Equal(412, after.Due);

        // …but a new admission uses the new fee, and the catalogue shows it.
        var s2 = await _http.Admit(branch.Id, program);
        Assert.Equal(1200, s2.TotalPayable);
        var programs = await (await _http.GetAsync("/programs")).Read<List<ProgramDto>>();
        Assert.Equal(1000, programs.Single().Courses.Single(c => c.Name == "Frontend").Fee);
    }

    [Fact]
    public async Task Payment_cannot_exceed_due_and_reversal_restores_it()
    {
        var branch = await _http.CreateBranch("Mirpur");
        var program = await _http.CreateProgram("Data Science", ("Python", 10000));
        var s = await _http.Admit(branch.Id, program, discount: 15); // payable 8500

        var first = await _http.Pay(s.Id, branch.Id, 5000);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var receipt = await first.Read<PaymentReceiptDto>();
        Assert.Equal(3500, receipt.Due);
        Assert.Equal($"{branch.Code}0000001", receipt.Payment.ReceiptNo);

        var over = await _http.Pay(s.Id, branch.Id, 3501);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, over.StatusCode);
        Assert.Equal("amount_exceeds_due", (await over.Problem()).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.Created, (await _http.Pay(s.Id, branch.Id, 3500)).StatusCode);
        var none = await _http.Pay(s.Id, branch.Id, 1);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.StatusCode);

        var rev = await _http.Reverse(receipt.Payment.Id, "Wrong student");
        Assert.Equal(HttpStatusCode.Created, rev.StatusCode);
        Assert.Equal(5000, (await rev.Read<ReversalResultDto>()).Due);

        var again = await _http.Reverse(receipt.Payment.Id, "Again");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var detail = await _http.Student(s.Id);
        Assert.Equal(3500, detail.TotalPaid);
        Assert.Equal(5000, detail.Due);
        Assert.Equal(2, detail.Payments.Count);
        Assert.True(detail.Payments.Single(p => p.Id == receipt.Payment.Id).IsReversed);

        // The reversed receipt number is never handed out again: the next one continues the sequence.
        var next = await (await _http.Pay(s.Id, branch.Id, 100)).Read<PaymentReceiptDto>();
        Assert.Equal($"{branch.Code}0000003", next.Payment.ReceiptNo);
    }

    [Fact]
    public async Task Receipt_numbers_are_per_branch_and_identify_the_branch()
    {
        var a = await _http.CreateBranch("Uttara");
        var b = await _http.CreateBranch("Chattogram", code: 450);
        var program = await _http.CreateProgram("Networking", ("CCNA", 5000));
        var s = await _http.Admit(a.Id, program);

        var r1 = await (await _http.Pay(s.Id, a.Id, 100)).Read<PaymentReceiptDto>();
        var r2 = await (await _http.Pay(s.Id, b.Id, 100)).Read<PaymentReceiptDto>(); // paid at another branch
        var r3 = await (await _http.Pay(s.Id, a.Id, 100)).Read<PaymentReceiptDto>();

        Assert.Equal($"{a.Code}0000001", r1.Payment.ReceiptNo);
        Assert.Equal("4500000001", r2.Payment.ReceiptNo);
        Assert.Equal(b.Id, r2.Payment.Branch.Id);
        Assert.Equal($"{a.Code}0000002", r3.Payment.ReceiptNo);
    }

    [Fact]
    public async Task Collection_report_uses_Dhaka_days_and_reversal_day()
    {
        var branch = await _http.CreateBranch("Sylhet");
        var other = await _http.CreateBranch("Khulna");
        var program = await _http.CreateProgram("Graphics", ("Photoshop", 4000));
        var s = await _http.Admit(branch.Id, program);

        // 2026-12-12 10:00 Dhaka: normal payment.
        var p1 = await (await _http.Pay(s.Id, branch.Id, 1000)).Read<PaymentReceiptDto>();
        // Back-dated: received 2026-12-11 23:30 Dhaka (= 17:30Z on the 11th), entered on the 12th.
        var p2 = await (await _http.Pay(s.Id, branch.Id, 500, "2026-12-11T23:30:00+06:00")).Read<PaymentReceiptDto>();
        // 00:15 Dhaka on the 12th is still the 12th even though it is the 11th in UTC.
        var p3 = await (await _http.Pay(s.Id, branch.Id, 200, "2026-12-11T18:15:00Z")).Read<PaymentReceiptDto>();

        var day11 = await _http.Collections(branch.Id, "2026-12-11");
        Assert.Equal(500, day11.Totals.PaymentTotal);
        Assert.True(day11.Payments.Single().EnteredLater);

        var day12 = await _http.Collections(branch.Id, "2026-12-12");
        Assert.Equal(1200, day12.Totals.PaymentTotal);
        Assert.Equal(2, day12.Totals.PaymentCount);

        // Next day, a cashier at ANOTHER branch reverses the 12th's payment.
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(HttpStatusCode.Created, (await _http.Reverse(p1.Payment.Id, "Typed wrong amount", other.Id)).StatusCode);

        // The 12th does not change…
        var day12Again = await _http.Collections(branch.Id, "2026-12-12");
        Assert.Equal(1200, day12Again.Totals.NetCollection);
        Assert.Empty(day12Again.Reversals);

        // …the reversal is counted on the 13th under the ORIGINAL payment's branch, not the reversing branch.
        var day13 = await _http.Collections(branch.Id, "2026-12-13");
        Assert.Equal(0, day13.Totals.PaymentTotal);
        Assert.Equal(1000, day13.Totals.ReversalTotal);
        Assert.Equal(-1000, day13.Totals.NetCollection);
        Assert.Equal(other.Id, day13.Reversals.Single().ReversedAtBranch.Id);
        Assert.Equal(0, (await _http.Collections(other.Id, "2026-12-13")).Totals.ReversalCount);
        _ = p3;
    }

    [Fact]
    public async Task Future_received_at_is_rejected()
    {
        var branch = await _http.CreateBranch("Rajshahi");
        var program = await _http.CreateProgram("Office", ("Excel", 1000));
        var s = await _http.Admit(branch.Id, program);

        var future = await _http.Pay(s.Id, branch.Id, 100, _clock.GetUtcNow().AddMinutes(1).ToString("O"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, future.StatusCode);
        Assert.True((await future.Problem()).GetProperty("errors").TryGetProperty("receivedAt", out _));

        // Offset-less input is Dhaka time: 09:59 Dhaka is one minute ago.
        var ok = await _http.Pay(s.Id, branch.Id, 100, "2026-12-12T09:59");
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        var tooLate = await _http.Pay(s.Id, branch.Id, 100, "2026-12-12T10:01");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLate.StatusCode);
    }

    [Theory]
    [InlineData("{\"branchId\":1,\"amount\":100.5}", "amount")]
    [InlineData("{\"branchId\":1,\"amount\":0}", "amount")]
    [InlineData("{\"branchId\":1,\"amount\":-5}", "amount")]
    [InlineData("{\"branchId\":1}", "amount")]
    [InlineData("{\"amount\":100}", "branchId")]
    [InlineData("{\"branchId\":1,\"amount\":100,\"receivedAt\":\"not a date\"}", "receivedAt")]
    public async Task Invalid_payment_input_is_422_with_field_errors(string body, string field)
    {
        var branch = await _http.CreateBranch("Barishal");
        var program = await _http.CreateProgram("Basics", ("Computer", 1000));
        var s = await _http.Admit(branch.Id, program);
        body = body.Replace("\"branchId\":1", $"\"branchId\":{branch.Id}");

        var res = await _http.PostAsync($"/students/{s.Id}/payments", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.True((await res.Problem()).GetProperty("errors").TryGetProperty(field, out _));
    }

    [Theory]
    [InlineData(15.555, "discountPercent")]
    [InlineData(-1, "discountPercent")]
    [InlineData(100.5, "discountPercent")]
    public async Task Invalid_admission_is_422(double discount, string field)
    {
        var branch = await _http.CreateBranch("Cumilla");
        var program = await _http.CreateProgram("Design", ("Figma", 1000));
        var res = await _http.PostAsJsonAsync("/students", new
        {
            name = "Rahim", mobile = "01712345678", branchId = branch.Id, programId = program.Id,
            courseIds = new[] { program.Courses[0].Id }, discountPercent = (decimal)discount,
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.True((await res.Problem()).GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task Courses_from_another_program_and_bad_mobile_are_rejected()
    {
        var branch = await _http.CreateBranch("Gazipur");
        var p1 = await _http.CreateProgram("P1", ("A", 1000));
        var p2 = await _http.CreateProgram("P2", ("B", 1000));
        var res = await _http.PostAsJsonAsync("/students", new
        {
            name = "Karim", mobile = "12345", branchId = branch.Id, programId = p1.Id, courseIds = new[] { p2.Courses[0].Id },
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        var errors = (await res.Problem()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("mobile", out _));
    }

    [Fact]
    public async Task Missing_things_are_404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/students/999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.Reverse(999999)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PatchAsJsonAsync("/courses/999999", new { fee = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/branches/999999/collections?date=2026-12-12")).StatusCode);
    }

    [Fact]
    public async Task List_sorts_by_name_or_due_and_rejects_unknown_sort()
    {
        var branch = await _http.CreateBranch("Sort Branch");
        var program = await _http.CreateProgram("Sort", ("X", 1000));
        var b = await _http.Admit(branch.Id, program, name: "Bashir");
        var a = await _http.Admit(branch.Id, program, name: "Anika", mobile: "01811000001");
        var c = await _http.Admit(branch.Id, program, name: "Chandni", mobile: "01811000002");
        await _http.Pay(a.Id, branch.Id, 900);
        await _http.Pay(c.Id, branch.Id, 300);

        async Task<string[]> Names(string sort) =>
            (await (await _http.GetAsync($"/students?branchId={branch.Id}&sort={sort}")).Read<PagedResult<StudentSummaryDto>>())
            .Items.Select(x => x.Name).ToArray();

        Assert.Equal(new[] { "Anika", "Bashir", "Chandni" }, await Names("name"));
        Assert.Equal(new[] { "Bashir", "Chandni", "Anika" }, await Names("due"));        // 1000, 700, 100
        Assert.Equal(new[] { "Chandni", "Anika", "Bashir" }, await Names("recent"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _http.GetAsync("/students?sort=salary")).StatusCode);
    }

    [Fact]
    public async Task Search_by_name_or_mobile()
    {
        var branch = await _http.CreateBranch("Narayanganj");
        var program = await _http.CreateProgram("Search", ("X", 1000));
        await _http.Admit(branch.Id, program, name: "Abdur Rahman", mobile: "01811111111");
        await _http.Admit(branch.Id, program, name: "Fatema Akter", mobile: "01922222222");

        var byName = await (await _http.GetAsync("/students?search=rahm")).Read<PagedResult<StudentSummaryDto>>();
        Assert.Equal("Abdur Rahman", byName.Items.Single().Name);
        var byMobile = await (await _http.GetAsync("/students?search=019222")).Read<PagedResult<StudentSummaryDto>>();
        Assert.Equal("Fatema Akter", byMobile.Items.Single().Name);
        var byIntl = await (await _http.GetAsync("/students?search=%2B8801811111111")).Read<PagedResult<StudentSummaryDto>>();
        Assert.Single(byIntl.Items);
    }

    [Fact]
    public async Task Ledger_rows_cannot_be_edited_or_deleted_even_with_sql()
    {
        var branch = await _http.CreateBranch("Bogura");
        var program = await _http.CreateProgram("Immutable", ("X", 1000));
        var s = await _http.Admit(branch.Id, program);
        var p = await (await _http.Pay(s.Id, branch.Id, 100)).Read<PaymentReceiptDto>();

        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        foreach (var sql in new[]
                 {
                     $"UPDATE payments SET amount = 1 WHERE id = {p.Payment.Id}",
                     $"DELETE FROM payments WHERE id = {p.Payment.Id}",
                     $"UPDATE students SET total_payable = 1, total_fee = 1, discount_amount = 0 WHERE id = {s.Id}",
                     $"UPDATE students SET paid_total = 5000 WHERE id = {s.Id}", // over payable → CHECK fails
                 })
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        }
    }

    [Fact]
    public async Task Branch_due_report_groups_by_program()
    {
        var branch = await _http.CreateBranch("Mymensingh");
        var web = await _http.CreateProgram("Web", ("HTML", 1000));
        var dsa = await _http.CreateProgram("DSA", ("C++", 2000));
        var a = await _http.Admit(branch.Id, web);
        await _http.Admit(branch.Id, web);
        await _http.Admit(branch.Id, dsa);
        await _http.Pay(a.Id, branch.Id, 1000);

        var report = await (await _http.GetAsync($"/branches/{branch.Id}/dues")).Read<DueReportDto>();
        Assert.Equal(3000, report.TotalDue);
        Assert.Equal(1000, report.Programs.Single(p => p.ProgramId == web.Id).TotalDue);
        Assert.Equal(1, report.Programs.Single(p => p.ProgramId == web.Id).StudentsWithDue);
        Assert.Equal(2000, report.Programs.Single(p => p.ProgramId == dsa.Id).TotalDue);
    }
}
