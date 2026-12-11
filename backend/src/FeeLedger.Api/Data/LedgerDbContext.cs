using FeeLedger.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace FeeLedger.Api.Data;

public class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<BranchReceiptCounter> ReceiptCounters => Set<BranchReceiptCounter>();
    public DbSet<TrainingProgram> Programs => Set<TrainingProgram>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<CourseFeeChange> CourseFeeChanges => Set<CourseFeeChange>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<StudentCourse> StudentCourses => Set<StudentCourse>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Reversal> Reversals => Set<Reversal>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasPostgresExtension("pg_trgm");

        b.Entity<Branch>(e =>
        {
            e.ToTable("branches", t => t.HasCheckConstraint("ck_branches_code", "code BETWEEN 101 AND 999"));
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.HasIndex(x => x.Code).IsUnique();
        });

        b.Entity<BranchReceiptCounter>(e =>
        {
            e.ToTable("branch_receipt_counters", t => t.HasCheckConstraint("ck_counter_range", "last_seq BETWEEN 0 AND 9999999"));
            e.HasKey(x => x.BranchId);
            e.Property(x => x.BranchId).ValueGeneratedNever();
            e.HasOne<Branch>().WithOne().HasForeignKey<BranchReceiptCounter>(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<TrainingProgram>(e =>
        {
            e.ToTable("programs");
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.HasMany(x => x.Courses).WithOne(x => x.Program).HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Course>(e =>
        {
            e.ToTable("courses", t => t.HasCheckConstraint("ck_courses_fee", "fee >= 0"));
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => new { x.ProgramId, x.Name }).IsUnique();
        });

        b.Entity<CourseFeeChange>(e =>
        {
            e.ToTable("course_fee_changes");
            e.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.CourseId);
        });

        b.Entity<Student>(e =>
        {
            e.ToTable("students", t =>
            {
                t.HasCheckConstraint("ck_students_discount", "discount_percent BETWEEN 0 AND 100");
                t.HasCheckConstraint("ck_students_amounts", "total_fee >= 0 AND discount_amount BETWEEN 0 AND total_fee AND total_payable = total_fee - discount_amount");
                // Last line of defence against over-collection: even a buggy code path cannot make due negative.
                t.HasCheckConstraint("ck_students_paid", "paid_total BETWEEN 0 AND total_payable");
            });
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.Property(x => x.Mobile).HasMaxLength(11).IsRequired();
            e.Property(x => x.DiscountPercent).HasPrecision(5, 2);
            e.Ignore(x => x.Due);
            e.HasOne(x => x.Branch).WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Program).WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Courses).WithOne().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.Mobile);
            e.HasIndex(x => x.Name).HasMethod("gin").HasOperators("gin_trgm_ops");
            e.HasIndex(x => new { x.BranchId, x.ProgramId });
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
        });

        b.Entity<StudentCourse>(e =>
        {
            e.ToTable("student_courses", t => t.HasCheckConstraint("ck_student_courses_fee", "fee >= 0"));
            e.HasKey(x => new { x.StudentId, x.CourseId });
            e.Property(x => x.CourseName).HasMaxLength(100).IsRequired();
            e.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Payment>(e =>
        {
            e.ToTable("payments", t =>
            {
                t.HasCheckConstraint("ck_payments_amount", "amount > 0");
                t.HasCheckConstraint("ck_payments_receipt", "receipt_no ~ '^[1-9][0-9]{9}$'");
            });
            e.Property(x => x.ReceiptNo).HasMaxLength(10).IsFixedLength().IsRequired();
            e.HasOne(x => x.Student).WithMany(x => x.Payments).HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Branch).WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ReceiptNo).IsUnique();
            e.HasIndex(x => new { x.BranchId, x.ReceiptSeq }).IsUnique();
            e.HasIndex(x => new { x.BranchId, x.ReceivedAt });
            e.HasIndex(x => x.StudentId);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
        });

        b.Entity<Reversal>(e =>
        {
            e.ToTable("reversals", t => t.HasCheckConstraint("ck_reversals_reason", "length(btrim(reason)) > 0"));
            e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
            e.HasOne(x => x.Payment).WithOne(x => x.Reversal).HasForeignKey<Reversal>(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Branch>().WithMany().HasForeignKey(x => x.ReversedAtBranchId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.PaymentId).IsUnique(); // one reversal per payment, enforced by the database
            e.HasIndex(x => x.ReversedAt);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
        });
    }
}
