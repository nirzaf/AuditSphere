import { PendingTasks } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { vi } from 'vitest';
import { FirmBooks, FirmExpenseRejectionDialog } from './books';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { SessionService } from '../../core/session';
import { decode } from '../../core/decode';
import { decodeLedger, FirmLedger } from './ledger';

describe('firm ledger expense journals', () => {
  const response = { canCreateSetup: false, canClosePeriod: false, canReviewJournals: true, accessMode: 'OPERATIONAL',
      canPostJournals: true, canCreateJournals: true, canReversePostings: false, canReopenPeriod: false,
      periods: [], accounts: [], postings: [], journals: [{ id: '11111111-1111-4111-8111-111111111111',
        periodId: '22222222-2222-4222-8222-222222222222', periodCode: '2026-01', journalNumber: 'EXP-1', sourceKind: 'EXPENSE',
        sourceKey: '33333333-3333-4333-8333-333333333333', sourceRevision: 1, postingPurpose: 'EXPENSE', currency: 'QAR',
        status: 'CANCELLED', createdByUserId: '44444444-4444-4444-8444-444444444444', approvedByUserId: null,
        createdAt: '2026-01-01T00:00:00Z', approvedAt: null, postedAt: null, supportingEvidenceFileName: null,
        supportingEvidenceSha256: null, lines: [] }] };

  it('accepts CANCELLED as a retained terminal status and rejects unknown statuses', () => {
    expect(decode(decodeLedger, response).journals[0].status).toBe('CANCELLED');
    expect(() => decode(decodeLedger, { ...response, journals: [{ ...response.journals[0], status: 'UNKNOWN' }] })).toThrow();
  });

  it('keeps expense transitions in Firm expenses while retaining manual posting', async () => {
    TestBed.configureTestingModule({ imports: [FirmLedger], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    const userId = '55555555-5555-4555-8555-555555555555';
    TestBed.inject(SessionService).current.set({ userId, firmId: userId, generation: '1', staff: true });
    const fixture = TestBed.createComponent(FirmLedger), http = TestBed.inject(HttpTestingController);
    const expense = { ...response.journals[0], status: 'APPROVED' };
    const manual = { ...expense, id: userId, journalNumber: 'MANUAL-1', sourceKind: 'MANUAL' };
    try {
      fixture.detectChanges(); TestBed.tick();
      http.expectOne('/api/ui/finance').flush({ ...response, journals: [expense, manual] });
      TestBed.tick(); fixture.detectChanges();
      const rows = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('tr'));
      const expenseRow = rows.find(row => row.querySelector('th')?.textContent === expense.journalNumber);
      const manualRow = rows.find(row => row.querySelector('th')?.textContent === manual.journalNumber);
      expect(expenseRow?.querySelector('a')?.textContent).toContain('Open Firm expenses');
      expect(expenseRow?.querySelector('button')).toBeNull();
      expect(manualRow?.querySelector('button')?.textContent).toBe('Post');
      await fixture.componentInstance.actOnJournal(expense.id, 'post');
      http.expectNone(`/api/ui/finance/journals/${expense.id}/post`);
      http.verify();
    } finally { fixture.destroy(); TestBed.resetTestingModule(); }
  });
});

describe('firm expense rejection reason', () => {
  beforeEach(() => TestBed.configureTestingModule({
    imports: [FirmExpenseRejectionDialog],
    providers: [{ provide: MAT_DIALOG_DATA, useValue: 1000 }, { provide: MatDialogRef, useValue: { close: vi.fn() } }],
  }));

  afterEach(() => TestBed.resetTestingModule());

  it('requires a nonblank reviewer reason and trims it before closing', () => {
    const fixture = TestBed.createComponent(FirmExpenseRejectionDialog);
    fixture.detectChanges();
    const dialog = fixture.componentInstance;
    const close = TestBed.inject(MatDialogRef).close;
    const submit = fixture.nativeElement.querySelector('button[matButton="filled"]') as HTMLButtonElement;
    const reason = fixture.nativeElement.querySelector('#expense-rejection-reason') as HTMLTextAreaElement;

    const enter = (value: string) => {
      reason.value = value;
      reason.dispatchEvent(new Event('input'));
      fixture.detectChanges();
    };

    expect(submit.disabled).toBe(true);
    const completeUnrelatedWork = TestBed.inject(PendingTasks).add();
    try { enter('   '); } finally { completeUnrelatedWork(); }
    expect(submit.disabled).toBe(true);
    dialog.submit();
    expect(close).not.toHaveBeenCalled();

    enter('  Missing supporting receipt.  ');
    expect(submit.disabled).toBe(false);
    submit.click();
    fixture.detectChanges();
    expect(close).toHaveBeenCalledWith('Missing supporting receipt.');
    fixture.destroy();
  });
});

describe('firm expense paging and exact recovery', () => {
  it('offers rejection for an approved unposted expense only to an independent reviewer', async () => {
    TestBed.configureTestingModule({ imports: [FirmBooks], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    const userId = '11111111-1111-4111-8111-111111111111';
    TestBed.inject(SessionService).current.set({ userId, firmId: userId, generation: '1', staff: true });
    const fixture = TestBed.createComponent(FirmBooks), http = TestBed.inject(HttpTestingController);
    const id = '22222222-2222-4222-8222-222222222222';
    try {
      fixture.detectChanges(); TestBed.tick();
      http.expectOne('/api/ui/finance/books').flush({ accounts: [], categories: ['OTHER'], canPrepare: false, canReview: true,
        accessMode: 'OPERATIONAL', maxEvidenceBytes: 5242880, maxReviewCommentLength: 1000, expensePage: 1, hasMoreExpenses: false,
        expenses: [{ id, expenseDate: '2026-01-01', category: 'OTHER', payee: 'Synthetic supplier', description: 'Pending payment',
          amount: '1.00', currency: 'QAR', evidenceFileName: 'source.pdf', evidenceSha256: 'a'.repeat(64), status: 'APPROVED',
          reviewComment: 'Approved', preparedByMe: false }] });
      TestBed.tick(); fixture.detectChanges();
      expect(fixture.nativeElement.textContent).toContain('Reject before posting');
      expect(fixture.nativeElement.textContent).not.toContain('Post to ledger');
      http.verify();
    } finally { fixture.destroy(); TestBed.resetTestingModule(); }
  });

  it('navigates continuation and recovers a posting by exact identity independently of the visible page', async () => {
    TestBed.configureTestingModule({ imports: [FirmBooks], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    const userId = '11111111-1111-4111-8111-111111111111';
    TestBed.inject(SessionService).current.set({ userId, firmId: userId, generation: '1', staff: true });
    const fixture = TestBed.createComponent(FirmBooks), http = TestBed.inject(HttpTestingController);
    const workspace = { accounts: [], expenses: [], categories: ['OTHER'], canPrepare: false, canReview: false, accessMode: 'READ_ONLY',
      accessReason: 'Synthetic firm books oversight reason',
      maxEvidenceBytes: 5242880, maxReviewCommentLength: 1000, expensePage: 1, hasMoreExpenses: true };
    const id = '22222222-2222-4222-8222-222222222222';
    try {
      fixture.detectChanges(); TestBed.tick();
      http.expectOne('/api/ui/finance/books').flush(workspace); TestBed.tick(); fixture.detectChanges();
      expect(fixture.nativeElement.textContent).toContain('Read-only — Synthetic firm books oversight reason');
      expect(fixture.nativeElement.querySelector('input[name="payee"]')).toBeNull();
      const next = [...fixture.nativeElement.querySelectorAll('button')].find((b: any) => b.textContent.includes('Next expenses')) as HTMLButtonElement;
      expect(next.disabled).toBe(false); next.click(); TestBed.tick();
      http.expectOne('/api/ui/finance/books?expensePage=2').flush({ ...workspace, expensePage: 2, hasMoreExpenses: false });
      TestBed.tick(); fixture.detectChanges();
      expect(fixture.nativeElement.textContent).toContain('Expense page 2');
      const finalNext = [...fixture.nativeElement.querySelectorAll('button')].find((b: any) => b.textContent.includes('Next expenses')) as HTMLButtonElement;
      expect(finalNext.disabled).toBe(true);
      fixture.componentInstance.pendingPostId.set(id);
      const recovery = fixture.componentInstance.verifyPostState();
      http.expectOne(`/api/ui/finance/books?expenseId=${id}`).flush({ ...workspace, hasMoreExpenses: false, expenses: [{ id,
        expenseDate: '2026-01-01', category: 'OTHER', payee: 'Synthetic supplier', description: 'Retained source', amount: '1.00', currency: 'QAR',
        evidenceFileName: 'source.pdf', evidenceSha256: 'a'.repeat(64), status: 'POSTED', reviewComment: null, preparedByMe: true }] });
      await recovery;
      expect(fixture.componentInstance.postReconciliation()).toBe('POSTED');
      TestBed.tick(); http.match('/api/ui/finance/books?expensePage=2').forEach(request => request.flush({ ...workspace, expensePage: 2, hasMoreExpenses: false }));
      http.verify({ ignoreCancelled: true });
    } finally { fixture.destroy(); TestBed.resetTestingModule(); }
  });
});

describe('firm trial balance snapshot identity', () => {
  it('binds each activity continuation to the identity returned by the first page', async () => {
    TestBed.configureTestingModule({ imports: [FirmBooks], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    const userId = '11111111-1111-4111-8111-111111111111';
    TestBed.inject(SessionService).current.set({ userId, firmId: userId, generation: '1', staff: true });
    const fixture = TestBed.createComponent(FirmBooks), http = TestBed.inject(HttpTestingController);
    const workspace = { accounts: [], expenses: [], categories: ['OTHER'], canPrepare: false, canReview: false,
      maxEvidenceBytes: 5242880, maxReviewCommentLength: 1000, expensePage: 1, hasMoreExpenses: false };
    const identity = 'a'.repeat(64);
    const report = { fromPeriod: '2026-02', toPeriod: '2026-02', rows: [], totalDebit: '0.00', totalCredit: '0.00', balanced: true,
      revenue: '0.00', expenses: '0.00', profit: '0.00', cumulativeProfit: '0.00', assets: '0.00', liabilities: '0.00', equity: '0.00',
      positionReconciles: true, currency: 'QAR', activityPage: 1, activityPageSize: 100, totalActivityCount: 101, hasMoreActivity: true,
      profitLossActivity: [], monthlyProfitLoss: [], reportIdentity: identity };
    try {
      fixture.detectChanges(); TestBed.tick();
      http.expectOne('/api/ui/finance/books').flush(workspace); TestBed.tick(); fixture.detectChanges();
      fixture.componentInstance.from = '2026-02';
      fixture.componentInstance.to = '2026-02';

      const firstLoad = fixture.componentInstance.trialBalance();
      const ignoredOverlap = fixture.componentInstance.trialBalance(2);
      await ignoredOverlap;
      http.expectNone(request => request.url.includes('activityPage=2'));
      http.expectOne('/api/ui/finance/books/trial-balance?from=2026-02&to=2026-02&activityPage=1').flush(report);
      await firstLoad;
      expect(fixture.componentInstance.tb()?.reportIdentity).toBe(identity);

      const continuationLoad = fixture.componentInstance.trialBalance(2);
      http.expectOne(`/api/ui/finance/books/trial-balance?from=2026-02&to=2026-02&activityPage=2&reportIdentity=${identity}`)
        .flush({ ...report, activityPage: 2, hasMoreActivity: false });
      await continuationLoad;
      expect(fixture.componentInstance.tb()?.reportIdentity).toBe(identity);

      const previousLoad = fixture.componentInstance.trialBalance(1);
      http.expectOne(`/api/ui/finance/books/trial-balance?from=2026-02&to=2026-02&activityPage=1&reportIdentity=${identity}`)
        .flush(report);
      await previousLoad;
      expect(fixture.componentInstance.tb()?.reportIdentity).toBe(identity);

      const mismatchedLoad = fixture.componentInstance.trialBalance(2);
      http.expectOne(`/api/ui/finance/books/trial-balance?from=2026-02&to=2026-02&activityPage=2&reportIdentity=${identity}`)
        .flush({ ...report, activityPage: 2, reportIdentity: 'b'.repeat(64) });
      await mismatchedLoad;
      expect(fixture.componentInstance.tb()).toBeNull();
      expect(fixture.componentInstance.tbError()).toBe('The firm-books report changed. Reload the first page before continuing.');

      const freshLoad = fixture.componentInstance.trialBalance();
      http.expectOne('/api/ui/finance/books/trial-balance?from=2026-02&to=2026-02&activityPage=1').flush(report);
      await freshLoad;
      const staleLoad = fixture.componentInstance.trialBalance(2);
      http.expectOne(`/api/ui/finance/books/trial-balance?from=2026-02&to=2026-02&activityPage=2&reportIdentity=${identity}`)
        .flush({ code: 'generation.stale', message: 'The firm-books report changed. Reload the first page before continuing or exporting it.' },
          { status: 409, statusText: 'Conflict' });
      await staleLoad;
      expect(fixture.componentInstance.tb()).toBeNull();
      expect(fixture.componentInstance.tbError()).toBe('The firm-books report changed. Reload the first page before continuing or exporting it.');
      http.verify({ ignoreCancelled: true });
    } finally { fixture.destroy(); TestBed.resetTestingModule(); }
  });
});
