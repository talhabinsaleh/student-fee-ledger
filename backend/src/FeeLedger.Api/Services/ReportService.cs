using FeeLedger.Api.Contracts;
using FeeLedger.Api.Data;
using FeeLedger.Api.Domain;
using FeeLedger.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace FeeLedger.Api.Services;

public class ReportService(LedgerDbContext db, ICache cache, TimeProvider clock)
{
    /// <summary>
    /// Daily collection of one branch for one Dhaka calendar day.
    /// Payments count on the day of their receivedAt, at the branch that took them.
    /// Reversals count on the day they were made, at the ORIGINAL payment's branch — so a later reversal never
    /// changes an earlier day's figures.
    /// </summary>
    public async Task<CollectionReportDto> CollectionsAsync(int branchId, DateOnly day)
    {
        var branch = await db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId)
                     ?? throw AppException.NotFound("Branch", branchId);

        var gen = await cache.GetGenerationAsync(CacheKeys.CollectionGeneration(branchId, day));
        if (gen < 0) return await BuildCollectionsAsync(branch, day);

        // Today's report changes all the time, so it lives briefly; a closed day only changes on a back-dated entry
        // (which bumps the generation), so it can live longer.
        var ttl = day >= DhakaTime.Today(clock.GetUtcNow()) ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(10);
        return await cache.GetOrCreateAsync(CacheKeys.Collection(branchId, day, gen), ttl, () => BuildCollectionsAsync(branch, day));
    }

    private async Task<CollectionReportDto> BuildCollectionsAsync(Branch branch, DateOnly day)
    {
        var (start, end) = DhakaTime.DayRangeUtc(day);

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.BranchId == branch.Id && p.ReceivedAt >= start && p.ReceivedAt < end)
            .OrderBy(p => p.ReceivedAt).ThenBy(p => p.ReceiptSeq)
            .Select(p => new { p.Id, p.ReceiptNo, p.StudentId, StudentName = p.Student!.Name, p.Amount, p.ReceivedAt, p.CreatedAt })
            .ToListAsync();

        var reversals = await db.Reversals.AsNoTracking()
            .Where(r => r.Payment!.BranchId == branch.Id && r.ReversedAt >= start && r.ReversedAt < end)
            .OrderBy(r => r.ReversedAt).ThenBy(r => r.Id)
            .Select(r => new
            {
                r.Id, r.PaymentId, r.Payment!.ReceiptNo, r.Payment.StudentId, StudentName = r.Payment.Student!.Name,
                r.Payment.Amount, r.Payment.ReceivedAt, r.ReversedAt, r.Reason, r.ReversedAtBranchId,
            })
            .ToListAsync();

        var branchIds = reversals.Select(r => r.ReversedAtBranchId).Distinct().ToList();
        var branches = await db.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id);

        var paymentLines = payments.Select(p => new CollectionPaymentLine(
            p.Id, p.ReceiptNo, p.StudentId, p.StudentName, p.Amount, DhakaTime.ToDhaka(p.ReceivedAt), DhakaTime.ToDhaka(p.CreatedAt),
            // Entered on a later Dhaka day than the cash was received (back-dated) — highlighted for the auditor.
            EnteredLater: DhakaTime.DateOf(p.CreatedAt) != DhakaTime.DateOf(p.ReceivedAt))).ToList();

        var reversalLines = reversals.Select(r => new CollectionReversalLine(
            r.Id, r.PaymentId, r.ReceiptNo, r.StudentId, r.StudentName, r.Amount, DhakaTime.ToDhaka(r.ReceivedAt),
            DhakaTime.ToDhaka(r.ReversedAt), r.Reason, Mappers.Ref(branches[r.ReversedAtBranchId]))).ToList();

        var paid = paymentLines.Sum(p => p.Amount);
        var reversed = reversalLines.Sum(r => r.Amount);
        return new CollectionReportDto(
            Mappers.Ref(branch), day.ToString("yyyy-MM-dd"), "Asia/Dhaka (UTC+06:00)", DhakaTime.ToDhaka(clock.GetUtcNow()),
            paymentLines, reversalLines,
            new CollectionTotals(paymentLines.Count, paid, reversalLines.Count, reversed, paid - reversed));
    }

    /// <summary>Bonus: total due of the students admitted at a branch, split by program.</summary>
    public async Task<DueReportDto> DuesAsync(int branchId)
    {
        var branch = await db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId)
                     ?? throw AppException.NotFound("Branch", branchId);

        var gen = await cache.GetGenerationAsync(CacheKeys.DueGeneration(branchId));
        if (gen < 0) return await BuildDuesAsync(branch);
        return await cache.GetOrCreateAsync(CacheKeys.Dues(branchId, gen), TimeSpan.FromMinutes(5), () => BuildDuesAsync(branch));
    }

    private async Task<DueReportDto> BuildDuesAsync(Branch branch)
    {
        var rows = await db.Students.AsNoTracking()
            .Where(s => s.BranchId == branch.Id)
            .GroupBy(s => new { s.ProgramId, s.Program!.Name })
            .Select(g => new DueByProgramLine(
                g.Key.ProgramId, g.Key.Name, g.Count(), g.Count(s => s.TotalPayable > s.PaidTotal),
                g.Sum(s => s.TotalPayable), g.Sum(s => s.PaidTotal), g.Sum(s => s.TotalPayable - s.PaidTotal)))
            .ToListAsync();

        rows = rows.OrderByDescending(r => r.TotalDue).ThenBy(r => r.ProgramName).ToList();
        return new DueReportDto(Mappers.Ref(branch), DhakaTime.ToDhaka(clock.GetUtcNow()), rows,
            rows.Sum(r => r.StudentCount), rows.Sum(r => r.StudentsWithDue),
            rows.Sum(r => r.TotalPayable), rows.Sum(r => r.TotalPaid), rows.Sum(r => r.TotalDue));
    }
}
