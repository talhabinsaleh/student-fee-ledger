using FeeLedger.Api.Contracts;
using FeeLedger.Api.Data;
using FeeLedger.Api.Domain;
using FeeLedger.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FeeLedger.Api.Services;

/// <summary>
/// Taking money and reversing it. Correctness does not depend on the app instance count:
/// <list type="bullet">
/// <item>Every payment/reversal of a student first takes <c>SELECT … FOR UPDATE</c> on the student row, so work on
/// the same student is serialised across all instances, and the due check sees the latest committed balance.</item>
/// <item>The receipt number comes from a per-branch counter row updated in the same transaction, so a failed or
/// rolled-back payment never burns a number (gapless), and the row lock means no number is handed out twice.</item>
/// <item>Lock order is always student → branch counter, so two transactions can never deadlock on each other.</item>
/// </list>
/// </summary>
public class PaymentService(LedgerDbContext db, ICache cache, TimeProvider clock, ILogger<PaymentService> log)
{
    public const long MaxSinglePayment = 10_000_000;
    private const string LockTimeout = "SET LOCAL lock_timeout = '5s'";

    public async Task<(PaymentReceiptDto Receipt, bool Replayed)> TakePaymentAsync(int studentId, CreatePaymentRequest req, Guid? idempotencyKey)
    {
        var now = clock.GetUtcNow();
        var v = new Validator();
        v.Check(req.BranchId is not null, "branchId", "Select your branch first.");
        if (req.Amount is null) v.Add("amount", "Amount is required.");
        else
        {
            v.Check(req.Amount > 0, "amount", "Amount must be more than 0.")
             .Check(FeeCalculator.IsWhole(req.Amount.Value), "amount", "Amount must be whole taka (no paisa).")
             .Check(req.Amount <= MaxSinglePayment, "amount", $"Amount can be at most {MaxSinglePayment:N0} taka.");
        }

        var receivedAt = now;
        if (!string.IsNullOrWhiteSpace(req.ReceivedAt))
        {
            if (!DhakaTime.TryParseInstant(req.ReceivedAt, out receivedAt))
                v.Add("receivedAt", "Received time is not a valid date/time.");
            else if (receivedAt > now)
                v.Add("receivedAt", "Received time cannot be in the future.");
        }
        v.ThrowIfInvalid();
        var amount = (long)req.Amount!.Value;
        var branchId = req.BranchId!.Value;

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync(LockTimeout);

            // 1) Lock the student. Concurrent payments/reversals for this student (from any instance) wait here.
            var student = await LockStudentAsync(studentId);

            // 2) Idempotency: a double click / network retry with the same key returns the first result.
            if (idempotencyKey is Guid key)
            {
                var previous = await db.Payments.AsNoTracking().Where(p => p.IdempotencyKey == key).Select(p => new { p.Id, p.StudentId, p.Amount }).FirstOrDefaultAsync();
                if (previous is not null)
                {
                    if (previous.StudentId != studentId || previous.Amount != amount)
                        throw AppException.Conflict("idempotency_key_reused", "This request key was already used for a different payment.");
                    await tx.RollbackAsync();
                    return (await ReceiptAsync(previous.Id), true);
                }
            }

            var branch = await db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId);
            if (branch is null)
                new Validator().Add("branchId", "This branch does not exist.").ThrowIfInvalid();

            // 3) Business rule: never collect more than the due (checked against the locked, current balance).
            var due = student.TotalPayable - student.PaidTotal;
            if (due <= 0)
                throw AppException.Unprocessable("already_fully_paid", "This student has no due. Nothing to collect.",
                    new Dictionary<string, object?> { ["due"] = 0L });
            if (amount > due)
                throw AppException.Unprocessable("amount_exceeds_due",
                    $"Amount {amount:N0} is more than the due of {due:N0} taka.",
                    new Dictionary<string, object?> { ["due"] = due, ["amount"] = amount });

            // 4) Next receipt number for this branch, taken as late as possible so the counter row is locked briefly.
            var seqRows = await db.Database
                .SqlQuery<long>($"UPDATE branch_receipt_counters SET last_seq = last_seq + 1 WHERE branch_id = {branchId} RETURNING last_seq AS \"Value\"")
                .ToListAsync(); // UPDATE … RETURNING is not composable, so no Single()/LIMIT wrapping
            var seq = seqRows.Single();
            if (seq > ReceiptNumber.MaxSequence)
                throw AppException.Conflict("receipt_numbers_exhausted", "This branch has used all 9,999,999 receipt numbers.");

            var payment = new Payment
            {
                StudentId = studentId,
                BranchId = branchId,
                ReceiptSeq = seq,
                ReceiptNo = ReceiptNumber.Format(branch!.Code, seq),
                Amount = amount,
                ReceivedAt = receivedAt,
                CreatedAt = now,
                IdempotencyKey = idempotencyKey,
            };
            db.Payments.Add(payment);
            student.PaidTotal += amount;
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            await InvalidateAsync(branchId, DhakaTime.DateOf(receivedAt), student.BranchId);
            log.LogInformation("Payment {Receipt} of {Amount} for student {Student} at branch {Branch}", payment.ReceiptNo, amount, studentId, branchId);
            return (await ReceiptAsync(payment.Id), false);
        }
        catch (Exception ex) when (IsLockTimeout(ex))
        {
            throw Busy();
        }
        catch (DbUpdateException ex) when (idempotencyKey is not null && IsUnique(ex))
        {
            // The same key was used concurrently for another student; the other request won.
            db.ChangeTracker.Clear();
            var winner = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == idempotencyKey);
            if (winner is not null && winner.StudentId == studentId && winner.Amount == amount) return (await ReceiptAsync(winner.Id), true);
            throw AppException.Conflict("idempotency_key_reused", "This request key was already used for a different payment.");
        }
    }

    public async Task<(ReversalResultDto Result, bool Replayed)> ReverseAsync(long paymentId, CreateReversalRequest req, Guid? idempotencyKey)
    {
        var target = await db.Payments.AsNoTracking().Where(p => p.Id == paymentId)
            .Select(p => new { p.StudentId, p.BranchId }).FirstOrDefaultAsync()
            ?? throw AppException.NotFound("Payment", paymentId);

        var reason = CatalogService.Clean(req.Reason);
        new Validator()
            .Check(reason.Length > 0, "reason", "Write why this payment is being reversed.")
            .Check(reason.Length <= 500, "reason", "Reason can be at most 500 characters.")
            .ThrowIfInvalid();

        var actingBranchId = req.BranchId ?? target.BranchId;
        if (!await db.Branches.AnyAsync(b => b.Id == actingBranchId))
            new Validator().Add("branchId", "This branch does not exist.").ThrowIfInvalid();

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync(LockTimeout);

            var student = await LockStudentAsync(target.StudentId);

            var existing = await db.Reversals.AsNoTracking().FirstOrDefaultAsync(r => r.PaymentId == paymentId);
            if (existing is not null)
            {
                if (idempotencyKey is not null && existing.IdempotencyKey == idempotencyKey)
                {
                    await tx.RollbackAsync();
                    return (await ReversalResultAsync(paymentId), true);
                }
                throw AppException.Conflict("already_reversed",
                    $"This payment was already reversed on {DhakaTime.ToDhaka(existing.ReversedAt):yyyy-MM-dd HH:mm} (Dhaka time).",
                    new Dictionary<string, object?> { ["reversalId"] = existing.Id });
            }

            var payment = await db.Payments.AsNoTracking().FirstAsync(p => p.Id == paymentId);
            var reversedAt = clock.GetUtcNow();
            db.Reversals.Add(new Reversal
            {
                PaymentId = paymentId,
                ReversedAtBranchId = actingBranchId,
                Reason = reason,
                ReversedAt = reversedAt,
                IdempotencyKey = idempotencyKey,
            });
            student.PaidTotal -= payment.Amount;
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            // A reversal is reported on the day it happens, under the ORIGINAL payment's branch.
            await InvalidateAsync(payment.BranchId, DhakaTime.DateOf(reversedAt), student.BranchId);
            log.LogInformation("Payment {Receipt} reversed: {Reason}", payment.ReceiptNo, reason);
            return (await ReversalResultAsync(paymentId), false);
        }
        catch (Exception ex) when (IsLockTimeout(ex))
        {
            throw Busy();
        }
        catch (DbUpdateException ex) when (IsUnique(ex))
        {
            // Unique index on reversals.payment_id: someone reversed it between our check and insert.
            throw AppException.Conflict("already_reversed", "This payment was already reversed.");
        }
    }

    // ToListAsync (not SingleOrDefault) so EF sends the SQL as written instead of wrapping FOR UPDATE in a sub-select.
    private async Task<Student> LockStudentAsync(int studentId) =>
        (await db.Students.FromSqlInterpolated($"SELECT * FROM students WHERE id = {studentId} FOR UPDATE").ToListAsync()).FirstOrDefault()
        ?? throw AppException.NotFound("Student", studentId);

    private async Task InvalidateAsync(int paymentBranchId, DateOnly day, int studentBranchId)
    {
        await cache.BumpGenerationAsync(CacheKeys.CollectionGeneration(paymentBranchId, day));
        await cache.BumpGenerationAsync(CacheKeys.DueGeneration(studentBranchId));
    }

    private async Task<PaymentReceiptDto> ReceiptAsync(long paymentId)
    {
        db.ChangeTracker.Clear();
        var p = await db.Payments.AsNoTracking()
            .Include(x => x.Branch).Include(x => x.Reversal).Include(x => x.Student!).ThenInclude(s => s.Program)
            .FirstAsync(x => x.Id == paymentId);
        Branch? revBranch = p.Reversal is null ? null : await db.Branches.AsNoTracking().FirstAsync(b => b.Id == p.Reversal.ReversedAtBranchId);
        var s = p.Student!;
        return new PaymentReceiptDto(Mappers.ToDto(p, p.Branch!, revBranch), s.Name, s.Mobile, s.Program!.Name, s.TotalPayable, s.PaidTotal, s.Due);
    }

    private async Task<ReversalResultDto> ReversalResultAsync(long paymentId)
    {
        var receipt = await ReceiptAsync(paymentId);
        return new ReversalResultDto(receipt.Payment.Reversal!, receipt.Payment, receipt.TotalPayable, receipt.TotalPaid, receipt.Due);
    }

    private static bool IsLockTimeout(Exception ex) =>
        ex is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable } ||
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable };

    private static bool IsUnique(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static AppException Busy() => new(StatusCodes.Status409Conflict, "student_busy",
        "Another payment or reversal for this student is in progress. Please try again in a moment.");
}
