import { Component, DestroyRef, effect, inject, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { Api, CommandState, UNKNOWN_OUTCOME } from '../../core/api';
import { Drafts } from '../../core/drafts';
import { SessionService } from '../../core/session';
import { TabDrafts } from '../../core/tab-drafts';
import { arr, bool, date, dec, decimalInput, guid, nat, nullable, obj, oneOf, requireReadOnlyReason, sha256, str, text } from '../../core/decode';
import { SHARED } from '../../core/ui';
import { decodeExpenseCreateLookup, decodeExpenseId, ExpenseCreateReference, expenseCreateReference, hashExpenseCreation } from './books-contracts';

const expense = obj({ id: guid, expenseDate: date, category: text, payee: text, description: text, amount: dec, currency: str(3),
  evidenceFileName: text, evidenceSha256: text, status: oneOf('DRAFT', 'SUBMITTED', 'APPROVED', 'POSTED', 'REJECTED'), reviewComment: nullable(text), preparedByMe: bool });
type ExpenseAction = { expenseId: string; action: 'submit'; previousStatus: 'DRAFT'; target: null } |
  { expenseId: string; action: 'review'; previousStatus: 'SUBMITTED' | 'APPROVED'; target: 'APPROVED' | 'REJECTED' };
type ExpenseActionReconciliation = 'APPLIED' | 'UNCHANGED' | 'UNVERIFIABLE' | null;
export const decodeBooks = requireReadOnlyReason(obj({
  accessMode: nullable(oneOf('READ_ONLY', 'OPERATIONAL')),
  accessReason: nullable(text),
  accounts: arr(obj({ id: guid, code: text, name: text, accountType: text })),
  expensePage: nat, hasMoreExpenses: bool, expenses: arr(expense, 200), categories: arr(text, 20), canPrepare: bool, canReview: bool, maxEvidenceBytes: nat, maxReviewCommentLength: nat,
}));
const tbRow = obj({ accountId: guid, code: text, name: text, accountType: text, openingDebit: dec, openingCredit: dec,
  movementDebit: dec, movementCredit: dec, closingDebit: dec, closingCredit: dec });
const pnlActivity = obj({ lineId: guid, postingId: guid, journalId: guid, periodCode: text, postedAt: text,
  journalNumber: text, postingPurpose: text, accountId: guid, accountCode: text, accountName: text, description: text,
  revenueActivity: dec, expenseActivity: dec });
const pnlMonth = obj({ periodCode: text, revenue: dec, expenses: dec, profit: dec,
  priorYearRevenue: nullable(dec), priorYearExpenses: nullable(dec), priorYearProfit: nullable(dec) });
export const decodeTrialBalance = obj({ fromPeriod: text, toPeriod: text, rows: arr(tbRow), totalDebit: dec, totalCredit: dec, balanced: bool,
  revenue: dec, expenses: dec, profit: dec, cumulativeProfit: dec, assets: dec, liabilities: dec, equity: dec, positionReconciles: bool,
  currency: nullable(text), activityPage: nat, activityPageSize: nat, totalActivityCount: nat, hasMoreActivity: bool,
  profitLossActivity: arr(pnlActivity, 100), monthlyProfitLoss: arr(pnlMonth, 1200), reportIdentity: sha256 });

@Component({
  selector: 'audit-firm-expense-rejection-dialog',
  imports: [FormsModule, MatButtonModule, MatDialogModule],
  template: `
    <h2 mat-dialog-title>Reject expense</h2>
    <mat-dialog-content>
      <p>The reason will be retained with the review, and the linked unposted journal will be cancelled.</p>
      <label for="expense-rejection-reason">Rejection reason</label>
      <textarea id="expense-rejection-reason" name="reason" [(ngModel)]="reason" [attr.maxlength]="maxLength" rows="4"
        required aria-describedby="expense-rejection-help"></textarea>
      <p id="expense-rejection-help">Enter a clear, specific reason (up to {{ maxLength }} characters).</p>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button matButton mat-dialog-close type="button">Cancel</button>
      <button matButton="filled" type="button" (click)="submit()" [disabled]="!reason.trim()">Reject expense</button>
    </mat-dialog-actions>
  `,
})
export class FirmExpenseRejectionDialog {
  readonly maxLength = inject<number>(MAT_DIALOG_DATA);
  readonly dialog = inject(MatDialogRef<FirmExpenseRejectionDialog, string>);
  reason = '';

  submit(): void {
    const reason = this.reason.trim();
    if (reason) this.dialog.close(reason);
  }
}

@Component({
  selector: 'audit-firm-books',
  imports: [FormsModule, MatButtonModule, MatDialogModule, ...SHARED],
  template: `
    <audit-page-header title="Firm books" eyebrow="Economics"
      description="The firm's own operating expenses with source documents, posted through the firm ledger after independent review, and the calculated firm trial balance." />
    <audit-state [loading]="books.loading()" [error]="books.error()" label="firm books" />
    @if (books.data(); as b) {
      @if (b.accessMode === 'READ_ONLY') { <p role="status" class="hint">Read-only — {{ b.accessReason }} Expense preparation, submission and review require their own current finance authority.</p> }
      <section class="panel" aria-labelledby="expense-heading">
        <h2 id="expense-heading">Operating expenses</h2>
        @if (b.canPrepare) {
          <form class="inline-form" (submit)="$event.preventDefault(); record()">
            <label>Date <input type="date" name="date" [(ngModel)]="draft.date" (ngModelChange)="touch()" [disabled]="cmd.busy() || hashingExpense() || !!pendingExpenseCreate()" required /></label>
            <label>Category <select name="category" [(ngModel)]="draft.category" (ngModelChange)="touch()" [disabled]="cmd.busy() || hashingExpense() || !!pendingExpenseCreate()">@for (c of b.categories; track c) { <option [value]="c">{{ c.replaceAll('_', ' ').toLowerCase() }}</option> }</select></label>
            <label>Payee <input name="payee" [(ngModel)]="draft.payee" (ngModelChange)="touch()" maxlength="200" [disabled]="cmd.busy() || hashingExpense() || !!pendingExpenseCreate()" required /></label>
            <label>Description <input name="description" [(ngModel)]="draft.description" (ngModelChange)="touch()" maxlength="500" [disabled]="cmd.busy() || hashingExpense() || !!pendingExpenseCreate()" required /></label>
            <label>Amount <input name="amount" inputmode="decimal" [(ngModel)]="draft.amount" (ngModelChange)="touch()" [disabled]="cmd.busy() || hashingExpense() || !!pendingExpenseCreate()" required /></label>
            <label>Currency <input name="currency" [(ngModel)]="draft.currency" (ngModelChange)="touch()" maxlength="3" [disabled]="cmd.busy() || hashingExpense() || !!pendingExpenseCreate()" required /></label>
            <label>Expense account <select name="expenseAccount" [(ngModel)]="draft.expenseAccount" (ngModelChange)="touch()" [disabled]="cmd.busy() || hashingExpense() || !!pendingExpenseCreate()"><option value="">Select</option>
              @for (a of b.accounts; track a.id) { @if (a.accountType === 'EXPENSE') { <option [value]="a.id">{{ a.code }} {{ a.name }}</option> } }</select></label>
            <label>Paid from <select name="paymentAccount" [(ngModel)]="draft.paymentAccount" (ngModelChange)="touch()" [disabled]="cmd.busy() || hashingExpense() || !!pendingExpenseCreate()"><option value="">Select</option>
              @for (a of b.accounts; track a.id) { @if (a.accountType === 'ASSET' || a.accountType === 'LIABILITY') { <option [value]="a.id">{{ a.code }} {{ a.name }}</option> } }</select></label>
            <label>Source document <input type="file" (change)="pick($event, b.maxEvidenceBytes)" [disabled]="cmd.busy() || hashingExpense() || !!pendingExpenseCreate() && !expenseCreateAbsent()" /></label>
            @if (pendingExpenseCreate()) {
              <button matButton="filled" type="submit" [disabled]="cmd.busy() || hashingExpense() || !expenseCreateAbsent() || !hasExpenseFile()">Retry exact expense request</button>
            } @else {
              <button matButton="filled" type="submit" [disabled]="cmd.busy() || hashingExpense() || cmd.uncertain()">Record expense</button>
            }
          </form>
        }
        @if (pendingExpenseCreate(); as pending) {
          <section class="panel" aria-labelledby="expense-create-recovery-heading">
            <h3 id="expense-create-recovery-heading">Verify the saved expense</h3>
            <p>The creation response was not confirmed. Check the exact request reference before any retry. AuditSphere will not create it again automatically.</p>
            @if (expenseCreateMessage()) { <p role="status">{{ expenseCreateMessage() }}</p> }
            @if (expenseCreateReceipt(); as receipt) {
              <p role="status">Persisted state confirms expense {{ receipt.expenseId }} is {{ receipt.status }}.</p>
              <button matButton="outlined" type="button" (click)="acknowledgeExpenseCreation()">Acknowledge saved expense</button>
            } @else {
              <button matButton="outlined" type="button" (click)="verifyExpenseCreation()" [disabled]="verifyingExpenseCreate()">
                {{ verifyingExpenseCreate() ? 'Checking the saved expense…' : 'Check saved expense' }}
              </button>
              @if (expenseCreateAbsent()) {
                <p role="status">No receipt is retained for this request yet. Keep the fields unchanged, select the exact same source file, then deliberately retry this request.</p>
              }
            }
          </section>
        }
        <div class="table-scroll"><table>
          <caption>Firm expenses</caption>
          <thead><tr><th>Date</th><th>Category</th><th>Payee</th><th class="number">Amount</th><th>Evidence</th><th>Status</th><th><span class="sr-only">Actions</span></th></tr></thead>
          <tbody>
            @for (e of b.expenses; track e.id) {
              <tr><td>{{ e.expenseDate }}</td><td>{{ e.category }}</td><td>{{ e.payee }}<small>{{ e.description }}</small></td>
                <td class="number">{{ e.amount | money }} {{ e.currency }}</td>
                <td>{{ e.evidenceFileName }} <code>{{ e.evidenceSha256.slice(0, 10) }}</code></td>
                <td><audit-status [value]="e.status" />@if (e.reviewComment) { <small>{{ e.reviewComment }}</small> }</td>
                <td class="actions">
                  @if (e.status === 'DRAFT' && b.canPrepare) { <button matButton (click)="act(e.id, 'submit', 'Submitted; its journal awaits review.')" [disabled]="cmd.busy() || cmd.uncertain()">Submit</button> }
                  @if (e.status === 'SUBMITTED' && b.canReview && !e.preparedByMe) {
                    <button matButton (click)="review(e.id, true)" [disabled]="cmd.busy() || cmd.uncertain()">Approve</button>
                    <button matButton (click)="review(e.id, false, b.maxReviewCommentLength)" [disabled]="cmd.busy() || cmd.uncertain()">Reject</button>
                  }
                  @if (e.status === 'APPROVED' && b.canReview && !e.preparedByMe) { <button matButton (click)="review(e.id, false, b.maxReviewCommentLength)" [disabled]="cmd.busy() || cmd.uncertain()">Reject before posting</button> }
                  @if (e.status === 'APPROVED' && b.canPrepare) { <button matButton (click)="act(e.id, 'post', 'Posted to the firm ledger.')" [disabled]="cmd.busy() || cmd.uncertain()">Post to ledger</button> }
                </td></tr>
            } @empty { <tr><td colspan="7">No firm expenses recorded yet.</td></tr> }
          </tbody>
        </table></div>
        <nav aria-label="Firm expense pages">
          <button matButton type="button" (click)="expensePage.set(b.expensePage - 1)" [disabled]="b.expensePage <= 1 || cmd.busy() || cmd.uncertain()">Previous expenses</button>
          <span>Expense page {{ b.expensePage }}</span>
          <button matButton type="button" (click)="expensePage.set(b.expensePage + 1)" [disabled]="!b.hasMoreExpenses || cmd.busy() || cmd.uncertain()">Next expenses</button>
        </nav>
      </section>
      <section class="panel" aria-labelledby="ftb-heading">
        <h2 id="ftb-heading">Firm trial balance</h2>
        <form class="inline-form" (submit)="$event.preventDefault(); trialBalance()">
          <label>From period <input name="from" [(ngModel)]="from" maxlength="7" placeholder="YYYY-MM" /></label>
          <label>To period <input name="to" [(ngModel)]="to" maxlength="7" placeholder="YYYY-MM" /></label>
          <button matButton="outlined" type="submit" [disabled]="tbBusy()">Calculate</button>
          <button matButton="outlined" type="button" (click)="exportTrialBalance()" [disabled]="tbBusy() || exportingTb() || !tb()">{{ exportingTb() ? 'Preparing export…' : 'Export trial balance and P&L' }}</button>
        </form>
        @if (tbError()) { <p role="alert" class="error-text">{{ tbError() }}</p> }
        @if (tbExportMessage()) { <p [attr.role]="tbExportFailed() ? 'alert' : 'status'" [class.error-text]="tbExportFailed()">{{ tbExportMessage() }}</p> }
        @if (tb(); as t) {
          <div class="table-scroll"><table>
            <caption>Firm trial balance {{ t.fromPeriod }} to {{ t.toPeriod }}</caption>
            <thead><tr><th>Account</th><th class="number">Opening Dr</th><th class="number">Opening Cr</th><th class="number">Movement Dr</th><th class="number">Movement Cr</th><th class="number">Closing Dr</th><th class="number">Closing Cr</th></tr></thead>
            <tbody>@for (r of t.rows; track r.accountId) {
              <tr><th scope="row">{{ r.code }} {{ r.name }}</th><td class="number">{{ r.openingDebit | money }}</td><td class="number">{{ r.openingCredit | money }}</td>
                <td class="number">{{ r.movementDebit | money }}</td><td class="number">{{ r.movementCredit | money }}</td><td class="number">{{ r.closingDebit | money }}</td><td class="number">{{ r.closingCredit | money }}</td></tr>
            }</tbody>
            <tfoot><tr><th>Totals</th><td></td><td></td><td></td><td></td><td class="number"><strong>{{ t.totalDebit | money }}</strong></td><td class="number"><strong>{{ t.totalCredit | money }}</strong></td></tr></tfoot>
          </table></div>
          <p aria-label="Firm financial summary">{{ t.balanced ? 'Balanced.' : 'NOT balanced.' }} Selected-period P&amp;L ({{ t.currency ?? 'currency not configured' }}): revenue {{ t.revenue | money }}, expenses {{ t.expenses | money }}, profit {{ t.profit | money }}.
            Closing position: assets {{ t.assets | money }} = liabilities {{ t.liabilities | money }} + equity {{ t.equity | money }} + cumulative P&amp;L {{ t.cumulativeProfit | money }}: {{ t.positionReconciles ? 'reconciles' : 'does not reconcile' }}.</p>
          <p><small>Accounting-period basis: posted journals are assigned to the period shown below; the posted timestamp is audit context. Reversals and adjustments affect their assigned period. Opening-balance and YEAR_END_CLOSE journals remain in the trial balance but are excluded from operating P&amp;L. Mixed currencies fail closed until separately translated.</small></p>
          <h3>Monthly profit and loss</h3>
          @if (t.monthlyProfitLoss.length) {
            <p>One row for each accounting month in the range. The months add up to the selected-period totals above. The comparison is the same month one year earlier; a month without a prior-year accounting period shows No period, never zero.
              Profit here is posted firm-ledger revenue less expense, which differs from billed less staff cost in Practice analytics.</p>
            <div class="table-scroll"><table>
              <caption>Monthly profit and loss from {{ t.fromPeriod }} to {{ t.toPeriod }} in {{ t.currency ?? 'unconfigured currency' }}</caption>
              <thead><tr><th>Month</th><th class="number">Revenue</th><th class="number">Expenses</th><th class="number">Profit</th><th class="number">Profit, same month last year</th></tr></thead>
              <tbody>@for (m of t.monthlyProfitLoss; track m.periodCode) {
                <tr><th scope="row">{{ m.periodCode }}</th><td class="number">{{ m.revenue | money }}</td><td class="number">{{ m.expenses | money }}</td>
                  <td class="number">{{ m.profit | money }}</td><td class="number">{{ m.priorYearProfit === null ? 'No period' : (m.priorYearProfit | money) }}</td></tr>
              }</tbody>
              <tfoot><tr><th scope="row">Total</th><td class="number"><strong>{{ t.revenue | money }}</strong></td><td class="number"><strong>{{ t.expenses | money }}</strong></td>
                <td class="number"><strong>{{ t.profit | money }}</strong></td><td></td></tr></tfoot>
            </table></div>
          } @else {
            <p>No accounting period exists in this range.</p>
          }
          <h3>Profit and loss journal detail</h3>
          <p>These posted revenue and expense lines reconcile to the P&amp;L totals above. {{ t.totalActivityCount }} activity lines; page {{ t.activityPage }}.</p>
          <div class="table-scroll"><table>
            <caption>Profit and loss activity from {{ t.fromPeriod }} to {{ t.toPeriod }} in {{ t.currency ?? 'unconfigured currency' }}</caption>
            <thead><tr><th>Period</th><th>Posted at</th><th>Journal</th><th>Purpose</th><th>Account</th><th>Description</th><th class="number">Revenue activity</th><th class="number">Expense activity</th></tr></thead>
            <tbody>@for (a of t.profitLossActivity; track a.lineId) {
              <tr><td>{{ a.periodCode }}</td><td>{{ a.postedAt }}</td><td><code>{{ a.journalNumber }}</code></td><td>{{ a.postingPurpose }}</td>
                <th scope="row">{{ a.accountCode }} {{ a.accountName }}</th><td>{{ a.description }}</td>
                <td class="number">{{ a.revenueActivity | money }}</td><td class="number">{{ a.expenseActivity | money }}</td></tr>
            } @empty { <tr><td colspan="8">No posted revenue or expense activity in the selected periods.</td></tr> }</tbody>
          </table></div>
          <div class="inline-form" aria-label="Profit and loss activity pages">
            <button matButton="outlined" type="button" (click)="trialBalance(t.activityPage - 1)" [disabled]="tbBusy() || t.activityPage <= 1">Previous activity page</button>
            <button matButton="outlined" type="button" (click)="trialBalance(t.activityPage + 1)" [disabled]="tbBusy() || !t.hasMoreActivity">Next activity page</button>
          </div>
        }
      </section>
    }
    @if (cmd.uncertain() && pendingPostId()) {
      <section class="panel" aria-labelledby="post-recovery-heading">
        <h2 id="post-recovery-heading">Verify the saved firm-books state</h2>
        <p>The post response was lost. Refresh the exact expense before taking another action. AuditSphere will not resend the unresolved request.</p>
        @if (postVerificationMessage()) { <p role="status">{{ postVerificationMessage() }}</p> }
        @if (postReconciliation() === 'POSTED') {
          <p role="status">Persisted state confirms this expense is posted to the firm ledger.</p>
          <button matButton="outlined" (click)="clearUnresolvedPost()" [disabled]="verifyingPost()">Acknowledge verified posting</button>
        } @else if (postReconciliation() === 'APPROVED') {
          <p role="status">Persisted state confirms the expense remains approved. Review it before allowing a deliberate, idempotent post attempt.</p>
          <button matButton="outlined" (click)="clearUnresolvedPost()" [disabled]="verifyingPost()">Acknowledge and allow a new post attempt</button>
        } @else {
          <button matButton="outlined" (click)="verifyPostState()" [disabled]="verifyingPost()">{{ verifyingPost() ? 'Refreshing persisted state…' : 'Refresh persisted firm-books state' }}</button>
        }
      </section>
    }
    @if (cmd.uncertain()) {
      @if (pendingExpenseAction(); as pending) {
        <section class="panel" aria-labelledby="expense-action-recovery-heading">
          <h2 id="expense-action-recovery-heading">Verify the saved expense action</h2>
          <p>The {{ pending.action === 'submit' ? 'submission' : pending.target === 'APPROVED' ? 'approval' : 'rejection' }} response was not confirmed. Refresh the exact expense before repeating anything. AuditSphere will not retry this action automatically.</p>
          @if (expenseActionVerificationMessage()) { <p role="status">{{ expenseActionVerificationMessage() }}</p> }
          @if (expenseActionReconciliation() === 'APPLIED') {
            <p role="status">Persisted state confirms the requested expense action was saved.</p>
            <button matButton="outlined" (click)="clearUnresolvedExpenseAction()">Acknowledge verified expense action</button>
          } @else if (expenseActionReconciliation() === 'UNCHANGED') {
            <p role="status">The exact expense is still {{ unchangedExpenseStatus() }}. Review it before allowing a deliberate retry.</p>
            <button matButton="outlined" (click)="clearUnresolvedExpenseAction()">Acknowledge unchanged state and allow deliberate retry</button>
          } @else {
            <button matButton="outlined" (click)="verifyExpenseAction()" [disabled]="verifyingExpenseAction()">
              {{ verifyingExpenseAction() ? 'Refreshing persisted expense state…' : 'Refresh persisted expense state' }}
            </button>
          }
        </section>
      }
    }
    @if (!cmd.uncertain() || !pendingPostId() && !pendingExpenseAction() && !pendingExpenseCreate()) {
      <audit-command-message [message]="cmd.message()" [failed]="cmd.failed()" />
    }
  `,
})
export class FirmBooks {
  private readonly api = inject(Api);
  private readonly drafts = inject(Drafts);
  private readonly tabDrafts = inject(TabDrafts);
  private readonly session = inject(SessionService);
  private readonly dialog = inject(MatDialog);
  readonly expensePage = signal(1);
  readonly books = this.api.resource(() => this.expensePage() === 1 ? '/api/ui/finance/books' : `/api/ui/finance/books?expensePage=${this.expensePage()}`, decodeBooks, 'Firm books require a firm-wide finance assignment.');
  readonly cmd = new CommandState(this.api);
  readonly pendingPostId = signal<string | null>(null);
  readonly pendingExpenseAction = signal<ExpenseAction | null>(null);
  readonly expenseActionReconciliation = signal<ExpenseActionReconciliation>(null);
  readonly expenseActionVerificationMessage = signal('');
  readonly unchangedExpenseStatus = signal('');
  readonly verifyingExpenseAction = signal(false);
  readonly postReconciliation = signal<'POSTED' | 'APPROVED' | 'UNVERIFIABLE' | null>(null);
  readonly postVerificationMessage = signal('');
  readonly verifyingPost = signal(false);
  readonly pendingExpenseCreate = signal<ExpenseCreateReference | null>(null);
  readonly expenseCreateReceipt = signal<ReturnType<typeof decodeExpenseCreateLookup>['receipt']>(null);
  readonly expenseCreateAbsent = signal(false);
  readonly expenseCreateMessage = signal('');
  readonly verifyingExpenseCreate = signal(false);
  readonly hasExpenseFile = signal(false);
  readonly hashingExpense = signal(false);
  readonly tb = signal<ReturnType<typeof decodeTrialBalance> | null>(null);
  readonly tbError = signal('');
  readonly tbBusy = signal(false);
  readonly exportingTb = signal(false);
  readonly tbExportMessage = signal('');
  readonly tbExportFailed = signal(false);
  private readonly month = new Date().toISOString().slice(0, 7);
  from = this.month;
  to = this.month;
  draft = { date: new Date().toISOString().slice(0, 10), category: 'RENT', payee: '', description: '', amount: '', currency: 'QAR', expenseAccount: '', paymentAccount: '' };
  private file: File | null = null;
  private draftTimer?: ReturnType<typeof setTimeout>;
  private readonly expenseCreateScope = { entity: 'firm-books/expense-create', baseRevision: '0'.repeat(64) };

  private static validDraft(value: unknown): FirmBooks['draft'] | null {
    if (!value || typeof value !== 'object') return null;
    const v = value as Record<string, unknown>;
    const str = (k: string, max: number) => typeof v[k] === 'string' && (v[k] as string).length <= max ? v[k] as string : null;
    return str('date', 10) && str('category', 40) && str('payee', 200) && str('description', 500) &&
      str('amount', 30) && str('currency', 3) && str('expenseAccount', 64) && str('paymentAccount', 64)
      ? { date: str('date', 10)!, category: str('category', 40)!, payee: str('payee', 200)!, description: str('description', 500)!,
          amount: str('amount', 30)!, currency: str('currency', 3)!, expenseAccount: str('expenseAccount', 64)!, paymentAccount: str('paymentAccount', 64)! }
      : null;
  }
  constructor() {
    const saved = this.drafts.load('firm-books-expense', FirmBooks.validDraft);
    if (saved) this.draft = saved;
    let generation = this.session.invalidation();
    effect(() => {
      const nextGeneration = this.session.invalidation();
      this.session.current();
      this.books.data();
      untracked(() => {
        if (nextGeneration !== generation) {
          generation = nextGeneration;
          this.pendingExpenseCreate.set(null);
          this.expenseCreateReceipt.set(null);
          this.expenseCreateAbsent.set(false);
          this.cmd.uncertain.set(false);
          this.cmd.failed.set(false);
          this.file = null;
          this.hasExpenseFile.set(false);
          return;
        }
        if (this.pendingExpenseCreate()) return;
        const pending = this.tabDrafts.readPendingRequest(this.expenseCreateScope);
        if (pending.state === 'ready') {
          this.pendingExpenseCreate.set(pending.draft.value);
          this.expenseCreateReceipt.set(null);
          this.expenseCreateAbsent.set(false);
          this.cmd.uncertain.set(true);
          this.cmd.failed.set(true);
          this.cmd.message.set(UNKNOWN_OUTCOME);
          this.expenseCreateMessage.set(UNKNOWN_OUTCOME);
        }
      });
    });
    inject(DestroyRef).onDestroy(() => clearTimeout(this.draftTimer));
  }
  touch(): void {
    clearTimeout(this.draftTimer);
    this.draftTimer = setTimeout(() => this.drafts.save('firm-books-expense', this.draft), 800);
  }

  pick(event: Event, max: number): void {
    const f = (event.target as HTMLInputElement).files?.[0] ?? null;
    this.file = f && f.size > 0 && f.size <= max ? f : null;
    this.hasExpenseFile.set(this.file !== null);
    if (f && !this.file) {
      this.cmd.failed.set(true);
      this.cmd.message.set('The source document must be between 1 byte and 5 MB.');
      this.expenseCreateMessage.set('The source document must be between 1 byte and 5 MB.');
    }
  }
  async record(): Promise<void> {
    if (this.cmd.busy()) return;
    if (this.hashingExpense()) return;
    const pending = this.pendingExpenseCreate();
    if (pending && (!this.cmd.uncertain() || !this.expenseCreateAbsent())) return;
    if (!pending && this.cmd.uncertain()) return;
    const sourceFile = this.file;
    const amount = decimalInput(this.draft.amount, 2);
    if (!amount || !sourceFile || !this.draft.expenseAccount || !this.draft.paymentAccount) {
      this.cmd.failed.set(true);
      this.cmd.message.set('Enter a valid amount (up to 2 decimals), both accounts and a source document.');
      if (pending) this.expenseCreateMessage.set('The original request is still unresolved. Restore its exact fields and source file before retrying.');
      return;
    }
    const session = this.session.current();
    if (!session?.staff) {
      this.cmd.failed.set(true);
      this.cmd.message.set('Sign in with an authorized FinanceManager account to record an expense.');
      return;
    }
    const requestId = pending?.requestId ?? crypto.randomUUID();
    const startingGeneration = this.session.invalidation();
    const startingUserId = session.userId;
    const startingFirmId = session.firmId;
    let requestHash: string;
    this.hashingExpense.set(true);
    try {
      requestHash = await hashExpenseCreation({ firmId: session.firmId, actorId: session.userId, requestId,
        date: this.draft.date, category: this.draft.category, payee: this.draft.payee,
        description: this.draft.description, amount, currency: this.draft.currency,
        expenseAccountId: this.draft.expenseAccount, paymentAccountId: this.draft.paymentAccount, file: sourceFile });
    } catch {
      this.cmd.failed.set(true);
      this.cmd.message.set('The exact expense request could not be secured in this browser. No expense was sent.');
      return;
    } finally {
      this.hashingExpense.set(false);
    }
    const currentSession = this.session.current();
    if (startingGeneration !== this.session.invalidation() || !currentSession?.staff ||
        currentSession.userId !== startingUserId || currentSession.firmId !== startingFirmId) {
      this.cmd.failed.set(true);
      this.cmd.message.set('Your authorized session changed while securing this request. No expense was sent; sign in again and verify the saved request.');
      return;
    }
    if (pending && pending.requestHash !== requestHash) {
      this.expenseCreateMessage.set('The selected source file or form fields differ from the unresolved request. Restore the exact original values; this reference cannot be reused for changed content.');
      return;
    }
    const reference = pending ?? { requestId, requestHash };
    if (!pending && !this.tabDrafts.save(this.expenseCreateScope, reference, expenseCreateReference, true)) {
      this.cmd.failed.set(true);
      this.cmd.message.set('Recovery storage is unavailable in this tab. No expense was sent.');
      return;
    }
    if (!pending) this.pendingExpenseCreate.set(reference);
    this.expenseCreateReceipt.set(null);
    this.expenseCreateAbsent.set(false);
    this.expenseCreateMessage.set('');
    this.cmd.uncertain.set(false);
    this.cmd.failed.set(false);
    this.cmd.message.set('');
    this.cmd.busy.set(true);
    this.drafts.save('firm-books-expense', this.draft);
    const form = new FormData();
    form.set('expenseDate', this.draft.date); form.set('category', this.draft.category); form.set('payee', this.draft.payee);
    form.set('description', this.draft.description); form.set('amount', amount); form.set('currency', this.draft.currency.toUpperCase());
    form.set('expenseAccountId', this.draft.expenseAccount); form.set('paymentAccountId', this.draft.paymentAccount); form.set('evidence', sourceFile);
    form.set('requestId', reference.requestId);
    form.set('requestHash', reference.requestHash);
    try {
      const result = await this.api.upload<unknown>('/api/ui/finance/books/expenses', form);
      if (!result.ok) {
        this.cmd.failed.set(true);
        this.cmd.message.set(result.message);
        if (result.unknown || pending) {
          this.cmd.uncertain.set(true);
          this.expenseCreateMessage.set(result.message);
        } else {
          this.clearExpenseCreateReference();
        }
        return;
      }
      try {
        decodeExpenseId(result.value, 'expenseId');
        this.clearExpenseCreateReference();
        this.draft = { ...this.draft, payee: '', description: '', amount: '' };
        this.drafts.save('firm-books-expense', this.draft);
        this.file = null;
        this.hasExpenseFile.set(false);
        this.cmd.failed.set(false);
        this.cmd.message.set('Expense recorded as a draft.');
      } catch {
        this.cmd.failed.set(true);
        this.cmd.uncertain.set(true);
        this.cmd.message.set(UNKNOWN_OUTCOME);
        this.expenseCreateMessage.set(UNKNOWN_OUTCOME);
      }
    } catch {
      this.cmd.failed.set(true);
      this.cmd.uncertain.set(true);
      this.cmd.message.set(UNKNOWN_OUTCOME);
      this.expenseCreateMessage.set(UNKNOWN_OUTCOME);
    } finally {
      this.cmd.busy.set(false);
      this.books.reload();
    }
  }

  private clearExpenseCreateReference(): void {
    this.tabDrafts.clear(this.expenseCreateScope.entity);
    this.pendingExpenseCreate.set(null);
    this.expenseCreateReceipt.set(null);
    this.expenseCreateAbsent.set(false);
    this.expenseCreateMessage.set('');
    this.cmd.uncertain.set(false);
  }

  async verifyExpenseCreation(): Promise<void> {
    const pending = this.pendingExpenseCreate();
    if (!pending || this.verifyingExpenseCreate()) return;
    this.cmd.uncertain.set(true);
    this.verifyingExpenseCreate.set(true);
    this.expenseCreateReceipt.set(null);
    this.expenseCreateMessage.set('');
    this.expenseCreateAbsent.set(false);
    try {
      const lookup = await this.api.get(`/api/ui/finance/books/expenses/receipts/${pending.requestId}?requestHash=${pending.requestHash}`, decodeExpenseCreateLookup);
      if (lookup.found && lookup.receipt && this.matchesExpenseCreateReceipt(lookup.receipt, pending)) {
        this.expenseCreateReceipt.set(lookup.receipt);
        this.expenseCreateMessage.set('The retained receipt confirms the exact expense was saved.');
        this.books.reload();
      } else if (!lookup.found) {
        this.expenseCreateAbsent.set(true);
        this.expenseCreateMessage.set('No matching expense receipt is retained yet. A retry stays bound to the same request reference and exact source file.');
        this.books.reload();
      } else {
        this.expenseCreateMessage.set('The saved expense did not match this exact request reference. Keep the action unresolved and contact a firm administrator.');
      }
    } catch {
      this.expenseCreateMessage.set('The saved expense could not be verified. Keep this request unresolved and check again.');
    } finally {
      this.verifyingExpenseCreate.set(false);
    }
  }

  private matchesExpenseCreateReceipt(receipt: NonNullable<ReturnType<typeof decodeExpenseCreateLookup>['receipt']>, reference: ExpenseCreateReference): boolean {
    return receipt.actorId === this.session.current()?.userId && receipt.requestId === reference.requestId &&
      receipt.requestHash === reference.requestHash && receipt.status.length > 0;
  }

  acknowledgeExpenseCreation(): void {
    const receipt = this.expenseCreateReceipt();
    const pending = this.pendingExpenseCreate();
    if (!receipt || !pending || !this.matchesExpenseCreateReceipt(receipt, pending)) return;
    this.clearExpenseCreateReference();
    this.draft = { ...this.draft, payee: '', description: '', amount: '' };
    this.drafts.save('firm-books-expense', this.draft);
    this.file = null;
    this.hasExpenseFile.set(false);
    this.cmd.failed.set(false);
    this.cmd.message.set('Persisted state confirms the saved expense. The request was not repeated.');
    this.books.reload();
  }
  act(id: string, action: 'submit' | 'post', success: string): void {
    if (action === 'post') {
      this.pendingPostId.set(id);
      this.postReconciliation.set(null);
      this.postVerificationMessage.set('');
    } else {
      this.pendingExpenseAction.set({ expenseId: id, action, previousStatus: 'DRAFT', target: null });
      this.expenseActionReconciliation.set(null);
      this.expenseActionVerificationMessage.set('');
    }
    void this.cmd.run(`/api/ui/finance/books/expenses/${id}/${action}`, {}, success).then(succeeded => {
      if (action === 'post' && (succeeded || !this.cmd.uncertain())) this.pendingPostId.set(null);
      if (action === 'submit' && (succeeded || !this.cmd.uncertain())) this.pendingExpenseAction.set(null);
    }).finally(() => this.books.reload());
  }
  review(id: string, approve: boolean, maxReviewCommentLength = 1000): void {
    const previousStatus = this.books.data()?.expenses.find(expense => expense.id === id)?.status;
    if (previousStatus !== 'SUBMITTED' && previousStatus !== 'APPROVED') return;
    if (approve && previousStatus !== 'SUBMITTED') return;
    if (approve) {
      this.submitReview(id, true, 'Agreed to the source document.', 'SUBMITTED');
      return;
    }

    this.dialog.open(FirmExpenseRejectionDialog, {
      width: 'min(560px, calc(100vw - 32px))',
      ariaLabel: 'Reject expense',
      data: maxReviewCommentLength,
    }).afterClosed().subscribe((reason: string | undefined) => {
      if (reason) this.submitReview(id, false, reason, previousStatus);
    });
  }

  private submitReview(id: string, approve: boolean, comment: string, previousStatus: 'SUBMITTED' | 'APPROVED'): void {
    this.pendingExpenseAction.set({ expenseId: id, action: 'review', previousStatus, target: approve ? 'APPROVED' : 'REJECTED' });
    this.expenseActionReconciliation.set(null);
    this.expenseActionVerificationMessage.set('');
    this.cmd.run(`/api/ui/finance/books/expenses/${id}/review`, { approve, comment },
      approve ? 'Approved.' : 'Rejected with the recorded reason.').then(succeeded => {
        if (succeeded || !this.cmd.uncertain()) this.pendingExpenseAction.set(null);
      }).finally(() => this.books.reload());
  }

  async verifyExpenseAction(): Promise<void> {
    const pending = this.pendingExpenseAction();
    if (!pending || !this.cmd.uncertain() || this.verifyingExpenseAction()) return;
    this.verifyingExpenseAction.set(true);
    this.expenseActionReconciliation.set(null);
    this.expenseActionVerificationMessage.set('');
    this.unchangedExpenseStatus.set('');
    try {
      const persisted = await this.api.get(`/api/ui/finance/books?expenseId=${pending.expenseId}`, decodeBooks);
      const target = persisted.expenses.find(expense => expense.id === pending.expenseId);
      if (!target) {
        this.expenseActionReconciliation.set('UNVERIFIABLE');
        this.expenseActionVerificationMessage.set('The exact expense was not present in the refreshed list. Keep this action unresolved and refresh again.');
      } else {
        const applied = pending.action === 'submit'
          ? ['SUBMITTED', 'APPROVED', 'REJECTED', 'POSTED'].includes(target.status)
          : target.status === pending.target || pending.target === 'APPROVED' && target.status === 'POSTED';
        const unchanged = target.status === pending.previousStatus;
        if (applied) {
          this.expenseActionReconciliation.set('APPLIED');
          this.expenseActionVerificationMessage.set('The exact expense was found in refreshed persisted firm-books state.');
        } else if (unchanged) {
          this.expenseActionReconciliation.set('UNCHANGED');
          this.unchangedExpenseStatus.set(target.status);
          this.expenseActionVerificationMessage.set('The exact expense was found in refreshed persisted firm-books state.');
        } else {
          this.expenseActionReconciliation.set('UNVERIFIABLE');
          this.expenseActionVerificationMessage.set('The expense changed to a different state while the request was unresolved. Keep the action unresolved and review the latest state.');
        }
      }
      this.books.reload();
    } catch {
      this.expenseActionReconciliation.set('UNVERIFIABLE');
      this.expenseActionVerificationMessage.set('Persisted firm-books state could not be verified. Keep this action unresolved and retry the refresh.');
    } finally {
      this.verifyingExpenseAction.set(false);
    }
  }

  clearUnresolvedExpenseAction(): void {
    if (this.verifyingExpenseAction() || !['APPLIED', 'UNCHANGED'].includes(this.expenseActionReconciliation() ?? '')) return;
    const applied = this.expenseActionReconciliation() === 'APPLIED';
    this.cmd.uncertain.set(false);
    this.cmd.failed.set(false);
    this.cmd.message.set(applied
      ? 'Persisted state confirms the saved expense action. The lost request was not repeated.'
      : 'Persisted state confirms the expense remains unchanged. A deliberate retry is available after review.');
    this.pendingExpenseAction.set(null);
    this.expenseActionReconciliation.set(null);
    this.expenseActionVerificationMessage.set('');
    this.unchangedExpenseStatus.set('');
  }

  async verifyPostState(): Promise<void> {
    const id = this.pendingPostId();
    if (!id || this.verifyingPost()) return;
    this.verifyingPost.set(true);
    this.postVerificationMessage.set('');
    try {
      const persisted = await this.api.get(`/api/ui/finance/books?expenseId=${id}`, decodeBooks);
      const target = persisted.expenses.find(expense => expense.id === id);
      const status = target?.status === 'POSTED' ? 'POSTED' : target?.status === 'APPROVED' ? 'APPROVED' : 'UNVERIFIABLE';
      this.postReconciliation.set(status);
      this.postVerificationMessage.set(status === 'UNVERIFIABLE'
        ? 'The exact expense could not be confirmed in an approved or posted state. Keep this action unresolved and refresh again.'
        : 'The exact expense was found in refreshed persisted firm-books state.');
      this.books.reload();
    } catch {
      this.postReconciliation.set(null);
      this.postVerificationMessage.set('Persisted firm-books state could not be verified. Keep this action unresolved and retry the refresh.');
    } finally {
      this.verifyingPost.set(false);
    }
  }

  clearUnresolvedPost(): void {
    const status = this.postReconciliation();
    if (this.verifyingPost() || status !== 'POSTED' && status !== 'APPROVED') return;
    this.cmd.uncertain.set(false);
    this.cmd.failed.set(false);
    this.cmd.message.set(status === 'POSTED'
      ? 'Persisted state confirms this expense is posted. The lost request was not repeated.'
      : 'Persisted state confirms this expense remains approved. A new post attempt is available after review.');
    this.pendingPostId.set(null);
    this.postReconciliation.set(null);
    this.postVerificationMessage.set('');
  }

  async trialBalance(activityPage?: number): Promise<void> {
    if (this.tbBusy()) return;
    const continuation = activityPage !== undefined;
    const page = activityPage ?? 1;
    const priorReport = this.tb();
    const reportIdentity = continuation ? priorReport?.reportIdentity : undefined;
    if (continuation && !reportIdentity) {
      this.tbError.set('Reload the first report page before continuing.');
      this.tb.set(null);
      return;
    }
    const from = (continuation && priorReport ? priorReport.fromPeriod : this.from).trim();
    const to = (continuation && priorReport ? priorReport.toPeriod : this.to).trim();
    this.tbBusy.set(true); this.tbError.set(''); this.tbExportMessage.set(''); this.tb.set(null);
    try {
      const identityQuery = reportIdentity ? `&reportIdentity=${encodeURIComponent(reportIdentity)}` : '';
      const result = await this.api.get(`/api/ui/finance/books/trial-balance?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}&activityPage=${page}${identityQuery}`, decodeTrialBalance);
      if (reportIdentity && result.reportIdentity !== reportIdentity)
        throw new Error('The firm-books report changed. Reload the first page before continuing.');
      this.tb.set(result);
    } catch (e) {
      this.tbError.set(e instanceof Error && e.message ? e.message : 'Trial balance unavailable.');
    } finally { this.tbBusy.set(false); }
  }

  async exportTrialBalance(): Promise<void> {
    const report = this.tb();
    if (!report || this.exportingTb() || this.tbBusy()) return;
    this.exportingTb.set(true); this.tbExportMessage.set(''); this.tbExportFailed.set(false);
    const result = await this.api.download('/api/ui/finance/books/trial-balance/export',
      { fromPeriod: report.fromPeriod, toPeriod: report.toPeriod, reportIdentity: report.reportIdentity }, metadata =>
        metadata.fileName === `firm-trial-balance-${report.fromPeriod}-${report.toPeriod}.csv` &&
        metadata.contentType.startsWith('text/csv') && metadata.byteCount <= 8_000_000 &&
        metadata.headers['x-firm-trial-balance-from'] === report.fromPeriod &&
        metadata.headers['x-firm-trial-balance-to'] === report.toPeriod &&
        metadata.headers['x-firm-trial-balance-currency'] === (report.currency ?? '') &&
        metadata.headers['x-firm-trial-balance-identity'] === report.reportIdentity);
    this.exportingTb.set(false); this.tbExportFailed.set(!result.ok);
    this.tbExportMessage.set(result.ok
      ? `The trial balance and P&L detail for ${report.fromPeriod} to ${report.toPeriod} were exported.`
      : result.message);
  }
}
