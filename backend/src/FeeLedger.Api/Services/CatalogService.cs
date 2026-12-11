using FeeLedger.Api.Contracts;
using FeeLedger.Api.Data;
using FeeLedger.Api.Domain;
using FeeLedger.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FeeLedger.Api.Services;

/// <summary>Branches, programs and courses (the admin "Setup" screen).</summary>
public class CatalogService(LedgerDbContext db, ICache cache, TimeProvider clock)
{
    private static readonly TimeSpan CatalogTtl = TimeSpan.FromMinutes(10);

    public const long MaxFee = 10_000_000; // 1 crore taka per course is a generous sanity limit

    // ---------- Branches ----------

    public Task<List<BranchDto>> ListBranchesAsync() =>
        cache.GetOrCreateAsync(CacheKeys.Branches, CatalogTtl, () =>
            db.Branches.AsNoTracking().OrderBy(b => b.Code)
                .Select(b => new BranchDto(b.Id, b.Name, b.Code, b.CreatedAt)).ToListAsync());

    public async Task<BranchDto> CreateBranchAsync(CreateBranchRequest req)
    {
        var name = Clean(req.Name);
        new Validator()
            .Check(name.Length > 0, "name", "Branch name is required.")
            .Check(name.Length <= 100, "name", "Branch name can be at most 100 characters.")
            .Check(req.Code is null or (>= ReceiptNumber.MinBranchCode and <= ReceiptNumber.MaxBranchCode),
                "code", $"Branch code must be a 3-digit number between {ReceiptNumber.MinBranchCode} and {ReceiptNumber.MaxBranchCode}.")
            .ThrowIfInvalid();

        if (await db.Branches.AnyAsync(b => b.Name.ToLower() == name.ToLower()))
            throw AppException.Conflict("branch_name_taken", $"A branch named \"{name}\" already exists.");

        await using var tx = await db.Database.BeginTransactionAsync();
        // Serialise branch creation so two admins cannot pick the same automatic code at the same time.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('feeledger:create-branch'))");

        int code;
        if (req.Code is int wanted)
        {
            if (await db.Branches.AnyAsync(b => b.Code == wanted))
                throw AppException.Conflict("branch_code_taken", $"Branch code {wanted} is already used.");
            code = wanted;
        }
        else
        {
            var max = await db.Branches.MaxAsync(b => (int?)b.Code) ?? ReceiptNumber.MinBranchCode - 1;
            code = max + 1;
            if (code > ReceiptNumber.MaxBranchCode)
            {
                // Fill the lowest free code instead (e.g. after codes were chosen by hand).
                var used = (await db.Branches.Select(b => b.Code).ToListAsync()).ToHashSet();
                code = Enumerable.Range(ReceiptNumber.MinBranchCode, ReceiptNumber.MaxBranchCode - ReceiptNumber.MinBranchCode + 1)
                    .FirstOrDefault(c => !used.Contains(c));
                if (code == 0) throw AppException.Conflict("branch_codes_exhausted", "All branch codes (101–999) are in use.");
            }
        }

        var branch = new Branch { Name = name, Code = code, CreatedAt = clock.GetUtcNow() };
        db.Branches.Add(branch);
        try
        {
            await db.SaveChangesAsync();
            db.ReceiptCounters.Add(new BranchReceiptCounter { BranchId = branch.Id, LastSeq = 0 });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw AppException.Conflict("branch_name_taken", $"A branch named \"{name}\" or code {code} already exists.");
        }

        await cache.RemoveAsync(CacheKeys.Branches);
        return new BranchDto(branch.Id, branch.Name, branch.Code, DhakaTime.ToDhaka(branch.CreatedAt));
    }

    // ---------- Programs & courses ----------

    public Task<List<ProgramDto>> ListProgramsAsync() =>
        cache.GetOrCreateAsync(CacheKeys.Programs, CatalogTtl, async () =>
        {
            var programs = await db.Programs.AsNoTracking().Include(p => p.Courses)
                .OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync();
            return programs.Select(ToDto).ToList();
        });

    public async Task<ProgramDto> CreateProgramAsync(CreateProgramRequest req)
    {
        var name = Clean(req.Name);
        var v = new Validator()
            .Check(name.Length > 0, "name", "Program name is required.")
            .Check(name.Length <= 150, "name", "Program name can be at most 150 characters.")
            .Check(req.Courses is { Count: > 0 }, "courses", "Add at least one course.");

        var courses = req.Courses ?? new();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < courses.Count; i++)
        {
            var c = courses[i];
            var cn = Clean(c?.Name);
            v.Check(cn.Length > 0, $"courses[{i}].name", "Course name is required.")
             .Check(cn.Length <= 100, $"courses[{i}].name", "Course name can be at most 100 characters.")
             .Check(cn.Length == 0 || seen.Add(cn), $"courses[{i}].name", $"Course \"{cn}\" is listed twice.");
            ValidateFee(v, c?.Fee, $"courses[{i}].fee");
        }
        v.ThrowIfInvalid();

        if (await db.Programs.AnyAsync(p => p.Name.ToLower() == name.ToLower()))
            throw AppException.Conflict("program_name_taken", $"A program named \"{name}\" already exists.");

        var now = clock.GetUtcNow();
        var program = new TrainingProgram
        {
            Name = name,
            CreatedAt = now,
            Courses = courses.Select(c => new Course
            {
                Name = Clean(c!.Name), Fee = (long)c.Fee!.Value, CreatedAt = now, UpdatedAt = now,
            }).ToList(),
        };
        db.Programs.Add(program);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw AppException.Conflict("program_name_taken", $"A program named \"{name}\" already exists.");
        }

        await cache.RemoveAsync(CacheKeys.Programs);
        return ToDto(program);
    }

    public async Task<CourseWithHistoryDto> UpdateCourseFeeAsync(int courseId, UpdateCourseFeeRequest req)
    {
        var v = new Validator();
        ValidateFee(v, req.Fee, "fee");
        v.ThrowIfInvalid();
        var newFee = (long)req.Fee!.Value;

        await using var tx = await db.Database.BeginTransactionAsync();
        var course = (await db.Courses.FromSqlInterpolated($"SELECT * FROM courses WHERE id = {courseId} FOR UPDATE").ToListAsync())
            .FirstOrDefault() ?? throw AppException.NotFound("Course", courseId);

        var now = clock.GetUtcNow();
        if (course.Fee != newFee)
        {
            // Only the catalogue changes. Admitted students keep their fee snapshot in student_courses.
            db.CourseFeeChanges.Add(new CourseFeeChange { CourseId = course.Id, OldFee = course.Fee, NewFee = newFee, ChangedAt = now });
            course.Fee = newFee;
            course.UpdatedAt = now;
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        await cache.RemoveAsync(CacheKeys.Programs);

        var history = await db.CourseFeeChanges.AsNoTracking().Where(h => h.CourseId == courseId)
            .OrderByDescending(h => h.ChangedAt).ThenByDescending(h => h.Id)
            .Select(h => new CourseFeeChangeDto(h.OldFee, h.NewFee, h.ChangedAt)).ToListAsync();
        return new CourseWithHistoryDto(course.Id, course.ProgramId, course.Name, course.Fee, DhakaTime.ToDhaka(course.UpdatedAt),
            history.Select(h => h with { ChangedAt = DhakaTime.ToDhaka(h.ChangedAt) }).ToList());
    }

    public async Task<List<CourseFeeChangeDto>> CourseHistoryAsync(int courseId)
    {
        if (!await db.Courses.AnyAsync(c => c.Id == courseId)) throw AppException.NotFound("Course", courseId);
        var rows = await db.CourseFeeChanges.AsNoTracking().Where(h => h.CourseId == courseId)
            .OrderByDescending(h => h.ChangedAt).ThenByDescending(h => h.Id).ToListAsync();
        return rows.Select(h => new CourseFeeChangeDto(h.OldFee, h.NewFee, DhakaTime.ToDhaka(h.ChangedAt))).ToList();
    }

    internal static void ValidateFee(Validator v, decimal? fee, string field)
    {
        if (fee is null) { v.Add(field, "Fee is required."); return; }
        v.Check(fee >= 0, field, "Fee cannot be negative.")
         .Check(FeeCalculator.IsWhole(fee.Value), field, "Fee must be whole taka (no paisa).")
         .Check(fee <= MaxFee, field, $"Fee can be at most {MaxFee:N0} taka.");
    }

    /// <summary>Trims, turns control characters (tabs, newlines, bell…) into spaces and collapses runs of spaces,
    /// so names print cleanly on receipts and reports.</summary>
    internal static string Clean(string? s) => string.Join(' ',
        new string((s ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray())
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static ProgramDto ToDto(TrainingProgram p) => new(
        p.Id, p.Name, DhakaTime.ToDhaka(p.CreatedAt),
        p.Courses.OrderBy(c => c.Id).Select(c => new CourseDto(c.Id, c.ProgramId, c.Name, c.Fee, DhakaTime.ToDhaka(c.UpdatedAt))).ToList());
}
