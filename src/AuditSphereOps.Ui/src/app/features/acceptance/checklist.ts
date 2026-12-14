import {
  Component,
  DestroyRef,
  HostListener,
  computed,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { FormField, disabled, form, validate } from '@angular/forms/signals';
import { MatDialog } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { combineLatest, firstValueFrom, Subscription, timeout } from 'rxjs';
import { SessionService } from '../../core/session';

import { Api } from '../../core/api';
import { NavigationProtected } from '../../core/unsaved-changes';
import { PendingRequestReference, pendingRequestReference, TabDrafts } from '../../core/tab-drafts';
import { AssessmentCommandEditor } from './assessment-command-editor';
import { AssessmentNavigationDialog } from './assessment-navigation-dialog';
import { AcceptanceScoringWorkspace, decodeAcceptanceScoringWorkspace } from './acceptance-scoring-contracts';
import {
  AssessmentCommandFields,
  AssessmentPreview,
  AssessmentReceipt,
  assessmentFields,
  decodeAssessmentFields,
  decodeAssessmentPreview,
  decodeAssessmentReceipt,
  decodeAssessmentLookup,
  sameAssessmentFields,
} from './assessment-command-contracts';
import { Assessment, Checklist, decodeAssessment } from './assessment-workspace-contracts';
export { decodeAssessment, decodeChecklist } from './assessment-workspace-contracts';
const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
type AnswerState = 'ANSWERED' | 'UNANSWERED' | 'NOT_APPLICABLE';
interface AnswerDraft { state: AnswerState; answer: string; evidence: string; applicabilityReason: string; }
interface ScoringCreateIntent {
  requestId: string;
  bank: 'CE' | 'RV';
  templateVersion: string;
  rules: unknown;
}
interface ScoringDecisionIntent {
  requestId: string;
  revisionId: string;
  decision: 'APPROVE' | 'RETIRE';
  rationale: string;
}
@Component({
  selector: 'audit-acceptance-checklist',
  imports: [RouterLink, FormField, MatButtonModule, MatProgressBarModule, AssessmentCommandEditor],
  templateUrl: './checklist.html',
  styleUrl: './checklist.scss',
})
export class AcceptanceChecklist implements NavigationProtected {
  private readonly http = inject(HttpClient);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(SessionService);
  private readonly drafts = inject(TabDrafts);
  private readonly dialog = inject(MatDialog);
  private id = '';
  private decisionId: string | null = null;
  private engagementId: string | null = null;
  private opportunityId: string | null = null;
  private visit = 0;
  private editRevision = 0;
  private destroyed = false;
  private request?: Subscription;
  readonly assessment = signal<Assessment | null>(null);
  readonly data = signal<Checklist | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly busy = signal(false);
  readonly uncertain = signal(false);
  readonly absent = signal(false);
  readonly commandStatus = signal('');
  readonly answerDrafts = signal<Record<string, AnswerDraft>>({});
  readonly evidenceFiles = signal<Record<string, File | null>>({});
  readonly evidenceSkipReasons = signal<Record<string, string>>({});
  readonly evidenceUploadBusy = signal(false);
  readonly scoringWorkspace = signal<AcceptanceScoringWorkspace | null>(null);
  readonly scoringRulesJson = signal('');
  readonly scoringRationale = signal('');
  readonly scoringBusy = signal(false);
  readonly scoringLoading = signal(false);
  readonly scoringMessage = signal('');
  private scoringRequest?: Subscription;
  readonly scoringCreateIntent = signal<ScoringCreateIntent | null>(null);
  readonly scoringDecisionIntent = signal<ScoringDecisionIntent | null>(null);
  readonly preview = signal<AssessmentPreview | null>(null);
  readonly receipt = signal<AssessmentReceipt | null>(null);
  readonly pending = signal<PendingRequestReference | null>(null);
  readonly confirmation = signal({ reviewed: false });
  private assent = '';
  private readonly dirtyEditors = signal<Record<string, boolean>>({});
  private readonly editorSeeds = signal<Record<string, AssessmentCommandFields>>({});
  readonly dirty = computed(
    () => !!this.preview() || Object.values(this.dirtyEditors()).some(Boolean) || Object.keys(this.answerDrafts()).length > 0 ||
      Object.values(this.evidenceFiles()).some((file) => file !== null) ||
      Object.values(this.evidenceSkipReasons()).some((reason) => reason.trim().length > 0) ||
      this.scoringRulesJson().trim().length > 0 || !!this.scoringCreateIntent() || !!this.scoringDecisionIntent(),
  );
  readonly locked = computed(() => this.busy() || this.uncertain() || this.evidenceUploadBusy() || !!this.preview());
  readonly confirmationFields = form(this.confirmation, (p) => {
    validate(p.reviewed, ({ value }) => (value() ? undefined : { kind: 'reviewRequired' }));
    disabled(p.reviewed, () => this.busy() || this.uncertain() || !this.preview());
  });
  constructor() {
    let identity = JSON.stringify([this.session.current(), this.session.invalidation()]);
    const route = combineLatest([this.route.paramMap, this.route.queryParamMap]).subscribe(
      ([p, q]) => {
        this.reset();
        this.id = p.get('id') ?? '';
        this.decisionId = q.get('decisionId');
        this.engagementId = q.get('engagementId')?.toLowerCase() ?? null;
        this.opportunityId = q.get('opportunityId')?.toLowerCase() ?? null;
        this.load();
      },
    );
    effect(() => {
      const next = JSON.stringify([this.session.current(), this.session.invalidation()]);
      if (next === identity) return;
      identity = next;
      untracked(() => {
        this.reset();
        this.load();
      });
    });
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      this.visit++;
      route.unsubscribe();
      this.request?.unsubscribe();
      this.scoringRequest?.unsubscribe();
    });
  }
  private owner() {
    const s = this.session.current();
    return s?.staff && !this.destroyed
      ? JSON.stringify([
          s.firmId,
          s.userId,
          s.generation,
          this.session.invalidation(),
          this.id,
          this.decisionId,
          this.engagementId,
          this.opportunityId,
          this.visit,
        ])
      : '';
  }
  private current(owner: string) {
    return !!owner && owner === this.owner();
  }
  private base() {
    return '/api/ui/clients/' + this.id + '/assessment';
  }
  private scope() {
    return {
      entity: 'assessment-request/' + this.id + (this.opportunityId ? '/opportunity/' + this.opportunityId : ''),
      baseRevision: this.preview()?.reviewBasis ?? '0'.repeat(64),
    };
  }
  private intent() {
    return this.owner() && this.preview() && this.data()
      ? JSON.stringify([this.owner(), this.preview(), this.data(), this.editRevision])
      : '';
  }
  get reviewed() {
    const basis = this.intent();
    return !!basis && this.confirmation().reviewed && this.assent === basis;
  }
  setReviewed(value: boolean) {
    this.confirmation.set({ reviewed: value });
    this.assent = value ? this.intent() : '';
  }
  private clearAssent() {
    this.confirmation.set({ reviewed: false });
    this.assent = '';
  }
  seed(key: string) {
    return this.editorSeeds()[key]!;
  }
  answerState(question: Checklist['questions'][number]): AnswerState {
    return this.answerDrafts()[question.code]?.state ?? question.answerState;
  }
  answerValue(question: Checklist['questions'][number]): string {
    const draft = this.answerDrafts()[question.code];
    if (draft) return draft.state === 'ANSWERED' ? draft.answer : '';
    return question.answerState === 'ANSWERED' ? question.answer ?? '' : '';
  }
  evidenceValue(question: Checklist['questions'][number]): string {
    return this.answerDrafts()[question.code]?.evidence ??
      (question.answerState === 'ANSWERED' ? question.evidence ?? '' : '');
  }
  applicabilityReasonValue(question: Checklist['questions'][number]): string {
    return this.answerDrafts()[question.code]?.applicabilityReason ?? question.applicabilityReason ?? '';
  }
  questionCodes(checklist: Checklist): string {
    return checklist.questions.map((question) => question.code).join(', ');
  }
  canApproveScoringRevision(revision: AcceptanceScoringWorkspace['revisions'][number]): boolean {
    const userId = this.session.current()?.userId;
    return this.data()?.canApproveScoring === true && !!userId &&
      revision.createdByUserId.toLowerCase() !== userId.toLowerCase();
  }
  private draftFor(question: Checklist['questions'][number]): AnswerDraft {
    return this.answerDrafts()[question.code] ?? {
      state: question.answerState,
      answer: question.answerState === 'ANSWERED' ? question.answer ?? '' : '',
      evidence: question.answerState === 'ANSWERED' ? question.evidence ?? '' : '',
      applicabilityReason: question.applicabilityReason ?? '',
    };
  }
  setAnswerState(question: Checklist['questions'][number], state: AnswerState) {
    const prior = this.draftFor(question);
    const draft: AnswerDraft = {
      state,
      answer: state === 'ANSWERED' && prior.state === 'ANSWERED' ? prior.answer : '',
      evidence: state === 'ANSWERED' && prior.state === 'ANSWERED' ? prior.evidence : '',
      applicabilityReason: state === 'NOT_APPLICABLE' ? prior.applicabilityReason : '',
    };
    this.storeAnswerDraft(question, draft);
  }
  setAnswerField(question: Checklist['questions'][number], field: 'answer' | 'evidence' | 'applicabilityReason', value: string) {
    this.storeAnswerDraft(question, { ...this.draftFor(question), [field]: value });
  }
  private storeAnswerDraft(question: Checklist['questions'][number], draft: AnswerDraft) {
    this.answerDrafts.update((current) => ({ ...current, [question.code]: draft }));
    this.editRevision++;
    this.preview.set(null);
    this.clearAssent();
  }
  canSaveAnswer(question: Checklist['questions'][number]): boolean {
    const draft = this.answerDrafts()[question.code];
    if (!draft || !this.data()?.canEdit || this.busy() || this.uncertain() || this.evidenceUploadBusy() || !!this.preview()) return false;
    const bounded = (value: string, maximum: number) =>
      value.length <= maximum && !/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f]/.test(value);
    if (!bounded(draft.answer, 2000) || !bounded(draft.evidence, 500) ||
        !bounded(draft.applicabilityReason, 2000)) return false;
    if (draft.state === 'ANSWERED' && (!draft.answer.trim() ||
        question.answerType === 'BOOLEAN' && !['Yes', 'No'].includes(draft.answer))) return false;
    if (draft.state === 'NOT_APPLICABLE' && !draft.applicabilityReason.trim()) return false;
    return draft.state !== question.answerState || draft.answer !== (question.answer ?? '') ||
      draft.evidence.trim() !== (question.evidence ?? '') ||
      draft.applicabilityReason.trim() !== (question.applicabilityReason ?? '');
  }
  async saveAnswer(question: Checklist['questions'][number]) {
    if (!this.canSaveAnswer(question) || !this.data()) return;
    const draft = this.answerDrafts()[question.code]!;
    const body = {
      answer: draft.state === 'ANSWERED' ? draft.answer.trim() : null,
      evidence: draft.state === 'ANSWERED' ? draft.evidence.trim() || null : null,
      generation: this.data()!.generation,
      revision: question.revision,
      answerState: draft.state,
      applicabilityReason: draft.state === 'NOT_APPLICABLE' ? draft.applicabilityReason.trim() : null,
      serviceRoute: this.assessment()?.targetOpportunity?.serviceRoute ?? null,
      opportunityId: this.assessment()?.targetOpportunity?.id ?? null,
    };
    const owner = this.owner();
    this.busy.set(true);
    this.commandStatus.set('Saving response…');
    try {
      await firstValueFrom(this.http.post<void>(
        '/api/ui/clients/' + this.id + '/acceptance/answers/' + encodeURIComponent(question.code), body,
      ).pipe(timeout(15000)));
      if (!this.current(owner)) return;
      this.busy.set(false);
      this.commandStatus.set('Response saved. Refreshing the consolidated evaluation.');
      this.load();
    } catch (failure) {
      if (!this.current(owner)) return;
      this.busy.set(false);
      const status = (failure as { status?: number }).status ?? 0;
      if (status >= 400 && status < 500) {
        this.commandStatus.set('Response was not saved. Review the current answer and try again.');
      } else {
        this.commandStatus.set('Save result is unconfirmed. Reloading the saved evaluation before another attempt.');
        this.load();
      }
    }
  }
  evidenceFile(question: Checklist['questions'][number]): File | null {
    return this.evidenceFiles()[question.code] ?? null;
  }
  evidenceSkipReason(question: Checklist['questions'][number]): string {
    return this.evidenceSkipReasons()[question.code] ?? '';
  }
  selectEvidenceFile(question: Checklist['questions'][number], event: Event) {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    input.value = '';
    this.evidenceFiles.update((current) => ({ ...current, [question.code]: file }));
    this.editRevision++;
  }
  setEvidenceSkipReason(question: Checklist['questions'][number], reason: string) {
    this.evidenceSkipReasons.update((current) => ({ ...current, [question.code]: reason }));
    this.editRevision++;
  }
  canUploadQuestionEvidence(question: Checklist['questions'][number]): boolean {
    const file = this.evidenceFile(question);
    return this.data()?.canEdit === true && !this.busy() && !this.uncertain() && !this.evidenceUploadBusy() &&
      !!file && file.size > 0 && file.size <= 10 * 1024 * 1024 && file.name.toLowerCase().endsWith('.pdf') &&
      (!file.type || file.type === 'application/pdf') && question.attachmentRequirement !== 'NONE';
  }
  async uploadQuestionEvidence(question: Checklist['questions'][number]) {
    if (!this.canUploadQuestionEvidence(question) || !this.data()) return;
    const file = this.evidenceFile(question)!;
    const generation = this.data()!.generation;
    const owner = this.owner();
    const form = new FormData();
    form.set('requestId', crypto.randomUUID());
    form.set('generation', generation);
    form.set('evidenceRevision', question.evidenceRevision);
    form.set('file', file, file.name);
    const targetOpportunity = this.assessment()?.targetOpportunity;
    const targetEngagement = this.assessment()?.targetEngagement;
    const serviceRoute = targetOpportunity?.serviceRoute ?? targetEngagement?.serviceRoute;
    if (serviceRoute) form.set('serviceRoute', serviceRoute);
    if (targetOpportunity) form.set('opportunityId', targetOpportunity.id);
    if (targetEngagement) form.set('engagementId', targetEngagement.id);
    this.evidenceUploadBusy.set(true);
    this.commandStatus.set('Attaching question evidence…');
    const result = await this.api.upload<{ id: string }>(
      '/api/ui/clients/' + this.id + '/acceptance/answers/' + encodeURIComponent(question.code) + '/evidence', form,
    );
    if (!this.current(owner)) return;
    this.evidenceUploadBusy.set(false);
    if (!result.ok) {
      this.commandStatus.set(result.unknown
        ? 'Upload result is unconfirmed. Refresh the evaluation to check whether the document was retained before trying again.'
        : result.message);
      this.load();
      return;
    }
    this.evidenceFiles.update((current) => ({ ...current, [question.code]: null }));
    this.evidenceSkipReasons.update((current) => ({ ...current, [question.code]: '' }));
    this.commandStatus.set('Evidence attached. Refreshing the consolidated evaluation.');
    this.load();
  }
  canSkipQuestionEvidence(question: Checklist['questions'][number]): boolean {
    return question.attachmentRequirement === 'REQUIRED' && question.attachment?.action !== 'ATTACHED' &&
      this.data()?.canEdit === true && !this.busy() && !this.uncertain() && !this.evidenceUploadBusy() &&
      this.evidenceSkipReason(question).trim().length >= 3 && this.evidenceSkipReason(question).length <= 2000;
  }
  async skipQuestionEvidence(question: Checklist['questions'][number]) {
    if (!this.canSkipQuestionEvidence(question) || !this.data()) return;
    const owner = this.owner();
    this.evidenceUploadBusy.set(true);
    const result = await this.api.command<void>(
      '/api/ui/clients/' + this.id + '/acceptance/answers/' + encodeURIComponent(question.code) + '/evidence/skip',
      {
        requestId: crypto.randomUUID(), generation: this.data()!.generation,
        evidenceRevision: question.evidenceRevision, reason: this.evidenceSkipReason(question).trim(),
        serviceRoute: this.assessment()?.targetOpportunity?.serviceRoute ?? this.assessment()?.targetEngagement?.serviceRoute ?? null,
        opportunityId: this.assessment()?.targetOpportunity?.id ?? null,
        engagementId: this.assessment()?.targetEngagement?.id ?? null,
      },
    );
    if (!this.current(owner)) return;
    this.evidenceUploadBusy.set(false);
    if (!result.ok) {
      this.commandStatus.set(result.unknown
        ? 'Deferral result is unconfirmed. Refresh the evaluation before submitting another deferral.'
        : result.message);
      this.load();
      return;
    }
    this.evidenceSkipReasons.update((current) => ({ ...current, [question.code]: '' }));
    this.commandStatus.set('Evidence deferral recorded. Required evidence still blocks acceptance until attached.');
    this.load();
  }
  evidenceDownloadUrl(clientId: string, evidenceId: string): string {
    return '/api/ui/clients/' + encodeURIComponent(clientId) + '/acceptance/evidence/' + encodeURIComponent(evidenceId);
  }
  private scoringScope(checklist: Checklist): { bank: 'CE' | 'RV'; templateVersion: string } | null {
    if (!checklist.questions.length) return null;
    const versions = [...new Set(checklist.questions.map((question) => question.templateVersion))];
    if (versions.length !== 1 || !versions[0]) return null;
    return { bank: checklist.path === 'CONTINUANCE' ? 'RV' : 'CE', templateVersion: versions[0] };
  }
  loadScoringWorkspace(checklist = this.data(), owner = this.owner()): void {
    this.scoringRequest?.unsubscribe();
    if (!checklist?.canManageScoring) {
      this.scoringWorkspace.set(null);
      return;
    }
    const scope = this.scoringScope(checklist);
    if (!scope) {
      this.scoringWorkspace.set(null);
      this.scoringMessage.set('Scoring rules are unavailable because this questionnaire version cannot be identified.');
      return;
    }
    this.scoringLoading.set(true);
    this.scoringRequest = this.http.get<unknown>('/api/ui/acceptance/scoring/' + scope.bank)
      .pipe(timeout(15000)).subscribe({
        next: (raw) => {
          if (!this.current(owner)) return;
          try {
            const workspace = decodeAcceptanceScoringWorkspace(raw);
            this.scoringWorkspace.set(workspace);
            const create = this.scoringCreateIntent();
            if (create && workspace.revisions.some((revision) => revision.requestId === create.requestId)) {
              this.scoringCreateIntent.set(null);
              this.scoringRulesJson.set('');
              this.scoringMessage.set('The saved scoring revision is confirmed. It remains inactive until an independent Partner approves it.');
            }
            const decision = this.scoringDecisionIntent();
            if (decision && workspace.revisions.some((revision) => revision.decisionRequestId === decision.requestId)) {
              this.scoringDecisionIntent.set(null);
              this.scoringRationale.set('');
              this.scoringMessage.set('The Partner decision is confirmed.');
            }
          } catch {
            this.scoringWorkspace.set(null);
            this.scoringMessage.set('Scoring configuration returned an unsupported response.');
          }
          this.scoringLoading.set(false);
        },
        error: () => {
          if (!this.current(owner)) return;
          this.scoringLoading.set(false);
          this.scoringMessage.set('Scoring configuration could not be loaded. Retry before creating or approving a revision.');
        },
      });
  }
  async saveScoringRevision(): Promise<void> {
    const checklist = this.data();
    if (!checklist?.canManageScoring || this.scoringBusy() || !this.scoringScope(checklist)) return;
    let intent = this.scoringCreateIntent();
    if (!intent) {
      let rules: unknown;
      try {
        rules = JSON.parse(this.scoringRulesJson());
      } catch {
        this.scoringMessage.set('Enter valid JSON for the scoring rules agreed by the firm.');
        return;
      }
      const scope = this.scoringScope(checklist)!;
      intent = { requestId: crypto.randomUUID(), bank: scope.bank, templateVersion: scope.templateVersion, rules };
      this.scoringCreateIntent.set(intent);
    }
    const owner = this.owner();
    this.scoringBusy.set(true);
    this.scoringMessage.set('Saving an immutable scoring revision…');
    try {
      await firstValueFrom(this.http.post<unknown>(
        '/api/ui/acceptance/scoring/' + intent.bank + '/revisions',
        { requestId: intent.requestId, templateVersion: intent.templateVersion, rules: intent.rules },
      ).pipe(timeout(15000)));
      if (!this.current(owner)) return;
      this.scoringCreateIntent.set(null);
      this.scoringRulesJson.set('');
      this.scoringMessage.set('Revision saved. It remains inactive until a different Partner approves it.');
      this.loadScoringWorkspace(checklist, owner);
    } catch (failure) {
      if (!this.current(owner)) return;
      const status = (failure as { status?: number }).status ?? 0;
      if (status >= 400 && status < 500) {
        this.scoringCreateIntent.set(null);
        this.scoringMessage.set('The revision was rejected. Review the questionnaire codes, score values and bands.');
      } else {
        this.scoringMessage.set('The save result is unconfirmed. Reload the workspace; retry only the retained exact request.');
        this.loadScoringWorkspace(checklist, owner);
      }
    } finally {
      if (this.current(owner)) this.scoringBusy.set(false);
    }
  }
  async decideScoringRevision(revisionId: string, decision: 'APPROVE' | 'RETIRE'): Promise<void> {
    const checklist = this.data();
    if (!checklist?.canApproveScoring || this.scoringBusy()) return;
    let intent = this.scoringDecisionIntent();
    if (!intent) {
      const rationale = this.scoringRationale().trim();
      if (!rationale || !guid.test(revisionId)) {
        this.scoringMessage.set('Enter the Partner rationale before recording this scoring decision.');
        return;
      }
      intent = { requestId: crypto.randomUUID(), revisionId, decision, rationale };
      this.scoringDecisionIntent.set(intent);
    }
    if (intent.revisionId !== revisionId || intent.decision !== decision) return;
    const scope = this.scoringScope(checklist);
    if (!scope) return;
    const owner = this.owner();
    this.scoringBusy.set(true);
    this.scoringMessage.set('Recording the Partner scoring decision…');
    try {
      await firstValueFrom(this.http.post<unknown>(
        '/api/ui/acceptance/scoring/revisions/' + intent.revisionId + '/decision',
        { requestId: intent.requestId, decision: intent.decision, rationale: intent.rationale },
      ).pipe(timeout(15000)));
      if (!this.current(owner)) return;
      this.scoringDecisionIntent.set(null);
      this.scoringRationale.set('');
      this.scoringMessage.set('The Partner decision is saved.');
      this.loadScoringWorkspace(checklist, owner);
    } catch (failure) {
      if (!this.current(owner)) return;
      const status = (failure as { status?: number }).status ?? 0;
      if (status >= 400 && status < 500) {
        this.scoringDecisionIntent.set(null);
        this.scoringMessage.set('The Partner decision was rejected. Confirm the revision is current and the reviewer is independent.');
      } else {
        this.scoringMessage.set('The decision result is unconfirmed. Reload the rules; retry only the retained exact request.');
        this.loadScoringWorkspace(checklist, owner);
      }
    } finally {
      if (this.current(owner)) this.scoringBusy.set(false);
    }
  }
  retryScoringDecision(revisionId: string): void {
    const intent = this.scoringDecisionIntent();
    if (intent?.revisionId === revisionId) void this.decideScoringRevision(intent.revisionId, intent.decision);
  }
  editorChanged(key: string, value: boolean) {
    this.editRevision++;
    if (this.dirtyEditors()[key] !== value)
      this.dirtyEditors.update((m) => ({ ...m, [key]: value }));
    if (!this.uncertain()) {
      this.preview.set(null);
      this.clearAssent();
    }
  }
  private clearContent() {
    this.assessment.set(null);
    this.data.set(null);
    this.editorSeeds.set({});
    this.dirtyEditors.set({});
    this.answerDrafts.set({});
    this.evidenceFiles.set({});
    this.evidenceSkipReasons.set({});
    this.evidenceUploadBusy.set(false);
    this.preview.set(null);
    this.receipt.set(null);
    this.clearAssent();
  }
  private reset() {
    this.visit++;
    this.editRevision++;
    this.request?.unsubscribe();
    this.scoringRequest?.unsubscribe();
    this.scoringWorkspace.set(null);
    this.scoringRulesJson.set('');
    this.scoringRationale.set('');
    this.scoringMessage.set('');
    this.scoringBusy.set(false);
    this.scoringLoading.set(false);
    this.scoringCreateIntent.set(null);
    this.scoringDecisionIntent.set(null);
    this.clearContent();
    this.pending.set(null);
    this.uncertain.set(false);
    this.absent.set(false);
    this.busy.set(false);
    this.loading.set(false);
    this.error.set('');
    this.commandStatus.set('');
  }
  private permitted(f: AssessmentCommandFields) {
    const c = this.data();
    if (!c || c.generation !== f.generation || (this.decisionId && this.assessment()?.historical))
      return false;
    switch (f.kind) {
      case 'ANSWER':
        return (
          c.canEdit &&
          c.questions.some(
            (q) => q.code.toUpperCase() === f.questionCode && q.revision === f.revision,
          )
        );
      case 'REQUEST_REVIEW':
        return c.canEdit;
      case 'RECORD_REVIEW':
        return (
          c.canReview &&
          c.clearances.some((r) => r.id === f.reviewId && r.status === f.expectedStatus)
        );
      case 'DECISION':
        return c.canDecide && (this.opportunityId
          ? f.engagementId === null && f.opportunityId === this.opportunityId &&
            f.serviceRoute === this.assessment()?.targetOpportunity?.serviceRoute
          : f.opportunityId === null && (!this.engagementId ||
            (f.engagementId === this.engagementId && f.serviceRoute === this.assessment()?.targetEngagement?.serviceRoute)));
      case 'CONTINUANCE':
        return c.canStartContinuance && (this.opportunityId
          ? f.opportunityId === this.opportunityId && f.serviceRoute === this.assessment()?.targetOpportunity?.serviceRoute
          : f.opportunityId === null);
    }
  }
  async prepare(raw: AssessmentCommandFields) {
    if (this.locked() || this.loading()) return;
    let fields: AssessmentCommandFields;
    try {
      fields = decodeAssessmentFields(raw);
    } catch {
      this.commandStatus.set('Enter valid bounded assessment fields before review.');
      return;
    }
    if (!this.permitted(fields)) return;
    const owner = this.owner(),
      state = JSON.stringify(this.data()),
      edits = this.editRevision,
      requestId = crypto.randomUUID();
    this.busy.set(true);
    this.clearAssent();
    this.commandStatus.set('Preparing exact assessment review…');
    const result = await this.api.command(this.base() + '/preview', { requestId, fields });
    if (!this.current(owner)) return;
    this.busy.set(false);
    if (!result.ok) {
      this.commandStatus.set(
        result.unknown ? 'Review unavailable. No assessment action was submitted.' : result.message,
      );
      if (result.status === 401 || result.status === 403) {
        this.clearContent();
        this.load();
      }
      return;
    }
    try {
      const p = decodeAssessmentPreview(result.value);
      if (
        p.clientId !== this.id ||
        p.requestId !== requestId ||
        !sameAssessmentFields(fields, p.fields) ||
        state !== JSON.stringify(this.data()) ||
        edits !== this.editRevision ||
        !this.permitted(fields)
      )
        throw new Error('Changed review');
      this.preview.set(p);
      this.commandStatus.set('Review the exact fields and effect. No action has been submitted.');
      setTimeout(() => {
        if (this.current(owner)) document.getElementById('assessment-action-review')?.focus();
      });
    } catch {
      this.commandStatus.set(
        'Review changed or returned an unsupported reply. Refresh and review again.',
      );
    }
  }
  async execute() {
    const p = this.preview(),
      owner = this.owner();
    if (!p || !this.reviewed || this.busy() || this.uncertain() || !this.permitted(p.fields))
      return;
    const reference = { requestId: p.requestId, requestHash: p.requestHash };
    if (!this.drafts.save(this.scope(), reference, pendingRequestReference, true)) {
      this.commandStatus.set('Recovery storage is unavailable. No assessment action was sent.');
      return;
    }
    this.pending.set(reference);
    this.uncertain.set(true);
    this.absent.set(false);
    this.busy.set(true);
    this.clearAssent();
    this.commandStatus.set('Submitting the reviewed assessment action once…');
    const result = await this.api.command(this.base() + '/commands', {
      requestId: p.requestId,
      fields: p.fields,
      reviewBasis: p.reviewBasis,
      requestHash: p.requestHash,
      reviewed: true,
    });
    if (!this.current(owner)) return;
    this.busy.set(false);
    this.preview.set(null);
    if (!result.ok) {
      this.commandStatus.set(
        result.unknown
          ? 'Outcome unconfirmed. Verify the retained assessment receipt before another action.'
          : result.message,
      );
      // A received refusal is still reconciled when its reference might already have committed.
      // Keep the original request until authorized lookup and explicit acknowledgement.
      if (result.status === 401 || result.status === 403) {
        this.clearContent();
        this.load();
      }
      return;
    }
    try {
      const r = decodeAssessmentReceipt(result.value);
      if (!this.matches(r, reference) || JSON.stringify(r.preview) !== JSON.stringify(p))
        throw new Error('Wrong receipt');
      this.receipt.set(r);
      this.commandStatus.set(
        'Assessment action recorded. Acknowledge its retained receipt before continuing.',
      );
    } catch {
      this.commandStatus.set(
        'Outcome unconfirmed. The reply could not prove the retained request; verify its receipt.',
      );
    }
  }
  private matches(r: AssessmentReceipt, p: PendingRequestReference) {
    return (
      r.clientId === this.id &&
      r.actorId === this.session.current()?.userId &&
      r.requestId === p.requestId &&
      r.requestHash === p.requestHash
    );
  }
  async reconcile() {
    const p = this.pending(),
      owner = this.owner();
    if (!p || !this.data() || this.busy()) return;
    this.busy.set(true);
    this.preview.set(null);
    this.clearAssent();
    this.absent.set(false);
    try {
      const lookup = await this.api.get(
        this.base() + '/receipts/' + p.requestId + '?requestHash=' + p.requestHash,
        decodeAssessmentLookup,
      );
      if (!this.current(owner)) return;
      if (lookup.found && lookup.receipt && this.matches(lookup.receipt, p)) {
        this.receipt.set(lookup.receipt);
        this.commandStatus.set(
          'Retained receipt confirms the assessment action. Acknowledge before continuing.',
        );
      } else if (!lookup.found) {
        this.receipt.set(null);
        this.absent.set(true);
        this.commandStatus.set(
          'No committed receipt was found at verification. No action was retried.',
        );
      } else throw new Error('Wrong receipt');
    } catch {
      if (this.current(owner)) {
        this.clearContent();
        this.commandStatus.set(
          'Receipt verification unavailable. Refresh authorized context before checking the retained reference again.',
        );
        this.busy.set(false);
        this.load();
      }
    } finally {
      if (this.current(owner)) this.busy.set(false);
    }
  }
  acknowledge() {
    if (this.receipt() && !this.busy())
      this.closeReference('Assessment receipt acknowledged. Loading current evaluation.');
  }
  async acknowledgeAndOpenDecision() {
    const receipt = this.receipt();
    if (!receipt || receipt.kind !== 'DECISION' || this.busy()) return;
    this.acknowledge();
    if (this.pending() || this.receipt() || this.uncertain()) return;
    await this.router.navigate(['/app/clients', receipt.clientId, 'assessment'],
      { queryParams: { decisionId: receipt.resourceId,
        ...(receipt.preview.fields.opportunityId ? { opportunityId: receipt.preview.fields.opportunityId } : {}) } });
  }
  acknowledgeAbsent() {
    if (this.absent() && !this.busy())
      this.closeReference(
        'Absent request closed. Review the freshly loaded evaluation before a new action.',
      );
  }
  private closeReference(message: string) {
    if (!this.drafts.clear(this.scope().entity)) {
      this.commandStatus.set('Recovery reference could not be cleared. Retry acknowledgement.');
      return;
    }
    this.pending.set(null);
    this.receipt.set(null);
    this.absent.set(false);
    this.uncertain.set(false);
    this.preview.set(null);
    this.clearAssent();
    this.commandStatus.set(message);
    this.load();
  }
  cancelReview() {
    if (!this.busy() && !this.uncertain()) {
      this.preview.set(null);
      this.clearAssent();
    }
  }
  async refresh() {
    if (this.busy()) return;
    if (this.uncertain()) {
      this.load();
      return;
    }
    if (await this.confirmNavigation()) this.load();
  }
  async confirmNavigation() {
    if (!this.session.current()?.staff) return true;
    if (this.busy() || this.pending() || this.uncertain() || this.scoringBusy() ||
        this.scoringCreateIntent() || this.scoringDecisionIntent()) {
      this.commandStatus.set(
        'Verify and acknowledge the retained assessment request before leaving.',
      );
      if (this.scoringCreateIntent() || this.scoringDecisionIntent())
        this.scoringMessage.set('Reconcile the scoring revision or Partner decision before leaving this page.');
      return false;
    }
    if (!this.dirty()) return true;
    const owner = this.owner();
    const discard = await firstValueFrom(
      this.dialog.open(AssessmentNavigationDialog).afterClosed(),
    );
    if (!this.current(owner)) return false;
    if (discard) {
      this.clearContent();
      return true;
    }
    return false;
  }
  @HostListener('window:beforeunload', ['$event']) beforeUnload(e: BeforeUnloadEvent) {
    if (this.dirty() || this.busy() || this.pending() || this.uncertain() || this.scoringBusy() ||
        this.scoringCreateIntent() || this.scoringDecisionIntent()) {
      e.preventDefault();
      e.returnValue = '';
    }
  }
  private buildSeeds(c: Checklist, target: Assessment['targetEngagement'], opportunity: Assessment['targetOpportunity']) {
    const seeds: Record<string, AssessmentCommandFields> = {
      request: assessmentFields('REQUEST_REVIEW', c.generation),
      decision: assessmentFields('DECISION', c.generation),
      continuance: assessmentFields('CONTINUANCE', c.generation),
    };
    if (target) seeds['decision'] = { ...seeds['decision'], engagementId: target.id, serviceRoute: target.serviceRoute };
    if (opportunity) {
      seeds['decision'] = { ...seeds['decision'], serviceRoute: opportunity.serviceRoute, opportunityId: opportunity.id };
      seeds['continuance'] = { ...seeds['continuance'], serviceRoute: opportunity.serviceRoute, opportunityId: opportunity.id };
    }
    for (const q of c.questions)
      seeds['answer-' + q.code] = {
        ...assessmentFields('ANSWER', c.generation),
        ...(opportunity ? { serviceRoute: opportunity.serviceRoute, opportunityId: opportunity.id } : {}),
        questionCode: q.code.toUpperCase(),
        revision: q.revision,
        answer: q.answer,
        evidence: q.evidence,
      };
    for (const r of c.clearances)
      seeds['review-' + r.id] = {
        ...assessmentFields('RECORD_REVIEW', c.generation),
        reviewId: r.id,
        expectedStatus: r.status,
        evidence: r.evidence,
        conditions: r.conditions,
      };
    this.editorSeeds.set(seeds);
  }
  private load() {
    this.request?.unsubscribe();
    this.visit++;
    this.clearContent();
    this.loading.set(false);
    this.error.set('');
    if (
      !guid.test(this.id) ||
      (this.decisionId !== null && !guid.test(this.decisionId)) ||
      (this.engagementId !== null && (!guid.test(this.engagementId) || this.engagementId === '00000000-0000-0000-0000-000000000000')) ||
      (this.opportunityId !== null && (!guid.test(this.opportunityId) || this.opportunityId === '00000000-0000-0000-0000-000000000000')) ||
      (this.engagementId !== null && this.opportunityId !== null) ||
      !this.session.current()?.staff
    ) {
      this.error.set(this.session.current()?.staff
        ? 'Assessment target is invalid. Return to the authorized client or engagement.'
        : 'Acceptance unavailable. Check your client scope or retry.');
      return;
    }
    this.loading.set(true);
    const owner = this.owner(),
      id = this.id,
      decisionId = this.decisionId,
      engagementId = this.engagementId,
      opportunityId = this.opportunityId;
    const parameters = new URLSearchParams();
    if (decisionId) parameters.set('decisionId', decisionId);
    if (engagementId) parameters.set('engagementId', engagementId);
    if (opportunityId) parameters.set('opportunityId', opportunityId);
    this.request = this.http
      .get<unknown>(
        this.base() + (parameters.size ? '?' + parameters.toString() : ''),
      )
      .pipe(timeout(15000))
      .subscribe({
        next: (raw) => {
          if (!this.current(owner)) return;
          try {
            const workspace = decodeAssessment(raw),
              c = workspace.checklist;
            if (c.clientId !== id || (decisionId && workspace.selectedDecision?.id !== decisionId) ||
              (workspace.targetEngagement?.id ?? null) !== engagementId ||
              (workspace.targetOpportunity?.id ?? null) !== opportunityId)
              throw new Error('Wrong assessment');
            this.buildSeeds(c, workspace.targetEngagement, workspace.targetOpportunity);
            this.assessment.set(workspace);
            this.data.set(c);
            this.loadScoringWorkspace(c, owner);
            const recovered = this.drafts.readPendingRequest(this.scope());
            if (recovered.state === 'ready') {
              this.pending.set(recovered.draft.value);
              this.uncertain.set(true);
              this.commandStatus.set(
                'Retained request requires receipt verification. No action was retried.',
              );
            } else if (recovered.state === 'unavailable' || recovered.state === 'stale') {
              this.uncertain.set(true);
              this.commandStatus.set(
                'Recovery storage is unavailable or invalid. Restore safe storage before submitting another assessment action.',
              );
            } else if (!this.pending()) {
              // A fresh authorized read and available storage establish there is no retained tab reference.
              // No business command is submitted by this transition.
              this.uncertain.set(false);
            }
          } catch {
            this.clearContent();
            this.error.set('Acceptance returned an unsupported response.');
          }
          this.loading.set(false);
        },
        error: (failure) => {
          if (!this.current(owner)) return;
          this.loading.set(false);
          this.clearContent();
          this.error.set('Acceptance unavailable. Check your client scope or retry.');
          if (failure.status === 401) this.session.clear();
        },
      });
  }
}
