using FeeLedger.Api.Contracts;
using FeeLedger.Api.Data;
using FeeLedger.Api.Domain;
using FeeLedger.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FeeLedger.Api.Services;

/// <summary>Admission, student list and the full student account.</summary>
public class StudentService(LedgerDbContext db, ICache cache, TimeProvider clock)
{
    public const int MaxPageSize = 200;

    public async Task<(StudentDetailDto Student, bool Replayed)> AdmitAsync(CreateStudentRequest req, Guid? idempotencyKey)
    {
        if (idempotencyKey is Guid key)
        {
            var existingId = await db.Students.Where(s => s.IdempotencyKey == key).Select(s => (int?)s.Id).FirstOrDefaultAsync();
            if (existingId is int id) return (await GetAsync(id), true);
        }

        var name = CatalogService.Clean(req.Name);
        var mobile = Mobile.Normalize(req.Mobile);
        var discount = req.DiscountPercent ?? 0m;
        var courseIds = req.CourseIds ?? new();

        var v = new Validator()
            .Check(name.Length > 0, "name", "Student name is required.")
            .Check(name.Length <= 150, "name", "Name can be at most 150 characters.")
            .Check(!string.IsNullOrWhiteSpace(req.Mobile), "mobile", "Mobile number is required.");
        if (!string.IsNullOrWhiteSpace(req.Mobile))
            v.Check(mobile is not null, "mobile", "Enter a valid Bangladeshi mobile number, e.g. 01712345678.");
        v.Check(req.BranchId is not null, "branchId", "Select a branch.")
         .Check(req.ProgramId is not null, "programId", "Select a program.")
         .Check(courseIds.Count > 0, "courseIds", "Select at least one course.")
         .Check(courseIds.Distinct().Count() == courseIds.Count, "courseIds", "A course is selected more than once.")
         .Check(discount is >= 0 and <= 100, "discountPercent", "Discount must be between 0 and 100 percent.")
         .Check(FeeCalculator.HasAtMostTwoDecimals(discount), "discountPercent", "Discount can have at most 2 digits after the decimal point.")
         .ThrowIfInvalid();

        var branchExists = await db.Branches.AnyAsync(b => b.Id == req.BranchId);
        var programExists = await db.Programs.AnyAsync(p => p.Id == req.ProgramId);
        v.Check(branchExists, "branchId", "This branch does not exist.")
         .Check(programExists, "programId", "This program does not exist.")
         .ThrowIfInvalid();

        var courses = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToListAsync();
        var wrong = courseIds.Where(id => courses.All(c => c.Id != id) || courses.First(c => c.Id == id).ProgramId != req.ProgramId).ToList();
        v.Check(wrong.Count == 0, "courseIds", $"These courses are not part of the selected program: {string.Join(", ", wrong)}.")
         .ThrowIfInvalid();

        var duplicate = await db.Students.AsNoTracking()
            .Where(s => s.Mobile == mobile && s.ProgramId == req.ProgramId && s.Name.ToLower() == name.ToLower())
            .Select(s => (int?)s.Id).FirstOrDefaultAsync();
        if (duplicate is int dupId)
            throw AppException.Conflict("duplicate_admission",
                $"{name} ({mobile}) is already admitted to this program (student #{dupId}).",
                new Dictionary<string, object?> { ["studentId"] = dupId });

        var ordered = courseIds.Select(id => courses.First(c => c.Id == id)).ToList();
        var fees = FeeCalculator.Calculate(ordered.Select(c => c.Fee), discount);

        var student = new Student
        {
            Name = name,
            Mobile = mobile!,
            BranchId = req.BranchId!.Value,
            ProgramId = req.ProgramId!.Value,
            DiscountPercent = discount,
            TotalFee = fees.TotalFee,
            DiscountAmount = fees.DiscountAmount,
            TotalPayable = fees.TotalPayable,
            PaidTotal = 0,
            IdempotencyKey = idempotencyKey,
            CreatedAt = clock.GetUtcNow(),
            // Fee snapshot: later PATCH /courses/{id} never changes what this student owes.
            Courses = ordered.Select(c => new StudentCourse { CourseId = c.Id, CourseName = c.Name, Fee = c.Fee }).ToList(),
        };
        db.Students.Add(student);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (idempotencyKey is not null &&
                                           ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Same Idempotency-Key raced in from a double click: return the admission that won.
            db.ChangeTracker.Clear();
            var winner = await db.Students.Where(s => s.IdempotencyKey == idempotencyKey).Select(s => s.Id).FirstAsync();
            return (await GetAsync(winner), true);
        }

        await cache.BumpGenerationAsync(CacheKeys.DueGeneration(student.BranchId));
        return (await GetAsync(student.Id), false);
    }

    public async Task<PagedResult<StudentSummaryDto>> ListAsync(string? search, int? branchId, int? programId, bool? hasDue, int page, int pageSize, string? sort = null)
    {
        sort = string.IsNullOrWhiteSpace(sort) ? "recent" : sort.Trim().ToLowerInvariant();
        new Validator().Check(sort is "recent" or "name" or "due", "sort", "Use one of: recent, name, due.").ThrowIfInvalid();
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var q = db.Students.AsNoTracking();
        if (branchId is int b) q = q.Where(s => s.BranchId == b);
        if (programId is int p) q = q.Where(s => s.ProgramId == p);
        if (hasDue == true) q = q.Where(s => s.TotalPayable > s.PaidTotal);
        if (hasDue == false) q = q.Where(s => s.TotalPayable == s.PaidTotal);

        var term = CatalogService.Clean(search);
        if (term.Length > 0)
        {
            var namePattern = "%" + EscapeLike(term) + "%";
            var digits = new string(term.Select(ch => ch is >= '০' and <= '৯' ? (char)('0' + (ch - '০')) : ch).Where(char.IsAsciiDigit).ToArray());
            var looksLikePhone = digits.Length >= 3 && term.All(ch => char.IsDigit(ch) || ch is ' ' or '-' or '+');
            if (looksLikePhone)
            {
                if (digits.StartsWith("880")) digits = digits[2..];
                var phonePattern = "%" + digits + "%";
                q = q.Where(s => EF.Functions.Like(s.Mobile, phonePattern));
            }
            else
            {
                q = q.Where(s => EF.Functions.ILike(s.Name, namePattern, "\\"));
            }
        }

        var total = await q.CountAsync();
        // Every order ends with the id, so paging is stable even when names or dues are equal.
        var ordered = sort switch
        {
            "name" => q.OrderBy(s => s.Name).ThenBy(s => s.Id),
            "due" => q.OrderByDescending(s => s.TotalPayable - s.PaidTotal).ThenByDescending(s => s.Id),
            _ => q.OrderByDescending(s => s.Id),
        };
        var rows = await ordered
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new StudentSummaryDto(
                s.Id, s.Name, s.Mobile,
                new BranchRefDto(s.Branch!.Id, s.Branch.Name, s.Branch.Code),
                new RefDto(s.Program!.Id, s.Program.Name),
                s.DiscountPercent, s.TotalFee, s.DiscountAmount, s.TotalPayable, s.PaidTotal, s.TotalPayable - s.PaidTotal,
                s.CreatedAt))
            .ToListAsync();

        return new PagedResult<StudentSummaryDto>(rows.Select(r => r with { AdmittedAt = DhakaTime.ToDhaka(r.AdmittedAt) }).ToList(), page, pageSize, total);
    }

    public async Task<StudentDetailDto> GetAsync(int id)
    {
        var s = await db.Students.AsNoTracking()
            .Include(x => x.Branch).Include(x => x.Program).Include(x => x.Courses)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound("Student", id);

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.StudentId == id)
            .Include(p => p.Branch).Include(p => p.Reversal)
            .OrderByDescending(p => p.ReceivedAt).ThenByDescending(p => p.Id)
            .ToListAsync();

        var branchIds = payments.Where(p => p.Reversal != null).Select(p => p.Reversal!.ReversedAtBranchId).Distinct().ToList();
        var branches = await db.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id);

        return new StudentDetailDto(
            s.Id, s.Name, s.Mobile, new BranchRefDto(s.Branch!.Id, s.Branch.Name, s.Branch.Code),
            new RefDto(s.Program!.Id, s.Program.Name), DhakaTime.ToDhaka(s.CreatedAt),
            Mappers.CourseLines(s),
            s.DiscountPercent, s.TotalFee, s.DiscountAmount, s.TotalPayable, s.PaidTotal, s.Due,
            payments.Select(p => Mappers.ToDto(p, p.Branch!, p.Reversal is null ? null : branches[p.Reversal.ReversedAtBranchId])).ToList());
    }

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}

public static class Mappers
{
    /// <summary>Course-wise fee, discount share and payable, from the admission-time snapshot.</summary>
    public static List<StudentCourseDto> CourseLines(Student s)
    {
        var courses = s.Courses.OrderBy(c => c.CourseId).ToList();
        var shares = FeeCalculator.SplitDiscount(courses.Select(c => c.Fee).ToList(), s.DiscountAmount);
        return courses.Select((c, i) => new StudentCourseDto(c.CourseId, c.CourseName, c.Fee, shares[i], c.Fee - shares[i])).ToList();
    }

    public static BranchRefDto Ref(Branch b) => new(b.Id, b.Name, b.Code);

    public static PaymentDto ToDto(Payment p, Branch branch, Branch? reversedAt) => new(
        p.Id, p.ReceiptNo, p.StudentId, p.Amount, DhakaTime.ToDhaka(p.ReceivedAt), DhakaTime.ToDhaka(p.CreatedAt), Ref(branch),
        p.Reversal is not null,
        p.Reversal is null ? null : new ReversalDto(p.Reversal.Id, p.Reversal.Reason, DhakaTime.ToDhaka(p.Reversal.ReversedAt), Ref(reversedAt!)));
}
