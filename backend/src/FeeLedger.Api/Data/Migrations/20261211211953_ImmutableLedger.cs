using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FeeLedger.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ImmutableLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Defence in depth: even a bug or a hand-written SQL statement cannot edit or delete money records.
            // Mistakes are corrected only by a reversal row, never by changing history.
            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION ledger_forbid_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION '% on % is not allowed: ledger rows are immutable (reverse a payment instead)', TG_OP, TG_TABLE_NAME
    USING ERRCODE = 'restrict_violation';
END $$;

CREATE TRIGGER payments_immutable BEFORE UPDATE OR DELETE ON payments
  FOR EACH ROW EXECUTE FUNCTION ledger_forbid_change();
CREATE TRIGGER reversals_immutable BEFORE UPDATE OR DELETE ON reversals
  FOR EACH ROW EXECUTE FUNCTION ledger_forbid_change();
CREATE TRIGGER student_courses_immutable BEFORE UPDATE OR DELETE ON student_courses
  FOR EACH ROW EXECUTE FUNCTION ledger_forbid_change();
CREATE TRIGGER course_fee_changes_immutable BEFORE UPDATE OR DELETE ON course_fee_changes
  FOR EACH ROW EXECUTE FUNCTION ledger_forbid_change();

-- A student's fee, discount and payable are frozen at admission; only paid_total may move.
CREATE OR REPLACE FUNCTION students_freeze_fees() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'DELETE' THEN
    RAISE EXCEPTION 'Deleting a student is not allowed' USING ERRCODE = 'restrict_violation';
  END IF;
  IF NEW.total_fee <> OLD.total_fee OR NEW.discount_amount <> OLD.discount_amount
     OR NEW.total_payable <> OLD.total_payable OR NEW.discount_percent <> OLD.discount_percent
     OR NEW.program_id <> OLD.program_id OR NEW.branch_id <> OLD.branch_id THEN
    RAISE EXCEPTION 'Fees of an admitted student cannot change' USING ERRCODE = 'restrict_violation';
  END IF;
  RETURN NEW;
END $$;

CREATE TRIGGER students_freeze_fees BEFORE UPDATE OR DELETE ON students
  FOR EACH ROW EXECUTE FUNCTION students_freeze_fees();
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DROP TRIGGER IF EXISTS students_freeze_fees ON students;
DROP TRIGGER IF EXISTS course_fee_changes_immutable ON course_fee_changes;
DROP TRIGGER IF EXISTS student_courses_immutable ON student_courses;
DROP TRIGGER IF EXISTS reversals_immutable ON reversals;
DROP TRIGGER IF EXISTS payments_immutable ON payments;
DROP FUNCTION IF EXISTS students_freeze_fees();
DROP FUNCTION IF EXISTS ledger_forbid_change();
");
        }
    }
}
