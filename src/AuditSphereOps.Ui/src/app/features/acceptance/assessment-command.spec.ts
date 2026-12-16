import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { BehaviorSubject } from 'rxjs';
import { By } from '@angular/platform-browser';
import { SessionService } from '../../core/session';
import { TabDrafts } from '../../core/tab-drafts';
import { AcceptanceChecklist } from './checklist';
import { AssessmentCommandEditor } from './assessment-command-editor';
import type { AssessmentCommandFields } from './assessment-command-contracts';
import {
  assessmentFields,
  decodeAssessmentFields,
  decodeAssessmentPreview,
  decodeAssessmentReceipt,
  decodeAssessmentLookup,
} from './assessment-command-contracts';

const id = '11111111-1111-4111-8111-111111111111',
  other = '22222222-2222-4222-8222-222222222222';
const hash = 'a'.repeat(64),
  basis = 'b'.repeat(64),
  url = '/api/ui/clients/' + id + '/assessment',
  answerUrl = '/api/ui/clients/' + id + '/acceptance/answers/';
const question = {
  code: 'CE-001',
  section: 'Identity',
  prompt: 'Protected assessment question',
  category: 'KYC',
  answerType: 'BOOLEAN',
  requiresEvidence: true,
  escalatesOnChange: true,
  adverse: false,
  answer: null,
  answerState: 'UNANSWERED',
  applicabilityReason: null,
  evidence: null,
  revision: '0',
  priorAnswer: null,
  priorEvidence: null,
  answeredBy: null,
};
const workspace = {
  client: {
    id,
    legalName: 'Synthetic assessment client',
    registrationNumber: null,
    status: 'PROSPECT',
  },
  selectedDecision: null,
  historical: false,
  repository: null,
  answered: 0,
  total: 1,
  clearedReviews: 0,
  totalReviews: 0,
  sections: [{ section: 'Identity', answered: 0, total: 1 }],
  specialistTimeline: [],
  checklist: {
    clientId: id,
    generation: '9007199254740993',
    path: 'NEW_CLIENT',
    currentDecision: null,
    priorDecision: null,
    ready: false,
    canEdit: true,
    canReview: true,
    canDecide: true,
    canStartContinuance: false,
    questions: [question],
    clearances: [],
    blockers: [],
  },
};
const fields = {
  ...assessmentFields('ANSWER', workspace.checklist.generation),
  questionCode: 'CE-001',
  revision: '0',
  answer: 'Yes',
  evidence: 'PRIVATE-EVIDENCE',
};
function preview(requestId: string, f: AssessmentCommandFields = fields) {
  return {
    clientId: id,
    requestId,
    requestHash: hash,
    reviewBasis: basis,
    fields: f,
    before: {
      generation: f.generation,
      path: 'NEW_CLIENT',
      decision: null,
      ready: false,
      answer: null,
      evidence: null,
      revision: f.kind === 'ANSWER' ? f.revision : null,
      reviewStatus: f.expectedStatus,
      reviewConditions: null,
    },
    effect: 'Appends exact assessment evidence; no professional decision is inferred.',
  };
}
function responseWorkspace(
  answerState: 'ANSWERED' | 'UNANSWERED' | 'NOT_APPLICABLE',
  answer: string | null = null,
  evidence: string | null = null,
  applicabilityReason: string | null = null,
) {
  const answered = answerState !== 'UNANSWERED' ? 1 : 0;
  return {
    ...workspace,
    answered,
    sections: [{ section: 'Identity', answered, total: 1 }],
    checklist: {
      ...workspace.checklist,
      questions: [{
        ...question,
        answerState,
        answer: answerState === 'ANSWERED' ? answer : null,
        evidence: answerState === 'ANSWERED' ? evidence : null,
        applicabilityReason: answerState === 'NOT_APPLICABLE' ? applicabilityReason : null,
      }],
      evaluation: {
        status: 'AMBER', score: null, ruleSetVersion: null, ruleSetRevisionId: null,
        reasons: ['No approved scoring rule set is available.'], risks: [],
        unansweredQuestions: answerState === 'UNANSWERED' ? ['CE-001'] : [],
        missingEvidence: answerState === 'NOT_APPLICABLE' ? ['CE-001'] : [],
      },
    },
  };
}
function receipt(p: ReturnType<typeof preview>) {
  return {
    id: other,
    clientId: id,
    actorId: id,
    requestId: p.requestId,
    requestHash: hash,
    reviewBasis: basis,
    kind: p.fields.kind,
    generation: p.fields.generation,
    resultGeneration: p.fields.generation,
    resourceId: other,
    preview: p,
    createdAt: '2026-10-03T12:30:00Z',
  };
}
describe('Assessment reviewed command contracts', () => {
  it('accepts optional exact engagement decisions and preserves historical receipts without that field', () => {
    const decision = { ...assessmentFields('DECISION', '1'), serviceRoute: 'FinancialStatementAudit',
      decision: 'Accepted', rationale: 'Human review', engagementId: other };
    expect(decodeAssessmentFields(decision).engagementId).toBe(other);
    const historical = { ...decision } as Partial<typeof decision>;
    delete historical.engagementId;
    expect(decodeAssessmentFields(historical).engagementId).toBeNull();
    expect(() => decodeAssessmentFields({ ...decision, engagementId: '00000000-0000-0000-0000-000000000000' })).toThrow();
    expect(() => decodeAssessmentFields({ ...fields, engagementId: other })).toThrow();
  });
  it('preserves exact counters and refuses mixed action shapes', () => {
    expect(decodeAssessmentFields(fields).generation).toBe('9007199254740993');
    for (const f of [
      { ...fields, generation: 9007199254740993 },
      { ...fields, generation: '01' },
      { ...fields, revision: '9223372036854775808' },
      { ...fields, rationale: 'Hidden decision' },
      { ...fields, evidence: 'x'.repeat(501) },
    ])
      expect(() => decodeAssessmentFields(f)).toThrow();
  });
  it('preserves a server-authorized Amber Partner decision with an incomplete checklist', () => {
    const decision: AssessmentCommandFields = {
      ...assessmentFields('DECISION', '9007199254740993'),
      serviceRoute: 'AccountingOnly',
      decision: 'Accepted',
      rationale: 'Reviewed by the authorized Partner',
      engagementId: other,
    };
    const amber = preview(id, decision);
    amber.before.path = 'CONTINUANCE';
    const decoded = decodeAssessmentPreview(amber);
    expect(decoded.before.ready).toBe(false);
    expect(decoded.fields.engagementId).toBe(other);
  });
  it('refuses contradictory results, invalid preview paths and unbound receipts', () => {
    const p = preview(id),
      r = receipt(p);
    expect(decodeAssessmentReceipt(r).generation).toBe(fields.generation);
    expect(() => decodeAssessmentReceipt({ ...r, resultGeneration: '9007199254740994' })).toThrow();
    expect(() => decodeAssessmentReceipt({ ...r, requestHash: 'c'.repeat(64) })).toThrow();
    expect(() => decodeAssessmentLookup({ found: true, receipt: null })).toThrow();
    expect(() =>
      decodeAssessmentPreview({
        ...p,
        fields: {
          ...assessmentFields('DECISION', fields.generation),
          serviceRoute: 'Audit',
          decision: 'Accepted',
          rationale: 'Reviewed',
        },
        before: { ...p.before, revision: null, path: 'UNSUPPORTED' },
      }),
    ).toThrow();
  });
});
describe('Assessment Signal Forms and retained request recovery', () => {
  let ids: BehaviorSubject<ReturnType<typeof convertToParamMap>>,
    queries: BehaviorSubject<ReturnType<typeof convertToParamMap>>;
  beforeEach(() => {
    sessionStorage.clear();
    ids = new BehaviorSubject(convertToParamMap({ id }));
    queries = new BehaviorSubject(convertToParamMap({}));
    TestBed.configureTestingModule({
      imports: [AcceptanceChecklist],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: {
            paramMap: ids,
            queryParamMap: queries,
            snapshot: { paramMap: ids.value, queryParamMap: queries.value },
          },
        },
      ],
    });
    TestBed.inject(SessionService).current.set({
      userId: id,
      firmId: id,
      generation: '1',
      staff: true,
    });
  });
  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify({ ignoreCancelled: true });
    TestBed.resetTestingModule();
    sessionStorage.clear();
  });
  function open() {
    const fixture = TestBed.createComponent(AcceptanceChecklist);
    fixture.detectChanges();
    TestBed.tick();
    return fixture;
  }
  function read(value: Record<string, unknown> = workspace) {
    const rs = TestBed.inject(HttpTestingController)
      .match((r) => r.method === 'GET' && !r.url.includes('/receipts/'))
      .filter((r) => !r.cancelled);
    expect(rs).toHaveLength(1);
    rs[0].flush(value);
    TestBed.tick();
  }
  async function review(c: AcceptanceChecklist) {
    const task = c.prepare(fields),
      request = TestBed.inject(HttpTestingController).expectOne(url + '/preview'),
      p = preview(request.request.body.requestId);
    request.flush({ value: p });
    await task;
    TestBed.tick();
    return p;
  }
  it('binds a target-scoped decision, refuses a changed target and clears it on navigation', async () => {
    queries.next(convertToParamMap({ engagementId: other }));
    const f = open();
    read({ ...workspace, targetEngagement: { id: other, serviceRoute: 'AccountingOnly',
      periodStart: '2027-01-01', periodEnd: '2027-12-31', state: 'EVALUATION_OPEN' } });
    f.detectChanges(); TestBed.tick();
    const decision = f.debugElement.queryAll(By.directive(AssessmentCommandEditor))
      .map(e => e.componentInstance as AssessmentCommandEditor).find(e => e.seed().kind === 'DECISION')!;
    expect(decision.model().engagementId).toBe(other);
    expect(decision.model().serviceRoute).toBe('AccountingOnly');
    expect(decision.fixedDecisionScope()).toBe(true);
    expect(f.nativeElement.textContent).toContain('2027-01-01 to 2027-12-31');
    await f.componentInstance.prepare({ ...assessmentFields('DECISION', workspace.checklist.generation),
      serviceRoute: 'AccountingOnly', engagementId: id, decision: 'Accepted', rationale: 'Changed target' });
    TestBed.inject(HttpTestingController).expectNone(url + '/preview');
    queries.next(convertToParamMap({ engagementId: 'invalid' })); TestBed.tick();
    expect(f.componentInstance.assessment()).toBeNull();
    expect(f.componentInstance.error()).toContain('target is invalid');
  });
  it('saves skipped, incomplete and not-applicable responses with distinct states', async () => {
    const f = open();
    read(responseWorkspace('ANSWERED', 'No', 'SYN-OLD-RESPONSE'));
    const component = f.componentInstance,
      http = TestBed.inject(HttpTestingController);
    let item = component.data()!.questions[0];

    component.setAnswerState(item, 'UNANSWERED');
    expect(component.canSaveAnswer(item)).toBe(true);
    let save = component.saveAnswer(item), request = http.expectOne(answerUrl + 'CE-001');
    expect(request.request.body).toMatchObject({
      answer: null, evidence: null, generation: workspace.checklist.generation,
      revision: '0', answerState: 'UNANSWERED', applicabilityReason: null,
    });
    request.flush(null);
    await save;
    read(responseWorkspace('UNANSWERED'));

    item = component.data()!.questions[0];
    component.setAnswerState(item, 'ANSWERED');
    component.setAnswerField(item, 'answer', 'Yes');
    component.setAnswerField(item, 'evidence', 'x'.repeat(501));
    expect(component.canSaveAnswer(item)).toBe(false);
    component.setAnswerField(item, 'evidence', '');
    expect(component.canSaveAnswer(item)).toBe(true);
    save = component.saveAnswer(item);
    request = http.expectOne(answerUrl + 'CE-001');
    expect(request.request.body).toMatchObject({
      answer: 'Yes', evidence: null, generation: workspace.checklist.generation,
      revision: '0', answerState: 'ANSWERED', applicabilityReason: null,
    });
    request.flush(null);
    await save;
    read(responseWorkspace('ANSWERED', 'Yes'));

    item = component.data()!.questions[0];
    component.setAnswerState(item, 'NOT_APPLICABLE');
    expect(component.canSaveAnswer(item)).toBe(false);
    component.setAnswerField(item, 'applicabilityReason', 'Outside this engagement scope');
    expect(component.canSaveAnswer(item)).toBe(true);
    save = component.saveAnswer(item);
    request = http.expectOne(answerUrl + 'CE-001');
    expect(request.request.body).toMatchObject({
      answer: null, evidence: null, generation: workspace.checklist.generation,
      revision: '0', answerState: 'NOT_APPLICABLE',
      applicabilityReason: 'Outside this engagement scope',
    });
    request.flush(null);
    await save;
    read(responseWorkspace('NOT_APPLICABLE', null, null, 'Outside this engagement scope'));
    expect(f.nativeElement.textContent).toContain('Source-requested attachments not yet supplied');
    expect(f.nativeElement.textContent).toContain('CE-001');
    http.expectNone(url + '/preview');
  });
  it('validates specialist and Partner decision constraints before any review', () => {
    const f = open();
    read();
    const editors = f.debugElement
      .queryAll(By.directive(AssessmentCommandEditor))
      .map((d) => d.componentInstance as AssessmentCommandEditor);
    const review = editors.find((c) => c.seed().kind === 'REQUEST_REVIEW')!;
    review.model.update((m) => ({ ...m, area: 'KYC', specialist: 'Compliance' }));
    TestBed.tick();
    expect(review.valid()).toBe(true);
    review.model.update((m) => ({ ...m, area: 'a'.repeat(101) }));
    TestBed.tick();
    expect(review.valid()).toBe(false);
    const decision = editors.find((c) => c.seed().kind === 'DECISION')!;
    decision.model.update((m) => ({
      ...m,
      rationale: 'Human review',
      conditions: 'Blocking condition',
    }));
    TestBed.tick();
    expect(decision.valid()).toBe(false);
    decision.model.update((m) => ({ ...m, decision: 'AcceptedWithConditions' }));
    TestBed.tick();
    expect(decision.valid()).toBe(true);
    decision.model.update((m) => ({ ...m, engagementId: 'invalid' }));
    TestBed.tick();
    expect(decision.valid()).toBe(false);
    decision.model.update((m) => ({ ...m, engagementId: other }));
    TestBed.tick();
    expect(decision.valid()).toBe(true);
    expect(decision.intent().engagementId).toBe(other);
    TestBed.inject(HttpTestingController).expectNone((r) => r.method === 'POST');
  });
  it('preserves category, optional source-requested attachment and continuance context before answering', () => {
    const f = open();
    read();
    TestBed.tick();
    const question = f.nativeElement.querySelector('[aria-label="CE-001 assessment question"]');
    expect(question.textContent).toContain('Category: KYC');
    expect(question.textContent).toContain('Requested by source · upload optional');
    expect(question.querySelector('input[type="file"]')).not.toBeNull();
    expect(question.textContent).toContain('Key continuance change item');
    TestBed.inject(HttpTestingController).expectNone(r => r.method === 'POST');
  });
  it('renders exact review, requires fresh assent and invalidates it on model changes', async () => {
    const f = open();
    read();
    const c = f.componentInstance,
      p = await review(c);
    expect(f.nativeElement.textContent).toContain('Review exact assessment action');
    expect(c.reviewed).toBe(false);
    await c.execute();
    TestBed.inject(HttpTestingController).expectNone(url + '/commands');
    c.setReviewed(true);
    expect(c.reviewed).toBe(true);
    const item = c.data()!.questions[0];
    c.setAnswerState(item, 'ANSWERED');
    c.setAnswerField(item, 'answer', 'No');
    TestBed.tick();
    expect(c.reviewed).toBe(false);
    expect(c.preview()).toBeNull();
    expect(p.fields.evidence).toBe('PRIVATE-EVIDENCE');
  });
  it('stores only a pending identity before dispatch, then recovers without another POST', async () => {
    const f = open();
    read();
    const c = f.componentInstance,
      p = await review(c);
    c.setReviewed(true);
    const task = c.execute(),
      post = TestBed.inject(HttpTestingController).expectOne(url + '/commands');
    expect(c.pending()?.requestId).toBe(p.requestId);
    const raw = sessionStorage.getItem(sessionStorage.key(0)!)!;
    expect(raw).not.toContain('PRIVATE-EVIDENCE');
    expect(raw).not.toContain('Protected assessment question');
    expect(Object.keys(JSON.parse(raw).value).sort()).toEqual(['requestHash', 'requestId']);
    post.flush({}, { status: 503, statusText: 'Unconfirmed' });
    await task;
    TestBed.tick();
    expect(c.uncertain()).toBe(true);
    expect(f.nativeElement.textContent).not.toContain('Protected assessment question');
    const recovery = c.reconcile();
    TestBed.inject(HttpTestingController)
      .expectOne(url + '/receipts/' + p.requestId + '?requestHash=' + hash)
      .flush({ found: true, receipt: receipt(p) });
    await recovery;
    TestBed.tick();
    expect(c.receipt()?.requestId).toBe(p.requestId);
    expect(c.uncertain()).toBe(true);
    c.acknowledge();
    read();
    expect(c.pending()).toBeNull();
    expect(sessionStorage.length).toBe(0);
    expect(c.uncertain()).toBe(false);
  });
  it('does not navigate to a recorded decision when its retained reference cannot be acknowledged', async () => {
    const f = open(); read(); const c = f.componentInstance;
    const p = preview(other);
    const scoped = { ...assessmentFields('DECISION', fields.generation), serviceRoute: 'FinancialStatementAudit',
      decision: 'Accepted', rationale: 'Reviewed human decision', engagementId: other };
    c.receipt.set(decodeAssessmentReceipt({ ...receipt(p), kind: 'DECISION',
      preview: { ...p, fields: scoped, before: { ...p.before, ready: true } } }));
    c.pending.set({ requestId: other, requestHash: hash }); c.uncertain.set(true);
    vi.spyOn(TestBed.inject(TabDrafts), 'clear').mockReturnValue(false);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await c.acknowledgeAndOpenDecision();
    expect(navigate).not.toHaveBeenCalled(); expect(c.pending()).not.toBeNull(); expect(c.receipt()).not.toBeNull();
  });
  it('recovers a pending reference after reload and does not restore professional content or assent', async () => {
    let f = open();
    read();
    const c = f.componentInstance,
      p = await review(c);
    c.setReviewed(true);
    const task = c.execute();
    TestBed.inject(HttpTestingController)
      .expectOne(url + '/commands')
      .flush({}, { status: 503, statusText: 'Unconfirmed' });
    await task;
    f.destroy();
    f = open();
    read();
    expect(f.componentInstance.pending()?.requestId).toBe(p.requestId);
    expect(f.componentInstance.reviewed).toBe(false);
    expect(f.componentInstance.uncertain()).toBe(true);
    expect(f.nativeElement.textContent).not.toContain('PRIVATE-EVIDENCE');
    TestBed.inject(HttpTestingController).expectNone((r) => r.method === 'POST');
  });
  it('refuses dispatch when recovery storage is unavailable', async () => {
    const f = open();
    read();
    const c = f.componentInstance;
    await review(c);
    c.setReviewed(true);
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('Synthetic quota');
    });
    await c.execute();
    expect(c.commandStatus()).toContain('No assessment action was sent');
    TestBed.inject(HttpTestingController).expectNone(url + '/commands');
  });
  it('retains an absent request until explicit acknowledgement and a fresh authorized read', async () => {
    const f = open();
    read();
    const c = f.componentInstance,
      p = await review(c);
    c.setReviewed(true);
    const task = c.execute();
    TestBed.inject(HttpTestingController)
      .expectOne(url + '/commands')
      .flush({}, { status: 409, statusText: 'Conflict' });
    await task;
    const lookup = c.reconcile();
    TestBed.inject(HttpTestingController)
      .expectOne(url + '/receipts/' + p.requestId + '?requestHash=' + hash)
      .flush({ found: false, receipt: null });
    await lookup;
    expect(c.absent()).toBe(true);
    expect(c.pending()).not.toBeNull();
    expect(c.uncertain()).toBe(true);
    expect(await c.confirmNavigation()).toBe(false);
    c.acknowledgeAbsent();
    read();
    expect(c.uncertain()).toBe(false);
    expect(c.pending()).toBeNull();
    TestBed.inject(HttpTestingController).expectNone((r) => r.method === 'POST');
  });
  it('does not let a late command refill another route visit', async () => {
    const f = open();
    read();
    const c = f.componentInstance,
      p = await review(c);
    c.setReviewed(true);
    const task = c.execute(),
      post = TestBed.inject(HttpTestingController).expectOne(url + '/commands');
    ids.next(convertToParamMap({ id: other }));
    TestBed.tick();
    read({
      ...workspace,
      client: { ...workspace.client, id: other },
      checklist: { ...workspace.checklist, clientId: other },
    });
    post.flush({ value: receipt(p) });
    await task;
    TestBed.tick();
    expect(c.data()?.clientId).toBe(other);
    expect(c.receipt()).toBeNull();
    expect(c.busy()).toBe(false);
  });
  it('clears protected content on session loss and ignores its late command', async () => {
    const f = open();
    read();
    const c = f.componentInstance,
      p = await review(c);
    c.setReviewed(true);
    const task = c.execute(),
      post = TestBed.inject(HttpTestingController).expectOne(url + '/commands');
    TestBed.inject(SessionService).clear();
    TestBed.tick();
    post.flush({ value: receipt(p) });
    await task;
    TestBed.tick();
    expect(c.data()).toBeNull();
    expect(c.receipt()).toBeNull();
    expect(c.preview()).toBeNull();
    expect(c.pending()).toBeNull();
    expect(f.nativeElement.textContent).not.toContain('Synthetic assessment client');
    expect(sessionStorage.length).toBe(0);
  });
  it('retains the original request after an unsupported success response', async () => {
    const f = open();
    read();
    const c = f.componentInstance,
      p = await review(c);
    c.setReviewed(true);
    const task = c.execute();
    TestBed.inject(HttpTestingController)
      .expectOne(url + '/commands')
      .flush({ value: { ...receipt(p), actorId: other } });
    await task;
    TestBed.tick();
    expect(c.uncertain()).toBe(true);
    expect(c.receipt()).toBeNull();
    expect(c.pending()?.requestId).toBe(p.requestId);
    TestBed.inject(HttpTestingController).expectNone((r) => r.method === 'POST');
  });
});
