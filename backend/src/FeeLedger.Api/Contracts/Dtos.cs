namespace FeeLedger.Api.Contracts;

// Requests use nullable/decimal fields on purpose: a missing field or 100.5 taka becomes a clear 422 with a
// field-level message instead of a generic JSON-binding 400.

public record CreateBranchRequest(string? Name, int? Code);
public record BranchDto(int Id, string Name, int Code, DateTimeOffset CreatedAt);

public record CreateCourseRequest(string? Name, decimal? Fee);
public record CreateProgramRequest(string? Name, List<CreateCourseRequest>? Courses);
public record CourseDto(int Id, int ProgramId, string Name, long Fee, DateTimeOffset UpdatedAt);
public record ProgramDto(int Id, string Name, DateTimeOffset CreatedAt, List<CourseDto> Courses);

public record UpdateCourseFeeRequest(decimal? Fee);
public record CourseFeeChangeDto(long OldFee, long NewFee, DateTimeOffset ChangedAt);
public record CourseWithHistoryDto(int Id, int ProgramId, string Name, long Fee, DateTimeOffset UpdatedAt, List<CourseFeeChangeDto> History);

public record CreateStudentRequest(string? Name, string? Mobile, int? BranchId, int? ProgramId, List<int>? CourseIds, decimal? DiscountPercent);

/// <param name="CourseId">Course id.</param>
/// <param name="Name">Course name at admission.</param>
/// <param name="Fee">Fee at admission (frozen).</param>
/// <param name="Discount">This course's share of the total discount (the shares always add up to the total).</param>
/// <param name="Payable">Fee − Discount for this course.</param>
public record StudentCourseDto(int CourseId, string Name, long Fee, long Discount, long Payable);
public record RefDto(int Id, string Name);
public record BranchRefDto(int Id, string Name, int Code);

public record StudentSummaryDto(
    int Id, string Name, string Mobile, BranchRefDto Branch, RefDto Program,
    decimal DiscountPercent, long TotalFee, long DiscountAmount, long TotalPayable, long TotalPaid, long Due,
    DateTimeOffset AdmittedAt);

public record PagedResult<T>(List<T> Items, int Page, int PageSize, int TotalCount);

public record ReversalDto(long Id, string Reason, DateTimeOffset ReversedAt, BranchRefDto ReversedAtBranch);

public record PaymentDto(
    long Id, string ReceiptNo, int StudentId, long Amount, DateTimeOffset ReceivedAt, DateTimeOffset CreatedAt,
    BranchRefDto Branch, bool IsReversed, ReversalDto? Reversal);

public record StudentDetailDto(
    int Id, string Name, string Mobile, BranchRefDto Branch, RefDto Program, DateTimeOffset AdmittedAt,
    List<StudentCourseDto> Courses, decimal DiscountPercent,
    long TotalFee, long DiscountAmount, long TotalPayable, long TotalPaid, long Due,
    List<PaymentDto> Payments);

public record CreatePaymentRequest(int? BranchId, decimal? Amount, string? ReceivedAt);

/// <summary>Returned by POST /students/{id}/payments: the receipt plus the student's new balance.</summary>
public record PaymentReceiptDto(
    PaymentDto Payment, string StudentName, string StudentMobile, string ProgramName,
    long TotalPayable, long TotalPaid, long Due);

public record CreateReversalRequest(string? Reason, int? BranchId);
public record ReversalResultDto(ReversalDto Reversal, PaymentDto Payment, long TotalPayable, long TotalPaid, long Due);

public record CollectionPaymentLine(long PaymentId, string ReceiptNo, int StudentId, string StudentName, long Amount, DateTimeOffset ReceivedAt, DateTimeOffset CreatedAt, bool EnteredLater);
public record CollectionReversalLine(long ReversalId, long PaymentId, string ReceiptNo, int StudentId, string StudentName, long Amount, DateTimeOffset PaymentReceivedAt, DateTimeOffset ReversedAt, string Reason, BranchRefDto ReversedAtBranch);
public record CollectionTotals(int PaymentCount, long PaymentTotal, int ReversalCount, long ReversalTotal, long NetCollection);
public record CollectionReportDto(BranchRefDto Branch, string Date, string TimeZone, DateTimeOffset GeneratedAt,
    List<CollectionPaymentLine> Payments, List<CollectionReversalLine> Reversals, CollectionTotals Totals);

public record DueByProgramLine(int ProgramId, string ProgramName, int StudentCount, int StudentsWithDue, long TotalPayable, long TotalPaid, long TotalDue);
public record DueReportDto(BranchRefDto Branch, DateTimeOffset GeneratedAt, List<DueByProgramLine> Programs,
    int StudentCount, int StudentsWithDue, long TotalPayable, long TotalPaid, long TotalDue);
