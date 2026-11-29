import { TestBed } from '@angular/core/testing';
import { PendingTasks } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { SessionService } from '../../core/session';
import { Api, CommandOutcome } from '../../core/api';
import { TabDrafts } from '../../core/tab-drafts';
import { AdjustmentJournal } from './journal';
import { decodeJournalReview, decodeJournalPreview, journalFields } from './journal-contracts';

const id = '11111111-1111-4111-8111-111111111111',
  actor = '22222222-2222-4222-8222-222222222222',
  root = '/api/ui/accounting/journals/' + id;
const lines = [
  { accountCode: '1000', debit: '100.123456', credit: '0' },
  { accountCode: '3000', debit: '0', credit: '100.123456' },
];
const v = {
  journalId: id,
  clientId: id,
  engagementId: id,
  journalNumber: 'AJ-SYN',
  status: 'Draft',
  revision: 1,
  reviewBasis: 'a'.repeat(64),
  datasetId: id,
  datasetRevision: 1,
  datasetDigest: 'b'.repeat(64),
  periodId: id,
  periodStart: '2026-01-01',
  periodEnd: '2026-12-31',
  bookId: id,
  currency: 'QAR',
  purpose: 'REPORTING_ADJUSTMENT',
  origin: 'AUDIT_PROPOSED',
  reason: 'Synthetic reason',
  evidenceReference: 'Synthetic evidence',
  returnReason: null,
  preparerId: actor,
  supersedesId: null,
  reversalOfId: null,
  lines,
  totalDebit: '100.123456',
  totalCredit: '100.123456',
  blocker: null,
  canEdit: true,
  canSubmit: true,
  canReturn: false,
  canPost: false,
  canReverse: false,
  historyCount: 0,
  historyPage: 1,
  history: [],
  managementDecision: null,
  sourceReflection: null,
  canReconcileReflection: false,
};
const preview = {
  action: 'UPDATE',
  reviewBasis: v.reviewBasis,
  requestHash: 'c'.repeat(64),
  canProceed: true,
  blocker: null,
  errors: [],
  totalDebit: '100.123456',
  totalCredit: '100.123456',
  lines,
};
describe('Exact native journal editor and receipt recovery', () => {
  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      imports: [AdjustmentJournal],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        {
          provide: ActivatedRoute,
          useValue: { paramMap: new BehaviorSubject(convertToParamMap({ id })) },
        },
      ],
    });
    TestBed.inject(SessionService).current.set({
      userId: actor,
      firmId: id,
      generation: '1',
      staff: true,
    });
  });
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify({ ignoreCancelled: true });
    TestBed.resetTestingModule();
    sessionStorage.clear();
  });
  function open(view: object = v) {
    const f = TestBed.createComponent(AdjustmentJournal);
    f.detectChanges();
    TestBed.tick();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(root + '/workspace?historyPage=1').flush(view);
    TestBed.tick();
    return { f, c: f.componentInstance, http };
  }
  it('explains a stale posting source while keeping independent return available', () => {
    // A loaded journal must render while unrelated Angular work is still pending.
    const finishUnrelatedWork = TestBed.inject(PendingTasks).add();
    try {
      const stale = 'A different or stale trial balance is currently accepted for this reporting context.';
      const { f } = open({ ...v, status: 'Submitted', canEdit: false, canSubmit: false,
        canReturn: true, canPost: false, postBlocker: stale });
      f.detectChanges();
      expect(f.nativeElement.textContent).toContain(stale);
      const post = f.nativeElement.querySelector('option[value="POST"]') as HTMLOptionElement;
      expect(post.disabled).toBe(true);
      const returnOption = f.nativeElement.querySelector('option[value="RETURN"]') as HTMLOptionElement;
      expect(returnOption.disabled).toBe(false);
      f.destroy();
    } finally {
      finishUnrelatedWork();
    }
  });

  async function prepare(c: AdjustmentJournal, http: HttpTestingController) {
    const task = c.prepare();
    http.expectOne(root + '/preview').flush({ value: preview });
    await task;
    TestBed.tick();
  }
  function receipt(requestId: string) {
    return {
      id,
      requestId,
      requestHash: preview.requestHash,
      journalId: id,
      resultJournalId: id,
      action: 'UPDATE',
      oldRevision: 1,
      newRevision: 2,
      oldStatus: 'Draft',
      newStatus: 'Draft',
      actorId: actor,
      reason: 'Synthetic reason',
      evidenceReference: 'Synthetic evidence',
      createdAt: '2026-10-02T22:00:00Z',
    };
  }
  it('requires fresh preview and assent and dispatches exactly once', async () => {
    const { f, c, http } = open();
    await c.execute();
    http.expectNone(root + '/actions');
    const trigger = Array.from(f.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>)
      .find(button => button.textContent?.includes('Preview exact journal action'))!;
    trigger.focus();
    await prepare(c, http);
    expect(document.activeElement?.textContent).toBe('Review exact journal action');
    await c.execute();
    http.expectNone(root + '/actions');
    c.reviewed.set(true);
    const first = c.execute();
    await c.execute();
    const request = http.expectOne(root + '/actions');
    expect(request.request.body.lines[0].debit).toBe('100.123456');
    expect(request.request.body.reviewed).toBe(true);
    request.flush({ value: receipt(request.request.body.requestId) });
    await first;
    TestBed.tick();
    http
      .expectOne(root + '/workspace?historyPage=1')
      .flush({ ...v, revision: 2, reviewBasis: 'd'.repeat(64) });
    TestBed.tick();
    expect(c.uncertain()).toBe(false);
    expect(c.preview()).toBeNull();
  });
  it('does not publish a late journal receipt or clear its recovery reference after destruction', async () => {
    const { f, c, http } = open();
    await prepare(c, http);
    c.reviewed.set(true);
    const task = c.execute();
    const request = http.expectOne(root + '/actions');
    const requestId = request.request.body.requestId;
    f.destroy();
    request.flush({ value: receipt(requestId) });
    await task;

    expect(c.receipt()).toBeNull();
    expect(c.pending()?.requestId).toBe(requestId);
    expect(Object.keys(sessionStorage).map((key) => sessionStorage.getItem(key)).join('')).toContain(requestId);
    http.expectNone(root + '/workspace?historyPage=1');
  });
  it.each([1, 2])('refuses dispatch when recovery storage write %i fails', async (failedWrite) => {
    const { c, http } = open();
    await prepare(c, http);
    c.reviewed.set(true);
    const drafts = TestBed.inject(TabDrafts);
    const original = drafts.save.bind(drafts);
    let writes = 0;
    const save = vi.spyOn(drafts, 'save').mockImplementation((...args) =>
      ++writes === failedWrite ? false : original(...args));
    try {
      await c.execute();
      http.expectNone(root + '/actions');
      expect(c.message()).toContain('No action was sent');
      expect(c.failed()).toBe(true);
      expect(c.busy()).toBe(false);
      expect(c.pending()).toBeNull();
    } finally {
      save.mockRestore();
    }
  });
  it.each(['route', 'session'])('ignores a receipt when %s changes before the owner effect runs', async (change) => {
    const { f, c, http } = open();
    await prepare(c, http);
    c.reviewed.set(true);
    let complete!: (result: CommandOutcome<unknown>) => void;
    vi.spyOn(TestBed.inject(Api), 'command').mockReturnValue(new Promise(resolve => { complete = resolve; }));
    const publish = vi.spyOn(c.receipt, 'set');
    const clear = vi.spyOn(TestBed.inject(TabDrafts), 'clear');
    const reload = vi.spyOn(c.journal, 'reload');
    const task = c.execute();
    const pending = c.pending()!;
    // Queue the continuation before Angular schedules owner cleanup.
    complete({ ok: true, value: receipt(pending.requestId) });
    if (change === 'route') {
      const route = TestBed.inject(ActivatedRoute).paramMap as BehaviorSubject<ReturnType<typeof convertToParamMap>>;
      route.next(convertToParamMap({ id: actor }));
    } else {
      TestBed.inject(SessionService).current.update(s => s && { ...s, generation: '2' });
    }
    await task;
    expect(publish).not.toHaveBeenCalledWith(expect.objectContaining({ requestId: pending.requestId }));
    expect(clear).not.toHaveBeenCalled();
    expect(reload).not.toHaveBeenCalled();
    f.destroy();
  });
  it('resets preview and assent when a field changes and undo never reverses retained state', async () => {
    const { c, http } = open();
    await prepare(c, http);
    c.reviewed.set(true);
    c.model.update((m) => ({ ...m, reason: 'Changed rationale' }));
    TestBed.tick();
    expect(c.preview()).toBeNull();
    expect(c.reviewed()).toBe(false);
    expect(c.dirty()).toBe(true);
    expect(c.discardDraft()).toBe(true);
    TestBed.tick();
    expect(c.model().reason).toBe(v.reason);
    await c.execute();
    http.expectNone(root + '/actions');
  });
  it('refuses a field change even before the clearing effect has run', async () => {
    const { c, http } = open();
    await prepare(c, http);
    c.reviewed.set(true);
    c.model.update((m) => ({ ...m, reason: 'Unreviewed immediate edit' }));
    await c.execute();
    http.expectNone(root + '/actions');
  });
  it('keeps unknown requests fenced until a matching receipt is explicitly acknowledged', async () => {
    const { c, http } = open();
    await prepare(c, http);
    c.reviewed.set(true);
    const task = c.execute();
    const request = http.expectOne(root + '/actions');
    const requestId = request.request.body.requestId;
    request.flush({}, { status: 503, statusText: 'Unavailable' });
    await task;
    expect(c.uncertain()).toBe(true);
    expect(await c.confirmNavigation()).toBe(false);
    http.expectNone(root + '/actions');
    const stored = Object.keys(sessionStorage)
      .map((k) => sessionStorage.getItem(k))
      .join('');
    expect(stored).not.toContain('"reviewed":true');
    expect(stored).not.toContain(v.datasetDigest);
    const checking = c.reconcile();
    http
      .expectOne(root + '/receipts/' + requestId + '?requestHash=' + preview.requestHash)
      .flush({ found: true, receipt: receipt(requestId) });
    await checking;
    expect(c.uncertain()).toBe(true);
    c.acknowledge();
    TestBed.tick();
    http
      .expectOne(root + '/workspace?historyPage=1')
      .flush({ ...v, revision: 2, reviewBasis: 'd'.repeat(64) });
    TestBed.tick();
    expect(c.uncertain()).toBe(false);
  });
  it('refuses changed pending intent instead of treating absence as authority to create another request', async () => {
    const { c, http } = open();
    await prepare(c, http);
    c.reviewed.set(true);
    const task = c.execute();
    const request = http.expectOne(root + '/actions');
    request.flush({}, { status: 503, statusText: 'Unavailable' });
    await task;
    const pending = c.pending()!;
    const checking = c.reconcile();
    http
      .expectOne(root + '/receipts/' + pending.requestId + '?requestHash=' + pending.requestHash)
      .flush({ found: false, receipt: null });
    await checking;
    const retry = c.prepare();
    http.expectOne(root + '/preview').flush({ value: { ...preview, requestHash: 'e'.repeat(64) } });
    await retry;
    expect(c.uncertain()).toBe(true);
    expect(c.preview()).toBeNull();
    expect(c.message()).toContain('intent');
    await c.execute();
    http.expectNone(root + '/actions');
  });
  it('explicit tab recovery restores fields without review and rejects extra draft authority', () => {
    const { c, http } = open();
    c.model.update((m) => ({ ...m, reason: 'Recovered fields' }));
    TestBed.tick();
    expect(c.saveDraft()).toBe(true);
    c.model.update((m) => ({ ...m, reason: 'Other local fields' }));
    c.restoreDraft();
    TestBed.tick();
    expect(c.model().reason).toBe('Recovered fields');
    expect(c.reviewed()).toBe(false);
    expect(c.preview()).toBeNull();
    expect(journalFields({ ...c.model(), reviewed: true })).toBeNull();
    http.expectNone(root + '/actions');
  });
  it('keeps keyboard focus on a surviving journal control after line removal', () => {
    const { f, c, http } = open();
    const remove = (number: number) => f.nativeElement.querySelector(
      `button[aria-label="Remove journal line ${number}"]`) as HTMLButtonElement;
    const add = Array.from(f.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>)
      .find(button => button.textContent?.includes('Add journal line'))!;
    // The last row's focused button leaves the DOM; the next keyboard target is Add line.
    remove(2).focus();
    remove(2).click();
    TestBed.tick();
    expect(document.activeElement).toBe(add);
    c.addLine(); TestBed.tick();
    // Removing an earlier row keeps the reader in the next row's account context.
    remove(1).focus();
    remove(1).click();
    TestBed.tick();
    expect(document.activeElement).toBe(f.nativeElement.querySelector('fieldset.line input'));
    http.expectNone(root + '/actions');
  });
  it('does not steal focus when a preview completes after the user moves elsewhere', async () => {
    const { f, c, http } = open();
    const trigger = Array.from(f.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>)
      .find(button => button.textContent?.includes('Preview exact journal action'))!;
    trigger.focus();
    const task = c.prepare();
    const request = http.expectOne(root + '/preview');
    const back = f.nativeElement.querySelector('a') as HTMLAnchorElement;
    back.focus();
    request.flush({ value: preview });
    await task;
    TestBed.tick();
    expect(document.activeElement).toBe(back);

    // A busy button can leave the body focused. A later keyboard action still
    // owns that context even though the active-element fallback permits body.
    trigger.focus();
    const second = c.prepare();
    const secondRequest = http.expectOne(root + '/preview');
    trigger.blur();
    document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    secondRequest.flush({ value: preview });
    await second;
    TestBed.tick();
    expect(document.activeElement).toBe(document.body);
  });
  it('clears the editor, evidence, drafts and late preview after epoch loss', async () => {
    const { c, http } = open();
    const task = c.prepare();
    const request = http.expectOne(root + '/preview');
    TestBed.inject(SessionService).clear();
    TestBed.tick();
    request.flush({ value: preview });
    await task;
    expect(c.journal.data()).toBeNull();
    expect(c.preview()).toBeNull();
    expect(c.model().lines).toEqual([]);
    expect(c.receipt()).toBeNull();
  });
  it('rejects mixed totals, unsupported financial precision and posted edit flags', () => {
    expect(decodeJournalReview(v).lines[0].debit).toBe('100.123456');
    expect(() => decodeJournalReview({ ...v, totalDebit: '100.123455' })).toThrow();
    expect(() => decodeJournalReview({ ...v, status: 'Posted', canEdit: true })).toThrow();
    expect(() => decodeJournalPreview({ ...preview, totalDebit: '1e2' })).toThrow();
    expect(() =>
      decodeJournalPreview({ ...preview, canProceed: true, errors: ['Unbalanced'] }),
    ).toThrow();
  });
  it('never projects a wrong journal or retained snapshot into this route', () => {
    const { c } = open({ ...v, journalId: actor });
    expect(c.journal.data()).toBeNull();
    expect(c.journal.error()).toContain('Unsupported response');
  });
  it('reconciles source reflection on posted journals and validates line bridge evidence', async () => {
    const postedView = {
      ...v,
      status: 'Posted',
      canEdit: false,
      canSubmit: false,
      canPost: false,
      canReturn: false,
      canReverse: true,
      canReconcileReflection: true,
    };
    const { c, http } = open(postedView);
    expect(c.reflectionState()).toBe('NOT_REFLECTED');

    c.reflectionState.set('REFLECTED');
    c.reflectionEvidence.set('   ');
    await c.reconcileReflection();
    expect(c.message()).toBe('Line-level bridge evidence is required for reflected treatments.');
    expect(c.failed()).toBe(true);
    http.expectNone(root + '/source-reflection');

    c.reflectionEvidence.set('Bridged to 1000 in December close');
    const task = c.reconcileReflection();
    const req = http.expectOne(root + '/source-reflection');
    expect(req.request.body.state).toBe('REFLECTED');
    expect(req.request.body.evidence).toBe('Bridged to 1000 in December close');
    expect(req.request.body.reviewBasis).toBe(v.reviewBasis);
    req.flush({ ok: true });
    await task;
    TestBed.tick();

    expect(c.message()).toBe('Source reflection reconciliation recorded.');
    http.expectOne(root + '/workspace?historyPage=1').flush({
      ...postedView,
      sourceReflection: {
        state: 'REFLECTED',
        evidence: 'Bridged to 1000 in December close',
        reviewedByUserId: actor,
        reviewedAt: '2026-03-01T12:00:00Z',
        isExactRevision: true,
      },
    });
    TestBed.tick();
    expect(c.journal.data()?.sourceReflection?.state).toBe('REFLECTED');
  });
  it('decodes management disposition and source reflection in review contracts', () => {
    const decoded = decodeJournalReview({
      ...v,
      status: 'Posted',
      canEdit: false,
      canSubmit: false,
      canPost: false,
      canReturn: false,
      canReverse: true,
      canReconcileReflection: true,
      managementDecision: {
        id,
        journalRevision: 1,
        decision: 'ACCEPTED',
        evidenceMode: 'SIGNED_IN',
        evidenceReference: 'Portal accepted',
        decidedByUserId: actor,
        decidedAt: '2026-02-01T10:00:00Z',
      },
      sourceReflection: {
        state: 'REFLECTED',
        evidence: 'Bridged 1000',
        reviewedByUserId: actor,
        reviewedAt: '2026-02-02T11:00:00Z',
        isExactRevision: true,
      },
    });
    expect(decoded.managementDecision?.decision).toBe('ACCEPTED');
    expect(decoded.sourceReflection?.state).toBe('REFLECTED');
    const postedViewForReflection = {
      status: 'Posted',
      canEdit: false,
      canSubmit: false,
      canPost: false,
      canReturn: false,
      canReverse: true,
      canReconcileReflection: true,
    };
    for (const state of ['NOT_REFLECTED', 'REFLECTED', 'PARTIALLY_REFLECTED', 'NOT_APPLICABLE'] as const) {
      expect(decodeJournalReview({
        ...v,
        ...postedViewForReflection,
        sourceReflection: {
          state,
          evidence: 'Synthetic bridge evidence',
          reviewedByUserId: actor,
          reviewedAt: '2026-02-02T11:00:00Z',
          isExactRevision: true,
        },
      }).sourceReflection?.state).toBe(state);
    }
    expect(() => decodeJournalReview({
      ...v,
      ...postedViewForReflection,
      sourceReflection: {
        state: 'UNRECOGNIZED', evidence: '', reviewedByUserId: null, reviewedAt: null, isExactRevision: false,
      },
    })).toThrow();
    expect(() =>
      decodeJournalReview({ ...v, status: 'Draft', canReconcileReflection: true }),
    ).toThrow();
  });
});
