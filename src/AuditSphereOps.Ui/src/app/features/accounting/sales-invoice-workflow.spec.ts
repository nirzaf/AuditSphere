import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { SalesInvoiceWorkflow, SalesCreditNoteWorkflow, SalesInvoiceLifecycle, decodeInvoiceLifecycle, decodeInvoiceSubmissionPreview, decodeInvoiceReviewPreview, decodeSalesCreditHistory, decodeSalesCreditPreview, decodeSalesCreditReviewPreview } from './sales-invoice-workflow';
import { SessionService } from '../../core/session';
const client = '11111111-1111-4111-8111-111111111111';
const invoice = '22222222-2222-4222-8222-222222222222';
const maker = '33333333-3333-4333-8333-333333333333';
const reviewer = '44444444-4444-4444-8444-444444444444';
const ar = '55555555-5555-4555-8555-555555555555';
const revenue = '66666666-6666-4666-8666-666666666666';
const draft = '77777777-7777-4777-8777-777777777777';
const submission = '88888888-8888-4888-8888-888888888888';
const creditNote = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const creditSubmission = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const creditDecision = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
const journal = '99999999-9999-4999-8999-999999999999';
const base = `/api/ui/accounting/clients/${client}`;
const manifest = { version: 'client-sales-submission-v1', draftId: draft, draftHash: 'a'.repeat(64), profileId: client, profileRevision: '9007199254740993', receivableRoleId: ar, receivableDecisionId: reviewer, receivableAccountId: ar, noTaxReason: '', sourceReceiptId: null, sourceReceiptHash: null, sourceBasis: 'Client authorized preparation facts', mandateId: client, mandateGeneration: '9007199254740994', lines: [
  { lineNumber: 1, accountId: ar, accountCode: '1200', accountName: 'Trade receivables', description: 'Invoice receivable', debit: '250.000000', credit: '0.000000' },
  { lineNumber: 2, accountId: revenue, accountCode: '4000', accountName: 'Revenue', description: 'Invoice revenue', debit: '0.000000', credit: '250.000000' }
] };
const emptyLifecycle: SalesInvoiceLifecycle = { clientId: client, invoiceId: invoice, draftRevision: '1', state: 'DRAFT', bookkeepingActive: true, canRevise: true, canSubmit: true, canReview: false, posted: false, issued: false, deliveryState: 'NOT_REQUESTED', submissionId: null, journalId: null, journalRevision: null, makerId: maker, decision: null, decisionReason: null, manifestHash: null, manifest: null, openAmount: null, dueDate: null, periodId: client, currency: 'QAR', sourceLines: [] };
const submitted: SalesInvoiceLifecycle = { ...emptyLifecycle, state: 'SUBMITTED', canRevise: false, canSubmit: false, canReview: true, submissionId: submission, journalId: journal, journalRevision: '2', manifestHash: 'b'.repeat(64), manifest };
const posted: SalesInvoiceLifecycle = { ...submitted, state: 'POSTED', canReview: false, posted: true, journalRevision: '3', decision: 'APPROVE', decisionReason: 'Independent check', openAmount: '250.00', dueDate: '2026-02-10' };
const preview = { invoiceId: invoice, draftId: draft, draftRevision: '1', submissionId: null, currency: 'QAR', gross: '250.00', digest: 'c'.repeat(64), manifest };
const reviewPreview = { invoiceId: invoice, submissionId: submission, journalId: journal, journalRevision: '2', digest: 'd'.repeat(64), canPost: true, postingBlock: null, reviewContextJson: '{"Version":"client-sales-review-v1"}', manifest };
function receipt(body: Record<string, unknown>, kind: 'SUBMIT' | 'REVIEW', actor = maker) { return { commandId: body['commandId'], invoiceId: invoice, submissionId: submission, kind, actorUserId: actor, intentHash: 'e'.repeat(64), outcome: kind === 'SUBMIT' ? 'SUBMITTED' : body['decision'] === 'APPROVE' ? 'POSTED' : 'RETURNED', decisionId: kind === 'REVIEW' ? reviewer : null }; }

describe('Client sales invoice lifecycle and exact preview contracts', () => {
  it('separates current posting from issue/delivery and preserves large string revisions', () => {
    expect(decodeInvoiceLifecycle(posted, client, invoice).issued).toBe(false);
    expect(decodeInvoiceSubmissionPreview(preview, invoice, '1').manifest.profileRevision).toBe('9007199254740993');
    expect(decodeInvoiceReviewPreview(reviewPreview, submitted).journalRevision).toBe('2');
  });
  it('rejects wrong scopes, numeric revisions, inconsistent lifecycle and invented issue/delivery claims', () => {
    for (const changed of [{ clientId: reviewer }, { invoiceId: reviewer }, { draftRevision: 1 }, { issued: true }, { deliveryState: 'DELIVERED' }, { posted: true }, { canReview: true }, { makerId: null }]) expect(() => decodeInvoiceLifecycle({ ...emptyLifecycle, ...changed }, client, invoice)).toThrow();
    expect(() => decodeInvoiceLifecycle({ ...posted, openAmount: 250 }, client, invoice)).toThrow();
    expect(() => decodeInvoiceLifecycle({ ...submitted, canRevise: true }, client, invoice)).toThrow();
  });
  it('rejects numeric money, unbalanced lines, duplicate accounts, wrong AR direction and source inconsistencies', () => {
    const badManifest = [
      { ...manifest, profileRevision: 1 }, { ...manifest, mandateGeneration: 1 },
      { ...manifest, lines: [{ ...manifest.lines[0], debit: 250 }, manifest.lines[1]] },
      { ...manifest, lines: [manifest.lines[0], { ...manifest.lines[1], credit: '249.999999' }] },
      { ...manifest, lines: [manifest.lines[0], { ...manifest.lines[1], accountId: ar }] },
      { ...manifest, lines: [{ ...manifest.lines[0], debit: '0', credit: '250' }, { ...manifest.lines[1], debit: '250', credit: '0' }] },
      { ...manifest, noTaxReason: 4 }, { ...manifest, sourceReceiptHash: 'a'.repeat(64) }, { ...manifest, sourceBasis: '' },
      { ...manifest, sourceReceiptId: reviewer, sourceReceiptHash: null }
    ];
    for (const m of badManifest) expect(() => decodeInvoiceSubmissionPreview({ ...preview, manifest: m }, invoice, '1')).toThrow();
    expect(() => decodeInvoiceSubmissionPreview({ ...preview, gross: '250.01' }, invoice, '1')).toThrow();
    expect(() => decodeInvoiceSubmissionPreview(preview, invoice, '2')).toThrow();
  });
  it('binds review to the exact journal revision and frozen manifest', () => {
    expect(() => decodeInvoiceReviewPreview({ ...reviewPreview, journalRevision: '3' }, submitted)).toThrow();
    expect(() => decodeInvoiceReviewPreview({ ...reviewPreview, submissionId: reviewer }, submitted)).toThrow();
    expect(() => decodeInvoiceReviewPreview({ ...reviewPreview, manifest: { ...manifest, noTaxReason: 'Changed reason' } }, submitted)).toThrow();
  });
});

describe('Client invoice guarded workflow and command recovery', () => {
  let http: HttpTestingController;
  beforeEach(() => { TestBed.configureTestingModule({ imports: [SalesInvoiceWorkflow], providers: [provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => { http.verify({ ignoreCancelled: true }); TestBed.resetTestingModule(); });
  function setup(w = emptyLifecycle, actor = maker) {
    TestBed.inject(SessionService).current.set({ userId: actor, firmId: client, generation: '1', staff: true });
    const fixture = TestBed.createComponent(SalesInvoiceWorkflow); fixture.componentRef.setInput('clientId', client); fixture.componentRef.setInput('invoiceId', invoice); fixture.componentRef.setInput('preparationRevision', '1'); fixture.detectChanges();
    http.expectOne(`${base}/sales-invoices/${invoice}/lifecycle`).flush(w);
    return { fixture, c: fixture.componentInstance };
  }
  function prepare(c: SalesInvoiceWorkflow) {
    c.receivableRoleId = ar; c.noTaxReason = ''; c.sourceBasis = manifest.sourceBasis; c.previewSubmission();
    const request = http.expectOne(`${base}/sales-invoices/${invoice}/preview`);
    expect(request.request.body.expectedDraftRevision).toBe('1'); expect(request.request.body.sourceReceiptId).toBeNull();
    request.flush(preview); c.submitAssent.set(true); c.submit();
    return http.expectOne(`${base}/sales-invoices/${invoice}/submit`);
  }
  it('recovers an accepted lost submission without another POST and refreshes separate lifecycle truth', () => {
    const { c, fixture } = setup(); const first = prepare(c), body = first.request.body;
    first.error(new ProgressEvent('lost')); fixture.detectChanges(); expect(c.pending()).not.toBeNull();
    expect(fixture.nativeElement.querySelector('input[name="arRole"]')?.matches(':disabled')).toBe(true);
    c.submit(); http.expectNone(`${base}/sales-invoices/${invoice}/submit`);
    c.recover(); const recovered = http.expectOne(`${base}/sales-invoice-requests/${body.commandId}?kind=SUBMIT`); recovered.flush(receipt(body, 'SUBMIT'));
    http.expectOne(`${base}/sales-invoices/${invoice}/lifecycle`).flush({ ...submitted, canReview: false });
    expect(c.pending()).toBeNull(); expect(c.lifecycle()?.state).toBe('SUBMITTED'); expect(c.lifecycle()?.issued).toBe(false); expect(c.receipt()?.outcome).toBe('SUBMITTED');
  });
  it('requires a 404 and explicit retry assent and retains the original immutable command body', () => {
    const { c } = setup(); const first = prepare(c), body = structuredClone(first.request.body); first.error(new ProgressEvent('lost'));
    c.sendPending(); http.expectNone(`${base}/sales-invoices/${invoice}/submit`);
    c.recover(); http.expectOne(`${base}/sales-invoice-requests/${body.commandId}?kind=SUBMIT`).flush({}, { status: 404, statusText: 'Not found' });
    c.noTaxReason = 'Changed local field'; c.sourceBasis = 'Changed source'; c.changed(); c.sendPending(); http.expectNone(`${base}/sales-invoices/${invoice}/submit`);
    c.retryAssent.set(true); c.sendPending(); const repeated = http.expectOne(`${base}/sales-invoices/${invoice}/submit`); expect(repeated.request.body).toEqual(body);
    repeated.flush(receipt(body, 'SUBMIT')); http.expectOne(`${base}/sales-invoices/${invoice}/lifecycle`).flush({ ...submitted, canReview: false }); expect(c.pending()).toBeNull();
  });
  it('keeps mismatched command receipts locked and never invents a successful posting', () => {
    const { c } = setup(); const first = prepare(c), body = first.request.body;
    first.flush({ ...receipt(body, 'SUBMIT'), commandId: reviewer }); expect(c.pending()).not.toBeNull(); expect(c.receipt()).toBeNull(); expect(c.lifecycle()?.posted).toBe(false);
    http.expectNone(`${base}/sales-invoices/${invoice}/lifecycle`);
  });
  it('requires another reviewer and preserves review command identity after a lost response', () => {
    const { c } = setup(submitted, reviewer); c.previewReview(); http.expectOne(`${base}/sales-invoice-submissions/${submission}/preview`).flush(reviewPreview);
    c.decision = 'APPROVE'; c.reviewReason = 'Independently checked the exact source and posting'; c.reviewAssent.set(true); c.review();
    const first = http.expectOne(`${base}/sales-invoice-reviews`), body = first.request.body;
    expect(body.submissionId).toBe(submission); expect(body.previewDigest).toBe(reviewPreview.digest); first.error(new ProgressEvent('lost'));
    c.recover(); http.expectOne(`${base}/sales-invoice-requests/${body.commandId}?kind=REVIEW`).flush(receipt(body, 'REVIEW', reviewer));
    http.expectOne(`${base}/sales-invoices/${invoice}/lifecycle`).flush(posted);
    expect(c.lifecycle()?.posted).toBe(true); expect(c.lifecycle()?.issued).toBe(false); expect(c.lifecycle()?.deliveryState).toBe('NOT_REQUESTED');
  });
  it('prevents self-review and permits only RETURN when the fresh context blocks posting', () => {
    const { c } = setup(submitted, maker); c.previewReview(); http.expectNone(`${base}/sales-invoice-submissions/${submission}/preview`);
    TestBed.inject(SessionService).current.set({ userId: reviewer, firmId: client, generation: '2', staff: true }); TestBed.tick();
    http.expectOne(`${base}/sales-invoices/${invoice}/lifecycle`).flush(submitted);
    c.previewReview(); http.expectOne(`${base}/sales-invoice-submissions/${submission}/preview`).flush({ ...reviewPreview, canPost: false, postingBlock: 'period.closed' });
    c.decision = 'APPROVE'; c.reviewReason = 'Stale context'; c.reviewAssent.set(true); c.review(); http.expectNone(`${base}/sales-invoice-reviews`);
    c.decision = 'RETURN'; c.reviewAssent.set(true); c.review(); const returned = http.expectOne(`${base}/sales-invoice-reviews`); returned.flush(receipt(returned.request.body, 'REVIEW', reviewer));
    http.expectOne(`${base}/sales-invoices/${invoice}/lifecycle`).flush({ ...submitted, state: 'RETURNED', canReview: false, decision: 'RETURN', decisionReason: 'Stale context' });
    expect(c.lifecycle()?.state).toBe('RETURNED');
  });
  it('cancels and clears pending data on client change or session invalidation', () => {
    const { c, fixture } = setup(); const old = prepare(c); fixture.componentRef.setInput('clientId', reviewer); fixture.detectChanges();
    expect(old.cancelled).toBe(true); expect(c.pending()).toBeNull(); expect(c.lifecycle()).toBeNull(); expect(c.submissionPreview()).toBeNull();
    http.expectOne(`/api/ui/accounting/clients/${reviewer}/sales-invoices/${invoice}/lifecycle`).flush({ ...emptyLifecycle, clientId: reviewer });
    TestBed.inject(SessionService).clear(); fixture.detectChanges(); expect(c.lifecycle()).toBeNull(); expect(c.receipt()).toBeNull(); expect(c.submitAssent()).toBe(false);
  });
  it('clears previous preview and edit eligibility when preparation revision changes', () => {
    const { c, fixture } = setup(); c.receivableRoleId = ar; c.noTaxReason = ''; c.sourceBasis = manifest.sourceBasis; c.previewSubmission(); http.expectOne(`${base}/sales-invoices/${invoice}/preview`).flush(preview);
    fixture.componentRef.setInput('preparationRevision', '2'); fixture.detectChanges(); expect(c.submissionPreview()).toBeNull(); expect(c.lifecycle()).toBeNull();
    http.expectOne(`${base}/sales-invoices/${invoice}/lifecycle`).flush({ ...emptyLifecycle, draftRevision: '2' }); expect(c.lifecycle()?.draftRevision).toBe('2');
  });
});

describe('Client sales credit-note command recovery', () => {
  let http: HttpTestingController;
  const creditBase = `${base}/sales-invoices/${invoice}/credit-notes`;
  const creditLifecycle = { ...posted, sourceLines: [{ lineNumber: 1, description: 'Service', accountCode: '4000', amount: '250.000000' }] };
  const creditManifest = { version: 'client-sales-credit-v1', creditNoteId: creditNote, creditNoteReference: 'CN-1', invoiceId: invoice,
    originalSubmissionId: submission, originalOpenItemId: draft, customerId: client, currency: 'QAR', originalManifestHash: 'a'.repeat(64),
    originalTaxTreatment: 'NONE', profileId: client, profileRevision: '1', receivableRoleId: ar, receivableAccountId: ar,
    periodId: client, postingDate: '2026-10-17', mandateId: client, mandateGeneration: '1', reason: 'Correction',
    sourceReceiptId: null, sourceReceiptHash: null, sourceBasis: 'Approved evidence', totalCredit: '25.000000', lines: [
      { lineNumber: 1, originalLineNumber: 1, accountId: revenue, accountCode: '4000', accountName: 'Revenue', description: 'Credit note against original invoice line 1', debit: '25.000000', credit: '0.000000', creditAmount: '25.000000' },
      { lineNumber: 2, originalLineNumber: 0, accountId: ar, accountCode: '1200', accountName: 'Trade receivables', description: 'Client sales credit receivable reduction', debit: '0.000000', credit: '25.000000', creditAmount: '25.000000' }
    ] };
  const creditPreview = { creditNoteId: creditNote, invoiceId: invoice, creditNoteReference: 'CN-1', currency: 'QAR', totalCredit: '25.000000', digest: 'f'.repeat(64), originalAmount: '250.000000', previouslyCredited: '0', remainingCreditLimit: '250.000000', lines: creditManifest.lines, manifest: creditManifest };
  const creditReviewPreview = { creditNoteId: creditNote, invoiceId: invoice, submissionId: creditSubmission, journalId: journal, journalRevision: '3', digest: 'e'.repeat(64), canPost: true, postingBlock: null,
    reviewContextJson: JSON.stringify({ Version: 'client-sales-credit-review-v1', FirmId: client, ClientId: client, ActorId: reviewer,
      SubmissionId: creditSubmission, ManifestHash: 'b'.repeat(64), JournalId: journal, JournalRevision: '3', JournalStatus: 'SUBMITTED',
      CurrentPreview: 'c'.repeat(64), CurrentManifest: creditManifest, PostingBlock: null, AcceptedService: true }), manifest: creditManifest };
  const submittedCredit = { creditNoteId: creditNote, creditNoteReference: 'CN-1', submissionId: creditSubmission, state: 'SUBMITTED' as const, currency: 'QAR', amount: '25.000000', postingDate: '2026-10-17', reason: 'Correction', makerId: maker, decision: null, decisionReason: null, unappliedCustomerCredit: false, journalId: journal };
  beforeEach(() => { sessionStorage.clear(); TestBed.configureTestingModule({ imports: [SalesCreditNoteWorkflow], providers: [provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => { try { http.verify({ ignoreCancelled: true }); } finally { TestBed.resetTestingModule(); sessionStorage.clear(); } });
  function setup(actor = maker, expectHistory = true) {
    TestBed.inject(SessionService).current.set({ userId: actor, firmId: client, generation: '1', staff: true });
    const fixture = TestBed.createComponent(SalesCreditNoteWorkflow); fixture.componentRef.setInput('clientId', client); fixture.componentRef.setInput('invoiceId', invoice); fixture.componentRef.setInput('lifecycle', creditLifecycle); fixture.detectChanges();
    if (expectHistory) http.expectOne(creditBase).flush([]);
    return { c: fixture.componentInstance, fixture };
  }
  function beginSubmission(c: SalesCreditNoteWorkflow) {
    c.reference = 'CN-1'; c.reason = 'Correction'; c.sourceBasis = 'Approved evidence'; c.postingDate = '2026-10-17'; c.amounts[1] = '25.000000'; c.previewCredit();
    const previewRequest = http.expectOne(`${creditBase}/preview`);
    expect(previewRequest.request.body['lines']).toEqual([{ originalLineNumber: 1, amount: '25.000000' }]);
    const requestedCreditNoteId = previewRequest.request.body['creditNoteId'] as string;
    previewRequest.flush({ ...creditPreview, creditNoteId: requestedCreditNoteId, manifest: { ...creditManifest, creditNoteId: requestedCreditNoteId } }); c.assent.set(true); c.submit();
    const command = http.expectOne(creditBase); const body = structuredClone(command.request.body); command.error(new ProgressEvent('lost'));
    expect(c.pending()?.body).toEqual(body); return body;
  }
  function creditReceipt(body: Record<string, unknown>, kind: 'SUBMIT' | 'REVIEW', actor = maker) {
    return { commandId: body['commandId'], creditNoteId: body['creditNoteId'] ?? creditNote, invoiceId: invoice, submissionId: kind === 'SUBMIT' ? creditSubmission : body['submissionId'], kind, actorUserId: actor,
      intentHash: 'd'.repeat(64), outcome: kind === 'SUBMIT' ? 'SUBMITTED' : body['decision'] === 'APPROVE' ? 'POSTED' : 'RETURNED', decisionId: kind === 'REVIEW' ? creditDecision : null };
  }
  it('validates exact history, balanced preview lines and actor-bound review evidence', () => {
    expect(decodeSalesCreditHistory([submittedCredit], invoice, 'QAR')).toEqual([submittedCredit]);
    expect(() => decodeSalesCreditHistory([{ ...submittedCredit, amount: 25 }], invoice, 'QAR')).toThrow();
    expect(() => decodeSalesCreditHistory([{ ...submittedCredit, state: 'POSTED' }], invoice, 'QAR')).toThrow();
    expect(() => decodeSalesCreditHistory([submittedCredit, submittedCredit], invoice, 'QAR')).toThrow();
    const request = { creditNoteId: creditNote, creditNoteReference: 'CN-1', periodId: client, postingDate: '2026-10-17',
      reason: 'Correction', sourceReceiptId: null, sourceBasis: 'Approved evidence', lines: [{ originalLineNumber: 1, amount: '25.000000' }] };
    expect(decodeSalesCreditPreview(creditPreview, invoice, 'QAR', request).totalCredit).toBe('25.000000');
    expect(() => decodeSalesCreditPreview({ ...creditPreview, remainingCreditLimit: '24.000000' }, invoice, 'QAR', request)).toThrow();
    expect(() => decodeSalesCreditPreview({ ...creditPreview, manifest: { ...creditManifest, lines: [{ ...creditManifest.lines[0], debit: '24.000000' }, creditManifest.lines[1]] } }, invoice, 'QAR', request)).toThrow();
    const microCredit = { ...creditManifest, totalCredit: '0.000001', lines: [
      { ...creditManifest.lines[0], debit: '0.000001', creditAmount: '0.000001' },
      { ...creditManifest.lines[1], credit: '0.000001', creditAmount: '0.000001' }
    ] };
    expect(decodeSalesCreditPreview({ ...creditPreview, totalCredit: '0.000001', lines: microCredit.lines, manifest: microCredit }, invoice, 'QAR',
      { ...request, lines: [{ originalLineNumber: 1, amount: '0.000001' }] }).totalCredit).toBe('0.000001');
    expect(decodeSalesCreditReviewPreview(creditReviewPreview, submittedCredit, invoice, client, client, reviewer).canPost).toBe(true);
    const inactiveContext = JSON.stringify({ ...JSON.parse(creditReviewPreview.reviewContextJson), AcceptedService: false });
    expect(decodeSalesCreditReviewPreview({ ...creditReviewPreview, canPost: false, reviewContextJson: inactiveContext }, submittedCredit, invoice, client, client, reviewer).canPost).toBe(false);
    const wrongActorContext = JSON.stringify({ ...JSON.parse(creditReviewPreview.reviewContextJson), ActorId: maker });
    expect(() => decodeSalesCreditReviewPreview({ ...creditReviewPreview, reviewContextJson: wrongActorContext }, submittedCredit, invoice, client, client, reviewer)).toThrow();
  });
  it('clears malformed server projections and never submits an unvalidated preview', () => {
    const history = setup(maker, false);
    http.expectOne(creditBase).flush([{ ...submittedCredit, amount: 25 }]);
    expect(history.c.rows()).toEqual([]); expect(history.c.error()).toContain('could not be validated');

    const { c } = setup();
    c.reference = 'CN-1'; c.reason = 'Correction'; c.sourceBasis = 'Approved evidence'; c.postingDate = '2026-10-17'; c.amounts[1] = '25.000000'; c.previewCredit();
    const previewRequest = http.expectOne(`${creditBase}/preview`);
    const requestedCreditNoteId = previewRequest.request.body['creditNoteId'] as string;
    previewRequest.flush({ ...creditPreview, creditNoteId: requestedCreditNoteId, manifest: { ...creditManifest, creditNoteId: requestedCreditNoteId, totalCredit: '24.000000' } });
    expect(c.preview()).toBeNull(); expect(c.assent()).toBe(false); expect(c.error()).toContain('could not be validated');
    c.assent.set(true); c.submit(); http.expectNone(creditBase);
  });
  it('rejects non-decimal credit input without floating-point coercion or a preview request', () => {
    const { c } = setup(); c.reference = 'CN-1'; c.reason = 'Correction'; c.sourceBasis = 'Approved evidence'; c.amounts[1] = '1e3';
    c.previewCredit(); expect(c.error()).toContain('positive exact amount'); http.expectNone(`${creditBase}/preview`);
  });
  it('clears a review preview whose actor-bound journal basis does not match before allowing a decision', () => {
    const { c } = setup(reviewer); c.rows.set([submittedCredit]); c.previewReview(submittedCredit);
    http.expectOne(`${base}/sales-credit-note-submissions/${creditSubmission}/preview`).flush({ ...creditReviewPreview, journalRevision: '4' });
    expect(c.activeReview()).toBeNull(); expect(c.error()).toContain('could not be validated');
    c.reviewReason = 'Independently checked'; c.review(submittedCredit, 'APPROVE'); http.expectNone(`${base}/sales-credit-note-reviews`);
  });
  it('recovers a committed submission from the actor-owned lookup without posting again', () => {
    const { c } = setup(), body = beginSubmission(c); c.recover();
    http.expectOne(`${base}/sales-credit-note-requests/${body['commandId']}?kind=SUBMIT`).flush(creditReceipt(body, 'SUBMIT'));
    expect(c.pending()).not.toBeNull(); c.acknowledgeOutcome();
    http.expectOne(creditBase).flush([submittedCredit]);
    expect(c.pending()).toBeNull(); expect(c.receipt()?.outcome).toBe('SUBMITTED'); expect(c.rows()[0].submissionId).toBe(creditSubmission); http.expectNone(creditBase, 'no duplicate submission POST');
  });
  it('only permits explicit retry after a 404 and reuses the exact command body', () => {
    const { c } = setup(), body = beginSubmission(c); c.recover();
    http.expectOne(`${base}/sales-credit-note-requests/${body['commandId']}?kind=SUBMIT`).flush({}, { status: 404, statusText: 'Not found' });
    expect(c.retryAvailable()).toBe(true); c.retryOriginal(); http.expectNone(creditBase);
    c.retryAssent.set(true); c.retryOriginal(); const retry = http.expectOne(creditBase); expect(retry.request.body).toEqual(body);
    retry.flush(creditReceipt(body, 'SUBMIT')); http.expectOne(creditBase).flush([submittedCredit]); expect(c.pending()).toBeNull();
  });
  it('recovers an independent review by its original command and fences unavailable lookup', () => {
    const { c } = setup(reviewer); c.rows.set([submittedCredit]); c.previewReview(submittedCredit);
    http.expectOne(`${base}/sales-credit-note-submissions/${creditSubmission}/preview`).flush(creditReviewPreview);
    c.reviewReason = 'Independently checked'; c.review(submittedCredit, 'APPROVE'); const command = http.expectOne(`${base}/sales-credit-note-reviews`), body = structuredClone(command.request.body); command.error(new ProgressEvent('lost'));
    c.recover(); http.expectOne(`${base}/sales-credit-note-requests/${body['commandId']}?kind=REVIEW`).flush({}, { status: 503, statusText: 'Unavailable' });
    expect(c.pending()?.body).toEqual(body); expect(c.retryAvailable()).toBe(false); c.retryAssent.set(true); c.retryOriginal(); http.expectNone(`${base}/sales-credit-note-reviews`);
    c.recover(); http.expectOne(`${base}/sales-credit-note-requests/${body['commandId']}?kind=REVIEW`).flush(creditReceipt(body, 'REVIEW', reviewer));
    expect(c.pending()).not.toBeNull(); c.acknowledgeOutcome(); http.expectOne(creditBase).flush([]);
    expect(c.pending()).toBeNull(); expect(c.receipt()?.outcome).toBe('POSTED');
  });
  it('restores only a safe reference after reload and keeps absent or mismatched outcomes fenced', () => {
    const first = setup(), body = beginSubmission(first.c);
    const key = `auditsphere.sales-credit-command.v1:${client}:${client}:${invoice}:${maker}`;
    const retained = JSON.parse(sessionStorage.getItem(key)!);
    expect(retained).toEqual({ version: 1, firm: client, client, invoice, actor: maker, commandId: body['commandId'],
      creditNoteId: body['creditNoteId'], submissionId: null, kind: 'SUBMIT', outcome: 'SUBMITTED', previewDigest: creditPreview.digest });
    expect(JSON.stringify(retained)).not.toContain('Correction');
    expect(retained.body).toBeUndefined(); expect(retained.reviewed).toBeUndefined(); expect(retained.lines).toBeUndefined();
    first.fixture.destroy();

    const { c } = setup(maker, false);
    expect(c.pending()?.body).toBeNull();
    http.expectOne(`${base}/sales-credit-note-requests/${body['commandId']}?kind=SUBMIT`).flush(creditReceipt(body, 'SUBMIT', reviewer));
    expect(c.receipt()).toBeNull(); expect(c.pending()?.commandId).toBe(body['commandId']);
    c.recover(); http.expectOne(`${base}/sales-credit-note-requests/${body['commandId']}?kind=SUBMIT`).flush({}, { status: 404, statusText: 'Not found' });
    expect(c.retryAvailable()).toBe(false); expect(sessionStorage.getItem(key)).not.toBeNull();
    const newIdentity = vi.spyOn(crypto, 'randomUUID');
    c.reference = 'CN-NEW'; c.reason = 'Another credit'; c.sourceBasis = 'Another source'; c.amounts[1] = '10';
    c.previewCredit(); c.retryAssent.set(true); c.retryOriginal();
    expect(newIdentity).not.toHaveBeenCalled(); http.expectNone(creditBase); http.expectNone(`${creditBase}/preview`);
    c.recover(); http.expectOne(`${base}/sales-credit-note-requests/${body['commandId']}?kind=SUBMIT`).flush(creditReceipt(body, 'SUBMIT'));
    expect(c.pending()).not.toBeNull(); expect(sessionStorage.getItem(key)).not.toBeNull();
    c.acknowledgeOutcome(); http.expectOne(creditBase).flush([submittedCredit]);
    expect(c.pending()).toBeNull(); expect(sessionStorage.getItem(key)).toBeNull();
  });
  it('restores review outcome identity without retaining the original reviewer reason or assent', () => {
    const first = setup(reviewer); first.c.rows.set([submittedCredit]); first.c.previewReview(submittedCredit);
    http.expectOne(`${base}/sales-credit-note-submissions/${creditSubmission}/preview`).flush(creditReviewPreview);
    first.c.reviewReason = 'Correct the evidence reference'; first.c.review(submittedCredit, 'RETURN');
    const request = http.expectOne(`${base}/sales-credit-note-reviews`), body = structuredClone(request.request.body);
    request.error(new ProgressEvent('lost')); first.fixture.destroy();
    const key = `auditsphere.sales-credit-command.v1:${client}:${client}:${invoice}:${reviewer}`;
    expect(sessionStorage.getItem(key)).not.toContain('Correct the evidence reference');
    const { c } = setup(reviewer, false);
    expect(c.pending()?.body).toBeNull(); expect(c.reviewReason).toBe(''); expect(c.assent()).toBe(false);
    http.expectOne(`${base}/sales-credit-note-requests/${body['commandId']}?kind=REVIEW`).flush(creditReceipt(body, 'REVIEW', reviewer));
    expect(c.receipt()?.outcome).toBe('RETURNED'); c.acknowledgeOutcome(); http.expectOne(creditBase).flush([]);
    expect(c.pending()).toBeNull(); expect(sessionStorage.getItem(key)).toBeNull();
  });
});
