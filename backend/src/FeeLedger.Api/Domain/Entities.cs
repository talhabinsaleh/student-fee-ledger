namespace FeeLedger.Api.Domain;

// All money is stored as whole taka in a 64-bit integer (bigint). No floating point anywhere.

public class Branch
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>3-digit code (101–999). It is the first three digits of every receipt number of this branch.</summary>
    public int Code { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Gapless receipt counter, one row per branch. It is incremented with
/// <c>UPDATE ... SET last_seq = last_seq + 1 RETURNING last_seq</c> inside the payment transaction,
/// so a rolled-back payment also rolls back its number (a PostgreSQL SEQUENCE would leave a gap).
/// </summary>
public class BranchReceiptCounter
{
    public int BranchId { get; set; }
    public long LastSeq { get; set; }
}

public class TrainingProgram
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public List<Course> Courses { get; set; } = new();
}

public class Course
{
    public int Id { get; set; }
    public int ProgramId { get; set; }
    public TrainingProgram? Program { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Current fee. Changing it never touches students who were admitted earlier (they keep a snapshot).</summary>
    public long Fee { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Append-only history of course fee changes (audit trail for PATCH /courses/{id}).</summary>
public class CourseFeeChange
{
    public long Id { get; set; }
    public int CourseId { get; set; }
    public long OldFee { get; set; }
    public long NewFee { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>One admission: a person admitted into one program at one branch.</summary>
public class Student
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Normalised Bangladeshi mobile, always 11 digits: 01XXXXXXXXX.</summary>
    public string Mobile { get; set; } = "";

    public int BranchId { get; set; }
    public Branch? Branch { get; set; }
    public int ProgramId { get; set; }
    public TrainingProgram? Program { get; set; }

    public decimal DiscountPercent { get; set; }

    // Frozen at admission time.
    public long TotalFee { get; set; }
    public long DiscountAmount { get; set; }
    public long TotalPayable { get; set; }

    /// <summary>
    /// Sum of all non-reversed payments. Maintained in the same transaction as every payment/reversal
    /// while the student row is locked, and guarded by a CHECK (0 &lt;= paid_total &lt;= total_payable).
    /// </summary>
    public long PaidTotal { get; set; }

    public Guid? IdempotencyKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public List<StudentCourse> Courses { get; set; } = new();
    public List<Payment> Payments { get; set; } = new();

    public long Due => TotalPayable - PaidTotal;
}

/// <summary>Snapshot of a course and its fee at the moment of admission.</summary>
public class StudentCourse
{
    public int StudentId { get; set; }
    public int CourseId { get; set; }
    public string CourseName { get; set; } = "";
    public long Fee { get; set; }
}

/// <summary>Immutable. A database trigger rejects UPDATE and DELETE.</summary>
public class Payment
{
    public long Id { get; set; }
    public int StudentId { get; set; }
    public Student? Student { get; set; }

    /// <summary>The branch whose counter took the money (the cashier's selected branch).</summary>
    public int BranchId { get; set; }
    public Branch? Branch { get; set; }

    /// <summary>Per-branch sequence (1, 2, 3 …) — unique per branch, gapless.</summary>
    public long ReceiptSeq { get; set; }

    /// <summary>10 digits: 3-digit branch code + 7-digit zero-padded sequence, e.g. 1010000042.</summary>
    public string ReceiptNo { get; set; } = "";

    public long Amount { get; set; }

    /// <summary>When the cash was actually received (defaults to now, may be back-dated, never in the future).</summary>
    public DateTimeOffset ReceivedAt { get; set; }

    /// <summary>When the row was written.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    public Guid? IdempotencyKey { get; set; }

    public Reversal? Reversal { get; set; }
}

/// <summary>Immutable. At most one per payment (unique index on payment_id).</summary>
public class Reversal
{
    public long Id { get; set; }
    public long PaymentId { get; set; }
    public Payment? Payment { get; set; }

    /// <summary>The branch selected by the cashier who pressed "Reverse" (audit only; the report uses the payment's branch).</summary>
    public int ReversedAtBranchId { get; set; }

    public string Reason { get; set; } = "";
    public DateTimeOffset ReversedAt { get; set; }
    public Guid? IdempotencyKey { get; set; }
}
