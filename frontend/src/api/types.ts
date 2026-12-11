// Mirrors backend/src/FeeLedger.Api/Contracts/Dtos.cs. All money is whole taka (integer).

export interface Branch { id: number; name: string; code: number; createdAt: string }
export interface BranchRef { id: number; name: string; code: number }
export interface Ref { id: number; name: string }

export interface Course { id: number; programId: number; name: string; fee: number; updatedAt: string }
export interface Program { id: number; name: string; createdAt: string; courses: Course[] }
export interface FeeChange { oldFee: number; newFee: number; changedAt: string }
export interface CourseWithHistory extends Course { history: FeeChange[] }

/** Course-wise line, frozen at admission. discount = this course's share of the total discount; payable = fee − discount. */
export interface StudentCourse { courseId: number; name: string; fee: number; discount: number; payable: number }

export interface StudentSummary {
  id: number; name: string; mobile: string; branch: BranchRef; program: Ref;
  discountPercent: number; totalFee: number; discountAmount: number; totalPayable: number;
  totalPaid: number; due: number; admittedAt: string;
}

export interface Paged<T> { items: T[]; page: number; pageSize: number; totalCount: number }

export interface Reversal { id: number; reason: string; reversedAt: string; reversedAtBranch: BranchRef }

export interface Payment {
  id: number; receiptNo: string; studentId: number; amount: number; receivedAt: string; createdAt: string;
  branch: BranchRef; isReversed: boolean; reversal: Reversal | null;
}

export interface StudentDetail {
  id: number; name: string; mobile: string; branch: BranchRef; program: Ref; admittedAt: string;
  courses: StudentCourse[]; discountPercent: number; totalFee: number; discountAmount: number;
  totalPayable: number; totalPaid: number; due: number; payments: Payment[];
}

export interface PaymentReceipt {
  payment: Payment; studentName: string; studentMobile: string; programName: string;
  totalPayable: number; totalPaid: number; due: number;
}

export interface ReversalResult { reversal: Reversal; payment: Payment; totalPayable: number; totalPaid: number; due: number }

export interface CollectionPaymentLine {
  paymentId: number; receiptNo: string; studentId: number; studentName: string; amount: number;
  receivedAt: string; createdAt: string; enteredLater: boolean;
}
export interface CollectionReversalLine {
  reversalId: number; paymentId: number; receiptNo: string; studentId: number; studentName: string; amount: number;
  paymentReceivedAt: string; reversedAt: string; reason: string; reversedAtBranch: BranchRef;
}
export interface CollectionReport {
  branch: BranchRef; date: string; timeZone: string; generatedAt: string;
  payments: CollectionPaymentLine[]; reversals: CollectionReversalLine[];
  totals: { paymentCount: number; paymentTotal: number; reversalCount: number; reversalTotal: number; netCollection: number };
}

export interface DueLine {
  programId: number; programName: string; studentCount: number; studentsWithDue: number;
  totalPayable: number; totalPaid: number; totalDue: number;
}
export interface DueReport {
  branch: BranchRef; generatedAt: string; programs: DueLine[];
  studentCount: number; studentsWithDue: number; totalPayable: number; totalPaid: number; totalDue: number;
}
