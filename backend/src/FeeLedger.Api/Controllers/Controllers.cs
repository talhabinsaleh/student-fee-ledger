using System.Globalization;
using FeeLedger.Api.Contracts;
using FeeLedger.Api.Domain;
using FeeLedger.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace FeeLedger.Api.Controllers;

[ApiController]
[Produces("application/json")]
public abstract class LedgerController : ControllerBase
{
    /// <summary>
    /// Optional <c>Idempotency-Key</c> header (a UUID). The UI sends one per form submission, so a double click or a
    /// retried request returns the first result instead of creating a second payment/reversal/admission.
    /// </summary>
    protected Guid? IdempotencyKey()
    {
        if (!Request.Headers.TryGetValue("Idempotency-Key", out var raw) || string.IsNullOrWhiteSpace(raw)) return null;
        if (Guid.TryParse(raw.ToString(), out var key)) return key;
        throw new AppException(StatusCodes.Status422UnprocessableEntity, "validation_failed", "Idempotency-Key must be a UUID.",
            new Dictionary<string, string[]> { ["Idempotency-Key"] = new[] { "Must be a UUID." } });
    }

    protected ActionResult<T> CreatedOrReplayed<T>(string location, T body, bool replayed)
    {
        if (replayed)
        {
            Response.Headers["Idempotent-Replayed"] = "true";
            return Ok(body);
        }
        return Created(location, body);
    }
}

[Route("branches")]
public class BranchesController(CatalogService catalog, ReportService reports, TimeProvider clock) : LedgerController
{
    /// <summary>1. Create a branch. Code is optional (auto-assigned from 101); it prefixes every receipt number.</summary>
    [HttpPost]
    [ProducesResponseType<BranchDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<BranchDto>> Create(CreateBranchRequest req)
    {
        var b = await catalog.CreateBranchAsync(req);
        return Created($"/branches/{b.Id}", b);
    }

    /// <summary>2. All branches.</summary>
    [HttpGet]
    public Task<List<BranchDto>> List() => catalog.ListBranchesAsync();

    /// <summary>11. Daily collection report. <c>date</c> is a Dhaka calendar day (YYYY-MM-DD); defaults to today in Dhaka.</summary>
    [HttpGet("{branchId:int}/collections")]
    public async Task<CollectionReportDto> Collections(int branchId, [FromQuery] string? date)
    {
        DateOnly day;
        if (string.IsNullOrWhiteSpace(date)) day = DhakaTime.Today(clock.GetUtcNow());
        else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
                 || day < new DateOnly(2000, 1, 1) || day > new DateOnly(2100, 12, 31))
            throw new AppException(StatusCodes.Status422UnprocessableEntity, "validation_failed", "Date must look like YYYY-MM-DD.",
                new Dictionary<string, string[]> { ["date"] = new[] { "Use a date between 2000-01-01 and 2100-12-31 in the format YYYY-MM-DD, e.g. 2026-12-12." } });
        return await reports.CollectionsAsync(branchId, day);
    }

    /// <summary>Bonus: total due of students admitted at this branch, by program.</summary>
    [HttpGet("{branchId:int}/dues")]
    public Task<DueReportDto> Dues(int branchId) => reports.DuesAsync(branchId);
}

[Route("programs")]
public class ProgramsController(CatalogService catalog) : LedgerController
{
    /// <summary>3. Create a program together with its courses.</summary>
    [HttpPost]
    [ProducesResponseType<ProgramDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ProgramDto>> Create(CreateProgramRequest req)
    {
        var p = await catalog.CreateProgramAsync(req);
        return Created($"/programs/{p.Id}", p);
    }

    /// <summary>4. All programs with their courses and current fees.</summary>
    [HttpGet]
    public Task<List<ProgramDto>> List() => catalog.ListProgramsAsync();
}

[Route("courses")]
public class CoursesController(CatalogService catalog) : LedgerController
{
    /// <summary>5. Change a course's fee. Students admitted earlier keep the fee they were admitted with.</summary>
    [HttpPatch("{courseId:int}")]
    public Task<CourseWithHistoryDto> UpdateFee(int courseId, UpdateCourseFeeRequest req) => catalog.UpdateCourseFeeAsync(courseId, req);

    /// <summary>Fee change history of a course (audit).</summary>
    [HttpGet("{courseId:int}/fee-history")]
    public Task<List<CourseFeeChangeDto>> History(int courseId) => catalog.CourseHistoryAsync(courseId);
}

[Route("students")]
public class StudentsController(StudentService students, PaymentService payments) : LedgerController
{
    /// <summary>6. Admit a student: name, mobile, branch, program, courses, discount %. Fees are frozen at this moment.</summary>
    [HttpPost]
    [ProducesResponseType<StudentDetailDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<StudentDetailDto>> Admit(CreateStudentRequest req)
    {
        var (s, replayed) = await students.AdmitAsync(req, IdempotencyKey());
        return CreatedOrReplayed($"/students/{s.Id}", s, replayed);
    }

    /// <summary>7. Students with payable, paid and due. Search by name or mobile; filter by branch/program/has-due;
    /// <c>sort</c> = recent (default) | name | due (largest first); paged.</summary>
    [HttpGet]
    public Task<PagedResult<StudentSummaryDto>> List(
        [FromQuery] string? search, [FromQuery] int? branchId, [FromQuery] int? programId, [FromQuery] bool? hasDue,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, [FromQuery] string? sort = null)
        => students.ListAsync(search, branchId, programId, hasDue, page, pageSize, sort);

    /// <summary>8. Full account of one student: course-wise fees, discount, payable, paid, due, payments and reversals.</summary>
    [HttpGet("{studentId:int}")]
    public Task<StudentDetailDto> Get(int studentId) => students.GetAsync(studentId);

    /// <summary>9. Take a payment at the cashier's branch. 422 if it is more than the due. Returns the receipt.</summary>
    [HttpPost("{studentId:int}/payments")]
    [ProducesResponseType<PaymentReceiptDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<PaymentReceiptDto>> Pay(int studentId, CreatePaymentRequest req)
    {
        var (receipt, replayed) = await payments.TakePaymentAsync(studentId, req, IdempotencyKey());
        return CreatedOrReplayed($"/payments/{receipt.Payment.Id}", receipt, replayed);
    }
}

[Route("payments")]
public class PaymentsController(PaymentService payments) : LedgerController
{
    /// <summary>10. Reverse a payment (with a reason). A payment can be reversed only once; the second time is 409.</summary>
    [HttpPost("{paymentId:long}/reversal")]
    [ProducesResponseType<ReversalResultDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ReversalResultDto>> Reverse(long paymentId, CreateReversalRequest req)
    {
        var (result, replayed) = await payments.ReverseAsync(paymentId, req, IdempotencyKey());
        return CreatedOrReplayed($"/payments/{paymentId}/reversal", result, replayed);
    }
}
